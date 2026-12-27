namespace JTweaks.Hair;

/// <summary>Cooperative outgoing-tag lease. Reads authoritative LivePose data and writes a merged copy,
/// never calls LivePose.SetPose. Compare exact tag ownership on every change and cleanup.</summary>
internal sealed class HairBoneBroadcastPublisher(Func<string?> readPose,Func<string?> readTag,Action<string> writeTag,Action removeTag,Func<long> clock)
{
    // SimpleHeels coalesces changes for 250 ms; PlayerSync's add-on update
    // path also debounces. Do not treat this channel as an animation stream.
    // Two significant snapshots/sec maximum, at most one/sec for small changes.
    internal const long MovingIntervalMs=500,IdleIntervalMs=1000;
    string? owned,lastComposed,restoreTag,lastBase;
    HairBoneSyncFrame? lastFrame;
    long nextWrite,nextIdleWrite;
    static bool Significant(HairBoneSyncFrame? previous,HairBoneSyncFrame current,float distance=.005f,float degrees=2f)
    {
        if(previous is null||previous.ObjectId!=current.ObjectId||previous.Timeline!=current.Timeline||
            previous.SecondaryTimeline!=current.SecondaryTimeline)return true;
        var before=previous.Edits.ToDictionary(e=>(e.Name,e.Partial));
        foreach(var e in current.Edits){
            before.Remove((e.Name,e.Partial),out var prior);
            if(System.Numerics.Vector3.Distance(prior.Position,e.Position)>=distance||
                MathF.Abs(prior.RedDegrees-e.RedDegrees)>=degrees)return true;
        }
        return before.Values.Any(e=>e.Position.Length()>=distance||MathF.Abs(e.RedDegrees)>=degrees);
    }
    public string Status{get;private set;}="Waiting for verified LivePose data.";
    public bool OwnsTag=>owned is not null;
    public void Tick(HairBoneSyncFrame? frame,float idleDeadband=0f,bool hybrid=false)
    {
        if(frame is null){Clear();return;}
        try{
            string? baseJson=readPose();
            if(!HairBoneBroadcastCodec.TryBase(baseJson,out var root)||root is null){Clear();Status="Waiting for verified local LivePose data.";return;}
            string? tag=readTag();
            bool stillOwn=owned is not null&&string.Equals(tag,owned,StringComparison.Ordinal);
            if(!stillOwn){
                Drop();
                // The native publisher remains authoritative. Never overwrite an unknown or stale payload.
                if(tag is null){
                    if(!HairBoneBroadcastCodec.IsNeutral(root)){Status="Waiting for LivePose to publish its current manual edits.";return;}
                }else if(!HairBoneBroadcastCodec.TryDecompress(tag,out var prior)||!HairBoneBroadcastCodec.Equivalent(baseJson,prior)){
                    Status="Waiting for the current LivePose tag to match its manual edits.";return;
                }
            }
            if(!HairBoneBroadcastCodec.TryCompose(baseJson!,frame,out var composed)||composed is null){
                Clear();Status="Unsupported LivePose data or hair bone layout; not publishing.";return;
            }
            long now=clock();
            if(HairBoneBroadcastCodec.Equivalent(composed,baseJson)){
                // A zero frame is a snapshot too: coalesce rapid zero/nonzero
                // transitions so Heels' own debounce can complete. Explicit stop
                // still calls Clear immediately.
                if(stillOwn&&now<nextWrite)return;
                if(stillOwn)nextWrite=now+MovingIntervalMs;
                Clear();Status="No nonzero hair offsets to broadcast.";return;
            }
            if(stillOwn&&string.Equals(lastComposed,composed,StringComparison.Ordinal)){Status="Hair offsets in outgoing LivePose tag.";return;}
            if(now<nextWrite)return;
            bool sameBase=stillOwn&&string.Equals(lastBase,baseJson,StringComparison.Ordinal);
            idleDeadband=float.IsFinite(idleDeadband)?Math.Clamp(idleDeadband,0,.05f):.01f;
            // Last *sent* correction, not the previous sampled frame: incremental turns
            // accumulate until they exceed the deadband. Never suppress pose/timeline changes.
            if(idleDeadband>0){
                var previous=stillOwn?lastFrame:frame with{Edits=[]};
                if((sameBase||!stillOwn)&&!Significant(previous,frame,idleDeadband,idleDeadband*200f)){
                    Status=stillOwn?"Holding broadcast steady (idle sway).":"Idle sway below broadcast threshold.";
                    return;
                }
            }
            if(sameBase&&now<nextIdleWrite&&!Significant(lastFrame,frame))return;
            string outgoingJson=composed;
            if(hybrid){if(!HairBoneBroadcastCodec.TryMarkHybrid(baseJson!,composed,frame,out var marked)||marked is null){Clear();Status="Hair overlay metadata exceeds safe bounds.";return;}outgoingJson=marked;}
            if(!HairBoneBroadcastCodec.TryCompress(outgoingJson,out var outgoing)||outgoing is null||
                !HairBoneBroadcastCodec.TryCompress(baseJson!,out var fallback)){
                Clear();Status="LivePose data exceeds the safe broadcast bounds.";return;
            }
            // Recheck identity of the tag just before writing. No silent takeover of other writers.
            if(!string.Equals(readTag(),tag,StringComparison.Ordinal)){Status="LivePose tag changed during preparation; waiting.";return;}
            string? restore=HairBoneBroadcastCodec.IsNeutral(root)?null:fallback;
            nextWrite=now+MovingIntervalMs;nextIdleWrite=now+IdleIntervalMs;
            owned=outgoing;lastComposed=composed;restoreTag=restore;lastBase=baseJson;lastFrame=frame;
            writeTag(outgoing);Status="Hair offsets in outgoing LivePose tag.";
        }catch{Status="LivePose compatibility broadcast temporarily unavailable.";}
    }

    public bool Clear()
    {
        if(owned is null)return true;
        try{
            if(!string.Equals(readTag(),owned,StringComparison.Ordinal)){Drop();return true;}
            // Restore the owner's fresh manual pose data if still available; otherwise restore the
            // last verified baseline, never a guessed payload. A different writer's tag wins.
            string? target=restoreTag;
            string? fresh=readPose();
            if(HairBoneBroadcastCodec.TryBase(fresh,out var root)&&root is not null){
                if(HairBoneBroadcastCodec.IsNeutral(root))target=null;
                else if(!HairBoneBroadcastCodec.TryCompress(fresh!,out target))return false;
            }
            if(!string.Equals(readTag(),owned,StringComparison.Ordinal)){Drop();return true;}
            if(target is null)removeTag();else writeTag(target);
            Drop();Status="Hair broadcast cleared; manual LivePose data retained.";return true;
        }catch{Status="Waiting to restore the previous LivePose tag.";return false;}
    }
    void Drop(){owned=null;lastComposed=null;restoreTag=null;lastBase=null;lastFrame=null;}
}
