using System.Numerics;

namespace JTweaks.Hair;

internal static partial class NativeHairExport
{
    static class NativeHairTurnFit
    {
        static readonly string[] AnchorBones=["j_kao","j_kubi","j_sebo_a","j_sebo_b","j_sebo_c","j_sako_l","j_sako_r"];
        static Vector3[] Axes=[Vector3.UnitX,Vector3.UnitY,Vector3.UnitZ];
        record Prepared(Sample S,Vector3 Desired,Vector3 RootAxis,Quaternion DesiredQ,Dictionary<string,Vector3[]> Rotation,float Weight);
        record Candidate(string[] Bones,float[] Weights,Vector3[] Offsets,Vector3 GuideP,Quaternion GuideQ,int BendSign,float MinDist,float MaxOffset,Dictionary<string,float> Held,Dictionary<string,float> Stress,float Cost);
        static double[] Solve(double[,] a,double[] b)
        {
            int n=b.Length;
            for(int i=0;i<n;i++){
                int p=i;for(int j=i+1;j<n;j++)if(Math.Abs(a[j,i])>Math.Abs(a[p,i]))p=j;
                Check(Math.Abs(a[p,i])>1e-12,"Ill-conditioned native anchor fit.");
                for(int k=i;k<n;k++)(a[i,k],a[p,k])=(a[p,k],a[i,k]);(b[i],b[p])=(b[p],b[i]);
                double d=a[i,i];for(int k=i;k<n;k++)a[i,k]/=d;b[i]/=d;
                for(int j=0;j<n;j++)if(j!=i){double m=a[j,i];for(int k=i;k<n;k++)a[j,k]-=m*a[i,k];b[j]-=m*b[i];}
            }return b;
        }
        static void Acc(double[,] A,double[] B,ReadOnlySpan<double> row,double rhs)
        {for(int i=0;i<row.Length;i++){B[i]+=row[i]*rhs;for(int j=0;j<row.Length;j++)A[i,j]+=row[i]*row[j];}}
        static Vector3[]? Offsets(Prepared[] train,string[] bones,float[] w,Vector3 rp,float dist,float along,float ridge)
        {
            int n=bones.Length*3;var a=new double[n,n];var b=new double[n];var row=new double[n];
            foreach(var s in train){
                var pp=Vector3.Zero;var cols=new Vector3[n];for(int i=0;i<bones.Length;i++){pp+=s.S.Baseline[bones[i]].P*w[i];for(int k=0;k<3;k++)cols[i*3+k]=s.Rotation[bones[i]][k]*w[i];}
                var y=rp-pp;var d=s.Desired;
                foreach(var e in Axes){
                    var u=e-d*Vector3.Dot(e,d);for(int j=0;j<n;j++)row[j]=Vector3.Dot(cols[j],u)*s.Weight;
                    Acc(a,b,row,Vector3.Dot(y,u)*s.Weight);
                }
                for(int j=0;j<n;j++)row[j]=Vector3.Dot(cols[j],d)*along;Acc(a,b,row,(dist+Vector3.Dot(y,d))*along);
            }
            for(int i=0;i<n;i++)a[i,i]+=ridge*ridge;
            try{
                var x=Solve(a,b);var v=Enumerable.Range(0,bones.Length).Select(i=>new Vector3((float)x[3*i],(float)x[3*i+1],(float)x[3*i+2])).ToArray();
                return v.All(o=>Finite(o)&&o.Length()<.55f)?v:null;
            }catch(InvalidDataException){return null;}
        }
        static (Dictionary<string,float> Rms,float Min)? Screen(Prepared[] data,string[] bones,float[] w,Vector3[] o,Vector3 p,Quaternion gq,Quaternion total)
        {
            var errors=new Dictionary<string,List<float>>();float min=float.PositiveInfinity;
            foreach(var s in data){
                var t=Vector3.Zero;for(int i=0;i<bones.Length;i++){var f=s.S.Baseline[bones[i]];t+=w[i]*(f.P+Vector3.Transform(o[i],f.Q));}
                var raw=t-p;min=Math.Min(min,raw.Length());if(raw.Length()<.025f||Vector3.Dot(raw,s.Desired)<.02f)return null;
                try{
                    var qg=Aim(gq,raw);var pre=Unit(qg*total);var q=Aim(pre,s.RootAxis);
                    if(!errors.TryGetValue(s.S.Label,out var list))errors.Add(s.S.Label,list=[]);list.Add(Angle(q,s.DesiredQ));
                }catch(InvalidDataException){return null;}
            }
            return (errors.ToDictionary(x=>x.Key,x=>MathF.Sqrt(x.Value.Average(v=>v*v))),min);
        }
        static float Cost(Dictionary<string,float> rms)
        {
            var required=new[]{"Standing neutral","Standing look left","Standing look right","Prone / head movement","Sitting / head movement"};
            return rms.Values.Sum()+3*required.Max(k=>rms[k]);
        }
        internal static FitReport Fit(Rig rig,Capture cap,bool syntheticTorsoPair=false,bool exactTarget=false,Func<FitReport,bool>? guard=null)
        {
            var world=World(rig);var root=Relative(world[cap.Chain[0]],world["j_kao"]);
            var available=AnchorBones.Where(n=>cap.Samples.All(s=>s.Baseline.ContainsKey(n))).ToArray();
            Check(available.Length>=2,"Missing body/head anchor capture.");
            var shortlist=new List<Candidate>();
            foreach(int sign in new[]{-1,1}){
                var bend=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,sign*MathF.PI/2);var total=Unit(bend*bend*bend);var guideQ=Unit(root.Q*Quaternion.Inverse(total));var radial=Vector3.Transform(Vector3.UnitX,Quaternion.Inverse(total));
                var data=cap.Samples.Select(s=>{
                    var q=s.Corrected[cap.Chain[0]].Q;
                    // A small sign-preserving margin avoids persistent under-turn without changing low-yaw/neutral guards.
                    float fade=Math.Clamp((MathF.Abs(s.RedAngle)-15f)/20f,0f,1f);fade=fade*fade*(3f-2f*fade);
                    float extra=exactTarget?0:MathF.Sign(s.RedAngle)*4f*fade;
                    q=Unit(q*Quaternion.CreateFromAxisAngle(Vector3.UnitX,extra*MathF.PI/180f));
                    var desired=Vector3.Transform(radial,q);
                    var axis=Unit(s.Baseline[cap.Chain[1]].P-s.Baseline[cap.Chain[0]].P);
                    var mat=available.ToDictionary(n=>n,n=>Axes.Select(v=>Vector3.Transform(v,s.Baseline[n].Q)).ToArray());
                    float wt=s.Label.StartsWith("Feedback ",StringComparison.Ordinal)?MathF.Sqrt(8f):s.Label is "Standing neutral" or "Standing look left" or "Standing look right" or "Prone / head movement" or "Sitting / head movement"?MathF.Sqrt(1.5f):s.Label=="Walking / turning"?MathF.Sqrt(.4f):MathF.Sqrt(.7f);
                    return new Prepared(s,desired,axis,q,mat,wt);
                }).ToArray();
                var train=data.Where(s=>s.S.Index%2==0).ToArray();var held=data.Where(s=>s.S.Index%2==1).ToArray();
                for(int a=0;a<available.Length;a++)for(int b=a+1;b<available.Length;b++){
                    string[] bones=[available[a],available[b]];if(syntheticTorsoPair&&!(bones.Contains("j_kubi")&&bones.Contains("j_sebo_b")))continue;
                    foreach(float first in new[]{.25f,.35f,.5f,.65f,.75f}){
                        float[] weights=[first,1-first];
                        foreach(var (dist,along,ridge) in new[]{(.06f,.15f,.03f),(.09f,.2f,.04f),(.13f,.15f,.08f),(.20f,.1f,.08f),(.30f,.05f,.1f)}){
                            var o=Offsets(train,bones,weights,root.P,dist,along,ridge);if(o is null)continue;
                            var nominal=Screen(held,bones,weights,o,root.P,guideQ,total);if(nominal is null)continue;
                            var stress=new Dictionary<string,float>(nominal.Value.Rms);float min=nominal.Value.Min;bool good=true;
                            foreach(float shift in new[]{-.05f,.05f}){
                                var ww=new float[]{weights[0]+shift,weights[1]-shift};var v=Screen(held,bones,ww,o,root.P,guideQ,total);if(v is null){good=false;break;}min=Math.Min(min,v.Value.Min);
                                foreach(var (k,value) in v.Value.Rms)stress[k]=Math.Max(stress[k],value);
                            }
                            if(!good)continue;
                            float maxOffset=o.Max(v=>v.Length());float cost=Cost(nominal.Value.Rms)+.65f*Cost(stress)+5*maxOffset;
                            shortlist.Add(new(bones,weights,o,root.P,guideQ,sign,min,maxOffset,nominal.Value.Rms,stress,cost));
                        }
                    }
                }
            }
            Check(shortlist.Count>0,"No bounded nonsingular two-anchor turn fit; record more representative poses.");
            var critical=new[]{"Standing neutral","Standing look left","Standing look right","Prone / head movement","Sitting / head movement"};
            foreach(var best in shortlist.OrderBy(x=>x.Cost)){
                bool pass=critical.All(k=>best.Held[k]<=8f&&best.Stress[k]<=13f)&&best.Stress.Values.Max()<=20f&&best.Held.Where(x=>x.Key.StartsWith("Feedback ")).All(x=>x.Value<=8f&&best.Stress[x.Key]<=13f);
                var report=new FitReport(cap.Chain[0],best.Bones,best.Weights,best.Offsets.Select(V).ToArray(),V(best.GuideP),Q(best.GuideQ),best.BendSign,best.MinDist,best.MaxOffset,best.Held,best.Stress,pass,
                    pass?"Offline candidate: verify native turn, lift, and recovery in game before sharing.":"Fit error too large; no native turn mod emitted.");
                if(guard is null||guard(report))return report;
            }
            throw new InvalidDataException("No source turn fit satisfied native cone, ray and held-out motion bounds.");
        }
    }
}
