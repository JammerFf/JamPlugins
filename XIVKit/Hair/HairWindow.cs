using System.Numerics;
using System.Security.Cryptography;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using JamsOverlayTool;

namespace JTweaks.Hair;

internal sealed class HairWindow : IDisposable
{
    const string Tag="XIVKit.HairCollision.PrivatePreview";
    const int Priority=100020;
    readonly IFramework framework;
    readonly IObjectTable objects;
    readonly IDataManager data;
    readonly IPluginLog log;
    readonly HairLivePreview live;
    readonly IDalamudPluginInterface pluginInterface;
    readonly ICallGateSubscriber<bool> enabled;
    readonly ICallGateSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]> resources;
    readonly ICallGateSubscriber<int,(bool ObjectValid,bool IndividualSet,(Guid Id,string Name) EffectiveCollection)> collection;
    readonly ICallGateSubscriber<byte,(Guid Id,string Name)?> getCollection;
    readonly ICallGateSubscriber<string,string> resolve;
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
    bool open,busy,disposed,allowShared,continuous=true,followBack,lowerBack=true;
    float radius=HairCollision.DefaultRadius,padding=HairCollision.DefaultPadding,backHold=6f;
    float liveStrength=.55f,liveClearance=.115f,liveRoot=.06f,liveChild=.16f,liveTurn=35f,liveDrapeClearance=.105f,liveDrapeStrength=.85f,liveUpperExtra=0f,liveHairALift=.20f,liveCombinedStrength=.60f,liveCombinedMove=.08f,liveCombinedTurn=75f;
    float liveSmooth=.16f,liveIdleDeadband=.008f;
    bool liveTranslateRoot=true,liveRotate=true,liveFollowAnchors=true,liveMesh=false,livePostPhysics=false,liveBackHug=false,liveHairA=false,liveHairAAuto=true,liveHairABack=true,liveHairACombine=false,liveRedOnly=true,liveReverseRed=false,liveSuppressProne=true;
    bool segmentCapsules,widerSwing,reduceAnimationPull,lighterHair,moreSolverPasses,releaseFixedLength,pinExistingAnchor,drapeWeights;
    float drapeAmount=.20f;
    string status="Scan your current hairstyle.";
    string[] variantNotes=[];
    record Snapshot(ushort Player,ulong ObjectId,Guid Collection,string Hair,string Body,string Model,string HairSource,string BodySource,string ModelSource);
    record Scan(Snapshot Snapshot,HairCollision.Summary Summary,string HairHash,string BodyHash,string ModelHash,string ReferenceHash,bool StockBody,HairPoseSolver.Chain[] LiveChains,HairMeshClearance.Sample[] MeshSamples,string[] ModelBones,HairMeshClearance.Sample[] ParentSamples);
    Scan? scanned;
    Guid? active;
    Snapshot? previewSnapshot;
    string? previewFile;
    byte[]? previewBytes;
    string? previewModelFile;
    byte[]? previewModelBytes;
    long lastCheck;
    internal bool Busy=>busy;

    public HairWindow(IDalamudPluginInterface pi,IFramework framework,IObjectTable objects,IClientState client,IDataManager data,IPluginLog log,ISigScanner scanner,IGameInteropProvider interop)
    {
        pluginInterface=pi;this.framework=framework;this.objects=objects;this.data=data;this.log=log;live=new(framework,objects,client,log,scanner,interop);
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
        add=pi.GetIpcSubscriber<string,Guid,Dictionary<string,string>,string,int,int>("Penumbra.AddTemporaryMod.V5");
        remove=pi.GetIpcSubscriber<string,Guid,int,int>("Penumbra.RemoveTemporaryMod.V5");
        redraw=pi.GetIpcSubscriber<int,int,object>("Penumbra.RedrawObject.V5");
        workspace=Path.Combine(pi.GetPluginConfigDirectory(),"hair-collision-preview",Guid.NewGuid().ToString("N"));
    }
    void Alive()=>lifetime.Token.ThrowIfCancellationRequested();
    Snapshot Capture(bool preview=false)
    {
        Alive();if(!enabled.InvokeFunc())throw new InvalidOperationException("Enable Penumbra first.");
        var p=objects.LocalPlayer??throw new InvalidOperationException("Log in on the character to test.");
        var c=collection.InvokeFunc(p.ObjectIndex);
        var id=preview?OverlayEngine.ValidatePreviewCollection(c.ObjectValid,c.EffectiveCollection.Id,getCollection.InvokeFunc(224)?.Id,getCollection.InvokeFunc(0)?.Id,c.IndividualSet,allowShared):c.ObjectValid?c.EffectiveCollection.Id:Guid.Empty;
        if(id==Guid.Empty)throw new InvalidOperationException("No active collection.");
        var loaded=resources.InvokeFunc(new[]{p.ObjectIndex}).FirstOrDefault()??new();
        var paths=loaded.Values.SelectMany(x=>x).Distinct(StringComparer.Ordinal).ToArray();
        string One(Func<string,bool> test,string missing){var hit=paths.Where(test).ToArray();if(hit.Length!=1)throw new InvalidOperationException(hit.Length==0?missing:"More than one matching resource is loaded. Close GPose or remove headgear and scan again.");return hit[0];}
        var model=One(HairCollision.IsHairModel,"No active hair model detected. Show your hair and scan again.");
        var hair=One(HairCollision.IsHairPhysics,"No loaded hair physics detected. This hair may be rigid or have no physics rig; a mesh/rig edit would be required.");
        var body=One(HairCollision.IsBodyPhysics,"No loaded body physics detected. Enable normal character movement and scan again.");
        string Source(string path)
        {
            string Normalize(string x)=>Path.IsPathFullyQualified(x)?x:x.Replace('\\','/');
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
        return new(p.ObjectIndex,(ulong)p.GameObjectId,id,hair,body,model,Source(hair),Source(body),Source(model));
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
            if(!(HairCollision.IsHairPhysics(source)||HairCollision.IsBodyPhysics(source)||HairCollision.IsHairModel(source))||Path.GetExtension(source)!=Path.GetExtension(path))throw new InvalidDataException("Unexpected game resource path.");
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
    void StartScan()
    {
        status="Scanning hair model and physics...";
        Run(async()=>{
            await framework.RunOnFrameworkThread(()=>{Clear();scanned=null;variantNotes=[];});
            var s=await framework.RunOnFrameworkThread(()=>Capture());var (h,b,m)=await ReadAll(s);var names=HairCollision.ModelBones(m);var summary=HairCollision.Inspect(h,names);
            // Validate that a complete prospective patch is feasible in this file before offering preview.
            byte[] reference=b;bool stock=false;
            if(summary.MovingNodes>0){(reference,stock)=await BodyReference(s,b);_=HairCollision.Apply(h,reference,names,HairCollision.DefaultRadius,HairCollision.DefaultPadding,true);}
            HairPoseSolver.Chain[] chains=[];HairMeshClearance.Sample[] samples=[];
            try{chains=HairLivePreview.BuildChains(h,names);if(chains.Length>0)samples=HairMeshClearance.Read(m,chains.SelectMany(c=>c.NamedBones).Distinct());}
            catch(InvalidDataException){/* Native collision remains available for an unsupported live or mesh layout. */}
            HairMeshClearance.Sample[] parentSamples=[];
            try{var targets=names.Where(n=>n.StartsWith("j_kami_",StringComparison.Ordinal)).Concat(chains.SelectMany(c=>c.NamedBones)).Distinct().Take(64).ToArray();if(targets.Length>0)parentSamples=HairMeshClearance.Read(m,targets,96,.08f);}
            catch(InvalidDataException){/* Manual Hair A remains available if the bone relationship verifies. */}
            var found=new Scan(s,summary,Hash(h),Hash(b),Hash(m),Hash(reference),stock,chains,samples,names,parentSamples);
            await framework.RunOnFrameworkThread(()=>{Alive();if(Capture()!=s)throw new InvalidOperationException("Hair or collection changed during scan. Scan again.");scanned=found;status=summary.MovingNodes>0?$"Ready: {summary.Chains} compatible moving hair chain(s), {summary.MovingNodes} free nodes.":"This hair is not driven by compatible physics bones. A mesh/rig edit is required.";});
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
        if(disposed||!open||scanned!=expected)return false;
        try{return active is not null?StillActive():Capture()==expected.Snapshot;}catch{return false;}
    }
    bool PostPhysicsConflict()=>pluginInterface.InstalledPlugins.Any(p=>p.IsLoaded&&(string.Equals(p.InternalName,"LivePose",StringComparison.OrdinalIgnoreCase)||string.Equals(p.InternalName,"Brio",StringComparison.OrdinalIgnoreCase)));
    HairPoseSolver.Settings CurrentLiveSettings()=>new(liveStrength,liveClearance,liveRoot,liveChild,liveTurn,liveTranslateRoot,liveRotate,liveFollowAnchors,liveBackHug,liveDrapeClearance,liveDrapeStrength,liveUpperExtra,liveSmooth,liveIdleDeadband);
    HairPoseSolver.HairALiftSettings CurrentLiftSettings()=>new(liveHairALift,liveHairAAuto,liveHairABack,liveHairACombine,liveCombinedStrength,liveCombinedMove,liveCombinedTurn,liveRedOnly,liveReverseRed,liveSuppressProne);
    HairPoseSolver.HairALiftSettings? CurrentParentSettings()=>liveHairA?CurrentLiftSettings():null;
    HairPreferences CurrentPreferences()=>new(){Pose=CurrentLiveSettings(),Lift=CurrentLiftSettings(),PostPhysics=livePostPhysics,HairA=liveHairA,Mesh=liveMesh,FollowBack=followBack,AllowShared=allowShared};
    void LoadPreferences(HairPreferences p)
    {
        var pose=p.Pose!;var lift=p.Lift!;
        liveStrength=pose.Strength;liveClearance=pose.Clearance;liveRoot=pose.MaxRootTranslation;liveChild=pose.MaxChildTranslation;liveTurn=pose.MaxRotationDegrees;
        liveTranslateRoot=pose.TranslateRoot;liveRotate=pose.Rotate;liveFollowAnchors=pose.FollowAnchors;liveBackHug=pose.BackHug;
        liveDrapeClearance=pose.DrapeClearance;liveDrapeStrength=pose.DrapeStrength;liveUpperExtra=pose.ExtraUpperClearance;liveSmooth=pose.SmoothingSeconds;liveIdleDeadband=pose.IdleDeadband;
        liveHairALift=lift.Amount;liveHairAAuto=lift.Auto;liveHairABack=lift.BodyRelative;liveHairACombine=lift.Combine;
        liveCombinedStrength=lift.ChainStrength;liveCombinedMove=lift.ChainMove;liveCombinedTurn=lift.ChainRotation;
        liveRedOnly=lift.RedOnly;liveReverseRed=lift.ReverseRed;liveSuppressProne=lift.SuppressProne;
        livePostPhysics=p.PostPhysics;liveHairA=p.HairA;liveMesh=p.Mesh;followBack=p.FollowBack;allowShared=p.AllowShared;
    }
    void RememberPreferences(bool flush=false)
    {
        var current=CurrentPreferences().Normalized();long now=Environment.TickCount64;
        if(current!=pendingPreferences){pendingPreferences=current;preferenceSaveAt=now+600;}
        if(current==savedPreferences||(!flush&&now<preferenceSaveAt))return;
        try{current.Write(preferencePath);savedPreferences=current;}
        catch(Exception e){preferenceSaveAt=now+5000;log.Warning("Could not save hair preferences ({Type}).",e.GetType().Name);status="Hair settings apply for now, but could not be saved.";}
    }
    void StartLive()
    {
        if(scanned is not { } old||old.LiveChains.Length==0)return;
        var settings=CurrentLiveSettings();
        var hairA=CurrentParentSettings();
        var useMesh=hairA is null?liveMesh:hairA.Auto;var post=livePostPhysics;var drapedModel=previewModelBytes;
        Run(async()=>{
            var samples=useMesh?(hairA is not null?old.ParentSamples:drapedModel is not null?HairMeshClearance.Read(drapedModel,old.LiveChains.SelectMany(c=>c.NamedBones).Distinct()):old.MeshSamples):null;
            await framework.RunOnFrameworkThread(()=>{
            Alive();if(!LiveValid(old))throw new InvalidOperationException("Hair or collection changed. Scan again before live correction.");
            if(useMesh&&(samples is null||samples.Length==0))throw new InvalidOperationException("No compatible mesh samples. Disable mesh clearance and retry.");
            if(post&&PostPhysicsConflict())throw new InvalidOperationException("Disable LivePose and Brio before testing post-physics correction, then scan again. The framework mode remains available.");
            live.Start(old.Snapshot.Player,old.Snapshot.ObjectId,old.LiveChains,settings,()=>LiveValid(old)&&(!post||!PostPhysicsConflict()),samples,post,hairA,old.ModelBones);
            status="Live bone correction started. Clear your manual LivePose offsets before comparing.";
            });
        });
    }
    void StopLive()=>Run(async()=>await framework.RunOnFrameworkThread(()=>{live.Stop();status="Live bone correction stopped. Static physics preview, if active, remains."; }));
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
        if(previewSnapshot is not { } s||previewBytes is not { } bytes||live.Running)return;
        var model=previewModelBytes;
        Run(async()=>{bool current=await framework.RunOnFrameworkThread(StillActive);if(!current)throw new InvalidOperationException("The preview changed; scan again before exporting.");HairCollision.Export(s.Hair,bytes,path,model is null?null:s.Model,model);await framework.RunOnFrameworkThread(()=>status="Saved the static "+(model is null?"physics":"physics and drape weights")+" as a local PMP. Keep your original hair/body mods enabled; import this at higher priority.");});
    }
    internal bool TryClose(){if(busy){status="Wait for the current job.";return false;}try{RememberPreferences(true);Clear();open=false;dialogs.Reset();scanned=null;return true;}catch(Exception e){status=e.Message;return false;}}
    internal void Toggle(){if(open)TryClose();else if(!disposed){open=true;StartScan();}}
    internal void Draw()
    {
        if(disposed||!open)return;
        if(active is not null&&!busy&&Environment.TickCount64-lastCheck>3000){lastCheck=Environment.TickCount64;try{if(!StillActive()){Clear();scanned=null;status="Preview cleared because character, collection or physics resolution changed. Scan again.";}}catch{status="Couldn't verify preview. Clear it manually before switching character.";}}
        bool show=true;ImGui.SetNextWindowSize(new Vector2(510,330),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("Hair Collision (prototype)##XIVKitHair",ref show)){
            ImGui.TextWrapped("Experimental native hair physics. Scan the current hairstyle, preview, then look upward and turn your head. Rigid hair may need different weights or a custom rig.");
            ImGui.BeginDisabled(busy);if(ImGui.Button("Scan hair"))StartScan();
            if(scanned is { } scan){
                ImGui.TextWrapped($"Detected {scan.Summary.Chains} rigged chain(s), {scan.Summary.MovingNodes} movable nodes.");
                if(scan.StockBody)ImGui.TextWrapped("Using the stock body collision template because your active body physics lacks compatible anchors. Adjust clearance as needed.");
                ImGui.Checkbox("Allow preview in shared collection",ref allowShared);
                if(allowShared)ImGui.TextDisabled("Shared preview permission is remembered on this computer.");
                ImGui.BeginDisabled(scan.Summary.BackAnchors==0);ImGui.Checkbox("Follow back (strengthen spine springs)",ref followBack);ImGui.EndDisabled();
                if(scan.Summary.BackAnchors>0)ImGui.TextDisabled($"{scan.Summary.BackAnchors} existing back springs detected.");
                else ImGui.TextWrapped("No compatible back springs on this rig. Collision-only is available.");
                ImGui.BeginDisabled(scan.Summary.MovingNodes==0);if(ImGui.Button("Preview on character"))Preview();ImGui.EndDisabled();
                ImGui.SameLine();ImGui.BeginDisabled(active is null||live.Running);if(ImGui.Button("Save local .pmp"))dialogs.SaveFileDialog("Save displayed hair preview",".pmp","Hair Collision Fix",".pmp",(ok,p)=>{if(ok)Save(p);});ImGui.EndDisabled();
                if(live.Running&&ImGui.Button("Stop live correction##HairEmergency"))StopLive();
                if(ImGui.CollapsingHeader("Live bone correction (experimental)")){
                    ImGui.TextWrapped("Local player only, outside GPose. Live pose correction is independent of native physics and cannot be saved as a static PMP. Clear manual posing offsets. Mesh envelopes account for ordinary current bone scaling; extreme scales or unsupported reference skeletons may still be refused.");
                    ImGui.TextDisabled($"{scan.LiveChains.Length} compatible back chain(s); {scan.MeshSamples.Length} mesh samples.");
                    bool running=live.Running,tuningChanged=false;
                    bool ModeCheckbox(string label,ref bool value){
                        ImGui.BeginDisabled(running);bool changed=ImGui.Checkbox(label,ref value);ImGui.EndDisabled();return changed;
                    }
                    if(running)ImGui.TextWrapped("Sliders update live. Stop correction to change mode checkboxes.");
                    ImGui.TextDisabled("Live settings are remembered automatically.");
                    ImGui.BeginDisabled(running);if(ImGui.Button("Reset live settings to defaults"))LoadPreferences((new HairPreferences(){AllowShared=allowShared,FollowBack=followBack}).Normalized());ImGui.EndDisabled();
                    ModeCheckbox("Apply after hair physics (experimental hook)",ref livePostPhysics);
                    if(livePostPhysics)ImGui.TextWrapped("Disable LivePose and Brio first. This uses a native update hook only while live correction runs; unsupported game versions or unsafe callback threads are refused. Stop if anything jitters.");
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
                        if(liveHairAAuto){ImGui.TextDisabled($"{scan.ParentSamples.Length} candidate mesh samples (verified at start).");tuningChanged|=ImGui.SliderFloat("Hair A collision clearance (m)",ref liveClearance,.035f,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);tuningChanged|=ImGui.SliderFloat("Extra upper-back / neck clearance (m)",ref liveUpperExtra,0,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);}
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
                    ImGui.BeginDisabled(scan.MeshSamples.Length==0);ModeCheckbox("Mesh-envelope clearance (approximate)",ref liveMesh);ImGui.EndDisabled();
                    tuningChanged|=ImGui.SliderFloat("Live strength",ref liveStrength,.1f,1f,"%.2f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Live back clearance (m)",ref liveClearance,.035f,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Extra upper-back / neck clearance (m)",ref liveUpperExtra,0,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    if(liveUpperExtra>0)ImGui.TextWrapped("Adds clearance only above the middle spine, including the neck. Use with Back Hug to avoid lifting the lower hair. Large values or root moves may detach hair from the scalp.");
                    tuningChanged|=ImGui.SliderFloat("Max root move (m)",ref liveRoot,0,.25f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Max child move (m)",ref liveChild,.02f,liveBackHug?.40f:.24f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    tuningChanged|=ImGui.SliderFloat("Max rotation (deg)",ref liveTurn,0,liveBackHug?100:60,"%.0f",ImGuiSliderFlags.AlwaysClamp);
                    }
                    if(running&&tuningChanged)live.UpdateTuning(CurrentLiveSettings(),CurrentParentSettings());
                    ImGui.BeginDisabled(running||scan.LiveChains.Length==0);if(ImGui.Button("Start live correction"))StartLive();ImGui.EndDisabled();
                    if(live.Running){ImGui.SameLine();if(ImGui.Button("Stop live correction"))StopLive();}
                    ImGui.TextWrapped(live.Status);
                    if(live.Running)ImGui.TextDisabled($"Corrected bones: {live.CorrectedBones}");
                }
                if(ImGui.CollapsingHeader("Advanced options")){
                    ImGui.TextDisabled(Path.GetFileName(scan.Snapshot.Hair));ImGui.TextWrapped($"Existing torso-related shapes in hair physics: {scan.Summary.ExistingTorsoShapes}.");
                    ImGui.SliderFloat("Torso radius (m)",ref radius,.06f,.20f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    ImGui.SliderFloat("Extra clearance (m)",ref padding,0,.04f,"%.3f",ImGuiSliderFlags.AlwaysClamp);
                    ImGui.Checkbox("Continuous collision",ref continuous);
                    ImGui.BeginDisabled(!followBack||scan.Summary.BackAnchors==0);
                    ImGui.SliderFloat("Back hold multiplier",ref backHold,1f,20f,"%.1fx",ImGuiSliderFlags.AlwaysClamp);
                    ImGui.Checkbox("Extend collision to lower back",ref lowerBack);
                    ImGui.EndDisabled();
                    if(ImGui.Button("Reset recommended settings")){radius=HairCollision.DefaultRadius;padding=HairCollision.DefaultPadding;continuous=true;followBack=false;backHold=6f;lowerBack=true;segmentCapsules=widerSwing=reduceAnimationPull=lighterHair=moreSolverPasses=releaseFixedLength=pinExistingAnchor=false;drapeWeights=false;drapeAmount=.20f;}
                    if(ImGui.TreeNode("Mesh drape weight fallback (experimental)")){
                        ImGui.TextWrapped("Rebalance a small portion of verified back-hair weights toward an existing spine bone. This is a separate model preview, not a new rig. Try independently of live correction.");
                        ImGui.Checkbox("Drape weights toward spine",ref drapeWeights);
                        ImGui.BeginDisabled(!drapeWeights);ImGui.SliderFloat("Weight transfer",ref drapeAmount,.05f,.40f,"%.2f",ImGuiSliderFlags.AlwaysClamp);ImGui.EndDisabled();
                        ImGui.TreePop();
                    }
                    if(ImGui.TreeNode("Native physics experiments")){
                        ImGui.TextWrapped("Optional isolated tests. Enable one at a time and press Preview. The original spring/collision mode is unchanged when all are off.");
                        ImGui.Checkbox("Collide along whole segments",ref segmentCapsules);
                        ImGui.Checkbox("Allow wider bending",ref widerSwing);
                        ImGui.Checkbox("Reduce animation pull",ref reduceAnimationPull);
                        ImGui.Checkbox("Lighter hair (less gravity)",ref lighterHair);
                        ImGui.Checkbox("More solver passes",ref moreSolverPasses);
                        ImGui.Checkbox("Allow chain length adjustment",ref releaseFixedLength);
                        ImGui.Checkbox("Pin an existing back anchor (rigid test)",ref pinExistingAnchor);
                        if(ImGui.Button("Reset native experiments")){segmentCapsules=widerSwing=reduceAnimationPull=lighterHair=moreSolverPasses=releaseFixedLength=pinExistingAnchor=false;}
                        if(releaseFixedLength||pinExistingAnchor)ImGui.TextWrapped("Rigid pin or released length may cause stretching. Test separately; clear if it looks worse.");
                        foreach(var note in variantNotes)ImGui.TextWrapped(note);
                        ImGui.TreePop();
                    }
                    ImGui.TextWrapped("Torso is an approximate capsule. Shoulder and neck shapes use the active body physics where compatible. Too much clearance can make hair float; try a smaller radius.");
                }
            }
            if(active is not null&&ImGui.Button("Clear preview"))Run(async()=>await framework.RunOnFrameworkThread(()=>{Clear();status="Original hair physics restored.";}));
            ImGui.EndDisabled();ImGui.TextWrapped(status);ImGui.TextDisabled("Pause appearance sync. Rescan after changing hair or body.");dialogs.Draw();
        }ImGui.End();RememberPreferences();if(!show)TryClose();
    }
    public void Dispose(){if(disposed)return;RememberPreferences(true);disposed=true;lifetime.Cancel();open=false;dialogs.Reset();try{Clear();}catch(Exception e){log.Warning("Hair collision cleanup failed ({Type}); Penumbra restart clears temporary mods.",e.GetType().Name);}finally{live.Dispose();}}
}
