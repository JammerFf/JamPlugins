using System.Numerics;
using System.Text.Json;

namespace JTweaks.Hair;

// Bounded local-only recording of the verified solver input and successful output.
// The caller owns synchronization. No game pointers, character IDs, names, world
// coordinates, chat, paths or network operations are part of the recording.
internal sealed class HairCalibrationCapture
{
    internal static readonly string[] Labels=["Standing neutral","Standing look left","Standing look right","Standing look up","Standing look down","Sitting / head movement","Prone / head movement","Idle swaying","Walking / turning"];
    internal const int LeadInMs=2000,DurationMs=6000,IntervalMs=100,MaxFrames=60,MaxClips=12,MaxBones=80;
    internal sealed record Asset(string ModelHash,string HairHash,string BodyHash);
    internal sealed record Binding(Asset Asset,HairPoseSolver.Settings Settings,HairPoseSolver.HairALiftSettings Lift,
        HairPoseSolver.Chain[] Chains,HairPoseSolver.PoseFrame ReferenceHead,HairPoseSolver.PoseFrame ReferenceTorso);
    internal readonly record struct Pose(float X,float Y,float Z,float Qx,float Qy,float Qz,float Qw,float Sx,float Sy,float Sz)
    {
        internal static Pose From(HairPoseSolver.PoseFrame f)=>new(f.Position.X,f.Position.Y,f.Position.Z,f.Rotation.X,f.Rotation.Y,f.Rotation.Z,f.Rotation.W,f.Scale.X,f.Scale.Y,f.Scale.Z);
        internal bool Valid=>float.IsFinite(X)&&float.IsFinite(Y)&&float.IsFinite(Z)&&X*X+Y*Y+Z*Z<100f&&
            float.IsFinite(Qx)&&float.IsFinite(Qy)&&float.IsFinite(Qz)&&float.IsFinite(Qw)&&Qx*Qx+Qy*Qy+Qz*Qz+Qw*Qw is >.98f and <1.02f&&
            float.IsFinite(Sx)&&float.IsFinite(Sy)&&float.IsFinite(Sz)&&Sx is >.001f and <20f&&Sy is >.001f and <20f&&Sz is >.001f and <20f;
    }
    internal sealed record Bone(string Name,Pose Baseline,Pose Corrected);
    internal sealed record Frame(int ElapsedMs,Vector3 AppliedLift,float AppliedRedDegrees,int MeshSamples,Bone[] Bones);
    internal sealed record Clip(string Label,Binding Binding,Frame[] Frames);
    readonly List<Clip> clips=[];
    readonly List<Frame> frames=[];
    Binding? binding;
    string label="",status="Ready. Choose a pose and capture.";
    string[]? boneNames;
    long start,next;
    internal bool Active=>binding is not null;
    internal int ClipCount=>clips.Count;
    internal string Status=>status;
    internal string[] MissingLabels=>Labels.Where(l=>!clips.Any(c=>c.Label==l)).ToArray();
    internal bool FitReady=>!Active&&MissingLabels.Length==0;
    private static bool SameChains(HairPoseSolver.Chain[] a,HairPoseSolver.Chain[] b)
        =>a.Length==b.Length&&a.Zip(b).All(pair=>pair.First.NamedBones.SequenceEqual(pair.Second.NamedBones,StringComparer.Ordinal)&&pair.First.Anchors.SequenceEqual(pair.Second.Anchors));
    internal bool Begin(string chosen,Binding candidate,long now)
    {
        if(Active){status="A capture is already running.";return false;}
        if(!Labels.Contains(chosen)||clips.Count>=MaxClips){status="Choose a valid pose, or save and clear the full capture set.";return false;}
        if(!ValidHash(candidate.Asset.ModelHash)||!ValidHash(candidate.Asset.HairHash)||!ValidHash(candidate.Asset.BodyHash))
        {status="Hair assets have not been verified.";return false;}
        if(clips.Count>0&&clips[0].Binding.Asset!=candidate.Asset)
        {status="Hair or body assets changed. Save and clear this set before recording another.";return false;}
        if(clips.Count>0){
            var first=clips[0].Binding;
            if(first.Settings!=candidate.Settings||first.Lift!=candidate.Lift||!SameChains(first.Chains,candidate.Chains)||first.ReferenceHead!=candidate.ReferenceHead||first.ReferenceTorso!=candidate.ReferenceTorso){
                status="Correction settings or reference pose changed. Save and clear this set before recording another.";return false;
            }
        }
        binding=candidate;label=chosen;start=now+LeadInMs;next=start;frames.Clear();boneNames=null;status="Get into position: 2-second countdown.";return true;
    }
    static bool ValidHash(string s)=>s.Length==64&&s.All(Uri.IsHexDigit);
    internal bool WantsFrame(long now)
    {
        if(!Active)return false;
        if(now>=start+DurationMs||frames.Count>=MaxFrames){Finish();return false;}
        if(now<start){status="Get into position: "+Math.Max(1,(start-now+999)/1000)+"s.";return false;}
        return now>=next;
    }
    internal void Add(long now,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift,Vector3 offset,float angle,int sampleCount,Bone[] bones)
    {
        if(binding is null||!WantsFrame(now))return;
        if(settings!=binding.Settings||lift!=binding.Lift){Abort("Settings changed during capture. Record again with fixed settings.");return;}
        if(bones.Length is <2 or >MaxBones||bones.Any(b=>string.IsNullOrEmpty(b.Name)||b.Name.Length>64||!b.Baseline.Valid||!b.Corrected.Valid)||
            !float.IsFinite(angle)||MathF.Abs(angle)>100.01f||!float.IsFinite(offset.X)||!float.IsFinite(offset.Y)||!float.IsFinite(offset.Z)||offset.LengthSquared()>.451f*.451f||
            sampleCount is <0 or >10000){Abort("A capture sample was not valid. Record again.");return;}
        var names=bones.Select(b=>b.Name).ToArray();
        if(names.Distinct(StringComparer.Ordinal).Count()!=names.Length||boneNames is not null&&!boneNames.SequenceEqual(names))
        {Abort("The sampled bone layout changed. Record again.");return;}
        boneNames??=names;
        frames.Add(new((int)(now-start),offset,angle,sampleCount,bones));next=now+IntervalMs;
        status=$"Recording {label}: {frames.Count} samples, {Math.Max(0,(start+DurationMs-now+999)/1000)}s left.";
        if(frames.Count>=MaxFrames)Finish();
    }
    void Finish()
    {
        if(binding is null)return;
        if(frames.Count>=10){clips.Add(new(label,binding,frames.ToArray()));status=$"Captured {label}: {frames.Count} samples. {clips.Count}/{MaxClips} clips saved in this set.";}
        else status="Too few safe samples. Try again while correction is running.";
        binding=null;frames.Clear();boneNames=null;
    }
    internal void Abort(string reason){if(!Active)return;binding=null;frames.Clear();boneNames=null;status=reason;}
    internal void Clear(){Abort("Cancelled.");clips.Clear();status="Capture set cleared.";}
    internal byte[] Export()
    {
        if(Active||clips.Count==0)throw new InvalidOperationException("Finish recording at least one clip before saving.");
        return JsonSerializer.SerializeToUtf8Bytes(new{Schema=1,CoordinateSpace="character model space (meters)",SampleIntervalMs=IntervalMs,Clips=clips.ToArray()},
            new JsonSerializerOptions{IncludeFields=true,WriteIndented=false});
    }
    // The fitter requires every reference pose. Partial sets may still be saved for local diagnosis.
    internal byte[] ExportForFit()
    {
        if(!FitReady)throw new InvalidOperationException("Complete all calibration poses with one hairstyle and one set of live correction settings before fitting a native export.");
        return Export();
    }
}
