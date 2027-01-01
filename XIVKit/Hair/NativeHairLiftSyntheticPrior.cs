using System.Numerics;
using System.Text.Json;
namespace JTweaks.Hair;
internal static partial class NativeHairLiftFitter
{
    internal sealed record SyntheticArchetypeMetric(string Label,int TrainingCount,int HeldCount,float MaximumSolverLiftCm,float ArchetypeSolverLiftCm,float FullClipErrorRmsCm);
    internal sealed record SyntheticPriorResult(NativeHairExport.LiftPlan Plan,LiftDiagnostics Diagnostics,SyntheticArchetypeMetric[] Archetypes,string Warning);
    // Capture-free preview: high-contact archetypes are selected solely from synthetic
    // exact-solver samples generated from current geometry/settings. No measured user
    // pose is required or included. Broad synthetic transitions are a guard, not a
    // claim that one native link can match every procedural solver sample.
    internal static SyntheticPriorResult FitSyntheticArchetypes(byte[] synthetic,NativeHairExport.Assets assets,byte[] bodySkeleton)
    {
        using(var j=JsonDocument.Parse(synthetic)){Check(j.RootElement.TryGetProperty("InputProvenance",out var provenance)&&provenance.GetString()!.StartsWith("synthetic reference-skeleton sweep",StringComparison.Ordinal),"Synthetic lift requires generated source-skeleton sweep provenance.");}
        Check(assets.BodySkeletonSha256==Hash(bodySkeleton)&&assets.SkeletonSha256==Hash(assets.Skeleton),"Synthetic fit skeleton provenance mismatch.");var cap=NativeHairExport.ReadCapture(synthetic,assets);var r=ReadBodyReference(bodySkeleton,assets.BodyPhysics);var all=Frames(cap,r,false);
        var train=new List<F>();var held=new List<F>();var selections=new Dictionary<string,(int train,int held,float max,float med)>();
        foreach(var label in new[]{"Standing neutral","Prone / head movement","Sitting / head movement","Idle swaying"}){
            var a=all.Where(f=>f.Label==label).ToArray();if(a.Length==0){if(label=="Idle swaying")continue;throw new InvalidDataException("Missing synthetic core pose.");}
            var tr=a.Where(f=>f.Index%2==0).ToArray();var va=a.Where(f=>f.Index%2!=0).ToArray();if(label=="Idle swaying"){held.AddRange(a);selections[label]=(0,a.Length,a.Max(f=>f.Lift),0);continue;}
            if(label=="Standing neutral"){train.AddRange(tr);held.AddRange(va);selections[label]=(tr.Length,va.Length,a.Max(f=>f.Lift),tr.Average(f=>f.Lift));continue;}
            float max=tr.Max(f=>f.Lift);Check(max>.004f,"No synthetic collision evidence for requested lift archetype.");
            // Upper-contact samples (not necessarily exact maximum); medoid of target vectors
            // removes isolated extreme direction flips. Scale threshold by generated target magnitude.
            var pool=tr.Where(f=>f.Lift>=max*.70f).ToArray();if(pool.Length<3)pool=tr.OrderByDescending(f=>f.Lift).Take(3).ToArray();
            var medoid=pool.OrderBy(f=>pool.Sum(x=>Vector3.Distance(f.Target,x.Target))).First();var selected=pool.OrderBy(f=>Vector3.Distance(f.Target,medoid.Target)).Take(Math.Min(4,pool.Length)).ToArray();
            var nearest=va.Where(f=>f.Lift>=max*.55f).OrderBy(f=>Vector3.Distance(f.Target,medoid.Target)).Take(3).ToArray();if(nearest.Length<2)nearest=va.OrderBy(f=>Vector3.Distance(f.Target,medoid.Target)).Take(2).ToArray();
            train.AddRange(selected);held.AddRange(nearest);selections[label]=(selected.Length,nearest.Length,max,medoid.Lift);
        }
        Check(train.Count>=8&&held.Count>=6,"Insufficient synthetic archetype holdouts.");var trn=train.ToArray();var val=held.ToArray();var g=FitGeometry(r,trn);
        // Body geometry semantics: a head-relative source plus torso/shoulder supports.
        // This restricts fitting to stable canonical back/shoulder anchors rather than
        // arbitrary nearby animated breasts or unrelated body bones.
        string[] canonical=["j_kao","j_kami_a","j_kubi","j_sebo_a","j_sebo_b","j_sebo_c","j_sako_l","j_sako_r"];
        var names=canonical.Where(n=>all.All(f=>f.P.ContainsKey(n))).ToArray();Check(names.Contains("j_kao")&&names.Contains("j_kami_a")&&names.Length>=5,"Insufficient canonical synthetic anchors.");var fits=new List<A[]>();for(int i=0;i<3;i++)fits.Add(FitNode(r,g,trn,i,fits.ToArray(),names).Anchors);var anchors=fits.ToArray();
        var diag=Validate(r,g,trn,val,anchors,"synthetic high-contact neutral/sitting/prone archetypes; idle clip held");var guard=PreviewGuard(r,g,all,anchors,diag.CandidatePassed);diag=diag with{CandidatePassed=false,ExperimentalPreviewEligible=guard.Item1,FullCapturePreview=guard.Item2};
        float[] total=[.095f,.075f,.060f];var native=anchors.SelectMany((a,i)=>a.Select(x=>new NativeHairExport.Anchor(x.Name,V(x.Offset),i+1,x.Weight*total[i]))).ToArray();NativeHairExport.Capsule? alignment=null;if(r.AlignmentRadius is float rr){float len=Math.Clamp(Math.Max(r.HairBLocalP.Length()*2.2f,all.Max(f=>f.Lift)*1.25f),.08f,.50f);alignment=new("j_kami_a","j_kami_a",[r.HairBLocalP.Length()*.15f,rr*.4f,len],[r.HairBLocalP.Length()*.15f,rr*.4f,-len],rr,[1,2]);}
        string warning="Capture-free experimental archetype preview. Procedural source-chain settling is not measured native animation/physics. The fitted high-contact samples do not describe all transitions; inspect upright, sitting, prone and head turns in game.";var plan=new NativeHairExport.LiftPlan(Hash(assets.Model),Hash(assets.HairPhysics),Hash(assets.BodyPhysics),Hash(assets.Skeleton),r.SkeletonHash,cap.Hash,r.Provenance,V(g.G),Q(g.GuideQ),V(r.HairAP),Q(r.HairAQ),V(r.HairBLocalP),Q(r.HairBLocalQ),V(r.TipOffset),native,alignment,false,diag.ExperimentalPreviewEligible,warning);
        var metrics=selections.Select(x=>new SyntheticArchetypeMetric(x.Key,x.Value.train,x.Value.held,x.Value.max*100,x.Value.med*100,guard.Item2.Single(z=>z.Label==x.Key).WorstPositionRmsCm)).ToArray();return new(plan,diag,metrics,warning);
    }
    internal sealed record TemplatePriorDiagnostics(bool ExperimentalPreviewEligible,float SevereSolverLiftCm,float ScaleCm,float GuideReachCm,float NeutralRmsCm,float NeutralWorstRmsCm,float NeutralWorstQDegrees,float SeverePredictedLiftCm,float SevereSyntheticErrorRmsCm,PreviewMetric[] FullCaptureGuard,string Warning);
    internal sealed record TemplatePriorResult(NativeHairExport.LiftPlan Plan,TemplatePriorDiagnostics Diagnostics);
    private static Dictionary<string,NativeHairExport.Pose> ReferenceHeadLocal(byte[] b)
    {
        var (names,parents,local)=NativeHairExport.SyntheticBody(b);var world=new NativeHairExport.Pose[local.Length];for(int i=0;i<local.Length;i++){var x=local[i];if(parents[i]>=0){var p=world[parents[i]];x=new(p.P+Vector3.Transform(x.P,p.Q),Unit(p.Q*x.Q));}world[i]=x;}int h=Array.IndexOf(names,"j_kao");Check(h>=0,"Missing source reference head.");var head=world[h];return names.Select((n,i)=>(n,p:new NativeHairExport.Pose(Vector3.Transform(world[i].P-head.P,Quaternion.Inverse(head.Q)),Unit(Quaternion.Inverse(head.Q)*world[i].Q)))).ToDictionary(x=>x.n,x=>x.p,StringComparer.Ordinal);
    }
    // Coarsely rounded dimensionless ENGINE DESIGN prior. Derived from the
    // tested generic topology, not a stored character rig or recorded transform.
    // Each lever is regenerated around that source bone's current reference
    // position, scaled by the new hair's own synthetic severe solver response.
    private static readonly (string Bone,float Weight,Vector3 Lever)[][] TemplateLevers=[
        [("j_kami_a",1,new(1.3f,1.5f,.2f)),("j_sako_l",1,new(-.8f,-2.6f,-1.5f)),("j_sako_r",2,new(-.3f,1.5f,-.1f))],
        [("j_kao",1,new(.8f,-2f,-.1f)),("j_sako_l",2,new(.3f,-2.3f,-1f)),("j_sako_r",1,new(.5f,1.9f,.1f))],
        [("j_kao",1,new(.3f,-2.4f,0)),("j_sako_l",2,new(.2f,-2.3f,-.4f)),("j_mune_r",1,new(-.4f,1.6f,.4f))]
    ];
    private static (Geom,A[][]) TemplateGeometry(BodyReference r,Dictionary<string,NativeHairExport.Pose> rest,float scale)
    {
        var dir=Vector3.Transform(Unit(new Vector3(-.67f,-.74f,.05f)),r.HairAQ);float reach=scale*1.47f;Check(reach is >=.06f and <=.5f,"Synthetic severe lift falls outside template guide reach.");var g=r.HairAP+dir*reach;var guide=new Geom(g,reach,Swing(Vector3.UnitX,r.HairAP-g),0,0,0);var tailP=r.HairAP+Vector3.Transform(r.HairBLocalP,r.HairAQ);var tipP=tailP+Vector3.Transform(r.TipOffset,Unit(r.HairAQ*r.HairBLocalQ));Vector3[] target=[r.HairAP,tailP,tipP];var anchors=new A[3][];
        for(int i=0;i<3;i++){float sum=TemplateLevers[i].Sum(x=>x.Weight);anchors[i]=TemplateLevers[i].Select(a=>{Check(rest.ContainsKey(a.Bone),"Missing canonical template anchor.");var p=rest[a.Bone];var local=Vector3.Transform(target[i]-p.P,Quaternion.Inverse(p.Q));return new A(a.Bone,a.Weight/sum,local+a.Lever*scale);}).ToArray();}return(guide,anchors);
    }
    private static (float Neutral,float WorstNeutral,float NeutralQ,float SeverePredicted,float SevereError) TemplateGuardStats(BodyReference r,Geom g,F[] all,F[] severe,A[][] anchors)
    {
        var neutral=all.Where(f=>f.Label is "Standing neutral" or "Idle swaying").ToArray();float nr=0,worst=0,nq=0,pred=0,error=0;foreach(int sc in Enumerable.Range(0,5)){
            var vals=neutral.Select(f=>Eval(r,g,f,anchors,sc)).ToArray();float rms=(float)Math.Sqrt(vals.Average(x=>x.pos*x.pos));if(sc==0)nr=rms;worst=Math.Max(worst,rms);nq=Math.Max(nq,(float)Math.Sqrt(vals.Average(x=>Math.Max(x.pre,x.lateral)*Math.Max(x.pre,x.lateral))));
            if(sc==0){pred=severe.Average(f=>Vector3.Distance(Points(r,g,f,anchors,0)[1],f.P["j_kami_a"].P));error=(float)Math.Sqrt(severe.Select(f=>Eval(r,g,f,anchors,0)).Average(x=>x.pos*x.pos));}
        }return(nr,worst,nq,pred,error);
    }
    private static A[]? TemplateRefitNode(BodyReference r,Geom g,A[][] seed,A[][] current,F[] core,int node,float ridge,float neutralWeight)
    {
        var aa=current[node];int n=aa.Length*3;var M=new double[n,n];var B=new double[n];foreach(var f in core)foreach(int sc in new[]{1,0,2}){
            var x=Points(r,g,f,current,sc);var original=Points(r,g,f,seed,sc);var origin=x[node];var h=f.P["j_kami_a"];bool neutral=f.Lift<.003f;Vector3 dir;
            if(node==0){Vector3 target=h.P;if(!neutral){var d=original[1]-h.P;if(d.Length()<.005f)d=f.Target-h.P;target=h.P+Unit(d)*Math.Min(f.Lift*1.04f,d.Length()*1.12f);}dir=Unit(target-origin);}
            else dir=node==1?Unit(Vector3.Transform(r.HairBLocalP,h.Q)):Unit(Vector3.Transform(r.TipOffset,Unit(h.Q*r.HairBLocalQ)));
            var w=Effective(aa,sc);Vector3 src=Vector3.Zero;var cols=new Vector3[n];for(int j=0;j<aa.Length;j++){var p=f.P[aa[j].Name];src+=w[j]*p.P;for(int k=0;k<3;k++)cols[j*3+k]=w[j]*Vector3.Transform(Axis(k),p.Q);}
            var rhs=origin-src;float weight=neutral?neutralWeight:1;for(int k=0;k<3;k++){var axis=Axis(k)-Get(dir,k)*dir;Row(M,B,cols.Select(z=>(double)Vector3.Dot(axis,z)).ToArray(),Vector3.Dot(axis,rhs),weight);}float oldPull=Vector3.Distance(Target(aa,f,sc),origin);Row(M,B,cols.Select(z=>(double)Vector3.Dot(dir,z)).ToArray(),Vector3.Dot(dir,rhs)+oldPull,.15*weight);
        }
        for(int i=0;i<aa.Length;i++)for(int k=0;k<3;k++){int j=i*3+k;M[j,j]+=ridge*ridge;B[j]+=ridge*ridge*Get(aa[i].Offset,k);}var v=Solve(M,B);var outa=aa.Select((a,i)=>a with{Offset=new((float)v[3*i],(float)v[3*i+1],(float)v[3*i+2])}).ToArray();if(outa.Any(a=>!Finite(a.Offset)||a.Offset.Length()>.60f)||outa.Select((a,i)=>Vector3.Distance(a.Offset,aa[i].Offset)).Max()>.06f)return null;return outa;
    }
    internal static float AdaptiveTemplateScale(float request,float extra)=>Math.Clamp(request*extra,.042f,.295f);
    internal static TemplatePriorResult FitSyntheticTemplate(byte[] synthetic,NativeHairExport.Assets assets,byte[] bodySkeleton,bool adaptive=false)
    {
        using(var j=JsonDocument.Parse(synthetic)){Check(j.RootElement.TryGetProperty("InputProvenance",out var provenance)&&provenance.GetString()!.StartsWith("synthetic reference-skeleton sweep",StringComparison.Ordinal),"Template requires generated source-skeleton sweep provenance.");}
        Check(assets.BodySkeletonSha256==Hash(bodySkeleton)&&assets.SkeletonSha256==Hash(assets.Skeleton),"Template skeleton provenance mismatch.");var cap=NativeHairExport.ReadCapture(synthetic,assets);var r=ReadBodyReference(bodySkeleton,assets.BodyPhysics);var all=Frames(cap,r,false,adaptive);var refs=ReferenceHeadLocal(bodySkeleton);var severe=all.Where(f=>f.Label=="Prone / head movement").OrderByDescending(f=>f.Lift).Take(Math.Max(3,all.Count(f=>f.Label=="Prone / head movement")/3)).ToArray();Check(severe.Length>=3,"No severe synthetic prone lift evidence.");float request=severe.OrderBy(f=>f.Lift).ElementAt(severe.Length/2).Lift;Check(float.IsFinite(request)&& (adaptive?request>=0&&request<=.450001f:request is >=.04f and <=.31f),$"Synthetic severe lift {request*100:F1} cm outside validated template range.");
        Check(TemplateLevers.SelectMany(x=>x).All(a=>all.All(f=>f.P.ContainsKey(a.Bone))),"Missing template anchor in synthetic sample.");
        (Geom g,A[][] anchors,float scale,TemplatePriorDiagnostics diag,float score)? best=null;
        // Modest extra clearance only via activated template scale. Test neutral
        // guard independently; no new static translation or per-pose offset.
        var core=Downsample(all.Where(f=>f.Label is "Standing neutral" or "Idle swaying").ToArray(),5).Concat(severe).Concat(all.Where(f=>f.Label=="Sitting / head movement").OrderByDescending(f=>f.Lift).Take(5)).ToArray();
        foreach(float extra in new[]{1.025f,1f,1.04f}){
            float scale=adaptive?AdaptiveTemplateScale(request,extra):request*extra;var (g,seed)=TemplateGeometry(r,refs,scale);if(seed.SelectMany(x=>x).Any(a=>a.Offset.Length()>.60f))continue;
            var variants=new List<(A[][] a,float delta)>{(seed,0)};foreach(float ridge in new[]{.7f,1.2f})foreach(float nw in new[]{2f,4f}){
                var root=TemplateRefitNode(r,g,seed,seed,core,0,ridge,nw);if(root is null)continue;var rootPlan=new[]{root,seed[1],seed[2]};var tail=TemplateRefitNode(r,g,seed,rootPlan,core,1,ridge,nw);if(tail is null)continue;
                foreach(float t in new[]{.25f,.5f,.75f,1f}){var anchors=new[]{seed[0].Select((a,i)=>a with{Offset=Vector3.Lerp(a.Offset,root[i].Offset,t)}).ToArray(),seed[1].Select((a,i)=>a with{Offset=Vector3.Lerp(a.Offset,tail[i].Offset,t)}).ToArray(),seed[2]};float delta=anchors.SelectMany((a,i)=>a.Select((x,j)=>Vector3.Distance(x.Offset,seed[i][j].Offset))).Max();variants.Add((anchors,delta));}
            }
            foreach(var variant in variants){var anchors=variant.a;var stats=TemplateGuardStats(r,g,all,severe,anchors);var guard=PreviewGuard(r,g,all,anchors,true);
                bool neutral=stats.Neutral<=.013f&&stats.WorstNeutral<=.018f&&stats.NeutralQ<=12;bool active=stats.SeverePredicted>=request*.65f&&stats.SeverePredicted<=request*1.17f;bool ok=neutral&&active&&guard.Item1;float score=(ok?0:100)+MathF.Abs(extra-1.025f)*10+stats.Neutral*10+stats.WorstNeutral*5+variant.delta*16;
                string warning="Capture-free normalized engine-design template preview. Severe lift scale comes from current model/settings and procedural solver samples; neutral is explicitly screened. Broad animation/physics directions are approximate, not verified equivalent. Test neutral, sitting, prone and recovery locally before sharing.";
                var diag=new TemplatePriorDiagnostics(ok,request*100,scale*100,g.Length*100,stats.Neutral*100,stats.WorstNeutral*100,stats.NeutralQ,stats.SeverePredicted*100,stats.SevereError*100,guard.Item2,warning);if(best is null||score<best.Value.score)best=(g,anchors,scale,diag,score);
            }
        }
        Check(best is not null,"No bounded source-relative template geometry.");var b=best!.Value;var g0=b.g;var a0=b.anchors;float[] total=[.095f,.075f,.060f];var native=a0.SelectMany((a,i)=>a.Select(x=>new NativeHairExport.Anchor(x.Name,V(x.Offset),i+1,x.Weight*total[i]))).ToArray();NativeHairExport.Capsule? alignment=null;if(r.AlignmentRadius is float rr){float len=Math.Clamp(Math.Max(r.HairBLocalP.Length()*2.2f,b.scale*1.25f),.08f,.50f);alignment=new("j_kami_a","j_kami_a",[r.HairBLocalP.Length()*.15f,rr*.4f,len],[r.HairBLocalP.Length()*.15f,rr*.4f,-len],rr,[1,2]);}
        var plan=new NativeHairExport.LiftPlan(Hash(assets.Model),Hash(assets.HairPhysics),Hash(assets.BodyPhysics),Hash(assets.Skeleton),r.SkeletonHash,cap.Hash,r.Provenance,V(g0.G),Q(g0.GuideQ),V(r.HairAP),Q(r.HairAQ),V(r.HairBLocalP),Q(r.HairBLocalQ),V(r.TipOffset),native,alignment,false,b.diag.ExperimentalPreviewEligible,b.diag.Warning);return new(plan,b.diag);
    }
}
