using System;
using System.Collections.Generic;
using System.Numerics;

namespace JTweaks.Hair;

/// <summary>Bounded, stateless corrective targets, using the current animation pose in model space.
/// No framework or native dependencies. The caller must pass the unmodified animation baseline,
/// not a previous correction, and apply results only to the same validated hair skeleton.</summary>
public static class HairPoseSolver
{
    public readonly record struct PoseFrame(Vector3 Position, Quaternion Rotation)
    {
        public Vector3 Scale { get; init; } = Vector3.One;
    }
    public sealed record Anchor(string Bone, Vector3 Offset);
    public sealed record Chain(string[] NamedBones, Anchor?[] Anchors);
    public sealed record Settings(float Strength=.55f, float Clearance=.115f, float MaxRootTranslation=.06f,
        float MaxChildTranslation=.16f, float MaxRotationDegrees=35f, bool TranslateRoot=true,
        bool Rotate=true, bool FollowAnchors=true, bool BackHug=false, float DrapeClearance=.105f, float DrapeStrength=.85f, float ExtraUpperClearance=0f, float SmoothingSeconds=.16f, float IdleDeadband=.008f);
    public sealed record HairALiftSettings(float Amount=.20f,bool Auto=true,bool BodyRelative=true,bool Combine=false,float ChainStrength=.60f,float ChainMove=.08f,float ChainRotation=75f,bool RedOnly=true,bool ReverseRed=false,bool SuppressProne=true);
    // Live tuning changes only numeric settings. Preserve the binding-dependent mode flags.
    static float TuningValue(float value,float previous,float min,float max)
        =>float.IsFinite(value)?Math.Clamp(value,min,max):previous;
    public static Settings Retune(Settings current,Settings requested)=>current with{
        Strength=TuningValue(requested.Strength,current.Strength,.1f,1f),
        Clearance=TuningValue(requested.Clearance,current.Clearance,.035f,.20f),
        MaxRootTranslation=TuningValue(requested.MaxRootTranslation,current.MaxRootTranslation,0,.25f),
        MaxChildTranslation=TuningValue(requested.MaxChildTranslation,current.MaxChildTranslation,.02f,current.BackHug?.40f:.24f),
        MaxRotationDegrees=TuningValue(requested.MaxRotationDegrees,current.MaxRotationDegrees,0,current.BackHug?100f:60f),
        DrapeClearance=TuningValue(requested.DrapeClearance,current.DrapeClearance,.035f,.20f),
        DrapeStrength=TuningValue(requested.DrapeStrength,current.DrapeStrength,0,1f),
        ExtraUpperClearance=TuningValue(requested.ExtraUpperClearance,current.ExtraUpperClearance,0,.20f),
        SmoothingSeconds=TuningValue(requested.SmoothingSeconds,current.SmoothingSeconds,0,.50f),
        IdleDeadband=TuningValue(requested.IdleDeadband,current.IdleDeadband,0,.025f)};
    public static HairALiftSettings Retune(HairALiftSettings current,HairALiftSettings requested)=>current with{
        Amount=TuningValue(requested.Amount,current.Amount,0,.45f),
        ChainStrength=TuningValue(requested.ChainStrength,current.ChainStrength,.1f,1f),
        ChainMove=TuningValue(requested.ChainMove,current.ChainMove,0,.20f),
        ChainRotation=TuningValue(requested.ChainRotation,current.ChainRotation,0,100f)};
    public readonly record struct WeightedPoint(Vector3 Position,float LiftWeight);
    // Only the canonical hair parent and hair-named descendants may be propagated. No head/body ancestors.
    public static int[] HairADescendants(string[] names,int[] parents,int root)
    {
        if(names.Length!=parents.Length||root<0||root>=names.Length||names[root]!="j_kami_a")return [];
        return HairOnlyDescendants(names,parents,root);
    }
    public static int[] HairOnlyDescendants(string[] names,int[] parents,int root)
    {
        if(names.Length!=parents.Length||root<0||root>=names.Length||!HairName(names[root]))return [];
        var result=new List<int>{root};
        for(int i=0;i<names.Length;i++){
            if(i==root)continue;
            int p=i,depth=0;
            while(p>=0&&p!=root){if(p>=names.Length||++depth>names.Length)return [];p=parents[p];}
            if(p!=root)continue;
            if(!HairName(names[i]))return [];
            result.Add(i);if(result.Count>64)return [];
        }
        return result.ToArray();
    }
    public readonly record struct Correction(string Name, Vector3 Position, Quaternion Rotation);
    private readonly record struct Segment(Vector3 A, Vector3 B, float Radius);
    private readonly record struct Body(Vector3 Up, Vector3 Back, Vector3 Lateral, Segment[] Segments, Segment[] UpperSegments, float UpperStart, float UpperRamp);

