using Dalamud.Game.ClientState.Objects.SubKinds;

namespace JTweaks.Hair;

internal sealed partial class HairWindow
{
    // Only opt-in, PSync-managed nearby players; no direct network traffic or LivePose tag writes.
    const int MaxRemoteSessions=HairPhysicsDispatcher.MaxRemoteSessions;
    bool syncEnabled=true,syncWasActive,remoteJob,broadcastBones,preferSmoothSync=true,lastHybrid;
    float broadcastIdleDeadband=.01f;
    readonly HairSyncModeGate outputMode=new();
    long nextSyncCheck,lastMembershipAt;
    int remoteCursor=2;
    HashSet<nint> managedAddresses=[];
    string syncStatus="PlayerSync: waiting for compatible plugins.";
    readonly Dictionary<ushort,RemoteSlot> remoteSlots=new();

    sealed class RemoteSlot(ushort index,ulong objectId,nint address,HairSyncPayload payload,HairLivePreview preview,bool hybrid)
    {
        public readonly ushort Index=index;
        public readonly ulong ObjectId=objectId;
        public readonly nint Address=address;
        public HairSyncPayload Payload=payload;
        public readonly HairLivePreview Preview=preview;
        public readonly bool Hybrid=hybrid;
        public bool FilterActive;
        public long NextRefresh;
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
        bool refresh=slot.Hybrid&&Environment.TickCount64-lastMembershipAt<=1500&&managedAddresses.Contains(slot.Address)&&
            objects[slot.Index] is IPlayerCharacter actor&&actor.ObjectIndex==slot.Index&&actor.Address==slot.Address&&(ulong)actor.GameObjectId==slot.ObjectId;
        slot.FilterActive=false;
        try{slot.Preview.Dispose();}catch(Exception e){log.Warning("Synced hair session retired ({Type}).",e.GetType().Name);}
        remoteSlots.Remove(index);
        if(refresh)hybridReceiver.Refresh(index);
    }
    void StopRemotes(){foreach(var i in remoteSlots.Keys.ToArray())RemoveRemote(i);}
    void DisposeSync(){StopRemotes();boneSync.Dispose();sync.Dispose();hybridSync.Dispose();hybridReceiver.Dispose();managedAddresses.Clear();}

    string? FilterIncomingHair(ushort index,string raw)
    {
        if(disposed||patchInstaller.PauseHair||!requested||!syncEnabled||!preferSmoothSync||client.IsGPosing||
            !remoteSlots.TryGetValue(index,out var slot)||!slot.Hybrid||!slot.Preview.Running||!RemoteAllowed(slot,slot.Address)||
            PostPhysicsConflict())return null;
        // Heels installs the whole incoming tag set before announcing changed tags.
        // Verify the recipe is still present before accepting an incoming snapshot.
        if(!hybridSync.TryRead(index,out var current)||current!=slot.Payload){slot.FilterActive=false;return null;}
        if(!HairBoneBroadcastCodec.TryFilterHybrid(raw,out var manual)){slot.FilterActive=false;return null;}
        return manual;
    }
    void OnIncomingHairApplied(ushort index,bool active)
    {
        if(remoteSlots.TryGetValue(index,out var slot)&&slot.Hybrid)
            slot.FilterActive=active&&requested&&syncEnabled&&preferSmoothSync&&RemoteAllowed(slot,slot.Address)&&slot.Preview.Running;
    }
    bool TryReadPeer(ushort index,out HairSyncPayload? payload,out bool hybrid)
    {
        hybrid=false;
        if(preferSmoothSync&&hybridReceiver.Available&&hybridSync.TryRead(index,out payload)&&payload is not null){hybrid=true;return true;}
        return sync.TryRead(index,out payload);
    }

