using System.Buffers.Binary;
using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace JamsOverlayTool;

public enum BodyUv { Bibo, Gen3, Gen2 }

public sealed record UvBakeTarget(BodyUv Layout, string Color, string? Normal);

/// <summary>Read just the material's declared texture paths. Never loads model geometry or changes the material.</summary>
public static class BodyUvMaterials
{
    private static readonly Regex Material = new(@"\Achara/human/c(?:02|04|06|08|10|12|14|16|18)01/obj/body/b[0-9]{4}/material/v[0-9]{4}/mt_c[0-9]{4}b[0-9]{4}_(?:a|b|bibo|eve)\.mtrl\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static BodyUv SourceFromIndex(int index) => index switch { 0 => BodyUv.Bibo, 1 => BodyUv.Gen3, 2 => BodyUv.Gen2, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    public static bool IsSupported(string path) => path.Length <= 200 && Material.IsMatch(path);
    public static BodyUv Layout(string path) => path.EndsWith("_bibo.mtrl") ? BodyUv.Bibo :
        path.EndsWith("_a.mtrl") ? BodyUv.Gen2 : BodyUv.Gen3;

    public static string[] TexturePaths(byte[] bytes)
    {
        if(bytes.Length < 16 || bytes.Length > 65535) throw new InvalidDataException("Invalid body material size.");
        var span=bytes.AsSpan();
        int fileSize=BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);
        int strings=BinaryPrimitives.ReadUInt16LittleEndian(span[8..]);
        int count=span[12], entries=count+span[13]+span[14];
        int table=16+4*entries;
        if(fileSize!=bytes.Length || count<1 || count>32 || table+strings>bytes.Length)
            throw new InvalidDataException("Invalid body material texture table.");
        var result=new List<string>();
        for(int i=0;i<count;i++)
        {
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(span[(16+4*i)..]);
            if(offset>=strings) throw new InvalidDataException("Invalid body material texture offset.");
            var text=span.Slice(table+offset,strings-offset);
            int end=text.IndexOf((byte)0);
            if(end<0) throw new InvalidDataException("Unterminated body material texture path.");
            var path=Encoding.UTF8.GetString(text[..end]).ToLowerInvariant();
            if(path.Length>0) result.Add(path);
        }
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Discover siblings only from a worn material that actually names the chosen color, and only valid texture pairs.</summary>
    public static IReadOnlyList<UvBakeTarget> Discover(string selected, IEnumerable<string> wornMaterials,
        Func<string,byte[]?> readMaterial, Func<string,bool> exists, bool normals)
    {
        var roots=new HashSet<string>(StringComparer.Ordinal);
        var known=new Dictionary<string,string[]>(StringComparer.Ordinal);
        string[]? Paths(string key)
        {
            if(known.TryGetValue(key,out var cached)) return cached;
            byte[]? b=readMaterial(key);
            if(b is null) return null;
            var paths=TexturePaths(b);
            known.Add(key,paths);
            return paths;
        }
        foreach(var m in wornMaterials.Where(IsSupported).Distinct().Take(32))
        {
            var paths=Paths(m);
            if(paths?.Contains(selected,StringComparer.Ordinal)==true)
                roots.Add(m[..m.LastIndexOf('_')]);
        }
        if(roots.Count==0)
            throw new InvalidOperationException("Couldn't identify the selected skin's body material. Scan a worn skin with a supported female body layout (Bibo+, Gen3 or Gen2).");
        if(roots.Count>8) throw new InvalidOperationException("Too many different body materials. Select a simpler outfit and scan again.");
        var targets=new List<UvBakeTarget>();
        foreach(var root in roots.Order(StringComparer.Ordinal))
            foreach(var suffix in new[]{"_bibo.mtrl","_a.mtrl","_b.mtrl","_eve.mtrl"})
            {
                string m=root+suffix;
                var paths=Paths(m);
                if(paths is null) continue;
                var colors=paths.Where(OverlayEngine.IsBodyColor).Where(exists).ToArray();
                if(colors.Length!=1) continue;
                var color=colors[0]; var normalPaths=paths.Where(x=>OverlayEngine.IsMatchingNormal(color,x)).Where(exists).ToArray();
                if(normals&&normalPaths.Length!=1) continue;
                var target=new UvBakeTarget(Layout(m),color,normals?normalPaths[0]:null);
                if(!targets.Contains(target)) targets.Add(target);
            }
        var groups=targets.GroupBy(x=>x.Color,StringComparer.Ordinal).ToArray();
        if(groups.Any(g=>g.Count()!=1)) throw new InvalidOperationException("A texture is shared by incompatible body materials. Cannot safely bake those layouts.");
        if(targets.Where(t=>t.Normal is not null).GroupBy(t=>t.Normal,StringComparer.Ordinal).Any(g=>g.Count()>1))
            throw new InvalidOperationException("Body layouts share a normal texture. Cannot safely bake incompatible normal redirects.");
        if(targets.Count>12) throw new InvalidOperationException("Too many body texture targets for a single bake.");
        _=targets.SingleOrDefault(x=>x.Color==selected)
            ?? throw new InvalidOperationException("The selected skin has no usable color/normal pair.");
        return targets.OrderByDescending(x=>x.Color==selected).ThenBy(x=>x.Layout).ThenBy(x=>x.Color,StringComparer.Ordinal).ToArray();
    }
}

/// <summary>Verified immutable MIT map data from LooseTextureCompilerCore, as distributed by Proteus.</summary>
public sealed class UvMapData
{
    public const int MapSize=4096;
    public const long MapBytes=134217960;
    private const string BaseUrl="https://github.com/solona-m/proteus/releases/download/uvmaps-v1/";
    public const string BiboToGen3Name="bibo_to_gen3_transfer.tif";
    public const string Gen3ToBiboName="gen3_to_bibo_transfer.tif";
    public const string BiboToGen3Sha="155E736DDFB78448552968CDAC7CD32F76012C83D5488058387E9FC53BD61CBA";
    public const string Gen3ToBiboSha="1EC0280896CDD9B496DD5F76691EBBDBF1309229256F9126DF5EE155BEDBB946";
    private readonly uint[] coordinates;
    private readonly byte[] valid;
    public int Width { get; }
    public int Height { get; }

