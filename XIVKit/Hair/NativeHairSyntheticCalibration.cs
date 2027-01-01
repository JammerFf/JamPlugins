using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JTweaks.Hair;

// Offline procedural input generation; deliberately does not pretend to run FFXIV's animation or physics.
// Local resolved native references are the sole source of geometry; no user pose capture is consumed.
internal static partial class NativeHairSyntheticCalibration
{
    static readonly string[] BodyNames=["j_sebo_a","j_sebo_b","j_sebo_c","j_sako_l","j_sako_r","j_mune_l","j_mune_r","j_kubi","j_kao"];
    sealed record Node(string Name,int Parent,HairPoseSolver.PoseFrame Local);
    sealed record Rig(Node[] Bones);
    static void Check(bool v,string reason){if(!v)throw new InvalidDataException(reason);}
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z)&&v.LengthSquared()<100f;
    static Vector3 P(byte[] b,int at)=>new(BitConverter.ToSingle(b,at),BitConverter.ToSingle(b,at+4),BitConverter.ToSingle(b,at+8));
    static Quaternion Q(byte[] b,int at)=>new(BitConverter.ToSingle(b,at),BitConverter.ToSingle(b,at+4),BitConverter.ToSingle(b,at+8),BitConverter.ToSingle(b,at+12));
    static Vector3 Unit(Vector3 v){Check(Finite(v)&&v.LengthSquared()>1e-8f,"Degenerate synthetic pose axis.");return Vector3.Normalize(v);}
    static Vector3 Reject(Vector3 v,Vector3 unit)=>v-Vector3.Dot(v,unit)*unit;
    static HairPoseSolver.PoseFrame ReadLocal(byte[] b,int p){var t=P(b,p);var q=Q(b,p+16);var s=P(b,p+32);Check(Finite(t)&&Finite(s)&&s.X>0&&s.Y>0&&s.Z>0&&float.IsFinite(q.LengthSquared())&&Math.Abs(q.LengthSquared()-1)<.01f,"Invalid skeleton rest transform.");return new(t,Quaternion.Normalize(q)){Scale=s};}
    // Same bounded legacy body array structural scan as native lift fitter, but retain the full hierarchy.
    static int Var(byte[] b,ref int p,bool sign=false){Check(p<b.Length,"Truncated skeleton array.");int c=b[p++];bool neg=(c&1)!=0;int x=(c>>1)&63;int shift=6;while((c&128)!=0){Check(p<b.Length&&shift<=20,"Invalid skeleton varint.");c=b[p++];x|=(c&127)<<shift;shift+=7;}if(!sign)Check(!neg,"Unexpected signed skeleton value.");return neg?-x:x;}
    static Rig BodyRig(byte[] b)
    {
        Check(b.Length is >512 and <2*1024*1024&&b.AsSpan(0,8).SequenceEqual("blks0031"u8),"Unsupported body skeleton layout.");var matches=new List<Rig>();
        for(int start=32;start<b.Length-256;start++){
            if((b[start]&1)!=0)continue;int p=start;
            try{
                int n=Var(b,ref p);if(n is <32 or >1024||Var(b,ref p)!=4)continue;var parents=new int[n];for(int i=0;i<n;i++){parents[i]=Var(b,ref p,true);Check(i==0?parents[i]==-1:parents[i]>=0&&parents[i]<i,"Unordered body skeleton hierarchy.");}
                Check(Var(b,ref p)==n&&b[p++]==1,"Missing body bone name array.");var names=new string[n];
                for(int i=0;i<n;i++){int len=Var(b,ref p);Check(len is >=1 and <=64&&p+len<b.Length,"Invalid body bone name.");names[i]=Encoding.ASCII.GetString(b,p,len);p+=len;Check(names[i].All(c=>c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_'),"Noncanonical bone name.");}
                Check(names.Distinct(StringComparer.Ordinal).Count()==n,"Duplicate skeleton bone.");int h=Array.IndexOf(names,"j_kao"),a=Array.IndexOf(names,"j_kami_a"),t=Array.IndexOf(names,"j_kami_b");Check(h>=0&&a>=0&&t>=0&&parents[a]==h&&parents[t]==a&&BodyNames.All(names.Contains),"Unsupported body reference hierarchy.");
                Check(Var(b,ref p)==n&&p+48*n<=b.Length,"Missing body reference poses.");var nodes=new Node[n];for(int i=0;i<n;i++)nodes[i]=new(names[i],parents[i],ReadLocal(b,p+48*i));matches.Add(new(nodes));
            }catch(InvalidDataException){}catch(IndexOutOfRangeException){}catch(ArgumentOutOfRangeException){}
        }
        Check(matches.Count==1,"Body reference array missing/ambiguous.");return matches[0];
    }
    static Rig HairRig(byte[] b)=>new(NativeHairExport.ReadLegacyRig(b).Bones.Select(x=>new Node(x.Name,x.Parent,ReadLocal(x.Pose,0))).ToArray());
    static HairPoseSolver.PoseFrame Compose(HairPoseSolver.PoseFrame p,HairPoseSolver.PoseFrame c)=>new(p.Position+Vector3.Transform(c.Position*p.Scale,p.Rotation),Quaternion.Normalize(p.Rotation*c.Rotation)){Scale=p.Scale*c.Scale};
    static Dictionary<string,HairPoseSolver.PoseFrame> Frames(Rig r,HairPoseSolver.PoseFrame? linkedHead=null)
    {
        var result=new Dictionary<string,HairPoseSolver.PoseFrame>(StringComparer.Ordinal);foreach(var n in r.Bones){var frame=n.Parent<0?(linkedHead??n.Local):Compose(result[r.Bones[n.Parent].Name],n.Local);result.Add(n.Name,frame);}return result;
    }
    static HashSet<string> Subtree(Rig rig,string root){var r=new HashSet<string>(StringComparer.Ordinal);foreach(var n in rig.Bones)if(n.Name==root||n.Parent>=0&&r.Contains(rig.Bones[n.Parent].Name))r.Add(n.Name);Check(r.Count>0,"Missing synthetic pivot bone.");return r;}
    static void Rotate(Dictionary<string,HairPoseSolver.PoseFrame> p,HashSet<string> subset,Vector3 pivot,Vector3 axis,float degrees)
    {
        if(Math.Abs(degrees)<1e-5f)return;var q=Quaternion.CreateFromAxisAngle(Unit(axis),degrees*MathF.PI/180);foreach(string n in subset){var old=p[n];p[n]=old with{Position=pivot+Vector3.Transform(old.Position-pivot,q),Rotation=Quaternion.Normalize(q*old.Rotation)};}
    }
    static (Vector3 Up,Vector3 Back,Vector3 Lateral) Axes(Dictionary<string,HairPoseSolver.PoseFrame> p)
    {
        var up=Unit(p["j_sebo_c"].Position-p["j_sebo_b"].Position);var lateral=Unit(Reject(p["j_sako_r"].Position-p["j_sako_l"].Position,up));var back=Unit(Vector3.Cross(lateral,up));var front=Reject((p["j_mune_l"].Position+p["j_mune_r"].Position)*.5f-p["j_sebo_c"].Position,up);if(Vector3.Dot(back,front)>0)back=-back;return(up,back,lateral);
    }
    static HairPoseSolver.Chain[] BuildChains(byte[] physics,string[] names)
    {
        var file=PhybFile.Parse(physics);Check(file.Version==PhybFile.CurrentVersion&&file.ToBytes().AsSpan().SequenceEqual(physics),"Native hair physics could not be verified.");var mesh=names.ToHashSet(StringComparer.Ordinal);var plan=new List<HairPoseSolver.Chain>();
        foreach(var sim in file.Simulators){if(sim.Group is not (4 or 23)||(sim.Flags&PhybSimulatorFlags.Simulating)==0)continue;for(int c=0;c<sim.Chains.Count;c++){
            var chain=sim.Chains[c];if(sim.Pins.Any(p=>p.Chain==c))continue;var named=chain.Nodes.TakeWhile(n=>!string.IsNullOrEmpty(n.Bone.Text)).ToArray();if(named.Length<2||named.Length>24||chain.Nodes.Skip(named.Length).Any(n=>!string.IsNullOrEmpty(n.Bone.Text)))continue;
            var ns=named.Select(n=>n.Bone.Text).ToArray();if(ns.Distinct(StringComparer.Ordinal).Count()!=ns.Length||ns.Any(n=>!mesh.Contains(n)||BodyNames.Contains(n,StringComparer.Ordinal)||!PhybName.IsValid(n)||!(n.StartsWith("j_ex_h",StringComparison.Ordinal)||n.StartsWith("j_kami_",StringComparison.Ordinal)||n.StartsWith("hair_",StringComparison.Ordinal)||n.StartsWith("xk_hair",StringComparison.Ordinal))))continue;
            var anchors=new HairPoseSolver.Anchor?[ns.Length];bool ambiguous=false;for(int n=1;n<ns.Length;n++){var valid=sim.Attracts.Where(a=>a.Chain==c&&a.Node==n&&(a.Bone.Text is "j_sebo_a" or "j_sebo_b" or "j_sebo_c")&&float.IsFinite(a.Stiffness)&&a.Stiffness>0&&Finite(a.Offset)&&a.Offset.LengthSquared()<4f).ToArray();if(valid.Length>1){ambiguous=true;break;}if(valid.Length==1)anchors[n]=new(valid[0].Bone.Text,valid[0].Offset);}
            if(!ambiguous&&anchors.Any(a=>a is not null))plan.Add(new(ns,anchors));
        }}var dup=plan.SelectMany(c=>c.NamedBones).GroupBy(n=>n,StringComparer.Ordinal).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);plan.RemoveAll(c=>c.NamedBones.Any(dup.Contains));return plan.ToArray();
    }
    // Generic, rounded anatomical archetypes in SOURCE PARENT LOCAL axes. They express
    // broad joint articulation in degrees, not source animation assets, measured transforms,
    // character identifiers, or a particular character's calibrated results. Upright/seated/
    // prone posture is generated through the exact user-local FK hierarchy each time.
    sealed record Archetype(float RootTilt,float RootSway,Vector3 Lumbar,Vector3 Chest,Vector3 Neck,Vector3 Head,
        Vector3 ShoulderL,Vector3 ShoulderR,Vector3 BreastL,Vector3 BreastR,Vector3 ArmL,Vector3 ArmR);
    static Archetype MotionCentral(string label,int i,int count)
    {
        float phase=(float)i/(count-1),s=MathF.Sin(phase*MathF.PI*2),c=MathF.Cos(phase*MathF.PI*2),v=.5f-.5f*MathF.Cos(phase*MathF.PI);
        var upright=new Archetype(2+2*s,2*c,new(5+3*s,5,-5+2*c),new(0,-5,2*s),new(5,5,5+3*s),new(-10+5*s,0,10+3*c),
            new(-2.5f+2*s,0,0),new(-2.5f-2*s,0,0),new(0,0,-2.5f),new(0,0,-2.5f),new(25,-25,-50),new(-25,25,-50));
        if(label is "Standing look left" or "Standing look right"){
            float dir=label=="Standing look left"?1:-1;float yaw=dir*(25+55*v);
            return upright with{Chest=new(.25f*yaw,-5,2*s),Neck=new(5+.55f*yaw,5+3*c,5+3*s),Head=new(-10+.20f*yaw,-5*dir,5+3*c)};
        }
        if(label=="Standing look up")return upright with{Neck=new(5+3*s,5,-10-20*v),Head=new(-5+3*s,-5,-10-15*v)};
        if(label=="Standing look down")return upright with{Neck=new(5+3*s,5,25+20*v),Head=new(-5+3*s,-5,10+20*v)};
        if(label=="Idle swaying")return upright with{RootTilt=2+3*s,RootSway=5*c,Head=new(-10+8*s,3*c,10+3*s),Neck=new(5+2*s,5+2*c,5+3*s)};
        if(label=="Walking / turning")return upright with{RootTilt=15+8*s,RootSway=8*c,Lumbar=new(5*s,3*c,5+3*s),Chest=new(10*s,5,3*c),Neck=new(15*s,5*c,-15+8*c),Head=new(8*s,-3*c,5*s),ShoulderL=new(-5+5*s,5*c,0),ShoulderR=new(5+5*s,-5*c,0)};
        if(label=="Sitting / head movement"){
            // Resting and extended seated poses are one broad continuum. The pelvis remains
            // level, lumbar flex drives torso lean, and the neck/head extend to compensate.
            float t=v;return new(1+2*s,2*c,new(0+3*s,0,30+5*c),new(-5+2*s,0,-10+3*c),new(5+3*s,0,-15-30*t),new(0+3*s,0,-25*t),
                new(-5+2*s,0,0),new(10-2*s,0,5),new(-2.5f,0,-2.5f),new(2.5f,0,-2.5f),new(-10,-40,-35),new(15,40,-35));
        }
        if(label=="Prone / head movement")return new(72+10*v,2*s,new(0,0,-5+3*s),new(0,0,-5+3*c),new(0,-5,-30-10*v),new(0,0,-35-10*v),
            new(-5,12+6*v,0),new(5,-12-6*v,0),new(0,0,-2.5f),new(-2.5f,0,-5-5*v),new(-85,-45,-10),new(85,45,10));
        if(label=="Standing neutral")return upright;
        throw new InvalidDataException("Unknown procedural pose label.");
    }

    static Archetype Motion(string label,int i,int count)
    {
        float phase=(float)i/(count-1),s=MathF.Sin(phase*MathF.PI*2),c=MathF.Cos(phase*MathF.PI*2),v=.5f-.5f*MathF.Cos(phase*MathF.PI);
        float side=MathF.Sin(i*2.39996323f),side2=MathF.Cos(i*2.39996323f);var upright=new Archetype(2+2*s,2*c,new(5+3*s,5+2*side,-5+2*c),new(0,-5+2*side2,2*s),new(5,5+3*side,5+3*s),new(-7.5f+5*s,3*side2,10+3*c),
            new(-2.5f+2*s,0,0),new(-2.5f-2*s,0,0),new(0,0,-2.5f),new(0,0,-2.5f),new(25,-25,-50),new(-25,25,-50));
        if(label is "Standing look left" or "Standing look right"){
            float dir=label=="Standing look left"?1:-1;float yaw=dir*(25+55*v);
            return upright with{Chest=new(.25f*yaw,-5+3*side,2*s),Neck=new(5+.55f*yaw,5+3*c+3*side,5+3*s),Head=new(-7.5f+.20f*yaw,-5*dir+4*side2,5+3*c)};
        }
        if(label=="Standing look up")return upright with{Neck=new(5+3*s,5+4*side,-10-20*v),Head=new(-5+3*s,-5+4*side2,-10-15*v)};
        if(label=="Standing look down")return upright with{Neck=new(5+3*s,5+4*side,25+20*v),Head=new(-5+3*s,-5+4*side2,10+20*v)};
        if(label=="Idle swaying")return upright with{RootTilt=2+3*s,RootSway=5*c,Head=new(-10+8*s,3*c,10+3*s),Neck=new(5+2*s,5+2*c,5+3*s)};
        if(label=="Walking / turning")return upright with{RootTilt=15+8*s,RootSway=8*c,Lumbar=new(5*s,3*c,5+3*s),Chest=new(10*s,5,3*c),Neck=new(15*s,5*c,-15+8*c),Head=new(8*s,-3*c,5*s),ShoulderL=new(-5+5*s,5*c,0),ShoulderR=new(5+5*s,-5*c,0)};
        if(label=="Sitting / head movement"){
            // Resting and extended seated poses are one broad continuum. The pelvis remains
            // level, lumbar flex drives torso lean, and the neck/head extend to compensate.
            float t=v;return new(1+2*s,2*c,new(0+3*s,3*side,30+7*c),new(-5+2*s,3*side2,-10+4*c),new(5+3*s,5*side,-15-30*t),new(0+3*s,5*side2,-25*t),
                new(-5+2*s,4*side,0),new(10-2*s,-4*side,5),new(-2.5f,0,-2.5f+3*side),new(2.5f,0,-2.5f-3*side),new(-10,-40,-35),new(15,40,-35));
        }
        if(label=="Prone / head movement")return new(72+10*v,2*s,new(0,2*side,-5+3*s),new(0,3*side2,-5+3*c),new(0,-5+5*side,-30-10*v),new(0,5*side2,-35-10*v),
            new(-5,12+6*v+3*side,0),new(5,-12-6*v+3*side2,0),new(0,0,-2.5f+3*side),new(-2.5f,0,-5-5*v-3*side),new(-85,-45,-10),new(85,45,10));
        if(label=="Standing neutral")return upright;
        throw new InvalidDataException("Unknown procedural pose label.");
    }
    static void LocalArticulate(Dictionary<string,HairPoseSolver.PoseFrame> p,Rig rig,string name,Vector3 degrees)
    {
        float angle=degrees.Length();if(angle<1e-5f)return;var ni=Array.FindIndex(rig.Bones,x=>x.Name==name);Check(ni>0,"Source canonical joint missing from hierarchy.");
        var parent=p[rig.Bones[rig.Bones[ni].Parent].Name];var axis=Vector3.Transform(degrees/angle,parent.Rotation);Rotate(p,Subtree(rig,name),p[name].Position,axis,angle);
    }
    static Dictionary<string,HairPoseSolver.PoseFrame> BuildBodyPose(Rig rig,Dictionary<string,HairPoseSolver.PoseFrame> rest,string label,int i,int count,bool combined=false)
    {
        int stages=count/2;var m=i<stages?MotionCentral(label,i,stages):Motion(label,i-stages,stages);if(combined&&i>=stages&&label is ("Standing look left" or "Standing look right")){float v=(float)(i-stages)/Math.Max(1,stages-1);float pitch=12+26*MathF.Sin(v*MathF.PI);m=m with{Neck=m.Neck+new Vector3(0,0,-pitch*.55f),Head=m.Head+new Vector3(0,0,-pitch*.45f)};}var p=new Dictionary<string,HairPoseSolver.PoseFrame>(rest,StringComparer.Ordinal);var initial=Axes(rest);var all=rest.Keys.ToHashSet(StringComparer.Ordinal);
        float sign=Vector3.Dot(Vector3.Cross(initial.Lateral,initial.Up),initial.Back)>0?1:-1;
        Rotate(p,all,p["j_sebo_a"].Position,initial.Lateral,-sign*m.RootTilt);Rotate(p,all,p["j_sebo_a"].Position,initial.Up,m.RootSway);
        LocalArticulate(p,rig,"j_sebo_b",m.Lumbar);LocalArticulate(p,rig,"j_sebo_c",m.Chest);
        LocalArticulate(p,rig,"j_sako_l",m.ShoulderL);LocalArticulate(p,rig,"j_sako_r",m.ShoulderR);
        LocalArticulate(p,rig,"j_mune_l",m.BreastL);LocalArticulate(p,rig,"j_mune_r",m.BreastR);
        LocalArticulate(p,rig,"j_kubi",m.Neck);LocalArticulate(p,rig,"j_kao",m.Head);
        if(p.ContainsKey("j_ude_a_l")&&p.ContainsKey("j_ude_a_r")){LocalArticulate(p,rig,"j_ude_a_l",m.ArmL);LocalArticulate(p,rig,"j_ude_a_r",m.ArmR);}
        return p;
    }
    static Quaternion Swing(Vector3 a,Vector3 b){a=Unit(a);b=Unit(b);float d=Math.Clamp(Vector3.Dot(a,b),-1f,1f);if(d<-.99999f)return Quaternion.CreateFromAxisAngle(Unit(Vector3.Cross(a,Math.Abs(a.X)<.7f?Vector3.UnitX:Vector3.UnitY)),MathF.PI);return Quaternion.Normalize(new Quaternion(Vector3.Cross(a,b),1+d));}
    static Vector3 Cone(Vector3 aim,Vector3 axis,float angle){aim=Unit(aim);axis=Unit(axis);if(angle<=0||angle>=MathF.PI-1e-5f)return aim;float cosine=Math.Clamp(Vector3.Dot(aim,axis),-1f,1f);if(cosine>=MathF.Cos(angle))return aim;var t=Reject(aim,axis);if(t.LengthSquared()<1e-8f)t=Vector3.Cross(axis,Math.Abs(axis.X)<.7f?Vector3.UnitX:Vector3.UnitY);return Unit(MathF.Cos(angle)*axis+MathF.Sin(angle)*Unit(t));}
    static (PhybSimulator Sim,int Index,PhybChain Chain) SourceChain(byte[] bytes,string[] names){var ph=PhybFile.Parse(bytes);var hits=ph.Simulators.SelectMany(s=>s.Chains.Select((c,i)=>(Sim:s,Index:i,Chain:c))).Where(x=>x.Chain.Nodes.Select(n=>n.Bone.Text).SequenceEqual(names.Append(""))).ToArray();Check(hits.Length==1,"Ambiguous source native chain.");return hits[0];}
    // Quasi-static projected source-chain surrogate. Original native anchor offsets, gravity scales,
    // fixed source lengths and parent-local cone limits constrain an FK baseline. The live solver
    // is exact; this pre-physics approximation is intentionally not called native Havok simulation.
    static void Settle(Dictionary<string,HairPoseSolver.PoseFrame> p,Rig rig,(PhybSimulator Sim,int Index,PhybChain Chain) source,float torsoUpright)
    {
        var c=source.Chain;var ns=c.Nodes.Take(c.Nodes.Count-1).Select(n=>n.Bone.Text).ToArray();
        for(int i=0;i<ns.Length;i++){
            string n=ns[i];var old=p[n];var child=i+1<ns.Length?p[ns[i+1]].Position:old.Position+Vector3.Transform(c.LastBoneOffset,old.Rotation);var baseDir=Unit(child-old.Position);var node=c.Nodes[i];var next=c.Nodes[i+1];
            // Approximate gravity in model axes. At low torso-upright angles the original torso
            // anchors dominate; the actual source collider response cannot be simulated here.
            float gravity=Math.Max(0,next.GravityScale)*.008f*(.1f+.9f*torsoUpright);float animation=Math.Max(0,next.AttractByAnimation);Vector3 aim=baseDir*animation-Vector3.UnitY*gravity;float sum=animation+gravity;
            foreach(var a in source.Sim.Attracts.Where(a=>a.Chain==source.Index&&a.Node==i+1))if(a.Stiffness>0&&p.TryGetValue(a.Bone.Text,out var anchor)){
                var target=anchor.Position+Vector3.Transform(a.Offset*anchor.Scale,anchor.Rotation);if(Vector3.DistanceSquared(target,old.Position)>1e-8f){aim+=a.Stiffness*Unit(target-old.Position);sum+=a.Stiffness;}}
            if(sum<1e-8f||aim.LengthSquared()<1e-8f)aim=baseDir;
            int ri=Array.FindIndex(rig.Bones,x=>x.Name==n);Check(ri>=0&&rig.Bones[ri].Parent>=0,"Source native chain parent is missing.");var parent=p[rig.Bones[rig.Bones[ri].Parent].Name];if(node.ConeAxisOffset.LengthSquared()>1e-8f)aim=Cone(aim,Vector3.Transform(node.ConeAxisOffset,parent.Rotation),node.ConeMaxAngle);
            var dq=Swing(baseDir,aim);foreach(string k in Subtree(rig,n)){var f=p[k];p[k]=f with{Position=old.Position+Vector3.Transform(f.Position-old.Position,dq),Rotation=Quaternion.Normalize(dq*f.Rotation)};}
        }
    }
    internal static byte[] Generate(NativeHairExport.Assets assets,byte[] bodySkeleton,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift,HairPoseSolver.Chain[]? chains=null,HairMeshClearance.Sample[]? parentSamples=null,bool preserveNativeUpright=false)
        =>GenerateCore(assets,bodySkeleton,settings,lift,chains,parentSamples,preserveNativeUpright,false);

    internal static byte[] GenerateContactSweep(NativeHairExport.Assets assets,byte[] bodySkeleton,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift)
        =>GenerateCore(assets,bodySkeleton,settings,lift,null,null,false,true);

    static byte[] GenerateCore(NativeHairExport.Assets assets,byte[] bodySkeleton,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift,HairPoseSolver.Chain[]? chains,HairMeshClearance.Sample[]? parentSamples,bool preserveNativeUpright,bool combined)
    {
        Check(lift.Auto&&lift.BodyRelative&&lift.Combine&&lift.RedOnly,"One-click native fit currently requires automatic body-relative lift and rigid red-axis turn settings.");
        Check(NativeHairExport.Hash(assets.Skeleton)==assets.SkeletonSha256&&assets.BodySkeletonSha256 is not null&&NativeHairExport.Hash(bodySkeleton)==assets.BodySkeletonSha256,"Current skeleton hashes are not verified.");
        _=NativeHairLiftFitter.ReadBodyReference(bodySkeleton,assets.BodyPhysics);
        var body=BodyRig(bodySkeleton);var hair=HairRig(assets.Skeleton);var bodyRest=Frames(body);var hairRest=Frames(hair,bodyRest["j_kao"]);
        var names=HairCollision.ModelBones(assets.Model);chains??=BuildChains(assets.HairPhysics,names);
        Check(chains.Length==1&&chains[0].NamedBones.Length==3&&chains[0].NamedBones.All(hairRest.ContainsKey),"One-click native fit requires one verified three-bone custom back chain.");
        var chain=chains[0].NamedBones;Check(chain.All(n=>!bodyRest.ContainsKey(n)),"Ambiguous shared chain bone.");var bodyChain=SourceChain(assets.BodyPhysics,new[]{"j_kami_a","j_kami_b"});var hairChain=SourceChain(assets.HairPhysics,chain);
        var affected=Subtree(body,"j_kami_a");var hairAffected=new HashSet<string>(StringComparer.Ordinal);foreach(string shared in hairRest.Keys.Where(bodyRest.ContainsKey))if(affected.Contains(shared))hairAffected.UnionWith(Subtree(hair,shared));affected.UnionWith(hairAffected);
        var rest=new Dictionary<string,HairPoseSolver.PoseFrame>(bodyRest,StringComparer.Ordinal);foreach(var item in hairRest){if(rest.TryGetValue(item.Key,out var prior)){Check(item.Key=="j_kao","Unsupported shared body/hair bone; resolve exact connection first.");}else rest.Add(item.Key,item.Value);}
        var targets=names.Where(n=>n.StartsWith("j_kami_",StringComparison.Ordinal)).Concat(chains.SelectMany(c=>c.NamedBones)).Distinct().Take(64).ToArray();parentSamples??=HairMeshClearance.Read(assets.Model,targets,96,.08f);
        var bound=HairMeshClearance.BindWeighted(parentSamples,rest,affected);Check(bound.Length>=3,"Not enough exact weighted hair samples.");
        var selected=BodyNames.Concat(new[]{"j_ude_a_l","j_ude_a_r"}.Where(rest.ContainsKey)).Append("j_kami_a").Concat(chain.Order(StringComparer.Ordinal)).ToArray();Check(selected.All(n=>Vector3.Distance(rest[n].Scale,Vector3.One)<.001f),"One-click native fit does not support reference bone scaling.");
        var cap=new HairCalibrationCapture();var binding=new HairCalibrationCapture.Binding(new(NativeHairExport.Hash(assets.Model),NativeHairExport.Hash(assets.HairPhysics),NativeHairExport.Hash(assets.BodyPhysics)),settings,lift,chains,bodyRest["j_kao"],bodyRest["j_sebo_c"]);
        long now=0;const int count=30;
        // Optional source-only posture-relative target. Never alter ordinary
        // generated samples or bytes when this mode is off (or the neutral
        // target is already genuinely zero). Recompute the first clip before
        // export so the full neutral median, never a partial running sample,
        // controls the subtraction. No runtime pose or character data read.
        (Dictionary<string,HairPoseSolver.PoseFrame> Pose,Vector3 Offset,int PointCount) FrameInput(string label,int i)
        {
                var b=BuildBodyPose(body,bodyRest,label,i,count,combined);var ax=Axes(b);
                var pose=new Dictionary<string,HairPoseSolver.PoseFrame>(b,StringComparer.Ordinal);foreach(var (name,frame) in Frames(hair,b["j_kao"]))if(name!="j_kao")pose.Add(name,frame);
                var upright=HairPoseSolver.UprightChainFactor(ax.Up);Settle(pose,body,bodyChain,upright);Settle(pose,hair,hairChain,upright);var points=HairMeshClearance.SkinWeighted(bound,pose);var offset=HairPoseSolver.HairALiftWeighted(pose,chains,settings,lift,points)??throw new InvalidDataException("Synthetic weighted lift unavailable.");
            return (pose,offset,points.Length);
        }
        float neutralBaseline=0,neutralMin=0,neutralMax=0;bool normalized=false;var proneResidual=new List<float>();
        if(preserveNativeUpright){
            var neutral=Enumerable.Range(0,count).Select(i=>FrameInput("Standing neutral",i).Offset.Length()).Order().ToArray();
            Check(neutral.All(float.IsFinite),"Invalid synthetic neutral lift.");neutralBaseline=neutral[count/2];neutralMin=neutral[0];neutralMax=neutral[^1];
            Check(neutralBaseline<=.060001f,"Synthetic upright lift exceeds 6 cm; posture-relative export unsupported. Check the original hair/body clearance and settings.");
            normalized=neutralMax>.000001f;
            if(normalized)Check(neutralBaseline>.002f,"Synthetic upright response is inconsistent; posture-relative export unsupported.");
        }
        foreach(var label in HairCalibrationCapture.Labels){Check(cap.Begin(label,binding,now),"Synthetic clip begin failed.");
            for(int i=0;i<count;i++){
                var (pose,offset,pointCount)=FrameInput(label,i);
                if(normalized){
                    if(label is "Standing neutral" or "Idle swaying")offset=Vector3.Zero;
                    else if(offset.LengthSquared()>1e-8f)offset=Vector3.Normalize(offset)*Math.Max(0,offset.Length()-neutralBaseline);
                    if(label=="Prone / head movement")proneResidual.Add(offset.Length());
                }
                var angle=HairPoseSolver.RedAxisHeadTurn(pose,chains,binding.ReferenceHead,binding.ReferenceTorso,Math.Clamp(lift.ChainStrength,.1f,1f),Math.Clamp(lift.ChainRotation,0,100f),lift.ReverseRed,lift.SuppressProne)??throw new InvalidDataException("Synthetic red-axis turn unavailable.");
                var corrected=new Dictionary<string,HairPoseSolver.PoseFrame>(pose,StringComparer.Ordinal);foreach(var n in affected)if(corrected.TryGetValue(n,out var frame))corrected[n]=frame with{Position=frame.Position+offset};
                var root=corrected[chain[0]];var rotated=HairPoseSolver.ApplyRedAxis(root.Rotation,angle);var dq=Quaternion.Normalize(rotated*Quaternion.Inverse(root.Rotation));foreach(var n in Subtree(hair,chain[0])){var f=corrected[n];corrected[n]=f with{Position=root.Position+Vector3.Transform(f.Position-root.Position,dq),Rotation=Quaternion.Normalize(dq*f.Rotation)};}
                var frameData=selected.Select(n=>new HairCalibrationCapture.Bone(n,HairCalibrationCapture.Pose.From(pose[n]),HairCalibrationCapture.Pose.From(corrected[n]))).ToArray();cap.Add(now+HairCalibrationCapture.LeadInMs+i*100,settings,lift,offset,angle,pointCount,frameData);
            }cap.WantsFrame(now+HairCalibrationCapture.LeadInMs+HairCalibrationCapture.DurationMs);Check(!cap.Active,"Synthetic clip finish failed.");now+=9000;
        }
        if(normalized){var upper=proneResidual.OrderByDescending(x=>x).Take(Math.Max(3,proneResidual.Count/3)).Order().ToArray();Check(upper.Length>=3&&upper[upper.Length/2]>=.04f,"Less than 4 cm of additional prone clearance remains after synthetic upright normalization; posture-relative export unsupported.");}
        var json=JsonNode.Parse(cap.ExportForFit())!.AsObject();json["InputProvenance"]="synthetic reference-skeleton sweep (not measured native animation or physics; unsmoothed live solver targets)";
        if(normalized){json["InputProvenance"]="synthetic reference-skeleton sweep (posture-relative additional clearance; synthetic upright baseline subtracted; not measured native animation or physics)";json["SyntheticNeutralPolicy"]="preserve-native-upright-v1";json["SyntheticNeutralBaselineCm"]=neutralBaseline*100;json["SyntheticNeutralMinCm"]=neutralMin*100;json["SyntheticNeutralMaxCm"]=neutralMax*100;json["SyntheticNeutralWarning"]="Experimental posture-relative target: preserve existing native upright hair; subtract a synthetic clearance baseline, not a measured live pose. It cannot repair actual upright clipping.";}
        var data=JsonSerializer.SerializeToUtf8Bytes(json);
        _=NativeHairExport.ReadCapture(data,assets);return data;
    }
}