    private static bool Finite(float x)=>float.IsFinite(x);
    private static bool Finite(Vector3 v)=>Finite(v.X)&&Finite(v.Y)&&Finite(v.Z)&&v.LengthSquared()<10000f;
    private static bool RotationValid(Quaternion q)=>Finite(q.LengthSquared())&&q.LengthSquared() is >.9f and <1.1f;
    public static bool SupportedScale(Vector3 s)=>Finite(s)&&s.X is >=.25f and <=4f&&s.Y is >=.25f and <=4f&&s.Z is >=.25f and <=4f;
    private static bool FrameValid(PoseFrame f)=>Finite(f.Position)&&RotationValid(f.Rotation)&&SupportedScale(f.Scale);
    private static float RadiusFactor(PoseFrame f)=>Math.Clamp(MathF.Max(f.Scale.X,MathF.Max(f.Scale.Y,f.Scale.Z)),.6f,1.8f);
    private static bool Get(IReadOnlyDictionary<string,PoseFrame> frames,string name,out PoseFrame f)
        =>frames.TryGetValue(name,out f)&&FrameValid(f);
    private static bool Normalize(Vector3 v,out Vector3 n){n=default;float l=v.LengthSquared();if(!Finite(l)||l<1e-8f)return false;n=v/MathF.Sqrt(l);return Finite(n);}
    private static Vector3 Reject(Vector3 v,Vector3 unit)=>v-unit*Vector3.Dot(v,unit);
    private static Vector3 Closest(Vector3 point,Vector3 a,Vector3 b){Vector3 d=b-a;float l=d.LengthSquared();return l<1e-8f?a:a+d*Math.Clamp(Vector3.Dot(point-a,d)/l,0,1);}
    private static bool IsSpine(string s)=>s is "j_sebo_a" or "j_sebo_b" or "j_sebo_c";
    // Never return edits for the torso/head even if a malformed chain contains such a name.
    // The adapter additionally verifies membership of the exact native model/physics rig.
    private static bool HairName(string s)=>!string.IsNullOrEmpty(s)&&s.Length<=64&&
        (s.StartsWith("j_ex_h",StringComparison.Ordinal)||s.StartsWith("j_kami_",StringComparison.Ordinal)||
         s.StartsWith("hair_",StringComparison.OrdinalIgnoreCase)||s.StartsWith("xk_hair",StringComparison.OrdinalIgnoreCase));
    private static Vector3 Limit(Vector3 d,float max){float l=d.LengthSquared();if(!Finite(l)||max<=0)return Vector3.Zero;return l>max*max?d*(max/MathF.Sqrt(l)):d;}

