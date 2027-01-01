using Dalamud.Bindings.ImGui;

namespace JTweaks.Hair;

internal sealed partial class HairWindow
{
    string? nativeExportProfile;
    string nativeExportStatus="";
    string DefaultNativeProfile=>Path.Combine(pluginInterface.GetPluginConfigDirectory(),"native-hair-calibration.json");

    void DrawNativeExporter()
    {
        if(!ImGui.CollapsingHeader("Export native hair as PMP (WIP)"))return;
        ImGui.TextWrapped("Fit native physics directly from the current original hair, body rig and live correction settings. No captures or calibration JSON needed. Experimental: currently supports compatible three-bone custom back-hair chains, not every hairstyle.");
        ImGui.BeginDisabled(busy);
        if(ImGui.Button("Export automatic PMP...")){
            dialogs.SaveFileDialog("Save automatic native hair PMP",".pmp","Automatic Native Hair",".pmp",(ok,path)=>{
                if(ok&&!disposed)ExportCalibratedNativeHair(null,path);
            });
        }
        ImGui.EndDisabled();
        if(ImGui.TreeNode("Reproduce an existing calibration (optional)")){
        ImGui.TextDisabled(nativeExportProfile is null?"Default local calibration profile":"Custom calibration profile selected");
        ImGui.BeginDisabled(busy);
        if(ImGui.Button("Choose calibration (.json)"))dialogs.OpenFileDialog("Choose local native hair calibration",".json",(ok,path)=>{
            if(!ok||string.IsNullOrEmpty(path)||disposed)return;
            Run(async()=>{
                try{_=HairNativeCalibrationProfile.ReadLocal(path);
                    if(!disposed)await framework.RunOnFrameworkThread(()=>{nativeExportProfile=path;nativeExportStatus="Calibration selected. Source and settings will be checked on export.";});}
                catch(Exception e)when(e is not OperationCanceledException){if(!disposed)await framework.RunOnFrameworkThread(()=>nativeExportStatus=e is InvalidDataException?e.Message:"Could not read the local calibration.");}
            });
        });
        if(nativeExportProfile is not null){ImGui.SameLine();if(ImGui.Button("Use default")){nativeExportProfile=null;nativeExportStatus="Default local calibration selected.";}}
        if(ImGui.Button("Export calibrated PMP..."))
        {
            string profile=nativeExportProfile??DefaultNativeProfile;
            dialogs.SaveFileDialog("Save native hair PMP",".pmp","Calibrated Native Hair",".pmp",(ok,path)=>{
                if(ok&&!disposed)ExportCalibratedNativeHair(profile,path);
            });
        }
        ImGui.EndDisabled();ImGui.TreePop();}
        ImGui.TextWrapped("Keep the original hair/body mods enabled; disable other exported hair PMP mods before export. Import the generated PMP at higher priority and turn live correction off to test. No mod is installed automatically.");
        if(nativeExportStatus.Length>0)ImGui.TextWrapped(nativeExportStatus);
    }

