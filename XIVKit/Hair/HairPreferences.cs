using System.Text.Json;

namespace JTweaks.Hair;

/// <summary>Local saved controls only; never persists a running session, actor, resource or native pointers. The user's requested enable state is persistent, not an actual running session.</summary>
public sealed record HairPreferences
{
    public HairPoseSolver.Settings? Pose { get; init; } = new(Clearance:.074f,ExtraUpperClearance:.020f);
    public HairPoseSolver.HairALiftSettings? Lift { get; init; } = new(Combine:true,ChainStrength:1f,ChainMove:.048f,ChainRotation:100f);
    public bool PostPhysics { get; init; } = true;
    public bool HairA { get; init; } = true;
    public bool Mesh { get; init; }
    public bool FollowBack { get; init; }
    public bool LiveEnabled { get; init; }
    public bool SyncViaPlayerSync { get; init; } = true;
    public bool BroadcastBones { get; init; }
    public float BroadcastIdleDeadband { get; init; } = .01f;
    public bool PreferSmoothSync { get; init; } = true;

    internal static bool SyncForLiveToggle(bool current,bool enabled,bool fromFeatureMenu)=>current||(enabled&&fromFeatureMenu);

    internal static HairPreferences? Read(string path)
    {
        if(!File.Exists(path))return null;
        if(new FileInfo(path).Length>65536)throw new InvalidDataException("Hair preferences file is too large.");
        return JsonSerializer.Deserialize<HairPreferences>(File.ReadAllText(path))?.Normalized()
            ??throw new InvalidDataException("Hair preferences file is invalid.");
    }

    internal void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temporary,JsonSerializer.Serialize(Normalized()));File.Move(temporary,path,true);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }

    internal HairPreferences Normalized()
    {
        var defaults=new HairPreferences();
        var pose=Pose??defaults.Pose!;
        var lift=Lift??defaults.Lift!;
        var safePose=defaults.Pose! with{
            TranslateRoot=pose.TranslateRoot,Rotate=pose.Rotate,FollowAnchors=pose.FollowAnchors,BackHug=pose.BackHug};
        var safeLift=defaults.Lift! with{
            Auto=lift.Auto,BodyRelative=lift.BodyRelative,Combine=lift.Combine,RedOnly=lift.RedOnly,
            ReverseRed=lift.ReverseRed,SuppressProne=lift.SuppressProne};
        return this with{Pose=HairPoseSolver.Retune(safePose,pose),Lift=HairPoseSolver.Retune(safeLift,lift),
            BroadcastIdleDeadband=float.IsFinite(BroadcastIdleDeadband)?Math.Clamp(BroadcastIdleDeadband,0,.05f):defaults.BroadcastIdleDeadband};
    }
}
