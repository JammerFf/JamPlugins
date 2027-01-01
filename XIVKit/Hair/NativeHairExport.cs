using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace JTweaks.Hair;

// Private development prototype. Fits recorded live output; does not claim native
// equivalence. File access is the caller's responsibility. Every transform is
// bounded and reversible, and no existing installed asset is written.
internal static partial class NativeHairExport
{
    internal sealed record Assets(byte[] Model, byte[] Skeleton, byte[] HairPhysics, byte[] BodyPhysics, string ModelPath,
        string HairPath, string SkeletonPath, string SkeletonSha256, string? BodySkeletonSha256 = null, byte[]? BodySkeleton = null);
    internal sealed record Anchor(string Bone,float[] Offset,int Node,float Stiffness);
    internal sealed record Capsule(string StartBone,string EndBone,float[] StartOffset,float[] EndOffset,float Radius,int[] Nodes);
    internal sealed record LiftPlan(string ModelHash,string HairHash,string BodyHash,string SkeletonHash,string BodySkeletonHash,string CaptureHash,
        string BindProvenance,float[] GuideP,float[] GuideQ,float[] HelperP,float[] HelperQ,float[] TailLocalP,float[] TailLocalQ,float[] TipOffset,
        Anchor[] Anchors,Capsule? Alignment,bool CandidatePassed,bool ExperimentalPreviewEligible=false,string PreviewWarning="");
    internal sealed record FitReport(string Root,string[] Bones,float[] Weights,float[][] Offsets,float[] GuidePosition,float[] GuideRotation,
        int BendSign,float MinTargetDistance,float MaxOffset,Dictionary<string,float> HeldRmsDegrees,Dictionary<string,float> StressRmsDegrees,
        bool Passed,string Warning);
    internal sealed record Result(byte[] Model,byte[] Skeleton,byte[] Physics,FitReport? Turn,bool IncludesLift,
        bool IncludesTurn,string CaptureHash,string Warning);
    internal sealed record Bone(string Name,int Parent,byte[] Pose);
    internal sealed record Rig(byte[] Prefix,Bone[] Bones);
    internal readonly record struct Pose(Vector3 P,Quaternion Q);
    internal sealed record Sample(string Label,int Index,Dictionary<string,Pose> Baseline,Dictionary<string,Pose> Corrected,float RedAngle,Vector3 AppliedLift);
    internal sealed record Capture(string Hash,string[] Chain,Sample[] Samples,bool HasLift,bool HasTurn);
    static void Check(bool good,string message){if(!good)throw new InvalidDataException(message);}
    internal static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    static int U(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static int I(byte[] b,int at)=>checked((int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4)));
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z)&&v.LengthSquared()<100f;
    static Vector3 Unit(Vector3 v){Check(Finite(v)&&v.LengthSquared()>1e-10,"Degenerate native hair direction.");return Vector3.Normalize(v);}
    static Quaternion Unit(Quaternion q){Check(float.IsFinite(q.LengthSquared())&&q.LengthSquared()>.5f&&q.LengthSquared()<2f,"Invalid native bind rotation.");return Quaternion.Normalize(q);}
    static Vector3 V(float[] a){Check(a.Length==3,"Invalid fit vector.");var v=new Vector3(a[0],a[1],a[2]);Check(Finite(v),"Nonfinite fit vector.");return v;}
    static Quaternion Q(float[] a){Check(a.Length==4,"Invalid fit quaternion.");return Unit(new Quaternion(a[0],a[1],a[2],a[3]));}
    static float[] V(Vector3 v)=>[v.X,v.Y,v.Z];
    static float[] Q(Quaternion v)=>[v.X,v.Y,v.Z,v.W];
    static Vector3 ReadP(byte[] b,int at)=>new(BitConverter.ToSingle(b,at),BitConverter.ToSingle(b,at+4),BitConverter.ToSingle(b,at+8));
    static Quaternion ReadQ(byte[] b,int at)=>Unit(new Quaternion(BitConverter.ToSingle(b,at+16),BitConverter.ToSingle(b,at+20),BitConverter.ToSingle(b,at+24),BitConverter.ToSingle(b,at+28)));
    static Pose Local(Bone b)=>new(ReadP(b.Pose,0),ReadQ(b.Pose,0));
    static Pose Relative(Pose p,Pose h)=>new(Vector3.Transform(p.P-h.P,Quaternion.Inverse(h.Q)),Unit(Quaternion.Inverse(h.Q)*p.Q));
    static Pose Compose(Pose p,Pose c)=>new(p.P+Vector3.Transform(c.P,p.Q),Unit(p.Q*c.Q));
    static float Angle(Quaternion a,Quaternion b){var r=Quaternion.Normalize(Quaternion.Conjugate(a)*b);return 2*MathF.Atan2(new Vector3(r.X,r.Y,r.Z).Length(),MathF.Abs(r.W))*180/MathF.PI;}
    static Quaternion Aim(Quaternion q,Vector3 direction)
    {
        var a=Vector3.Transform(Vector3.UnitX,q);var b=Unit(direction);var d=Math.Clamp(Vector3.Dot(a,b),-1f,1f);
        Check(d>-.9995f,"Antiparallel native aim; refuse singular guide.");
        return Unit(Quaternion.Normalize(new Quaternion(Vector3.Cross(a,b),1+d))*q);
    }
    static byte[] PoseBytes(Vector3 p,Quaternion q)
        =>new[]{p.X,p.Y,p.Z,0,q.X,q.Y,q.Z,q.W,1,1,1,0}.SelectMany(BitConverter.GetBytes).ToArray();
    // Narrow legacy 0031 Havok tagged skeleton tail; locate by exact structural signature,
    // not a character-specific byte offset. Refuse ambiguous, newer, or nonunit data.
    internal static Rig ReadLegacyRig(byte[] b)
    {
        Check(b.Length is >512 and <1024*1024&&b.AsSpan(0,8).SequenceEqual("blks0031"u8)&&b[^1]==14,"Unsupported legacy SKLB.");
        var candidates=new List<Rig>();
        for(int at=32;at<=b.Length-64;at++){
            int n=b[at]/2;if(n is <2 or >31||b[at]!=2*n||b[at+1]!=8||b[at+2]!=3||at+n+4>=b.Length)continue;
            if(b[at+n+2]!=2*n||b[at+n+3]!=1||b[at+3]!=0)continue;
            try{
                var par=new int[n];par[0]=-1;for(int i=1;i<n;i++){int p=b[at+2+i];if((p&1)!=0||p/2>=i)throw new InvalidDataException();par[i]=p/2;}
                int pos=at+n+4;var names=new string[n];for(int i=0;i<n;i++){int len=b[pos++];if((len&1)!=0||len/2 is <1 or >31||pos+len/2>=b.Length)throw new InvalidDataException();names[i]=Encoding.ASCII.GetString(b,pos,len/2);if(!PhybName.IsValid(names[i]))throw new InvalidDataException();pos+=len/2;}
                if(names[0]!="j_kao"||names.Distinct(StringComparer.Ordinal).Count()!=n||b[pos++]!=2*n||pos+48*n+1!=b.Length)continue;
                var bones=new Bone[n];for(int i=0;i<n;i++){
                    var bytes=b.AsSpan(pos+48*i,48).ToArray();var p=ReadP(bytes,0);var q=ReadQ(bytes,0);var s=ReadP(bytes,32);
                    if(!Finite(p)||Vector3.Distance(s,Vector3.One)>.001f)throw new InvalidDataException();bones[i]=new(names[i],par[i],bytes);
                }
                candidates.Add(new(b[..at],bones));
            }catch(ArgumentOutOfRangeException){}catch(IndexOutOfRangeException){}catch(InvalidDataException){}
        }
        Check(candidates.Count==1,"Unknown or ambiguous legacy hair skeleton tail; no safe reparenting.");
        return candidates[0];
    }
    static byte[] WriteRig(Rig r)
    {
        int n=r.Bones.Length;Check(n is >=2 and <=31&&r.Bones[0].Name=="j_kao"&&r.Bones[0].Parent==-1,"Legacy rig capacity.");
        Check(r.Bones.Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()==n,"Duplicate generated bone name.");
        var b=new List<byte>();b.AddRange(r.Prefix);b.AddRange([(byte)(2*n),8,3]);
        for(int i=1;i<n;i++){var p=r.Bones[i].Parent;Check(p>=0&&p<i,"Unsafe hierarchy order.");b.Add((byte)(p*2));}
        b.Add((byte)(2*n));b.Add(1);
        foreach(var x in r.Bones){Check(PhybName.IsValid(x.Name),"Invalid generated name.");b.Add((byte)(2*x.Name.Length));b.AddRange(Encoding.ASCII.GetBytes(x.Name));}
        b.Add((byte)(2*n));foreach(var x in r.Bones){Check(x.Pose.Length==48,"Invalid local pose size.");b.AddRange(x.Pose);}b.Add(14);
        var bytes=b.ToArray();var v=ReadLegacyRig(bytes);Check(v.Bones.Select(x=>(x.Name,x.Parent)).SequenceEqual(r.Bones.Select(x=>(x.Name,x.Parent))),"Rig roundtrip failed.");
        return bytes;
    }
    static Dictionary<string,Pose> World(Rig r)
    {
        var result=new Dictionary<string,Pose>(StringComparer.Ordinal);
        for(int i=0;i<r.Bones.Length;i++){var b=r.Bones[i];var p=Local(b);if(b.Parent>=0)p=Compose(result[r.Bones[b.Parent].Name],p);result.Add(b.Name,p);}return result;
    }
    static void VerifyBind(Rig before,Rig after)
    {
        var a=World(before);var b=World(after);
        foreach(var (n,p) in a){Check(b.TryGetValue(n,out var q)&&Vector3.Distance(p.P,q.P)<1e-6f&&Angle(p.Q,q.Q)<.001f,"Existing weighted bind transform changed.");}
    }
    static Pose ReadPose(JsonElement e)
    {
        float Get(string n)=>e.GetProperty(n).GetSingle();
        var p=new Vector3(Get("X"),Get("Y"),Get("Z"));var q=new Quaternion(Get("Qx"),Get("Qy"),Get("Qz"),Get("Qw"));var s=new Vector3(Get("Sx"),Get("Sy"),Get("Sz"));
        Check(Finite(p)&&Math.Abs(q.LengthSquared()-1)<.02f&&Vector3.Distance(s,Vector3.One)<.025f,"Scaled or invalid recorded pose; native fit unsupported.");
        return new(p,Unit(q));
    }
    static Vector3 ReadVec(JsonElement e)=>new(e.GetProperty("X").GetSingle(),e.GetProperty("Y").GetSingle(),e.GetProperty("Z").GetSingle());
    internal static Capture ReadCapture(byte[] bytes,Assets assets)
    {
        Check(bytes.Length is >0 and <=16*1024*1024,"Calibration file exceeds safe size.");
        using var j=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=20});var root=j.RootElement;
        Check(root.GetProperty("Schema").GetInt32()==1&&root.GetProperty("CoordinateSpace").GetString()=="character model space (meters)","Unsupported calibration format.");
        var clips=root.GetProperty("Clips").EnumerateArray().ToArray();Check(clips.Length is >=5 and <=12,"Capture neutral, left, right, sitting and prone.");
        var samples=new List<Sample>();string? binding=null;string[]? chain=null;var labels=new HashSet<string>();
        foreach(var clip in clips){
            var lab=clip.GetProperty("Label").GetString()!;Check(HairCalibrationCapture.Labels.Contains(lab)&&labels.Add(lab),"Use unique known capture poses.");var bind=clip.GetProperty("Binding");
            var asset=bind.GetProperty("Asset");Check(asset.GetProperty("ModelHash").GetString()==Hash(assets.Model)&&asset.GetProperty("HairHash").GetString()==Hash(assets.HairPhysics)&&asset.GetProperty("BodyHash").GetString()==Hash(assets.BodyPhysics),"Capture asset hashes differ from currently resolved files.");
            var sig=bind.GetRawText();binding??=sig;Check(sig==binding,"Settings, reference pose or chain layout changed between captures.");
            var chains=bind.GetProperty("Chains").EnumerateArray().ToArray();Check(chains.Length==1,"Prototype accepts one unambiguous original back chain only.");
            var names=chains[0].GetProperty("NamedBones").EnumerateArray().Select(x=>x.GetString()!).ToArray();Check(names.Length==3&&names.All(x=>PhybName.IsValid(x)&&x.StartsWith("j_ex_h",StringComparison.Ordinal)),"Prototype accepts three original custom back-hair bones only.");chain??=names;Check(chain.SequenceEqual(names),"Capture chain changed.");
            var fs=clip.GetProperty("Frames").EnumerateArray().ToArray();Check(fs.Length is >=10 and <=60,"Capture length outside verified range.");
            for(int i=0;i<fs.Length;i++){
                var f=fs[i];var bones=f.GetProperty("Bones").EnumerateArray().ToArray();Check(bones.Length is >=8 and <=80,"Capture bone count invalid.");
                var baseP=new Dictionary<string,Pose>(StringComparer.Ordinal);var corr=new Dictionary<string,Pose>(StringComparer.Ordinal);
                foreach(var b in bones){string n=b.GetProperty("Name").GetString()!;Check(PhybName.IsValid(n)&&baseP.TryAdd(n,ReadPose(b.GetProperty("Baseline")))&&corr.TryAdd(n,ReadPose(b.GetProperty("Corrected"))),"Ambiguous capture bone.");}
                Check(baseP.TryGetValue("j_kao",out var head)&&names.All(baseP.ContainsKey),"Missing original chain/head in capture.");
                var lift=ReadVec(f.GetProperty("AppliedLift"));Check(Finite(lift)&&lift.Length()<.451f,"Recorded lift outside bounds.");float red=f.GetProperty("AppliedRedDegrees").GetSingle();Check(float.IsFinite(red)&&Math.Abs(red)<=100.01f,"Recorded turn outside bounds.");
                samples.Add(new(lab,i,baseP.ToDictionary(x=>x.Key,x=>Relative(x.Value,head)),corr.ToDictionary(x=>x.Key,x=>Relative(x.Value,head)),red,Vector3.Transform(lift,Quaternion.Inverse(head.Q))));
            }
        }
        Check(chain is not null&&new[]{"Standing neutral","Standing look left","Standing look right","Prone / head movement","Sitting / head movement"}.All(labels.Contains),"Capture neutral, both turns, prone and sitting.");
        return new(Hash(bytes),chain!,samples.ToArray(),samples.Any(s=>s.AppliedLift.Length()>.002f),samples.Any(s=>Math.Abs(s.RedAngle)>1f));
    }
    static PhybFile Strict(byte[] b){var f=PhybFile.Parse(b);Check(f.Version==PhybFile.CurrentVersion&&f.Extension is null&&f.ToBytes().SequenceEqual(b),"Unsupported native physics format or extension.");return f;}
    static (PhybSimulator Sim,int Chain) FindOriginal(PhybFile f,Rig rig,Capture cap,string[] modelBones)
    {
        var matches=f.Simulators.SelectMany(s=>s.Chains.Select((c,i)=>(s,c,i))).Where(x=>x.s.Group==4&&x.c.Nodes.Select(n=>n.Bone.Text).SequenceEqual(cap.Chain.Append(""))).ToArray();
        Check(matches.Length==1,"Captured chain does not uniquely match selected native back-hair physics.");var (sim,c,index)=matches[0];
        Check((sim.Flags&PhybSimulatorFlags.FixedLength)!=0&&sim.Connectors.Count==0&&sim.Pins.Count==0&&sim.Springs.Count==0&&sim.CollisionConnectors.Count==0&&sim.PostAlignments.All(x=>x.Chain!=index),"Unsupported original chain constraints or prior rotation edit.");
        Check(cap.Chain.All(modelBones.Contains),"Original chain not entirely present in model palette.");
        var names=rig.Bones.Select(b=>b.Name).ToArray();var a=Array.IndexOf(names,cap.Chain[0]);var b=Array.IndexOf(names,cap.Chain[1]);var cc=Array.IndexOf(names,cap.Chain[2]);
        Check(a>0&&b>a&&cc>b&&rig.Bones[a].Parent==0&&rig.Bones[b].Parent==a&&rig.Bones[cc].Parent==b,"Original weighted back chain is not a direct head-root 3-bone hierarchy.");
        return (sim,index);
    }
    // Fit implementation is a separate partial helper, below.
    internal static FitReport FitTurn(Assets assets,byte[] calibration,TurnFeedback? feedback=null)
    {
        var rig=ReadLegacyRig(assets.Skeleton);Check(Hash(assets.Skeleton)==assets.SkeletonSha256,"Skeleton binding changed.");
        var cap=ReadCapture(calibration,assets);var f=Strict(assets.HairPhysics);_=FindOriginal(f,rig,cap,HairCollision.ModelBones(assets.Model));
        Check(cap.HasTurn,"Captured red-axis turn is absent.");
        // Confirm only a rigid pure-X root correction; arbitrary live solver changes cannot use this native square topology.
        foreach(var s in cap.Samples){var r=s.Baseline[cap.Chain[0]];var t=s.Corrected[cap.Chain[0]];var expected=Unit(r.Q*Quaternion.CreateFromAxisAngle(Vector3.UnitX,s.RedAngle*MathF.PI/180));
            Check(Vector3.Distance(r.P,t.P)<.001f&&Angle(expected,t.Q)<.25f,"Live correction is not a pure root local-X turn.");
            var delta=Unit(t.Q*Quaternion.Inverse(r.Q));foreach(var n in cap.Chain.Skip(1)){var p=s.Baseline[n];var q=s.Corrected[n];Check(Vector3.Distance(t.P+Vector3.Transform(p.P-r.P,delta),q.P)<.002f&&Angle(Unit(delta*p.Q),q.Q)<.5f,"Non-rigid descendant edits are unsupported.");}}
        if(feedback is not null)cap=cap with {Samples=cap.Samples.Concat(ReadTurnFeedback(assets,calibration,rig,cap,feedback)).ToArray()};
        return NativeHairTurnFit.Fit(rig,cap);
    }
    // Transform method implemented below in private prototype.
}
