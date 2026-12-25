// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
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
}
