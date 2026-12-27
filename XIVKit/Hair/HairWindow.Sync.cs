using Dalamud.Game.ClientState.Objects.SubKinds;

namespace JTweaks.Hair;

internal sealed partial class HairWindow
{
    // Only opt-in, PSync-managed nearby players; no direct network traffic or LivePose tag writes.
    const int MaxRemoteSessions=HairPhysicsDispatcher.MaxRemoteSessions;
    bool syncEnabled=true,syncWasActive,remoteJob,broadcastBones;
    long nextSyncCheck,lastMembershipAt;
    int remoteCursor=2;
    HashSet<nint> managedAddresses=[];
    string syncStatus="PlayerSync: waiting for compatible plugins.";
    readonly Dictionary<ushort,RemoteSlot> remoteSlots=new();

    sealed class RemoteSlot(ushort index,ulong objectId,nint address,HairSyncPayload payload,HairLivePreview preview)
    {
        public readonly ushort Index=index;
        public readonly ulong ObjectId=objectId;
        public readonly nint Address=address;
        public HairSyncPayload Payload=payload;
        public readonly HairLivePreview Preview=preview;
        public readonly HairAutoGate<Snapshot> Gate=new();
        public bool Started;
        public long StartedAt;
        public int Revision;
    }

    bool RemoteAllowed(RemoteSlot slot,nint address)
    {
        if(disposed||address==0||address!=slot.Address||Environment.TickCount64-lastMembershipAt>1500||
            !managedAddresses.Contains(address)||!remoteSlots.TryGetValue(slot.Index,out var current)||current!=slot)return false;
        if(objects[slot.Index] is not IPlayerCharacter actor||actor.ObjectIndex!=slot.Index||actor.Address!=address||
            (ulong)actor.GameObjectId!=slot.ObjectId||objects.LocalPlayer?.Address==address)return false;
        return true;
    }

    Snapshot CaptureRemote(RemoteSlot slot)
    {
        if(!RemoteAllowed(slot,slot.Address))throw new InvalidOperationException("Synced player identity is no longer verified.");
        return CaptureActor(slot.Index,slot.ObjectId,false,true);
    }

    void RemoveRemote(ushort index)
    {
        if(!remoteSlots.TryGetValue(index,out var slot))return;
        // Restore only if the original actor, skeleton and collection are still verified.
        try{slot.Preview.Dispose();}catch(Exception e){log.Warning("Synced hair session retired ({Type}).",e.GetType().Name);}
        remoteSlots.Remove(index);
    }
    void StopRemotes(){foreach(var i in remoteSlots.Keys.ToArray())RemoveRemote(i);}
    void DisposeSync(){StopRemotes();boneSync.Dispose();sync.Dispose();managedAddresses.Clear();}

