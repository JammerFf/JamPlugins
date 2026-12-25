// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.IO.Compression;
using System.Text.RegularExpressions;
namespace JamsPoseTool;

internal sealed record PapChoice(string Option,string GamePath,string LocalPath)
{
    public override string ToString()=>Option+" | "+GamePath;
}
internal static class ModFiles
{
    internal static string Under(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Contains(':'))throw new InvalidDataException("Invalid mod path.");
        var abs=Path.GetFullPath(Path.Combine(root,relative));
        var prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar;
        if(!abs.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Mod path escapes its folder.");
        for(var d=abs; d.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);d=Path.GetDirectoryName(d)!)
            if((File.Exists(d)||Directory.Exists(d)) && (File.GetAttributes(d)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked paths are not supported.");
        return abs;
    }
    internal static bool GamePap(string path)=>Regex.IsMatch(path,@"^chara/human/c[0-9]{4}/[a-z0-9_/]+\.pap$",RegexOptions.CultureInvariant) && !path.Contains("//");
    internal static string RaceCode(int race,int gender,int tribe)
    {
        if(gender is <0 or >1||race is <1 or >8)throw new InvalidDataException("Unsupported character race or gender.");
        // Customize race IDs do not follow the model-file ID ordering: Lalafell
        // is customize 3 but model 1101/1201, and Miqo'te is customize 4 but 0701/0801.
        int baseId=race switch
        {
            1 when tribe==1=>101, 1 when tribe==2=>301,
            2=>501, 3=>1101, 4=>701, 5=>901, 6=>1301, 7=>1501, 8=>1701,
            _=>throw new InvalidDataException("Unsupported character race or clan.")
        };
        return "c"+(baseId+gender*100).ToString("D4",System.Globalization.CultureInfo.InvariantCulture);
    }
    // Resolve through Penumbra, rather than guessing which of the option-group
    // redirects wins. Ignore vanilla, other mods, and paths for different races.
    internal static List<PapChoice> ActiveForRace(IEnumerable<PapChoice> candidates,string race,Func<string,string> resolve)
    {
        var prefix="chara/human/"+race+"/";
        var result=new List<PapChoice>();
        foreach(var group in candidates.Where(x=>x.GamePath.StartsWith(prefix,StringComparison.Ordinal)).GroupBy(x=>x.GamePath,StringComparer.Ordinal))
        {
            var actual=resolve(group.Key);
            if(string.IsNullOrEmpty(actual)||!Path.IsPathFullyQualified(actual))continue;
            var full=Path.GetFullPath(actual);
            var matches=group.Where(x=>Path.GetFullPath(x.LocalPath).Equals(full,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matches.Length>0)result.Add(matches[0] with { Option=string.Join(" / ",matches.Select(x=>x.Option).Distinct(StringComparer.Ordinal)) });
        }
        return result.OrderBy(x=>x.GamePath,StringComparer.Ordinal).ToList();
    }
    internal static List<PapChoice> List(string folder)
    {
        var list=new List<PapChoice>();
        // Penumbra v4 consolidates the old manifests into meta.json. Do not
        // read obsolete group files/backups once the consolidated format exists.
        var meta=Under(folder,"meta.json");
        bool consolidated=false;
        if(File.Exists(meta))
        {
            using var doc=ReadManifest(meta);
            var m=doc.RootElement;
            if(m.TryGetProperty("FileVersion",out var version)&&version.TryGetInt32(out int v)&&v>=4)
            {
                if(v!=4)throw new InvalidDataException("Unsupported Penumbra mod format: "+v);
                consolidated=true;
                if(m.TryGetProperty("DefaultData",out var defaults))Read(defaults,"Default");
                if(m.TryGetProperty("Groups",out var groups)&&groups.ValueKind==JsonValueKind.Array)
                    foreach(var group in groups.EnumerateArray())ReadGroup(group);
            }
        }
        if(!consolidated)
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*.json",SearchOption.TopDirectoryOnly).Where(x=>Path.GetFileName(x)=="default_mod.json"||Path.GetFileName(x).StartsWith("group_",StringComparison.OrdinalIgnoreCase)).Take(500))
            {
                using var doc=ReadManifest(Under(folder,Path.GetFileName(file)));
                if(Path.GetFileName(file)=="default_mod.json")Read(doc.RootElement,"Default");
                else ReadGroup(doc.RootElement);
            }
        }
        return list.OrderBy(x=>x.Option).ThenBy(x=>x.GamePath).ToList();
        static JsonDocument ReadManifest(string file)
        {
            if(new FileInfo(file).Length>32_000_000)throw new InvalidDataException("Mod manifest too large.");
            return JsonDocument.Parse(File.ReadAllText(file));
        }
        static string Label(JsonElement e,string fallback)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty("Name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString()??fallback:fallback;
        void ReadGroup(JsonElement g)
        {
            if(g.ValueKind!=JsonValueKind.Object)return;
            var group=Label(g,"Group");
            if(g.TryGetProperty("Options",out var options)&&options.ValueKind==JsonValueKind.Array)
                foreach(var opt in options.EnumerateArray())Read(opt,group+" / "+Label(opt,"Option"));
            if(g.TryGetProperty("Containers",out var containers)&&containers.ValueKind==JsonValueKind.Array)
            {
                int index=0;
                foreach(var container in containers.EnumerateArray())
                    Read(container,group+" / Combination "+(++index)+" / "+Label(container,"Container"));
            }
        }
        void Read(JsonElement e,string label)
        {
            if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty("Files",out var files)||files.ValueKind!=JsonValueKind.Object)return;
            foreach(var map in files.EnumerateObject())
            {
                if(!GamePap(map.Name)||map.Value.ValueKind!=JsonValueKind.String)continue;
                var path=Under(folder,map.Value.GetString()!);
                if(File.Exists(path))list.Add(new(label,map.Name,path));
                if(list.Count>10000)throw new InvalidDataException("Too many animation mappings.");
            }
        }
    }
    // The local player's body timeline key identifies common PAPs by their exact
    // game path. Do not guess by filename, display name, or installed mod priority.
    internal static string? TimelinePap(string race,string key)
    {
        if(!Regex.IsMatch(race,@"^c[0-9]{4}$")||key.Length>180||
            !Regex.IsMatch(key,@"^[a-z0-9_]+(/[a-z0-9_]+)+$"))return null;
        var path="chara/human/"+race+"/animation/a0001/bt_common/"+key+".pap";
        return GamePap(path)?path:null;
    }
    internal static string AnimationFamily(string gamePath)
    {
        if(!GamePap(gamePath))return "";
        // Only the explicit start/loop/end naming convention forms a family.
        foreach(var suffix in new[]{"_start.pap","_loop.pap","_end.pap"})
            if(gamePath.EndsWith(suffix,StringComparison.Ordinal))return gamePath[..^suffix.Length];
        return gamePath;
    }
    internal static bool SameAnimation(string gamePath,string selected)
        =>GamePap(gamePath)&&GamePap(selected)&&AnimationFamily(gamePath)==AnimationFamily(selected);
    internal sealed record AutoAnimation(string ModKey,string GamePath);
    internal static AutoAnimation? DetectAnimation(string modRoot,IEnumerable<string> modKeys,IEnumerable<string> gamePaths,Func<string,string> resolve,Func<string,List<PapChoice>> read)
    {
        var keys=modKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found=new List<AutoAnimation>();
        foreach(var gamePath in gamePaths.Where(GamePap).Distinct(StringComparer.Ordinal))
        {
            string resolved=resolve(gamePath);
            if(string.IsNullOrEmpty(resolved)||!Path.IsPathFullyQualified(resolved))continue;
            string relative=Path.GetRelativePath(modRoot,resolved);
            var first=relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)[0];
            if(!keys.TryGetValue(first,out var key))continue;
            var folder=Under(modRoot,key);
            var actual=Path.GetFullPath(resolved);
            if(IsGeneratedToggleSource(folder,actual))continue;
            // Confirm the redirect is in the actual winner's own manifest.
            if(!read(folder).Any(x=>x.GamePath==gamePath&&Path.GetFullPath(x.LocalPath).Equals(actual,StringComparison.OrdinalIgnoreCase)))continue;
            found.Add(new AutoAnimation(key,gamePath));
        }
        // Two unrelated animations or two different winning mods are ambiguous.
        return found.Count>0&&found.All(x=>x.ModKey.Equals(found[0].ModKey,StringComparison.OrdinalIgnoreCase)&&SameAnimation(x.GamePath,found[0].GamePath))?found[0]:null;
    }
    internal static void Save(string output,string name,string gamePath,byte[] pap)=>Save(output,name,new Dictionary<string,byte[]>{{gamePath,pap}});
    internal static void Save(string output,string name,IReadOnlyDictionary<string,byte[]> animations)
    {
        if(animations.Count is <1 or >32)throw new InvalidDataException("Choose 1–32 animation files.");
        foreach(var (gamePath,pap) in animations)
        {
            if(!GamePap(gamePath))throw new InvalidDataException("Not a supported human animation path.");
            _=new InstantEdit.Services.Animations.AnimationPap(pap);
        }
        if(!output.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a .pmp filename.");
        var temporary=output+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var f=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write))
            using(var z=new ZipArchive(f,ZipArchiveMode.Create))
            {
                void Json(string path,object val){using var s=z.CreateEntry(path).Open();JsonSerializer.Serialize(s,val);}
                Json("meta.json",new{FileVersion=3,Name=name,Author="Local edit",Description="Pose offset override. Keep the original animation mod enabled at lower priority.",Version="1.0",Website="",ModTags=Array.Empty<string>(),Image="",DefaultPreferredItems=Array.Empty<string>()});
                var files=new Dictionary<string,string>(StringComparer.Ordinal);int i=0;
                foreach(var (gamePath,pap) in animations.OrderBy(x=>x.Key,StringComparer.Ordinal))
                {
                    var target=animations.Count==1?"animation/edited.pap":$"animation/edited_{++i:D3}.pap";
                    files.Add(gamePath,target);using var data=z.CreateEntry(target).Open();data.Write(pap);
                }
                Json("default_mod.json",new{Files=files,FileSwaps=new Dictionary<string,string>(),Manipulations=Array.Empty<object>()});
            }
            File.Move(temporary,output,false);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    internal static string? DialogFolder(string? path)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        try{return Path.IsPathFullyQualified(path)&&Directory.Exists(path)?Path.GetFullPath(path):null;}
        catch{return null;}
    }
    internal static byte[] ToggleManifest(string folder)
    {
        if(!Directory.Exists(folder)||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Choose a normal installed mod folder.");
        var path=Under(folder,"meta.json");
        if(!File.Exists(path)||new FileInfo(path).Length>32_000_000)throw new InvalidDataException("Missing or oversized mod metadata.");
        var bytes=File.ReadAllBytes(path);
        _=ParseToggleManifest(bytes);
        return bytes;
    }
    static JsonObject ParseToggleManifest(byte[] bytes)
    {
        var meta=JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')) as JsonObject
            ?? throw new InvalidDataException("Invalid mod metadata.");
        if(meta["FileVersion"]?.GetValue<int>()!=4||!Guid.TryParse(meta["Identifier"]?.GetValue<string>(),out var id)||id==Guid.Empty)
            throw new InvalidDataException("Add toggle requires a Penumbra v4 mod with a stable identifier. Reload the original mod in Penumbra first.");
        if(meta["Groups"]!=null&&meta["Groups"] is not JsonArray)throw new InvalidDataException("Invalid mod groups.");
        return meta;
    }
    internal static bool IsGeneratedToggleSource(string folder,string path)
    {
        var rel=Path.GetRelativePath(folder,path);
        return rel.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)[0].StartsWith("xivkit-livepose-",StringComparison.OrdinalIgnoreCase);
    }
    internal sealed record ToggleResult(string GroupName,string BackupPath);
    // Penumbra v4 loads groups in descending priority (reverse order for equal priorities).
    // Appending a one-option Multi group with a higher priority and default mask 0 gives
    // a real unchecked checkbox; the existing group's redirections are unchanged when off.
    // Only the explicitly selected mod metadata changes; all original PAPs remain untouched.
    internal static ToggleResult AddToggle(string folder,byte[] expectedManifest,string label,IReadOnlyDictionary<string,byte[]> animations,string backupRoot,Func<string?,bool> reload)
    {
        if(animations.Count is <1 or >32||animations.Values.Sum(x=>(long)x.Length)>64L*1024*1024)
            throw new InvalidDataException("Toggle requires 1-32 animation files, at most 64 MiB total.");
        foreach(var (gamePath,pap) in animations)
        {
            if(!GamePap(gamePath))throw new InvalidDataException("Not a supported human animation path.");
            _=new InstantEdit.Services.Animations.AnimationPap(pap);
        }
        label=label.Trim();
        if(label.Length is <1 or >140||label.Any(char.IsControl))throw new InvalidDataException("Choose a valid toggle name.");
        var metaPath=Under(folder,"meta.json");
        var before=ToggleManifest(folder);
        if(!before.SequenceEqual(expectedManifest))throw new IOException("The original mod changed during export. Refresh and try again.");
        var meta=ParseToggleManifest(before);
        var groups=meta["Groups"] as JsonArray;
        if(groups==null){groups=new JsonArray();meta["Groups"]=groups;}
        if(groups.Count>=256)throw new InvalidDataException("Too many mod groups.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int highest=0;
        foreach(var group in groups)
        {
            if(group is not JsonObject||group["Name"]?.GetValue<string>() is not string existing||!names.Add(existing))
                throw new InvalidDataException("Existing mod group names are invalid or ambiguous.");
            highest=Math.Max(highest,group["Priority"]?.GetValue<int>()??0);
        }
        if(highest==int.MaxValue)throw new InvalidDataException("Mod groups already use the highest possible priority.");
        string baseName=label.Contains("LivePose",StringComparison.OrdinalIgnoreCase)?label:"LivePose: "+label;
        string groupName=baseName;int suffix=2;
        while(names.Contains(groupName))groupName=baseName+" ("+(suffix++)+")";
        string tag=Guid.NewGuid().ToString("N"),relativeFolder="xivkit-livepose-"+tag;
        string generatedDir=Under(folder,relativeFolder),temporary=Under(folder,"xivkit-meta-"+tag+".tmp");
        if(Directory.Exists(generatedDir)||File.Exists(generatedDir)||File.Exists(temporary))throw new IOException("Generated path already exists. Try again.");
        var redirects=new JsonObject();var files=new List<(string Path,byte[] Data)>();int number=0;
        foreach(var (path,bytes) in animations.OrderBy(x=>x.Key,StringComparer.Ordinal))
        {
            string rel=relativeFolder+"/edited_"+(++number).ToString("D3",System.Globalization.CultureInfo.InvariantCulture)+".pap";
            redirects[path]=rel;files.Add((Under(folder,rel),bytes));
        }
        groups.Add(new JsonObject{["Type"]="Multi",["Id"]=Guid.NewGuid().ToString(),["Name"]=groupName,
            ["Description"]="Local LivePose edit of the selected animation configuration. Disable before changing the original animation options or creating another edit.",
            ["Priority"]=highest+1,["DefaultSettings"]=0,["Options"]=new JsonArray(new JsonObject{["Id"]=Guid.NewGuid().ToString(),["Name"]="Use LivePose",["Files"]=redirects})});
        meta["LastWrite"]=DateTime.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture);
        byte[] after=JsonSerializer.SerializeToUtf8Bytes(meta,new JsonSerializerOptions{WriteIndented=true});
        _=ParseToggleManifest(after);
        Directory.CreateDirectory(backupRoot);
        string backup=Path.Combine(backupRoot,tag+".meta.json");
        WriteNew(backup,before);
        bool committed=false,keepGenerated=false,restored=false;
        var created=new List<string>();
        try
        {
            Directory.CreateDirectory(generatedDir);
            foreach(var (path,bytes) in files){WriteNew(path,bytes);created.Add(path);}
            WriteNew(temporary,after);
            if(!ToggleManifest(folder).SequenceEqual(before))throw new IOException("The original mod changed during export. Refresh and try again.");
            File.Replace(temporary,metaPath,null);committed=true;keepGenerated=true;
            if(!reload(groupName))throw new IOException("Penumbra did not confirm the new toggle.");
            return new(groupName,backup);
        }
        catch(Exception ex)
        {
            if(committed)
            {
                try
                {
                    // Do not overwrite another edit made after the transaction.
                    if(!File.Exists(metaPath)||!File.ReadAllBytes(metaPath).SequenceEqual(after))
                        throw new IOException("Mod metadata changed after the reload; automatic rollback was not attempted.");
                    WriteNew(temporary,before);File.Replace(temporary,metaPath,null);restored=true;keepGenerated=false;
                    if(!reload(null))throw new IOException("Original metadata restored. Reload the mod manually in Penumbra.");
                }
                catch(Exception rollback){throw new IOException(ex.Message+" "+rollback.Message+" Original metadata backup: "+backup,ex);}
            }
            throw new IOException(ex.Message+(restored?" Original metadata restored.":"")+" Backup: "+backup,ex);
        }
        finally
        {
            // Delete only this transaction's files; never recursively delete an original mod.
            if(File.Exists(temporary))File.Delete(temporary);
            if(!keepGenerated)
            {
                foreach(var path in created)if(File.Exists(path))File.Delete(path);
                if(Directory.Exists(generatedDir)&&!Directory.EnumerateFileSystemEntries(generatedDir).Any())Directory.Delete(generatedDir);
            }
        }
        static void WriteNew(string path,byte[] bytes)
        {
            bool opened=false;
            try{using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);opened=true;stream.Write(bytes);stream.Flush(true);}
            catch{if(opened&&File.Exists(path))File.Delete(path);throw;}
        }
    }
}
