using System.Numerics;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using GameSkeleton=FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace JTweaks.Hair;

/// <summary>
/// A verified local or explicitly permitted synchronized-player hair session.
/// Only hair transforms are edited. The shared physics dispatcher owns the hook.
/// Each remote edit requires an SDK-managed player identity and live PSync membership;
/// no cached native pointer is used as an address to dereference.
/// </summary>
internal sealed unsafe class HairLivePreview : IDisposable
{
    const int MaxBones=2048, MaxPartials=16, MaxTargets=64;
    static readonly string[] BodyNames=["j_sebo_a","j_sebo_b","j_sebo_c","j_sako_l","j_sako_r","j_mune_l","j_mune_r","j_kubi","j_kao"];
    readonly IFramework framework;
    readonly IObjectTable objects;
    readonly IClientState client;
    readonly IPluginLog log;
    readonly HairPhysicsDispatcher dispatcher;
    readonly bool remote;
    IDisposable? physicsRegistration;
    Func<nint,bool>? remoteActorAllowed;
    Func<bool>? remoteFrameAllowed;
    private bool usePostPhysics;
    private long callbacks,skipped,lastPost;
    private string? postError;
    readonly object gate=new();
    readonly Dictionary<string,Owned> owned=new(StringComparer.Ordinal);
    Dictionary<string,int> bodyIndices=new(StringComparer.Ordinal),hairIndices=new(StringComparer.Ordinal);
    HairPoseSolver.Chain[] chains=[];
    HairPoseSolver.Settings settings=new();
    IReadOnlyDictionary<string,Vector3[]>? envelopes;
    Func<bool>? stillValid;
    ushort playerIndex;
    ulong objectId;
    int hairPartial=-1;
    Identity? identity;
    Connection[] connections=[];
    long nextValidation;
    bool running,disposed;
    string status="Live preview is off.";
    int correctedBones;
    HairPoseSolver.HairALiftSettings? hairALift;
    int hairAIndex=-1;
    HashSet<int> hairADescendants=[];
    HashSet<int> liftedHairIndices=[];
    Connection[] hairAConnections=[];
    Owned? hairAOwned;
    readonly Dictionary<int,Owned> hairARootOwned=new();
    Dictionary<string,int> sampleBodyIndices=new(StringComparer.Ordinal),sampleHairIndices=new(StringComparer.Ordinal);
    HashSet<string> affectedSampleNames=new(StringComparer.Ordinal);
    HairMeshClearance.BoundSample[] parentWeighted=[];
    HairPoseSolver.PoseFrame? neutralHead,neutralTorso;
    readonly Dictionary<int,string> redRoots=new();
    readonly Dictionary<int,int> redDescendants=new();
    Vector3? smoothedLift;
    float? smoothedRed;
    long motionTick;
    bool captureBroadcast;
    HairBoneSyncFrame? broadcastFrame;
    long nextBroadcastSample;
    readonly HairCalibrationCapture calibration=new();
    // A diagnostic observer belongs to this local solver session, not a second
    // physics lease. It only samples after Frame has completed all pose writes.
    HairNativeProbeData.Recorder? correctedProbe;
    internal string? CorrectedProbeSource{get{lock(gate)return running&&!disposed&&!remote
        ?usePostPhysics?HairNativeProbeData.LivePostSource:HairNativeProbeData.LiveFrameworkSource:null;}}
    internal IDisposable RegisterCorrectedProbe(ushort expectedIndex,ulong expectedId,string source,HairNativeProbeData.Recorder recorder)
    {
        lock(gate){
            if(!framework.IsInFrameworkUpdateThread||disposed||remote||!running||identity is null||
                playerIndex!=expectedIndex||objectId!=expectedId||CorrectedProbeSource!=source||correctedProbe is not null)
                throw new InvalidOperationException("Live correction changed or is not ready. Retry after it becomes active.");
            Reacquire(out _,out _,out _,out _,true);
            correctedProbe=recorder;
            return new CorrectedProbeLease(this,recorder);
        }
    }
    sealed class CorrectedProbeLease(HairLivePreview owner,HairNativeProbeData.Recorder recorder):IDisposable
    {
        public void Dispose(){lock(owner.gate){if(ReferenceEquals(owner.correctedProbe,recorder)){
            owner.correctedProbe=null;recorder.Abort("Corrected probe ended before all frames were captured.");
        }}}
    }
    public bool CalibrationActive{get{lock(gate)return calibration.Active;}}
    public int CalibrationClips{get{lock(gate)return calibration.ClipCount;}}
    public string CalibrationStatus{get{lock(gate)return calibration.Status;}}

    readonly record struct PoseIdentity(nint Pose,nint Skeleton,nint Bones,nint Parents,nint Model,int Count);
    readonly record struct Identity(nint Actor,nint Draw,nint Skeleton,nint Partials,int Count,int HairPartial,PoseIdentity Body,PoseIdentity Hair);
    readonly record struct Owned(hkQsTransformf Original,hkQsTransformf Written);
    readonly record struct Connection(int Body,int Hair);
    readonly record struct FrameWrite(string Name,int Index,hkQsTransformf Current,hkQsTransformf Baseline,hkQsTransformf Desired);

    public bool Running{get{lock(gate)return running;}}
    public string Status{get{lock(gate)return status;}}
    public int CorrectedBones{get{lock(gate)return correctedBones;}}

    public HairLivePreview(IFramework framework,IObjectTable objects,IClientState client,IPluginLog log,HairPhysicsDispatcher dispatcher,bool remote=false)
    {this.framework=framework;this.objects=objects;this.client=client;this.log=log;this.dispatcher=dispatcher;this.remote=remote;}

    /// <summary>Only original back-hair chains with exact named MDL bones and native spine
    /// attraction evidence. The animation-controlled root can be moved by this separate
    /// preview, but chains with a deliberate original pin, shared body names or ambiguous bones
    /// are refused. Unnamed terminal physics tips are not skeleton bones and are never edited.</summary>
    public static HairPoseSolver.Chain[] BuildChains(byte[] originalPhyb,string[] modelBones)
    {
        if(originalPhyb.Length is <16 or >PhybFile.MaxFileBytes)
            throw new InvalidDataException("Unsupported native hair physics.");
        var file=PhybFile.Parse(originalPhyb);
        if(file.Version!=PhybFile.CurrentVersion||!file.ToBytes().AsSpan().SequenceEqual(originalPhyb))
            throw new InvalidDataException("Native hair physics could not be verified.");
        var mesh=modelBones.ToHashSet(StringComparer.Ordinal);
        var plan=new List<HairPoseSolver.Chain>();
        foreach(var sim in file.Simulators)
        {
            if(sim.Group is not (4 or 23)||(sim.Flags&PhybSimulatorFlags.Simulating)==0)continue;
            for(int c=0;c<sim.Chains.Count;c++)
            {
                var chain=sim.Chains[c];
                if(sim.Pins.Any(p=>p.Chain==c))continue;
                var named=chain.Nodes.TakeWhile(n=>!string.IsNullOrEmpty(n.Bone.Text)).ToArray();
                if(named.Length<2||named.Length>24||chain.Nodes.Skip(named.Length).Any(n=>!string.IsNullOrEmpty(n.Bone.Text)))continue;
                var names=named.Select(n=>n.Bone.Text).ToArray();
                if(names.Distinct(StringComparer.Ordinal).Count()!=names.Length||
                    names.Any(n=>!mesh.Contains(n)||BodyNames.Contains(n,StringComparer.Ordinal)||
                        n is "n_root" or "n_hara" or "j_kosi"||!PhybName.IsValid(n)||!(n.StartsWith("j_ex_h",StringComparison.Ordinal)||n.StartsWith("j_kami_",StringComparison.Ordinal)||n.StartsWith("hair_",StringComparison.Ordinal)||n.StartsWith("xk_hair",StringComparison.Ordinal))))continue;
                var anchors=new HairPoseSolver.Anchor?[names.Length];
                bool ambiguous=false;
                for(int n=1;n<names.Length;n++)
                {
                    var existing=sim.Attracts.Where(a=>a.Chain==c&&a.Node==n&&
                        a.Bone.Text is "j_sebo_a" or "j_sebo_b" or "j_sebo_c").ToArray();
                    var valid=existing.Where(a=>float.IsFinite(a.Stiffness)&&a.Stiffness>0&&Finite(a.Offset)&&a.Offset.LengthSquared()<4f).ToArray();
                    if(valid.Length>1){ambiguous=true;break;}
                    if(valid.Length==1)anchors[n]=new(valid[0].Bone.Text,valid[0].Offset);
                }
                if(ambiguous||!anchors.Any(a=>a is not null))continue;
                plan.Add(new(names,anchors));
            }
        }
        // Overlapping chains would produce conflicting absolute transforms; reject them together.
        var duplicates=plan.SelectMany(c=>c.NamedBones).GroupBy(n=>n,StringComparer.Ordinal)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
        plan.RemoveAll(c=>c.NamedBones.Any(n=>duplicates.Contains(n)));
        if(plan.Sum(c=>c.NamedBones.Length)>MaxTargets)throw new InvalidDataException("Too many live hair bones.");
        return plan.ToArray();
    }