    void SyncTick()
    {
        bool active=requested&&syncEnabled&&client.IsLoggedIn&&!client.IsGPosing&&objects.LocalPlayer is not null;
        long now=Environment.TickCount64;
        if(!active){
            if(syncWasActive){syncWasActive=false;StopRemotes();managedAddresses.Clear();nextSyncCheck=0;}
            // Retry removing only our own tag if Heels was unavailable when we stopped.
            if(now>=nextSyncCheck){nextSyncCheck=now+2000;live.SetBroadcastCapture(false);boneSync.Clear();sync.Tick(null);}
            return;
        }
        if(now<nextSyncCheck)return;
        nextSyncCheck=now+500;syncWasActive=true;
        try{
            HairSyncPayload? wanted=null;
            live.SetBroadcastCapture(broadcastBones);
            if(!broadcastBones&&live.Running&&scanned is { } own)
                HairSyncPayload.TryCreate(own.ModelHash,own.HairHash,CurrentLiveSettings(),CurrentParentSettings(),out wanted);
            if(broadcastBones){
                sync.Tick(null); // Remove recipe first to avoid double-applying on XIVKit receivers.
                HairBoneSyncFrame? frame=null;
                if(sync.Available&&sync.LocalTagAbsent()&&live.GetBroadcastFrame() is { } sample&&objects.LocalPlayer is { } player&&(ulong)player.GameObjectId==sample.ObjectId)frame=sample;
                boneSync.Tick(frame);
            }else{
                bool cleared=boneSync.Clear();sync.Tick(cleared?wanted:null);
            }
            if(!sync.Available){StopRemotes();managedAddresses.Clear();syncStatus="PlayerSync: compatible Heels and PlayerSync required.";return;}
            managedAddresses=sync.ManagedAddresses().Where(a=>a!=0).ToHashSet();lastMembershipAt=now;
            if(PostPhysicsConflict()){StopRemotes();syncStatus="PlayerSync: receiving paused by posing plugin conflict.";return;}

            // Existing sessions have priority; refresh the actual actor and tag before each bounded native session.
            foreach(var slot in remoteSlots.Values.ToArray()){
                if(!RemoteAllowed(slot,slot.Address)||!sync.TryRead(slot.Index,out var incoming)||incoming is null){RemoveRemote(slot.Index);continue;}
                if(incoming!=slot.Payload){
                    bool sameBinding=incoming.ModelHash==slot.Payload.ModelHash&&incoming.HairHash==slot.Payload.HairHash&&
                        incoming.Lift.ReverseRed==slot.Payload.Lift.ReverseRed&&incoming.Lift.SuppressProne==slot.Payload.Lift.SuppressProne;
                    slot.Payload=incoming;
                    if(sameBinding&&slot.Preview.Running)slot.Preview.UpdateTuning(incoming.Settings,incoming.Lift);
                    else{slot.Revision++;slot.Preview.Stop();slot.Started=false;slot.Gate.Reset();}
                }
                if(slot.Preview.Running){if(now-slot.StartedAt>5000)slot.Gate.Stable();continue;}
                if(slot.Started){slot.Started=false;slot.Gate.Failed(HairAutoGate<Snapshot>.IsTransient(slot.Preview.Status),now);}
                TryBindRemote(slot,now);
            }

            // Changed tags are checked first; then rotate through nearby managed players for initial discovery.
            var changed=sync.DrainChanged();
            var candidates=changed.Concat(Enumerable.Range(0,198).Select(i=>(ushort)(2+(remoteCursor-2+i)%198))).Distinct();
            int reads=0;
            foreach(ushort i in candidates){
                if(remoteSlots.Count>=MaxRemoteSessions||reads>=8)break;
                if(i is <2 or >199||remoteSlots.ContainsKey(i)||objects[i] is not IPlayerCharacter actor||actor.Address==0||
                    actor.Address==objects.LocalPlayer?.Address||!managedAddresses.Contains(actor.Address))continue;
                reads++;remoteCursor=i==199?2:i+1;
                if(!sync.TryRead(i,out var incoming)||incoming is null)continue;
                var slot=new RemoteSlot(i,(ulong)actor.GameObjectId,actor.Address,incoming,new HairLivePreview(framework,objects,client,log,dispatcher,remote:true));
                remoteSlots.Add(i,slot);TryBindRemote(slot,now);
            }
            int count=remoteSlots.Values.Count(s=>s.Preview.Running);
            syncStatus=broadcastBones?$"PlayerSync / LivePose: {boneSync.Status} {count}/{remoteSlots.Count} nearby recipe(s) active."
                :$"PlayerSync: {(wanted is null?"not publishing (no compatible local correction)":"sharing enabled")}; {count}/{remoteSlots.Count} nearby recipe(s) active.";
        }catch(Exception e){
            StopRemotes();boneSync.Clear();sync.Tick(null);managedAddresses.Clear();syncStatus="PlayerSync: sync paused; live local correction is unaffected.";
            nextSyncCheck=now+2000;log.Warning("Hair sync paused ({Type}).",e.GetType().Name);
        }
    }

    void TryBindRemote(RemoteSlot slot,long now)
    {
        if(remoteJob||!RemoteAllowed(slot,slot.Address))return;
        Snapshot s;
        try{s=CaptureRemote(slot);}catch{slot.Gate.Reset();return;}
        if(!slot.Gate.CanAttempt(s,now))return;
        int revision=slot.Revision;remoteJob=true;
        _=Task.Run(async()=>{
            try{
                var found=await ScanHair(s,false);
                await framework.RunOnFrameworkThread(()=>{
                    if(!requested||!syncEnabled||revision!=slot.Revision||!RemoteAllowed(slot,slot.Address))return;
                    if(CaptureRemote(slot)!=s)throw new InvalidOperationException("Hair or collection changed during scan. Scan again.");
                    var payload=slot.Payload;
                    if(!string.Equals(found.ModelHash,payload.ModelHash,StringComparison.OrdinalIgnoreCase)||
                        !string.Equals(found.HairHash,payload.HairHash,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Synced hair assets do not match.");
                    if(found.LiveChains.Length==0||found.ParentSamples.Length==0)throw new InvalidDataException("Synced hairstyle is unsupported.");
                    slot.Preview.Start(slot.Index,slot.ObjectId,found.LiveChains,payload.Settings,
                        ()=>RemoteAllowed(slot,slot.Address)&&CaptureRemote(slot)==s&&!PostPhysicsConflict(),
                        found.ParentSamples,true,payload.Lift,found.ModelBones,
                        remoteActorAllowed:address=>RemoteAllowed(slot,address));
                    slot.Started=true;slot.StartedAt=Environment.TickCount64;
                });
            }catch(OperationCanceledException){}catch(Exception e){
                if(!disposed)await framework.RunOnFrameworkThread(()=>{
                    if(!RemoteAllowed(slot,slot.Address)||revision!=slot.Revision)return;
                    slot.Gate.Failed(HairAutoGate<Snapshot>.IsTransient(e.Message),Environment.TickCount64);
                    log.Warning("Synced hair binding paused ({Type}).",e.GetType().Name);
                });
            }finally{if(!disposed)try{await framework.RunOnFrameworkThread(()=>remoteJob=false);}catch{}}
        });
    }
}
