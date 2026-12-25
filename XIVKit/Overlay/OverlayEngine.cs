using System;
using System.IO;
using System.Collections.Generic;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JamsOverlayTool;

public readonly record struct Layer(string Path, bool Visible = true, int Opacity = 100)
{
    public bool FitDifferentAspectRatio { get; init; } = true;
    public string? NormalPath { get; init; }
    public EditLayout? Edit { get; init; }
    public bool BlendNormalBlue { get; init; } = true;
}

public static class OverlayEngine
{
    public const int Limit = 4096;
    public const int MaxLayers = 8;
    public const bool DefaultAllowSharedPreview = true;
    private static readonly byte[] Signature = [137,80,78,71,13,10,26,10];
    private static readonly Regex BodyColor = new(
        @"\Achara/(?:human/c[0-9]{4}/obj/body/b[0-9]{4}/texture/[a-z0-9_-]+_(?:base|d)|bibo_(?:mid|high|hroth|raen|xaela|viera|old_mid|old_raen|old_xaela)_base)\.tex\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static bool IsBodyColor(string path) => path.Length <= 200 && BodyColor.IsMatch(path);
    private static readonly Regex BodyNormal = new(
        @"\Achara/(?:human/c[0-9]{4}/obj/body/b[0-9]{4}/texture/[a-z0-9_-]+_(?:norm|n)|bibo_(?:mid|high|hroth|raen|xaela|viera|old_mid|old_raen|old_xaela)_norm)\.tex\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static bool IsMatchingNormal(string color, string normal)
    {
        if (!IsBodyColor(color) || normal.Length > 200 || !BodyNormal.IsMatch(normal)) return false;
        static string Family(string p)
        {
            string stem=p[..p.LastIndexOf('_')];
            int filename=stem.LastIndexOf('/')+1;
            return stem[..filename]+stem[filename..].TrimStart('-');
        }
        return string.Equals(Family(color),Family(normal),StringComparison.Ordinal);
    }

    public static bool IsBiboColor(string path) => path.StartsWith("chara/bibo_", StringComparison.Ordinal) && IsBodyColor(path);

    public static string PickScannedTarget(IReadOnlyList<string> targets)
    {
        if (targets.Count == 1) return targets[0];
        string bibo = "";
        foreach (var target in targets)
        {
            if (!IsBiboColor(target)) continue;
            if (bibo.Length != 0) return "";
            bibo = target;
        }
        return bibo;
    }

    public static Guid ValidatePreviewCollection(bool objectValid, Guid effective, Guid? defaultCollection,
        Guid? selfCollection, bool individualSet, bool allowShared)
    {
        if (!objectValid || effective == Guid.Empty)
            throw new InvalidOperationException("No active Penumbra collection was found for your character.");
        if (!allowShared && (effective == defaultCollection || (!individualSet && effective != selfCollection)))
            throw new InvalidOperationException("This is a Default or inherited collection. Tick 'Allow preview in Default or inherited collection' if you're okay with other characters using it showing the preview too.");
        return effective;
    }

    public static PngPixels LoadPng(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a local PNG file.");
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType == DriveType.Network) throw new InvalidDataException("Network paths aren't supported.");
        for (var entry = new FileInfo(path) as FileSystemInfo; entry != null; entry = entry switch
            { FileInfo f => f.Directory, DirectoryInfo d => d.Parent, _ => null })
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Choose a file outside linked or cloud-placeholder folders.");
        using var stream = File.OpenRead(path);
        if (stream.Length is < 33 or > 96 * 1024 * 1024)
            throw new InvalidDataException("PNG file is empty or over 96 MB.");
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(Signature) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..12]) != 13 ||
            !header[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("This isn't a PNG image.");
        uint w = BinaryPrimitives.ReadUInt32BigEndian(header[16..20]);
        uint h = BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
        if (w == 0 || h == 0 || w > Limit || h > Limit)
            throw new InvalidDataException("This prototype accepts PNGs up to 4096 × 4096.");
        stream.Position = 0;
        return PngPixels.Decode(stream,(int)w,(int)h);
    }