    /// <summary>Must be invoked on framework thread after validating exact scanned PHyb/MDL
    /// and collection. stillValid should check the original actor/collection/hair identity,
    /// not perform native writes. It is called at start and at most once per second thereafter.
    /// Remote sessions additionally require a fast, host-validated managed-address predicate and
    /// only support automatic, body-relative Hair A plus red-only rotation. Never pass an address from a tag.</summary>
    public void Start(ushort playerIndex,ulong objectId,HairPoseSolver.Chain[] chains,
        HairPoseSolver.Settings settings,Func<bool>? stillValid=null,HairMeshClearance.Sample[]? meshSamples=null,bool postPhysics=false,HairPoseSolver.HairALiftSettings? parentLift=null,string[]? modelBones=null,Func<nint,bool>? remoteActorAllowed=null,Func<bool>? remoteFrameAllowed=null)
    {
        if(!framework.IsInFrameworkUpdateThread)throw new InvalidOperationException("Start live preview on the framework thread.");
        lock(gate)
        {
            if(disposed)throw new ObjectDisposedException(nameof(HairLivePreview));
            StopCore("Live preview restarted.",true);
            if(remote&&(playerIndex is <2 or >199||objectId==0||stillValid is null||remoteActorAllowed is null||
                !postPhysics||meshSamples is not {Length:>=3}||modelBones is not {Length:>0}||
                !ValidRemoteSettings(settings,parentLift)))
                throw new InvalidOperationException("Remote hair correction requires a verified synchronized player, mesh samples and automatic body-relative Hair A / head-turn mode.");
            if(chains.Length==0)throw new InvalidDataException("No compatible back-hair chain was detected.");
            var names=chains.SelectMany(c=>c.NamedBones).ToArray();
            if(names.Length is <2 or >MaxTargets||names.Distinct(StringComparer.Ordinal).Count()!=names.Length||
                chains.Any(c=>c.NamedBones.Length!=c.Anchors.Length))
                throw new InvalidDataException("The selected live hair plan is ambiguous.");
            this.playerIndex=playerIndex;this.objectId=objectId;this.chains=chains;
            this.settings=settings;this.stillValid=stillValid;this.remoteActorAllowed=remoteActorAllowed;this.remoteFrameAllowed=remoteFrameAllowed;
            try
            {
                if(stillValid!=null&&!stillValid())throw new InvalidOperationException("Hair or collection changed. Scan again.");
                hairALift=parentLift;
                Bind(names,meshSamples,modelBones);
                nextValidation=Environment.TickCount64+1000;
                usePostPhysics=postPhysics;
                callbacks=skipped=0;lastPost=Environment.TickCount64;postError=null;
                status=usePostPhysics?"Waiting for a post-physics callback...":"Live preview active; framework timing is experimental.";
                running=true;
                framework.Update+=OnUpdate;
                if(usePostPhysics)physicsRegistration=dispatcher.Register(playerIndex,remote,OnPostPhysics);
            }
            catch(Exception e)
            {
                StopCore(e is InvalidOperationException or InvalidDataException?e.Message:"Live preview could not be bound. No native transforms were written.",false);
                throw;
            }
        }
    }

    // Remote callers must supply the exact supported bounded settings even though the
    // versioned IPC payload already validates them. Native sessions never accept arbitrary poses.
    static bool ValidRemoteSettings(HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings? lift)
    {
        static bool Range(float value,float min,float max)=>float.IsFinite(value)&&value>=min&&value<=max;
        return lift is {Auto:true,BodyRelative:true,Combine:true,RedOnly:true}&&
            Range(settings.Clearance,.035f,.20f)&&Range(settings.ExtraUpperClearance,0,.20f)&&
            Range(settings.SmoothingSeconds,0,.50f)&&Range(settings.IdleDeadband,0,.025f)&&
            Range(lift.Amount,0,.45f)&&Range(lift.ChainStrength,.1f,1f)&&Range(lift.ChainRotation,0,100f);
    }

    // Managed-only update from the UI; the same gate protects each native correction frame.
    // No rebinding, native access, hook changes or pose writes are performed here.
    public void UpdateTuning(HairPoseSolver.Settings requested,HairPoseSolver.HairALiftSettings? parent)
    {
        lock(gate){
            if(!running||disposed)return;
            if(remote&&(!ValidRemoteSettings(requested,parent)||hairALift is null||
                parent!.ReverseRed!=hairALift.ReverseRed||parent.SuppressProne!=hairALift.SuppressProne))return;
            var tuned=HairPoseSolver.Retune(settings,requested);
            var tunedLift=hairALift is { } current&&parent is not null?HairPoseSolver.Retune(current,parent):hairALift;
            if(correctedProbe is not null&&(tuned!=settings||tunedLift!=hairALift)){
                correctedProbe.Abort("Live settings changed during capture; retry with unchanged settings.");correctedProbe=null;
            }
            settings=tuned;hairALift=tunedLift;
        }
    }

    // Reacquire only SDK-managed player identity. A tag never supplies addresses or object IDs.
    IPlayerCharacter ResolvePlayer()
    {
        if(!framework.IsInFrameworkUpdateThread||!client.IsLoggedIn||client.IsGPosing)
            throw new InvalidOperationException("Live hair preview is only available outside GPose on your visible local character.");
        var local=objects.LocalPlayer;
        if(local is null)throw new InvalidOperationException("Local character changed.");
        if(remote&&(playerIndex is <2 or >199))throw new InvalidOperationException("Remote character changed.");
        IPlayerCharacter? p=remote?objects[(int)playerIndex] as IPlayerCharacter:local;
        if(p is null||p.Address==0||p.ObjectIndex!=playerIndex||(ulong)p.GameObjectId!=objectId)
            throw new InvalidOperationException(remote?"Remote character changed.":"Local character changed.");
        if(remote&&(p.Address==local.Address||p.GameObjectId==local.GameObjectId||remoteActorAllowed is null||!remoteActorAllowed(p.Address)))
            throw new InvalidOperationException("Remote character is no longer a verified synchronized player.");
        return p;
    }

    // Before each propagated or individual native write, recheck the remote slot, ID, address,
    // and current PSync membership. Skeleton layouts were also checked by Reacquire this callback.
    void VerifyRemoteActor()
    {
        if(!remote)return;
        if(identity is not { } expected||ResolvePlayer().Address!=expected.Actor)
            throw new InvalidOperationException("Remote character changed.");
    }

    // Only reacquired SDK-managed object and skeleton handles, all on the framework thread.
    void Local(out nint actor,out CharacterBase* draw,out GameSkeleton* skeleton,out int count)
    {
        actor=ResolvePlayer().Address;
        draw=((Character*)actor)->GetCharacterBase();
        if(draw==null||!draw->IsVisible||draw->GetModelType()!=CharacterBase.ModelType.Human)
            throw new InvalidOperationException(remote?"The remote human draw object is not visible.":"The local human draw object is not visible.");
        skeleton=draw->Skeleton;
        if(skeleton==null||skeleton->PartialSkeletons==null||skeleton->PartialSkeletonCount is <2 or >MaxPartials||
            (nint)skeleton->Owner!=(nint)draw)throw new InvalidOperationException("The active skeleton is not ready.");
        count=skeleton->PartialSkeletonCount;
    }

    static PoseIdentity Pose(GameSkeleton* skeleton,int partial,out hkaPose* pose,out hkQsTransformf* model)
    {
        var part=&skeleton->PartialSkeletons[partial];
        pose=part->GetHavokPose(0);
        if(pose==null||pose->Skeleton==null||pose->Skeleton->Bones.Data==null||pose->Skeleton->ParentIndices.Data==null||
            pose->Skeleton->Bones.Length is <1 or >MaxBones||pose->Skeleton->ParentIndices.Length!=pose->Skeleton->Bones.Length)
            throw new InvalidOperationException("A compatible Havok pose is unavailable.");
        var synchronized=pose->GetSyncedPoseModelSpace();
        if(synchronized==null||synchronized->Data==null||synchronized->Length!=pose->Skeleton->Bones.Length)
            throw new InvalidOperationException("The Havok model pose has unexpected bounds.");
        model=synchronized->Data;
        return new((nint)pose,(nint)pose->Skeleton,(nint)pose->Skeleton->Bones.Data,
            (nint)pose->Skeleton->ParentIndices.Data,(nint)model,synchronized->Length);
    }

