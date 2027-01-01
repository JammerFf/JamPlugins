using System.Numerics;
using System.Text.Json;
namespace JTweaks.Hair;
internal static partial class NativeHairLiftFitter
{
    // Capture-free source-only split carrier design. It does NOT prove that a later
    // native chain root inherits the rotating parent's current position. Never
    // auto-install/share or mark equivalent. Only generated source samples enter
    // this fit; no stored character positions, capture paths or fixture hashes.
    internal sealed record SplitMetric(string Group,int Frames,float DesiredCm,float NominalMotionCm,float NominalPositionRmsCm,float WorstPositionRmsCm,float NominalAxisRmsDeg,float WorstAxisRmsDeg);
    internal sealed record SplitDiagnostics(bool NumericalBounded,bool BehaviorPassed,int Train,int Held,float GuideReachCm,float VirtualLeverMultiplier,string OrientationMode,float MinCarrierRayCm,float MinOrientationRayCm,float MaxCarrierConeDegrees,float MaxOffsetCm,SplitMetric[] HeldMetrics,string Warning);
    internal sealed record SplitFitResult(NativeHairExport.LiftPlan Plan,float VirtualLeverMultiplier,SplitDiagnostics Diagnostics);
    private sealed record SF(F Fm,Vector3 Goal,Vector3 Axis,Vector3 NativeP,float W,bool Train,bool Neutral,bool SeatZero,bool SeatActive,bool Prone);
    private sealed record SR(A[] Anchors,float Score);
    private static readonly float[] SplitGains=[1f,.85f,1.15f];
    private static float[] SW(A[] a,int scenario){var w=a.Select(x=>x.Weight*(x.Name is "j_kao" or "j_kami_a"?1:SplitGains[scenario])).ToArray();float sum=w.Sum();for(int i=0;i<w.Length;i++)w[i]/=sum;return w;}
    private static Vector3 ST(A[] a,F f,int sc){var w=SW(a,sc);Vector3 v=default;for(int i=0;i<a.Length;i++){var p=f.P[a[i].Name];v+=w[i]*(p.P+Vector3.Transform(a[i].Offset,p.Q));}return v;}
    private static Vector3 SD(Vector3 x)=>x.LengthSquared()>1e-10f&&Finite(x)?Vector3.Normalize(x):Vector3.Zero;
    private static float SAxis(Vector3 a,Vector3 b)=>MathF.Acos(Math.Clamp(Vector3.Dot(SD(a),SD(b)),-1f,1f))*180f/MathF.PI;
    private static float SRms(IEnumerable<float> x){var a=x.ToArray();return a.Length==0?0:MathF.Sqrt(a.Average(z=>z*z));}
    private static IEnumerable<float[]> SWeightSets(int n){if(n==2){yield return [.25f,.75f];yield return [.5f,.5f];yield return [.75f,.25f];}else{yield return [.25f,.25f,.5f];yield return [.25f,.5f,.25f];yield return [.5f,.25f,.25f];yield return [1/3f,1/3f,1/3f];}}
    private static IEnumerable<A[]> SSpecs(string[] names){foreach(int n in new[]{2,3})foreach(var bs in Comb(names,n)){if(!bs.Any(x=>x is "j_kao" or "j_kami_a")||!bs.Any(x=>x is not ("j_kao" or "j_kami_a")))continue;foreach(var w in SWeightSets(n))yield return bs.Select((b,i)=>new A(b,w[i],Vector3.Zero)).ToArray();}}
    private static A[] SetOffsets(A[] a,double[] z)=>a.Select((x,i)=>x with{Offset=new((float)z[3*i],(float)z[3*i+1],(float)z[3*i+2])}).ToArray();
    private static double[] GetOffsets(A[] a)=>a.SelectMany(x=>new double[]{x.Offset.X,x.Offset.Y,x.Offset.Z}).ToArray();
    private static float SWeightedRms(SF[] fs,A[] a,Vector3[,] origins,Vector3[,] goals,float len){double error=0,w=0;for(int i=0;i<fs.Length;i++)if(!fs[i].Train)for(int s=0;s<3;s++){var raw=ST(a,fs[i].Fm,s)-origins[s,i];if(raw.Length()<.04f)return float.PositiveInfinity;var x=origins[s,i]+len*SD(raw);float e=Vector3.Distance(x,goals[s,i]);error+=e*e*fs[i].W*fs[i].W;w+=fs[i].W*fs[i].W;}return w>0?(float)Math.Sqrt(error/w):float.PositiveInfinity;}
    private static SR[] SLinear(SF[] fs,Vector3[,] origins,Vector3[,] goals,float length,string[] names,int count,float ridge)
    {
        var candidates=new List<SR>();foreach(var spec in SSpecs(names)){int n=spec.Length*3;var M=new double[n,n];var B=new double[n];bool valid=true;
            for(int i=0;i<fs.Length&&valid;i++)if(fs[i].Train)for(int sc=0;sc<3;sc++){
                var f=fs[i];var o=origins[sc,i];var dir=SD(goals[sc,i]-o);if(dir==Vector3.Zero){valid=false;break;}var w=SW(spec,sc);Vector3 src=default;var cols=new Vector3[n];for(int j=0;j<spec.Length;j++){var p=f.Fm.P[spec[j].Name];src+=w[j]*p.P;for(int k=0;k<3;k++)cols[j*3+k]=w[j]*Vector3.Transform(Axis(k),p.Q);}
                var rhs=o-src;float weight=f.W*(sc==0?1:.65f);for(int k=0;k<3;k++){var axis=Axis(k)-Get(dir,k)*dir;Row(M,B,cols.Select(z=>(double)Vector3.Dot(axis,z)).ToArray(),Vector3.Dot(axis,rhs),weight);}Row(M,B,cols.Select(z=>(double)Vector3.Dot(dir,z)).ToArray(),Vector3.Dot(dir,rhs)+length*1.35f,.19f*weight);
            }
            if(!valid)continue;for(int j=0;j<n;j++)M[j,j]+=ridge*ridge;var a=SetOffsets(spec,Solve(M,B));if(a.Any(x=>!Finite(x.Offset)||x.Offset.Length()>.62f))continue;
            bool safe=true;for(int i=0;i<fs.Length&&safe;i++)for(int s=0;s<3;s++)if((ST(a,fs[i].Fm,s)-origins[s,i]).Length()<.045f){safe=false;break;}if(!safe)continue;float score=SWeightedRms(fs,a,origins,goals,length);if(float.IsFinite(score))candidates.Add(new(a,score));
        }return candidates.OrderBy(a=>a.Score).Take(count).ToArray();
    }
    private static double[] SResidual(SF[] fs,A[] spec,double[] z,double[] z0,Vector3[,] origins,Vector3[,] goals,float len,bool orient,float restGain)
    {
        var a=SetOffsets(spec,z);var residual=new List<double>(fs.Length*9+z.Length+spec.Length);for(int i=0;i<fs.Length;i++)if(fs[i].Train)for(int sc=0;sc<3;sc++){
            var f=fs[i];var o=origins[sc,i];var raw=ST(a,f.Fm,sc)-o;var dir=SD(raw);var want=SD(goals[sc,i]-o);var e=orient?dir-want:o+len*dir-goals[sc,i];float weight=f.W*(f.Neutral||f.SeatZero?restGain:1)*(sc==0?1:.6f);if(orient&&f.Prone)weight*=1.3f;residual.Add(e.X*weight);residual.Add(e.Y*weight);residual.Add(e.Z*weight);residual.Add(Math.Max(0,.05-raw.Length())*.2);
        }
        for(int i=0;i<z.Length;i++)residual.Add((z[i]-z0[i])*(orient?.05:.035));foreach(var v in a)residual.Add(Math.Max(0,v.Offset.Length()-.62f)*5);return residual.ToArray();
    }
    private static A[] SRefine(SF[] fs,A[] a,Vector3[,] origins,Vector3[,] goals,float len,bool orient,float restGain)
    {
        var z0=GetOffsets(a);var z=z0.ToArray();float damp=.08f;double Loss(double[] v)=>v.Sum(x=>x*x);var r=SResidual(fs,a,z,z0,origins,goals,len,orient,restGain);double best=Loss(r);int n=z.Length;
        for(int it=0;it<55;it++){
            var J=new double[n][];for(int j=0;j<n;j++){var zz=z.ToArray();zz[j]+=.00015;var v=SResidual(fs,a,zz,z0,origins,goals,len,orient,restGain);J[j]=v.Select((x,k)=>(x-r[k])/.00015).ToArray();}
            var M=new double[n,n];var B=new double[n];for(int j=0;j<n;j++){for(int k=0;k<r.Length;k++)B[j]-=J[j][k]*r[k];for(int l=0;l<n;l++){double v=0;for(int k=0;k<r.Length;k++)v+=J[j][k]*J[l][k];M[j,l]=v;}M[j,j]+=damp;}
            var dx=Solve(M,B);double norm=Math.Sqrt(dx.Sum(x=>x*x));if(norm<1e-6)break;double scale=Math.Min(1,.06/Math.Max(norm,1e-10));var zz2=z.Select((v,i)=>v+scale*dx[i]).ToArray();var rr=SResidual(fs,a,zz2,z0,origins,goals,len,orient,restGain);double cost=Loss(rr);if(cost<best){z=zz2;r=rr;best=cost;damp=Math.Max(.00001f,damp*.6f);}else damp*=3;if(damp>1e5)break;
        }return SetOffsets(a,z);
    }
    private static Vector3[,] SCarrier(SF[] fs,A[] a,Vector3 g,float len){var x=new Vector3[3,fs.Length];for(int s=0;s<3;s++)for(int i=0;i<fs.Length;i++)x[s,i]=g+len*SD(ST(a,fs[i].Fm,s)-g);return x;}
    private static float SWorstPos(SF[] fs,Vector3[,] x,Func<SF,bool> pred){float result=0;for(int sc=0;sc<3;sc++)result=Math.Max(result,SRms(Enumerable.Range(0,fs.Length).Where(i=>!fs[i].Train&&pred(fs[i])).Select(i=>Vector3.Distance(x[sc,i],fs[i].Goal))));return result;}
    private static float SWorstAngle(SF[] fs,Vector3[,] x,A[] a,Func<SF,bool> pred){float result=0;for(int sc=0;sc<3;sc++)result=Math.Max(result,SRms(Enumerable.Range(0,fs.Length).Where(i=>!fs[i].Train&&pred(fs[i])).Select(i=>SAxis(ST(a,fs[i].Fm,sc)-x[sc,i],fs[i].Axis))));return result;}
    // Permit automatic fitting to use the low/high ends of the actual solver's
    // seated target range when a user's settings shift the absolute clearance.
    // The target itself stays exactly what their solver generated.
    internal static (float Low,float High,bool LowAnyAngle)? AdaptiveSmallSeatBands(float minimum,float maximum)
    {
        Check(float.IsFinite(minimum)&&float.IsFinite(maximum)&&minimum>=0&&maximum>=minimum,"Invalid seated lift range.");
        if(maximum-minimum<=.0001f)return maximum>.002f?(-1f,minimum-.0001f,true):(maximum+.0001f,maximum+.0002f,true);
        if(maximum<.04f||maximum-minimum<=.008f)return (minimum+.20f*(maximum-minimum),minimum+.70f*(maximum-minimum),true);
        return null;
    }
    private static (float Low,float High,bool LowAnyAngle) SeatBands(F[] frames,Vector3 upRef,bool adaptive)
    {
        if(!adaptive)return (.015f,.05f,false);
        var sitting=frames.Where(x=>x.Label=="Sitting / head movement").ToArray();
        Check(sitting.Length>=10,"Missing source seated sweep.");
        var normal=sitting.Where(x=>Vector3.Dot(SD(x.P["j_sebo_c"].P-x.P["j_sebo_a"].P),upRef)>MathF.Cos(18*MathF.PI/180)).ToArray();
        // Small requested lifts need relative seated thresholds; the legacy absolute
        // 1.5 cm/5 cm thresholds can put both bands above the full observed range.
        float minimum=sitting.Min(x=>x.Lift),maximum=sitting.Max(x=>x.Lift);
        if(AdaptiveSmallSeatBands(minimum,maximum) is {} bands)return bands;
        float low=normal.Any(x=>x.Lift<=.015f)?.015f:(normal.Length>0?normal.Min(x=>x.Lift):sitting.Min(x=>x.Lift))+.004f;
        var high=sitting.Max(x=>x.Lift);
        Check(high-sitting.Min(x=>x.Lift)>.008f,"Source seated solver targets have insufficient variation.");
        float threshold=high>.05f?.05f:sitting.Min(x=>x.Lift)+.70f*(high-sitting.Min(x=>x.Lift));
        if(threshold<=low)threshold=(low+high)*.5f;
        return (low,threshold,normal.Length==0);
    }

