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
    internal static List<PapChoice> List(string folder)
    {
        var list=new List<PapChoice>();
        foreach(var file in Directory.EnumerateFiles(folder,"*.json",SearchOption.TopDirectoryOnly).Where(x=>Path.GetFileName(x)=="default_mod.json"||Path.GetFileName(x).StartsWith("group_",StringComparison.OrdinalIgnoreCase)).Take(500))
        {
            if(new FileInfo(file).Length>8_000_000)throw new InvalidDataException("Mod manifest too large.");
            using var doc=JsonDocument.Parse(File.ReadAllText(file));
            var obj=doc.RootElement;
            if(Path.GetFileName(file)=="default_mod.json") Read(obj,"Default");
            else if(obj.TryGetProperty("Options",out var options)&&options.ValueKind==JsonValueKind.Array)
            {
                string group=obj.TryGetProperty("Name",out var g)?g.GetString()??"Group":"Group";
                foreach(var opt in options.EnumerateArray()) Read(opt,group+" / "+(opt.TryGetProperty("Name",out var n)?n.GetString(): "Option"));
            }
            void Read(JsonElement e,string label)
            {
                if(!e.TryGetProperty("Files",out var files)||files.ValueKind!=JsonValueKind.Object)return;
                foreach(var map in files.EnumerateObject())
                {
                    if(!GamePap(map.Name) || map.Value.ValueKind!=JsonValueKind.String)continue;
                    var path=Under(folder,map.Value.GetString()!);
                    if(File.Exists(path))list.Add(new(label,map.Name,path));
                    if(list.Count>10000)throw new InvalidDataException("Too many animation mappings.");
                }
            }
        }
        return list.OrderBy(x=>x.Option).ThenBy(x=>x.GamePath).ToList();
    }
    internal static void Save(string output,string name,string gamePath,byte[] pap)
    {
        if(!GamePap(gamePath))throw new InvalidDataException("Not a supported human animation path.");
        _=new InstantEdit.Services.Animations.AnimationPap(pap);
        if(!output.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a .pmp filename.");
        var temporary=output+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var f=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write))
            using(var z=new ZipArchive(f,ZipArchiveMode.Create))
            {
                void Json(string path,object val){using var s=z.CreateEntry(path).Open();JsonSerializer.Serialize(s,val);}
                Json("meta.json",new{FileVersion=3,Name=name,Author="Local edit",Description="Pose offset override. Keep the original animation mod enabled at lower priority.",Version="1.0",Website="",ModTags=Array.Empty<string>(),Image="",DefaultPreferredItems=Array.Empty<string>()});
                Json("default_mod.json",new{Files=new Dictionary<string,string>{{gamePath,"animation/edited.pap"}},FileSwaps=new Dictionary<string,string>(),Manipulations=Array.Empty<object>()});
                using var data=z.CreateEntry("animation/edited.pap").Open();data.Write(pap);
            }
            File.Move(temporary,output,false);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}