    private static bool TryBody(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,float radius,out Body body,float extraUpper=0f)
    {
        body=default;
        if(!Get(frames,"j_sebo_b",out var lower)||!Get(frames,"j_sebo_c",out var upper)||!Normalize(upper.Position-lower.Position,out var up))return false;
        if(Vector3.Distance(lower.Position,upper.Position) is <.025f or >.8f)return false;
        Vector3 lateral=default,back=default;bool hasLateral=Get(frames,"j_sako_l",out var left)&&Get(frames,"j_sako_r",out var right)&&Normalize(Reject(right.Position-left.Position,up),out lateral);
        // Chest midpoint is well in front of the upper spine; this establishes the sign of the
        // posterior vector from the actual pose, not a world-space axis. Thus it works prone.
        Vector3 frontSum=default;int breastCount=0;
        foreach(string name in new[]{"j_mune_l","j_mune_r"})if(Get(frames,name,out var breast)){
            frontSum+=Reject(breast.Position-Closest(breast.Position,lower.Position,upper.Position),up);breastCount++;
        }
        if(breastCount==1&&hasLateral)frontSum=Reject(frontSum,lateral);
        Vector3 front=default;bool hasFront=breastCount>0&&frontSum.LengthSquared()>.000225f&&Normalize(frontSum,out front);
        if(hasLateral&&Normalize(Vector3.Cross(lateral,up),out back)){
            if(hasFront){float sign=Vector3.Dot(front,back);if(MathF.Abs(sign)<.35f)return false;if(sign>0)back=-back;}
            else {
                // For rigs lacking chest bones use the original body-relative back springs to
                // disambiguate the direction. Refuse ambiguous/no geometric evidence.
                float score=0;int count=0;
                foreach(var c in chains)if(c?.Anchors is { Length: >0 and <=32 })foreach(var a in c.Anchors)
                    if(a is not null&&IsSpine(a.Bone)&&Finite(a.Offset)&&Get(frames,a.Bone,out var anchor)){
                        Vector3 target=anchor.Position+Vector3.Transform(a.Offset*anchor.Scale,Quaternion.Normalize(anchor.Rotation));
                        float depth=Vector3.Dot(target-Closest(target,lower.Position,upper.Position),back);
                        if(MathF.Abs(depth)>.025f){score+=Math.Clamp(depth,-.3f,.3f);count++;}
                    }
                if(count==0||MathF.Abs(score/count)<.025f)return false;if(score<0)back=-back;
            }
        }else if(hasFront&&Normalize(Reject(-front,up),out back)&&Normalize(Vector3.Cross(up,back),out lateral)){}
        else return false;
        var seg=new List<Segment>(3);
        if(Get(frames,"j_sebo_a",out var waist)&&Vector3.Distance(waist.Position,lower.Position) is >.025f and <.8f)seg.Add(new(waist.Position,lower.Position,radius*.85f*Math.Max(RadiusFactor(waist),RadiusFactor(lower))));
        float upperRadius=radius*Math.Max(RadiusFactor(lower),RadiusFactor(upper));
        seg.Add(new(lower.Position,upper.Position,upperRadius));
        var upperOnly=new List<Segment>(2);
        var upperStart=Vector3.Lerp(lower.Position,upper.Position,.55f);
        if(extraUpper>0)upperOnly.Add(new(upperStart,upper.Position,upperRadius+extraUpper));
        if(Get(frames,"j_kubi",out var neck)&&Vector3.Distance(neck.Position,upper.Position) is >.02f and <.45f){
            float neckRadius=Math.Clamp(radius*.55f,.035f,.09f)*Math.Max(RadiusFactor(upper),RadiusFactor(neck));
            seg.Add(new(upper.Position,neck.Position,neckRadius));
            if(extraUpper>0)upperOnly.Add(new(upper.Position,neck.Position,neckRadius+extraUpper));
        }
        body=new(up,back,lateral,seg.ToArray(),upperOnly.ToArray(),Vector3.Dot(upperStart,up),Math.Clamp(Vector3.Distance(lower.Position,upper.Position)*.25f,.025f,.09f));return true;
    }

