using System.Numerics;
using System.Security.Cryptography;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using JamsOverlayTool;

namespace JTweaks.Hair;

internal sealed partial class HairWindow : IDisposable
{
    const string Tag="XIVKit.HairCollision.PrivatePreview";
    const int Priority=100020;
    readonly IFramework framework;
    readonly IObjectTable objects;
    readonly IClientState client;
    readonly IDataManager data;
    readonly IPluginLog log;
    readonly HairLivePreview live;
    readonly HairPhysicsDispatcher dispatcher;
    readonly HairSyncTransport sync,hybridSync;
    readonly HairHybridReceiver hybridReceiver;
    readonly HairPatchInstaller patchInstaller;
    readonly HairBoneBroadcastTransport boneSync;
    readonly IDalamudPluginInterface pluginInterface;
    readonly ICallGateSubscriber<bool> enabled;
    readonly ICallGateSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]> resources;
    readonly ICallGateSubscriber<int,(bool ObjectValid,bool IndividualSet,(Guid Id,string Name) EffectiveCollection)> collection;
    readonly ICallGateSubscriber<byte,(Guid Id,string Name)?> getCollection;
    readonly ICallGateSubscriber<string,string> resolve;
    readonly ICallGateSubscriber<string,int,string> resolveRemote;
    readonly ICallGateSubscriber<string,Guid,Dictionary<string,string>,string,int,int> add;
    readonly ICallGateSubscriber<string,Guid,int,int> remove;
    readonly ICallGateSubscriber<int,int,object> redraw;
    readonly FileDialogManager dialogs=new();
    readonly CancellationTokenSource lifetime=new();
    readonly string workspace;
    readonly string preferencePath;
    HairPreferences? savedPreferences;
    HairPreferences pendingPreferences;
    long preferenceSaveAt;
    bool open,busy,disposed,requested,patchPaused,continuous=true,followBack,lowerBack=true;
    readonly HairAutoGate<Snapshot> autoGate=new();
    long nextAutoCheck,startedAt;
    int generation;
    bool lastStarted;
    float radius=HairCollision.DefaultRadius,padding=HairCollision.DefaultPadding,backHold=6f;
    float liveStrength=.55f,liveClearance=.115f,liveRoot=.06f,liveChild=.16f,liveTurn=35f,liveDrapeClearance=.105f,liveDrapeStrength=.85f,liveUpperExtra=0f,liveHairALift=.20f,liveCombinedStrength=.60f,liveCombinedMove=.08f,liveCombinedTurn=75f;
    float liveSmooth=.16f,liveIdleDeadband=.008f;
    bool liveTranslateRoot=true,liveRotate=true,liveFollowAnchors=true,liveMesh=false,livePostPhysics=false,liveBackHug=false,liveHairA=false,liveHairAAuto=true,liveHairABack=true,liveHairACombine=false,liveRedOnly=true,liveReverseRed=false,liveSuppressProne=true;
    bool segmentCapsules,widerSwing,reduceAnimationPull,lighterHair,moreSolverPasses,releaseFixedLength,pinExistingAnchor,drapeWeights;
    float drapeAmount=.20f;
    string status="Scan your current hairstyle.";
    string[] variantNotes=[];
    int calibrationLabel;
    string calibrationMessage="";
    record Snapshot(ushort Player,ulong ObjectId,Guid Collection,string Hair,string Body,string Model,string HairSource,string BodySource,string ModelSource);
    record Scan(Snapshot Snapshot,HairCollision.Summary Summary,string HairHash,string BodyHash,string ModelHash,string ReferenceHash,bool StockBody,HairPoseSolver.Chain[] LiveChains,HairMeshClearance.Sample[] MeshSamples,string[] ModelBones,HairMeshClearance.Sample[] ParentSamples,string? MeshError,string? ParentSampleError);
    Scan? scanned;
    Guid? active;
    Snapshot? previewSnapshot;
    string? previewFile;
    byte[]? previewBytes;
    string? previewModelFile;
    byte[]? previewModelBytes;
    long lastCheck;
    internal bool Busy=>busy;

    public HairWindow(IDalamudPluginInterface pi,IFramework framework,IObjectTable objects,IClientState client,IDataManager data,IPluginLog log,ISigScanner scanner,IGameInteropProvider interop,ICommandManager commands)
    {
        pluginInterface=pi;this.framework=framework;this.objects=objects;this.client=client;this.data=data;this.log=log;dispatcher=new(framework,log,scanner,interop);live=new(framework,objects,client,log,dispatcher,remote:false);sync=new(pi,framework);hybridSync=new(pi,framework,recipeTag:HairSyncTransport.HybridTag);boneSync=new(pi,framework);hybridReceiver=new(pi,framework,FilterIncomingHair,OnIncomingHairApplied);patchInstaller=new(pi,framework,processCommand:commands.ProcessCommand,hasCommand:commands.Commands.ContainsKey);
        preferencePath=Path.Combine(pi.GetPluginConfigDirectory(),"hair-preferences.json");
        HairPreferences? preferences=null;
        try{preferences=HairPreferences.Read(preferencePath);}catch(Exception e){log.Warning("Could not read hair preferences ({Type}); using defaults.",e.GetType().Name);}
        pendingPreferences=(preferences??new HairPreferences()).Normalized();
        savedPreferences=preferences is null?null:pendingPreferences; preferenceSaveAt=Environment.TickCount64+600;
        LoadPreferences(pendingPreferences);
        enabled=pi.GetIpcSubscriber<bool>("Penumbra.GetEnabledState");
        resources=pi.GetIpcSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]>("Penumbra.GetGameObjectResourcePaths.V5");
        collection=pi.GetIpcSubscriber<int,(bool,bool,(Guid,string))>("Penumbra.GetCollectionForObject.V5");
        getCollection=pi.GetIpcSubscriber<byte,(Guid,string)?>("Penumbra.GetCollection");
        resolve=pi.GetIpcSubscriber<string,string>("Penumbra.ResolvePlayerPath");
        resolveRemote=pi.GetIpcSubscriber<string,int,string>("Penumbra.ResolveGameObjectPath");
        add=pi.GetIpcSubscriber<string,Guid,Dictionary<string,string>,string,int,int>("Penumbra.AddTemporaryMod.V5");
        remove=pi.GetIpcSubscriber<string,Guid,int,int>("Penumbra.RemoveTemporaryMod.V5");
        redraw=pi.GetIpcSubscriber<int,int,object>("Penumbra.RedrawObject.V5");
        workspace=Path.Combine(pi.GetPluginConfigDirectory(),"hair-collision-preview",Guid.NewGuid().ToString("N"));
        framework.Update+=AutoTick;
    }
    void Alive()=>lifetime.Token.ThrowIfCancellationRequested();
    Snapshot Capture(bool preview=false)
    {
        var p=objects.LocalPlayer??throw new InvalidOperationException("Log in on the character to test.");
        return CaptureActor(p.ObjectIndex,(ulong)p.GameObjectId,preview,false);
    }
    Snapshot CaptureActor(ushort index,ulong objectId,bool preview,bool remote)
    {
        Alive();if(!enabled.InvokeFunc())throw new InvalidOperationException("Enable Penumbra first.");
        var c=collection.InvokeFunc(index);
        var id=preview?OverlayEngine.ValidatePreviewCollection(c.ObjectValid,c.EffectiveCollection.Id,getCollection.InvokeFunc(224)?.Id,getCollection.InvokeFunc(0)?.Id,c.IndividualSet,false):c.ObjectValid?c.EffectiveCollection.Id:Guid.Empty;
        if(id==Guid.Empty)throw new InvalidOperationException("No active collection.");
        var loaded=resources.InvokeFunc(new[]{index}).FirstOrDefault()??new();
        var paths=loaded.Values.SelectMany(x=>x).Distinct(StringComparer.Ordinal).ToArray();
        string One(Func<string,bool> test,string missing){var hit=paths.Where(test).ToArray();if(hit.Length!=1)throw new InvalidOperationException(hit.Length==0?missing:"More than one matching resource is loaded. Close GPose or remove headgear and scan again.");return hit[0];}
        var model=One(HairCollision.IsHairModel,"No active hair model detected. Show your hair and scan again.");
        var hair=One(HairCollision.IsHairPhysics,"No loaded hair physics detected. This hair may be rigid or have no physics rig; a mesh/rig edit would be required.");
        var body=One(HairCollision.IsBodyPhysics,"No loaded body physics detected. Enable normal character movement and scan again.");
        string Source(string path)
        {
            string Normalize(string x)=>Path.IsPathFullyQualified(x)?x:x.Replace('\\','/');
            if(remote){
                var seen=loaded.Where(x=>x.Value.Contains(path)).Select(x=>Normalize(x.Key))
                    .Where(x=>Path.IsPathFullyQualified(x)||HairCollision.IsHairModel(x)||HairCollision.IsHairPhysics(x)||HairCollision.IsBodyPhysics(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(seen.Length!=1)throw new InvalidOperationException("Remote hair resource is not uniquely resolved.");
                var resolved=resolveRemote.InvokeFunc(path,index);
                if(string.IsNullOrEmpty(resolved))throw new InvalidOperationException("Remote resource resolver is unavailable.");
                var verified=Normalize(resolved);
                if(!string.Equals(verified,seen[0],StringComparison.OrdinalIgnoreCase)&&
                    (Path.IsPathFullyQualified(seen[0])||!string.Equals(verified,path,StringComparison.Ordinal)))
                    throw new InvalidOperationException("Remote resource has not finished resolving.");
                return seen[0];
            }
            var actual=resolve.InvokeFunc(path);
            if(!string.IsNullOrEmpty(actual)){
                var normalized=Normalize(actual);if(normalized!=path)return normalized;
                // A game resource can be shared across races. Only accept one observed alternate game path,
                // never a stale physical path remaining in the resource tree immediately after a redraw.
                var shared=loaded.Where(x=>x.Value.Contains(path)).Select(x=>Normalize(x.Key)).Where(x=>x!=path&&!Path.IsPathFullyQualified(x)&&(HairCollision.IsHairModel(x)||HairCollision.IsHairPhysics(x)||HairCollision.IsBodyPhysics(x))).Distinct(StringComparer.Ordinal).ToArray();
                return shared.Length==1?shared[0]:path;
            }
            var alternatives=loaded.Where(x=>x.Value.Contains(path)).Select(x=>Normalize(x.Key)).Where(x=>x!=path&&(Path.IsPathFullyQualified(x)||HairCollision.IsHairModel(x)||HairCollision.IsHairPhysics(x)||HairCollision.IsBodyPhysics(x))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(alternatives.Length>1)throw new InvalidOperationException("Ambiguous loaded resource. Scan again.");return alternatives.Length==1?alternatives[0]:path;
        }
        return new(index,objectId,id,hair,body,model,Source(hair),Source(body),Source(model));
    }
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    async Task<byte[]> Read(string path,string source,int max)
    {
        Alive();byte[] bytes;
        if(Path.IsPathFullyQualified(source)){
            if(source.StartsWith(@"\\")||!source.EndsWith(Path.GetExtension(path),StringComparison.OrdinalIgnoreCase)||new DriveInfo(Path.GetPathRoot(source)!).DriveType==DriveType.Network)throw new InvalidDataException("Resource is not a supported local file.");
            for(FileSystemInfo? e=new FileInfo(source);e!=null;e=e switch{FileInfo f=>f.Directory,DirectoryInfo d=>d.Parent,_=>null}) if((e.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked resources are unsupported.");
            long length=new FileInfo(source).Length;if(length<=0||length>max)throw new InvalidDataException("Unsupported resource size.");bytes=await File.ReadAllBytesAsync(source,lifetime.Token).ConfigureAwait(false);
        }else{
            if(!(HairCollision.IsHairPhysics(source)||HairCollision.IsBodyPhysics(source)||HairCollision.IsHairModel(source)||HairCollision.IsHairSkeleton(source)||HairCollision.IsBodySkeleton(source))||Path.GetExtension(source)!=Path.GetExtension(path))throw new InvalidDataException("Unexpected game resource path.");
            bytes=await framework.RunOnFrameworkThread(()=>data.GetFile(source)?.Data??throw new FileNotFoundException("Couldn't read the active game resource."));
        }
        if(bytes.Length<=0||bytes.Length>max)throw new InvalidDataException("Unsupported resource size.");return bytes;
    }
    async Task<(byte[] hair,byte[] body,byte[] model)> ReadAll(Snapshot s)=>(await Read(s.Hair,s.HairSource,16*1024*1024),await Read(s.Body,s.BodySource,16*1024*1024),await Read(s.Model,s.ModelSource,64*1024*1024));
    async Task<(byte[] Reference,bool Stock)> BodyReference(Snapshot s,byte[] body)
    {
        if(HairCollision.BodySupports(body))return(body,false);
        // If a body physics mod removes the collision templates, only try the unmodified copy of the exact loaded base resource.
        if(s.BodySource!=s.Body){var vanilla=await Read(s.Body,s.Body,16*1024*1024);if(HairCollision.BodySupports(vanilla))return(vanilla,true);}
        throw new InvalidDataException("Body physics has no compatible torso anchors.");
    }
    void Run(Func<Task> work)
    {
        if(busy||disposed)return;busy=true;
        _=Task.Run(async()=>{
            try{await work();}catch(OperationCanceledException){}catch(Exception e){if(!disposed)await framework.RunOnFrameworkThread(()=>status=e is InvalidDataException or InvalidOperationException or IOException?e.Message:"Couldn't complete hair collision preview. Check Penumbra and scan again.");log.Warning("Hair collision failed ({Type}).",e.GetType().Name);}
            finally{if(!disposed)try{await framework.RunOnFrameworkThread(()=>busy=false);}catch{} }
        });
    }
    async Task<Scan> ScanHair(Snapshot s,bool checkStatic)
    {
        var (h,b,m)=await ReadAll(s);var names=HairCollision.ModelBones(m);var summary=HairCollision.Inspect(h,names);
        byte[] reference=b;bool stock=false;
        if(checkStatic&&summary.MovingNodes>0){(reference,stock)=await BodyReference(s,b);_=HairCollision.Apply(h,reference,names,HairCollision.DefaultRadius,HairCollision.DefaultPadding,true);}
        HairPoseSolver.Chain[] chains=[];HairMeshClearance.Sample[] samples=[];string? meshError=null,parentError=null;
        try{chains=HairLivePreview.BuildChains(h,names);if(chains.Length>0)samples=HairMeshClearance.Read(m,chains.SelectMany(c=>c.NamedBones).Distinct());}catch(InvalidDataException e){meshError=e.Message;}
        HairMeshClearance.Sample[] parentSamples=[];
        try{var targets=names.Where(n=>n.StartsWith("j_kami_",StringComparison.Ordinal)).Concat(chains.SelectMany(c=>c.NamedBones)).Distinct().Take(64).ToArray();if(targets.Length>0)parentSamples=HairMeshClearance.Read(m,targets,96,.08f);}catch(InvalidDataException e){parentError=e.Message;}
        return new Scan(s,summary,Hash(h),Hash(b),Hash(m),Hash(reference),stock,chains,samples,names,parentSamples,meshError,parentError);
    }
    void StartScan()
    {
        if(requested)return;
        status="Scanning hair model and physics...";
        Run(async()=>{
            await framework.RunOnFrameworkThread(()=>{Clear();scanned=null;variantNotes=[];});
            var s=await framework.RunOnFrameworkThread(()=>Capture());var found=await ScanHair(s,true);
            await framework.RunOnFrameworkThread(()=>{Alive();if(Capture()!=s)throw new InvalidOperationException("Hair or collection changed during scan. Scan again.");scanned=found;status=found.Summary.MovingNodes>0?$"Ready: {found.Summary.Chains} compatible moving hair chain(s), {found.Summary.MovingNodes} free nodes.":"This hair is not driven by compatible physics bones. A mesh/rig edit is required.";});
        });
    }
    void Preview()
    {
        if(scanned is not { } old||old.Summary.MovingNodes==0)return;float r=radius,p=padding,hold=followBack&&old.Summary.BackAnchors>0?backHold:0;bool smooth=continuous,lower=lowerBack,drape=drapeWeights;float drapeShare=drapeAmount;var variantOptions=new HairNativeVariants.Options(segmentCapsules,widerSwing,reduceAnimationPull,lighterHair,moreSolverPasses,releaseFixedLength,pinExistingAnchor);status="Building temporary hair collision preview...";
        Run(async()=>{
            await framework.RunOnFrameworkThread(Clear);var s=await framework.RunOnFrameworkThread(()=>Capture(true));if(s!=old.Snapshot)throw new InvalidOperationException("Hair, body or collection changed. Scan again.");
            var (h,b,m)=await ReadAll(s);if(Hash(h)!=old.HairHash||Hash(b)!=old.BodyHash||Hash(m)!=old.ModelHash)throw new InvalidOperationException("Hair or body assets changed. Scan again.");
            var (reference,stock)=await BodyReference(s,b);if(stock!=old.StockBody||Hash(reference)!=old.ReferenceHash)throw new InvalidOperationException("Body collision reference changed. Scan again.");
            var boneNames=HairCollision.ModelBones(m);
            var result=HairCollision.Apply(h,reference,boneNames,r,p,smooth,hold,lower);
            var variant=HairNativeVariants.Apply(result.Bytes,boneNames,variantOptions);
            byte[] generated=variant.Bytes;
            var modelEdit=drape?HairWeightDrape.Apply(m,h,drapeShare):null;
            byte[]? modifiedModel=modelEdit?.Bytes;
            Directory.CreateDirectory(workspace);string file=Path.Combine(workspace,Guid.NewGuid().ToString("N")+".phyb");
            string? modelFile=modifiedModel is null?null:Path.Combine(workspace,Guid.NewGuid().ToString("N")+".mdl");bool retained=false;
            try{
                await File.WriteAllBytesAsync(file,generated,lifetime.Token);if(modelFile is not null&&modifiedModel is not null)await File.WriteAllBytesAsync(modelFile,modifiedModel,lifetime.Token);Alive();
                await framework.RunOnFrameworkThread(()=>{
                    Alive();var now=Capture(true);if(now!=s)throw new InvalidOperationException("Hair or collection changed. Scan again.");
                    var redirects=new Dictionary<string,string>{{s.Hair,file}};if(modelFile is not null)redirects.Add(s.Model,modelFile);
                    int ec=add.InvokeFunc(Tag,s.Collection,redirects,string.Empty,Priority);
                    if(ec!=0)throw new InvalidOperationException("Penumbra declined the hair preview: "+ec);
                    active=s.Collection;previewSnapshot=s;previewFile=file;previewBytes=generated;previewModelFile=modelFile;previewModelBytes=modifiedModel;variantNotes=variant.Notes;retained=true;lastCheck=Environment.TickCount64;
                    try{if(!string.Equals(resolve.InvokeFunc(s.Hair),file,StringComparison.OrdinalIgnoreCase)||modelFile is not null&&!string.Equals(resolve.InvokeFunc(s.Model),modelFile,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Penumbra did not resolve the temporary file(s). Clear competing previews and retry.");redraw.InvokeAction(s.Player,0);status=$"Preview registered: {result.AddedShapes} torso/shoulder collision shapes, {result.MovingNodes} moving nodes. "+(hold>0?$"Strengthened {result.StrengthenedBackAnchors} back spring(s). ":"")+(variant.ChangedNodes+variant.ChangedChains+variant.ChangedSimulators>0?$"Native experiments: {variant.ChangedChains} chain(s), {variant.AddedPins} pin(s). ":"")+(modelEdit is not null?$"Drape weights: {modelEdit.Vertices} vertices. ":"")+"Look up, turn and compare while moving.";}
                    catch{Clear();throw;}
                });
            }finally{if(!retained){Retire(file);if(modelFile is not null)Retire(modelFile);}}
        });
    }
    bool LiveValid(Scan expected)
    {
        if(disposed||scanned!=expected)return false;
        try{return active is not null?StillActive():Capture()==expected.Snapshot;}catch{return false;}
    }
    static bool IsPosingConflict(string name)=>string.Equals(name,"LivePose",StringComparison.OrdinalIgnoreCase)||string.Equals(name,"Brio",StringComparison.OrdinalIgnoreCase);
    bool PostPhysicsConflict()=>pluginInterface.InstalledPlugins.Any(p=>p.IsLoaded&&IsPosingConflict(p.InternalName));
    string PosingConflictGuidance(){
        var names=pluginInterface.InstalledPlugins.Where(p=>p.IsLoaded&&IsPosingConflict(p.InternalName)).Select(p=>string.Equals(p.InternalName,"LivePose",StringComparison.OrdinalIgnoreCase)?"standalone LivePose":"Brio").Distinct().ToArray();
        return "Disable "+(names.Length==0?"standalone LivePose or Brio":string.Join(" and ",names))+" in /xlplugins; keep Simple Heels enabled.";
    }
    HairPoseSolver.Settings CurrentLiveSettings()=>new(liveStrength,liveClearance,liveRoot,liveChild,liveTurn,liveTranslateRoot,liveRotate,liveFollowAnchors,liveBackHug,liveDrapeClearance,liveDrapeStrength,liveUpperExtra,liveSmooth,liveIdleDeadband);
    HairPoseSolver.HairALiftSettings CurrentLiftSettings()=>new(liveHairALift,liveHairAAuto,liveHairABack,liveHairACombine,liveCombinedStrength,liveCombinedMove,liveCombinedTurn,liveRedOnly,liveReverseRed,liveSuppressProne);
    HairPoseSolver.HairALiftSettings? CurrentParentSettings()=>liveHairA?CurrentLiftSettings():null;
    HairPreferences CurrentPreferences()=>new(){Pose=CurrentLiveSettings(),Lift=CurrentLiftSettings(),PostPhysics=livePostPhysics,HairA=liveHairA,Mesh=liveMesh,FollowBack=followBack,LiveEnabled=requested,SyncViaPlayerSync=syncEnabled,BroadcastBones=broadcastBones,BroadcastIdleDeadband=broadcastIdleDeadband,PreferSmoothSync=preferSmoothSync};
    void LoadPreferences(HairPreferences p)
    {
        var pose=p.Pose!;var lift=p.Lift!;
        liveStrength=pose.Strength;liveClearance=pose.Clearance;liveRoot=pose.MaxRootTranslation;liveChild=pose.MaxChildTranslation;liveTurn=pose.MaxRotationDegrees;
        liveTranslateRoot=pose.TranslateRoot;liveRotate=pose.Rotate;liveFollowAnchors=pose.FollowAnchors;liveBackHug=pose.BackHug;
        liveDrapeClearance=pose.DrapeClearance;liveDrapeStrength=pose.DrapeStrength;liveUpperExtra=pose.ExtraUpperClearance;liveSmooth=pose.SmoothingSeconds;liveIdleDeadband=pose.IdleDeadband;
        liveHairALift=lift.Amount;liveHairAAuto=lift.Auto;liveHairABack=lift.BodyRelative;liveHairACombine=lift.Combine;
        liveCombinedStrength=lift.ChainStrength;liveCombinedMove=lift.ChainMove;liveCombinedTurn=lift.ChainRotation;
        liveRedOnly=lift.RedOnly;liveReverseRed=lift.ReverseRed;liveSuppressProne=lift.SuppressProne;
        livePostPhysics=p.PostPhysics;liveHairA=p.HairA;liveMesh=p.Mesh;followBack=p.FollowBack;requested=p.LiveEnabled;syncEnabled=p.SyncViaPlayerSync;broadcastBones=p.BroadcastBones;broadcastIdleDeadband=p.BroadcastIdleDeadband;preferSmoothSync=p.PreferSmoothSync;
    }
    void RememberPreferences(bool flush=false)
    {
        var current=CurrentPreferences().Normalized();long now=Environment.TickCount64;
        if(current!=pendingPreferences){pendingPreferences=current;preferenceSaveAt=now+600;}
        if(current==savedPreferences||(!flush&&now<preferenceSaveAt))return;
        try{current.Write(preferencePath);savedPreferences=current;}
        catch(Exception e){preferenceSaveAt=now+5000;log.Warning("Could not save hair preferences ({Type}).",e.GetType().Name);status="Hair settings apply for now, but could not be saved.";}
    }
    internal void DrawLiveToggle(string label,bool enableSyncWhenStarting=false)
    {
        bool wanted=requested;
        // Never block the emergency off switch just because a background scan is running.
        ImGui.BeginDisabled(!requested&&busy);
        if(ImGui.Checkbox(label,ref wanted)){syncEnabled=HairPreferences.SyncForLiveToggle(syncEnabled,wanted,enableSyncWhenStarting);nextSyncCheck=0;SetRequested(wanted);}
        ImGui.EndDisabled();
    }
    void SetRequested(bool value)
    {
        if(requested==value)return;
        requested=value;generation++;lastStarted=false;autoGate.Reset();nextAutoCheck=0;
        status=value?"Waiting for a stable compatible hairstyle...":"Live hair correction disabled.";
        RememberPreferences(true);
    }
    void AutoTick(IFramework _)
    {
        if(disposed)return;
        patchInstaller.Tick();
        if(patchInstaller.PauseHair){
            if(!patchPaused){patchPaused=true;generation++;lastStarted=false;autoGate.Reset();nextAutoCheck=0;nextSyncCheck=0;}
            SyncTick();
            if(live.Running)live.Stop();scanned=null;
            patchInstaller.MarkHairPaused();status="Temporarily paused for the LivePose filter installer.";return;
        }
        if(patchPaused){patchPaused=false;generation++;lastStarted=false;autoGate.Reset();nextAutoCheck=0;nextSyncCheck=0;}
        SyncTick();
        if(!requested){if(live.Running){live.Stop();scanned=null;}return;}
        if(!client.IsLoggedIn||client.IsGPosing||objects.LocalPlayer is null){
            if(live.Running)live.Stop();
            if(lastStarted||scanned is not null){generation++;scanned=null;lastStarted=false;autoGate.Reset();}
            status="Enabled; waiting for your character outside GPose.";return;
        }
        if(busy)return;
        if(live.Running){if(Environment.TickCount64-startedAt>5000)autoGate.Stable();return;}
        long now=Environment.TickCount64;
        if(now<nextAutoCheck)return;nextAutoCheck=now+500;
        try{
            if(lastStarted){lastStarted=false;autoGate.Failed(HairAutoGate<Snapshot>.IsTransient(live.Status),now);status=live.Status;}
            if(livePostPhysics&&PostPhysicsConflict()){autoGate.Reset();status="Paused. "+PosingConflictGuidance();return;}
            // Live correction is local-only; static previews must be cleared before it begins.
            if(active is not null){Clear();scanned=null;autoGate.Reset();return;}
            var s=Capture();
            if(!autoGate.CanAttempt(s,now))return;
            int epoch=generation;
            status="Scanning compatible hairstyle...";
            Run(async()=>{
                try{
                    var found=await ScanHair(s,false);
                    await framework.RunOnFrameworkThread(()=>{
                        Alive();if(!requested||epoch!=generation)return;
                        if(!client.IsLoggedIn||client.IsGPosing||Capture()!=s)throw new InvalidOperationException("Hair or collection changed during scan. Scan again.");
                        scanned=found;
                        if(found.LiveChains.Length==0)throw new InvalidOperationException("No compatible back-hair chain was detected.");
                        var settings=CurrentLiveSettings();var hairA=CurrentParentSettings();var post=livePostPhysics;var useMesh=hairA is null?liveMesh:hairA.Auto;
                        var samples=useMesh?(hairA is not null?found.ParentSamples:found.MeshSamples):null;
                        if(useMesh&&(samples is null||samples.Length==0)){
                            string? reason=hairA is not null?found.ParentSampleError:found.MeshError;
                            throw new InvalidOperationException((reason is null?"No compatible weighted mesh samples.":$"Mesh scan: {reason}")+(hairA is not null?" Try disabling automatic minimum lift.":" Try disabling mesh clearance."));
                        }
                        if(post&&PostPhysicsConflict())throw new InvalidOperationException(PosingConflictGuidance());
                        live.Start(s.Player,s.ObjectId,found.LiveChains,settings,()=>LiveValid(found)&&(!post||!PostPhysicsConflict()),samples,post,hairA,found.ModelBones);
                        lastStarted=true;startedAt=Environment.TickCount64;status="Live correction active.";
                    });
                }catch(OperationCanceledException){}catch(Exception e){
                    if(!disposed)await framework.RunOnFrameworkThread(()=>{
                        if(!requested||epoch!=generation)return;
                        var message=e is InvalidOperationException or InvalidDataException or IOException?e.Message:"Could not start live hair correction.";
                        autoGate.Failed(HairAutoGate<Snapshot>.IsTransient(message),Environment.TickCount64);status=message;
                        log.Warning("Automatic hair correction paused ({Type}).",e.GetType().Name);
                    });
                }
            });
        }catch(Exception e){status=e is InvalidOperationException?e.Message:"Waiting for a compatible hair resource.";autoGate.Reset();}
    }
    void Retire(string file)
    {
        if(Path.GetDirectoryName(file)!=workspace)return;
        _=Task.Run(async()=>{await Task.Delay(4000);try{if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)==0)File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}});
    }
    void Clear()
    {
        live.Stop();
        if(active is not Guid id)return;
        int code=remove.InvokeFunc(Tag,id,Priority);if(code is not (0 or 1 or 2 or 3))throw new InvalidOperationException("Penumbra couldn't remove the preview. Retry Clear or restart Penumbra.");
        var file=previewFile;var modelFile=previewModelFile;active=null;previewSnapshot=null;previewFile=null;previewBytes=null;previewModelFile=null;previewModelBytes=null;
        try{if(objects.LocalPlayer is { } p)redraw.InvokeAction(p.ObjectIndex,0);}finally{if(file!=null)Retire(file);if(modelFile!=null)Retire(modelFile);}
    }
    bool StillActive()
    {
        if(active is not Guid id||previewSnapshot is not { } s||previewFile is not string file)return false;
        var p=objects.LocalPlayer;
        if(p is null||(ulong)p.GameObjectId!=s.ObjectId||p.ObjectIndex!=s.Player||collection.InvokeFunc(p.ObjectIndex).EffectiveCollection.Id!=id||!string.Equals(resolve.InvokeFunc(s.Hair),file,StringComparison.OrdinalIgnoreCase)||previewModelFile is not null&&!string.Equals(resolve.InvokeFunc(s.Model),previewModelFile,StringComparison.OrdinalIgnoreCase))return false;
        // A hair switch can leave the old redirect valid in the collection; inspect the actual loaded paths as well.
        try{var now=Capture();return now.Hair==s.Hair&&now.Body==s.Body&&now.Model==s.Model&&now.BodySource==s.BodySource&&string.Equals(now.ModelSource,previewModelFile??s.ModelSource,StringComparison.OrdinalIgnoreCase);}catch(InvalidOperationException){return false;}
    }
    void Save(string path)
    {
        if(requested||previewSnapshot is not { } s||previewBytes is not { } bytes||live.Running)return;
        var model=previewModelBytes;
        Run(async()=>{bool current=await framework.RunOnFrameworkThread(StillActive);if(!current)throw new InvalidOperationException("The preview changed; scan again before exporting.");HairCollision.Export(s.Hair,bytes,path,model is null?null:s.Model,model);await framework.RunOnFrameworkThread(()=>status="Saved the static "+(model is null?"physics":"physics and drape weights")+" as a local PMP. Keep your original hair/body mods enabled; import this at higher priority.");});
    }
    internal bool TryClose(){if(busy&&!requested){status="Wait for the current job.";return false;}try{RememberPreferences(true);if(active is not null)Clear();open=false;dialogs.Reset();return true;}catch(Exception e){status=e.Message;return false;}}
    internal void Toggle(){if(open)TryClose();else if(!disposed)open=true;}
    int nativeProbeLabel,nativeProbeEpoch;string nativeProbeMessage="";
    bool testingOpen;readonly FileDialogManager probeDialogs=new();
    internal void ToggleTesting(){if(disposed)return;testingOpen=!testingOpen;if(!testingOpen){nativeProbeEpoch++;probeDialogs.Reset();}}
    internal void CloseTesting(){testingOpen=false;nativeProbeEpoch++;probeDialogs.Reset();nativeProbeSets.Clear();nativeProbeMessage="";}
    readonly Dictionary<string,HairNativeProbeData.Set> nativeProbeSets=new(StringComparer.Ordinal);
    void StartNativeProbe()
    {
        var label=HairNativeProbeData.Labels[Math.Clamp(nativeProbeLabel,0,HairNativeProbeData.Labels.Length-1)];
        string? source=requested?live.CorrectedProbeSource:HairNativeProbeData.NativeSource;
        if(source is null){nativeProbeMessage="Wait for live correction to become active, or disable it for a native capture.";return;}
        bool corrected=source!=HairNativeProbeData.NativeSource;
        int epoch=nativeProbeEpoch,correctionGeneration=generation;
        nativeProbeMessage=corrected?"Recording the actual corrected pose for one second.":"Recording native post-physics transforms for one second.";
        void VerifySource(){
            Alive();
            if(!testingOpen||epoch!=nativeProbeEpoch||generation!=correctionGeneration||active is not null||PostPhysicsConflict())
                throw new InvalidOperationException("Capture closed, appearance changed, or another posing plugin is active. Retry with a consistent capture source.");
            if(corrected?(!requested||live.CorrectedProbeSource!=source):(requested||live.Running))
                throw new InvalidOperationException("Live correction changed during capture. Retry once the desired source is stable.");
        }
        Run(async()=>{
            IDisposable? lease=null;
            HairNativeProbeData.Recorder? recorder=null;
            try{
                var s=await framework.RunOnFrameworkThread(()=>{VerifySource();return Capture();});
                var hash=Hash(await Read(s.Hair,s.HairSource,PhybFile.MaxFileBytes));
                var modelBytes=await Read(s.Model,s.ModelSource,64*1024*1024);var modelHash=Hash(modelBytes);
                var modelNames=HairCollision.ModelBones(modelBytes).ToHashSet(StringComparer.Ordinal);
                recorder=new HairNativeProbeData.Recorder(()=>{
                    VerifySource();
                    return live.ReadNativeProbe(s.Player,s.ObjectId,modelNames,corrected);
                });
                await framework.RunOnFrameworkThread(()=>{
                    VerifySource();if(Capture()!=s)throw new InvalidOperationException("Hair changed before the capture started.");
                    if(corrected){
                        if(scanned is not { } target||target.Snapshot!=s||target.HairHash!=hash||target.ModelHash!=modelHash)
                            throw new InvalidOperationException("The active correction uses different hair resources. Wait for a rescan and retry.");
                        // Observe the existing local solver, after its successful writes.
                        // Never register another local physics hook while correction is live.
                        lease=live.RegisterCorrectedProbe(s.Player,s.ObjectId,source,recorder);
                    }else lease=dispatcher.Register(s.Player,false,()=>{
                        if(framework.IsInFrameworkUpdateThread)recorder.Sample(Environment.TickCount64);
                    });
                });
                var capture=await recorder.Completion.WaitAsync(TimeSpan.FromSeconds(6),lifetime.Token);
                await framework.RunOnFrameworkThread(()=>{
                    VerifySource();if(Capture()!=s)throw new InvalidOperationException("Hair changed during the capture.");
                    var result=new HairNativeProbeData.Set(label,hash,modelHash,capture,source);
                    if(!HairNativeProbeData.Valid(result))throw new InvalidOperationException("Probe frames changed or exceeded their bounds. Redraw and retry.");
                    nativeProbeSets[label]=result;nativeProbeMessage=$"Captured {label}: {capture.Length} local {(corrected?"live-corrected":"native")} frames.";
                });
            }catch(Exception e){if(!disposed)await framework.RunOnFrameworkThread(()=>nativeProbeMessage=e is TimeoutException?"No safe capture frames arrived. Retry with the selected source stable outside GPose.":e is InvalidOperationException?e.Message:"Native probe failed.");}
            finally{lease?.Dispose();}
        });
    }
    internal void DrawTesting()
    {
        if(disposed||!testingOpen)return;
        bool show=true;ImGui.SetNextWindowSize(new Vector2(550,420),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("Jamie Testing##XIVKitTesting",ref show)){
        ImGui.TextWrapped("Choose a label for the current pose and hold that pose while capturing. For a live baseline, disable test PMP mods and enable live correction. For a native variant, turn live correction off and enable the desired PMP. Clear static previews and manual hair poses. Reads only local hair/selected body transforms; no pose edits or uploads.");
        ImGui.Combo("Diagnostic mode",ref nativeProbeLabel,HairNativeProbeData.Labels,HairNativeProbeData.Labels.Length);
        var liveSource=live.CorrectedProbeSource;
        ImGui.TextWrapped(requested?(liveSource is null?"Capture source: waiting for live correction to start.":$"Capture source: live-corrected ({(liveSource==HairNativeProbeData.LivePostSource?"post-physics":"framework")})."):"Capture source: native post-physics (correction disabled).");
        bool posingConflict=PostPhysicsConflict();
        if(posingConflict)ImGui.TextWrapped(PosingConflictGuidance());
        if(active is not null)ImGui.TextWrapped("Clear the static preview before capturing.");
        ImGui.BeginDisabled(busy||requested&&liveSource is null||!requested&&live.Running||active is not null||posingConflict);
        if(ImGui.Button(requested?"Capture live-corrected transforms":"Capture native transforms"))StartNativeProbe();
        ImGui.EndDisabled();
        ImGui.BeginDisabled(nativeProbeSets.Count==0||busy);
        if(ImGui.Button("Save native probes (.json)"))probeDialogs.SaveFileDialog("Save native hair probes",".json","Native Hair Probe",".json",(ok,p)=>{
            if(!ok)return;
            try{var bytes=HairNativeProbeData.Export(nativeProbeSets.Values);using var f=new FileStream(p,FileMode.CreateNew,FileAccess.Write);f.Write(bytes);nativeProbeMessage="Saved probe snapshots locally.";}
            catch(IOException){nativeProbeMessage="Choose a new filename; existing captures are not overwritten.";}
            catch(Exception){nativeProbeMessage="Could not save probes.";}
        });
        ImGui.SameLine();if(ImGui.Button("Clear native probes")){nativeProbeSets.Clear();nativeProbeMessage="";}
        ImGui.EndDisabled();
        ImGui.TextWrapped($"{nativeProbeSets.Count}/3 modes captured. {nativeProbeMessage}");
        foreach(var set in HairNativeProbeData.Labels.Select(label=>nativeProbeSets.GetValueOrDefault(label)).OfType<HairNativeProbeData.Set>())
            ImGui.TextDisabled($"{set.Label}: {(set.CaptureSource==HairNativeProbeData.NativeSource?"native":"live-corrected")}");
        probeDialogs.Draw();}ImGui.End();if(!show){testingOpen=false;nativeProbeEpoch++;probeDialogs.Reset();}
    }
    internal void Draw()
    {
        if(disposed||!open)return;
        if(active is not null&&!busy&&Environment.TickCount64-lastCheck>3000){lastCheck=Environment.TickCount64;try{if(!StillActive()){Clear();scanned=null;status="Preview cleared because character, collection or physics resolution changed. Scan again.";}}catch{status="Couldn't verify preview. Clear it manually before switching character.";}}
        bool show=true;ImGui.SetNextWindowSize(new Vector2(510,330),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("Hair Correction##XIVKitHair",ref show)){
            DrawLiveToggle("Live hair correction");
            ImGui.TextWrapped(live.Running?live.Status:requested?"Enabled; "+status:"Disabled. Enable to automatically scan compatible hair.");
            ImGui.TextWrapped("Stays on when this window is closed. Automatically resumes for compatible hair.");
            if(ImGui.Checkbox("Smooth XIVKit sync via PlayerSync",ref syncEnabled)){RememberPreferences(true);nextSyncCheck=0;}
            if(syncEnabled){
                if(ImGui.Checkbox("Sync fallback for non-XIVKit pairs",ref broadcastBones)){RememberPreferences(true);nextSyncCheck=0;}
                if(broadcastBones){
                    if(ImGui.Checkbox("Prefer smooth sync with XIVKit users (requires LivePose patch)",ref preferSmoothSync)){RememberPreferences(true);nextSyncCheck=0;}
                    float cm=broadcastIdleDeadband*100f;
                    if(ImGui.SliderFloat("Broadcast idle sway suppression (cm)",ref cm,0,5,"%.1f",ImGuiSliderFlags.AlwaysClamp)){broadcastIdleDeadband=cm/100f;RememberPreferences();}
                    ImGui.TextWrapped("Fallback uses Heels LivePose snapshots. Patched XIVKit friends use smooth local correction when preferred; other friends receive snapshots. Higher sway suppression ignores small fallback updates.");
                }
                else ImGui.TextWrapped("Other XIVKit users with sync enabled see smooth local correction.");
            }
            if(requested&&syncEnabled)ImGui.TextWrapped(syncStatus);
            DrawNativeExporter();
            patchInstaller.Draw();
            if(requested&&!live.Running&&!busy&&ImGui.Button("Retry / rescan")){autoGate.Reset();nextAutoCheck=0;}
            ImGui.BeginDisabled(busy);
            if(ImGui.CollapsingHeader("Advanced live settings")){
                    ImGui.TextWrapped("Local player only, outside GPose. Live pose correction is independent of native physics; the calibrated native exporter approximates it where a matching fit exists. Clear manual posing offsets. Mesh envelopes account for ordinary current bone scaling; extreme scales or unsupported reference skeletons may still be refused.");
                    if(scanned is { } scan)ImGui.TextDisabled($"{scan.LiveChains.Length} compatible back chain(s); {scan.MeshSamples.Length} mesh samples.");
                    bool running=live.Running,tuningChanged=false;
                    bool ModeCheckbox(string label,ref bool value){
                        ImGui.BeginDisabled(running);bool changed=ImGui.Checkbox(label,ref value);ImGui.EndDisabled();if(changed){autoGate.Reset();nextAutoCheck=0;}return changed;
                    }
                    if(running)ImGui.TextWrapped("Sliders update live. Stop correction to change mode checkboxes.");
                    ImGui.TextDisabled("Live settings are remembered automatically.");
                    if(requested&&syncEnabled&&remoteSlots.Count>0&&ImGui.Button("Retry paused synced hair")){foreach(var slot in remoteSlots.Values)if(!slot.Preview.Running)slot.Gate.Reset();nextSyncCheck=0;}
                    ImGui.BeginDisabled(running);if(ImGui.Button("Reset live settings to defaults")){LoadPreferences((new HairPreferences(){LiveEnabled=requested,FollowBack=followBack,SyncViaPlayerSync=syncEnabled,BroadcastBones=broadcastBones}).Normalized());autoGate.Reset();nextAutoCheck=0;}ImGui.EndDisabled();
                    ModeCheckbox("Apply after hair physics (experimental hook)",ref livePostPhysics);
                    if(livePostPhysics)ImGui.TextWrapped("Disable standalone LivePose and Brio; Simple Heels can stay enabled. The native hook runs only during correction and refuses unsupported game versions or unsafe callback threads. Stop if anything jitters.");
                    ModeCheckbox("Hair A lift (experimental)",ref liveHairA);
                    if(liveHairA){
                        ImGui.TextWrapped("Lift the verified standard Hair A bone and its hair-only descendants without rotating Hair A. Optional combined mode also adjusts the custom physics chain. Clear manual offsets first.");
                        tuningChanged|=ImGui.SliderFloat("Motion smoothness (s)",ref liveSmooth,0,.50f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                        tuningChanged|=ImGui.SliderFloat("Idle movement dead zone (m)",ref liveIdleDeadband,0,.025f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                        ImGui.TextWrapped("Eases Hair A lift and head-turn-only corrections; small idle changes are ignored, large outward corrections react faster. Set smoothness to zero for instant response.");
                        ModeCheckbox("Automatically find minimum lift",ref liveHairAAuto);
                        ModeCheckbox("Use body-relative outward direction",ref liveHairABack);
                        tuningChanged|=ImGui.SliderFloat(liveHairAAuto?"Maximum Hair A lift (m)":"Manual Hair A lift (m)",ref liveHairALift,0,.45f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                        ModeCheckbox("Also correct custom hair chain (combined)",ref liveHairACombine);
                        if(liveHairACombine){
                            ModeCheckbox("Head-turn only: local red / X axis",ref liveRedOnly);
                            ModeCheckbox("Fade chain correction when prone",ref liveSuppressProne);
                            if(liveRedOnly){ModeCheckbox("Reverse red-axis direction",ref liveReverseRed);ImGui.TextWrapped("Turns the custom root as a whole; no independent child movement or curling.");}
                            tuningChanged|=ImGui.SliderFloat("Chain strength",ref liveCombinedStrength,.1f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp);
                            if(!liveRedOnly)tuningChanged|=ImGui.SliderFloat("Max chain move (m)",ref liveCombinedMove,0,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                            tuningChanged|=ImGui.SliderFloat("Max chain turn (deg)",ref liveCombinedTurn,0,100,"%.0f",ImGuiSliderFlags.AlwaysClamp);
                        }
                        if(liveHairAAuto){if(scanned is { } parentScan)ImGui.TextDisabled($"{parentScan.ParentSamples.Length} candidate mesh samples (verified at start).");tuningChanged|=ImGui.SliderFloat("Hair A collision clearance (m)",ref liveClearance,.035f,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);tuningChanged|=ImGui.SliderFloat("Extra upper-back / neck clearance (m)",ref liveUpperExtra,0,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);}
                    }else{
                    ModeCheckbox("Translate hair roots",ref liveTranslateRoot);
                    ModeCheckbox("Rotate with corrected chain",ref liveRotate);
                    ModeCheckbox("Follow native spine targets",ref liveFollowAnchors);
                    if(ModeCheckbox("Hug back with lower bones (experimental)",ref liveBackHug)&&!liveBackHug){liveChild=Math.Min(liveChild,.24f);liveTurn=Math.Min(liveTurn,60f);}
                    if(liveBackHug){
                        ImGui.TextWrapped("Lower bones seek the posed back surface in both directions. Root clearance remains independent. Allows more child translation and deformation.");
                        tuningChanged|=ImGui.SliderFloat("Lower back clearance (m)",ref liveDrapeClearance,.035f,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                        tuningChanged|=ImGui.SliderFloat("Back hug strength",ref liveDrapeStrength,0,1,"%.2f",ImGuiSliderFlags.AlwaysClamp);
                    }
                    ModeCheckbox("Mesh-envelope clearance (approximate)",ref liveMesh);
                    tuningChanged|=ImGui.SliderFloat("Live strength",ref liveStrength,.1f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Live back clearance (m)",ref liveClearance,.035f,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Extra upper-back / neck clearance (m)",ref liveUpperExtra,0,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    if(liveUpperExtra>0)ImGui.TextWrapped("Adds clearance only above the middle spine, including the neck. Use with Back Hug to avoid lifting the lower hair. Large values or root moves may detach hair from the scalp.");
                    tuningChanged|=ImGui.SliderFloat("Max root move (m)",ref liveRoot,0,.25f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Max child move (m)",ref liveChild,.02f,liveBackHug?.40f:.24f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Max rotation (deg)",ref liveTurn,0,liveBackHug?100:60,"%.0f",ImGuiSliderFlags.AlwaysClamp);
                    }
                    if(running&&tuningChanged)live.UpdateTuning(CurrentLiveSettings(),CurrentParentSettings());
                    if(!running&&tuningChanged){autoGate.Reset();nextAutoCheck=0;}
                    if(live.Running)ImGui.TextDisabled($"Corrected bones: {live.CorrectedBones}");
                }
                // Static physics experiments are not exposed in the live correction UI.
                if(ImGui.CollapsingHeader("Pose capture diagnostics (testing)")){
                    ImGui.TextWrapped("Record native and live solver calibration samples for future fitting. Keep the hair/body and settings unchanged. Use Export native hair as PMP above for automatic fitting without captures.");
                    ImGui.BeginDisabled(live.CalibrationActive);
                    ImGui.Combo("Pose to capture",ref calibrationLabel,HairCalibrationCapture.Labels,HairCalibrationCapture.Labels.Length);
                    ImGui.BeginDisabled(!live.Running||scanned is null||live.CalibrationClips>=HairCalibrationCapture.MaxClips);
                    if(ImGui.Button("Capture pose (6 seconds)")&&scanned is { } target){
                        bool started=live.BeginCalibration(HairCalibrationCapture.Labels[Math.Clamp(calibrationLabel,0,HairCalibrationCapture.Labels.Length-1)],new(target.ModelHash,target.HairHash,target.BodyHash));
                        calibrationMessage=started?"":"Could not start: use post-physics + automatic body-relative Hair A + red-axis combined mode, with a matching hair/body capture set.";
                    }
                    ImGui.EndDisabled();
                    ImGui.BeginDisabled(live.CalibrationClips==0);
                    if(ImGui.Button("Save capture set (.json)")){
                        dialogs.SaveFileDialog("Save local hair calibration data",".json","Hair calibration samples",".json",(ok,p)=>{
                            if(!ok)return;
                            try{byte[] bytes=live.ExportCalibration();using var file=new FileStream(p,FileMode.CreateNew,FileAccess.Write);file.Write(bytes);calibrationMessage="Capture set saved locally.";}
                            catch(Exception e){calibrationMessage=e is IOException?"Choose a new filename; existing captures are not overwritten.":"Could not save capture set.";}
                        });
                    }
                    ImGui.SameLine();
                    if(ImGui.Button("Clear capture set")){live.ClearCalibration();calibrationMessage="";}
                    ImGui.EndDisabled();
                    ImGui.EndDisabled();
                    if(live.CalibrationActive&&ImGui.Button("Cancel capture")){live.CancelCalibration();calibrationMessage="";}
                    ImGui.TextWrapped(live.CalibrationStatus);
                    ImGui.TextDisabled($"{live.CalibrationClips}/{HairCalibrationCapture.MaxClips} completed clips; local only.");
                    if(calibrationMessage.Length>0)ImGui.TextWrapped(calibrationMessage);
                }
            ImGui.EndDisabled();dialogs.Draw();
        }ImGui.End();RememberPreferences();if(!show)TryClose();
    }
    public void Dispose(){if(disposed)return;RememberPreferences(true);disposed=true;framework.Update-=AutoTick;lifetime.Cancel();open=false;testingOpen=false;probeDialogs.Reset();dialogs.Reset();try{Clear();}catch(Exception e){log.Warning("Hair collision cleanup failed ({Type}); Penumbra restart clears temporary mods.",e.GetType().Name);}finally{patchInstaller.Dispose();DisposeSync();live.Dispose();dispatcher.Dispose();}}
}
