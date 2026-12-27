namespace JTweaks.Hair;

/// <summary>One stable resource snapshot at a time; never continuously retry an incompatible native pose.</summary>
public sealed class HairAutoGate<T> where T:class
{
    T? observed;
    long readyAt;
    int attempts;
    bool blocked;
    public void Reset(){observed=null;readyAt=0;attempts=0;blocked=false;}
    public bool CanAttempt(T snapshot,long now)
    {
        if(!EqualityComparer<T>.Default.Equals(observed,snapshot)){
            observed=snapshot;readyAt=now+750;attempts=0;blocked=false;return false;
        }
        if(blocked||attempts>=3||now<readyAt)return false;
        attempts++;readyAt=now+2000;return true;
    }
    public void Failed(bool transient,long now){if(!transient)blocked=true;readyAt=Math.Max(readyAt,now+750); }
    public void Stable(){attempts=0;blocked=false;}
    public static bool IsTransient(string message)=>message is
        "Hair or collection changed. Live preview stopped." or
        "Hair or collection changed. Scan again." or
        "Hair or collection changed during scan. Scan again." or
        "Local character changed." or
        "The local human draw object is not visible." or
        "The remote human draw object is not visible." or
        "Remote character is no longer a verified synchronized player." or
        "Remote character changed." or
        "Synced hair assets do not match." or
        "The active skeleton is not ready." or
        "A compatible Havok pose is unavailable." or
        "Hair changed during the initial bind." or
        "Character skeleton changed. Restart live preview." or
        "Character pose changed. Restart live preview." or
        "Havok skeleton changed. Restart live preview." or
        "Havok skeleton arrays changed. Restart live preview." or
        "Havok pose memory changed. Restart live preview.";
}
