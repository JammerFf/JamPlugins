using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace JTweaks.Hair;

// Private capture-to-native approximation. A geometric fit is not native engine
// verification. Callers must never auto-install or share a candidate without
// independently validating the resolved assets and in-game result.
internal static partial class NativeHairLiftFitter
{
    internal sealed record BodyReference(Vector3 HairAP, Quaternion HairAQ, Vector3 HairBLocalP, Quaternion HairBLocalQ, Vector3 TipOffset, string SkeletonHash, string Provenance, float? AlignmentRadius);
    internal sealed record ClipMetric(string Label,int Samples,float DesiredLiftCm,float PositionRmsCm,float PositionMaxCm,float PreAngleRmsDegrees,float LateralAngleRmsDegrees,float WorstPositionRmsCm,float WorstAngleRmsDegrees,bool Passed);
    internal sealed record PreviewMetric(string Label,float MaxPredictedLiftCm,float WorstPositionRmsCm,float WorstAngleRmsDegrees,float MaxAngleDegrees,bool WithinCones,bool Bounded);
    internal sealed record LiftDiagnostics(bool CandidatePassed,bool FitScopePassed,bool ExperimentalPreviewEligible,PreviewMetric[] FullCapturePreview,string Scope,int TrainingSamples,int HeldSamples,string[] HeldWholeClips,string[] AnchorBones,float GuideReachCm,float GeometryPositionRmsCm,float GeometryPreRmsDegrees,float MaxOffsetCm,ClipMetric[] Clips,string Warning);
    internal sealed record LiftResult(NativeHairExport.LiftPlan Plan,LiftDiagnostics Diagnostics);
    private sealed record F(string Label,int Index,Dictionary<string,NativeHairExport.Pose> P,Vector3 Target,Quaternion Q,float Lift);
    private sealed record A(string Name,float Weight,Vector3 Offset);
    private sealed record NodeFit(A[] Anchors,float Score);
    private sealed record Geom(Vector3 G,float Length,Quaternion GuideQ,float Pos,float Angle,float Cost);
    private static void Check(bool ok,string msg){if(!ok)throw new InvalidDataException(msg);}
    private static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z)&&v.LengthSquared()<100f;
    private static Vector3 Unit(Vector3 v){if(!Finite(v)||v.LengthSquared()<1e-10f)throw new InvalidDataException("Degenerate vector in lift fit.");return Vector3.Normalize(v);}
    private static Quaternion Unit(Quaternion q){Check(float.IsFinite(q.LengthSquared())&&q.LengthSquared()>1e-10f&&q.LengthSquared()<=16f,"Invalid lift quaternion.");return Quaternion.Normalize(q);}
    private static Quaternion Swing(Vector3 a,Vector3 b){a=Unit(a);b=Unit(b);float d=Math.Clamp(Vector3.Dot(a,b),-1f,1f);if(d<-.99999f){var ortho=MathF.Abs(a.X)<.7f?Vector3.UnitX:Vector3.UnitY;return Quaternion.CreateFromAxisAngle(Unit(Vector3.Cross(a,ortho)),MathF.PI);}return Unit(new Quaternion(Vector3.Cross(a,b),1+d));}
    private static float Angle(Quaternion a,Quaternion b)=>MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Unit(a),Unit(b))),0f,1f))*2f*180f/MathF.PI;
    private static float[] V(Vector3 p)=>[p.X,p.Y,p.Z]; private static float[] Q(Quaternion p)=>[p.X,p.Y,p.Z,p.W];
    private static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    private static float Get(Vector3 v,int i)=>i==0?v.X:i==1?v.Y:v.Z;
    private static Vector3 Axis(int i)=>i==0?Vector3.UnitX:i==1?Vector3.UnitY:Vector3.UnitZ;
    private static float Ft(byte[] b,int at)=>BitConverter.ToSingle(b,at);
    private static Vector3 VP(byte[] b,int at)=>new(Ft(b,at),Ft(b,at+4),Ft(b,at+8));
    private static Quaternion VQ(byte[] b,int at)=>new(Ft(b,at),Ft(b,at+4),Ft(b,at+8),Ft(b,at+12));
    // Legacy marked varint arrays. Strict counts, parent hierarchy, unique names,
    // finite reference transforms, and canonical parent relations. Scan structural
    // candidates, never a race/hairstyle-specific offset. Refuse ambiguity/new format.
    private static int Var(byte[] b,ref int p,bool sign=false){Check(p<b.Length,"Truncated skeleton array.");int c=b[p++];bool neg=(c&1)!=0;int x=(c>>1)&63;int shift=6;while((c&128)!=0){Check(p<b.Length&&shift<=20,"Invalid skeleton varint.");c=b[p++];x|=(c&127)<<shift;shift+=7;}if(!sign)Check(!neg,"Unexpected signed skeleton value.");return neg?-x:x;}
    internal static BodyReference ReadBodyReference(byte[] skeleton,byte[] bodyPhysics)
    {
        Check(skeleton.Length is >512 and <2*1024*1024&&skeleton.AsSpan(0,8).SequenceEqual("blks0031"u8),"Unsupported body SKLB layout; no trusted Hair A bind.");
        var hits=new List<(Vector3 p,Quaternion q,Vector3 t,Quaternion tq)>();
        for(int start=32;start<skeleton.Length-256;start++){
            // Body layouts have 32+ native reference bones, tagged signed-parent array type 4.
            if((skeleton[start]&1)!=0)continue;int p=start;
            try{
                int n=Var(skeleton,ref p);if(n is <32 or >1024||Var(skeleton,ref p)!=4)continue;
                var parents=new int[n];for(int i=0;i<n;i++){parents[i]=Var(skeleton,ref p,true);Check(i==0?parents[i]==-1:parents[i]>=0&&parents[i]<i,"Unordered body skeleton hierarchy.");}
                Check(Var(skeleton,ref p)==n&&skeleton[p++]==1,"Missing body bone name array.");var names=new string[n];
                for(int i=0;i<n;i++){int len=Var(skeleton,ref p);Check(len is >=1 and <=64&&p+len<skeleton.Length,"Invalid body bone name.");names[i]=Encoding.ASCII.GetString(skeleton,p,len);p+=len;Check(names[i].All(c=>c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_'),"Noncanonical bone name.");}
                Check(names.Distinct(StringComparer.Ordinal).Count()==n,"Duplicate skeleton bone.");int h=Array.IndexOf(names,"j_kao"),a=Array.IndexOf(names,"j_kami_a"),t=Array.IndexOf(names,"j_kami_b");Check(h>=0&&a>=0&&t>=0&&parents[a]==h&&parents[t]==a,"Unsupported Hair A/B parent hierarchy.");
                Check(Var(skeleton,ref p)==n&&p+48*n<=skeleton.Length,"Missing body reference poses.");
                for(int i=0;i<n;i++){int k=p+48*i;var pos=VP(skeleton,k);var q=VQ(skeleton,k+16);var s=VP(skeleton,k+32);Check(Finite(pos)&&Finite(s)&&s.X>0&&s.Y>0&&s.Z>0&&Math.Abs(q.LengthSquared()-1)<.01f,"Invalid body reference transform.");if(i==h||i==a||i==t)Check(Vector3.Distance(s,Vector3.One)<.001f,"Nonunit Hair A/B bind scale unsupported.");}
                var ap=VP(skeleton,p+48*a);var aq=Unit(VQ(skeleton,p+48*a+16));var bp=VP(skeleton,p+48*t);var bq=Unit(VQ(skeleton,p+48*t+16));Check(ap.Length() is >.005f and <.45f&&bp.Length() is >.005f and <.45f,"Hair A/B bind length unsupported.");hits.Add((ap,aq,bp,bq));
            }catch(InvalidDataException){}catch(IndexOutOfRangeException){}catch(ArgumentOutOfRangeException){}
        }
        Check(hits.Count==1,"Body reference array missing/ambiguous; cannot safely replace weighted Hair A.");var r=hits[0];var ph=PhybFile.Parse(bodyPhysics);Check(ph.Extension is null&&ph.ToBytes().SequenceEqual(bodyPhysics),"Unsupported body PHyb format.");
        var chains=ph.Simulators.SelectMany(s=>s.Chains).Where(c=>c.Nodes.Select(n=>n.Bone.Text).SequenceEqual(new[]{"j_kami_a","j_kami_b",""})).ToArray();Check(chains.Length==1,"Expected one native body Hair A/B chain.");var tip=chains[0].LastBoneOffset;Check(Finite(tip)&&tip.Length() is >.005f and <.45f,"Invalid native Hair B tip.");
        var alignment=ph.Collision.Capsules.Where(c=>c.Name.Text=="x_twist"&&c.Radius is >.005f and <.2f).ToArray();var hash=Hash(skeleton);return new(r.p,r.q,r.t,r.tq,tip,hash,"legacy-0031-body-reference:"+hash,alignment.Length==1?alignment[0].Radius:null);
    }
    private static F[] Frames(NativeHairExport.Capture c,BodyReference r,bool core,bool adaptive=false)
    {
        var result=new List<F>();foreach(var s in c.Samples){
            if(core&&s.Label is not ("Standing neutral" or "Idle swaying" or "Sitting / head movement" or "Prone / head movement"))continue;
            if(!s.Baseline.TryGetValue("j_kami_a",out var a)||!s.Corrected.TryGetValue("j_kami_a",out var b)||!s.Baseline.ContainsKey("j_sebo_c"))throw new InvalidDataException("Missing recorded Hair A/torso; lift capture unsupported.");
            Check(Vector3.Distance(b.P-a.P,s.AppliedLift)<.003f&&Angle(a.Q,b.Q)<.5f,"Recorded Hair A correction is not a pure translation; cannot isolate native lift.");
            Check(Vector3.Distance(a.P,r.HairAP)<.008f,"Recorded Hair A baseline position differs from verified bind; translation/scaled pose layout unsupported.");
            Check(s.AppliedLift.Length()<(adaptive?.450001f:.45f),"Lift exceeds prototype reach.");result.Add(new(s.Label,s.Index,s.Baseline,b.P,b.Q,s.AppliedLift.Length()));
        }
        Check(result.GroupBy(s=>s.Label).All(g=>g.Count()>=10)&&result.Any(f=>f.Lift>(adaptive?.002f:.006f))&&(adaptive||result.Any(f=>f.Lift<.002f)),"Need captured neutral and lifted samples.");return result.ToArray();
    }
    private static F[] Downsample(F[] data,int perClip)=>data.GroupBy(f=>f.Label).SelectMany(g=>{var a=g.ToArray();return Enumerable.Range(0,Math.Min(perClip,a.Length)).Select(i=>a[(int)Math.Round(i*(a.Length-1.0)/Math.Max(1,Math.Min(perClip,a.Length)-1))]);}).ToArray();
    private static double[] Solve(double[,] a,double[] b)
    {
        int n=b.Length;var x=new double[n];for(int i=0;i<n;i++){int k=i;for(int j=i+1;j<n;j++)if(Math.Abs(a[j,i])>Math.Abs(a[k,i]))k=j;if(Math.Abs(a[k,i])<1e-10)return new double[n];if(k!=i){for(int j=i;j<n;j++)(a[i,j],a[k,j])=(a[k,j],a[i,j]);(b[i],b[k])=(b[k],b[i]);}double d=a[i,i];for(int j=i;j<n;j++)a[i,j]/=d;b[i]/=d;for(int k2=0;k2<n;k2++){if(k2==i)continue;double m=a[k2,i];for(int j=i;j<n;j++)a[k2,j]-=m*a[i,j];b[k2]-=m*b[i];}}Array.Copy(b,x,n);return x;
    }
    private static void Row(double[,] A,double[] B,double[] v,double r,double w){double z=w*w;for(int i=0;i<v.Length;i++){B[i]+=v[i]*r*z;for(int j=0;j<v.Length;j++)A[i,j]+=v[i]*v[j]*z;}}
    private static Quaternion Pre(BodyReference r,Vector3 g,Vector3 p,Quaternion target){var q=Unit(Swing(r.HairAP-g,p-g)*r.HairAQ);return Unit(Swing(Vector3.Transform(Vector3.UnitX,q),Vector3.Transform(Vector3.UnitX,target))*q);}
    private static Geom? GeometryScore(BodyReference r,F[] fs,Vector3 g)
    {
        float len=Vector3.Distance(g,r.HairAP);if(!Finite(g)||g.Length()>.65f||len is <.045f or >.55f)return null;double p=0,q=0;float max=0;
        foreach(var f in fs){var d=f.Target-g;if(d.Length()<.025f)return null;var x=g+len*Unit(d);float err=Vector3.Distance(x,f.Target);max=Math.Max(max,err);p+=err*err;float a=Angle(Pre(r,g,x,f.Q),f.Q);q+=a*a;}
        var rms=(float)Math.Sqrt(p/fs.Length);var angle=(float)Math.Sqrt(q/fs.Length);float cost=rms+.3f*max+.12f*r.HairBLocalP.Length()*MathF.PI/180*angle;
        return new(g,len,Swing(Vector3.UnitX,r.HairAP-g),rms,angle,cost);
    }
    private static Geom FitGeometry(BodyReference r,F[] fs)
    {
        Geom? best=null;void Offer(Vector3 g){var x=GeometryScore(r,fs,g);if(x is not null&&(best is null||x.Cost<best.Cost))best=x;}
        // Fixed-length parent link: least-square sphere through the verified bind.
        foreach(float ridge in new[]{.000001f,.0001f,.001f,.01f}){var a=new double[3,3];var b=new double[3];foreach(var f in fs){var delta=f.Target-r.HairAP;Row(a,b,new[]{(double)2*delta.X,2d*delta.Y,2d*delta.Z},f.Target.LengthSquared()-r.HairAP.LengthSquared(),1);}for(int i=0;i<3;i++){a[i,i]+=ridge;b[i]+=ridge*Get(r.HairAP,i);}var x=Solve(a,b);Offer(new((float)x[0],(float)x[1],(float)x[2]));}
        // Bounded deterministic directional sweep explores lower-roll pivot family.
        float min=Math.Max(.055f,fs.Max(f=>f.Lift)*.51f);float max=Math.Min(.52f,Math.Max(min+.08f,fs.Max(f=>f.Lift)*2.5f+r.HairBLocalP.Length()));
        for(int rix=0;rix<12;rix++){float rr=min+(max-min)*rix/11;for(int i=0;i<160;i++){float y=1-2*(i+.5f)/160;float a=i*2.39996323f;float m=MathF.Sqrt(Math.Max(0,1-y*y));Offer(r.HairAP+rr*new Vector3(m*MathF.Cos(a),y,m*MathF.Sin(a)));}}
        Check(best is not null,"No finite guide pivot in safe reach.");for(float step=.04f;step>.0008f;step*=.5f){for(int iter=0;iter<3;iter++){var old=best!.G;for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)for(int dz=-1;dz<=1;dz++)if(dx!=0||dy!=0||dz!=0)Offer(old+new Vector3(dx,dy,dz)*step);}}return best!;
    }
    private static float[] Effective(A[] a,int scenario)
    {
        var w=new float[a.Length];for(int i=0;i<w.Length;i++){var n=a[i].Name;float mul=n is "j_kao" or "j_kami_a"?1:scenario==1?.75f:scenario==2?1.3f:1; if(scenario==3&&i==0)mul*=.85f;if(scenario==4&&i==a.Length-1)mul*=1.15f;w[i]=a[i].Weight*mul;}float sum=w.Sum();for(int i=0;i<w.Length;i++)w[i]/=sum;return w;
    }
    private static Vector3 Target(A[] a,F f,int scenario){var w=Effective(a,scenario);var v=Vector3.Zero;for(int i=0;i<a.Length;i++){var p=f.P[a[i].Name];v+=w[i]*(p.P+Vector3.Transform(a[i].Offset,p.Q));}return v;}
    private static Vector3[] Points(BodyReference r,Geom g,F f,A[][] anchors,int scenario)
    {
        var x=new Vector3[4];x[0]=g.G;float[] lens=[g.Length,r.HairBLocalP.Length(),r.TipOffset.Length()];for(int i=0;i<3;i++){
            if(i<anchors.Length&&anchors[i].Length>0){var d=Target(anchors[i],f,scenario)-x[i];if(d.LengthSquared()<1e-6f)throw new InvalidDataException("Near-singular native attraction ray.");x[i+1]=x[i]+lens[i]*Unit(d);}else if(i==0)x[i+1]=x[0]+lens[i]*Unit(f.Target-x[0]);else if(i==1)x[2]=x[1]+Vector3.Transform(r.HairBLocalP,f.Q);else x[3]=x[2]+Vector3.Transform(r.TipOffset,Unit(f.Q*r.HairBLocalQ));
        }return x;
    }
    private static Vector3 DesiredDir(BodyReference r,Geom g,F f,int node,Vector3 origin)=>node==0?Unit(f.Target-g.G):node==1?Unit(Vector3.Transform(r.HairBLocalP,f.Q)):Unit(Vector3.Transform(r.TipOffset,Unit(f.Q*r.HairBLocalQ)));
    private static IEnumerable<string[]> Comb(string[] a,int n,int from=0){if(n==0){yield return [];yield break;}for(int i=from;i<=a.Length-n;i++)foreach(var b in Comb(a,n-1,i+1))yield return [a[i],..b];}
    private static IEnumerable<float[]> WeightSets(int n){if(n==2){yield return [1,1];yield return [1,2];yield return [2,1];yield return [1,3];yield return [3,1];}else{yield return [1,1,1];yield return [2,1,1];yield return [1,2,1];yield return [1,1,2];yield return [1,3,1];yield return [1,1,3];yield return [3,1,1];}}
    private sealed record Aim(F Frame,int Scenario,Vector3 Origin,Vector3 Dir,Vector3 Goal);
    private static NodeFit? FitAnchors(BodyReference r,Geom g,F[] fs,int node,A[][] prev,A[] spec,float ridge,float pull)
    {
        int n=spec.Length*3;var M=new double[n,n];var B=new double[n];float length=node==0?g.Length:node==1?r.HairBLocalP.Length():r.TipOffset.Length();
        foreach(var f in fs)foreach(int scenario in new[]{0,1,2}){
            var x=Points(r,g,f,prev,scenario);var origin=x[node];var dir=DesiredDir(r,g,f,node,origin);var w=Effective(spec,scenario);var src=Vector3.Zero;var cols=new Vector3[n];for(int j=0;j<spec.Length;j++){var p=f.P[spec[j].Name];src+=w[j]*p.P;for(int k=0;k<3;k++)cols[j*3+k]=w[j]*Vector3.Transform(Axis(k),p.Q);}
            var rhs=origin-src;for(int k=0;k<3;k++){var axis=Axis(k)-Get(dir,k)*dir;var v=cols.Select(c=>(double)Vector3.Dot(axis,c)).ToArray();Row(M,B,v,Vector3.Dot(axis,rhs),1);}
            Row(M,B,cols.Select(c=>(double)Vector3.Dot(dir,c)).ToArray(),Vector3.Dot(dir,rhs)+length*pull,.20);
        }
        // Regularize to plausible neutral coincident points, rather than inventing huge offsets.
        var neutral=fs.OrderBy(f=>f.Lift).First();var npos=node==0?r.HairAP:node==1?r.HairAP+Vector3.Transform(r.HairBLocalP,r.HairAQ):r.HairAP+Vector3.Transform(r.HairBLocalP,r.HairAQ)+Vector3.Transform(r.TipOffset,Unit(r.HairAQ*r.HairBLocalQ));
        for(int j=0;j<spec.Length;j++){var p=neutral.P[spec[j].Name];var prior=Vector3.Transform(npos-p.P,Quaternion.Inverse(p.Q));for(int k=0;k<3;k++){int i=j*3+k;M[i,i]+=ridge*ridge;B[i]+=ridge*ridge*Get(prior,k);}}
        var sol=Solve(M,B);var a=spec.Select((v,i)=>v with{Offset=new((float)sol[i*3],(float)sol[i*3+1],(float)sol[i*3+2])}).ToArray();if(a.Any(x=>!Finite(x.Offset)||x.Offset.Length()>.60f))return null;
        double sum=0;float worst=0;int cnt=0;foreach(var f in fs)foreach(int sc in new[]{0,1,2,3,4}){var origin=Points(r,g,f,prev,sc)[node];var delta=Target(a,f,sc)-origin;if(delta.Length()<Math.Max(.012f,length*.18f))return null;var want=DesiredDir(r,g,f,node,origin);var dir=Unit(delta);if(Vector3.Dot(dir,want)<.25f)return null;float e=length*(dir-want).Length();sum+=e*e;worst=Math.Max(worst,e);cnt++;}
        float score=(float)Math.Sqrt(sum/cnt)+.18f*worst+.008f*a.Max(x=>x.Offset.Length())+.0005f*a.Length;return new(a,score);
    }
    private static NodeFit FitNode(BodyReference r,Geom g,F[] fs,int node,A[][] prev,string[] names)
    {
        NodeFit? best=null;foreach(int n in new[]{2,3})foreach(var bs in Comb(names,n)){
            if(!bs.Any(x=>x is "j_kao" or "j_kami_a")||!bs.Any(x=>x is not ("j_kao" or "j_kami_a")))continue;
            foreach(var ws in WeightSets(n))foreach(float ridge in new[]{.12f,.35f})foreach(float pull in new[]{.75f,1.4f}){
                var spec=bs.Select((b,i)=>new A(b,ws[i]/ws.Sum(),Vector3.Zero)).ToArray();var fit=FitAnchors(r,g,fs,node,prev,spec,ridge,pull);if(fit is not null&&(best is null||fit.Score<best.Score))best=fit;
            }
        }
        Check(best is not null,"No bounded native attraction fit for every requested pose.");return best!;
    }
    private static (float pos,float pre,float lateral,bool cone) Eval(BodyReference r,Geom g,F f,A[][] anchors,int scenario)
    {
        var x=Points(r,g,f,anchors,scenario);var qAim=Unit(Swing(r.HairAP-g.G,x[1]-g.G)*r.HairAQ);var axis=Unit(x[2]-x[1]);var pre=Unit(Swing(Vector3.Transform(Vector3.UnitX,qAim),axis)*qAim);
        var target=f.Q;var ideal=Unit(Swing(Vector3.Transform(Vector3.UnitX,target),axis)*target);var z=Vector3.Transform(Vector3.UnitZ,target);var perp=z-Vector3.Dot(z,axis)*axis;float lateral=180;if(perp.LengthSquared()>1e-8f){var desiredY=Unit(Vector3.Cross(Unit(perp),axis));var y=Vector3.Transform(Vector3.UnitY,ideal);float a=MathF.Atan2(Vector3.Dot(axis,Vector3.Cross(y,desiredY)),Vector3.Dot(y,desiredY));lateral=Angle(Unit(ideal*Quaternion.CreateFromAxisAngle(Vector3.UnitX,a)),target);}
        // Native cones are parent-local. Guard the root and second node with conservative known prototype ranges.
        var d0=Unit(r.HairAP-g.G);var d1=Unit(x[1]-g.G);var tailRest=Unit(Vector3.Transform(r.HairBLocalP,r.HairAQ));var tailAim=Vector3.Transform(tailRest,Swing(d0,d1));bool cone=Vector3.Dot(d0,d1)>MathF.Cos(110*MathF.PI/180)&&Vector3.Dot(Unit(tailAim),axis)>MathF.Cos(80*MathF.PI/180);
        return (Vector3.Distance(x[1],f.Target),Angle(pre,target),lateral,cone);
    }
    private static LiftDiagnostics Validate(BodyReference r,Geom g,F[] train,F[] held,A[][] anchors,string scope)
    {
        var clips=new List<ClipMetric>();bool pass=true;foreach(var group in held.GroupBy(f=>f.Label)){
            var f=group.ToArray();var nom=f.Select(a=>Eval(r,g,a,anchors,0)).ToArray();float rms=(float)Math.Sqrt(nom.Average(a=>a.pos*a.pos));float max=nom.Max(a=>a.pos);float pre=(float)Math.Sqrt(nom.Average(a=>a.pre*a.pre));float lat=(float)Math.Sqrt(nom.Average(a=>a.lateral*a.lateral));float worst=0,wa=0;bool cone=true;
            foreach(int sc in Enumerable.Range(0,5)){var xs=f.Select(a=>Eval(r,g,a,anchors,sc)).ToArray();worst=Math.Max(worst,(float)Math.Sqrt(xs.Average(a=>a.pos*a.pos)));wa=Math.Max(wa,(float)Math.Sqrt(xs.Average(a=>Math.Max(a.pre,a.lateral)*Math.Max(a.pre,a.lateral))));cone&=xs.All(a=>a.cone);}
            float desired=f.Average(a=>a.Lift);float allowed=desired<.003f?.012f:Math.Clamp(desired*.18f,.012f,.026f);bool ok=cone&&rms<=allowed&&max<=1.6f*allowed&&worst<=1.7f*allowed&&pre<=18&&lat<=18&&wa<=30;pass&=ok;clips.Add(new(group.Key,f.Length,desired*100,rms*100,max*100,pre,lat,worst*100,wa,ok));
        }
        return new(pass,pass,false,[],scope,train.Length,held.Length,held.GroupBy(x=>x.Label).Where(x=>!train.Any(t=>t.Label==x.Key)).Select(x=>x.Key).ToArray(),anchors.SelectMany(a=>a).Select(a=>a.Name).Distinct().ToArray(),g.Length*100,g.Pos*100,g.Angle,anchors.SelectMany(a=>a).Max(a=>a.Offset.Length())*100,clips.ToArray(),"Every clip contains held frames; a separate idle/walking clip is withheld entirely if present. Recorded data are not independent engine trials. Native attraction gain, order and coupling are unknown; this models positive weighted target rays and stress variants only. A successful fit is a private candidate, not guaranteed game equivalence.");
    }
    private static (bool,PreviewMetric[]) PreviewGuard(BodyReference r,Geom g,F[] all,A[][] anchors,bool corePassed)
    {
        var allMetrics=new List<PreviewMetric>();float maxLift=all.Max(a=>a.Lift);float maxMove=Math.Min(.35f,Math.Max(.06f,1.20f*maxLift+.02f));bool ok=corePassed;
        foreach(var group in all.GroupBy(f=>f.Label)){
            float maxPred=0,worstPos=0,worstAngle=0,maxAngle=0;bool cones=true,bounded=true;var a=group.ToArray();
            foreach(int sc in Enumerable.Range(0,5)){
                double pos=0,ang=0;
                foreach(var f in a){try{var x=Points(r,g,f,anchors,sc);var (e,pre,lat,cone)=Eval(r,g,f,anchors,sc);float move=Vector3.Distance(x[1],f.P["j_kami_a"].P);maxPred=Math.Max(maxPred,move);maxAngle=Math.Max(maxAngle,Math.Max(pre,lat));pos+=e*e;float angle=Math.Max(pre,lat);ang+=angle*angle;cones&=cone;bounded&=move<=maxMove&&e<=Math.Max(.10f,maxLift+.02f)&&angle<=85f;}
                    catch(InvalidDataException){bounded=false;cones=false;pos+=100;ang+=180*180;}}
                worstPos=Math.Max(worstPos,(float)Math.Sqrt(pos/a.Length));worstAngle=Math.Max(worstAngle,(float)Math.Sqrt(ang/a.Length));
            }
            // Non-core poses need not be fitted, but cannot exceed capture-derived
            // movement/error envelope or conservative native joint constraints.
            bounded&=worstAngle<=55&&worstPos<=Math.Max(.08f,maxLift*.9f);ok&=cones&&bounded;allMetrics.Add(new(group.Key,maxPred*100,worstPos*100,worstAngle,maxAngle,cones,bounded));
        }return (ok,allMetrics.ToArray());
    }
    internal static LiftResult Fit(byte[] captureBytes,NativeHairExport.Assets assets,byte[] bodySkeleton,bool coreOnly=false)
    {
        Check(assets.BodySkeletonSha256 is not null&&assets.BodySkeletonSha256==Hash(bodySkeleton)&&assets.SkeletonSha256==Hash(assets.Skeleton),"Missing or mismatched exact skeleton provenance.");var cap=NativeHairExport.ReadCapture(captureBytes,assets);Check(cap.HasLift,"No sampled live Hair A lift.");var r=ReadBodyReference(bodySkeleton,assets.BodyPhysics);var all=Frames(cap,r,coreOnly);var unseen=all.Any(f=>f.Label=="Idle swaying")?"Idle swaying":all.Any(f=>f.Label=="Walking / turning")?"Walking / turning":null;var held=all.Where(f=>f.Index%5==4||f.Label==unseen).ToArray();var train=all.Where(f=>f.Index%5!=4&&f.Label!=unseen).ToArray();Check(held.GroupBy(x=>x.Label).Count()==all.GroupBy(x=>x.Label).Count(),"Every requested pose needs held samples.");var sample=Downsample(train,4);var g=FitGeometry(r,Downsample(train,8));
        string[] canonical=["j_kao","j_kami_a","j_kubi","j_sebo_a","j_sebo_b","j_sebo_c","j_sako_l","j_sako_r","j_mune_l","j_mune_r"];
        var names=canonical.Where(n=>all.All(f=>f.P.ContainsKey(n))).ToArray();Check(names.Contains("j_kao")&&names.Contains("j_kami_a")&&names.Length>=5,"Insufficient common native anchor frames.");
        var fits=new List<A[]>();for(int i=0;i<3;i++)fits.Add(FitNode(r,g,sample,i,fits.ToArray(),names).Anchors);var anchors=fits.ToArray();var diag=Validate(r,g,train,held,anchors,coreOnly?"neutral/sitting/prone lift only (other captured poses excluded)":"all recorded lift poses");var preview=PreviewGuard(r,g,Frames(cap,r,false),anchors,diag.CandidatePassed);diag=diag with{CandidatePassed=diag.CandidatePassed&&!coreOnly,ExperimentalPreviewEligible=coreOnly&&preview.Item1,FullCapturePreview=preview.Item2};
        // Stiffness is a bounded engineering starting point. The fitted weights
        // are relative, and no private calibrated gain is embedded.
        float[] total=[.095f,.075f,.060f];var native=anchors.SelectMany((a,i)=>a.Select(x=>new NativeHairExport.Anchor(x.Name,V(x.Offset),i+1,x.Weight*total[i]))).ToArray();NativeHairExport.Capsule? alignment=null;
        if(r.AlignmentRadius is float rr){float len=Math.Clamp(Math.Max(r.HairBLocalP.Length()*2.2f,all.Max(f=>f.Lift)*1.25f),.08f,.50f);float xx=r.HairBLocalP.Length()*.15f;float yy=rr*.4f;alignment=new("j_kami_a","j_kami_a",[xx,yy,len],[xx,yy,-len],rr,[1,2]);}
        var plan=new NativeHairExport.LiftPlan(Hash(assets.Model),Hash(assets.HairPhysics),Hash(assets.BodyPhysics),Hash(assets.Skeleton),r.SkeletonHash,cap.Hash,r.Provenance,V(g.G),Q(g.GuideQ),V(r.HairAP),Q(r.HairAQ),V(r.HairBLocalP),Q(r.HairBLocalQ),V(r.TipOffset),native,alignment,diag.CandidatePassed,diag.ExperimentalPreviewEligible,diag.ExperimentalPreviewEligible?$"Experimental lift preview: neutral/sitting/prone fitted; other recorded poses are NOT matched. Worst recorded-pose modeled position error {diag.FullCapturePreview.Max(x=>x.WorstPositionRmsCm):F1} cm / angle {diag.FullCapturePreview.Max(x=>x.WorstAngleRmsDegrees):F1} degrees. Native response is unverified; compare in game before keeping or sharing.":"");
        // Core-only is an informative restricted diagnostic, never silently promoted to a full export.
        return new(plan,diag);
    }
}
