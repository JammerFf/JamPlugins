using System.Buffers.Binary;
using System.Text;
using System.Numerics;
using System.Security.Cryptography;

namespace JTweaks.Seam;

// Only standard skin.shpk sampler IDs. Face/body normal alpha has different meanings.
// Material editing is narrowly limited to the three verified tile-detail constants.
public static class SeamMaterial
{
    public record Map(string Path,bool Dx11);
    public record Tile(float Index,Vector2 Scale,float Alpha);
    public record Maps(Map Color,Map? Normal,Map? Mask,string ParameterSignature)
    {
        public Tile? Pores { get; init; }
    }
    public record PoreMatch(Tile Settings,bool DensityMeasured);
    public const uint TileIndex=0x4255F2F4,TileScale=0x2E60B071,TileAlpha=0x12C6AC9F;
    static int U16(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static uint U32(byte[] b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
    static float F32(byte[] b,int at)=>BitConverter.Int32BitsToSingle((int)U32(b,at));
    static void WriteFloat(byte[] b,int at,float value)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at,4),BitConverter.SingleToInt32Bits(value));
    sealed record Table(int Values,int ValueSize,int Constants,int ConstantCount);
    sealed record TileOffsets(int Index,int Scale,int Alpha);

    static Table? ReadTable(byte[] b,out Map? color,out Map? normal,out Map? mask)
    {
        color=normal=mask=null;
        if(b.Length is <28 or >65535||U16(b,4)!=b.Length)throw new InvalidDataException("Invalid material length.");
        int n=b[12],strings=U16(b,8),table=16+4*(n+b[13]+b[14]),end=table+strings;
        if(n is <1 or >32||end>b.Length)throw new InvalidDataException("Invalid material texture table.");
        string Read(int offset)
        {
            if(offset<0||offset>=strings)throw new InvalidDataException("Invalid material string.");
            int stop=Array.IndexOf(b,(byte)0,table+offset,strings-offset);
            if(stop<0)throw new InvalidDataException("Invalid material string.");
            return Encoding.UTF8.GetString(b,table+offset,stop-table-offset).ToLowerInvariant();
        }
        if(Read(U16(b,10))!="skin.shpk")return null;
        int header=checked(end+b[15]+U16(b,6));
        if(header+12>b.Length)throw new InvalidDataException("Invalid skin shader data.");
        int valueSize=U16(b,header),keys=U16(b,header+2),constants=U16(b,header+4),samplers=U16(b,header+6);
        int constantStart=checked(header+12+8*keys),start=checked(constantStart+8*constants),values=checked(start+12*samplers);
        if(samplers>64||constants>512||values+valueSize>b.Length)throw new InvalidDataException("Invalid skin sampler table.");
        for(int i=0;i<keys;i++)
        {
            int k=header+12+i*8;
            // Do not assume fur or emissive skin uses the same packed channels as ordinary skin.
            if(U32(b,k)==0x380CAED0&&U32(b,k+4) is not (0xF5673524 or 0x2BDB45F1))return null;
        }
        Map? Find(uint sampler)
        {
            var indices=Enumerable.Range(0,samplers).Where(i=>U32(b,start+i*12)==sampler).ToArray();
            if(indices.Length!=1)return null;
            int index=b[start+12*indices[0]+8];if(index>=n)throw new InvalidDataException("Invalid skin sampler index.");
            var path=Read(U16(b,16+4*index));
            return SeamModels.SafeGamePath(path,".tex")?new(path,(U16(b,18+4*index)&0x8000)!=0):null;
        }
        color=Find(0x115306BE);normal=Find(0x0C5EC1F1);mask=Find(0x8A4E82B6);
        return color is null?null:new(values,valueSize,constantStart,constants);
    }

