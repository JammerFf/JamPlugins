using System.Numerics;

namespace JTweaks.Hair;

/// <summary>Filter correction offsets, never the animation pose itself. Time-based response is independent of callback rate.</summary>
public static class HairMotionFilter
{
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    static Vector3 Cap(Vector3 v,float cap)
    {
        float len=v.Length();return len>cap&&len>0?v*(cap/len):v;
    }
    static float Alpha(float seconds,float response)=>1f-MathF.Exp(-Math.Clamp(seconds,0,.1f)/Math.Max(.001f,response));

    // Avoid direction changes between equally good candidate offsets, but release visibly
    // excessive lift and never keep an offset above the user's current cap.
    public static bool KeepCandidate(Vector3 prior,Vector3 target,float priorResidual,float targetResidual,float cap)
        =>Finite(prior)&&Finite(target)&&float.IsFinite(priorResidual)&&float.IsFinite(targetResidual)
          &&prior.Length()<=cap+.00001f&&target.LengthSquared()>1e-8f
          &&MathF.Abs(prior.Length()-target.Length())<=.012f&&priorResidual<=targetResidual+.003f;

    public static Vector3 Offset(Vector3? previous,Vector3 target,float elapsed,float response,float deadband,float cap,bool urgent=false)
    {
        cap=Math.Clamp(cap,0,.45f);target=Cap(target,cap);
        if(previous is not Vector3 prior||!Finite(prior)||!float.IsFinite(response)||response<=0||elapsed>.30f)return target;
        prior=Cap(prior,cap);
        float distance=Vector3.Distance(prior,target);
        float targetLength=target.Length();
        float need=targetLength>1e-5f?targetLength-Vector3.Dot(prior,target/targetLength):0;
        // Hold tiny idle changes, but never retain a small obsolete correction at rest.
        if(distance<=deadband&&!urgent)return targetLength<1e-5f?Vector3.Zero:prior;
        // More clearance needed: faster attack. Returning/floating changes use gentler release.
        float tau=urgent?Math.Min(response,.035f):need>.025f?Math.Min(response,response*.35f):response;
        return Cap(Vector3.Lerp(prior,target,Alpha(elapsed,tau)),cap);
    }

    public static float Angle(float? previous,float target,float elapsed,float response,float deadband,float cap,bool fade=false)
    {
        cap=Math.Clamp(cap,0,100f);target=Math.Clamp(target,-cap,cap);
        if(previous is not float prior||!float.IsFinite(prior)||!float.IsFinite(response)||response<=0||elapsed>.30f)return target;
        prior=Math.Clamp(prior,-cap,cap);
        if(MathF.Abs(target-prior)<=deadband)return MathF.Abs(target)<.01f?0:prior;
        float tau=fade?Math.Min(response,.05f):response;
        return Math.Clamp(prior+(target-prior)*Alpha(elapsed,tau),-cap,cap);
    }
}
