using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace JTweaks.Hair;

// No internal loader calls, process injection, or forced unload. The user arms
// installation explicitly and completes the ordinary Dalamud unload themselves.
internal sealed class HairPatchInstaller:IDisposable
{
    readonly IDalamudPluginInterface pi;
    readonly IFramework framework;
    readonly ICallGateSubscriber<(int,int)> heelsApi,livePoseApi;
    readonly object gate=new();
    Guid armedId;
    long expires,unloadedAt;
    bool restore,disposed,hairPaused,awaitingReload,readyForClick,applyRequested;
    long reloadReadyAt;
    string status="Optional. Install only if you want smooth mixed-group syncing.";
    string observed="Checking installed Simple Heels...";
    long nextObserve;
    readonly string roaming,local;
    readonly Func<long> clock;
    readonly Func<Stream> payload;
    internal HairPatchInstaller(IDalamudPluginInterface pi,IFramework framework,Func<long>? clock=null,string? roaming=null,string? local=null,Func<Stream>? payload=null)
    {
        this.pi=pi;this.framework=framework;this.clock=clock??(()=>Environment.TickCount64);
        this.roaming=roaming??Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        this.local=local??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        this.payload=payload??(()=>typeof(HairPatchFile).Assembly.GetManifestResourceStream(HairPatchFile.Resource)??throw new InvalidDataException("Missing bundled filter patch."));
        heelsApi=pi.GetIpcSubscriber<(int,int)>("SimpleHeels.ApiVersion");
        livePoseApi=pi.GetIpcSubscriber<(int,int)>("LivePose.ApiVersion");
        pi.ActivePluginsChanged+=OnPluginsChanged;
    }
    IExposedPlugin? Matching()
    {
        var matches=pi.InstalledPlugins.Where(p=>p.InternalName=="SimpleHeels").ToArray();
        if(matches.Length!=1)return null;
        var p=matches[0];return p.Version==new Version(HairPatchFile.Version)&&!p.IsDev&&!p.IsTesting&&!p.IsBanned&&!p.IsOutdated&&
            !p.Manifest.ScheduledForDeletion&&p.Manifest.RepoUrl=="https://github.com/Caraxi/SimpleHeels"?p:null;
    }
    void OnPluginsChanged(IActivePluginsChangedEventArgs args)
    {
        lock(gate){
            if(disposed||armedId==Guid.Empty)return;
            if(!args.AffectedPlugins.Any(p=>p.InternalName=="SimpleHeels"&&p.WorkingPluginId==armedId))return;
            readyForClick=false;applyRequested=false;
            if(args.Kind==PluginListInvalidationKind.Unloaded)unloadedAt=clock();
            else{armedId=Guid.Empty;unloadedAt=0;awaitingReload=true;reloadReadyAt=0;status="Simple Heels changed or reloaded. Arm the installer again if needed.";}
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
    void Arm(bool undo)
    {
        var p=Matching();if(p is null||!p.IsLoaded){status="Enable the matching Simple Heels first, then prepare and disable it so XIVKit can verify the unload.";return;}
        lock(gate){armedId=p.Manifest.WorkingPluginId;restore=undo;unloadedAt=0;expires=clock()+180000;hairPaused=false;awaitingReload=false;reloadReadyAt=0;readyForClick=false;applyRequested=false;}
        status="Pausing live hair correction. Wait for the next instruction before disabling Heels.";
    }
    void Apply()
    {
        if(!Safe()){status="Waiting for a confirmed unload and inactive IPC. Do not enable Heels yet.";return;}
        try{
            status=HairPatchFile.Apply(roaming,local,restore,Safe,payload);
        }catch(Exception e){status="Patch not completed: "+(e is InvalidOperationException or InvalidDataException?e.Message:e.GetType().Name)+". No automatic retry.";}
        finally{lock(gate){armedId=Guid.Empty;unloadedAt=0;awaitingReload=true;reloadReadyAt=0;readyForClick=false;applyRequested=false;}nextObserve=0;}
    }
    internal bool PauseHair {get{lock(gate)return !disposed&&(armedId!=Guid.Empty||awaitingReload);}}
    internal void MarkHairPaused()
    {
        lock(gate){if(armedId!=Guid.Empty&&!hairPaused){hairPaused=true;status="Hair correction safely paused. Open /xlplugins and disable Simple Heels. Leave it disabled and return here to install.";}}
    }
    void Cancel(string message)
    {
        lock(gate){awaitingReload=unloadedAt!=0;armedId=Guid.Empty;unloadedAt=0;hairPaused=false;reloadReadyAt=0;readyForClick=false;applyRequested=false;status=message;}
    }
    internal void Tick()
    {
        bool doApply;
        lock(gate){
            if(disposed)return;
            long now=clock();
            if(armedId!=Guid.Empty&&now>expires)Cancel("Installer timed out. No changes made. Enable Heels if you disabled it.");
            if(awaitingReload){
                // Allow the module's normal deferred initialization to finish before reinstalling native hooks.
                bool loaded=pi.InstalledPlugins.Any(p=>p.InternalName=="SimpleHeels"&&p.IsLoaded)&&ApiStillAvailable();
                if(!loaded)reloadReadyAt=0;
                else if(reloadReadyAt==0)reloadReadyAt=now+2000;
                else if(now>=reloadReadyAt){awaitingReload=false;hairPaused=false;reloadReadyAt=0;status="Simple Heels re-enabled. Hair correction resumes automatically.";}
            }
            readyForClick=Safe();doApply=applyRequested;applyRequested=false;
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
        ImGui.TextWrapped("This changes only the verified LivePose.dll bundled in Simple Heels "+HairPatchFile.Version+" and saves the original. No game restart is normally needed; Simple Heels must be manually disabled and re-enabled. If unload fails, do not force it.");
        if(!armed&&!waiting){
            if(ImGui.Button("Prepare filter install"))Arm(false);
            ImGui.SameLine();if(ImGui.Button("Prepare restore original"))Arm(true);
        }else if(armed){
            ImGui.BeginDisabled(!safe);if(ImGui.Button(restore?"Restore verified original now":"Install verified filter now")){lock(gate){if(readyForClick)applyRequested=true;}}ImGui.EndDisabled();
            ImGui.SameLine();if(ImGui.Button("Cancel"))Cancel("Cancelled; no changes made. Enable Heels if you disabled it.");
            if(!safe)ImGui.TextWrapped("Waiting for Dalamud's completed unload event. If Heels was already off, enable it and disable it again.");
        }
        if(waiting){ImGui.TextWrapped("Re-enable Simple Heels in /xlplugins to resume hair correction.");if(ImGui.Button("Resume hair without Heels")){lock(gate){awaitingReload=false;hairPaused=false;reloadReadyAt=0;}status="Resuming ordinary local correction; no patch action remains.";}}
        ImGui.TextWrapped(status);
    }
    public void Dispose(){lock(gate){disposed=true;armedId=Guid.Empty;unloadedAt=0;}pi.ActivePluginsChanged-=OnPluginsChanged;}
}