    internal static SplitFitResult FitSplitCarrierPlan(byte[] synthetic,NativeHairExport.Assets assets,byte[] bodySkeleton,bool adaptive=false)
    {
        using(var j=JsonDocument.Parse(synthetic)){Check(j.RootElement.TryGetProperty("InputProvenance",out var provenance)&&provenance.GetString()!.StartsWith("synthetic reference-skeleton sweep (not measured",StringComparison.Ordinal)&&!j.RootElement.TryGetProperty("OptionalMeasuredProne",out _),"Split carrier requires generated source-skeleton sweep without measured pose clips.");}
        var cap=NativeHairExport.ReadCapture(synthetic,assets);var r=ReadBodyReference(bodySkeleton,assets.BodyPhysics);var all=Frames(cap,r,false,adaptive);var refs=ReferenceHeadLocal(bodySkeleton);var neutralUp=SD(refs["j_sebo_c"].P-refs["j_sebo_a"].P);var basePlan=FitSyntheticTemplateV2(synthetic,assets,bodySkeleton,adaptive).Plan;
        Check(basePlan.Alignment is not null&&basePlan.Alignment.Nodes.SequenceEqual(new[]{1,2}),"Split carrier requires verified original Hair A roll capsule.");var g=new Vector3(basePlan.GuideP[0],basePlan.GuideP[1],basePlan.GuideP[2]);float len=Vector3.Distance(g,r.HairAP);Check(len is >.04f and <.45f,"Unsupported source carrier reach.");
        var bands=SeatBands(all,neutralUp,adaptive);var counts=all.GroupBy(x=>x.Label).ToDictionary(x=>x.Key,x=>x.Count());var frames=new List<SF>();foreach(var f in all){var h=f.P["j_kami_a"];bool neutral=f.Label is "Standing neutral" or "Idle swaying",prone=f.Label=="Prone / head movement",seated=f.Label=="Sitting / head movement";var up=SD(f.P["j_sebo_c"].P-f.P["j_sebo_a"].P);bool seatZero=seated&&f.Lift<=bands.Low&&(bands.LowAnyAngle||Vector3.Dot(up,neutralUp)>MathF.Cos(18*MathF.PI/180)),seatActive=seated&&f.Lift>bands.High;var target=neutral?h.P:f.Target;if(prone&&f.Lift>.05f)target+=Math.Min(.015f,Math.Min(f.Lift*.075f,r.HairBLocalP.Length()*.18f))*SD(target-h.P);float weight=f.Label switch{"Standing neutral"=>6,"Idle swaying"=>4,"Prone / head movement"=>5,"Sitting / head movement"=>3,"Standing look left" or "Standing look right"=>.8f,"Standing look up"=>1.2f,"Standing look down"=>1.8f,_=>1};weight/=counts[f.Label];if(seatZero)weight*=4;if(seatActive)weight*=5;frames.Add(new(f,target,SD(Vector3.Transform(r.HairBLocalP,h.Q)),h.P,MathF.Sqrt(weight),f.Index%2==0,neutral,seatZero,seatActive,prone));}
        var fs=frames.ToArray();Check((adaptive||fs.Any(x=>x.SeatZero)&&fs.Any(x=>x.SeatActive))&&fs.Any(x=>x.Prone),"Generated source must include both resting and lifted sitting/prone.");string[] canonical=["j_kao","j_kami_a","j_kubi","j_sebo_a","j_sebo_b","j_sebo_c","j_sako_l","j_sako_r"];var names=canonical.Where(n=>fs.All(f=>f.Fm.P.ContainsKey(n))).ToArray();Check(names.Length>=5,"Insufficient compatible source anchor bones.");
        var origin=new Vector3[3,fs.Length];var aim=new Vector3[3,fs.Length];var goals=new Vector3[3,fs.Length];for(int s=0;s<3;s++)for(int i=0;i<fs.Length;i++){origin[s,i]=g;aim[s,i]=g+len*SD(fs[i].Goal-g);goals[s,i]=fs[i].Goal;}
        var seeds=SLinear(fs,origin,aim,len,names,16,.07f);Check(seeds.Length>0,"No bounded source carrier ray seed.");A[]? carrier=null;Vector3[,]? xbest=null;float score=float.PositiveInfinity;
        foreach(var seed in seeds)foreach(float rg in new[]{1f,1.8f,3f}){var a=SRefine(fs,seed.Anchors,origin,goals,len,false,rg);if(a.Any(z=>!Finite(z.Offset)||z.Offset.Length()>.635f))continue;var x=SCarrier(fs,a,g,len);float n=SWorstPos(fs,x,f=>f.Neutral),s=SWorstPos(fs,x,f=>f.SeatZero),u=SWorstPos(fs,x,f=>f.SeatActive),p=SWorstPos(fs,x,f=>f.Prone),v=SWeightedRms(fs,a,origin,goals,len);float co=n+s+.25f*u+.75f*p+v;if(co<score){score=co;carrier=a;xbest=x;}}
        Check(carrier is not null&&xbest is not null,"No finite source carrier refinement.");A[]? orient=null;float bestOrient=float.PositiveInfinity,mult=0;string orientationMode="source-ray-refit";float hairB=r.HairBLocalP.Length();
        // Orientation has a different target from translation. Do not let the
        // active-seated positional weight pull a virtual ray away from the head.
        var of=fs.Select(f=>{float w=f.Fm.Label switch{"Standing neutral"=>6,"Idle swaying"=>4,"Prone / head movement"=>5,"Sitting / head movement"=>3,"Standing look left" or "Standing look right"=>.8f,"Standing look up"=>1.2f,"Standing look down"=>1.8f,_=>1};w/=counts[f.Fm.Label];if(f.Fm.Label=="Sitting / head movement"&&f.Fm.Lift<.002f)w*=3;return f with{W=MathF.Sqrt(w)};}).ToArray();
        // Rounded dimensionless native design prior from source-only ray fitting.
        // Regenerate offsets by exact current HairB length, then explicitly gate
        // against the current source pose ensemble. No fixture transform is read.
        if(names.Contains("j_kami_a")&&names.Contains("j_sebo_a")&&hairB*3.375f<=.36f){var p0=new A("j_kami_a",.75f,new Vector3(7.53f,1.28f,-.21f)*hairB);var p1=new A("j_sebo_a",.25f,new Vector3(-6.07f,-4.30f,.93f)*hairB);var prior=new[]{p0,p1};float n=SWorstAngle(of,xbest!,prior,f=>f.Neutral),s=SWorstAngle(of,xbest!,prior,f=>f.SeatZero),u=SWorstAngle(of,xbest!,prior,f=>f.SeatActive),p=SWorstAngle(of,xbest!,prior,f=>f.Prone);bool safe=prior.All(a=>a.Offset.Length()<=.635f)&&Enumerable.Range(0,fs.Length).All(i=>Enumerable.Range(0,3).All(sc=>(ST(prior,fs[i].Fm,sc)-xbest![sc,i]).Length()>.045f));if(safe&&n<=8&&s<=10&&u<=15&&p<=12){orient=prior;mult=3.375f;orientationMode="source-guarded-dimensionless-prior";}}
        if(orient is null)foreach(float m in new[]{2.17f,3.375f}){float virtualLen=hairB*m;if(virtualLen is <.12f or >.42f)continue;var dest=new Vector3[3,fs.Length];for(int sc=0;sc<3;sc++)for(int i=0;i<fs.Length;i++)dest[sc,i]=xbest![sc,i]+virtualLen*fs[i].Axis;var opts=SLinear(of,xbest!,dest,virtualLen,names,10,.055f).ToList(); if(names.Contains("j_kami_a")&&names.Contains("j_sebo_a")){var a0=new Vector3(7.53f,1.28f,-.21f)*hairB;var a1=new Vector3(-6.07f,-4.30f,.93f)*hairB;if(a0.Length()<.64f&&a1.Length()<.64f)opts.Add(new(new[]{new A("j_kami_a",.75f,a0),new A("j_sebo_a",.25f,a1)},0));}
            foreach(var seed in opts){var a=SRefine(of,seed.Anchors,xbest!,dest,virtualLen,true,1.4f);if(a.Any(z=>!Finite(z.Offset)||z.Offset.Length()>.635f))continue;float n=SWorstAngle(fs,xbest!,a,f=>f.Neutral),s=SWorstAngle(fs,xbest!,a,f=>f.SeatZero),u=SWorstAngle(fs,xbest!,a,f=>f.SeatActive),p=SWorstAngle(fs,xbest!,a,f=>f.Prone);float co=n+s+.4f*u+.75f*p+SWeightedRms(of,a,xbest!,dest,virtualLen)/virtualLen*180f/MathF.PI;if(co<bestOrient-.002f){bestOrient=co;orient=a;mult=m;}}
        }
        Check(orient is not null&&mult>0,"No bounded independent orientation ray.");float minR=999,minO=999,maxCone=0,maxMove=0,maxAngle=0;for(int sc=0;sc<3;sc++)for(int i=0;i<fs.Length;i++){var d=ST(carrier!,fs[i].Fm,sc)-g;var q=ST(orient!,fs[i].Fm,sc)-xbest![sc,i];minR=Math.Min(minR,d.Length());minO=Math.Min(minO,q.Length());maxCone=Math.Max(maxCone,SAxis(d,r.HairAP-g));maxMove=Math.Max(maxMove,Vector3.Distance(xbest[sc,i],fs[i].NativeP));maxAngle=Math.Max(maxAngle,SAxis(q,fs[i].Axis));}
        var metrics=new List<SplitMetric>();void Add(string name,Func<SF,bool> test){var ids=Enumerable.Range(0,fs.Length).Where(i=>!fs[i].Train&&test(fs[i])).ToArray();if(ids.Length==0)return;float nr=SRms(ids.Select(i=>Vector3.Distance(xbest![0,i],fs[i].Goal))),na=SRms(ids.Select(i=>SAxis(ST(orient!,fs[i].Fm,0)-xbest![0,i],fs[i].Axis)));metrics.Add(new(name,ids.Length,ids.Average(i=>Vector3.Distance(fs[i].Goal,fs[i].NativeP))*100,ids.Average(i=>Vector3.Distance(xbest![0,i],fs[i].NativeP))*100,nr*100,SWorstPos(fs,xbest!,test)*100,na,SWorstAngle(fs,xbest!,orient!,test)));}
        foreach(var lab in fs.Select(f=>f.Fm.Label).Distinct())Add(lab,f=>f.Fm.Label==lab);Add("Neutral guard",f=>f.Neutral);Add("Seated near-horizontal zero guard",f=>f.SeatZero);Add("Seated active look-up guard",f=>f.SeatActive);
        bool bounded=minR>.045f&&minO>.045f&&maxCone<100&&maxMove<Math.Min(.37f,Math.Max(.06f,all.Max(f=>f.Lift)*1.5f+.02f))&&maxAngle<75;bool behavior=bounded&&SWorstPos(fs,xbest!,f=>f.Neutral)<=.018f&&SWorstPos(fs,xbest!,f=>f.SeatZero)<=.018f&&SWorstPos(fs,xbest!,f=>f.SeatActive)<=.035f&&SWorstPos(fs,xbest!,f=>f.Prone)<=.035f;
        string warning="Experimental independent virtual carrier/orientation rays; native same-frame positional inheritance and root0 postalignment unverified. Fits generated source only, not measured animation. Held source neutral, near-horizontal seated, active seated and prone guards are reported separately. Broad pose mismatch may remain; do not install/share automatically.";var native=carrier!.Select(a=>new NativeHairExport.Anchor(a.Name,V(a.Offset),1,a.Weight*.04f)).Concat(orient!.Select(a=>new NativeHairExport.Anchor(a.Name,V(a.Offset),2,a.Weight*.04f))).ToArray();var plan=basePlan with{Anchors=native,CaptureHash=cap.Hash,CandidatePassed=false,ExperimentalPreviewEligible=bounded,PreviewWarning=warning};return new(plan,mult,new(bounded,behavior,fs.Count(x=>x.Train),fs.Count(x=>!x.Train),len*100,mult,orientationMode,minR*100,minO*100,maxCone,native.Max(a=>new Vector3(a.Offset[0],a.Offset[1],a.Offset[2]).Length())*100,metrics.ToArray(),warning));
    }
}
