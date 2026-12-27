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
        bool Rotate=true, bool FollowAnchors=true);
    public readonly record struct Correction(string Name, Vector3 Position, Quaternion Rotation);
    private readonly record struct Segment(Vector3 A, Vector3 B, float Radius);
    private readonly record struct Body(Vector3 Up, Vector3 Back, Vector3 Lateral, Segment[] Segments);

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

    private static bool TryBody(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,float radius,out Body body)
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
        seg.Add(new(lower.Position,upper.Position,radius*Math.Max(RadiusFactor(lower),RadiusFactor(upper))));
        if(Get(frames,"j_kubi",out var neck)&&Vector3.Distance(neck.Position,upper.Position) is >.02f and <.45f)seg.Add(new(upper.Position,neck.Position,Math.Clamp(radius*.55f,.035f,.09f)*Math.Max(RadiusFactor(upper),RadiusFactor(neck))));
        body=new(up,back,lateral,seg.ToArray());return true;
    }

    // Correct only the vertebral/neck capsule neighborhood, including its rounded ends.
    // The direction is always the posterior side of the current torso, not whichever side is closest.
    // This stops the solver from pushing a rear chain around the shoulders into the front.
    private static Vector3 Push(Body body,Vector3 point)
    {
        float worst=0;Vector3 answer=default;
        foreach(var s in body.Segments){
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
    private static Quaternion CorrectRotation(Quaternion original,Vector3 from,Vector3 to,float maxAngle)
    {
        if(maxAngle<=0||!Normalize(from,out var f)||!Normalize(to,out var t))return original;
        float dot=Math.Clamp(Vector3.Dot(f,t),-1f,1f);float angle=MathF.Acos(dot);
        if(angle<.0001f)return original;
        Vector3 axis=Vector3.Cross(f,t);
        // For 180 degree reversals do not choose an arbitrary roll axis on an attached root.
        if(!Normalize(axis,out axis))return original;
        var result=Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis,Math.Min(angle,maxAngle))*original);
        return RotationValid(result)?result:original;
    }

    public static Correction[] Solve(IReadOnlyDictionary<string,PoseFrame> frames,IReadOnlyList<Chain> chains,
        Settings settings,IReadOnlyDictionary<string,Vector3[]>? envelopes=null)
    {
        if(frames is null||chains is null||settings is null||frames.Count>8192||chains.Count>16||
            !Finite(settings.Strength)||settings.Strength is <0 or >1||!Finite(settings.Clearance)||settings.Clearance is <.035f or >.25f||
            !Finite(settings.MaxRootTranslation)||settings.MaxRootTranslation is <0 or >.12f||
            !Finite(settings.MaxChildTranslation)||settings.MaxChildTranslation is <0 or >.25f||
            !Finite(settings.MaxRotationDegrees)||settings.MaxRotationDegrees is <0 or >60f||settings.Strength==0||
            !TryBody(frames,chains,settings.Clearance,out var body))return [];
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
                // Preserve a reasonable span between bones, but allow translation (rather than
                // fixed-length rotation alone). Clamp only if the corrected segment would stretch
                // excessively; the maximum displacement still overrides that correction.
                if(i>0){float originalLength=Vector3.Distance(current[i-1].Position,current[i].Position);Vector3 segment=target[i]-target[i-1];float length=segment.Length();
                    if(originalLength>.008f&&Finite(length)&&Normalize(segment,out var direction)){
                        float min=Math.Max(.004f,originalLength*.65f),maxLength=originalLength*1.35f+.015f;
                        if(length<min||length>maxLength){var limited=target[i-1]+direction*Math.Clamp(length,min,maxLength);target[i]=current[i].Position+Limit(limited-current[i].Position,max);}
                    }
                }
            }
            for(int i=0;i<n;i++){
                Quaternion rotation=current[i].Rotation;
                if(settings.Rotate){int prev=i==n-1?i-1:i,next=i==n-1?i:i+1;
                    float angle=settings.MaxRotationDegrees*MathF.PI/180f*settings.Strength*(i==0?.65f:1f);
                    rotation=CorrectRotation(rotation,current[next].Position-current[prev].Position,target[next]-target[prev],angle);
                }
                if(!Finite(target[i])||!RotationValid(rotation)){valid=false;break;}
            }
            if(!valid)continue;
            for(int i=0;i<n;i++){
                Quaternion q=current[i].Rotation;
                if(settings.Rotate){int prev=i==n-1?i-1:i,next=i==n-1?i:i+1;q=CorrectRotation(q,current[next].Position-current[prev].Position,target[next]-target[prev],settings.MaxRotationDegrees*MathF.PI/180f*settings.Strength*(i==0?.65f:1f));}
                used.Add(c.NamedBones[i]);results.Add(new(c.NamedBones[i],target[i],q));
            }
        }
        return results.ToArray();
    }
}