    void SyncTick()
    {
        bool active=requested&&!patchInstaller.PauseHair&&syncEnabled&&client.IsLoggedIn&&!client.IsGPosing&&objects.LocalPlayer is not null;
        long now=Environment.TickCount64;
        if(!active){
            if(syncWasActive){syncWasActive=false;StopRemotes();managedAddresses.Clear();outputMode.Reset();nextSyncCheck=0;}
            // Retry removing only our own tag if Heels was unavailable when we stopped.
            if(now>=nextSyncCheck){nextSyncCheck=now+2000;live.SetBroadcastCapture(false);boneSync.Clear();sync.Tick(null);hybridSync.Tick(null);sync.TickReceiver(false);}
            return;
        }
        if(now<nextSyncCheck)return;
        nextSyncCheck=now+500;syncWasActive=true;
        try{
            if(!sync.Available){
                live.SetBroadcastCapture(false);boneSync.Clear();sync.Tick(null);hybridSync.Tick(null);sync.TickReceiver(false);
                StopRemotes();managedAddresses.Clear();outputMode.Reset();syncStatus="PlayerSync: compatible Heels and PlayerSync required.";return;
            }
            managedAddresses=sync.ManagedAddresses().Where(a=>a!=0).ToHashSet();lastMembershipAt=now;
            bool conflict=PostPhysicsConflict();
            sync.TickReceiver(!conflict);
            if(conflict){
                live.SetBroadcastCapture(false);boneSync.Clear();sync.Tick(null);hybridSync.Tick(null);StopRemotes();outputMode.Reset();
                syncStatus="PlayerSync: receiving paused by posing plugin conflict.";return;
            }
            HairSyncPayload? wanted=null;
            if(live.Running&&scanned is { } own)
                HairSyncPayload.TryCreate(own.ModelHash,own.HairHash,CurrentLiveSettings(),CurrentParentSettings(),out wanted);
            // The hybrid recipe uses a new tag, never interpreted by older XIVKit versions.
            // Legacy clients apply ordinary LivePose offsets. Patched peers filter their own
            // incoming copy and run the local solver, regardless of other nearby peers.
            bool hybrid=broadcastBones&&preferSmoothSync&&wanted is not null;
            var mode=outputMode.Select(broadcastBones,false,false,wanted is not null,now);
            live.SetBroadcastCapture(mode==HairSyncOutput.Compatibility);
            if(mode==HairSyncOutput.Compatibility){
                sync.Tick(null);
                HairBoneSyncFrame? frame=null;
                if(sync.LocalTagAbsent()&&live.GetBroadcastFrame() is { } sample&&objects.LocalPlayer is { } player&&(ulong)player.GameObjectId==sample.ObjectId)frame=sample;
                // Clear any unmarked previous outgoing state before advertising a hybrid recipe.
                bool transitioned=true;
                if(hybrid!=lastHybrid){hybridSync.Tick(null);transitioned=boneSync.Clear();if(transitioned)lastHybrid=hybrid;frame=null;}
                if(transitioned&&(hybrid||hybridSync.LocalTagAbsent()))boneSync.Tick(frame,broadcastIdleDeadband,hybrid);
                else boneSync.Clear();
                hybridSync.Tick(transitioned&&hybrid&&sync.LocalTagAbsent()?wanted:null);
            }else{
                hybridSync.Tick(null);lastHybrid=false;
                bool cleared=boneSync.Clear();sync.Tick(cleared&&mode==HairSyncOutput.Recipe?wanted:null);
            }

            // Existing sessions have priority; refresh the actual actor and tag before each bounded native session.
            foreach(var slot in remoteSlots.Values.ToArray()){
                if(!RemoteAllowed(slot,slot.Address)||!TryReadPeer(slot.Index,out var incoming,out var incomingHybrid)||incoming is null||incomingHybrid!=slot.Hybrid){RemoveRemote(slot.Index);continue;}
                if(incoming!=slot.Payload){
                    bool sameBinding=incoming.ModelHash==slot.Payload.ModelHash&&incoming.HairHash==slot.Payload.HairHash&&
                        incoming.Lift.ReverseRed==slot.Payload.Lift.ReverseRed&&incoming.Lift.SuppressProne==slot.Payload.Lift.SuppressProne;
                    slot.Payload=incoming;
                    if(sameBinding&&slot.Preview.Running)slot.Preview.UpdateTuning(incoming.Settings,incoming.Lift);
                    else{slot.Revision++;slot.Preview.Stop();slot.Started=false;slot.FilterActive=false;if(slot.Hybrid)hybridReceiver.Refresh(slot.Index);slot.Gate.Reset();}
                }
                if(slot.Preview.Running){
                    if(slot.Hybrid&&!slot.FilterActive&&now>=slot.NextRefresh){slot.NextRefresh=now+2000;hybridReceiver.Refresh(slot.Index);}
                    if(now-slot.StartedAt>5000)slot.Gate.Stable();continue;
                }
                if(slot.Started){slot.Started=false;slot.FilterActive=false;if(slot.Hybrid)hybridReceiver.Refresh(slot.Index);slot.Gate.Failed(HairAutoGate<Snapshot>.IsTransient(slot.Preview.Status),now);}
                TryBindRemote(slot,now);
            }

            // Changed tags are checked first; then rotate through nearby managed players for initial discovery.
            var changed=hybridSync.DrainChanged().Concat(sync.DrainChanged());
            var candidates=changed.Concat(Enumerable.Range(0,198).Select(i=>(ushort)(2+(remoteCursor-2+i)%198))).Distinct();
            int reads=0;
            foreach(ushort i in candidates){
                if(remoteSlots.Count>=MaxRemoteSessions||reads>=8)break;
                if(i is <2 or >199||remoteSlots.ContainsKey(i)||objects[i] is not IPlayerCharacter actor||actor.Address==0||
                    actor.Address==objects.LocalPlayer?.Address||!managedAddresses.Contains(actor.Address))continue;
                reads++;remoteCursor=i==199?2:i+1;
                if(!TryReadPeer(i,out var incoming,out var incomingHybrid)||incoming is null)continue;
                var slot=new RemoteSlot(i,(ulong)actor.GameObjectId,actor.Address,incoming,new HairLivePreview(framework,objects,client,log,dispatcher,remote:true),incomingHybrid);
                remoteSlots.Add(i,slot);TryBindRemote(slot,now);
            }
            int count=remoteSlots.Values.Count(s=>s.Preview.Running&&(!s.Hybrid||s.FilterActive));
            syncStatus=mode switch{
                HairSyncOutput.Compatibility=>$"{(hybrid?"PlayerSync: per-player smooth preferred":"PlayerSync / LivePose")}; {count}/{remoteSlots.Count} nearby smooth recipe(s) active. {boneSync.Status}{(hybrid&&!hybridReceiver.Available?" Local LivePose patch not detected.":"")}",
                HairSyncOutput.Recipe=>$"PlayerSync: {(wanted is null?"not publishing (no compatible local correction)":broadcastBones?"automatic smooth sync preferred":"smooth sharing enabled")}; {count}/{remoteSlots.Count} nearby recipe(s) active.",
                _=>"PlayerSync: switching sync mode; clearing previous output."
            };
        }catch(Exception e){
            StopRemotes();boneSync.Clear();sync.Tick(null);hybridSync.Tick(null);sync.TickReceiver(false);outputMode.Reset();managedAddresses.Clear();syncStatus="PlayerSync: sync paused; live local correction is unaffected.";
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
                        remoteActorAllowed:address=>RemoteAllowed(slot,address),remoteFrameAllowed:()=>!slot.Hybrid||slot.FilterActive);
                    slot.Started=true;slot.StartedAt=Environment.TickCount64;if(slot.Hybrid){slot.FilterActive=false;slot.NextRefresh=slot.StartedAt+2000;hybridReceiver.Refresh(slot.Index);}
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
