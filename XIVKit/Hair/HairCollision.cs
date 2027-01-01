using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JTweaks.Hair;

/// <summary>Experimental native hair-only collision patch. No hooks, process writes, or mesh changes.</summary>
public static class HairCollision
{
    public record Summary(int Simulators,int Chains,int MovingNodes,int ExistingTorsoShapes,int BackAnchors=0);
    public record Result(byte[] Bytes,int Simulators,int Chains,int MovingNodes,int AddedShapes,int ExistingTorsoShapes,int StrengthenedBackAnchors=0,bool LowerBackAdded=false);
    public const float DefaultRadius=.115f, DefaultPadding=.008f;
    static readonly Regex HairPath=new(@"^chara/human/(c[0-9]{4})/skeleton/hair/(h[0-9]{4})/phy_\1\2\.phyb$",RegexOptions.CultureInvariant);
    static readonly Regex BodyPath=new(@"^chara/human/(c[0-9]{4})/skeleton/base/b0001/phy_\1b0001\.phyb$",RegexOptions.CultureInvariant);
    static readonly Regex ModelPath=new(@"^chara/human/(c[0-9]{4})/obj/hair/(h[0-9]{4})/model/\1\2_hir\.mdl$",RegexOptions.CultureInvariant);
    static readonly Regex HairSkeletonPath=new(@"^chara/human/(c[0-9]{4})/skeleton/hair/(h[0-9]{4})/skl_\1\2\.sklb$",RegexOptions.CultureInvariant);
    static readonly Regex BodySkeletonPath=new(@"^chara/human/(c[0-9]{4})/skeleton/base/b0001/skl_\1b0001\.sklb$",RegexOptions.CultureInvariant);
    public static bool IsHairPhysics(string p)=>p.Length<200&&HairPath.IsMatch(p);
    public static bool IsBodyPhysics(string p)=>p.Length<200&&BodyPath.IsMatch(p);
    public static bool IsHairModel(string p)=>p.Length<200&&ModelPath.IsMatch(p);
    public static bool IsHairSkeleton(string p)=>p.Length<200&&HairSkeletonPath.IsMatch(p);
    public static bool IsBodySkeleton(string p)=>p.Length<200&&BodySkeletonPath.IsMatch(p);
    public static string SkeletonForPhysics(string p)
    {
        if(!IsHairPhysics(p)&&!IsBodyPhysics(p))throw new InvalidDataException("Only a verified hair or body physics path identifies a skeleton.");
        int slash=p.LastIndexOf('/');
        return p[..(slash+1)]+"skl_"+p[(slash+5)..^5]+".sklb";
    }
    static void Check(bool ok,string message="Unsupported hair physics layout."){if(!ok)throw new InvalidDataException(message);}
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z)&&v.LengthSquared()<4;
    static bool ValidSize(float r)=>float.IsFinite(r)&&r is >.001f and <.4f;
    static bool IsTorsoBone(string b)=>b is "j_kubi" or "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_sako_l" or "j_sako_r" or "j_mune_l" or "j_mune_r";
    static bool HairBone(string b)=>!string.IsNullOrEmpty(b)&&!IsTorsoBone(b)&&b is not ("j_kao" or "n_hara" or "j_kosi" or "n_root");

    // MDL v5/v6 native string/material/bone table. No vertex or topology changes.
    // Exact names in the active hair model are required; never enable a chain solely by group ID.
    public static string[] ModelBones(byte[] b)
    {
        try{
            int U(int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
            int I(int at)=>checked((int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4)));
            Check(b.Length is >=68 and <=64*1024*1024&&I(0) is 0x01000005 or 0x01000006,"Unsupported hair model version.");
            int decl=U(12),v=I(16);Check(decl is >0 and <=512&&v>68&&v<=b.Length);int sh=68+136*decl,str=sh+8,h=checked(str+I(sh+4));
            Check(h>=str&&h+56<=v);int n=U(h+4),attrs=U(h+6),subs=U(h+8),mats=U(h+10),bones=U(h+12);
            Check(n>0&&n<=decl&&mats is >0 and <=256&&bones is >0 and <=512);
            int mesh=checked(h+56+32*U(h+24)+180+((b[h+27]&16)!=0?120:0));
            int table=checked(mesh+36*n+4*attrs+20*b[h+26]+16*subs+12*U(h+38)+4*mats);
            Check(table>=mesh&&(long)table+4*bones<=v);
            var names=new List<string>();for(int j=0;j<bones;j++){
                int p=checked(str+I(table+4*j));Check(p>=str&&p<h);int z=Array.IndexOf(b,(byte)0,p,h-p);Check(z>p&&z-p<=31);
                var name=Encoding.ASCII.GetString(b,p,z-p);Check(PhybName.IsValid(name));names.Add(name);
            }return names.Distinct(StringComparer.Ordinal).ToArray();
        }catch(ArgumentOutOfRangeException){throw new InvalidDataException("Invalid hair model bounds.");}catch(OverflowException){throw new InvalidDataException("Invalid hair model bounds.");}
    }
    static PhybFile Strict(byte[] b)
    {
        // Fail closed on version 0 / unknown revision and non-round-tripping data, including future extension layout.
        Check(b.Length is >=16 and <=PhybFile.MaxFileBytes);
        var f=PhybFile.Parse(b);Check(f.Version==PhybFile.CurrentVersion&&f.DataType is 1 or 2 or 3&&f.ToBytes().AsSpan().SequenceEqual(b),"Unrecognized physics format; original preserved.");return f;
    }
    static bool Eligible(PhybSimulator sim,PhybChain chain,HashSet<string> bones)
        => (sim.Flags&PhybSimulatorFlags.Simulating)!=0&&chain.Nodes.Count>=2&&chain.Nodes.Any(n=>HairBone(n.Bone.Text)&&bones.Contains(n.Bone.Text));
    // Keep roots, existing pins, joints and spring data unchanged. Only moving nodes may receive new collision bits.
    static bool Free(PhybSimulator sim,int c,int n)=>n>0&&!sim.Pins.Any(p=>p.Chain==c&&p.Node==n);
    // Native back-hair group 4 and custom back-hair group 23. Increase only already defined
    // positive spine springs that target moving hair nodes. No invented attachment point.
    static bool BackAnchor(PhybSimulator sim,PhybAttract a,int chain,PhybChain data)
        =>(sim.Group is 4 or 23)&&a.Chain==chain&&a.Node>0&&a.Node<data.Nodes.Count&&Free(sim,chain,a.Node)&&
          (a.Bone.Text is "j_sebo_a" or "j_sebo_b" or "j_sebo_c")&&Finite(a.Offset)&&float.IsFinite(a.Stiffness)&&a.Stiffness>0;
    static int Existing(PhybFile f)=>f.Collision.Capsules.Count(s=>IsTorsoBone(s.StartBone.Text)&&IsTorsoBone(s.EndBone.Text))+
        f.Collision.Spheres.Count(s=>IsTorsoBone(s.Bone.Text))+f.Collision.Ellipsoids.Count(s=>IsTorsoBone(s.Bone.Text));
    public static Summary Inspect(byte[] hair,string[] modelBones)
    {
        var f=Strict(hair);var bones=modelBones.ToHashSet(StringComparer.Ordinal);int sims=0,chains=0,nodes=0,back=0;
        foreach(var sim in f.Simulators){int local=0;for(int c=0;c<sim.Chains.Count;c++){var chain=sim.Chains[c];if(!Eligible(sim,chain,bones))continue;int count=Enumerable.Range(1,chain.Nodes.Count-1).Count(n=>Free(sim,c,n));if(count==0)continue;chains++;local+=count;back+=sim.Attracts.Count(a=>BackAnchor(sim,a,c,chain));}if(local>0){sims++;nodes+=local;}}
        return new(sims,chains,nodes,Existing(f),back);
    }
    static bool BodyAnchors(PhybFile b)
    {
        var names=b.Collision.Capsules.SelectMany(s=>new[]{s.StartBone.Text,s.EndBone.Text}).Concat(b.Collision.Spheres.Select(s=>s.Bone.Text)).Concat(b.Collision.Ellipsoids.Select(s=>s.Bone.Text)).Concat(b.Simulators.SelectMany(s=>s.Chains).SelectMany(c=>c.Nodes).Select(n=>n.Bone.Text)).ToHashSet(StringComparer.Ordinal);
        return names.Contains("j_sebo_b")&&names.Contains("j_sebo_c");
    }
    public static bool BodySupports(byte[] body){try{return BodyAnchors(Strict(body));}catch(InvalidDataException){return false;}}
    public static Result Apply(byte[] hair,byte[] body,string[] modelBones,float radius,float padding,bool continuous=true,float followMultiplier=0,bool extendLowerBack=true)
    {
        Check(float.IsFinite(radius)&&radius is >=.06f and <=.20f&&float.IsFinite(padding)&&padding is >=0 and <=.04f,"Collision size is out of range.");
        Check(float.IsFinite(followMultiplier)&&(followMultiplier==0||followMultiplier is >=1 and <=20),"Back hold multiplier is out of range.");
        var f=Strict(hair);var b=Strict(body);var bones=modelBones.ToHashSet(StringComparer.Ordinal);var initial=Inspect(hair,modelBones);
        Check(followMultiplier==0||initial.BackAnchors>0,"This hair has no compatible existing back springs. Try collision-only mode.");
        Check(!f.Collision.Names.Any(n=>n.Text.StartsWith("xk_upper_torso",StringComparison.Ordinal)),"An XIVKit hair collision patch is already active. Disable the older saved patch before rescanning.");
        Check(initial.MovingNodes>0,"This hairstyle has no compatible simulated hair bones. A mesh/rig edit is needed.");
        // Establish the two native spine anchors from observed body data rather than guessing a race or hair ID.
        Check(BodyAnchors(b),"Body physics does not expose the expected torso anchors.");
        var existing=f.Collision.Names.Select(n=>n.Text).Concat(f.Simulators.SelectMany(s=>s.Collisions.Concat(s.CollisionConnectors).Concat(s.Chains.SelectMany(c=>c.Collisions))).Select(c=>c.Name.Text)).ToHashSet(StringComparer.Ordinal);
        string Unique(string key){for(int i=0;i<100;i++){var n=i==0?key:$"{key}_{i}";if(existing.Add(n))return n;}throw new InvalidDataException("Too many existing collision names.");}
        var capsules=new List<PhybCapsule>{new(){Name=PhybName.From(Unique("xk_upper_torso")),StartBone=PhybName.From("j_sebo_b"),EndBone=PhybName.From("j_sebo_c"),Radius=radius+padding}};
        // Lower spine anchor is corroborated by the hair's existing body-relative spring, not guessed.
        bool lower=followMultiplier>0&&extendLowerBack&&f.Simulators.Any(sim=>sim.Chains.Select((c,i)=>(c,i)).Any(x=>Eligible(sim,x.c,bones)&&sim.Attracts.Any(a=>a.Bone.Text=="j_sebo_a"&&BackAnchor(sim,a,x.i,x.c))));
        PhybName? lowerName=lower?PhybName.From(Unique("xk_lower_torso")):null;
        if(lowerName is not null)capsules.Add(new(){Name=lowerName,StartBone=PhybName.From("j_sebo_a"),EndBone=PhybName.From("j_sebo_b"),Radius=radius*.85f+padding});
        // Use the body file's actual native shoulder geometry, not an arbitrary offset in world space.
        foreach(var side in new[]{"l","r"}){
            var matches=b.Collision.Capsules.Where(s=>s.Name.Text=="sako_"+side&&s.StartBone.Text=="j_sebo_c"&&s.EndBone.Text=="j_sako_"+side&&Finite(s.StartOffset)&&Finite(s.EndOffset)&&ValidSize(s.Radius)).ToArray();
            if(matches.Length==1){var s=matches[0].Clone();s.Name=PhybName.From(Unique("xk_shoulder_"+side));s.Radius=Math.Min(.24f,s.Radius+padding);capsules.Add(s);}
        }
        // Use a neck capsule only if the body file provides its explicit existing geometry.
        var neck=b.Collision.Capsules.Where(s=>s.Name.Text=="base_kubi"&&s.StartBone.Text=="j_kubi"&&s.EndBone.Text=="j_kubi"&&Finite(s.StartOffset)&&Finite(s.EndOffset)&&ValidSize(s.Radius)).ToArray();
        if(neck.Length==1){var s=neck[0].Clone();s.Name=PhybName.From(Unique("xk_neck"));s.Radius=Math.Min(.12f,s.Radius+Math.Min(padding,.012f));capsules.Add(s);}
        // Custom-body breast shapes, if the installed body physics actually defines them.
        var ellipsoids=new List<PhybEllipsoid>();foreach(var side in new[]{"l","r"}){
            var matches=b.Collision.Ellipsoids.Where(s=>s.Bone.Text=="j_mune_"+side&&ValidSize(s.Radius)&&Finite(s.Offset1)&&Finite(s.Offset2)&&Finite(s.Offset3)&&Finite(s.Offset4)).ToArray();
            if(matches.Length==1){var e=matches[0].Clone();e.Name=PhybName.From(Unique("xk_chest_"+side));e.Radius=Math.Min(.24f,e.Radius+padding);ellipsoids.Add(e);}
        }
        var newNames=capsules.Select(s=>s.Name).Concat(ellipsoids.Select(s=>s.Name)).ToArray();
        Check(f.Collision.Capsules.Count+capsules.Count<=255&&f.Collision.Ellipsoids.Count+ellipsoids.Count<=255,"Too many existing collision shapes.");
        int editedSims=0,editedChains=0,editedNodes=0,backAnchors=0;
        foreach(var sim in f.Simulators)
        {
            int local=0;
            for(int c=0;c<sim.Chains.Count;c++){
                var chain=sim.Chains[c];if(!Eligible(sim,chain,bones))continue;
                var free=Enumerable.Range(1,chain.Nodes.Count-1).Where(n=>Free(sim,c,n)).ToArray();if(free.Length==0)continue;
                // Append CHAIN-local refs: bit indices for every existing simulator/chain ref stay unchanged.
                // No connector, pin, spring, animation or existing collision setting is replaced.
                int offset=sim.Collisions.Count+chain.Collisions.Count;
                var chainNames=newNames.Where(n=>lowerName is null||!n.Equals(lowerName)||sim.Attracts.Any(a=>BackAnchor(sim,a,c,chain))).ToArray();
                if(offset<0||offset+chainNames.Length>32)continue;
                uint mask=0;for(int j=0;j<chainNames.Length;j++)mask|=1u<<(offset+j);
                // Old flags beyond the current ref table suggest an unknown layout. Do not repurpose those bits.
                if(chain.Nodes.Any(n=>((n.CollisionFlags|n.ContinuousCollisionFlags)&mask)!=0))continue;
                foreach(var name in chainNames)chain.Collisions.Add(new(){Name=name,Type=PhybCollisionType.Outside});
                foreach(int n in free){var node=chain.Nodes[n];node.CollisionFlags|=mask;if(continuous)node.ContinuousCollisionFlags|=mask;}
                if(followMultiplier>0)foreach(var anchor in sim.Attracts.Where(a=>BackAnchor(sim,a,c,chain))){
                    // Preserve stronger custom springs, existing offsets, chain/node and all other forces.
                    float strengthened=Math.Max(anchor.Stiffness,Math.Min(.12f,anchor.Stiffness*followMultiplier));
                    if(strengthened>anchor.Stiffness){anchor.Stiffness=strengthened;backAnchors++;}
                }
                editedChains++;editedNodes+=free.Length;local+=free.Length;
            }
            if(local==0)continue;editedSims++;
            sim.Flags|=PhybSimulatorFlags.CollisionsHandled;
            if(continuous)sim.Flags|=PhybSimulatorFlags.ContinuousCollisions;
            sim.CollisionLoop=(short)Math.Max((int)sim.CollisionLoop,2);
        }
        Check(editedNodes>0,"No compatible free hair collision slots. Original preserved.");
        f.Collision.Capsules.AddRange(capsules);f.Collision.Ellipsoids.AddRange(ellipsoids);f.DataType=3;
        // EPHB extension stays byte-identical because simulator/chain/node ordering and bone names stay intact.
        byte[] output=f.ToBytes();var verified=Strict(output);
        Check(verified.Simulators.Count==f.Simulators.Count&&verified.Collision.Names.Count()==f.Collision.Names.Count()&&
            (f.Extension is null?verified.Extension is null:verified.Extension is not null&&verified.Extension.Payload.AsSpan().SequenceEqual(f.Extension.Payload)),"Physics serialization verification failed.");
        return new(output,editedSims,editedChains,editedNodes,newNames.Length,initial.ExistingTorsoShapes,backAnchors,lower);
    }
    public static void Export(string target,byte[] bytes,string path,string? modelTarget=null,byte[]? modelBytes=null)
    {
        Check(IsHairPhysics(target),"Only an exact hair physics resource can be exported.");_ = Strict(bytes);
        Check((modelTarget is null)==(modelBytes is null),"Missing potential hair model export pair.");
        if(modelTarget is not null&&modelBytes is not null){Check(IsHairModel(modelTarget),"Only an exact hair model resource can be exported.");_=ModelBones(modelBytes);}
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!path.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase)||File.Exists(path)||new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)throw new IOException("Choose a new local PMP filename.");
        string parent=Path.GetDirectoryName(path)!;for(DirectoryInfo? d=new(parent);d is not null;d=d.Parent)if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose a folder outside linked locations.");
        string tmp=Path.Combine(parent,Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))using(var zip=new ZipArchive(fs,ZipArchiveMode.Create)){
                using(var entry=zip.CreateEntry("physics/hair.phyb",CompressionLevel.Fastest).Open())entry.Write(bytes);
                var redirects=new Dictionary<string,string>{{target,"physics/hair.phyb"}};
                if(modelTarget is not null&&modelBytes is not null){using var entry=zip.CreateEntry("models/hair.mdl",CompressionLevel.Fastest).Open();entry.Write(modelBytes);redirects.Add(modelTarget,"models/hair.mdl");}
                void Json<T>(string name,T data){using var entry=zip.CreateEntry(name).Open();JsonSerializer.Serialize(entry,data);}
                Json("meta.json",new{FileVersion=3,Name=Path.GetFileNameWithoutExtension(path),Author="Local edit",Description="Experimental hair collision correction. Keep original hair and body mods enabled; respect original artists' terms.",Version="1.0",Website="",ModTags=Array.Empty<string>(),Image=""});
                Json("default_mod.json",new{Files=redirects,FileSwaps=new Dictionary<string,string>(),Manipulations=Array.Empty<object>()});
            }File.Move(tmp,path,false);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
