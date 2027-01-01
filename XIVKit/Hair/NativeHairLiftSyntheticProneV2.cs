using System.Numerics;
namespace JTweaks.Hair;
internal static partial class NativeHairLiftFitter
{
    // Small source-only refinement to a proven bounded native-engine template.
    // Fit posterior clearance residual only in severe prone synthetic frames;
    // preserve old predicted ray elsewhere, especially seated and upright.
    private static readonly float[] RefineGains=[.75f,.82f,1f,1.3f,1.5f];
    private static float[] RefineWeights(A[] a,float gain){var w=a.Select(x=>x.Weight*(x.Name is "j_kao" or "j_kami_a"?1:gain)).ToArray();float s=w.Sum();return w.Select(x=>x/s).ToArray();}
    private static Vector3 RefineTarget(A[] a,F f,float gain){var w=RefineWeights(a,gain);return a.Select((x,i)=>w[i]*(f.P[x.Name].P+Vector3.Transform(x.Offset,f.P[x.Name].Q))).Aggregate(Vector3.Zero,(s,x)=>s+x);}
    private static Vector3[] RefinePoints(BodyReference r,Geom g,A[][] anchors,F f,float gain){var x=new Vector3[4];x[0]=g.G;float[] lengths=[g.Length,r.HairBLocalP.Length(),r.TipOffset.Length()];for(int i=0;i<3;i++)x[i+1]=x[i]+lengths[i]*Unit(RefineTarget(anchors[i],f,gain)-x[i]);return x;}
    private static A[]? RefineProneNode(BodyReference r,Geom g,A[][] original,A[][] current,F[] all,int node,float margin,float tailBias)
    {
        var aa=original[node];int n=aa.Length*3;var M=new double[n,n];var B=new double[n];
        foreach(var f in all)foreach(float gain in RefineGains){var x=RefinePoints(r,g,current,f,gain);var previous=RefinePoints(r,g,original,f,gain);var origin=x[node];bool prone=f.Label=="Prone / head movement";float weight=f.Label is "Standing neutral" or "Idle swaying"?2:f.Label=="Sitting / head movement"?7:prone?3:1;
            Vector3 dir;
            if(node==0){var want=previous[1];var residual=f.Target-want;if(prone&&residual.LengthSquared()>1e-8f)want+=Unit(residual)*Math.Min(margin,residual.Length()+.005f);dir=Unit(want-origin);}
            else {var old=Unit(previous[2]-previous[1]);var ideal=Unit(Vector3.Transform(r.HairBLocalP,f.Q));dir=Unit(old+(ideal-old)*(prone?tailBias:0));}
            var w=RefineWeights(aa,gain);Vector3 src=Vector3.Zero;var cols=new Vector3[n];for(int j=0;j<aa.Length;j++){var p=f.P[aa[j].Name];src+=w[j]*p.P;for(int k=0;k<3;k++)cols[j*3+k]=w[j]*Vector3.Transform(Axis(k),p.Q);}
            var rhs=origin-src;for(int k=0;k<3;k++){var axis=Axis(k)-Get(dir,k)*dir;Row(M,B,cols.Select(z=>(double)Vector3.Dot(axis,z)).ToArray(),Vector3.Dot(axis,rhs),weight);}float oldPull=Vector3.Distance(RefineTarget(aa,f,gain),origin);Row(M,B,cols.Select(z=>(double)Vector3.Dot(dir,z)).ToArray(),Vector3.Dot(dir,rhs)+oldPull,.25*weight);
        }
        // Ridge scaled to procedural sample count so denser arbitrary sweeps cannot force larger changes.
        float ridge=8*MathF.Sqrt(all.Length/135f);for(int i=0;i<aa.Length;i++)for(int k=0;k<3;k++){int j=i*3+k;M[j,j]+=ridge*ridge;B[j]+=ridge*ridge*Get(aa[i].Offset,k);}var v=Solve(M,B);var a=aa.Select((z,i)=>z with{Offset=new((float)v[3*i],(float)v[3*i+1],(float)v[3*i+2])}).ToArray();return a.Any(z=>!Finite(z.Offset)||z.Offset.Length()>.60f)||a.Select((z,i)=>Vector3.Distance(z.Offset,aa[i].Offset)).Max()>.03f?null:a;
    }
    internal static TemplatePriorResult FitSyntheticTemplateV2(byte[] synthetic,NativeHairExport.Assets assets,byte[] bodySkeleton,bool adaptive=false)
    {
        var old=FitSyntheticTemplate(synthetic,assets,bodySkeleton,adaptive);if(!old.Plan.ExperimentalPreviewEligible)return old;
        var cap=NativeHairExport.ReadCapture(synthetic,assets);var r=ReadBodyReference(bodySkeleton,assets.BodyPhysics);var all=Frames(cap,r,false,adaptive);var severe=all.Where(f=>f.Label=="Prone / head movement").OrderByDescending(f=>f.Lift).Take(Math.Max(3,all.Count(f=>f.Label=="Prone / head movement")/3)).ToArray();float request=old.Diagnostics.SevereSolverLiftCm*.01f;
        var gg=old.Plan.GuideP;var gq=old.Plan.GuideQ;var gp=new Vector3(gg[0],gg[1],gg[2]);var g=new Geom(gp,Vector3.Distance(gp,r.HairAP),new(gq[0],gq[1],gq[2],gq[3]),0,0,0);
        var a0=Enumerable.Range(1,3).Select(i=>{var a=old.Plan.Anchors.Where(x=>x.Node==i).ToArray();float sum=a.Sum(x=>x.Stiffness);return a.Select(x=>new A(x.Bone,x.Stiffness/sum,new(x.Offset[0],x.Offset[1],x.Offset[2]))).ToArray();}).ToArray();
        // Limited ray retargeting, not a 6.5cm displacement: high ridge and exact fixed guide circle constrain actual change to a few mm.
        float margin=Math.Min(request*.30f,.060f);var root=RefineProneNode(r,g,a0,a0,all,0,margin,2);if(root is null)return old;var mid=new[]{root,a0[1],a0[2]};var tail=RefineProneNode(r,g,a0,mid,all,1,margin,2);if(tail is null)return old;var anchors=new[]{root,tail,a0[2]};
        var baseline=TemplateGuardStats(r,g,all,severe,a0);var stats=TemplateGuardStats(r,g,all,severe,anchors);var guard=PreviewGuard(r,g,all,anchors,true);var bg=old.Diagnostics.FullCaptureGuard;
        bool held=true;foreach(var n in new[]{"Standing neutral","Idle swaying","Sitting / head movement"}){var b=bg.SingleOrDefault(x=>x.Label==n);var c=guard.Item2.SingleOrDefault(x=>x.Label==n);if(b is null||c is null)continue;bool sit=n.StartsWith("Sitting",StringComparison.Ordinal);held&=c.WorstPositionRmsCm<=b.WorstPositionRmsCm+(sit?.5f:.35f)&&c.WorstAngleRmsDegrees<=b.WorstAngleRmsDegrees+(sit?3f:2f);}
        bool ok=held&&stats.Neutral<=.013f&&stats.WorstNeutral<=.018f&&stats.NeutralQ<=12&&stats.SeverePredicted>=baseline.SeverePredicted+.001f&&stats.SeverePredicted<=Math.Min(request*1.17f,baseline.SeverePredicted+.012f)&&stats.SevereError<=baseline.SevereError+.002f&&guard.Item1;if(!ok)return old;
        var native=old.Plan.Anchors.Select(a=>{var original=a0[a.Node-1];var j=Array.FindIndex(original,x=>x.Name==a.Bone);return a with{Offset=V(anchors[a.Node-1][j].Offset)};}).ToArray();string warning=old.Diagnostics.Warning+" Prone clearance refined with a bounded source-only ray adjustment; original upright/seated guards retained. Native engine response must still be checked in game.";
        var diag=old.Diagnostics with{NeutralRmsCm=stats.Neutral*100,NeutralWorstRmsCm=stats.WorstNeutral*100,NeutralWorstQDegrees=stats.NeutralQ,SeverePredictedLiftCm=stats.SeverePredicted*100,SevereSyntheticErrorRmsCm=stats.SevereError*100,FullCaptureGuard=guard.Item2,Warning=warning};return new(old.Plan with{Anchors=native,PreviewWarning=warning},diag);
    }
}