    public UvMapData(int width,int height,uint[] coordinates,byte[] valid)
    {
        if(width<1||height<1||width>MapSize||height>MapSize||coordinates.Length!=width*height||valid.Length!=coordinates.Length)
            throw new ArgumentException("Invalid UV map dimensions.");
        this.coordinates=coordinates;this.valid=valid;Width=width;Height=height;
    }
    public bool TrySample(float x,float y,out Vector2 uv)
    {
        int ix=Math.Clamp((int)(x*Width),0,Width-1), iy=Math.Clamp((int)(y*Height),0,Height-1);
        int i=iy*Width+ix;
        uint c=coordinates[i];
        uv=new Vector2((c>>16)/65535f,(c&65535)/65535f);
        return valid[i]!=0;
    }
    private static (string Name,string Sha) Spec(BodyUv from,BodyUv to)
    {
        if(from==BodyUv.Bibo && to==BodyUv.Gen3) return (BiboToGen3Name,BiboToGen3Sha);
        if(from==BodyUv.Gen3 && to==BodyUv.Bibo) return (Gen3ToBiboName,Gen3ToBiboSha);
        throw new ArgumentException("Unsupported transfer map direction.");
    }
    // Both published, SHA-256-pinned files have the same big-endian, single-strip RGBA16 TIFF layout.
    // Read only the pinned data; never interpret an arbitrary TIFF or execute downloaded code.
    public static UvMapData ReadVerified(string path,BodyUv from,BodyUv to,CancellationToken cancel=default)
    {
        var spec=Spec(from,to);
        using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(s.Length!=MapBytes || !Convert.ToHexString(SHA256.HashData(s)).Equals(spec.Sha,StringComparison.Ordinal))
            throw new InvalidDataException("UV transfer map failed size or SHA-256 verification.");
        cancel.ThrowIfCancellationRequested();
        s.Position=0;Span<byte> header=stackalloc byte[8];s.ReadExactly(header);
        if(!header.SequenceEqual(new byte[]{0x4d,0x4d,0,42,8,0,0,8})) throw new InvalidDataException("Unsupported UV map format.");
        var coords=new uint[MapSize*MapSize];var valid=new byte[coords.Length];var row=new byte[MapSize*8];
        for(int y=0;y<MapSize;y++)
        {
            cancel.ThrowIfCancellationRequested();s.ReadExactly(row);
            for(int x=0;x<MapSize;x++)
            {
                int i=y*MapSize+x,p=x*8;
                coords[i]=BinaryPrimitives.ReadUInt32BigEndian(row.AsSpan(p,4));
                valid[i]=(byte)(BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(p+6,2))!=0?1:0);
            }
        }
        return new UvMapData(MapSize,MapSize,coords,valid);
    }
    public static async Task<UvMapData> GetAsync(string cache,string? proteusMaps,BodyUv from,BodyUv to,
        CancellationToken cancel)
    {
        var spec=Spec(from,to);
        // Existing Proteus assets are optional and used read-only. No plugin dependency.
        string own=Path.Combine(cache,spec.Name);
        foreach(var path in new[]{own,proteusMaps is null?null:Path.Combine(proteusMaps,spec.Name)})
        {
            if(path is null||!File.Exists(path))continue;
            try{return await Task.Run(()=>ReadVerified(path,from,to,cancel),cancel);}
            catch(InvalidDataException){}
            catch(IOException){}
        }
        Directory.CreateDirectory(cache);
        string temp=Path.Combine(cache,Guid.NewGuid().ToString("N")+".download");
        try
        {
            using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(5)};
            using var response=await client.GetAsync(BaseUrl+spec.Name,HttpCompletionOption.ResponseHeadersRead,cancel);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long n && n!=MapBytes)throw new IOException("Unexpected UV map download size.");
            using(var src=await response.Content.ReadAsStreamAsync(cancel))
            using(var dst=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buf=new byte[128*1024];long total=0;int got;
                while((got=await src.ReadAsync(buf,cancel))!=0)
                {
                    total+=got;if(total>MapBytes)throw new IOException("UV map download exceeded its expected size.");
                    await dst.WriteAsync(buf.AsMemory(0,got),cancel);
                }
                if(total!=MapBytes)throw new IOException("Incomplete UV map download.");
            }
            var map=await Task.Run(()=>ReadVerified(temp,from,to,cancel),cancel);
            // Replace only our own cached filename; the verified file is never executed.
            File.Move(temp,own,true);
            return map;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

public sealed class UvBaker(BodyUv from,BodyUv to,UvMapData? map,bool keepLeft=false)
{
    public static (BodyUv From,BodyUv To)? RequiredMap(BodyUv from,BodyUv to)
    {
        var a=from==BodyUv.Gen2?BodyUv.Bibo:from;
        var b=to==BodyUv.Gen2?BodyUv.Bibo:to;
        return a==b?null:(a,b);
    }

