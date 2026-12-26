using System.Buffers.Binary;
using System.Text;
using System.Numerics;
using System.Security.Cryptography;

namespace JTweaks.Seam;

// Only standard skin.shpk sampler IDs. Face/body normal alpha has different meanings.
// Material editing is narrowly limited to verified tile and light-response constants.
public static class SeamMaterial
{
    public record Map(string Path,bool Dx11);
    public record Tile(float Index,Vector2 Scale,float Alpha);
    public record Maps(Map Color,Map? Normal,Map? Mask,string ParameterSignature)
    {
        public Tile? Pores { get; init; }
        public bool IsStandardBody { get; init; }
        public bool IsStandardFace { get; init; }
        public bool IsOrdinarySkinLighting { get; init; }
        public LightingSettings? Lighting { get; init; }
    }
    public record PoreMatch(Tile Settings,bool DensityMeasured);
    public record LightingSettings(Vector3? DiffuseColor,float? NormalScale)
    {
        public float? SsaoMask { get; init; }
        public float? SheenRate { get; init; }
        public float? SheenTintRate { get; init; }
        public float? SheenAperture { get; init; }
        public bool Available=>DiffuseColor is not null||NormalScale is not null||SsaoMask is not null||
            SheenRate is not null||SheenTintRate is not null||SheenAperture is not null;
    }
    public record LightingMatch(byte[] Bytes,int ChangedFields,int ComparedFields);
    public const uint SkinType=0x380CAED0,FaceSkin=0xF5673524,BodySkin=0x2BDB45F1;
    public const uint DiffuseColor=0x2C2A34DD,NormalScale=0xB5545FBB,ShaderId=0x59BDA0B1;
    public const uint SsaoMask=0xB7FA33E2,SheenRate=0x800EE35F,SheenTintRate=0x1F264897,SheenAperture=0xF490F76E;
    public const uint TileIndex=0x4255F2F4,TileScale=0x2E60B071,TileAlpha=0x12C6AC9F;
    static int U16(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static uint U32(byte[] b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
    static float F32(byte[] b,int at)=>BitConverter.Int32BitsToSingle((int)U32(b,at));
    static void WriteFloat(byte[] b,int at,float value)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at,4),BitConverter.SingleToInt32Bits(value));
    sealed record Table(int Values,int ValueSize,int Constants,int ConstantCount,bool IsBody);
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
        bool isBody=false,foundSkinType=false;
        for(int i=0;i<keys;i++)
        {
            int k=header+12+i*8;
            // Do not assume fur or emissive skin uses the same packed channels as ordinary skin.
            if(U32(b,k)==SkinType)
            {
                if(foundSkinType)return null;
                foundSkinType=true;
                var type=U32(b,k+4);
                if(type is not (FaceSkin or BodySkin))return null;
                isBody=type==BodySkin;
            }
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
        return color is null?null:new(values,valueSize,constantStart,constants,isBody);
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
    // These lighting parameters exist on both normal skin.shpk variants.
    // They were identified by their stable IDs and checked in standard game and
    // modded skin material tables. Unknown constants, mip bias, shader keys, alpha
    // thresholds, textures and tile properties are never copied. The entire
    // material can be affected, so this is optional and previewable.
    sealed record LightingOffsets(int Diffuse,int Normal,int Ssao,int Sheen,int SheenTint,int SheenAngle);
    static LightingOffsets LocateLighting(byte[] b,Table t)
    {
        var ranges=new List<(uint Id,int Offset,int Size)>();
        for(int i=0;i<t.ConstantCount;i++)
        {
            int p=t.Constants+8*i,offset=U16(b,p+4),size=U16(b,p+6);
            if(offset%4!=0||size<=0||size%4!=0||offset+size>t.ValueSize)
                throw new InvalidDataException("Malformed skin material constant.");
            ranges.Add((U32(b,p),offset,size));
        }
        int Find(uint id,int size)
        {
            var entries=ranges.Where(r=>r.Id==id).ToArray();
            if(entries.Length==0)return -1;
            if(entries.Length!=1||entries[0].Size!=size)
                throw new InvalidDataException("Ambiguous skin lighting constant.");
            var e=entries[0];
            if(ranges.Any(r=>r.Id!=id&&r.Offset<e.Offset+e.Size&&e.Offset<r.Offset+r.Size))
                throw new InvalidDataException("Overlapping skin material constants.");
            return t.Values+e.Offset;
        }
        var shader=Find(ShaderId,4);
        // Special material shader IDs (e.g. metallic skin) can reinterpret
        // lighting data; do not make standard-skin assumptions about them.
        if(shader<0||F32(b,shader)!=1)
            throw new InvalidDataException("Standard skin shader ID 1 was not explicitly verified.");
        return new(Find(DiffuseColor,12),Find(NormalScale,4),Find(SsaoMask,4),Find(SheenRate,4),Find(SheenTintRate,4),Find(SheenAperture,4));
    }
    static bool ValidLight(float v)=>float.IsFinite(v)&&v>=0&&v<=4;
    static LightingSettings ReadLighting(byte[] b,LightingOffsets o)
    {
        Vector3? diffuse=o.Diffuse<0?null:new Vector3(F32(b,o.Diffuse),F32(b,o.Diffuse+4),F32(b,o.Diffuse+8));
        float? normal=o.Normal<0?null:F32(b,o.Normal);
        if(diffuse is Vector3 v&&(!ValidLight(v.X)||!ValidLight(v.Y)||!ValidLight(v.Z))||
           normal is float n&&!ValidLight(n))
            throw new InvalidDataException("Unsupported skin lighting value.");
        float? Scalar(int offset,float minimum,float maximum)
        {
            if(offset<0)return null;
            float v=F32(b,offset);
            if(!float.IsFinite(v)||v<minimum||v>maximum)throw new InvalidDataException("Unsupported skin shading value.");
            return v;
        }
        return new(diffuse,normal){SsaoMask=Scalar(o.Ssao,0,1),SheenRate=Scalar(o.Sheen,0,4),
            SheenTintRate=Scalar(o.SheenTint,0,1),SheenAperture=Scalar(o.SheenAngle,.001f,4)};
    }
    static LightingSettings? TryReadLighting(byte[] b,Table t,out bool ordinary)
    {
        try
        {
            var values=ReadLighting(b,LocateLighting(b,t));ordinary=true;
            return values.Available?values:null;
        }
        catch(InvalidDataException){ordinary=false;return null;}
    }

    public static LightingMatch MatchLighting(byte[] target,byte[] reference)
    {
        var t=ReadTable(target,out _,out _,out _);var r=ReadTable(reference,out _,out _,out _);
        if(t is null||r is null)throw new InvalidDataException("Compatible standard skin materials are required.");
        var to=LocateLighting(target,t);var from=LocateLighting(reference,r);
        var a=ReadLighting(target,to);var b=ReadLighting(reference,from);
        var result=(byte[])target.Clone();
        int changed=0,compared=0;
        if(a.DiffuseColor is Vector3 av&&b.DiffuseColor is Vector3 bv)
        {
            compared++;
            if(av!=bv)
            {
                WriteFloat(result,to.Diffuse,bv.X);WriteFloat(result,to.Diffuse+4,bv.Y);WriteFloat(result,to.Diffuse+8,bv.Z);changed++;
            }
        }
        void CopyScalar(float? original,float? desired,int offset)
        {
            if(original is not float av||desired is not float bv)return;
            compared++;
            if(av!=bv){WriteFloat(result,offset,bv);changed++;}
        }
        CopyScalar(a.NormalScale,b.NormalScale,to.Normal);
        CopyScalar(a.SsaoMask,b.SsaoMask,to.Ssao);
        CopyScalar(a.SheenRate,b.SheenRate,to.Sheen);
        CopyScalar(a.SheenTintRate,b.SheenTintRate,to.SheenTint);
        CopyScalar(a.SheenAperture,b.SheenAperture,to.SheenAngle);
        return new(result,changed,compared);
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
        var lighting=TryReadLighting(b,t,out bool ordinary);
        return new(color,normal,mask,sig){Pores=tile is not null&&Valid(tile)?tile:null,IsStandardBody=t.IsBody,IsStandardFace=!t.IsBody,IsOrdinarySkinLighting=ordinary,Lighting=lighting};
    }
    public record AliasResult(byte[] Bytes,int Count);
    // A material can point at a texture shared by several face models (or even
    // races). Redirect only unique generated aliases in the selected material,
    // rather than changing the effective shared path for the entire collection.
    public static AliasResult AliasCorrectedFaceMaps(byte[] original,string material,IEnumerable<string> loaded,Dictionary<string,string> files,IEnumerable<string?> targets)
    {
        var parsed=Parse(original)??throw new InvalidDataException("Invalid face skin material.");
        if(!parsed.IsStandardFace)throw new InvalidDataException("Texture aliases require a face skin material.");
        var copy=(byte[])original.Clone();var loadedSet=loaded.ToHashSet(StringComparer.Ordinal);var mapTargets=targets.OfType<string>().ToHashSet(StringComparer.Ordinal);var pending=new List<(string Original,string Alias,string Dx,string File)>();
        foreach(var map in new[]{parsed.Color,parsed.Normal,parsed.Mask}.OfType<Map>())
        {
            var actual=LoadedPath(map,loadedSet);if(actual is null||!mapTargets.Contains(actual)||!files.TryGetValue(actual,out var generated))continue;
            string previous=map.Path;const string prefix="chara/xk_";int stemLength=previous.Length-prefix.Length-4;
            if(stemLength<8||!SafeAlias(previous))throw new InvalidDataException("A face texture cannot be isolated safely.");
            string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material+"|"+previous+"|"+Guid.NewGuid().ToString("N")))).ToLowerInvariant();
            string stem=(id+id+id+id)[..stemLength];string alias=prefix+stem+".tex",dx="chara/--"+alias[6..];
            if(!SeamModels.SafeGamePath(alias,".tex")||!SeamModels.SafeGamePath(dx,".tex")||loadedSet.Contains(alias)||loadedSet.Contains(dx)||files.ContainsKey(alias)||files.ContainsKey(dx)||pending.Any(x=>x.Alias==alias||x.Dx==dx))throw new InvalidDataException("Face texture alias collision.");
            var raw=Encoding.UTF8.GetBytes(previous);var replacement=Encoding.UTF8.GetBytes(alias);int o=copy.AsSpan().IndexOf(raw);
            if(raw.Length!=replacement.Length||o<0||o+raw.Length>=copy.Length||copy[o+raw.Length]!=0||copy.AsSpan(o+raw.Length).IndexOf(raw)>=0)throw new InvalidDataException("Face texture name is ambiguous.");
            replacement.CopyTo(copy,o);pending.Add((actual,alias,dx,generated));
        }
        if(mapTargets.Any(x=>files.ContainsKey(x)&&!pending.Any(y=>y.Original==x)))throw new InvalidDataException("A corrected face texture was not isolated.");
        if(Parse(copy) is not { IsStandardFace:true })throw new InvalidDataException("Aliased face material did not validate.");
        foreach(var (actual,alias,dx,generated) in pending){files.Remove(actual);files.Add(alias,generated);files.Add(dx,generated);}return new(copy,pending.Count);
        static bool SafeAlias(string s)=>SeamModels.SafeGamePath(s,".tex")&&s.LastIndexOf('/')>=0&&s.Length<=230;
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
