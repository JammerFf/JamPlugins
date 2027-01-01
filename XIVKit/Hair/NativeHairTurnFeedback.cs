using System.Numerics;
using System.Text.Json;
namespace JTweaks.Hair;
internal static partial class NativeHairExport
{
    // The prior candidate and calibration must be kept from the same local export.
    // Schema 1 probe verifies candidate model/physics, but has no body asset hash;
    // caller must require unchanged body/settings and explicit experimental consent.
    internal sealed record TurnFeedback(byte[] Probe,Result Prior);
    static Sample[] ReadTurnFeedback(Assets assets,byte[] calibration,Rig rig,Capture cap,TurnFeedback feedback)
    {
        Check(feedback.Prior.IncludesTurn&&feedback.Prior.CaptureHash==cap.Hash,"Feedback needs the exact previous native turn candidate and calibration.");
        VerifyBind(rig,ReadLegacyRig(feedback.Prior.Skeleton));_=Strict(feedback.Prior.Physics);
        Check(feedback.Probe.Length is >0 and <=8*1024*1024,"Feedback report exceeds safe bounds.");
        using var c=JsonDocument.Parse(calibration);var bind=c.RootElement.GetProperty("Clips")[0].GetProperty("Binding");var lift=bind.GetProperty("Lift");
        Check(lift.GetProperty("RedOnly").GetBoolean(),"Feedback requires pure red-axis settings.");
        float strength=lift.GetProperty("ChainStrength").GetSingle(),max=lift.GetProperty("ChainRotation").GetSingle();bool reverse=lift.GetProperty("ReverseRed").GetBoolean(),suppress=lift.GetProperty("SuppressProne").GetBoolean();
        HairPoseSolver.PoseFrame Ref(string key){var r=bind.GetProperty(key);var q=r.GetProperty("Rotation");return new(ReadVec(r.GetProperty("Position")),Unit(new Quaternion(q.GetProperty("X").GetSingle(),q.GetProperty("Y").GetSingle(),q.GetProperty("Z").GetSingle(),q.GetProperty("W").GetSingle()))) {Scale=ReadVec(r.GetProperty("Scale"))};}
        var chains=new[]{new HairPoseSolver.Chain(cap.Chain,bind.GetProperty("Chains")[0].GetProperty("Anchors").EnumerateArray().Select(e=>e.ValueKind==JsonValueKind.Null?null:new HairPoseSolver.Anchor(e.GetProperty("Bone").GetString()!,ReadVec(e.GetProperty("Offset")))).ToArray())};
        var world=World(rig);var root=Relative(world[cap.Chain[0]],world["j_kao"]);var expected=cap.Samples.SelectMany(x=>x.Baseline.Keys).ToHashSet(StringComparer.Ordinal);
        using var p=JsonDocument.Parse(feedback.Probe,new JsonDocumentOptions{MaxDepth=20});var sets=p.RootElement.GetProperty("Sets").EnumerateArray().ToArray();Check(p.RootElement.GetProperty("Schema").GetInt32()==1&&sets.Length is >=1 and <=8,"Unsupported feedback schema or count.");
        var result=new List<Sample>();int setIndex=0;
        foreach(var set in sets){
            Check(set.GetProperty("PhysicsSha256").GetString()==Hash(feedback.Prior.Physics)&&set.GetProperty("ModelSha256").GetString()==Hash(feedback.Prior.Model),"Feedback did not use this exact native candidate.");
            var frames=set.GetProperty("Frames").EnumerateArray().ToArray();Check(frames.Length is >=4 and <=60,"Feedback capture requires several stable frames.");
            for(int i=0;i<frames.Length;i++){
                var body=new Dictionary<string,HairPoseSolver.PoseFrame>(StringComparer.Ordinal);var hair=new Dictionary<string,Pose>(StringComparer.Ordinal);
                var entries=frames[i].EnumerateArray().ToArray();Check(entries.Length is >=8 and <=100,"Feedback frame bone count invalid.");
                foreach(var e in entries){
                    string n=e.GetProperty("Name").GetString()!;var ar=e.GetProperty("Model").EnumerateArray().Select(a=>a.GetSingle()).ToArray();Check(PhybName.IsValid(n)&&ar.Length==10&&ar.All(float.IsFinite),"Invalid feedback pose frame.");
                    var pos=new Vector3(ar[0],ar[1],ar[2]);var q=new Quaternion(ar[3],ar[4],ar[5],ar[6]);var scale=new Vector3(ar[7],ar[8],ar[9]);Check(Finite(pos)&&MathF.Abs(q.LengthSquared()-1)<.02f&&Vector3.Distance(scale,Vector3.One)<.025f,"Scaled or invalid feedback pose.");
                    string part=e.GetProperty("Partial").GetString()!;if(part=="body")Check(body.TryAdd(n,new(pos,Unit(q)){Scale=scale}),"Duplicate feedback body bone.");else if(part=="hair")Check(hair.TryAdd(n,new(pos,Unit(q))),"Duplicate feedback hair bone.");
                }
                Check(body.ContainsKey("j_kao")&&hair.ContainsKey("j_kao")&&cap.Chain.All(hair.ContainsKey),"Feedback lacks required head and chain transforms.");
                var head=hair["j_kao"];var bh=body["j_kao"];Check(Vector3.Distance(bh.Position,head.P)<.002f&&Angle(bh.Rotation,head.Q)<.5f,"Body and hair head reference diverged.");
                var angle=HairPoseSolver.RedAxisHeadTurn(body,chains,Ref("ReferenceHead"),Ref("ReferenceTorso"),strength,max,reverse,suppress);Check(angle.HasValue,"Live solver cannot evaluate captured feedback pose.");
                var b=body.Where(x=>expected.Contains(x.Key)).ToDictionary(x=>x.Key,x=>Relative(new(x.Value.Position,x.Value.Rotation),head));
                foreach(var n in cap.Chain)b[n]=Relative(hair[n],head);
                var actualRoot=b[cap.Chain[0]];var axis=Unit(b[cap.Chain[1]].P-actualRoot.P);Check(Vector3.Distance(actualRoot.P,root.P)<.006f,"Feedback chain pivot drifted too far.");
                var baseRoot=Aim(root.Q,axis);var target=Unit(baseRoot*Quaternion.CreateFromAxisAngle(Vector3.UnitX,angle!.Value*MathF.PI/180));
                b[cap.Chain[0]]=new(actualRoot.P,baseRoot);var corrected=new Dictionary<string,Pose>(b);corrected[cap.Chain[0]]=new(actualRoot.P,target);
                // Only root target is used here. Child position is the observed native segment axis; never treat native-corrected descendants as original live baselines.
                result.Add(new("Feedback "+setIndex,i,b,corrected,angle.Value,Vector3.Zero));
            }setIndex++;
        }
        return result.ToArray();
    }
}
