using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;

namespace JTweaks.Seam;

// Only standard skin.shpk sampler IDs. Face/body normal alpha has different meanings;
// no alpha, shader keys, or whole-material constants are copied by this prototype.
public static class SeamMaterial
{
    public record Map(string Path,bool Dx11);
    public record Maps(Map Color,Map? Normal,Map? Mask,string ParameterSignature);
    static int U16(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static uint U32(byte[] b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
    public static Maps? Parse(byte[] b)
    {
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
        int start=checked(header+12+8*keys+8*constants),values=checked(start+12*samplers);
        if(samplers>64||values+valueSize>b.Length)throw new InvalidDataException("Invalid skin sampler table.");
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
        var color=Find(0x115306BE);if(color is null)return null;
        var sig=Convert.ToHexString(SHA256.HashData(b.AsSpan(values,valueSize)));
        return new(color,Find(0x0C5EC1F1),Find(0x8A4E82B6),sig);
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
