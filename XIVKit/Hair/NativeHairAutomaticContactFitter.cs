using System.Numerics;
namespace JTweaks.Hair;
internal static partial class NativeHairLiftFitter
{
    // Deterministic, capture-free search over a quasi-static projected same-chain model.
    // Contacts are ordinary native plane/sphere constraints; no runtime transforms are written.
    internal sealed record AutomaticContactMetric(string Group,int Count,float BeforeRootCm,float AfterRootCm,float BeforeTipCm,float AfterTipCm,float MaxRootDriftCm,float MaxTipSwingDeg);
    internal sealed record AutomaticContactReport(string Scope,int Samples,int Planes,int Spheres,float TrainBefore,float TrainAfter,float HeldBefore,float HeldAfter,AutomaticContactMetric[] Metrics){ public bool UsedConservativeFallback { get; init; } public bool UsedCarrierOnly { get; init; } public bool UsedTurnOnly { get; init; } }
    internal sealed record AutomaticContactResult(NativeHairExport.Result Result,AutomaticContactReport Report,HairNativeCalibrationProfile.Anchor[] Anchors,HairNativeCalibrationProfile.Plane[] Planes,HairNativeCalibrationProfile.Sphere[] Spheres);
    private sealed record ACShape(int Node,string Bone,Vector3 V,float Value,bool Sphere);
    private sealed record ACFrame(F Fm,Vector3 BaseRoot,Vector3 BaseTip,Vector3 Goal,Vector3 GoalAxis,Vector3 Back,bool Held,bool Validation,bool Guard,float Weight);
    private readonly record struct ACPair(Vector3 Root,Vector3 Tip,bool Feasible);
    private static Vector3 ACUnit(Vector3 a,Vector3 fallback){float n=a.LengthSquared();return n>1e-10f&&float.IsFinite(n)?a/MathF.Sqrt(n):fallback;}
    private static float ACDot(Vector3 a,Vector3 b)=>Math.Clamp(Vector3.Dot(a,b),-1f,1f);
    private static float ACAngle(Vector3 a,Vector3 b)=>MathF.Acos(ACDot(ACUnit(a,Vector3.UnitX),ACUnit(b,Vector3.UnitX)))*180f/MathF.PI;
    private static Vector3 ACDir(F f){var up=ACUnit(f.P["j_sebo_c"].P-f.P["j_sebo_b"].P,Vector3.UnitY);var lat=ACUnit(f.P["j_sako_r"].P-f.P["j_sako_l"].P,Vector3.UnitZ);var back=ACUnit(Vector3.Cross(lat,up),Vector3.UnitX);var front=(f.P["j_mune_l"].P+f.P["j_mune_r"].P)*.5f-f.P["j_sebo_c"].P;return Vector3.Dot(front,back)>0?-back:back;}
    private static Vector3 ACProject(Vector3 origin,float length,Vector3 point,Vector3 normal,float threshold,ref bool feasible)
    {
        if(!float.IsFinite(threshold)||threshold>1.001f){feasible=false;return point;}
        if(threshold<=-1)return point;
        var dir=ACUnit(point-origin,Vector3.UnitX);float dot=ACDot(dir,normal);if(dot>=threshold)return point;
        float z=Math.Clamp(threshold,-1f,1f);var tangent=dir-dot*normal;
        if(tangent.LengthSquared()<1e-10f)tangent=Vector3.Cross(normal,Math.Abs(normal.X)<.7f?Vector3.UnitX:Vector3.UnitY);
        return origin+length*(z*normal+MathF.Sqrt(Math.Max(0,1-z*z))*ACUnit(tangent,Vector3.UnitZ));
    }
    private static Vector3 ACApply(F f,ACShape s,Vector3 origin,float length,Vector3 point,ref bool feasible)
    {
        var b=f.P[s.Bone];
        if(s.Sphere){
            var center=b.P+Vector3.Transform(s.V,b.Q);var off=origin-center;float d=off.Length();
            if(d<1e-5f){if(length<s.Value)feasible=false;return point;}
            float threshold=(s.Value*s.Value-length*length-d*d)/(2*length*d);
            return ACProject(origin,length,point,off/d,threshold,ref feasible);
        }
        var normal=Vector3.Transform(s.V,b.Q);float h=(s.Value+Vector3.Dot(b.P-origin,normal))/length;
        return ACProject(origin,length,point,normal,h,ref feasible);
    }
    private static float ACGaps(F f,ACShape s,Vector3 point)
    {
        var b=f.P[s.Bone];return s.Sphere?Vector3.Distance(point,b.P+Vector3.Transform(s.V,b.Q))-s.Value:Vector3.Dot(point-b.P,Vector3.Transform(s.V,b.Q))-s.Value;
    }
    private static ACPair ACRun(ACFrame f,Vector3 root,Vector3 tip,Vector3 guide,float length,float lever,IReadOnlyList<ACShape> shapes)
    {
        bool valid=true;var x=root;
        for(int iter=0;iter<10;iter++)foreach(var s in shapes)if(s.Node==1)x=ACApply(f.Fm,s,guide,length,x,ref valid);
        var y=x+lever*ACUnit(tip-x,ACUnit(tip-root,Vector3.UnitX));
        for(int iter=0;iter<10;iter++)foreach(var s in shapes)if(s.Node==2)y=ACApply(f.Fm,s,x,lever,y,ref valid);
        foreach(var s in shapes)if(ACGaps(f.Fm,s,s.Node==1?x:y)<-.0015f)valid=false;
        return new(x,y,valid&&Finite(x)&&Finite(y));
    }
    private static float ACPosteriorWeight(string label)=>label is "Sitting / head movement" or "Standing look up"?9f:4f;
    private static float ACClearanceBias(float clearance,float lift)=>Math.Min(Math.Max(0,clearance)*.22f, Math.Max(0,lift)*.2f);
    private static float ACCost(ACFrame f,ACPair p,float lever,bool clearanceFirst)
    {
        if(!p.Feasible)return 10000;
        var delta=p.Root-f.Goal;var axis=ACUnit(p.Tip-p.Root,f.GoalAxis);
        float posterior=Math.Max(0,Vector3.Dot(f.Goal-p.Root,f.Back));
        float aim=Math.Max(0,Vector3.Dot(f.GoalAxis-axis,f.Back))*lever;
        float rootDrift=Vector3.Distance(p.Root,f.BaseRoot),swing=ACAngle(axis,f.BaseTip-f.BaseRoot);
        // Permit small resting drift, but penalize visibly larger changes.
        float guard=f.Guard?(clearanceFirst?35:50)*MathF.Pow(Math.Max(0,rootDrift-(clearanceFirst?.015f:.009f)),2)+(clearanceFirst?10:15)*MathF.Pow(Math.Max(0,(swing-(clearanceFirst?6f:4f))*MathF.PI/180*lever),2):0;
        return f.Weight*(delta.LengthSquared()+(clearanceFirst?ACPosteriorWeight(f.Fm.Label):1.8f)*posterior*posterior+.65f*lever*lever*Vector3.DistanceSquared(axis,f.GoalAxis)+1.2f*aim*aim+guard);
    }
    private static Vector3[] ACDirections(int n)
    {
        return Enumerable.Range(0,n).Select(i=>{float y=1-2*(i+.5f)/n;float a=i*2.39996323f;float m=MathF.Sqrt(Math.Max(0,1-y*y));return new Vector3(m*MathF.Cos(a),y,m*MathF.Sin(a));}).ToArray();
    }
    private static float ACQuantile(IEnumerable<float> v,float q){var xs=v.Order().ToArray();return xs[(int)Math.Clamp(Math.Round((xs.Length-1)*q),0,xs.Length-1)];}
    // Stronger clearance is preferred; if its final independent pocket of synthetic
    // poses cannot safely satisfy the native constraints, retry the previous,
    // conservative source-only method. Asset and cancellation failures still fail closed.
    private sealed class ClearanceFitRejectedException : Exception {}
    internal static AutomaticContactResult FitAutomaticContacts(NativeHairExport.Assets assets,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift,CancellationToken cancel)
    {
        try{return FitAutomaticContactsCore(assets,settings,lift,cancel,true);}
        catch(ClearanceFitRejectedException){cancel.ThrowIfCancellationRequested();return FitAutomaticContactsCore(assets,settings,lift,cancel,false);}
    }
    private static AutomaticContactResult FitAutomaticContactsCore(NativeHairExport.Assets assets,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift,CancellationToken cancel,bool clearanceFirst)
    {
        cancel.ThrowIfCancellationRequested();
        var body=assets.BodySkeleton??throw new InvalidDataException("A verified body fitting skeleton is required.");
        var synthetic=NativeHairSyntheticCalibration.Generate(assets,body,settings,lift);
        var initial=NativeHairExport.ReadCapture(synthetic,assets);
        if(!initial.HasLift){
            Check(initial.HasTurn&&lift.ChainRotation>0,"The source solver predicts no material lift or turn at these settings; no correction PMP is needed.");
            var turnOnly=NativeHairExport.BuildExperimentalPriorTurnCandidate(assets,lift,true);
            return new(turnOnly,new AutomaticContactReport("No material synthetic lift (2 mm resolution); turn-only native candidate.",initial.Samples.Length,0,0,0,0,0,0,[]){UsedTurnOnly=true},[],[],[]);
        }
        var fit=FitSameChainVirtualPlan(synthetic,assets,body,true);
        Check(fit.Diagnostics.NumericalBounded,"Source-only carrier fit was not bounded.");
        var baseResult=NativeHairExport.BuildSameChainVirtualCandidate(assets,synthetic,fit.Plan,lift,fit.VirtualLeverMultiplier,true,fit.ZeroTipAnimation,initial.HasTurn);
        cancel.ThrowIfCancellationRequested();
        var sweep=NativeHairSyntheticCalibration.GenerateContactSweep(assets,body,settings,lift);
        var r=ReadBodyReference(body,assets.BodyPhysics);var cap=NativeHairExport.ReadCapture(sweep,assets);var all=Frames(cap,r,false,true);
        var g=new Vector3(fit.Plan.GuideP[0],fit.Plan.GuideP[1],fit.Plan.GuideP[2]);float len=Vector3.Distance(g,r.HairAP),ell=r.HairBLocalP.Length()*fit.VirtualLeverMultiplier;
        A[] Anch(int node){var a=fit.Plan.Anchors.Where(x=>x.Node==node).ToArray();float sum=a.Sum(x=>x.Stiffness);return a.Select(x=>new A(x.Bone,x.Stiffness/sum,new(x.Offset[0],x.Offset[1],x.Offset[2]))).ToArray();}
        var root=Anch(1);var tip=Anch(2);float ratio=fit.Plan.Anchors.Where(x=>x.Node==2).Sum(x=>x.Stiffness)/fit.Plan.Anchors.Where(x=>x.Node==1).Sum(x=>x.Stiffness);
        // Keep three distinct source-only scenarios: ordinary quasi-static response and a
        // conservative lower-gain response for turning/lifted poses. Hold out every fifth
        // frame in each intended range; the solver never reads a captured pose.
        var frames=new List<ACFrame>();
        foreach(var f in all){cancel.ThrowIfCancellationRequested();bool neutral=f.Label is "Standing neutral" or "Idle swaying";bool guard=neutral||f.Label is "Prone / head movement" or "Standing look down"||f.Label=="Sitting / head movement"&&f.Lift<.015f;
            float w=f.Label switch{"Standing neutral"=>3,"Idle swaying"=>2,"Sitting / head movement"=>clearanceFirst?7:3,"Prone / head movement"=>3,"Standing look left" or "Standing look right"=>4,"Standing look up"=>clearanceFirst?5:3,_=>1};
            var goal=neutral?f.P["j_kami_a"].P:f.Target;
            if(clearanceFirst&&!guard)goal+=ACClearanceBias(settings.Clearance,f.Lift)*ACDir(f); goal=g+len*ACUnit(goal-g,Vector3.UnitX);
            var axis=ACUnit(Vector3.Transform(r.HairBLocalP,f.Q),Vector3.UnitX);
            foreach(int sc in new[]{0,1,2}){var pred=SCPredict(f,root,tip,g,len,ell,sc,ratio);
                var x=pred.Root;var y=pred.Tip;
                if(sc==1&&!guard){x=g+len*ACUnit(Vector3.Lerp(x,f.P["j_kami_a"].P,.45f)-g,Vector3.UnitX);y=x+ell*ACUnit(Vector3.Lerp(ACUnit(y-pred.Root,axis),Vector3.Transform(Vector3.UnitX,r.HairAQ),.35f),axis);}
                if(sc==2){
                    // Independent source-based uncertainty envelope: the engine may retain
                    // the native head-linked endpoint or only partially honor attraction.
                    x=g+len*ACUnit(f.P["j_kami_a"].P-g,Vector3.UnitX);
                    if(!guard)x=g+len*ACUnit(Vector3.Lerp(x,pred.Root,.35f)-g,Vector3.UnitX);
                    var bindAxis=ACUnit(Vector3.Transform(Vector3.UnitX,r.HairAQ),Vector3.UnitX);
                    y=x+ell*(guard?axis:ACUnit(Vector3.Lerp(bindAxis,axis,.45f),axis));
                }
                frames.Add(new(f,x,y,goal,axis,ACDir(f),f.Index%5==4,f.Index%5==3,guard,w*(sc==0?1f:sc==1?.7f:.5f)));
            }
        }
        Check(frames.Count is >=100 and <=1500,"Unsupported contact sweep size.");
        var shapes=new List<ACShape>();
        var indexed=frames.ToArray();var before=indexed.Select(f=>new ACPair(f.BaseRoot,f.BaseTip,true)).ToArray();var current=before.ToArray();
        bool IsPartition(ACFrame f,int partition)=>partition==2?f.Held:partition==1?f.Validation:!f.Held&&!f.Validation;
        float Score(ACPair[] pred,int partition)=>indexed.Select((f,i)=>(f,i)).Where(x=>IsPartition(x.f,partition)).Sum(x=>ACCost(x.f,pred[x.i],ell,clearanceFirst))/indexed.Count(f=>IsPartition(f,partition));
        bool Guard(ACPair[] pred,bool includeHeld){for(int i=0;i<indexed.Length;i++){if(indexed[i].Held&&!includeHeld)continue;
            if(!pred[i].Feasible)return false;var f=indexed[i];if(!DirectionGuard(f,pred[i]))return false;if(!f.Guard)continue;float rd=Vector3.Distance(pred[i].Root,f.BaseRoot),sw=ACAngle(pred[i].Tip-pred[i].Root,f.BaseTip-f.BaseRoot);
            float maxRoot=f.Fm.Label is "Standing neutral" or "Idle swaying"?(clearanceFirst?.028f:.009f):(clearanceFirst?.022f:.015f);float maxSwing=f.Fm.Label is "Standing neutral" or "Idle swaying"?(clearanceFirst?8f:3.5f):(clearanceFirst?9f:5.5f);
            if(rd>maxRoot||sw>maxSwing)return false;
        }return true;}
        float baseline=Score(before,0),heldBase=Score(before,2);
        // A bounded greedy search. Each plane is derived by sweeping directions in the
        // selected bone's local space; a contact threshold is derived from this asset's
        // own training and guarded poses, not a stored character or calibration profile.
        string[] bones=["j_sebo_a","j_sebo_b","j_sebo_c","j_kubi"];
        var dirs=ACDirections(72);var refs=ReferenceHeadLocal(body);
        var latWorld=ACUnit(refs["j_sako_r"].P-refs["j_sako_l"].P,Vector3.UnitZ);
        var upRef=ACUnit(refs["j_sebo_c"].P-refs["j_sebo_b"].P,Vector3.UnitY);
        var backRef=ACUnit(Vector3.Cross(latWorld,upRef),Vector3.UnitX);
        if(Vector3.Dot(backRef,(refs["j_mune_l"].P+refs["j_mune_r"].P)*.5f-refs["j_sebo_c"].P)>0)backRef=-backRef;
        bool DirectionGuard(ACFrame f,ACPair p)
        {
            if(Vector3.Dot(p.Root-f.BaseRoot,f.Back)<-.006f||Vector3.Dot(p.Tip-f.BaseTip,f.Back)<-.006f)return false;
            if(Vector3.Distance(p.Root,f.BaseRoot)>(clearanceFirst?.13f:.11f)||ACAngle(p.Tip-p.Root,f.BaseTip-f.BaseRoot)>(clearanceFirst?45:36))return false;
            if(!f.Guard&&ACAngle(p.Tip-p.Root,f.GoalAxis)>ACAngle(f.BaseTip-f.BaseRoot,f.GoalAxis)+5)return false;
            return true;
        }
        bool Offer(ACShape[] proposed,ref (float Cost,ACShape[]? Add,ACPair[]? Pred) best)
        {
            cancel.ThrowIfCancellationRequested();
            var allShapes=shapes.Concat(proposed).ToArray();var pred=new ACPair[indexed.Length];double sum=0;int n=0;
            // First evaluate the training subset. Only evaluate validation frames for promising candidates; held-out frames never select contacts.
            for(int i=0;i<indexed.Length;i++)if(!indexed[i].Held&&!indexed[i].Validation){
                var f=indexed[i];pred[i]=ACRun(f,f.BaseRoot,f.BaseTip,g,len,ell,allShapes);
                if(!pred[i].Feasible)return false;
                if(!DirectionGuard(f,pred[i])||f.Guard&&(Vector3.Distance(pred[i].Root,f.BaseRoot)>(f.Fm.Label is "Standing neutral" or "Idle swaying"?(clearanceFirst?.028f:.009f):(clearanceFirst?.022f:.015f))||ACAngle(pred[i].Tip-pred[i].Root,f.BaseTip-f.BaseRoot)>(f.Fm.Label is "Standing neutral" or "Idle swaying"?(clearanceFirst?8f:3.5f):(clearanceFirst?9f:5.5f))))return false;
                sum+=ACCost(f,pred[i],ell,clearanceFirst);n++;
            }
            float cost=(float)(sum/n);if(cost>=best.Cost)return false;
            for(int i=0;i<indexed.Length;i++)if(indexed[i].Validation){var f=indexed[i];pred[i]=ACRun(f,f.BaseRoot,f.BaseTip,g,len,ell,allShapes);}
            if(!Guard(pred,false)||Score(pred,1)>Score(current,1)*(clearanceFirst?1.03f:1.025f))return false;
            best=(cost,proposed,pred);return true;
        }
        for(int pass=0;pass<(clearanceFirst?4:3);pass++){
            int node=pass<(clearanceFirst?2:1)?1:2;var best=(Cost:Score(current,0)*.997f,Add:(ACShape[]?)null,Pred:(ACPair[]?)null);
            foreach(string bone in (clearanceFirst&&pass==1?new[]{"j_sebo_a","j_sebo_b"}:bones))foreach(var dir in dirs){
                var normalRef=Vector3.Transform(dir,refs[bone].Q);
                if(Vector3.Dot(normalRef,backRef)<.25f||Math.Abs(Vector3.Dot(normalRef,latWorld))>.38f)continue;
                var guardHeight=indexed.Select((f,i)=>(f,i)).Where(x=>x.f.Guard&&!x.f.Held&&!x.f.Validation).Select(x=>{var p=x.f.Fm.P[bone];var n=Vector3.Transform(dir,p.Q);var at=node==1?current[x.i].Root:current[x.i].Tip;return Vector3.Dot(at-p.P,n)+(node==1?(clearanceFirst?.009f:.006f):(clearanceFirst?.013f:.010f));}).Min();
                var desired=indexed.Where(f=>!f.Guard&&!f.Held&&!f.Validation).Select(f=>{var b=f.Fm.P[bone];var at=node==1?f.Goal:f.Goal+ell*f.GoalAxis;return Vector3.Dot(at-b.P,Vector3.Transform(dir,b.Q));}).ToArray();
                foreach(float q in (clearanceFirst?new[]{.25f,.55f,.80f,.95f}:new[]{.25f,.55f,.80f})){float height=Math.Min(guardHeight,ACQuantile(desired,q));if(Math.Abs(height)>=.49f)continue;
                    Offer([new(node,bone,dir,height,false)],ref best);}
            }
            if(best.Add is not null){shapes.AddRange(best.Add);current=best.Pred!;}
        }
        // Capsule-like clearance from mirrored local spheres, optimized against actual
        // source pose targets and bounded by neutral/prone guard ranges. Each pair is
        // symmetric about the source reference body's lateral axis, not world axes.
        for(int pass=0;pass<4;pass++){
            int node=clearanceFirst?(pass==2?2:1):(pass==0||pass==3?1:2);var best=(Cost:Score(current,0)*.997f,Add:(ACShape[]?)null,Pred:(ACPair[]?)null);
            foreach(string bone in (clearanceFirst&&pass==1?new[]{"j_sebo_c","j_kubi"}:bones)){
                var lat=ACUnit(Vector3.Transform(latWorld,Quaternion.Inverse(refs[bone].Q)),Vector3.UnitZ);
                var mean=Vector3.Zero;int count=0;for(int i=0;i<indexed.Length;i++){var f=indexed[i];if(f.Guard||f.Held||f.Validation||clearanceFirst&&pass==1&&f.Fm.Label is not ("Standing look left" or "Standing look right"))continue;var b=f.Fm.P[bone];var at=node==1?current[i].Root:current[i].Tip;mean+=Vector3.Transform(at-b.P,Quaternion.Inverse(b.Q));count++;}
                mean/=Math.Max(1,count);
                foreach(var dir in (clearanceFirst?(pass==1||pass==3?ACDirections(220):dirs):(pass==3?ACDirections(320):dirs)))foreach(float scale in ((clearanceFirst?pass==1||pass==3:pass==3)?new[]{.12f,.25f,.4f,.55f,.75f,1f}:new[]{.25f,.5f,.85f})){
                    var center=mean+ell*scale*dir;if(center.Length()>.66f||Vector3.Dot(Vector3.Transform(dir,refs[bone].Q),backRef)>.15f)continue;var mirror=center-2*Vector3.Dot(center,lat)*lat;
                    float radius=indexed.Select((f,i)=>(f,i)).Where(x=>x.f.Guard&&!x.f.Held&&!x.f.Validation).Select(x=>{var b=x.f.Fm.P[bone];var at=node==1?current[x.i].Root:current[x.i].Tip;return Math.Min(Vector3.Distance(at,b.P+Vector3.Transform(center,b.Q)),Vector3.Distance(at,b.P+Vector3.Transform(mirror,b.Q)))+(node==1?(clearanceFirst?.009f:.006f):(clearanceFirst?.013f:.009f));}).Min();
                    radius=Math.Min(radius,.245f);if(radius<.025f)continue;
                    foreach(float factor in new[]{.94f,1f}){float rr=radius*factor;if(Vector3.DistanceSquared(center,mirror)<1e-5f)Offer([new(node,bone,center,rr,true)],ref best);else Offer([new(node,bone,center,rr,true),new(node,bone,mirror,rr,true)],ref best);}
                }
            }
            if(best.Add is not null){shapes.AddRange(best.Add);current=best.Pred!;}
        }
        // Refine the tip after root contacts are chosen; a lower-back plane can
        // supply clearance without requiring another root correction.
        for(int pass=0;clearanceFirst&&pass<2;pass++){
            var best=(Cost:Score(current,0)*.999f,Add:(ACShape[]?)null,Pred:(ACPair[]?)null);
            foreach(string bone in new[]{"j_sebo_a","j_sebo_b"})foreach(var dir in ACDirections(144)){
                var normalRef=Vector3.Transform(dir,refs[bone].Q);
                if(Vector3.Dot(normalRef,backRef)<.25f||Math.Abs(Vector3.Dot(normalRef,latWorld))>.38f)continue;
                var guardHeight=indexed.Select((f,i)=>(f,i)).Where(x=>x.f.Guard&&!x.f.Held&&!x.f.Validation).Select(x=>{var p=x.f.Fm.P[bone];return Vector3.Dot(current[x.i].Tip-p.P,Vector3.Transform(dir,p.Q))+.003f;}).Min();
                var desired=indexed.Where(f=>!f.Guard&&!f.Held&&!f.Validation&&f.Fm.Label is "Sitting / head movement" or "Standing look up").Select(f=>{var b=f.Fm.P[bone];return Vector3.Dot(f.Goal+ell*f.GoalAxis-b.P,Vector3.Transform(dir,b.Q));}).ToArray();
                foreach(float q in (clearanceFirst?new[]{.25f,.55f,.80f,.95f}:new[]{.25f,.55f,.80f})){float height=Math.Min(guardHeight,ACQuantile(desired,q));if(Math.Abs(height)>=.49f)continue;Offer([new(2,bone,dir,height,false)],ref best);}
            }
            if(best.Add is not null){shapes.AddRange(best.Add);current=best.Pred!;}
        }
        for(int i=0;i<indexed.Length;i++){var f=indexed[i];current[i]=ACRun(f,f.BaseRoot,f.BaseTip,g,len,ell,shapes);}
        bool carrierOnly=false;
        if(!(shapes.Count>0&&Score(current,0)<baseline&&Score(current,2)<=heldBase*1.025f&&Guard(current,true))){
            if(clearanceFirst)throw new ClearanceFitRejectedException();
            // Sub-2cm requests may already be adequately represented by the fitted carrier.
            // Do not invent contacts just to achieve a positive synthetic percentage.
            if(lift.Amount<=.020001f&&fit.Diagnostics.BehaviorPassed&&fit.Diagnostics.HeldMetrics.All(m=>m.NamedStressWorstPositionRmsCm<=Math.Max(1.5f,lift.Amount*125f)&&m.NamedStressWorstAxisRmsDeg<=15f)&&Guard(before,true)){
                shapes.Clear(); current=before.ToArray(); carrierOnly=true;
            }else throw new InvalidDataException("Automatic contact fit could not satisfy the source-only clearance and motion guards; no PMP was written.");
        }
        var planes=shapes.Where(s=>!s.Sphere).Select((s,i)=>new HairNativeCalibrationProfile.Plane(s.Node,"ac_plane"+i,s.Bone,V(s.V),s.Value)).ToArray();
        var spheres=shapes.Where(s=>s.Sphere).Select((s,i)=>new HairNativeCalibrationProfile.Sphere(s.Node,"ac_sphere"+i,s.Bone,V(s.V),s.Value)).ToArray();
        var offsets=Array.Empty<HairNativeCalibrationProfile.Anchor>();
        var result=carrierOnly?baseResult:HairNativeCalibrationProfile.ApplyContacts(baseResult,offsets,planes,spheres,null,cancel);
        var metrics=indexed.Select((f,i)=>(f,i)).Where(x=>x.f.Held).GroupBy(x=>x.f.Fm.Label).Select(gr=>{
            float R(ACPair[] p)=>100*MathF.Sqrt(gr.Average(x=>Vector3.DistanceSquared(p[x.i].Root,x.f.Goal)));
            float T(ACPair[] p)=>100*MathF.Sqrt(gr.Average(x=>Vector3.DistanceSquared(ACUnit(p[x.i].Tip-p[x.i].Root,x.f.GoalAxis)*ell,x.f.GoalAxis*ell)));
            return new AutomaticContactMetric(gr.Key,gr.Count(),R(before),R(current),T(before),T(current),100*gr.Max(x=>Vector3.Distance(before[x.i].Root,current[x.i].Root)),gr.Max(x=>ACAngle(before[x.i].Tip-before[x.i].Root,current[x.i].Tip-current[x.i].Root)));
        }).ToArray();
        var report=new AutomaticContactReport("Synthetic source-only fixed-length projection; not verified native Havok simulation.",indexed.Length,planes.Length,spheres.Length,baseline,Score(current,0),heldBase,Score(current,2),metrics){UsedConservativeFallback=!clearanceFirst,UsedCarrierOnly=carrierOnly};
        return new(result,report,offsets,planes,spheres);
    }
}
