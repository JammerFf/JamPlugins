namespace JTweaks.Hair;

/// <summary>Cooperative outgoing-tag lease. Reads authoritative LivePose data and writes a merged copy,
/// never calls LivePose.SetPose. Compare exact tag ownership on every change and cleanup.</summary>
internal sealed class HairBoneBroadcastPublisher(Func<string?> readPose,Func<string?> readTag,Action<string> writeTag,Action removeTag,Func<long> clock)
{
    string? owned,lastComposed,restoreTag;
    long nextWrite;
    public string Status{get;private set;}="Waiting for verified LivePose data.";
    public bool OwnsTag=>owned is not null;
    public void Tick(HairBoneSyncFrame? frame)
    {
        if(frame is null){Clear();return;}
        try{
            string? baseJson=readPose();
            if(!HairBoneBroadcastCodec.TryBase(baseJson,out var root)||root is null){Clear();Status="Waiting for verified local LivePose data.";return;}
            string? tag=readTag();
            bool stillOwn=owned is not null&&string.Equals(tag,owned,StringComparison.Ordinal);
            if(!stillOwn){
                owned=null;lastComposed=null;restoreTag=null;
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
            if(HairBoneBroadcastCodec.Equivalent(composed,baseJson)){Clear();Status="No nonzero hair offsets to broadcast.";return;}
            if(stillOwn&&string.Equals(lastComposed,composed,StringComparison.Ordinal)){Status="Hair offsets in outgoing LivePose tag.";return;}
            long now=clock();if(now<nextWrite)return;
            if(!HairBoneBroadcastCodec.TryCompress(composed,out var outgoing)||outgoing is null||
                !HairBoneBroadcastCodec.TryCompress(baseJson!,out var fallback)){
                Clear();Status="LivePose data exceeds the safe broadcast bounds.";return;
            }
            // Recheck identity of the tag just before writing. No silent takeover of other writers.
            if(!string.Equals(readTag(),tag,StringComparison.Ordinal)){Status="LivePose tag changed during preparation; waiting.";return;}
            string? restore=HairBoneBroadcastCodec.IsNeutral(root)?null:fallback;
            nextWrite=now+1000;owned=outgoing;lastComposed=composed;restoreTag=restore;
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
    void Drop(){owned=null;lastComposed=null;restoreTag=null;}
}