    static TileOffsets? Locate(byte[] b,Table t)
    {
        var ranges=new List<(uint Id,int Offset,int Size)>();
        for(int i=0;i<t.ConstantCount;i++)
        {
            int p=t.Constants+8*i,offset=U16(b,p+4),size=U16(b,p+6);
            if(offset%4!=0||size<=0||size%4!=0||offset+size>t.ValueSize)return null;
            ranges.Add((U32(b,p),offset,size));
        }
        int Find(uint id,int size)
        {
            var entries=ranges.Where(r=>r.Id==id).ToArray();
            if(entries.Length!=1||entries[0].Size!=size)return -1;
            var e=entries[0];
            // Refuse shared/overlapping storage: never modify an unrelated parameter.
            if(ranges.Any(r=>r.Id!=id&&r.Offset<e.Offset+e.Size&&e.Offset<r.Offset+r.Size))return -1;
            return t.Values+e.Offset;
        }
        int index=Find(TileIndex,4),scale=Find(TileScale,8),alpha=Find(TileAlpha,4);
        return index>=0&&scale>=0&&alpha>=0?new(index,scale,alpha):null;
    }
    static bool Valid(Tile t)=>float.IsFinite(t.Index)&&t.Index>=0&&t.Index<=63&&t.Index==MathF.Truncate(t.Index)&&
        float.IsFinite(t.Scale.X)&&float.IsFinite(t.Scale.Y)&&t.Scale.X>=0&&t.Scale.Y>=0&&t.Scale.X<=4096&&t.Scale.Y<=4096&&
        float.IsFinite(t.Alpha)&&t.Alpha>=0&&t.Alpha<=16;
    static Tile ReadTile(byte[] b,TileOffsets o)=>new(F32(b,o.Index),new(F32(b,o.Scale),F32(b,o.Scale+4)),F32(b,o.Alpha));

    public static Maps? Parse(byte[] b)
    {
        var t=ReadTable(b,out var color,out var normal,out var mask);if(t is null||color is null)return null;
        var sig=Convert.ToHexString(SHA256.HashData(b.AsSpan(t.Values,t.ValueSize)));
        var offsets=Locate(b,t);var tile=offsets is null?null:ReadTile(b,offsets);
        return new(color,normal,mask,sig){Pores=tile is not null&&Valid(tile)?tile:null};
    }
    public static byte[] PatchTile(byte[] b,Tile desired)
    {
        if(!Valid(desired))throw new InvalidDataException("Invalid tile detail settings.");
        var t=ReadTable(b,out _,out _,out _);var o=t is null?null:Locate(b,t);
        if(o is null||!Valid(ReadTile(b,o)))throw new InvalidDataException("The selected skin does not have supported tile settings.");
        var result=(byte[])b.Clone();
        WriteFloat(result,o.Index,desired.Index);WriteFloat(result,o.Scale,desired.Scale.X);
        WriteFloat(result,o.Scale+4,desired.Scale.Y);WriteFloat(result,o.Alpha,desired.Alpha);
        return result;
    }

    // UV gradient magnitude per metre times shader scale is effective detail density.
    // Use independent U/V median ratios from paired mesh points; avoid copying raw scale
    // values across differently laid-out UV islands. This remains an approximation for deformed meshes.
    public static PoreMatch MatchPores(Tile target,Tile reference,SeamModels.Ring ring,bool editFace,Vector2 multiplier)
    {
        if(!Valid(target)||!Valid(reference)||!float.IsFinite(multiplier.X)||!float.IsFinite(multiplier.Y)||
            multiplier.X<.25f||multiplier.X>4||multiplier.Y<.25f||multiplier.Y>4)
            throw new InvalidDataException("Invalid pore density settings.");
        var ratios=new List<Vector2>();
        foreach(var point in ring.Points)
        {
            var to=editFace?point.FaceDensity:point.BodyDensity;var from=editFace?point.BodyDensity:point.FaceDensity;
            if(to.X<=0||to.Y<=0||from.X<=0||from.Y<=0)continue;
            var r=from/to;
            if(float.IsFinite(r.X)&&float.IsFinite(r.Y)&&r.X is >=.0625f and <=16&&r.Y is >=.0625f and <=16)ratios.Add(r);
        }
        bool measured=ratios.Count>=4;
        Vector2 scale=target.Scale;
        if(measured)
        {
            float Median(Func<Vector2,float> f){var a=ratios.Select(f).Order().ToArray();return (a[(a.Length-1)/2]+a[a.Length/2])*.5f;}
            scale=reference.Scale*new Vector2(Median(r=>r.X),Median(r=>r.Y));
        }
        scale=Vector2.Clamp(scale*multiplier,new(.1f),new(4096));
        return new(new(reference.Index,scale,reference.Alpha),measured);
    }

    public static string? LoadedPath(Map? map,IEnumerable<string> paths)
    {
        if(map is null)return null;
        string p=map.Path;int slash=p.LastIndexOf('/')+1;string dx=p[..slash]+"--"+p[slash..];
        bool plain=paths.Contains(p,StringComparer.Ordinal),prefixed=paths.Contains(dx,StringComparer.Ordinal);
        if(plain&&prefixed)return map.Dx11?dx:p;
        return plain?p:prefixed?dx:null;
    }
}
