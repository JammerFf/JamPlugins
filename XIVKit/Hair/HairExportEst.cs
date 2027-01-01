using System.Text.Json;
using System.Text.RegularExpressions;


namespace JTweaks.Hair;

// Local private preview only. Unused installed and vanilla slots can still
// conflict on another computer, or with a subsequently imported mod.
internal static class HairExportEst
{
    static readonly Regex HairId=new(@"h(9[789][0-9]{2})(?:[^0-9]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static HashSet<ushort> Installed(string root,IEnumerable<string> keys,CancellationToken cancel)
    {
        if(!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(root)!).DriveType==DriveType.Network)
            throw new InvalidDataException("A local Penumbra mod root is required to check skeleton IDs.");
        for(DirectoryInfo? d=new(root);d!=null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked mod directories cannot be checked safely.");
        var ids=new HashSet<ushort>();long total=0;
        foreach(var key in keys)
        {
            cancel.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(key)||key.IndexOfAny(['\\','/'])>=0)throw new InvalidDataException("Invalid Penumbra mod directory.");
            string folder=Under(root,key);
            if(!Directory.Exists(folder))throw new InvalidDataException("A Penumbra mod changed while checking available skeleton IDs.");
            string meta=Under(folder,"meta.json");
            var version=Read(meta,true);
            if(version==4)continue; // consolidated v4 includes all groups/options
            if(version is <1 or >3)throw new InvalidDataException("An installed mod uses an unsupported manifest format; cannot check skeleton IDs.");
            foreach(var file in Directory.EnumerateFiles(folder,"*.json",SearchOption.TopDirectoryOnly))
            {
                var name=Path.GetFileName(file);
                if(name.Equals("default_mod.json",StringComparison.OrdinalIgnoreCase)||name.StartsWith("group_",StringComparison.OrdinalIgnoreCase))
                    Read(Under(folder,name),false);
            }
        }
        return ids;
        int Read(string file,bool metadata)
        {
            cancel.ThrowIfCancellationRequested();
            var size=new FileInfo(file).Length;total=checked(total+size);
            if(size<=0||size>64_000_000||total>512_000_000)throw new InvalidDataException("Installed mod metadata exceeds the skeleton ID check limit.");
            using var stream=File.OpenRead(file);using var doc=JsonDocument.Parse(stream);
            Visit(doc.RootElement);
            return metadata?doc.RootElement.GetProperty("FileVersion").GetInt32():0;
        }
        void Mark(string value)
        {
            foreach(Match m in HairId.Matches(value))ids.Add(ushort.Parse(m.Groups[1].Value));
        }
        void Visit(JsonElement e)
        {
            switch(e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach(var p in e.EnumerateObject())
                    {
                        Mark(p.Name);
                        if(p.Name.Equals("Entry",StringComparison.OrdinalIgnoreCase)&&p.Value.ValueKind==JsonValueKind.Number&&p.Value.TryGetUInt16(out var id)&&id>=9700&&id<=9999)ids.Add(id);
                        Visit(p.Value);
                    }
                    break;
                case JsonValueKind.Array:foreach(var child in e.EnumerateArray())Visit(child);break;
                case JsonValueKind.String:Mark(e.GetString()??"");break;
            }
        }
    }

    static string Under(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Contains(':'))throw new InvalidDataException("Invalid mod path.");
        var abs=Path.GetFullPath(Path.Combine(root,relative));
        var prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar;
        if(!abs.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Mod path escapes its folder.");
        for(var d=abs;d.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);d=Path.GetDirectoryName(d)!)
            if((File.Exists(d)||Directory.Exists(d))&&(File.GetAttributes(d)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked paths are not supported.");
        return abs;
    }
    internal static string[] Paths(ushort id)=>Enumerable.Range(1,18).SelectMany(r=>{
        string c=$"c{r*100+1:D4}",h=$"h{id:D4}";
        return new[]{$"chara/human/{c}/skeleton/hair/{h}/skl_{c}{h}.sklb",$"chara/human/{c}/skeleton/hair/{h}/phy_{c}{h}.phyb"};
    }).ToArray();

    internal static ushort Reserve(string dir,HashSet<ushort> occupied,Func<ushort,bool> external)
    {
        Directory.CreateDirectory(dir);
        for(DirectoryInfo? d=new(dir);d!=null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked reservation storage is unsupported.");
        int start=Random.Shared.Next(300);
        for(int i=0;i<300;i++)
        {
            ushort id=(ushort)(9700+(start+i)%300);
            string marker=Path.Combine(dir,$"{id}.reserved");
            if(occupied.Contains(id)||File.Exists(marker)||external(id))continue;
            try{using var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write);return id;}
            catch(IOException) when(File.Exists(marker)){}
        }
        throw new InvalidDataException("No unused local experimental hair skeleton IDs were found.");
    }
}
