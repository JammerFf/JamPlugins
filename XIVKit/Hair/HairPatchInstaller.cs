using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace JTweaks.Hair;

// No internal loader calls, process injection, or forced unload. Optionally use
// Dalamud's normal temporary plugin commands after explicit installer consent.
internal sealed class HairPatchInstaller:IDisposable
{
    readonly IDalamudPluginInterface pi;
    readonly IFramework framework;
    readonly ICallGateSubscriber<(int,int)> heelsApi,livePoseApi;
    readonly object gate=new();
    Guid armedId,reloadId;
    long expires,unloadedAt,disableDeadline,enableDeadline;
    bool restore,disposed,hairPaused,awaitingReload,readyForClick,applyRequested,automatic,disableSent,enablePending,enableSent;
    long reloadReadyAt;
    string status="Optional. Install only if you want smooth mixed-group syncing.";
    string observed="Checking installed Simple Heels...", outcome="";
    long nextObserve;
    readonly string roaming,local;
    readonly Func<long> clock;
    readonly Func<Stream> payload;
    readonly Func<string,bool>? processCommand,hasCommand;
    const string DisableCommand="/xldisableplugintemp",EnableCommand="/xlenableplugintemp";
    internal HairPatchInstaller(IDalamudPluginInterface pi,IFramework framework,Func<long>? clock=null,string? roaming=null,string? local=null,Func<Stream>? payload=null,Func<string,bool>? processCommand=null,Func<string,bool>? hasCommand=null)
    {
        this.pi=pi;this.framework=framework;this.clock=clock??(()=>Environment.TickCount64);this.processCommand=processCommand;this.hasCommand=hasCommand;
        this.roaming=roaming??Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        this.local=local??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        this.payload=payload??(()=>typeof(HairPatchFile).Assembly.GetManifestResourceStream(HairPatchFile.Resource)??throw new InvalidDataException("Missing bundled filter patch."));
        heelsApi=pi.GetIpcSubscriber<(int,int)>("SimpleHeels.ApiVersion");
        livePoseApi=pi.GetIpcSubscriber<(int,int)>("LivePose.ApiVersion");
        pi.ActivePluginsChanged+=OnPluginsChanged;
    }
    IExposedPlugin? Matching()
    {
        var matches=pi.InstalledPlugins.Where(p=>p.InternalName=="SimpleHeels"||p.Name.Equals("SimpleHeels",StringComparison.CurrentCultureIgnoreCase)).ToArray();
        if(matches.Length!=1)return null;
        var p=matches[0];return p.InternalName=="SimpleHeels"&&p.Version==new Version(HairPatchFile.Version)&&!p.IsDev&&!p.IsTesting&&!p.IsBanned&&!p.IsOutdated&&
            !p.Manifest.ScheduledForDeletion&&p.Manifest.RepoUrl=="https://github.com/Caraxi/SimpleHeels"?p:null;
    }
    void OnPluginsChanged(IActivePluginsChangedEventArgs args)
    {
        lock(gate){
            if(disposed||armedId==Guid.Empty)return;
            if(!args.AffectedPlugins.Any(p=>p.InternalName=="SimpleHeels"&&p.WorkingPluginId==armedId))return;
            readyForClick=false;applyRequested=false;
            if(args.Kind==PluginListInvalidationKind.Unloaded)unloadedAt=clock();
            else{reloadId=armedId;armedId=Guid.Empty;unloadedAt=0;automatic=false;enablePending=false;awaitingReload=true;reloadReadyAt=0;outcome="Simple Heels changed or reloaded before the patch operation completed.";status=outcome;}
        }
    }
    bool ApiStillAvailable()
    {
        try{_=heelsApi.InvokeFunc();return true;}catch{}
        try{_=livePoseApi.InvokeFunc();return true;}catch{}
        return false;
    }
    bool Safe()
    {
        if(disposed||!framework.IsInFrameworkUpdateThread)return false;
        lock(gate){
            var now=clock();
            if(!hairPaused||armedId==Guid.Empty||unloadedAt<=0||now<unloadedAt+1000||now>expires)return false;
            var p=Matching();return p is not null&&p.Manifest.WorkingPluginId==armedId&&!p.IsLoaded&&!ApiStillAvailable();
        }
    }
    bool CommandsAvailable()
    {
        try{return processCommand is not null&&hasCommand is not null&&hasCommand(DisableCommand)&&hasCommand(EnableCommand);}catch{return false;}
    }
    bool DispatchTemp(string command,Guid id)
    {
        if(!framework.IsInFrameworkUpdateThread||!CommandsAvailable())return false;
        var p=Matching();if(p is null||p.Manifest.WorkingPluginId!=id)return false;
        // Fixed exact internal name, never a user supplied command or collection.
        try{return processCommand!(command+" SimpleHeels");}catch{return false;}
    }
    void Arm(bool undo,bool auto=false)
    {
        var p=Matching();if(p is null||!p.IsLoaded){status="Enable the matching Simple Heels first, then prepare and disable it so XIVKit can verify the unload.";return;}
        if(auto){
            if(!CommandsAvailable()){status="Temporary plugin commands unavailable. Use the manual installer instead.";return;}
            try{string hash=HairPatchFile.Hash(HairPatchFile.Target(roaming));
                if(hash==(undo?HairPatchFile.OriginalHash:HairPatchFile.PatchHash)){status=undo?"Original already installed.":"Matching filter already installed.";return;}
                if(hash!=(undo?HairPatchFile.PatchHash:HairPatchFile.OriginalHash)){status="Unverified LivePose DLL. Nothing changed.";return;}
            }catch{status="Could not verify the installed DLL. Nothing changed.";return;}
        }
        lock(gate){armedId=p.Manifest.WorkingPluginId;restore=undo;unloadedAt=0;expires=clock()+180000;hairPaused=false;awaitingReload=false;reloadReadyAt=0;readyForClick=false;applyRequested=false;automatic=auto;disableSent=false;enablePending=false;enableSent=false;reloadId=Guid.Empty;outcome="";}
        status="Pausing live hair correction. Wait for the next instruction before disabling Heels.";
    }
    void Apply()
    {
        if(!Safe()){status="Waiting for a confirmed unload and inactive IPC. Do not enable Heels yet.";return;}
        Guid id=armedId;bool autoReload=automatic;
        try{
            status=HairPatchFile.Apply(roaming,local,restore,Safe,payload);
        }catch(Exception e){status="Patch not completed: "+(e is InvalidOperationException or InvalidDataException?e.Message:e.GetType().Name)+". No automatic retry.";}
        finally{lock(gate){outcome=status;reloadId=id;armedId=Guid.Empty;unloadedAt=0;awaitingReload=true;reloadReadyAt=0;readyForClick=false;applyRequested=false;automatic=false;enablePending=autoReload;enableSent=false;}nextObserve=0;}
    }
    internal bool PauseHair {get{lock(gate)return !disposed&&(armedId!=Guid.Empty||awaitingReload);}}
    internal void MarkHairPaused()
    {
        lock(gate){if(armedId!=Guid.Empty&&!hairPaused){hairPaused=true;status=automatic?"Hair correction safely paused. Requesting temporary Simple Heels unload...":"Hair correction safely paused. Open /xlplugins and disable Simple Heels. Leave it disabled and return here to install.";}}
    }
    void Cancel(string message)
    {
        lock(gate){reloadId=armedId;enablePending=disableSent;enableSent=false;awaitingReload=unloadedAt!=0||enablePending;armedId=Guid.Empty;unloadedAt=0;automatic=false;hairPaused=false;reloadReadyAt=0;readyForClick=false;applyRequested=false;outcome=message;status=message;}
    }
    internal void Tick()
    {
        bool doApply;
        lock(gate){
            if(disposed)return;
            long now=clock();
            if(armedId!=Guid.Empty&&now>expires)Cancel("Installer timed out. No changes made. Enable Heels if you disabled it.");
            if(armedId!=Guid.Empty&&automatic&&hairPaused&&!disableSent&&unloadedAt==0){
                bool sent=DispatchTemp(DisableCommand,armedId);disableSent=sent;disableDeadline=now+20000;
                if(sent)status="Waiting for Dalamud to finish unloading Simple Heels...";
                else{automatic=false;status="Could not queue automatic unload. Disable Simple Heels manually, then return here.";}
            }
            if(armedId!=Guid.Empty&&automatic&&disableSent&&unloadedAt==0&&now>disableDeadline){
                automatic=false;status="Automatic unload did not complete (Simple Heels may be in multiple collections). Disable it manually or cancel; the DLL is untouched.";
            }
            if(awaitingReload){
                if(enablePending){
                    enablePending=false;enableSent=true;enableDeadline=now+20000;
                    bool known=false;try{string hash=HairPatchFile.Hash(HairPatchFile.Target(roaming));known=hash==HairPatchFile.OriginalHash||hash==HairPatchFile.PatchHash;}catch{}
                    if(known&&DispatchTemp(EnableCommand,reloadId))status=outcome+" Requesting temporary re-enable...";
                    else{enableSent=false;status=outcome+" Re-enable Simple Heels manually in /xlplugins.";}
                }
                // Allow the module's normal deferred initialization to finish before reinstalling native hooks.
                bool loaded=pi.InstalledPlugins.Any(p=>p.InternalName=="SimpleHeels"&&p.IsLoaded)&&ApiStillAvailable();
                if(!loaded){reloadReadyAt=0;if(enableSent&&now>enableDeadline){enableSent=false;status=outcome+" Automatic re-enable did not complete. Enable Simple Heels manually.";}}
                else if(reloadReadyAt==0)reloadReadyAt=now+2000;
                else if(now>=reloadReadyAt){awaitingReload=false;hairPaused=false;reloadReadyAt=0;enableSent=false;status=outcome+" Simple Heels re-enabled; hair correction resumes automatically.";}
            }
            readyForClick=Safe();doApply=applyRequested||(automatic&&readyForClick);applyRequested=false;
        }
        if(doApply)Apply();
    }
    internal void Draw()
    {
        if(disposed)return;
        if(!ImGui.CollapsingHeader("LivePose filter installation (optional)"))return;
        long now=clock();
        if(now>=nextObserve){nextObserve=now+2000;try{
            var p=Matching();if(p is null)observed="Requires installed Simple Heels "+HairPatchFile.Version+" (original repository).";
            else {string hash=HairPatchFile.Hash(HairPatchFile.Target(roaming));observed=hash==HairPatchFile.PatchHash?"Matching filter patch is installed.":hash==HairPatchFile.OriginalHash?"Matching original LivePose is installed.":"Unrecognized LivePose version; installer will refuse.";}
        }catch{observed="Unable to verify installed LivePose DLL.";}}
        bool armed,waiting,safe;lock(gate){armed=armedId!=Guid.Empty;waiting=awaitingReload;safe=readyForClick&&!applyRequested;}
        ImGui.TextWrapped(observed);
        ImGui.TextWrapped("This changes only the verified LivePose.dll bundled in Simple Heels "+HairPatchFile.Version+" and saves the original. The automatic installer temporarily reloads Heels through Dalamud's built-in plugin commands, without changing your saved collection preferences.");
        if(!armed&&!waiting){
            ImGui.BeginDisabled(!CommandsAvailable());
            if(ImGui.Button("Install filter automatically"))Arm(false,true);
            ImGui.SameLine();if(ImGui.Button("Restore original automatically"))Arm(true,true);
            ImGui.EndDisabled();
            if(ImGui.TreeNode("Manual installation fallback")){
                if(ImGui.Button("Prepare filter install"))Arm(false);
                ImGui.SameLine();if(ImGui.Button("Prepare restore original"))Arm(true);
                ImGui.TreePop();
            }
        }else if(armed){
            if(!automatic){ImGui.BeginDisabled(!safe);if(ImGui.Button(restore?"Restore verified original now":"Install verified filter now")){lock(gate){if(readyForClick)applyRequested=true;}}ImGui.EndDisabled();}
            ImGui.SameLine();if(ImGui.Button("Cancel"))Cancel("Cancelled; no changes made. Enable Heels if you disabled it.");
            if(!safe&&!automatic)ImGui.TextWrapped("Waiting for Dalamud's completed unload event. If Heels was already off, enable it and disable it again.");
        }
        if(waiting){ImGui.TextWrapped(enableSent?"Waiting for Simple Heels to reload...":"Re-enable Simple Heels in /xlplugins to resume hair correction.");if(ImGui.Button("Resume hair without Heels")){lock(gate){awaitingReload=false;hairPaused=false;reloadReadyAt=0;}status="Resuming ordinary local correction; no patch action remains.";}}
        ImGui.TextWrapped(status);
    }
    public void Dispose(){lock(gate){disposed=true;armedId=Guid.Empty;unloadedAt=0;}pi.ActivePluginsChanged-=OnPluginsChanged;}
}