    private static byte Mix(byte below, byte above, int a) =>
        (byte)((below * (255 - a) + above * a + 127) / 255);

    public static void Composite(string basePath, IReadOnlyList<Layer> layers, string output)
    {
        CompositeMap(basePath,layers,output,false);
    }

    public static void CompositeNormals(string basePath,IReadOnlyList<Layer> layers,string output) =>
        CompositeMap(basePath,layers,output,true);

    public static void CompositeBaked(string basePath,IReadOnlyList<Layer> layers,string output,bool normals,UvBaker? baker,CancellationToken cancel=default)
        => CompositeMap(basePath,layers,output,normals,baker,cancel);

    private static void CompositeMap(string basePath,IReadOnlyList<Layer> layers,string output,bool normals,UvBaker? baker=null,CancellationToken cancel=default)
    {
        if (layers.Count > MaxLayers) throw new InvalidDataException("Maximum eight layers.");
        using var background = LoadPng(basePath);
        foreach (var layer in layers)
        {
            cancel.ThrowIfCancellationRequested();
            if (!layer.Visible || layer.Opacity <= 0) continue;
            string? source=normals?layer.NormalPath:layer.Path;
            if (string.IsNullOrEmpty(source)) continue;
            using var overlay = LoadPng(source);
            int opacity = Math.Clamp(layer.Opacity, 0, 100);
            bool transparent = false;
            for(int y=0;y<overlay.Height&&!transparent;y++)
                for(int x=0;x<overlay.Width;x++)
                    if(overlay[x,y].A!=255){transparent=true;break;}
            if (!transparent)
                throw new InvalidDataException($"{Path.GetFileName(source)} has no transparency. Export this layer with transparency around the design.");
            bool needsResize=overlay.Width!=background.Width || overlay.Height!=background.Height;
            if (needsResize && baker is null)
            {
                bool sameAspect = overlay.Width * background.Height == background.Width * overlay.Height;
                if (!sameAspect && !layer.FitDifferentAspectRatio)
                    throw new InvalidDataException($"{Path.GetFileName(source)} is {overlay.Width} x {overlay.Height}; the base is {background.Width} x {background.Height}. If they use the same body layout, tick 'Stretch to fit' on this layer and preview again.");
            }
            using var edited=layer.Edit is { Changed:true } layout?layout.Apply(overlay,normals):null;
            var sourcePixels=edited??overlay;
            using var resized=baker is not null?baker.Apply(sourcePixels,background.Width,background.Height,normals,cancel):needsResize?sourcePixels.Resize(background.Width,background.Height):null;
            var pixels=resized??sourcePixels;
            for(int y=0;y<background.Height;y++)
                for(int x=0;x<background.Width;x++)
                {
                    var incoming=pixels[x,y];
                    int a=(incoming.A*opacity+50)/100;
                    if(a==0) continue;
                    var old=background[x,y];
                    byte blue=!normals||layer.BlendNormalBlue?Mix(old.B,incoming.B,a):old.B;
                    background[x,y]=new Rgba32(Mix(old.R,incoming.R,a),Mix(old.G,incoming.G,a),blue,old.A);
                }
        }
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        background.Save(file);
    }

    public sealed record BakedTexture(UvBakeTarget Target,string ColorFile,string? NormalFile);

