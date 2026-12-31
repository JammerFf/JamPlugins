using System.Text.Json;

namespace JTweaks.Hair;

// A bounded, local-only diagnostic format: no actor IDs, paths, pointers or world transforms.
internal static class HairNativeProbeData
{
    public const int FramesPerSet=8,MaxHairBones=128,MaxBodyBones=13,MaxSets=3;
    public static readonly string[] Labels=["Baseline","Variant A","Variant B"];
    public const string NativeSource="NativePostPhysics",LivePostSource="LiveCorrectionPostPhysics",LiveFrameworkSource="LiveCorrectionFramework";
    public static bool SourceOk(string source)=>source is NativeSource or LivePostSource or LiveFrameworkSource;
    public sealed record Bone(string Partial,string Name,string Parent,float?[] Model,float?[] ReferenceLocal,float?[]? ParentModel);
    public sealed record Set(string Label,string PhysicsSha256,string ModelSha256,Bone[][] Frames,string CaptureSource=NativeSource);
    // Managed, one-shot recorder. Sample is only called on the verified framework
    // thread, either by the native dispatcher or AFTER the existing local solver.
    // Cancelling never changes the solver, native hook or previously saved sets.
    internal sealed class Recorder(Func<Bone[]> read)
    {
        readonly TaskCompletionSource<Bone[][]> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly List<Bone[]> frames=[];
        long next;
        public Task<Bone[][]> Completion=>completion.Task;
        public void Sample(long now)
        {
            if(completion.Task.IsCompleted||now<next)return;
            next=now+100;
            try{
                frames.Add(read());
                if(frames.Count>=FramesPerSet)completion.TrySetResult(frames.ToArray());
            }catch(Exception e){completion.TrySetException(e);}
        }
        public void Abort(string reason)=>completion.TrySetException(new InvalidOperationException(reason));
    }
    static bool HashOk(string s)=>s.Length==64&&s.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    static bool NameOk(string s,bool empty=false)=>(empty||s.Length>0)&&s.Length<=96&&!s.Any(char.IsControl);
    static bool TransformOk(float?[] a)=>a.Length==10&&a.All(x=>x is null||float.IsFinite(x.Value));
    public static bool Valid(Set s)
    {
        if(!SourceOk(s.CaptureSource)||!Labels.Contains(s.Label,StringComparer.Ordinal)||!HashOk(s.PhysicsSha256)||!HashOk(s.ModelSha256)||s.Frames.Length!=FramesPerSet)return false;
        foreach(var frame in s.Frames){
            if(frame.Length>MaxHairBones+MaxBodyBones||frame.Count(b=>b.Partial=="hair") is <1 or >MaxHairBones||frame.Count(b=>b.Partial=="body") is <1 or >MaxBodyBones)return false;
            if(frame.Select(b=>(b.Partial,b.Name)).Distinct().Count()!=frame.Length)return false;
            if(frame.Any(b=>b.Partial is not ("hair" or "body")||!NameOk(b.Name)||!NameOk(b.Parent,true)||!TransformOk(b.Model)||!TransformOk(b.ReferenceLocal)||(b.ParentModel is null?b.Parent.Length!=0:!TransformOk(b.ParentModel))))return false;
        }
        var names=s.Frames[0].Select(b=>(b.Partial,b.Name,b.Parent)).ToHashSet();
        return s.Frames.All(f=>names.SetEquals(f.Select(b=>(b.Partial,b.Name,b.Parent))));
    }
    public static byte[] Export(IEnumerable<Set> input)
    {
        var sets=input.Take(MaxSets+1).ToArray();
        if(sets.Length is <1 or >MaxSets||sets.Select(s=>s.Label).Distinct(StringComparer.Ordinal).Count()!=sets.Length||!sets.All(Valid))throw new InvalidDataException("Invalid or incomplete native probe set.");
        return JsonSerializer.SerializeToUtf8Bytes(new{Schema=1,Components="Px Py Pz Qx Qy Qz Qw Sx Sy Sz",Sets=sets},new JsonSerializerOptions{WriteIndented=true});
    }
}