    static Dictionary<string,int> FindNames(hkaPose* pose,IReadOnlySet<string> wanted)
    {
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<pose->Skeleton->Bones.Length;i++)
        {
            var name=pose->Skeleton->Bones[i].Name.String;
            if(name is null||!wanted.Contains(name))continue;
            if(!result.TryAdd(name,i))throw new InvalidOperationException("A required skeleton bone name is not unique.");
        }
        return result;
    }

    void Bind(string[] names,HairMeshClearance.Sample[]? meshSamples,string[]? modelBones)
    {
        Local(out nint actor,out var draw,out var skeleton,out int count);
        var bodyPose=Pose(skeleton,0,out var body,out var bodyModel);
        var wanted=names.ToHashSet(StringComparer.Ordinal);
        if(FindNames(body,wanted).Count!=0)
            throw new InvalidOperationException("Some requested hair bones belong to the body skeleton. Live edit refused.");
        var bodyWanted=BodyNames.Concat(chains.SelectMany(c=>c.Anchors).OfType<HairPoseSolver.Anchor>().Select(a=>a.Bone)).ToHashSet(StringComparer.Ordinal);
        bodyIndices=FindNames(body,bodyWanted);
        if(!bodyIndices.ContainsKey("j_sebo_b")||!bodyIndices.ContainsKey("j_sebo_c")||
            chains.SelectMany(c=>c.Anchors).OfType<HairPoseSolver.Anchor>().Any(a=>!bodyIndices.ContainsKey(a.Bone)))
            throw new InvalidOperationException("The live body pose lacks the expected spine anchors.");
        PoseIdentity hairPose=default;
        for(int part=1;part<count;part++)
        {
            // Search names at start only; no scanning all skeletons or actors per frame.
            if(skeleton->PartialSkeletons[part].GetHavokPose(0)==null)continue;
            PoseIdentity candidate;
            hkaPose* probe;
            try{candidate=Pose(skeleton,part,out probe,out _);}catch(InvalidOperationException){continue;}
            var found=FindNames(probe,wanted);
            if(found.Count!=names.Length)continue;
            if(hairPartial!=-1)throw new InvalidOperationException("The selected hair bones appear in more than one partial skeleton.");
            hairPartial=part;hairIndices=found;hairPose=candidate;
        }
        if(hairPartial<1)throw new InvalidOperationException("The exact selected hair chain doesn't have its own loaded pose.");
        var verifiedHair=Pose(skeleton,hairPartial,out var hair,out var hairModel);
        if(hairPose!=verifiedHair)throw new InvalidOperationException("Hair changed during the initial bind.");
        connections=BindConnections(skeleton,hairPartial,body,hair);
        if(connections.Any(c=>hairIndices.Values.Contains(c.Hair)))throw new InvalidOperationException("A requested hair bone is a shared partial attachment. Live edit refused.");
        if(!Connected(bodyModel,hairModel))throw new InvalidOperationException("Body and hair poses are not in a matching model-space frame.");
        if(hairALift is not null)BindHairA(skeleton,body,hair,modelBones??[]);
        identity=new(actor,(nint)draw,(nint)skeleton,(nint)skeleton->PartialSkeletons,count,hairPartial,bodyPose,hairPose);
        if(hairALift is { } parentMode){
            if(parentMode.Combine){
                try{if(bodyIndices.TryGetValue("j_kao",out int hi)&&bodyIndices.TryGetValue("j_sebo_c",out int ti)){neutralHead=new(Vector3.Zero,ReferenceRotation(body,hi));neutralTorso=new(Vector3.Zero,ReferenceRotation(body,ti));}}catch(InvalidOperationException){neutralHead=neutralTorso=null;}
                if(parentMode.RedOnly){if(neutralHead is null||neutralTorso is null)throw new InvalidOperationException("Neutral head/torso rotations could not be verified for red-axis correction.");BindRedRoots(hair);}
            }
            if(parentMode.Auto)BindParentSamples(body,hair,meshSamples??[]);
        }else if(meshSamples is { }){
            var rest=ReferenceFrames(body,hair);
            envelopes=HairMeshClearance.BuildEnvelopes(meshSamples,rest);
            if(envelopes.Count==0||!envelopes.Keys.Any(hairIndices.ContainsKey))throw new InvalidOperationException("No verified mesh sample envelope was compatible with the loaded hair skeleton.");
        }
    }

    void BindHairA(GameSkeleton* skeleton,hkaPose* body,hkaPose* hair,string[] modelBones)
    {
        var names=Enumerable.Range(0,body->Skeleton->Bones.Length).Select(i=>body->Skeleton->Bones[i].Name.String??string.Empty).ToArray();
        var parents=Enumerable.Range(0,names.Length).Select(i=>(int)body->Skeleton->ParentIndices[i]).ToArray();
        var found=Enumerable.Range(0,names.Length).Where(i=>names[i]=="j_kami_a").ToArray();
        if(found.Length!=1)throw new InvalidOperationException("Hair A is not a unique bone in the loaded base pose.");
        hairAIndex=found[0];hairADescendants=HairPoseSolver.HairADescendants(names,parents,hairAIndex).ToHashSet();
        if(hairADescendants.Count==0)throw new InvalidOperationException("Hair A has an unsupported descendant hierarchy; position lift refused.");
        var modelNames=modelBones.ToHashSet(StringComparer.Ordinal);
        hairAConnections=connections.Where(c=>hairADescendants.Contains(c.Body)).ToArray();
        if(!hairADescendants.Any(i=>modelNames.Contains(names[i]))&&hairAConnections.Length==0)
            throw new InvalidOperationException("Hair A is not verified in the active hair model or its partial attachment. Position lift refused.");
        // Propagation is limited to the exact hair-only subtree and the confirmed hair partial.
        for(int p=1;p<skeleton->PartialSkeletonCount;p++)if(p!=hairPartial&&skeleton->PartialSkeletons[p].ConnectedBoneIndex>=0&&hairADescendants.Contains(skeleton->PartialSkeletons[p].ConnectedParentBoneIndex))
            throw new InvalidOperationException("Hair A also attaches an unrelated partial skeleton. Position lift refused.");
        foreach(int b in hairADescendants)bodyIndices[names[b]]=b;
        var roots=hairAConnections.Select(c=>c.Hair).ToHashSet();
        foreach(int i in hairIndices.Values){int x=i,depth=0;while(x>=0&&!roots.Contains(x)){if(x>=hair->Skeleton->Bones.Length||++depth>hair->Skeleton->Bones.Length)throw new InvalidOperationException("Hair attachment hierarchy changed.");x=hair->Skeleton->ParentIndices[x];}if(x>=0)liftedHairIndices.Add(i);}
    }

    static Quaternion ReferenceRotation(hkaPose* pose,int index)
    {
        var ancestry=new List<Quaternion>();int count=pose->Skeleton->Bones.Length;
        if(pose->Skeleton->ReferencePose.Data==null||pose->Skeleton->ReferencePose.Length!=count)throw new InvalidOperationException("Reference rotations unavailable.");
        while(index>=0){if(index>=count||ancestry.Count>=128)throw new InvalidOperationException("Invalid reference ancestry.");var q=Rotation(pose->Skeleton->ReferencePose[index]);if(!Finite(q)||q.LengthSquared() is <.98f or >1.02f)throw new InvalidOperationException("Invalid reference rotation.");ancestry.Add(Quaternion.Normalize(q));index=pose->Skeleton->ParentIndices[index];}
        var result=Quaternion.Identity;for(int i=ancestry.Count-1;i>=0;i--)result=Quaternion.Normalize(result*ancestry[i]);return result;
    }
    void BindRedRoots(hkaPose* hair)
    {
        var names=Enumerable.Range(0,hair->Skeleton->Bones.Length).Select(i=>hair->Skeleton->Bones[i].Name.String??string.Empty).ToArray();
        var parents=Enumerable.Range(0,names.Length).Select(i=>(int)hair->Skeleton->ParentIndices[i]).ToArray();
        foreach(var chain in chains){string name=chain.NamedBones[0];if(!hairIndices.TryGetValue(name,out int root))throw new InvalidOperationException("Custom root not found.");var descendants=HairPoseSolver.HairOnlyDescendants(names,parents,root);
            if(descendants.Length==0||descendants.Any(i=>connections.Any(c=>c.Hair==i)||redDescendants.ContainsKey(i)))throw new InvalidOperationException("Custom root cannot safely propagate to its hair-only subtree. Try the full chain mode.");
            redRoots[root]=name;foreach(int idx in descendants)redDescendants[idx]=root;
        }
    }

    bool MovesWithHairA(hkaPose* hair,int index){
        var roots=hairAConnections.Select(c=>c.Hair).ToHashSet();int x=index,depth=0;
        while(x>=0&&!roots.Contains(x)){if(x>=hair->Skeleton->Bones.Length||++depth>hair->Skeleton->Bones.Length)return false;x=hair->Skeleton->ParentIndices[x];}
        return x>=0;
    }
    void BindParentSamples(hkaPose* body,hkaPose* hair,HairMeshClearance.Sample[] samples)
    {
        var wanted=samples.SelectMany(s=>s.Influences).Select(w=>w.Bone).Distinct(StringComparer.Ordinal).Take(129).ToHashSet(StringComparer.Ordinal);
        if(wanted.Count==0||wanted.Count>128)throw new InvalidOperationException("No bounded Hair A sample influence set; try manual lift.");
        var b=FindNames(body,wanted);var h=FindNames(hair,wanted);
        var bodyCache=new Dictionary<int,HairPoseSolver.PoseFrame>();var hairCache=new Dictionary<int,HairPoseSolver.PoseFrame>();
        foreach(var c in connections){try{hairCache[c.Hair]=Reference(body,c.Body,bodyCache,0);}catch(InvalidOperationException){}}
        var rest=new Dictionary<string,HairPoseSolver.PoseFrame>(StringComparer.Ordinal);
        foreach(var name in wanted){
            bool bb=b.TryGetValue(name,out int bi),hh=h.TryGetValue(name,out int hi);
            if(bb&&hh&&!connections.Any(c=>c.Body==bi&&c.Hair==hi))continue;
            try{
                if(bb){rest[name]=Reference(body,bi,bodyCache,0);sampleBodyIndices[name]=bi;if(hairADescendants.Contains(bi))affectedSampleNames.Add(name);}
                else if(hh){rest[name]=Reference(hair,hi,hairCache,0,true);sampleHairIndices[name]=hi;if(MovesWithHairA(hair,hi))affectedSampleNames.Add(name);}
            }catch(InvalidOperationException){/* Skip only samples missing a complete validated rest frame. */}
        }
        parentWeighted=HairMeshClearance.BindWeighted(samples,rest,affectedSampleNames);
        if(parentWeighted.Length<3)throw new InvalidOperationException($"No complete weighted Hair A sample set ({samples.Length} candidates, {affectedSampleNames.Count} moving influence names, {parentWeighted.Length} usable). Try manual lift.");
    }

    static Connection[] BindConnections(GameSkeleton* skeleton,int partial,hkaPose* body,hkaPose* hair)
    {
        var roots=new List<int>();
        for(int i=0;i<hair->Skeleton->Bones.Length;i++)
        {
            int parent=hair->Skeleton->ParentIndices[i];
            if(parent<0)roots.Add(i);
            else if(parent>=hair->Skeleton->Bones.Length||parent==i)
                throw new InvalidOperationException("The hair partial contains an unexpected parent hierarchy.");
        }
        if(roots.Count==1)
        {
            int h=skeleton->PartialSkeletons[partial].ConnectedBoneIndex;
            int b=skeleton->PartialSkeletons[partial].ConnectedParentBoneIndex;
            if(h==roots[0]&&b>=0&&b<body->Skeleton->Bones.Length)return [new(b,h)];
        }
        if(roots.Count==0||roots.Count>16)throw new InvalidOperationException("Could not verify hair-to-body pose connections.");
        var result=new List<Connection>();
        foreach(int h in roots)
        {
            var name=hair->Skeleton->Bones[h].Name.String;
            if(string.IsNullOrEmpty(name))continue;
            int match=-1;
            for(int b=0;b<body->Skeleton->Bones.Length;b++)
            {
                if(body->Skeleton->Bones[b].Name.String!=name)continue;
                if(match>=0)throw new InvalidOperationException("Ambiguous shared skeleton root.");
                match=b;
            }
            if(match>=0)result.Add(new(match,h));
        }
        if(result.Count!=roots.Count)throw new InvalidOperationException("Hair and body partials cannot be safely aligned.");
        return result.ToArray();
    }

    bool Connected(hkQsTransformf* body,hkQsTransformf* hair)
    {
        foreach(var c in connections)
        {
            var a=body[c.Body];var b=hair[c.Hair];
            if(!Valid(a)||!Valid(b)||Vector3.Distance(Position(a),Position(b))>.035f||
                Math.Abs(Quaternion.Dot(Rotation(a),Rotation(b)))<.90f)return false;
        }
        return connections.Length>0;
    }

    // Mesh mode alone uses reference transforms. Resolve only selected hair bones and the
    // body root(s) they connect to, including the minimum necessary ancestry. Stock reference
    // transforms must be finite unit-ish scale so the rigid local-envelope approximation is valid.
    Dictionary<string,HairPoseSolver.PoseFrame> ReferenceFrames(hkaPose* body,hkaPose* hair)
    {
        var bodyCache=new Dictionary<int,HairPoseSolver.PoseFrame>();var hairCache=new Dictionary<int,HairPoseSolver.PoseFrame>();
        foreach(var c in connections)hairCache[c.Hair]=Reference(body,c.Body,bodyCache,0);
        var output=new Dictionary<string,HairPoseSolver.PoseFrame>(StringComparer.Ordinal);
        foreach(var (name,index) in hairIndices)output[name]=Reference(hair,index,hairCache,0,true);
        if(hairALift is not null)foreach(var (name,index) in bodyIndices)if(hairADescendants.Contains(index))output[name]=Reference(body,index,bodyCache,0);
        return output;
    }

    static HairPoseSolver.PoseFrame Reference(hkaPose* pose,int index,Dictionary<int,HairPoseSolver.PoseFrame> cache,int depth,bool connectedOnly=false)
    {
        if(cache.TryGetValue(index,out var previous))return previous;
        int n=pose->Skeleton->Bones.Length;
        if(index<0||index>=n||depth>128||pose->Skeleton->ReferencePose.Data==null||pose->Skeleton->ReferencePose.Length!=n)
            throw new InvalidOperationException("Could not verify the hair reference pose.");
        var local=pose->Skeleton->ReferencePose[index];
        if(!Valid(local)||Vector3.Distance(Scale(local),Vector3.One)>.025f)
            throw new InvalidOperationException("The reference skeleton scale is not compatible with mesh envelopes.");
        var p=Position(local);var q=Rotation(local);
        int parent=pose->Skeleton->ParentIndices[index];
        HairPoseSolver.PoseFrame result;
        if(parent<0)
        {
            if(connectedOnly)throw new InvalidOperationException("An unconnected hair reference root was found.");
            result=new(p,q);
        }
        else
        {
            var up=Reference(pose,parent,cache,depth+1,connectedOnly);
            result=new(up.Position+Vector3.Transform(p,up.Rotation),Quaternion.Normalize(up.Rotation*q));
        }
        cache[index]=result;return result;
    }

    // No access through a cached pointer. Once the live object is acquired, all nested native
    // identities must still match exactly, including skeleton array addresses and bone counts.
    void Reacquire(out hkaPose* body,out hkaPose* hair,out hkQsTransformf* bodyModel,out hkQsTransformf* hairModel,bool checkConnections)
    {
        if(identity is not { } expected)throw new InvalidOperationException("No verified live pose.");
        Local(out nint actor,out var draw,out var skeleton,out int count);
        if(actor!=expected.Actor||(nint)draw!=expected.Draw||(nint)skeleton!=expected.Skeleton||
            (nint)skeleton->PartialSkeletons!=expected.Partials||count!=expected.Count)
            throw new InvalidOperationException("Character skeleton changed. Restart live preview.");
        // Check the pose and its skeleton addresses before invoking Havok synchronization.
        if((nint)skeleton->PartialSkeletons[0].GetHavokPose(0)!=expected.Body.Pose||
            (nint)skeleton->PartialSkeletons[hairPartial].GetHavokPose(0)!=expected.Hair.Pose)
            throw new InvalidOperationException("Character pose changed. Restart live preview.");
        var rawBody=skeleton->PartialSkeletons[0].GetHavokPose(0);
        var rawHair=skeleton->PartialSkeletons[hairPartial].GetHavokPose(0);
        if(rawBody==null||rawHair==null||(nint)rawBody!=expected.Body.Pose||(nint)rawHair!=expected.Hair.Pose||(nint)rawBody->Skeleton!=expected.Body.Skeleton||(nint)rawHair->Skeleton!=expected.Hair.Skeleton)
            throw new InvalidOperationException("Havok skeleton changed. Restart live preview.");
        if(!MatchesRaw(rawBody,expected.Body)||!MatchesRaw(rawHair,expected.Hair))throw new InvalidOperationException("Havok skeleton arrays changed. Restart live preview.");
        var nowBody=Pose(skeleton,0,out body,out bodyModel);
        var nowHair=Pose(skeleton,hairPartial,out hair,out hairModel);
        if(nowBody!=expected.Body||nowHair!=expected.Hair)throw new InvalidOperationException("Havok pose memory changed. Restart live preview.");
        foreach(var (name,index) in bodyIndices)
            if(body->Skeleton->Bones[index].Name.String!=name)throw new InvalidOperationException("Body bone layout changed.");
        foreach(var (name,index) in hairIndices)
            if(hair->Skeleton->Bones[index].Name.String!=name)throw new InvalidOperationException("Hair bone layout changed.");
        foreach(var (name,index) in sampleBodyIndices)if(body->Skeleton->Bones[index].Name.String!=name)throw new InvalidOperationException("Weighted body influence changed.");
        foreach(var (name,index) in sampleHairIndices)if(hair->Skeleton->Bones[index].Name.String!=name)throw new InvalidOperationException("Weighted hair influence changed.");
        if(checkConnections&&!Connected(bodyModel,hairModel))
            throw new InvalidOperationException("Hair and body model-space frames diverged. Live preview stopped.");
    }

    static bool MatchesRaw(hkaPose* pose,PoseIdentity expected)
    {
        if(pose==null||pose->Skeleton==null)return false;
        return (nint)pose->Skeleton->Bones.Data==expected.Bones && (nint)pose->Skeleton->ParentIndices.Data==expected.Parents &&
            pose->Skeleton->Bones.Length==expected.Count && pose->Skeleton->ParentIndices.Length==expected.Count;
    }

    void OnUpdate(IFramework _)
    {
        lock(gate)
        {
            if(!running||disposed)return;
            bool verified=false;
            try
            {
                long now=Environment.TickCount64;
                if(now>=nextValidation)
                {
                    nextValidation=now+1000;
                    if(stillValid!=null&&!stillValid())
                    {StopCore("Hair or collection changed. Live preview stopped.",false);return;}
                }
                if(usePostPhysics){
                    if(postError is not null){StopCore(postError,true);return;}
                    if(now-lastPost>4000){StopCore(callbacks==0?"No post-physics callback arrived. No post-physics edit is active.":"No safe framework-thread post-physics callback arrived. No edit is active.",true);}
                    return; // Resource/identity checks stay in the regular framework callback; never write here in post mode.
                }
                Reacquire(out var body,out var hair,out var bodyModel,out var hairModel,true);verified=true;
                Frame(body,hair,bodyModel,hairModel);
            }
            catch(Exception e)
            {
                log.Warning("Live hair preview stopped ({Type}).",e.GetType().Name);
                StopCore(e is InvalidOperationException or InvalidDataException?e.Message:"Live hair preview encountered an incompatible pose.",verified);
            }
        }
    }

    // No game object access off the known framework thread. Never retire a native hook
    // inside its own detour; failures retire at the next framework update.
    void OnPostPhysics()
    {
        if(!System.Threading.Monitor.TryEnter(gate))return;
        try{
            if(!running||disposed||!usePostPhysics||postError is not null)return;
            callbacks++;
            if(!framework.IsInFrameworkUpdateThread){skipped++;return;}
            try{
                if(remoteFrameAllowed is not null&&!remoteFrameAllowed()){lastPost=Environment.TickCount64;return;}
                Reacquire(out var body,out var hair,out var bodyModel,out var hairModel,true);
                Frame(body,hair,bodyModel,hairModel);
                lastPost=Environment.TickCount64;
            }catch(Exception e){
                postError=e is InvalidOperationException or InvalidDataException?e.Message:"Post-physics pose validation failed.";
                log.Warning("Post-physics hair preview stopped ({Type}).",e.GetType().Name);
            }
        }finally{System.Threading.Monitor.Exit(gate);}
    }

    void Frame(hkaPose* body,hkaPose* hair,hkQsTransformf* bodyModel,hkQsTransformf* hairModel)
    {
        if(hairALift is not null)FrameHairA(body,hair,bodyModel,hairModel);
        else FrameChain(hair,bodyModel,hairModel,settings,Quaternion.Identity);
        correctedProbe?.Sample(Environment.TickCount64);
    }
    void FrameChain(hkaPose* hair,hkQsTransformf* bodyModel,hkQsTransformf* hairModel,HairPoseSolver.Settings chainSettings,Quaternion counter)
    {
        var frames=new Dictionary<string,HairPoseSolver.PoseFrame>(StringComparer.Ordinal);
        foreach(var (name,index) in bodyIndices)
        {
            var f=bodyModel[index];if(!Valid(f))throw new InvalidOperationException("Body pose contains unsupported transforms.");
            var scale=envelopes!=null&&name is ("j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_kubi")?Scale(f):Vector3.One;
            if(!HairPoseSolver.SupportedScale(scale))throw new InvalidOperationException($"Unsupported body scale at {name}: {scale.X:F2}, {scale.Y:F2}, {scale.Z:F2}. Disable mesh clearance.");
            frames[name]=new HairPoseSolver.PoseFrame(Position(f),Rotation(f)){Scale=scale};
        }
        var actual=new Dictionary<string,hkQsTransformf>(StringComparer.Ordinal);
        var baseline=new Dictionary<string,hkQsTransformf>(StringComparer.Ordinal);
        foreach(var (name,index) in hairIndices)
        {
            var f=hairModel[index];if(!Valid(f))throw new InvalidOperationException("Hair pose contains unsupported transforms.");
            if(envelopes!=null&&!HairPoseSolver.SupportedScale(Scale(f)))throw new InvalidOperationException($"Unsupported hair scale at {name}: {Scale(f).X:F2}, {Scale(f).Y:F2}, {Scale(f).Z:F2}. Disable mesh clearance.");
            actual[name]=f;
            // Undo only the mathematical contribution we can prove we own. If the game or
            // another pose plugin changed the value, adopt that value as the new baseline.
            if(owned.TryGetValue(name,out var old)&&Near(f,old.Written))f=old.Original;
            baseline[name]=f;frames[name]=new HairPoseSolver.PoseFrame(Position(f),Rotation(f)){Scale=envelopes!=null?Scale(f):Vector3.One};
        }
        var solved=HairPoseSolver.Solve(frames,chains,chainSettings,envelopes);
        if(solved.Length>hairIndices.Count)throw new InvalidDataException("Too many corrective bone transforms.");
        var correction=solved.ToDictionary(c=>c.Name,StringComparer.Ordinal);
        if(correction.Keys.Any(n=>!hairIndices.ContainsKey(n)))throw new InvalidDataException("A solver result did not belong to the selected hair chain.");
        var writes=new List<FrameWrite>(hairIndices.Count);
        foreach(var (name,index) in hairIndices)
        {
            var from=baseline[name];var desired=from;
            if(correction.TryGetValue(name,out var c))
            {
                if(counter!=Quaternion.Identity&&chains.Any(ch=>ch.NamedBones[0]==name)){
                    Quaternion baseQ=Quaternion.Normalize(Rotation(from));var counterQ=Quaternion.Normalize(counter*c.Rotation);float a=2*MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(baseQ,counterQ)),0,1));float limit=chainSettings.MaxRotationDegrees*MathF.PI/180f;
                    if(a>limit&&a>1e-5f)counterQ=Quaternion.Normalize(Quaternion.Slerp(baseQ,counterQ,limit/a));c=c with{Rotation=counterQ};
                }
                if(!Finite(c.Position)||!Finite(c.Rotation)||c.Rotation.LengthSquared() is <.99f or >1.01f||
                    Vector3.Distance(c.Position,Position(from))>(chainSettings.BackHug?.405f:.26f)||
                    Math.Abs(Quaternion.Dot(c.Rotation,Rotation(from)))<(chainSettings.BackHug?.63f:.70f))
                    throw new InvalidDataException("A live hair correction exceeded its safe pose bounds.");
                desired.Translation.X=c.Position.X;desired.Translation.Y=c.Position.Y;desired.Translation.Z=c.Position.Z;
                var q=Quaternion.Normalize(c.Rotation);
                desired.Rotation.X=q.X;desired.Rotation.Y=q.Y;desired.Rotation.Z=q.Z;desired.Rotation.W=q.W;
            }
            if(!Valid(desired))throw new InvalidDataException("A corrective transform was not finite.");
            writes.Add(new(name,index,actual[name],from,desired));
        }
        // Validate every planned transformation before any write. DontPropagate keeps all
        // unrelated model-space child transforms intact; the solver supplies absolute targets.
        foreach(var w in writes)
        {
            if(!Near(w.Current,w.Desired))
            {
                VerifyRemoteActor();
                var dest=hair->AccessBoneModelSpace(w.Index,hkaPose.PropagateOrNot.DontPropagate);
                if(dest==null||!Near(*dest,w.Current))throw new InvalidOperationException("A hair transform changed during the update.");
                // Record prior to native assignment so failure cleanup never blindly overwrites.
                owned[w.Name]=new(w.Baseline,w.Desired);
                WriteTransform(dest,w.Desired);
                if(!Near(*dest,w.Desired))throw new InvalidOperationException("Hair pose write did not persist at the selected update stage.");
            }
            if(!Near(w.Baseline,w.Desired))owned[w.Name]=new(w.Baseline,w.Desired);
            else owned.Remove(w.Name);
        }
        correctedBones=owned.Count;
        float displacement=owned.Count==0?0:owned.Values.Max(x=>Vector3.Distance(Position(x.Original),Position(x.Written)))*100f;
        float turn=owned.Count==0?0:owned.Values.Max(x=>2*MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(Rotation(x.Original)),Quaternion.Normalize(Rotation(x.Written)))),0,1))*180f/MathF.PI);
        var stage=usePostPhysics?"Post-physics":"Framework";
        status=correctedBones==0?$"{stage}: no safe correction proposed.":$"{stage}: {correctedBones} named bones, max move {displacement:F1} cm / {turn:F1} deg. Rendering not verified.";
    }

    static hkQsTransformf WithOffset(hkQsTransformf t,Vector3 offset)
    {t.Translation.X+=offset.X;t.Translation.Y+=offset.Y;t.Translation.Z+=offset.Z;return t;}
    void WriteParentPosition(hkaPose* pose,int index,hkQsTransformf current,hkQsTransformf desired)
    {
        if(Near(current,desired))return;
        VerifyRemoteActor();
        var dest=pose->AccessBoneModelSpace(index,hkaPose.PropagateOrNot.Propagate);
        if(dest==null||!Near(*dest,current))throw new InvalidOperationException("Hair A transform changed during position update.");
        dest->Translation.X=desired.Translation.X;dest->Translation.Y=desired.Translation.Y;dest->Translation.Z=desired.Translation.Z;
        if(!Near(*dest,desired))throw new InvalidOperationException("Hair A translation did not persist at this update stage.");
    }
    // Undo an owned propagated rotation when building the next frame's clearance samples.
    // Never infer ownership if the actual root changed since the previous callback.
    hkQsTransformf UndoRedTransform(int index,hkQsTransformf actual,hkQsTransformf* model)
    {
        if(!redDescendants.TryGetValue(index,out int root)||!redRoots.TryGetValue(root,out string? name)||!owned.TryGetValue(name,out var old)||!Near(model[root],old.Written))return actual;
        if(index==root)return old.Original;
        var undo=Quaternion.Normalize(Rotation(old.Original)*Quaternion.Conjugate(Quaternion.Normalize(Rotation(old.Written))));
        var point=Position(old.Original)+Vector3.Transform(Position(actual)-Position(old.Written),undo);var q=Quaternion.Normalize(undo*Rotation(actual));
        actual.Translation.X=point.X;actual.Translation.Y=point.Y;actual.Translation.Z=point.Z;actual.Rotation.X=q.X;actual.Rotation.Y=q.Y;actual.Rotation.Z=q.Z;actual.Rotation.W=q.W;return actual;
    }
    void FrameRedOnly(hkaPose* hair,hkQsTransformf* model,float degrees)
    {
        foreach(var (index,name) in redRoots){
            var current=model[index];if(!Valid(current))throw new InvalidOperationException("Custom hair root transform is invalid.");
            var baseline=owned.TryGetValue(name,out var prior)&&Near(current,prior.Written)?prior.Original:current;
            var desired=baseline;Quaternion q=HairPoseSolver.ApplyRedAxis(Rotation(baseline),degrees);
            desired.Rotation.X=q.X;desired.Rotation.Y=q.Y;desired.Rotation.Z=q.Z;desired.Rotation.W=q.W;
            if(!Valid(desired)||Math.Abs(Quaternion.Dot(Rotation(desired),Rotation(baseline)))<.63f)throw new InvalidOperationException("Red-axis correction exceeds its rotation bound.");
            if(!Near(current,desired)){VerifyRemoteActor();var dest=hair->AccessBoneModelSpace(index,hkaPose.PropagateOrNot.Propagate);if(dest==null||!Near(*dest,current))throw new InvalidOperationException("Custom hair root changed during red-axis update.");owned[name]=new(baseline,desired);dest->Rotation=desired.Rotation;if(!Near(*dest,desired))throw new InvalidOperationException("Red-axis rotation did not persist.");}
            if(Near(baseline,desired))owned.Remove(name);else owned[name]=new(baseline,desired);
        }
        correctedBones=owned.Count;
    }

    // Explicit local-only diagnostic. No native transforms are written.
    static float?[] ProbeTransform(hkQsTransformf t)
    {
        float? N(float x)=>float.IsFinite(x)?x:null;
        return [N(t.Translation.X),N(t.Translation.Y),N(t.Translation.Z),N(t.Rotation.X),N(t.Rotation.Y),N(t.Rotation.Z),N(t.Rotation.W),N(t.Scale.X),N(t.Scale.Y),N(t.Scale.Z)];
    }
    internal HairNativeProbeData.Bone[] ReadNativeProbe(ushort expectedIndex,ulong expectedId,IReadOnlySet<string> modelNames,bool corrected=false)
    {
        lock(gate){
            if(disposed||remote||running!=corrected||!framework.IsInFrameworkUpdateThread||!client.IsLoggedIn||client.IsGPosing)
                throw new InvalidOperationException("Capture source changed or your local character is not available outside GPose.");
            if(corrected){
                if(correctedProbe is null||expectedIndex!=playerIndex||expectedId!=objectId)
                    throw new InvalidOperationException("Corrected capture is no longer attached to this local solver session.");
                // Re-read synchronized model space after the live solver has finished.
                // The exact bound local body/hair identity must still match.
                Reacquire(out _,out _,out _,out _,true);
            }
            var player=objects.LocalPlayer;
            if(player is null||player.Address==0||player.ObjectIndex!=expectedIndex||(ulong)player.GameObjectId!=expectedId)
                throw new InvalidOperationException("Local character changed during probe.");
            var draw=((Character*)player.Address)->GetCharacterBase();
            if(draw==null||!draw->IsVisible||draw->GetModelType()!=CharacterBase.ModelType.Human)
                throw new InvalidOperationException("The local human draw object is not visible.");
            var skeleton=draw->Skeleton;
            if(skeleton==null||skeleton->PartialSkeletons==null||skeleton->PartialSkeletonCount is <2 or >MaxPartials||(nint)skeleton->Owner!=(nint)draw)
                throw new InvalidOperationException("Local skeleton is not ready.");
            var bodyWanted=BodyNames.Append("j_kami_a").Append("j_kami_b").Append("j_ude_a_l").Append("j_ude_a_r").ToHashSet(StringComparer.Ordinal);

            var output=new List<HairNativeProbeData.Bone>();
            void Append(string part,hkaPose* pose,hkQsTransformf* model,Dictionary<string,int> found){
                int count=pose->Skeleton->Bones.Length;
                if(pose->Skeleton->ReferencePose.Data==null||pose->Skeleton->ReferencePose.Length!=count)
                    throw new InvalidOperationException("Reference transforms unavailable.");
                foreach(var (name,index) in found.OrderBy(k=>k.Key,StringComparer.Ordinal)){
                    int parent=pose->Skeleton->ParentIndices[index];
                    if(parent< -1||parent>=count)throw new InvalidOperationException("Invalid bone parent.");
                    output.Add(new(part,name,parent<0?"":pose->Skeleton->Bones[parent].Name.String??"",ProbeTransform(model[index]),ProbeTransform(pose->Skeleton->ReferencePose[index]),parent<0?null:ProbeTransform(model[parent])));
                }
            }
            Pose(skeleton,0,out var body,out var bodyModel);var b=FindNames(body,bodyWanted);
            if(!b.ContainsKey("j_kao")||!b.ContainsKey("j_kami_a"))throw new InvalidOperationException("The base head/Hair A is missing.");
            Append("body",body,bodyModel,b);
            var bodyBoneNames=Enumerable.Range(0,body->Skeleton->Bones.Length).Select(i=>body->Skeleton->Bones[i].Name.String??string.Empty).ToHashSet(StringComparer.Ordinal);
            var modelOnly=modelNames.Where(n=>!bodyBoneNames.Contains(n)).ToHashSet(StringComparer.Ordinal);
            if(modelOnly.Count==0)throw new InvalidOperationException("This hair model has no uniquely identifiable hair partial bones.");
            int matches=0;
            for(int part=1;part<skeleton->PartialSkeletonCount;part++){
                if(skeleton->PartialSkeletons[part].GetHavokPose(0)==null)continue;
                hkaPose* hair;hkQsTransformf* model;
                try{Pose(skeleton,part,out hair,out model);}catch(InvalidOperationException){continue;}
                var h=FindNames(hair,modelOnly);
                if(h.Count==0)continue;
                if(corrected&&part!=hairPartial)throw new InvalidOperationException("Corrected hair partial changed during probe.");
                if(++matches!=1)throw new InvalidOperationException("Ambiguous matching hair partial.");
                if(hair->Skeleton->Bones.Length>HairNativeProbeData.MaxHairBones)throw new InvalidOperationException("Hair partial exceeds the diagnostic bone limit.");
                var all=Enumerable.Range(0,hair->Skeleton->Bones.Length).Select(i=>hair->Skeleton->Bones[i].Name.String??string.Empty).Where(n=>n.Length is >0 and <=96).ToHashSet(StringComparer.Ordinal);
                if(all.Count!=hair->Skeleton->Bones.Length)throw new InvalidOperationException("Hair partial has ambiguous or unsupported bone names.");
                Append("hair",hair,model,FindNames(hair,all));
            }
            if(matches!=1)throw new InvalidOperationException("No uniquely matching hair partial found; redraw and retry.");
            return output.ToArray();
        }
    }
    public bool BeginCalibration(string label,HairCalibrationCapture.Asset assets)
    {
        lock(gate){
            if(remote||!running||!usePostPhysics||hairALift is not {Auto:true,BodyRelative:true,Combine:true,RedOnly:true} lift||neutralHead is not { } head||neutralTorso is not { } torso)
                return false;
            return calibration.Begin(label,new(assets,settings,lift,chains,head,torso),Environment.TickCount64);
        }
    }
    public void CancelCalibration(){lock(gate)calibration.Abort("Capture cancelled; earlier completed clips kept.");}
    public void ClearCalibration(){lock(gate)calibration.Clear();}
    public byte[] ExportCalibration(){lock(gate)return calibration.Export();}

    sealed record CalibrationInput(long At,Dictionary<string,HairCalibrationCapture.Pose> Baseline);
    static HairCalibrationCapture.Pose CalibrationPose(hkQsTransformf f){
        if(!Valid(f))throw new InvalidOperationException("Invalid capture transform.");
        return HairCalibrationCapture.Pose.From(new HairPoseSolver.PoseFrame(Position(f),Rotation(f)){Scale=Scale(f)});
    }
    // Same-frame baseline, with only proven owned lift/rotation removed.
    // Read all selected chain bones even if a bone has no mesh sample influence.
    // Nothing is allocated or read on normal frames without active capture.
    CalibrationInput? PrepareCalibration(hkQsTransformf* body,hkQsTransformf* hair,hkQsTransformf baseline,Vector3 prior)
    {
        if(remote||!calibration.Active)return null;
        long now=Environment.TickCount64;
        if(!calibration.WantsFrame(now))return null;
        try{
            var input=new Dictionary<string,HairCalibrationCapture.Pose>(StringComparer.Ordinal);
            foreach(string name in BodyNames)if(bodyIndices.TryGetValue(name,out int i))input.Add(name,CalibrationPose(body[i]));
            input.Add("j_kami_a",CalibrationPose(baseline));
            foreach(var (name,index) in hairIndices.OrderBy(p=>p.Key,StringComparer.Ordinal)){
                var original=UndoRedTransform(index,hair[index],hair);
                if(liftedHairIndices.Contains(index))original=WithOffset(original,-prior);
                input.Add(name,CalibrationPose(original));
            }
            return new(now,input);
        }catch{calibration.Abort("Could not verify the capture baseline. Earlier clips kept; retry with correction running.");return null;}
    }
    // Capture only after the existing verified writes completed. Errors never
    // change the local solver or its ownership/restoration decisions.
    void CaptureCalibration(CalibrationInput? input,Vector3 offset,float angle,int sampleCount)
    {
        if(input is null||remote||!calibration.Active)return;
        try{
            Reacquire(out _,out _,out var body,out var hair,true);
            var records=new List<HairCalibrationCapture.Bone>();
            foreach(string name in BodyNames)if(bodyIndices.TryGetValue(name,out int i))
                records.Add(new(name,input.Baseline[name],CalibrationPose(body[i])));
            records.Add(new("j_kami_a",input.Baseline["j_kami_a"],CalibrationPose(body[hairAIndex])));
            foreach(var (name,index) in hairIndices.OrderBy(p=>p.Key,StringComparer.Ordinal))
                records.Add(new(name,input.Baseline[name],CalibrationPose(hair[index])));
            calibration.Add(input.At,settings,hairALift!,offset,angle,sampleCount,records.ToArray());
        }catch{calibration.Abort("Could not verify the corrected capture sample. Earlier clips kept; retry with correction running.");}
    }
    void FrameHairA(hkaPose* body,hkaPose* hair,hkQsTransformf* bodyModel,hkQsTransformf* hairModel)
    {
        var current=bodyModel[hairAIndex];if(!Valid(current))throw new InvalidOperationException("Hair A transform is invalid.");
        var mode=hairALift!;
        foreach(var name in owned.Keys.ToArray())if(!hairIndices.TryGetValue(name,out int index)||!Near(hairModel[index],owned[name].Written))owned.Remove(name);
        var baseline=hairAOwned is { } own&&Near(current,own.Written)?own.Original:current;
        Vector3 prior=Position(current)-Position(baseline);
        var captureInput=PrepareCalibration(bodyModel,hairModel,baseline,prior);
        var frames=new Dictionary<string,HairPoseSolver.PoseFrame>(StringComparer.Ordinal);
        foreach(var (name,index) in bodyIndices){var f=bodyModel[index];if(!Valid(f))throw new InvalidOperationException("Body pose contains unsupported transforms.");var affected=hairADescendants.Contains(index);var scale=hairALift!.Auto&&(affected||name is "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_kubi")?Scale(f):Vector3.One;if(!HairPoseSolver.SupportedScale(scale))throw new InvalidOperationException("Unsupported scaling for automatic Hair A lift; try manual lift.");frames[name]=new HairPoseSolver.PoseFrame(Position(f)-(affected?prior:Vector3.Zero),Rotation(f)){Scale=scale};}
        foreach(var (name,index) in hairIndices)if(liftedHairIndices.Contains(index)){var f=mode.RedOnly?UndoRedTransform(index,hairModel[index],hairModel):hairModel[index];if(!Valid(f)||hairALift!.Auto&&!HairPoseSolver.SupportedScale(Scale(f)))throw new InvalidOperationException("Unsupported hair transform for automatic lift.");frames[name]=new HairPoseSolver.PoseFrame(Position(f)-prior,Rotation(f)){Scale=hairALift!.Auto?Scale(f):Vector3.One};}
        if(mode.Auto){
            foreach(var (name,index) in sampleBodyIndices){var f=bodyModel[index];if(Valid(f)&&HairPoseSolver.SupportedScale(Scale(f)))frames[name]=new HairPoseSolver.PoseFrame(Position(f)-(affectedSampleNames.Contains(name)?prior:Vector3.Zero),Rotation(f)){Scale=Scale(f)};}
            foreach(var (name,index) in sampleHairIndices){var f=mode.RedOnly?UndoRedTransform(index,hairModel[index],hairModel):hairModel[index];if(!mode.RedOnly&&owned.TryGetValue(name,out var old)&&Near(f,old.Written))f=old.Original;if(Valid(f)&&HairPoseSolver.SupportedScale(Scale(f)))frames[name]=new HairPoseSolver.PoseFrame(Position(f)-(affectedSampleNames.Contains(name)?prior:Vector3.Zero),Rotation(f)){Scale=Scale(f)};}
        }
        var points=mode.Auto?HairMeshClearance.SkinWeighted(parentWeighted,frames):[];
        var offset=HairPoseSolver.HairALiftWeighted(frames,chains,settings,mode,points)??throw new InvalidOperationException($"Unable to calculate weighted Hair A lift ({points.Length} valid posed samples). Try manual lift.");
        if(!Finite(offset)||offset.LengthSquared()>.451f*.451f)throw new InvalidDataException("Hair A lift exceeded the movement bound.");
        // Filter only the additive correction in a torso-relative coordinate frame. The native
        // animation remains unfiltered, and the original ownership/restore logic is unchanged.
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        float elapsed=motionTick==0?0:(float)System.Diagnostics.Stopwatch.GetElapsedTime(motionTick,now).TotalSeconds;
        motionTick=now;
        Quaternion basis=mode.BodyRelative&&frames.TryGetValue("j_sebo_c",out var torso)?Quaternion.Normalize(torso.Rotation):Quaternion.Identity;
        Vector3 localTarget=Vector3.Transform(offset,Quaternion.Conjugate(basis));
        bool urgent=false;
        if(mode.Auto&&settings.SmoothingSeconds>0&&elapsed<=.30f&&smoothedLift is Vector3 previous){
            var previousWorld=Vector3.Transform(previous,basis);
            float? previousResidual=HairPoseSolver.HairALiftResidual(frames,chains,settings,points,previousWorld);
            float? targetResidual=HairPoseSolver.HairALiftResidual(frames,chains,settings,points,offset);
            if(previousResidual is float pr&&targetResidual is float tr){
                urgent=pr>tr+.015f;
                if(HairMotionFilter.KeepCandidate(previous,localTarget,pr,tr,mode.Amount))localTarget=previous;
            }
        }
        smoothedLift=HairMotionFilter.Offset(smoothedLift,localTarget,elapsed,settings.SmoothingSeconds,settings.IdleDeadband,mode.Amount,urgent);
        offset=Vector3.Transform(smoothedLift.Value,basis);
        var desired=WithOffset(baseline,offset);
        Vector3 delta=Position(desired)-Position(current);
        var writes=new List<(int Index,hkQsTransformf Current,hkQsTransformf Original,hkQsTransformf Desired)>();
        foreach(var c in hairAConnections){var actual=hairModel[c.Hair];var original=hairARootOwned.TryGetValue(c.Hair,out var prev)&&Near(actual,prev.Written)?prev.Original:actual;var target=WithOffset(actual,delta);if(!Valid(actual)||!Valid(target))throw new InvalidOperationException("Hair A attached root contains invalid data.");writes.Add((c.Hair,actual,original,target));}
        if(!Valid(desired))throw new InvalidOperationException("Hair A desired position is invalid.");
        hairAOwned=Near(baseline,desired)?null:new(baseline,desired);
        WriteParentPosition(body,hairAIndex,current,desired);
        foreach(var w in writes){if(!Near(w.Original,w.Desired))hairARootOwned[w.Index]=new(w.Original,w.Desired);else hairARootOwned.Remove(w.Index);WriteParentPosition(hair,w.Index,w.Current,w.Desired);}
        int parentCount=hairAOwned is null?0:1;
        string stage=usePostPhysics?"Post-physics":"Framework";
        if(mode.Combine){
            // Propagated parent changes translate already-owned custom-chain transforms by the same delta.
            foreach(var name in owned.Keys.ToArray())if(hairIndices.TryGetValue(name,out var ix)&&liftedHairIndices.Contains(ix)){var o=owned[name];owned[name]=new(WithOffset(o.Original,delta),WithOffset(o.Written,delta));}
            Reacquire(out _,out var syncedHair,out var syncedBody,out var syncedHairModel,true);
            if(mode.RedOnly){
                float angle=HairPoseSolver.RedAxisHeadTurn(frames,chains,neutralHead!.Value,neutralTorso!.Value,Math.Clamp(mode.ChainStrength,.1f,1f),Math.Clamp(mode.ChainRotation,0,100f),mode.ReverseRed,mode.SuppressProne)??throw new InvalidOperationException("Unable to resolve head turn relative to the posed torso.");
                bool fading=mode.SuppressProne&&frames.TryGetValue("j_sebo_c",out var fadeUpper)&&frames.TryGetValue("j_sebo_b",out var fadeLower)&&HairPoseSolver.UprightChainFactor(fadeUpper.Position-fadeLower.Position)<.2f;
                smoothedRed=HairMotionFilter.Angle(smoothedRed,angle,elapsed,settings.SmoothingSeconds,settings.IdleDeadband*200f,mode.ChainRotation,fading);
                angle=smoothedRed.Value;
                FrameRedOnly(syncedHair,syncedHairModel,angle);
                CaptureCalibration(captureInput,offset,angle,points.Length);
                if(captureBroadcast&&!remote)SampleBroadcast(offset,angle);
                correctedBones+=parentCount;status=$"{stage}: Hair A {offset.Length()*100f:F1} cm ({(mode.Auto?$"auto, {points.Length} samples":"manual")}); local red/X {angle:+0.0;-0.0;0.0} deg, {owned.Count} root(s).";return;
            }
            float poseFactor=mode.SuppressProne&&frames.TryGetValue("j_sebo_c",out var upperFrame)&&frames.TryGetValue("j_sebo_b",out var lowerFrame)?HairPoseSolver.UprightChainFactor(upperFrame.Position-lowerFrame.Position):1;
            var chainSettings=settings with{Strength=Math.Clamp(mode.ChainStrength,.1f,1f)*poseFactor,MaxRootTranslation=Math.Clamp(mode.ChainMove*.45f,0,.09f),MaxChildTranslation=Math.Clamp(mode.ChainMove,0,.20f),MaxRotationDegrees=Math.Clamp(mode.ChainRotation,0,100f),TranslateRoot=true,Rotate=true,FollowAnchors=true,BackHug=true};
            Quaternion twist=Quaternion.Identity;
            if(neutralHead is { } hRest&&neutralTorso is { } tRest&&frames.TryGetValue("j_kao",out var hNow)&&frames.TryGetValue("j_sebo_c",out var tNow)&&frames.TryGetValue("j_sebo_b",out var lower))twist=HairPoseSolver.CounterHeadTwist(hNow,hRest,tNow,tRest,tNow.Position-lower.Position,chainSettings.Strength,chainSettings.MaxRotationDegrees);
            FrameChain(syncedHair,syncedBody,syncedHairModel,chainSettings,twist);
            int chainCount=correctedBones;correctedBones=parentCount+chainCount;
            status=$"{stage}: Hair A {offset.Length()*100f:F1} cm ({(mode.Auto?$"auto, {points.Length} samples":"manual")}) + {chainCount} custom chain bone(s).";
        }else{correctedBones=parentCount;status=$"{stage}: Hair A position-only {offset.Length()*100f:F1} cm ({(mode.Auto?$"auto, {points.Length} samples":"manual")}); no custom chain rotation.";}
    }
    // Managed export snapshot: native correction itself is unchanged, and no local LivePose state is edited.
    public void SetBroadcastCapture(bool enabled)
    {
        lock(gate){captureBroadcast=enabled&&!remote;if(!captureBroadcast){broadcastFrame=null;nextBroadcastSample=0;}}
    }
    public HairBoneSyncFrame? GetBroadcastFrame()
    {
        lock(gate)return running&&!remote&&hairALift is { Auto:true,BodyRelative:true,Combine:true,RedOnly:true }
            &&broadcastFrame is { } frame&&Environment.TickCount64-frame.SampledAt<=750?frame:null;
    }
    void SampleBroadcast(Vector3 offset,float angle)
    {
        long now=Environment.TickCount64;if(now<nextBroadcastSample)return;nextBroadcastSample=now+200;
        try{
            if(hairALift is not { Auto:true,BodyRelative:true,Combine:true,RedOnly:true }||identity is not { } expected){broadcastFrame=null;return;}
            var player=ResolvePlayer();if(player.Address!=expected.Actor){broadcastFrame=null;return;}
            var character=(Character*)player.Address;
            ushort main=character->Timeline.TimelineSequencer.GetSlotTimeline(0),upper=character->Timeline.TimelineSequencer.GetSlotTimeline(1);
            // Verified base Hair A and verified custom roots only; no feet, body, face, scale or IK corrections.
            var edits=new List<HairBoneBroadcastOffset>();
            if(hairAOwned is not null)edits.Add(new("j_kami_a",0,offset,0));
            foreach(var (index,name) in redRoots)if(owned.ContainsKey(name))
                edits.Add(new(name,hairPartial,Vector3.Zero,angle));
            broadcastFrame=new(objectId,main,upper,now,edits.ToArray());
        }catch{broadcastFrame=null;} // Never let an optional transport interfere with local rendering.
    }
    void RestoreHairA(hkaPose* body,hkaPose* hair,hkQsTransformf* bodyModel,hkQsTransformf* hairModel)
    {
        if(hairAOwned is not { } last||!Near(bodyModel[hairAIndex],last.Written)||hairARootOwned.Any(p=>!Near(hairModel[p.Key],p.Value.Written)))return;
        WriteParentPosition(body,hairAIndex,last.Written,last.Original);
        foreach(var (index,root) in hairARootOwned)WriteParentPosition(hair,index,root.Written,root.Original);
    }

    static Vector3 Position(hkQsTransformf t)=>new(t.Translation.X,t.Translation.Y,t.Translation.Z);
    static Vector3 Scale(hkQsTransformf t)=>new(t.Scale.X,t.Scale.Y,t.Scale.Z);
    static Quaternion Rotation(hkQsTransformf t)=>new(t.Rotation.X,t.Rotation.Y,t.Rotation.Z,t.Rotation.W);
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    static bool Finite(Quaternion q)=>float.IsFinite(q.X)&&float.IsFinite(q.Y)&&float.IsFinite(q.Z)&&float.IsFinite(q.W);
    static bool Valid(hkQsTransformf t)
    {
        var s=Scale(t);var q=Rotation(t);
        return Finite(Position(t))&&Position(t).LengthSquared()<100f&&Finite(s)&&s.X is >.001f and <20f&&s.Y is >.001f and <20f&&s.Z is >.001f and <20f&&
            Finite(q)&&q.LengthSquared() is >.98f and <1.02f&&float.IsFinite(t.Translation.W)&&float.IsFinite(t.Scale.W);
    }
    static void WriteTransform(hkQsTransformf* dest,hkQsTransformf value)
    {
        dest->Translation.X=value.Translation.X;dest->Translation.Y=value.Translation.Y;dest->Translation.Z=value.Translation.Z;
        dest->Rotation=value.Rotation;
    }
    static bool Near(hkQsTransformf a,hkQsTransformf b)
        =>Valid(a)&&Valid(b)&&Vector3.DistanceSquared(Position(a),Position(b))<4e-10f&&Vector3.DistanceSquared(Scale(a),Scale(b))<4e-10f&&
            Math.Abs(a.Translation.W-b.Translation.W)<1e-5f&&Math.Abs(a.Scale.W-b.Scale.W)<1e-5f&&
            1-Math.Abs(Quaternion.Dot(Quaternion.Normalize(Rotation(a)),Quaternion.Normalize(Rotation(b))))<1e-6f;

    public void Stop()
    {
        lock(gate)StopCore("Live preview is off.",framework.IsInFrameworkUpdateThread);
    }

    void StopCore(string message,bool restore)
    {
        calibration.Abort("Live correction stopped or appearance changed; earlier completed clips kept.");
        correctedProbe?.Abort("Live correction stopped or appearance changed; earlier probes kept.");correctedProbe=null;
        if(running)framework.Update-=OnUpdate;
        running=false;
        // Only unregister this session; the dispatcher retires its single hook outside the detour.
        physicsRegistration?.Dispose();physicsRegistration=null;
        usePostPhysics=false;postError=null;
        if(restore&&(owned.Count>0||hairAOwned is not null)&&framework.IsInFrameworkUpdateThread)
        {
            try
            {
                if(stillValid==null||stillValid())
                {
                    Reacquire(out var body,out var hair,out var bodyModel,out var model,false);
                    foreach(var (name,old) in owned)
                    {
                        if(!hairIndices.TryGetValue(name,out int index)||!Near(model[index],old.Written))continue;
                        VerifyRemoteActor();
                        var dest=hair->AccessBoneModelSpace(index,redRoots.ContainsKey(index)?hkaPose.PropagateOrNot.Propagate:hkaPose.PropagateOrNot.DontPropagate);
                        if(dest!=null&&Near(*dest,old.Written))WriteTransform(dest,old.Original);
                    }
                    if(hairALift is not null)RestoreHairA(body,hair,bodyModel,model);
                }
            }catch(Exception e){log.Warning("Live hair restoration skipped ({Type}); the game will refresh its pose.",e.GetType().Name);}
        }
        smoothedLift=null;smoothedRed=null;motionTick=0;broadcastFrame=null;nextBroadcastSample=0;
        identity=null;hairPartial=-1;connections=[];bodyIndices.Clear();hairIndices.Clear();
        chains=[];envelopes=null;stillValid=null;remoteActorAllowed=null;remoteFrameAllowed=null;owned.Clear();hairALift=null;hairAIndex=-1;hairADescendants.Clear();liftedHairIndices.Clear();hairAConnections=[];hairAOwned=null;hairARootOwned.Clear();sampleBodyIndices.Clear();sampleHairIndices.Clear();affectedSampleNames.Clear();parentWeighted=[];neutralHead=neutralTorso=null;redRoots.Clear();redDescendants.Clear();correctedBones=0;status=message;
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            StopCore("Live preview is off.",framework.IsInFrameworkUpdateThread);
            disposed=true;
        }
    }
}