    // Map destination coordinate to source coordinate, preserving the meaning of each body layout.
    public bool TrySource(float x,float y,out Vector2 uv)
    {
        uv=new(x,y);
        if(from==to)return true;
        if(to==BodyUv.Gen2)uv.X=keepLeft?.5f-x*.5f:.5f+x*.5f;
        if(RequiredMap(from,to)!=null)
        {
            if(map is null)throw new InvalidOperationException("Required UV transfer map is missing.");
            if(!map.TrySample(uv.X,uv.Y,out uv))return false;
        }
        if(from==BodyUv.Gen2)uv.X=MathF.Abs(uv.X*2-1);
        return true;
    }

    private static byte Byte(float value)=>(byte)Math.Clamp((int)MathF.Round(value),0,255);
    private static Rgba32 Sample(PngPixels src, Vector2 uv)
    {
        float x=Math.Clamp(uv.X*src.Width-.5f,0,src.Width-1), y=Math.Clamp(uv.Y*src.Height-.5f,0,src.Height-1);
        int x0=(int)x,y0=(int)y,x1=Math.Min(x0+1,src.Width-1),y1=Math.Min(y0+1,src.Height-1);
        float fx=x-x0,fy=y-y0;
        var p0=src[x0,y0];var p1=src[x1,y0];var p2=src[x0,y1];var p3=src[x1,y1];
        float w0=(1-fx)*(1-fy)*p0.A,w1=fx*(1-fy)*p1.A,w2=(1-fx)*fy*p2.A,w3=fx*fy*p3.A;
        float a=w0+w1+w2+w3;
        if(a<=0)return default;
        return new Rgba32(Byte((w0*p0.R+w1*p1.R+w2*p2.R+w3*p3.R)/a),
            Byte((w0*p0.G+w1*p1.G+w2*p2.G+w3*p3.G)/a),
            Byte((w0*p0.B+w1*p1.B+w2*p2.B+w3*p3.B)/a),Byte(a));
    }

