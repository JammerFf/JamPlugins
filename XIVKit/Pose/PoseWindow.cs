// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Plugin.Ipc;
using InstantEdit.Services.Animations;
using JTweaks;

namespace JamsPoseTool;

internal sealed class PoseWindow : IDisposable
{
    readonly IDalamudPluginInterface pi;

    readonly IFramework framework;
    readonly IDataManager data;
    readonly ISigScanner scanner;
    readonly IClientState client;
    readonly IObjectTable objects;
    readonly FileDialogManager dialogs=new();
    readonly ICallGateSubscriber<string> root;
    readonly ICallGateSubscriber<Dictionary<string,string>> modList;
    readonly ICallGateSubscriber<string,string> resolvePlayer;
    readonly ICallGateSubscriber<bool> penumbraEnabled;
    readonly ICallGateSubscriber<string,string,int> reloadMod;
    readonly ICallGateSubscriber<string,string,IReadOnlyDictionary<string,(string[],int)>?> availableSettings;
    readonly KitConfiguration config;
    readonly Func<bool> saveSettings;

    KeyValuePair<string,string>[] mods=[];
    List<PapChoice> maps=[];
    List<PapChoice> active=[];
    List<BoneEdit> edits=[];
    AnimationPap? pap;
    byte[]? source;
    int mod=-1,map=-1,clip=0;
    string filter="",mapFilter="",posePath="",skeletonPath="",skeletonOverride="",status="Refresh mods to begin.",name="LivePose adjustment";
    bool open,busy,ack,disposed,manual;
    string activeRace="",activeStatus="Choose the original mod.";
    public PoseWindow(IDalamudPluginInterface pi,IFramework framework,IDataManager data,ISigScanner scanner,IClientState client,IObjectTable objects,KitConfiguration config,Func<bool> saveSettings)
    {
        this.pi=pi;this.framework=framework;this.data=data;this.scanner=scanner;this.client=client;this.objects=objects;this.config=config;this.saveSettings=saveSettings;
        root=pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        modList=pi.GetIpcSubscriber<Dictionary<string,string>>("Penumbra.GetModList");
        resolvePlayer=pi.GetIpcSubscriber<string,string>("Penumbra.ResolvePlayerPath");
        penumbraEnabled=pi.GetIpcSubscriber<bool>("Penumbra.GetEnabledState");
        reloadMod=pi.GetIpcSubscriber<string,string,int>("Penumbra.ReloadMod.V5");
        availableSettings=pi.GetIpcSubscriber<string,string,IReadOnlyDictionary<string,(string[],int)>?>("Penumbra.GetAvailableModSettings.V5");

    }
    public bool Busy=>busy;
    public void Show()=>open=true;
    void Try(Action a){try{a();}catch(Exception e){status=e.Message;}}
    void Refresh()
    {
        mods=modList.InvokeFunc().OrderBy(x=>x.Value,StringComparer.OrdinalIgnoreCase).ToArray();
        mod=-1;maps=[];active=[];activeRace="";activeStatus="Choose the original mod.";ResetPap();status=mods.Length+" mods found. Select the original animation mod.";
    }
    void ResetPap(){map=-1;clip=0;source=null;pap=null;skeletonPath="";skeletonOverride="";ack=false;}
    void SelectMod(int i)
    {
        mod=i;maps=[];active=[];activeRace="";activeStatus="Reading selected mod.";mapFilter="";ResetPap();
        string dir=ModFiles.Under(root.InvokeFunc(),mods[i].Key);
        maps=ModFiles.List(dir);
        name=mods[mod].Value+" - LivePose";
        if(!manual)RefreshActive();else status="Choose the exact option and file.";
    }
    string CurrentRace()
    {
        var local=objects.LocalPlayer??throw new InvalidOperationException("Log in on the intended character first.");
        var c=local.Customize;
        return ModFiles.RaceCode(c[(int)CustomizeIndex.Race],c[(int)CustomizeIndex.Gender],c[(int)CustomizeIndex.Tribe]);
    }
    List<PapChoice> ResolveActive(string race)
    {
        if(!penumbraEnabled.InvokeFunc())throw new InvalidOperationException("Enable Penumbra first.");
        return ModFiles.ActiveForRace(maps,race,p=>resolvePlayer.InvokeFunc(p));
    }
    void RefreshActive()
    {
        active=[];ack=false;activeRace="";
        try
        {
            activeRace=CurrentRace();active=ResolveActive(activeRace);
            activeStatus=active.Count==0?"No active files for " + activeRace + ". Enable the original animation mod and disable older LivePose overrides, or use manual selection.":active.Count+" active animation file(s) for your character ("+activeRace+"). Every clip will be edited.";
            status=activeStatus;
        }
        catch(Exception ex){activeStatus=ex.Message;status=activeStatus;}
    }
    void SelectMap(int i)
    {
        ResetPap();map=i;
        var path=maps[i].LocalPath;
        if(new FileInfo(path).Length>AnimationPap.MaxFileSize)throw new InvalidDataException("Animation file too large.");
        var bytes=File.ReadAllBytes(path);
        var parsed=new AnimationPap(bytes);
        if(parsed.ModelType!=0||parsed.ModelId<1||parsed.ModelId>9999)throw new InvalidDataException("Not a supported human body PAP.");
        pap=parsed;source=bytes;
        string race="c"+pap.ModelId.ToString("D4");
        skeletonPath=$"chara/human/{race}/skeleton/base/b0001/skl_{race}b0001.sklb";
        name=mods[mod].Value+" - LivePose";
        status="Select the clip that this LivePose was made for.";
    }
    void ChoosePose(string path)
    {
        edits=[];posePath="";ack=false;
        if(!path.EndsWith(".livepose",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose .livepose, not a full .pose snapshot.");
        if(new FileInfo(path).Length>4_000_000)throw new InvalidDataException("Pose file too large.");
        edits=PoseInput.Parse(File.ReadAllText(path));posePath=path;
        status=edits.Count+" edited bone(s). Head, neck, root and other partials excluded.";
    }
    public void Draw()
    {
        if(disposed||(!open&&!busy))return;
        ImGui.SetNextWindowSize(new Vector2(660,500),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("LivePose to Mod (Testing)##XIVKitPose",ref open))
        {
            ImGui.TextWrapped("Choose the original mod and its matching .livepose. By default, use your active Penumbra settings and edit the whole animation.");
            if(busy)ImGui.TextWrapped("Baking and checking the animation. Please wait.");
            else
            {
                if(ImGui.Button("Refresh Penumbra mods"))Try(Refresh);
                ImGui.InputTextWithHint("##modfilter","Search mods",ref filter,200);
                if(ImGui.BeginCombo("Animation mod",mod>=0?mods[mod].Value:"Choose mod"))
                {
                    for(int i=0;i<mods.Length;i++)if(mods[i].Value.Contains(filter,StringComparison.OrdinalIgnoreCase))
                    {if(ImGui.Selectable(mods[i].Value+"##"+i,mod==i))Try(()=>SelectMod(i));}
                    ImGui.EndCombo();
                }
                if(ImGui.Checkbox("Manual file selection",ref manual)){ResetPap();if(!manual&&mod>=0)RefreshActive();}
                if(!manual&&mod>=0)
                {
                    ImGui.TextWrapped(activeStatus);
                    if(ImGui.Button("Refresh active Penumbra settings"))Try(RefreshActive);
                    if(active.Count>0&&ImGui.CollapsingHeader("Active animation details"))
                        foreach(var a in active)ImGui.BulletText(a.Option+" | "+a.GamePath);
                }
                if(manual){
                if(mod>=0)ImGui.TextDisabled(maps.Count==0?"No supported human animation files found.":maps.Count+" animation mappings found. Match the option and race to your source.");
                if(maps.Count>0)ImGui.InputTextWithHint("##papfilter","Filter options or race (e.g. c0201)",ref mapFilter,200);
                if(ImGui.BeginCombo("Option / PAP",map>=0?maps[map].ToString():"Choose animation file"))
                {
                    int visible=0;
                    for(int i=0;i<maps.Count;i++)if(maps[i].ToString().Contains(mapFilter,StringComparison.OrdinalIgnoreCase))
                    {visible++;if(ImGui.Selectable(maps[i]+"##"+i,map==i))Try(()=>SelectMap(i));}
                    if(visible==0)ImGui.TextDisabled(maps.Count==0?"No supported PAP files":"No matches for filter");
                    ImGui.EndCombo();
                }
                if(pap!=null)
                {
                    if(ImGui.BeginCombo("Animation clip",pap.Entries[clip].Name+" (binding "+pap.Entries[clip].Binding+")"))
                    {
                        for(int i=0;i<pap.Entries.Length;i++)if(ImGui.Selectable(pap.Entries[i].Name+" (binding "+pap.Entries[i].Binding+")##"+i,i==clip)){clip=i;ack=false;}
                        ImGui.EndCombo();
                    }
                    ImGui.TextWrapped("Source skeleton: "+skeletonPath);
                    if(ImGui.Button("Choose matching SKLB (optional)"))
                        dialogs.OpenFileDialog("Choose original animation skeleton",".sklb",(ok,path)=>{if(ok){skeletonOverride=path;ack=false;}});
                    if(skeletonOverride.Length>0){ImGui.TextWrapped(Path.GetFileName(skeletonOverride));ImGui.SameLine();if(ImGui.SmallButton("Use game skeleton")){skeletonOverride="";ack=false;}}
                }
                }
                DrawFolders();
                if(ImGui.Button("Choose LivePose"))
                    dialogs.OpenFileDialog("Choose saved Heels LivePose",".livepose",(ok,paths)=>{if(ok&&paths.Count==1)Try(()=>ChoosePose(paths[0]));},1,ModFiles.DialogFolder(config.PoseImportFolder),true);
                if(posePath.Length>0)ImGui.TextWrapped(Path.GetFileName(posePath));
                if(edits.Count>0&&ImGui.CollapsingHeader(edits.Count+" edited bones##poseBones"))foreach(var e in edits)ImGui.BulletText(e.Name+(PoseInput.Protected(e.Name)?" (protected)":e.Slot!=0||e.Partial!=0?" (skipped non-body)":e.Stacks.Any(s=>s.Ik && s.Position.LengthSquared()>1e-12f)?" (positional IK unsupported)":""));
                ImGui.InputText("Export / toggle name",ref name,140);
                ImGui.TextWrapped("Head, neck and root offsets are excluded. LivePose does not store its source animation.");
                ImGui.Checkbox("This LivePose matches the animation",ref ack);
                ImGui.BeginDisabled(!ack||(manual?source==null:active.Count==0)||edits.Count==0||string.IsNullOrWhiteSpace(name)||!client.IsLoggedIn);
                if(ImGui.Button("Export local .pmp"))
                    dialogs.SaveFileDialog("Save new Penumbra override",".pmp","Jam Pose",".pmp",(ok,path)=>{if(ok){if(manual)Start(path);else StartActive(path);}},ModFiles.DialogFolder(config.PoseExportFolder),true);
                ImGui.SameLine();
                ImGui.BeginDisabled(manual||mod<0);
                if(ImGui.Button("Add toggle to original mod"))ImGui.OpenPopup("Add LivePose toggle?##jamPoseToggle");
                ImGui.EndDisabled();
                ImGui.EndDisabled();
                if(ImGui.BeginPopupModal("Add LivePose toggle?##jamPoseToggle",ImGuiWindowFlags.AlwaysAutoResize))
                {
                    ImGui.TextWrapped("Create a disabled-by-default checkbox in the selected original mod. Original PAPs and options stay intact; its metadata is backed up. This toggle uses the current character and animation options.");
                    if(mod>=0)ImGui.TextWrapped(mods[mod].Value);
                    if(ImGui.Button("Create toggle")){ImGui.CloseCurrentPopup();StartActive(null,true);}
                    ImGui.SameLine();if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
                    ImGui.EndPopup();
                }
                ImGui.TextWrapped("For a separate PMP, import it above the original mod. For a toggle, enable the new checkbox in Penumbra. Disable the same Heels offset before testing. Native baking is experimental.");
                if(manual)ImGui.TextDisabled("Add toggle uses active Penumbra configuration, not manual file selection.");
            }
            ImGui.Separator();ImGui.TextWrapped(status);
        }
        ImGui.End();if(!busy)dialogs.Draw();
    }
    void DrawFolders()
    {
        if(!ImGui.CollapsingHeader("Default folders##poseFolders"))return;
        ImGui.TextWrapped("Heels poses: "+(string.IsNullOrEmpty(config.PoseImportFolder)?"Last used folder":config.PoseImportFolder));
        if(ImGui.Button("Choose import folder"))dialogs.OpenFolderDialog("Choose default Heels pose folder",(ok,path)=>{if(ok)Try(()=>SetFolder(path,true));},ModFiles.DialogFolder(config.PoseImportFolder),true);
        ImGui.SameLine();if(ImGui.SmallButton("Clear##poseImportFolder"))SetFolder("",true);
        ImGui.TextWrapped("PMP exports: "+(string.IsNullOrEmpty(config.PoseExportFolder)?"Last used folder":config.PoseExportFolder));
        if(ImGui.Button("Choose export folder"))dialogs.OpenFolderDialog("Choose default PMP export folder",(ok,path)=>{if(ok)Try(()=>SetFolder(path,false));},ModFiles.DialogFolder(config.PoseExportFolder),true);
        ImGui.SameLine();if(ImGui.SmallButton("Clear##poseExportFolder"))SetFolder("",false);
    }
    void SetFolder(string path,bool import)
    {
        var value=path.Length==0?"":ModFiles.DialogFolder(path)??throw new InvalidDataException("Choose an existing folder.");
        if(import)config.PoseImportFolder=value;else config.PoseExportFolder=value;
        status=saveSettings()?"Default folder saved.":"Folder set for this session only.";
    }
    async void Start(string output)
    {
        if(busy||!ack||disposed||source==null||pap==null||map<0||edits.Count==0||!client.IsLoggedIn)return;
        busy=true;status="Preparing source skeleton and animation.";
        var input=source;var selected=maps[map];var entry=clip;var offsetList=edits.ToList();var modName=name.Trim();
        var skPath=skeletonPath;var skOverride=skeletonOverride;
        try
        {
            if(File.Exists(output))throw new IOException("Please use a new .pmp path; no files are overwritten.");
            if(!output.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Output must be a .pmp.");
            // Native operations on game framework only. Explicit action, no ongoing hooks.
            byte[] generated=await framework.RunOnFrameworkThread(()=>{
                if(disposed||!client.IsLoggedIn)throw new InvalidOperationException("Log in before baking.");
                // Default to the base skeleton for the PAP header, not a different race's active skeleton.
                byte[] skeleton=skOverride.Length>0?ReadSkeleton(skOverride):data.GetFile(skPath)?.Data??throw new InvalidDataException("Game skeleton unavailable.");
                var native=new AnimationNative(scanner);
                return Bake.Run(native,input,skeleton,entry,offsetList,Path.Combine(pi.GetPluginConfigDirectory(),"temporary-bake"),automaticBase:skOverride.Length==0);
            });
            if(disposed)return;
            await Task.Run(()=>ModFiles.Save(output,modName,selected.GamePath,generated));
            status="Saved local PMP. Import it in Penumbra and enable above the original. No original files changed.";
        }
        catch(Exception ex){if(!disposed)status="Not exported: "+ex.Message;}
        finally{busy=false;}
    }
    async void StartActive(string? output,bool addToggle=false)
    {
        if(busy||!ack||disposed||manual||mod<0||active.Count==0||edits.Count==0||!client.IsLoggedIn)return;
        busy=true;status="Checking active Penumbra configuration.";
        var selected=active.ToList();var race=activeRace;var offsetList=edits.ToList();var modName=name.Trim();
        var modKey=mods[mod].Key;string? modDir=null;byte[]? originalManifest=null;
        try
        {
            if(!addToggle)
            {
                if(string.IsNullOrEmpty(output)||File.Exists(output))throw new IOException("Please use a new .pmp path; no files are overwritten.");
                if(!output.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Output must be a .pmp.");
            }
            if(selected.Count>32)throw new InvalidDataException("Too many active animation files; use manual selection for this mod.");
            // Confirm the same game path and actual effective mod file immediately before the explicit export.
            await framework.RunOnFrameworkThread(()=>{
                if(disposed||!client.IsLoggedIn||CurrentRace()!=race||!ResolveActive(race).SequenceEqual(selected))
                    throw new InvalidOperationException("Your character or active Penumbra settings changed. Refresh and confirm again.");
                if(addToggle)
                {
                    if(availableSettings.InvokeFunc(modKey,"")==null)throw new InvalidOperationException("Cannot read the selected original mod's settings through Penumbra.");
                    modDir=ModFiles.Under(root.InvokeFunc(),modKey);
                    if(selected.Any(x=>ModFiles.IsGeneratedToggleSource(modDir,x.LocalPath)))throw new InvalidOperationException("Disable existing LivePose toggles before adding a new edit.");
                    originalManifest=ModFiles.ToggleManifest(modDir);
                }
            });
            var inputs=await Task.Run(()=>{
                var list=new List<(PapChoice Choice,byte[] Bytes,AnimationPap Pap)>();long total=0;int clips=0;
                foreach(var choice in selected)
                {
                    var size=new FileInfo(choice.LocalPath).Length;total+=size;
                    if(size>AnimationPap.MaxFileSize||total>128*1024*1024)throw new InvalidDataException("Active animations exceed the batch size limit.");
                    var bytes=File.ReadAllBytes(choice.LocalPath);var parsed=new AnimationPap(bytes);
                    if(parsed.ModelType!=0||parsed.ModelId<1||parsed.ModelId>9999)throw new InvalidDataException("Not a supported human body PAP: "+choice.GamePath);
                    clips+=parsed.Entries.Select(e=>e.Binding).Distinct().Count();if(clips>64)throw new InvalidDataException("Active animations exceed the 64-clip limit; use manual selection.");
                    list.Add((choice,bytes,parsed));
                }
                return list;
            });
            var generated=new Dictionary<string,byte[]>(StringComparer.Ordinal);long outputBytes=0;
            var count=inputs.Sum(x=>x.Pap.Entries.Select(e=>e.Binding).Distinct().Count());int done=0;
            foreach(var input in inputs)
            {
                var bytes=input.Bytes;
                string sourceRace="c"+input.Pap.ModelId.ToString("D4",System.Globalization.CultureInfo.InvariantCulture);
                string skPath=$"chara/human/{sourceRace}/skeleton/base/b0001/skl_{sourceRace}b0001.sklb";
                var indices=input.Pap.Entries.Select((e,i)=>(e.Binding,Index:i)).GroupBy(x=>x.Binding).Select(g=>g.First().Index).ToArray();
                foreach(var entry in indices)
                {
                    status=$"Baking clip {done+1}/{count}: {Path.GetFileName(input.Choice.GamePath)}";
                    try
                    {
                        bytes=await framework.RunOnFrameworkThread(()=>{
                            if(disposed||!client.IsLoggedIn||CurrentRace()!=race||!penumbraEnabled.InvokeFunc())throw new InvalidOperationException("Character or Penumbra changed during export.");
                            string resolved=resolvePlayer.InvokeFunc(input.Choice.GamePath);
                            if(!Path.IsPathFullyQualified(resolved)||!Path.GetFullPath(resolved).Equals(input.Choice.LocalPath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("The selected animation changed during export.");
                            byte[] skeleton=data.GetFile(skPath)?.Data??throw new InvalidDataException("Game skeleton unavailable.");
                            return Bake.Run(new AnimationNative(scanner),bytes,skeleton,entry,offsetList,Path.Combine(pi.GetPluginConfigDirectory(),"temporary-bake"),allEntries:true);
                        });
                    }
                    catch(Exception ex){throw new InvalidDataException(Path.GetFileName(input.Choice.GamePath)+" / "+input.Pap.Entries[entry].Name+": "+ex.Message,ex);}
                    done++;
                    // Yield between clips; no long continuous loop on the game thread.
                    await Task.Delay(20);
                }
                outputBytes+=bytes.Length;if(outputBytes>256L*1024*1024)throw new InvalidDataException("Baked batch exceeds size limit.");
                generated.Add(input.Choice.GamePath,bytes);
            }
            if(disposed)return;
            if(!addToggle)
            {
                await Task.Run(()=>ModFiles.Save(output!,modName,generated));
                status=$"Saved local PMP with {generated.Count} animation file(s), {done} clip(s). Import above the original mod.";
            }
            else
            {
                status="Adding the new disabled-by-default toggle to the original mod.";
                var receipt=await framework.RunOnFrameworkThread(()=>{
                    if(disposed||!client.IsLoggedIn||CurrentRace()!=race||!ResolveActive(race).SequenceEqual(selected)||modDir!=ModFiles.Under(root.InvokeFunc(),modKey))
                        throw new InvalidOperationException("The original mod or active settings changed. Refresh and confirm again.");
                    foreach(var input in inputs)if(!File.ReadAllBytes(input.Choice.LocalPath).SequenceEqual(input.Bytes))throw new IOException("A source animation changed during baking.");
                    bool Reload(string? group)
                    {
                        if(reloadMod.InvokeFunc(modKey,"")!=0)return false;
                        var settings=availableSettings.InvokeFunc(modKey,"");
                        return settings!=null&&(group==null||settings.TryGetValue(group,out var option)&&option.Item2==1&&option.Item1.Contains("Use LivePose"));
                    }
                    return ModFiles.AddToggle(modDir!,originalManifest!,modName,generated,Path.Combine(pi.GetPluginConfigDirectory(),"pose-backups"),Reload);
                });
                if(disposed)return;
                ack=false;
                await framework.RunOnFrameworkThread(()=>{maps=ModFiles.List(modDir!);RefreshActive();});
                status=$"Added '{receipt.GroupName}' to the original mod. Enable its Use LivePose checkbox in Penumbra. Original animation files unchanged. Metadata backup: {receipt.BackupPath}";
            }
        }
        catch(Exception ex){if(!disposed){ack=false;status="Not exported: "+ex.Message;}}
        finally{busy=false;}
    }
    static byte[] ReadSkeleton(string path)
    {
        if(!path.EndsWith(".sklb",StringComparison.OrdinalIgnoreCase)||new FileInfo(path).Length>32_000_000)
            throw new InvalidDataException("Choose a valid source SKLB.");
        return File.ReadAllBytes(path);
    }
    public void Dispose()
    {
        disposed=true;open=false;
        dialogs.Reset();
    }
}