    public static void ExportBakedPack(IReadOnlyList<BakedTexture> textures,string output,string name)
    {
        if(textures.Count is <1 or >12 || File.Exists(output))throw new IOException("Choose a new local PMP filename.");
        var redirects=new Dictionary<string,string>(StringComparer.Ordinal);
        var entries=new List<(string Source,string Entry)>();
        for(int i=0;i<textures.Count;i++)
        {
            var t=textures[i];var target=t.Target;
            if(!IsBodyColor(target.Color) || (target.Normal is null)!=(t.NormalFile is null) ||
               (target.Normal is not null&&!IsMatchingNormal(target.Color,target.Normal)))
                throw new InvalidDataException("Invalid body color/normal pair.");
            string colorEntry=$"textures/uv-{i}-color.tex";
            if(!redirects.TryAdd(target.Color,colorEntry))throw new InvalidDataException("Duplicate body texture redirect.");
            entries.Add((t.ColorFile,colorEntry));
            if(target.Normal is not null && t.NormalFile is not null)
            {
                string normalEntry=$"textures/uv-{i}-normal.tex";
                if(!redirects.TryAdd(target.Normal,normalEntry))throw new InvalidDataException("Duplicate normal texture redirect.");
                entries.Add((t.NormalFile,normalEntry));
            }
        }
        // Stage beside the final pack; do not overwrite existing output or leave an incomplete PMP.
        string temp=Path.Combine(Path.GetDirectoryName(output)!,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
            using(var zip=new ZipArchive(file,ZipArchiveMode.Create))
            {
                void Write<T>(string entryName,T value)
                {
                    using var stream=zip.CreateEntry(entryName).Open();
                    JsonSerializer.Serialize(stream,value,new JsonSerializerOptions{WriteIndented=true});
                }
                Write("meta.json",new{FileVersion=3,Name=name,Author="Local edit",Description="Local multi-UV texture composite. Check the original artists' terms before sharing.",Version="1.0",Website="",ModTags=Array.Empty<string>(),Image="",DefaultPreferredItems=Array.Empty<string>()});
                Write("default_mod.json",new{Files=redirects,FileSwaps=new Dictionary<string,string>(),Manipulations=Array.Empty<object>()});
                foreach(var (source,entry) in entries)
                {
                    using var input=File.OpenRead(source);
                    if(input.Length==0)throw new IOException("A generated texture was empty.");
                    using var dest=zip.CreateEntry(entry,CompressionLevel.Fastest).Open();
                    input.CopyTo(dest);
                }
            }
            File.Move(temp,output,false);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    public static void ExportPack(string texturePath,string target,string output,string name,string note) =>
        ExportPack(texturePath,target,output,name,note,null,null);

    public static void ExportPack(string texturePath,string target,string output,string name,string note,
        string? normalPath,string? normalTarget)
    {
        if (!IsBodyColor(target)) throw new InvalidDataException("Choose a supported body color texture.");
        if ((normalPath is null)!=(normalTarget is null) || (normalTarget is not null && !IsMatchingNormal(target,normalTarget)))
            throw new InvalidDataException("The normal target must match the selected body color texture.");
        var files=new Dictionary<string,string>{{target,"textures/overlay.tex"}};
        if(normalTarget is not null) files.Add(normalTarget,"textures/normal.tex");
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        Write("meta.json", new { FileVersion=3, Name=name, Author="Local edit",
            Description=note, Version="1.0", Website="", ModTags=Array.Empty<string>(),
            Image="", DefaultPreferredItems=Array.Empty<string>() });
        Write("default_mod.json", new { Files=files,
            FileSwaps=new Dictionary<string,string>(), Manipulations=Array.Empty<object>() });
        CopyTexture(texturePath,"textures/overlay.tex");
        if(normalPath is not null) CopyTexture(normalPath,"textures/normal.tex");
        void CopyTexture(string path,string entryName)
        {
            using var data=File.OpenRead(path);
            using var entry=zip.CreateEntry(entryName,CompressionLevel.Fastest).Open();
            data.CopyTo(entry);
        }
        void Write<T>(string entryName,T value)
        {
            using var stream = zip.CreateEntry(entryName).Open();
            JsonSerializer.Serialize(stream,value,new JsonSerializerOptions{WriteIndented=true});
        }
    }
}