    private bool Direction(float x,float y,Vector2 center,float dx,float dy,out Vector2 direction)
    {
        // Never differentiate across UV seams. One-sided differences are permitted.
        bool a=TrySource(Math.Clamp(x+dx,0,1),Math.Clamp(y+dy,0,1),out var f);
        bool b=TrySource(Math.Clamp(x-dx,0,1),Math.Clamp(y-dy,0,1),out var r);
        var forward=f-center;var back=center-r;
        bool goodF=a&&forward.LengthSquared() is >1e-12f and <.0004f;
        bool goodB=b&&back.LengthSquared() is >1e-12f and <.0004f;
        direction=goodF&&goodB?forward+back:goodF?forward:goodB?back:Vector2.Zero;
        if(direction.LengthSquared()<1e-12f)return false;
        direction=Vector2.Normalize(direction);return true;
    }

    public PngPixels Apply(PngPixels source,int width,int height,bool normal,CancellationToken cancel=default)
    {
        if(from==to)throw new InvalidOperationException("Identity must use the existing compositor.");
        var result=new PngPixels(width,height,default);
        try
        {
            for(int y=0;y<height;y++)
            {
                cancel.ThrowIfCancellationRequested();
                float v=(y+.5f)/height;
                for(int x=0;x<width;x++)
                {
                    float u=(x+.5f)/width;
                    if(!TrySource(u,v,out var uv))continue;
                    var p=Sample(source,uv);if(p.A==0)continue;
                    if(normal)
                    {
                        // Approximate local tangent orientation from the UV map. Reflect/rotate RG,
                        // preserve blue and coverage. At unknown seam orientation preserve the target normal.
                        if(!Direction(u,v,uv,1f/width,0,out var axisX)||!Direction(u,v,uv,0,1f/height,out var axisY))continue;
                        float det=axisX.X*axisY.Y-axisX.Y*axisY.X;
                        if(MathF.Abs(det)<.1f)continue;
                        // Orthogonalize the axes to avoid magnifying a normal when UV texels stretch.
                        axisY=new Vector2(-axisX.Y,axisX.X)*MathF.Sign(det);
                        var slope=new Vector2(p.R-128f,p.G-128f);
                        p=new Rgba32(Byte(128+Vector2.Dot(slope,axisX)),Byte(128+Vector2.Dot(slope,axisY)),p.B,p.A);
                    }
                    result[x,y]=p;
                }
            }
            return result;
        }
        catch{result.Dispose();throw;}
    }
}