    // Correct only the vertebral/neck capsule neighborhood, including its rounded ends.
    // The direction is always the posterior side of the current torso, not whichever side is closest.
    // This stops the solver from pushing a rear chain around the shoulders into the front.
    private static Vector3 Push(Body body,Vector3 point)
    {
        Vector3 normal=PushSegments(body,point,body.Segments);
        if(body.UpperSegments.Length==0)return normal;
        // Fade the added shoulder/neck shell in above the mid-spine, so lower hair may still hug the back.
        float t=Math.Clamp((Vector3.Dot(point,body.Up)-body.UpperStart)/body.UpperRamp,0,1);
        if(t<=0)return normal;
        Vector3 extra=PushSegments(body,point,body.UpperSegments);
        return extra.LengthSquared()>normal.LengthSquared()?Vector3.Lerp(normal,extra,t*t*(3-2*t)):normal;
    }
    private static Vector3 PushSegments(Body body,Vector3 point,Segment[] segments)
    {
        float worst=0;Vector3 answer=default;
        foreach(var s in segments){
            if(!Normalize(s.B-s.A,out var axis)||!Normalize(Reject(body.Back,axis),out var posterior))continue;
            if(Vector3.Dot(posterior,body.Back)<.5f)continue;
            Vector3 radial=point-Closest(point,s.A,s.B);
            float depth=Vector3.Dot(radial,posterior);
            if(depth>=s.Radius||depth< -s.Radius*2.75f)continue;
            float transverse=Math.Max(0,radial.LengthSquared()-depth*depth);
            if(transverse>=s.Radius*s.Radius)continue;
            float need=MathF.Sqrt(Math.Max(0,s.Radius*s.Radius-transverse))-depth;
            if(Finite(need)&&need>worst){worst=need;answer=posterior*need;}
        }
        return answer;
    }
    private static Vector3 ClearancePush(Body body,Vector3 center,Quaternion rotation,Vector3 scale,Vector3[]? samples)
    {
        Vector3 push=Push(body,center);float worst=push.LengthSquared();
        if(samples is null)return push;
        // Hard bound hot-path work and input; an optional conservative vertex envelope catches
        // cases where the bone center is clear but the wide skinned hair card is buried.
        int count=Math.Min(samples.Length,64);Quaternion q=Quaternion.Normalize(rotation);
        for(int i=0;i<count;i++){
            Vector3 sample=samples[i];if(!Finite(sample)||sample.LengthSquared()>1f)continue;
            Vector3 candidate=Push(body,center+Vector3.Transform(sample*scale,q));float l=candidate.LengthSquared();
            if(l>worst){worst=l;push=candidate;}
        }
        return push;
    }
    // Lower hair aims along the *posed* spine instead of only escaping penetration.
    // Use the nearest longitudinal segment, retaining a bounded lateral lane for each chain.
    private static bool BackSurface(Body body,Vector3 desired,Vector3 parent,float span,out Vector3 surface)
    {
        surface=default;
        if(span is <.008f or >.8f)return false;
        float parentHeight=Vector3.Dot(parent,body.Up);
        float wantedHeight=Vector3.Dot(desired,body.Up);
        // Force a downward progression even if the native chain is sideways or folded upward.
        float height=Math.Clamp(wantedHeight,parentHeight-span*1.12f,parentHeight-span*.70f);
        float best=float.PositiveInfinity;
        Segment selected=default;float selectedT=0;
        foreach(var s in body.Segments){
            float low=Vector3.Dot(s.A,body.Up),high=Vector3.Dot(s.B,body.Up),range=high-low;
            if(range<.015f)continue;
            float t=(height-low)/range;
            float error=MathF.Abs(height-Math.Clamp(height,low,high));
            if(error<best){best=error;selected=s;selectedT=t;}
        }
        if(best>.28f||!Normalize(selected.B-selected.A,out var axis)||!Normalize(Reject(body.Back,axis),out var posterior)||!Normalize(Vector3.Cross(axis,posterior),out var side))return false;
        // Extend the terminal lower-back direction for long hair, never invent a distant body target.
        Vector3 center=Vector3.Lerp(selected.A,selected.B,Math.Clamp(selectedT,0,1));
        center+=axis*Math.Clamp((selectedT-Math.Clamp(selectedT,0,1))*Vector3.Distance(selected.A,selected.B),-.25f,.10f);
        float lateral=Math.Clamp(Vector3.Dot(desired-center,side),-selected.Radius*.8f,selected.Radius*.8f);
        float depth=MathF.Sqrt(Math.Max(0,selected.Radius*selected.Radius-lateral*lateral));
        surface=center+side*lateral+posterior*(depth+.005f);
        return Finite(surface);
    }
    private static Quaternion CorrectRotation(Quaternion original,Vector3 from,Vector3 to,float maxAngle,Vector3 preferredAxis=default)
    {
        if(maxAngle<=0||!Normalize(from,out var f)||!Normalize(to,out var t))return original;
        float dot=Math.Clamp(Vector3.Dot(f,t),-1f,1f);float angle=MathF.Acos(dot);
        if(angle<.0001f)return original;
        Vector3 axis=Vector3.Cross(f,t);
        // For a 180 degree reversal, only the lower-chain drape mode supplies a verified torso-relative axis.
        if(!Normalize(axis,out axis)&&!Normalize(Reject(preferredAxis,f),out axis))return original;
        var result=Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis,Math.Min(angle,maxAngle))*original);
        return RotationValid(result)?result:original;
    }

    private static Vector3 DownBackTangent(Body body,Vector3 point)
    {
        float height=Vector3.Dot(point,body.Up),best=float.PositiveInfinity;Vector3 direction=-body.Up;
        foreach(var s in body.Segments){
            float low=Vector3.Dot(s.A,body.Up),high=Vector3.Dot(s.B,body.Up);
            if(high-low<.015f||!Normalize(s.A-s.B,out var down))continue;
            float error=MathF.Abs(height-Math.Clamp(height,low,high));
            if(error<best){best=error;direction=down;}
        }
        return direction;
    }
    private static Quaternion AimRotation(PoseFrame[] current,Vector3[] target,int i,Settings settings,Body body)
    {
        var q=current[i].Rotation;if(!settings.Rotate)return q;
        int last=current.Length-1,prev=i==last?i-1:i,next=i==last?i:i+1;
        Vector3 from=current[next].Position-current[prev].Position,to=target[next]-target[prev];
        if(settings.BackHug&&i>0&&Normalize(to,out var segment)){
            // The tip must follow the actual back slope, even if the limited target positions still lag behind.
            float alignment=settings.DrapeStrength*(i==last?.85f:.55f);
            var tangent=DownBackTangent(body,target[i]);
            to=Vector3.Lerp(segment,tangent,alignment);
        }
        float angle=(i==0?Math.Min(settings.MaxRotationDegrees,60f)*.65f:settings.MaxRotationDegrees)*MathF.PI/180f*settings.Strength;
        return CorrectRotation(q,from,to,angle,settings.BackHug&&i>0?body.Lateral:Vector3.Zero);
    }

    // Search ascending displacements against the same posed-body capsules. The first clear
    // candidate wins; if the cap cannot clear it, prefer the least-overlapping candidate.
    // This is a conservative envelope approximation, not a triangle intersection test.
    public static Vector3? HairALift(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,
        Settings collision,HairALiftSettings lift,IReadOnlyDictionary<string,Vector3[]>? envelopes)
    {
        if(!Finite(lift.Amount)||lift.Amount is <0 or >.45f)return null;
        if(!lift.Auto&&!lift.BodyRelative)return Vector3.UnitY*lift.Amount;
        if(!TryBody(frames,chains,collision.Clearance,out var body,collision.ExtraUpperClearance))return null;
        Vector3 direction=lift.BodyRelative?body.Back:Vector3.UnitY;
        if(!lift.Auto)return direction*lift.Amount;
        if(envelopes is null)return null;
        var points=new List<WeightedPoint>();
        foreach(var (name,offsets) in envelopes){
            if(!Get(frames,name,out var pose))continue;
            for(int i=0;i<Math.Min(offsets.Length,64)&&points.Count<384;i++){
                var p=offsets[i];if(Finite(p)&&p.LengthSquared()<=1f)points.Add(new(pose.Position+Vector3.Transform(p*pose.Scale,Quaternion.Normalize(pose.Rotation)),1f));
            }
        }
        return SearchHairALift(body,lift,points);
    }
    public static Vector3? HairALiftWeighted(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,Settings collision,HairALiftSettings lift,IReadOnlyList<WeightedPoint> points)
    {
        if(!Finite(lift.Amount)||lift.Amount is <0 or >.45f)return null;
        if(!lift.Auto&&!lift.BodyRelative)return Vector3.UnitY*lift.Amount;
        if(!TryBody(frames,chains,collision.Clearance,out var body,collision.ExtraUpperClearance))return null;
        if(!lift.Auto)return (lift.BodyRelative?body.Back:Vector3.UnitY)*lift.Amount;
        return SearchHairALift(body,lift,points);
    }
    // Evaluate the same approximate clearance objective for the previously applied offset.
    // This lets the motion filter avoid changing direction for nearly equivalent solutions.
    public static float? HairALiftResidual(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,
        Settings collision,IReadOnlyList<WeightedPoint> points,Vector3 translation)
    {
        if(!Finite(translation)||translation.LengthSquared()>.451f*.451f||
            !TryBody(frames,chains,collision.Clearance,out var body,collision.ExtraUpperClearance))return null;
        float worst=0;int count=0;
        foreach(var p in points){
            if(!Finite(p.Position)||!Finite(p.LiftWeight)||p.LiftWeight is <.05f or >1f)continue;
            worst=Math.Max(worst,Push(body,p.Position+translation*p.LiftWeight).Length());
            if(++count==384)break;
        }
        return count>=3&&Finite(worst)?worst:null;
    }

    private static Vector3? SearchHairALift(Body body,HairALiftSettings lift,IReadOnlyList<WeightedPoint> points)
    {
        Vector3 direction=lift.BodyRelative?body.Back:Vector3.UnitY;
        var usable=points.Where(p=>Finite(p.Position)&&Finite(p.LiftWeight)&&p.LiftWeight is >=.05f and <=1f).Take(384).ToArray();
        if(usable.Length<3)return null;
        float Score(Vector3 translation){float worst=0;foreach(var p in usable)worst=Math.Max(worst,Push(body,p.Position+translation*p.LiftWeight).Length());return worst;}
        Vector3 best=Vector3.Zero;float bestScore=Score(best);if(bestScore<.003f)return best;
        if(Vector3.Dot(direction,body.Back)<.15f)return best;
        // A body-relative solve may move a little upward or sideways as well as outward.
        // Search in ascending displacement, favoring a direct posterior move on ties.
        var directions=new List<Vector3>{direction};
        if(lift.BodyRelative){
            foreach(var d in new[]{body.Back+.55f*body.Up,body.Back+.65f*body.Lateral,body.Back-.65f*body.Lateral,body.Back+.45f*body.Up+.45f*body.Lateral,body.Back+.45f*body.Up-.45f*body.Lateral})
                if(Normalize(d,out var candidate))directions.Add(candidate);
        }
        int steps=Math.Clamp((int)MathF.Ceiling(lift.Amount/.015f),1,30);
        for(int i=1;i<=steps;i++){
            float amount=lift.Amount*i/steps;
            foreach(var dir in directions){
                Vector3 candidate=dir*amount;float score=Score(candidate);
                if(score<.003f)return candidate;
                if(score<bestScore-.001f){best=candidate;bestScore=score;}
            }
        }
        return best;
    }

    // Cancel part of the head's twist about the posed torso's vertical axis. This is measured
    // against neutral reference orientations, not a hard-coded pose or hairstyle identifier.
    public static Quaternion CounterHeadTwist(PoseFrame head,PoseFrame headRest,PoseFrame torso,PoseFrame torsoRest,Vector3 up,float strength,float maxDegrees)
    {
        if(!FrameValid(head)||!FrameValid(headRest)||!FrameValid(torso)||!FrameValid(torsoRest)||!Normalize(up,out up)||!Finite(strength)||!Finite(maxDegrees)||strength<0||strength>1||maxDegrees<0||maxDegrees>100)return Quaternion.Identity;
        var hd=Quaternion.Normalize(head.Rotation*Quaternion.Conjugate(Quaternion.Normalize(headRest.Rotation)));
        var td=Quaternion.Normalize(torso.Rotation*Quaternion.Conjugate(Quaternion.Normalize(torsoRest.Rotation)));
        var relative=Quaternion.Normalize(hd*Quaternion.Conjugate(td));
        if(relative.W<0)relative=new(-relative.X,-relative.Y,-relative.Z,-relative.W);
        var v=new Vector3(relative.X,relative.Y,relative.Z);float along=Vector3.Dot(v,up);
        float signed=2*MathF.Atan2(along,relative.W);float angle=Math.Clamp(-signed*strength,-maxDegrees*MathF.PI/180,maxDegrees*MathF.PI/180);
        return Finite(angle)?Quaternion.CreateFromAxisAngle(up,angle):Quaternion.Identity;
    }

    public static float UprightChainFactor(Vector3 torsoUp)
    {
        if(!Normalize(torsoUp,out var up))return 0;
        float t=Math.Clamp((MathF.Abs(Vector3.Dot(up,Vector3.UnitY))-.45f)/.35f,0,1);
        return t*t*(3-2*t);
    }
    // Match the posing tool's local red/X rotation. Head yaw is measured against the actual
    // torso, not against world heading. A rightward turn gives negative local X, left positive.
    public static float? RedAxisHeadTurn(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,
        PoseFrame headRest,PoseFrame torsoRest,float strength,float maxDegrees,bool reverse=false,bool suppressProne=true)
    {
        if(!Get(frames,"j_kao",out var head)||!Get(frames,"j_sebo_c",out var torso)||!FrameValid(headRest)||!FrameValid(torsoRest)||!TryBody(frames,chains,.115f,out var body)||
           !Finite(strength)||strength is <0 or >1||!Finite(maxDegrees)||maxDegrees is <0 or >100)return null;
        var hd=Quaternion.Normalize(head.Rotation*Quaternion.Conjugate(Quaternion.Normalize(headRest.Rotation)));
        var td=Quaternion.Normalize(torso.Rotation*Quaternion.Conjugate(Quaternion.Normalize(torsoRest.Rotation)));
        Quaternion relative=Quaternion.Normalize(hd*Quaternion.Conjugate(td));
        Vector3 front=-body.Back,turned=Reject(Vector3.Transform(front,relative),body.Up);
        if(!Normalize(turned,out turned)||MathF.Abs(Vector3.Dot(turned,front))<.00001f&&MathF.Abs(Vector3.Dot(turned,body.Lateral))<.00001f)return 0;
        float yaw=MathF.Atan2(Vector3.Dot(turned,body.Lateral),Vector3.Dot(turned,front));
        float angle=-yaw*180f/MathF.PI*strength*(reverse?-1:1);
        return Math.Clamp(angle,-maxDegrees,maxDegrees)*(suppressProne?UprightChainFactor(body.Up):1f);
    }
    public static Quaternion ApplyRedAxis(Quaternion baseline,float degrees)
        =>RotationValid(baseline)&&Finite(degrees)&&MathF.Abs(degrees)<=100f?Quaternion.Normalize(baseline*Quaternion.CreateFromAxisAngle(Vector3.UnitX,degrees*MathF.PI/180f)):baseline;

    public static Correction[] Solve(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,
        Settings settings,IReadOnlyDictionary<string,Vector3[]>? envelopes=null)
    {
        if(frames is null||chains is null||settings is null||frames.Count>8192||chains.Count>16||
            !Finite(settings.Strength)||settings.Strength is <0 or >1||!Finite(settings.Clearance)||settings.Clearance is <.035f or >.25f||
            !Finite(settings.MaxRootTranslation)||settings.MaxRootTranslation is <0 or >.25f||
            !Finite(settings.MaxChildTranslation)||settings.MaxChildTranslation<0||settings.MaxChildTranslation>(settings.BackHug?.40f:.25f)||
            !Finite(settings.ExtraUpperClearance)||settings.ExtraUpperClearance is <0 or >.20f||
            !Finite(settings.DrapeClearance)||settings.DrapeClearance is <.035f or >.20f||!Finite(settings.DrapeStrength)||settings.DrapeStrength is <0 or >1||
            !Finite(settings.MaxRotationDegrees)||settings.MaxRotationDegrees<0||settings.MaxRotationDegrees>(settings.BackHug?100f:60f)||settings.Strength==0||
            !TryBody(frames,chains,settings.Clearance,out var body,settings.ExtraUpperClearance))return [];
        Body drapeBody=body;
        if(settings.BackHug){
            if(!TryBody(frames,chains,settings.DrapeClearance,out drapeBody))return [];
            // Lower drape uses its own radius but still respects the dedicated shoulder/neck shell.
            drapeBody=drapeBody with{UpperSegments=body.UpperSegments,UpperStart=body.UpperStart,UpperRamp=body.UpperRamp};
        }
        var results=new List<Correction>();var used=new HashSet<string>(StringComparer.Ordinal);
        foreach(var c in chains){
            if(c is null||c.NamedBones is null||c.Anchors is null||c.NamedBones.Length is <2 or >32||c.Anchors.Length!=c.NamedBones.Length)continue;
            int n=c.NamedBones.Length;var current=new PoseFrame[n];var seen=new HashSet<string>(StringComparer.Ordinal);bool valid=true;
            for(int i=0;i<n;i++)if(!HairName(c.NamedBones[i])||!seen.Add(c.NamedBones[i])||used.Contains(c.NamedBones[i])||!Get(frames,c.NamedBones[i],out current[i])){valid=false;break;}
            if(!valid)continue;
            var target=new Vector3[n];var rawDelta=new Vector3[n];var initialPenetration=new Vector3[n];
            for(int i=0;i<n;i++){
                var original=current[i];Vector3 desired=original.Position;
                if(i>0&&settings.FollowAnchors&&c.Anchors[i] is { } a&&IsSpine(a.Bone)&&Finite(a.Offset)&&a.Offset.LengthSquared()<1f&&Get(frames,a.Bone,out var anchor)){
                    Vector3 intended=anchor.Position+Vector3.Transform(a.Offset*anchor.Scale,Quaternion.Normalize(anchor.Rotation));
                    if(Finite(intended)&&Vector3.DistanceSquared(original.Position,intended)<2.25f)desired=Vector3.Lerp(desired,intended,settings.Strength);
                }
                var samples=envelopes is not null&&envelopes.TryGetValue(c.NamedBones[i],out var offset)?offset:null;
                initialPenetration[i]=ClearancePush(body,original.Position,original.Rotation,original.Scale,samples);
                desired+=ClearancePush(body,desired,original.Rotation,original.Scale,samples)*settings.Strength;
                rawDelta[i]=desired-original.Position;
            }
            // Fixed roots in the animation can bury the neighboring hair geometry. Derive a
            // small additional posterior-only root lift from its child's correction, never a
            // world-space shove or sideways drift. User can disable root translation entirely.
            if(settings.TranslateRoot){
                // Only a genuinely penetrating neighbor can request a root lift. A normal
                // anchor-driven sway of an already-clear child must not move the scalp root.
                float needed=Math.Max(0,Vector3.Dot(initialPenetration[1],body.Back))*settings.Strength;
                float childLift=Math.Min(needed,Math.Max(0,Vector3.Dot(rawDelta[1],body.Back)));
                float rootLift=Math.Max(0,Vector3.Dot(rawDelta[0],body.Back));
                rawDelta[0]+=body.Back*Math.Max(0,childLift*.4f-rootLift);
            }
            else rawDelta[0]=Vector3.Zero;
            for(int i=0;i<n;i++){
                float max=i==0?settings.MaxRootTranslation:settings.MaxChildTranslation;
                target[i]=current[i].Position+Limit(rawDelta[i],max);
                if(i>0&&settings.BackHug){
                    var original=current[i];float span=Vector3.Distance(current[i-1].Position,original.Position);
                    // Project the unbounded anchor/escape target to a near-surface lane and down the back.
                    if(BackSurface(drapeBody,original.Position+rawDelta[i],target[i-1],span,out var surface)){
                        var samples=envelopes is not null&&envelopes.TryGetValue(c.NamedBones[i],out var offset)?offset:null;
                        surface+=ClearancePush(drapeBody,surface,original.Rotation,original.Scale,samples);
                        var hug=Vector3.Lerp(target[i],surface,settings.DrapeStrength*settings.Strength);
                        target[i]=original.Position+Limit(hug-original.Position,max);
                    }
                }
                // Preserve a reasonable span between bones, but allow translation (rather than
                // fixed-length rotation alone). Clamp only if the corrected segment would stretch
                // excessively; the maximum displacement still overrides that correction.
                if(i>0){float originalLength=Vector3.Distance(current[i-1].Position,current[i].Position);Vector3 segment=target[i]-target[i-1];float length=segment.Length();
                    if(originalLength>.008f&&Finite(length)&&Normalize(segment,out var direction)){
                        float min=Math.Max(.004f,originalLength*(settings.BackHug?.50f:.65f)),maxLength=originalLength*(settings.BackHug?1.65f:1.35f)+.015f;
                        if(length<min||length>maxLength){var limited=target[i-1]+direction*Math.Clamp(length,min,maxLength);target[i]=current[i].Position+Limit(limited-current[i].Position,max);}
                    }
                }
            }
            for(int i=0;i<n;i++){
                Quaternion rotation=AimRotation(current,target,i,settings,drapeBody);
                if(!Finite(target[i])||!RotationValid(rotation)){valid=false;break;}
            }
            if(!valid)continue;
            for(int i=0;i<n;i++){
                Quaternion q=AimRotation(current,target,i,settings,drapeBody);
                used.Add(c.NamedBones[i]);results.Add(new(c.NamedBones[i],target[i],q));
            }
        }
        return results.ToArray();
    }
}