    string ResolveExportSkeleton(Snapshot s,string path,Func<string,bool> valid)
    {
        string Normalize(string x)=>Path.IsPathFullyQualified(x)?x:x.Replace('\\','/');
        var loaded=resources.InvokeFunc(new[]{s.Player}).FirstOrDefault()??new();
        var observed=loaded.Values.SelectMany(v=>v).Where(valid).Distinct(StringComparer.Ordinal).ToArray();
        if(observed.Length>0&&(observed.Length!=1||observed[0]!=path))throw new InvalidOperationException("The loaded skeleton does not uniquely match the active physics. Redraw and retry.");
        var actual=resolve.InvokeFunc(path);
        if(!string.IsNullOrEmpty(actual)){var resolved=Normalize(actual);if(resolved!=path)return resolved;}
        var alternative=loaded.Where(x=>x.Value.Contains(path)).Select(x=>Normalize(x.Key)).Where(x=>x!=path&&(Path.IsPathFullyQualified(x)||valid(x))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(alternative.Length>1)throw new InvalidOperationException("The loaded skeleton is not uniquely resolved.");
        return alternative.Length==1?alternative[0]:path;
    }

    void ExportCalibratedNativeHair(string? profilePath,string path)
    {
        if(busy||disposed)return;
        nativeExportStatus=profilePath is null?"Fitting native physics to generated poses...":"Checking calibration and rebuilding native physics...";
        Run(async()=>{
            try{
                var profile=profilePath is null?null:HairNativeCalibrationProfile.ReadLocal(profilePath);
                void VerifyMode()
                {
                    Alive();
                    if(active is not null||PostPhysicsConflict())throw new InvalidOperationException("Clear static previews and manual posing conflicts before export.");
                    if(!liveHairA||!livePostPhysics||!liveHairAAuto||!liveHairABack||!liveHairACombine||!liveRedOnly)
                        throw new InvalidOperationException("Use the calibrated post-physics, automatic body-relative Hair A and red-axis combined settings.");
                }
                var bundle=await framework.RunOnFrameworkThread(()=>{
                    VerifyMode();var s=Capture();var hs=HairCollision.SkeletonForPhysics(s.Hair);var bs=HairCollision.SkeletonForPhysics(s.Body);
                    return (s,hs,bs,HairSource:ResolveExportSkeleton(s,hs,HairCollision.IsHairSkeleton),BodySource:ResolveExportSkeleton(s,bs,HairCollision.IsBodySkeleton),Settings:CurrentLiveSettings(),Lift:CurrentLiftSettings());
                });
                async Task<NativeHairExport.Assets> LoadAssets()
                {
                    var (hair,body,model)=await ReadAll(bundle.s);
                    var sk=await Read(bundle.hs,bundle.HairSource,16*1024*1024);
                    var activeBodySkeleton=await Read(bundle.bs,bundle.BodySource,16*1024*1024);
                    // Schema 2 pins the active modded rig and the separately fitted vanilla reference.
                    // Read only the same game-resource path directly from the game data.
                    var stock=profile?.Schema==2?await Read(bundle.bs,bundle.bs,16*1024*1024):null;
                    var bsk=profile is null?activeBodySkeleton:HairNativeCalibrationProfile.SelectBodyReference(profile,activeBodySkeleton,stock);
                    return new(model,sk,hair,body,bundle.s.Model,bundle.s.Hair,bundle.hs,Hash(sk),Hash(bsk),bsk);
                }
                void VerifySnapshot()
                {
                    VerifyMode();
                    if(Capture()!=bundle.s||ResolveExportSkeleton(bundle.s,bundle.hs,HairCollision.IsHairSkeleton)!=bundle.HairSource||ResolveExportSkeleton(bundle.s,bundle.bs,HairCollision.IsBodySkeleton)!=bundle.BodySource||CurrentLiveSettings()!=bundle.Settings||CurrentLiftSettings()!=bundle.Lift)
                        throw new InvalidOperationException("Hair, body, skeleton or correction settings changed during export. Retry.");
                }
                var assets=await LoadAssets();
                await framework.RunOnFrameworkThread(VerifySnapshot);
                // CPU-only fitting stays off the game/framework thread; no temporary mods or transforms.
                NativeHairLiftFitter.AutomaticContactResult? automatic=null;NativeHairExport.Result result;
                if(profile is null){automatic=NativeHairLiftFitter.FitAutomaticContacts(assets,bundle.Settings,bundle.Lift,lifetime.Token);result=automatic.Result;}
                else result=HairNativeCalibrationProfile.Build(profile,assets,bundle.Settings,bundle.Lift,lifetime.Token);
                await framework.RunOnFrameworkThread(VerifySnapshot);
                // Re-read asset bytes; same on-disk filenames may have been modified while fitting.
                var latestAssets=await LoadAssets();
                if(profile is not null)HairNativeCalibrationProfile.VerifyInputs(profile,latestAssets,bundle.Settings,bundle.Lift);
                else if(!assets.Model.AsSpan().SequenceEqual(latestAssets.Model)||!assets.HairPhysics.AsSpan().SequenceEqual(latestAssets.HairPhysics)||!assets.BodyPhysics.AsSpan().SequenceEqual(latestAssets.BodyPhysics)||!assets.Skeleton.AsSpan().SequenceEqual(latestAssets.Skeleton)||!assets.BodySkeleton!.AsSpan().SequenceEqual(latestAssets.BodySkeleton!))
                    throw new InvalidOperationException("The original hair/body assets changed while fitting. Retry.");
                var mods=pluginInterface.GetIpcSubscriber<Dictionary<string,string>>("Penumbra.GetModList");
                var modRoot=pluginInterface.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
                var inventory=await framework.RunOnFrameworkThread(()=>{VerifySnapshot();return(Root:modRoot.InvokeFunc(),Keys:mods.InvokeFunc().Keys.Order(StringComparer.Ordinal).ToArray());});
                var occupied=HairExportEst.Installed(inventory.Root,inventory.Keys,lifetime.Token);
                void VerifyInventory(){VerifySnapshot();if(modRoot.InvokeFunc()!=inventory.Root||!mods.InvokeFunc().Keys.Order(StringComparer.Ordinal).SequenceEqual(inventory.Keys))throw new InvalidOperationException("Installed mods changed during export. Retry.");}
                ushort id=await framework.RunOnFrameworkThread(()=>{
                    VerifyInventory();return HairExportEst.Reserve(Path.Combine(pluginInterface.GetPluginConfigDirectory(),"native-hair-est"),occupied,q=>HairExportEst.Paths(q).Any(p=>data.FileExists(p)||resolve.InvokeFunc(p)!=p));
                });
                var latest=HairExportEst.Installed(inventory.Root,inventory.Keys,lifetime.Token);
                await framework.RunOnFrameworkThread(VerifyInventory);
                Alive();NativeHairExport.ExportCandidate(assets,result,id,path,q=>latest.Contains(q));
                if(!disposed)await framework.RunOnFrameworkThread(()=>nativeExportStatus=automatic is null?"Export complete: the model, skeleton and physics match the calibrated reference exactly. Import the local PMP and disable live correction before testing.":automatic.Report.UsedTurnOnly?"Automatic turn-only export complete: no material lift was predicted at these settings. Import and test with live correction disabled.":automatic.Report.UsedCarrierOnly?"Automatic export complete (low-lift carrier only): the bounded fit did not need additional contact constraints. Native motion is unverified; import and test with live correction disabled.":$"Automatic export complete{(automatic.Report.UsedConservativeFallback?" (conservative fallback)":"")}: {automatic.Report.Planes} planes, {automatic.Report.Spheres} spheres, {100*(1-automatic.Report.HeldAfter/automatic.Report.HeldBefore):F0}% lower held-out synthetic fit loss. Native motion is unverified; import and test with live correction disabled. {(automatic.Report.UsedConservativeFallback?"Stronger clearance failed motion guards, so the conservative fit was used.":"")}");
            }catch(Exception e)when(e is not OperationCanceledException){
                if(!disposed)await framework.RunOnFrameworkThread(()=>nativeExportStatus=e is FileNotFoundException?"Calibration profile or source file not found. Choose the matching local calibration and original hair/body.":e is InvalidDataException or InvalidOperationException or IOException?e.Message:"Native export failed safely; no PMP was written.");
            }
        });
    }
}
