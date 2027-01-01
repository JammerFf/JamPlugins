using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JTweaks.Hair;

// A local fitted calibration is deliberately separate from the plugin and contains no model bytes,
// poses, player identifiers or file-system paths. Only exact source assets and solver settings match.
internal static class HairNativeCalibrationProfile
{
    internal sealed record Fingerprint(string ModelHash,string HairHash,string BodyHash,string SkeletonHash,string BodySkeletonHash);
    internal sealed record Plane(int Node,string Name,string Bone,float[] Normal,float Height);
    internal sealed record Sphere(int Node,string Name,string Bone,float[] Center,float Radius);
    internal sealed record Anchor(string Bone,float[] Offset);
    internal sealed record Profile(int Schema,string Kind,Fingerprint Source,HairPoseSolver.Settings Settings,HairPoseSolver.HairALiftSettings Lift,
        string SyntheticHash,string BasePhysicsHash,string ExpectedModelHash,string ExpectedSkeletonHash,string ExpectedPhysicsHash,
        Anchor[] Anchors,Plane[] Planes,Sphere[] Spheres,string? ActiveBodySkeletonHash=null);

    static void Check([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool yes,string message){if(!yes)throw new InvalidDataException(message);}
    static bool Digest(string? value)=>value is { Length:64 }&&value.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    static Vector3 Vec(float[]? a,float limit){Check(a is {Length:3}&&a.All(float.IsFinite),"Invalid calibration vector.");var v=new Vector3(a![0],a[1],a[2]);Check(float.IsFinite(v.Length())&&v.Length()<limit,"Calibration vector out of bounds.");return v;}
    static bool Torso(string b)=>b is "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_kubi" or "j_sako_l" or "j_sako_r";
    internal static Profile Parse(byte[] bytes)
    {
        Check(bytes.Length is >0 and <=65536,"Choose a local calibration profile under 64 KiB.");
        Profile? p;
        try{p=JsonSerializer.Deserialize<Profile>(bytes,new JsonSerializerOptions{MaxDepth=12,AllowDuplicateProperties=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow});}
        catch(JsonException){throw new InvalidDataException("Invalid or incompatible calibration profile.");}
        Check(p is {Schema:1 or 2,Kind:"XIVKit.NativeHairCalibrationProfile",Source:not null,Settings:not null,Lift:not null,Anchors:not null,Planes:not null,Spheres:not null},"Unsupported native export calibration profile.");
        var q=p!;Check(new[]{q.Source.ModelHash,q.Source.HairHash,q.Source.BodyHash,q.Source.SkeletonHash,q.Source.BodySkeletonHash,q.SyntheticHash,q.BasePhysicsHash,q.ExpectedModelHash,q.ExpectedSkeletonHash,q.ExpectedPhysicsHash}.All(Digest),"Invalid calibration fingerprints.");
        Check(q.Schema==1?q.ActiveBodySkeletonHash is null:Digest(q.ActiveBodySkeletonHash)&&q.ActiveBodySkeletonHash!=q.Source.BodySkeletonHash,"Invalid active/reference body skeleton binding.");
        Check(q.Anchors.Length<=3&&q.Anchors.All(a=>a is not null&&(a.Bone is "j_kami_a" or "j_sako_l" or "j_sako_r"))&&q.Anchors.Select(a=>a.Bone).Distinct().Count()==q.Anchors.Length,"Invalid calibrated anchor set.");
        foreach(var a in q.Anchors)_=Vec(a.Offset,.66f);
        Check(q.Planes.Length is >=1 and <=6&&q.Spheres.Length<=8&&q.Planes.Length+q.Spheres.Length<=14,"Unsupported calibration contact count.");
        var names=new HashSet<string>(StringComparer.Ordinal);
        void Contact(int node,string name,string bone){Check(node is 1 or 2&&PhybName.IsValid(name)&&names.Add(name)&&Torso(bone),"Invalid or duplicate calibration contact.");}
        foreach(var a in q.Planes){Check(a is not null,"Missing contact.");Contact(a!.Node,a.Name,a.Bone);var n=Vec(a.Normal,1.01f);Check(Math.Abs(n.Length()-1)<.001f&&float.IsFinite(a.Height)&&Math.Abs(a.Height)<.5f,"Invalid calibration plane.");}
        foreach(var a in q.Spheres){Check(a is not null,"Missing sphere.");Contact(a!.Node,a.Name,a.Bone);_=Vec(a.Center,.7f);Check(float.IsFinite(a.Radius)&&a.Radius is >.01f and <.25f,"Invalid calibration sphere radius.");}
        Check(q.Lift is {Auto:true,BodyRelative:true,Combine:true,RedOnly:true},"Unsupported calibration solver modes.");
        return q;
    }

    internal static Profile ReadLocal(string path)
    {
        Check(Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\")&&Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase)&&new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Network,"Choose a local JSON calibration profile.");
        for(FileSystemInfo? f=new FileInfo(path);f!=null;f=f is FileInfo fi?fi.Directory:((DirectoryInfo)f).Parent)
            Check((f.Attributes&FileAttributes.ReparsePoint)==0,"Linked calibration paths are unsupported.");
        using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Check(s.Length is >0 and <=65536,"Calibration profile exceeds the size limit.");
        var bytes=new byte[(int)s.Length];s.ReadExactly(bytes);return Parse(bytes);
    }

    // A fitted reference can intentionally be the stock rig while the actual character uses
    // a known, separately fingerprinted modified rig. Never treat a different active rig
    // as equivalent or silently replace it with a reference.
    internal static byte[] SelectBodyReference(Profile p,byte[] active,byte[]? stock)
    {
        Check(NativeHairExport.Hash(active)==(p.ActiveBodySkeletonHash??p.Source.BodySkeletonHash),
            "Active body skeleton does not match the calibration. Restore the calibrated rig or refit.");
        if(p.Schema==1)return active;
        Check(stock is not null&&NativeHairExport.Hash(stock)==p.Source.BodySkeletonHash,
            "The original stock fitting reference does not match this calibration.");
        return stock!;
    }

    internal static void VerifyInputs(Profile p,NativeHairExport.Assets a,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift)
    {
        Check(p.Settings==settings&&p.Lift==lift,"The current live correction settings do not match this calibration profile. Restore the calibrated settings or fit a new profile.");
        var mismatch=new List<string>();
        if(NativeHairExport.Hash(a.Model)!=p.Source.ModelHash)mismatch.Add("hair model");
        if(NativeHairExport.Hash(a.HairPhysics)!=p.Source.HairHash)mismatch.Add("hair physics");
        if(NativeHairExport.Hash(a.BodyPhysics)!=p.Source.BodyHash)mismatch.Add("body physics");
        if(NativeHairExport.Hash(a.Skeleton)!=p.Source.SkeletonHash)mismatch.Add("hair skeleton");
        if(a.BodySkeleton is null||NativeHairExport.Hash(a.BodySkeleton)!=p.Source.BodySkeletonHash)mismatch.Add("body fitting reference");
        Check(mismatch.Count==0,"Calibration mismatch: "+string.Join(", ",mismatch)+". Restore the calibrated assets, disable previous exported PMP mods, and redraw.");
    }

    internal static NativeHairExport.Result Build(Profile p,NativeHairExport.Assets a,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift,CancellationToken cancel)
    {
        VerifyInputs(p,a,settings,lift);cancel.ThrowIfCancellationRequested();
        // Re-run the same source-only fit from the real original assets and current settings.
        // The small local profile represents the measured contact calibration, not an embedded PMP.
        var synthetic=NativeHairSyntheticCalibration.Generate(a,a.BodySkeleton!,settings,lift);
        Check(NativeHairExport.Hash(synthetic)==p.SyntheticHash,"The synthetic calibration changed. Refit before export.");
        cancel.ThrowIfCancellationRequested();
        var fit=NativeHairLiftFitter.FitSameChainVirtualPlan(synthetic,a,a.BodySkeleton!);
        Check(fit.Diagnostics.NumericalBounded,"Native single-chain fit failed structural bounds.");
        cancel.ThrowIfCancellationRequested();
        var result=NativeHairExport.BuildSameChainVirtualCandidate(a,synthetic,fit.Plan,lift,fit.VirtualLeverMultiplier,true,fit.ZeroTipAnimation);
        Check(NativeHairExport.Hash(result.Model)==p.ExpectedModelHash&&NativeHairExport.Hash(result.Skeleton)==p.ExpectedSkeletonHash&&NativeHairExport.Hash(result.Physics)==p.BasePhysicsHash,"Source-only fit did not reproduce the calibrated base. No PMP written.");
        return ApplyContacts(result,p.Anchors,p.Planes,p.Spheres,p.ExpectedPhysicsHash,cancel);
    }

    internal static NativeHairExport.Result ApplyContacts(NativeHairExport.Result result,Anchor[] anchors,Plane[] planes,Sphere[] spheres,string? expectedPhysicsHash,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Check(anchors.Length<=3&&planes.Length<=6&&spheres.Length<=8&&planes.Length+spheres.Length<=14,"Unsupported automatic contact count.");
        Check(planes.All(p=>p.Node is 1 or 2&&PhybName.IsValid(p.Name)&&Torso(p.Bone)&&float.IsFinite(p.Height)&&Math.Abs(p.Height)<.5f&&Math.Abs(Vec(p.Normal,1.01f).Length()-1)<.001f)
            &&spheres.All(p=>p.Node is 1 or 2&&PhybName.IsValid(p.Name)&&Torso(p.Bone)&&float.IsFinite(p.Radius)&&p.Radius is >.01f and <.25f&&Vec(p.Center,.7f).Length()<.7f),"Invalid automatic contact geometry.");
        var file=PhybFile.Parse(result.Physics);
        Check(file.ToBytes().SequenceEqual(result.Physics)&&file.DataType==2,"Unsupported base physics roundtrip.");
        var sim=file.Simulators.SingleOrDefault(s=>s.Chains.Any(c=>c.Nodes.Count==3&&c.Nodes[1].Bone.Text=="j_hair_a"&&c.Nodes[2].Bone.IsEmpty))??throw new InvalidDataException("Calibrated single chain missing.");
        var chain=sim.Chains.Single(c=>c.Nodes.Count==3&&c.Nodes[1].Bone.Text=="j_hair_a"&&c.Nodes[2].Bone.IsEmpty);int index=sim.Chains.IndexOf(chain);
        Check(sim.Collisions.Count==0&&chain.Collisions.Count==0&&sim.Chains.All(c=>c.Nodes.All(n=>n.CollisionFlags==0&&n.ContinuousCollisionFlags==0))&&sim.Connectors.All(n=>n.CollisionFlags==0&&n.ContinuousCollisionFlags==0),"Unexpected native collision layout.");
        var before=new Dictionary<string,Vector3>(StringComparer.Ordinal);
        foreach(var x in anchors){var anchor=sim.Attracts.SingleOrDefault(a0=>a0.Chain==index&&a0.Node==1&&a0.Bone.Text==x.Bone)??throw new InvalidDataException("Calibrated anchor missing.");var v=Vec(x.Offset,.66f);Check(Vector3.Distance(anchor.Offset,v)<.075f,"Anchor adjustment exceeds verified limits.");before.Add(x.Bone,anchor.Offset);anchor.Offset=v;}
        int planeCount=file.Collision.NormalPlanes.Count,sphereCount=file.Collision.Spheres.Count;
        void Add(string name,int node){var n=PhybName.From(name);Check(!sim.Collisions.Any(c=>c.Name==n),"Duplicate contact reference.");var flag=sim.Collisions.Count;sim.Collisions.Add(new(){Name=n,Type=PhybCollisionType.Outside});chain.Nodes[node].CollisionFlags|=1u<<flag;}
        foreach(var x in planes){
            var n=PhybName.From(x.Name);Check(!file.Collision.Names.Contains(n),"Contact name already exists.");
            var axis=Vector3.Normalize(Vec(x.Normal,1.01f));file.Collision.NormalPlanes.Add(new(){Name=n,Bone=PhybName.From(x.Bone),Normal=.1f*axis,Offset=(x.Height-chain.Nodes[x.Node].Radius)*axis,Thickness=0});Add(x.Name,x.Node);
        }
        foreach(var x in spheres){
            var n=PhybName.From(x.Name);Check(!file.Collision.Names.Contains(n)&&x.Radius>chain.Nodes[x.Node].Radius,"Invalid sphere clearance.");
            file.Collision.Spheres.Add(new(){Name=n,Bone=PhybName.From(x.Bone),Offset=Vec(x.Center,.7f),Thickness=x.Radius-chain.Nodes[x.Node].Radius});Add(x.Name,x.Node);
        }
        file.DataType=3;var final=file.ToBytes();
        Check(expectedPhysicsHash is null||NativeHairExport.Hash(final)==expectedPhysicsHash,"Contact fit does not reproduce the approved physics. No PMP written.");
        var proof=PhybFile.Parse(final);Check(proof.ToBytes().SequenceEqual(final),"Final physics roundtrip failed.");
        int si=file.Simulators.IndexOf(sim);var rs=proof.Simulators[si];var rc=rs.Chains[index];foreach(var (bone,offset) in before)rs.Attracts.Single(x=>x.Chain==index&&x.Node==1&&x.Bone.Text==bone).Offset=offset;
        rs.Collisions.Clear();foreach(var n in rc.Nodes)n.CollisionFlags=0;
        proof.Collision.NormalPlanes.RemoveRange(planeCount,planes.Length);proof.Collision.Spheres.RemoveRange(sphereCount,spheres.Length);proof.DataType=2;
        Check(proof.ToBytes().SequenceEqual(result.Physics),"Calibration reversal altered unrelated physics.");
        cancel.ThrowIfCancellationRequested();
        return result with{Physics=final,Warning=expectedPhysicsHash is null?"Experimental source-only contact fit. Synthetic surrogate, not a native physics guarantee. Test after importing with live correction disabled.":"Local calibrated native hair export. Model, skeleton and physics reproduce the reference asset hashes; settings and source assets matched exactly. Re-test native motion after importing. Disable live correction and other exported hair PMP mods."};
    }
}
