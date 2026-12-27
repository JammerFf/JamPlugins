using System.IO.Compression;
using System.Security.Cryptography;

namespace JTweaks.Hair;

// Only the matching upstream bundled assembly, never a generic file replacement.
// This helper is called after a verified user-initiated Simple Heels unload.
internal static class HairPatchFile
{
    internal const string Version="0.11.1.14";
    internal const string OriginalHash="437DC0D8D3F2F524A12345B616F87DBB8D87E8F7858D3CD131C93C6C7AE32293";
    internal const string PatchHash="07F188DAC5240ED197380D06E93A1388D7B547BAA471712076F9819656969A81";
    internal const string Resource="XIVKit.Hair.LivePoseFilter.0.11.1.14.gz";
    internal const int PatchSize=2708480;
    internal static string Hash(string path)
    {
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    internal static string Target(string roaming)=>Path.Combine(roaming,"XIVLauncher","installedPlugins","SimpleHeels",Version,"LivePose.dll");
    internal static string Backup(string local)=>Path.Combine(local,"XIVKit LivePose Test","Original "+Version,"LivePose.dll");
    internal static byte[] ReadPayload(Stream source)
    {
        using var gzip=new GZipStream(source,CompressionMode.Decompress,true);
        byte[] bytes=new byte[PatchSize];int total=0;
        while(total<bytes.Length){int n=gzip.Read(bytes,total,bytes.Length-total);if(n==0)break;total+=n;}
        if(total!=PatchSize||gzip.ReadByte()!=-1||Convert.ToHexString(SHA256.HashData(bytes))!=PatchHash)
            throw new InvalidDataException("Bundled LivePose patch failed verification.");
        return bytes;
    }
    internal static string Apply(string roaming,string local,bool restore,Func<bool> safe,Func<Stream> payload)
    {
        if(!safe())throw new InvalidOperationException("Simple Heels is not confirmed unloaded.");
        string target=Path.GetFullPath(Target(roaming));string backup=Path.GetFullPath(Backup(local));
        if(!File.Exists(target)||File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Matching installed LivePose DLL not found.");
        string current=Hash(target),expected=restore?OriginalHash:PatchHash;
        if(current==expected)return restore?"Original LivePose already installed.":"Matching patch already installed.";
        if(current!=(restore?PatchHash:OriginalHash))throw new InvalidOperationException("LivePose DLL differs from the verified version. Nothing changed.");
        if(!restore){
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if(!File.Exists(backup))File.Copy(target,backup,false);
        }
        if(!File.Exists(backup)||File.GetAttributes(backup).HasFlag(FileAttributes.ReparsePoint)||Hash(backup)!=OriginalHash)
            throw new InvalidOperationException("Verified original backup missing or different. Nothing changed.");
        string temp=Path.Combine(Path.GetDirectoryName(target)!,"LivePose.xivkit-"+Guid.NewGuid().ToString("N")+".tmp"),previous=temp+".previous";
        try{
            if(restore)File.Copy(backup,temp,false);
            else {using var source=payload();byte[] replacement=ReadPayload(source);using var staged=new FileStream(temp,FileMode.CreateNew,FileAccess.Write);staged.Write(replacement);}
            if(Hash(temp)!=expected||Hash(target)!=current||!safe())throw new InvalidOperationException("Plugin state or DLL changed while preparing. Nothing replaced.");
            // File.Replace is atomic; previous is a known temporary backup, not a loaded DLL.
            File.Replace(temp,target,previous);
            if(Hash(target)!=expected)throw new IOException("Replacement verification failed; original backup retained.");
            if(File.Exists(previous)&&Hash(previous)==current)File.Delete(previous);
            return restore?"Original restored. Enable Simple Heels again.":"Filter patch installed. Enable Simple Heels again to test without restarting.";
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
