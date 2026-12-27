// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Plugin.Ipc;
using InstantEdit.Services.Animations;
using JTweaks;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using ActionTimeline = Lumina.Excel.Sheets.ActionTimeline;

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
    int mod=-1;
    string filter="",posePath="",status="",name="LivePose adjustment";
    bool open,busy,disposed,scanning,forceExport;
    string? detectedAnimation;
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
    async void Refresh()
    {
        if(busy||disposed)return;
        busy=true;scanning=true;
        try
        {
            await framework.RunOnFrameworkThread(()=>{
                if(disposed)return;
                mods=modList.InvokeFunc().OrderBy(x=>x.Value,StringComparer.OrdinalIgnoreCase).ToArray();
                mod=-1;maps=[];active=[];edits=[];posePath="";filter="";detectedAnimation=null;activeRace="";activeStatus="Choose the original mod.";status="";
                if(!client.IsLoggedIn||!penumbraEnabled.InvokeFunc())return;
                try
                {
                    var gamePaths=CurrentAnimationPaths();
                    var match=ModFiles.DetectAnimation(root.InvokeFunc(),mods.Select(x=>x.Key),gamePaths,p=>resolvePlayer.InvokeFunc(p),ModFiles.List);
                    if(match!=null)
                    {
                        int index=Array.FindIndex(mods,x=>x.Key.Equals(match.ModKey,StringComparison.OrdinalIgnoreCase));
                        if(index>=0)
                        {
                            SelectMod(index,match.GamePath);
                            if(active.Any(x=>x.GamePath==match.GamePath))
                            {
                                status="";
                                return;
                            }
                            mod=-1;maps=[];active=[];detectedAnimation=null;
                        }
                    }
                    status="No unique current animation mod detected. Choose a mod.";
                }
                catch(Exception){mod=-1;maps=[];active=[];detectedAnimation=null;status="Could not detect the current animation. Choose a mod.";}
            });
        }
        catch(Exception ex){if(!disposed)status=ex.Message;}
        finally{scanning=false;busy=false;}
    }
    unsafe string[] CurrentAnimationPaths()
    {
        var local=objects.LocalPlayer;
        if(!client.IsLoggedIn||local==null||local.Address==0)return [];
        var actor=(Character*)local.Address;
        if(actor->DrawObject==null)return [];
        var sequencer=&actor->Timeline.TimelineSequencer;
        if(sequencer->Parent!=actor)return [];
        // Inspect only the active base and upper-body timeline IDs, no hooks.
        // Facial, additive, lips, parts and overlay slots are not body poses.
        uint[] ids=[sequencer->TimelineIds[0],sequencer->TimelineIds[1]];
        var race=CurrentRace();
        var sheet=data.GetExcelSheet<ActionTimeline>();
        var paths=new List<string>();
        foreach(var id in ids.Where(x=>x!=0).Distinct())
        {
            if(!sheet.TryGetRow(id,out var row))continue;
            var key=row.Key.ToString();
            var path=ModFiles.TimelinePap(race,key);
            if(path==null||!data.FileExists(path))continue;
            // A custom TMB can select a different animation. Do not infer this
            // mapping when Penumbra also redirects the timeline itself.
            var tmb="chara/action/"+key+".tmb";
            if(!data.FileExists(tmb)||!string.Equals(resolvePlayer.InvokeFunc(tmb),tmb,StringComparison.OrdinalIgnoreCase))continue;
            paths.Add(path);
        }
        return paths.Distinct(StringComparer.Ordinal).ToArray();
    }
    void SelectMod(int i,string? animation=null)
    {
        if(mod!=i||detectedAnimation!=animation){edits=[];posePath="";}
        detectedAnimation=animation;
        mod=i;maps=[];active=[];activeRace="";activeStatus="Reading selected mod.";status="";
        string dir=ModFiles.Under(root.InvokeFunc(),mods[i].Key);
        maps=ModFiles.List(dir);
        name=mods[mod].Value+" - LivePose";
        RefreshActive();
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
        var resolved=ModFiles.ActiveForRace(detectedAnimation==null?maps:maps.Where(x=>ModFiles.SameAnimation(x.GamePath,detectedAnimation)),race,p=>resolvePlayer.InvokeFunc(p));
        return detectedAnimation!=null&&!resolved.Any(x=>x.GamePath==detectedAnimation)?[]:resolved;
    }
    void RefreshActive()
    {
        active=[];activeRace="";
        try
        {
            activeRace=CurrentRace();active=ResolveActive(activeRace);
            activeStatus=active.Count==0?"No active files for " + activeRace + ". Enable the original animation mod and disable older LivePose overrides.":active.Count+" active animation file(s) for your character ("+activeRace+"). Every clip will be edited."+(detectedAnimation==null?"":" Detected: "+Path.GetFileNameWithoutExtension(detectedAnimation)+".");
            status="";
        }
        catch(Exception ex){activeStatus=ex.Message;status="";}
    }
    void ChoosePose(string path)
    {
        edits=[];posePath="";
        if(!path.EndsWith(".livepose",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose .livepose, not a full .pose snapshot.");
        if(new FileInfo(path).Length>4_000_000)throw new InvalidDataException("Pose file too large.");
        edits=PoseInput.Parse(File.ReadAllText(path));posePath=path;
        status=edits.Count==0?"No supported edits found.":"";
    }
    public void Draw()
    {
        if(disposed||(!open&&!busy))return;
        ImGui.SetNextWindowSize(new Vector2(570,320),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("Livepose toggles###XIVKitPose",ref open))
        {
            ImGui.TextWrapped("Choose the original mod and its matching .livepose. Uses your active Penumbra settings and edits the whole animation.");
            if(busy)ImGui.TextWrapped(scanning?"Detecting current animation...":"Baking and checking the animation. Please wait.");
            else
            {
                if(ImGui.Button("Refresh Penumbra mods"))Try(Refresh);
                ImGui.SameLine();
                if(ImGuiComponents.IconButton("poseSettings",FontAwesomeIcon.Cog))ImGui.OpenPopup("Livepose settings##poseSettingsPopup");
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Settings");
                ImGui.SetNextWindowSize(new Vector2(460,0),ImGuiCond.Appearing);
                if(ImGui.BeginPopup("Livepose settings##poseSettingsPopup"))
                {
                    ImGui.TextUnformatted("Default folders");
                    DrawFolders();
                    ImGui.EndPopup();
                }
                ImGui.InputTextWithHint("##modfilter","Search mods",ref filter,200);
                if(ImGui.BeginCombo("Animation mod",mod>=0?mods[mod].Value:"Choose mod"))
                {
                    for(int i=0;i<mods.Length;i++)if(mods[i].Value.Contains(filter,StringComparison.OrdinalIgnoreCase))
                    {if(ImGui.Selectable(mods[i].Value+"##"+i,mod==i))Try(()=>SelectMod(i));}
                    ImGui.EndCombo();
                }
                if(mod>=0)
                {
                    ImGui.TextWrapped(activeStatus);
                    if(ImGui.Button("Refresh active Penumbra settings"))Try(RefreshActive);
                }
                if(ImGui.Button("Choose LivePose"))
                    dialogs.OpenFileDialog("Choose saved Heels LivePose",".livepose",(ok,paths)=>{if(ok&&paths.Count==1)Try(()=>ChoosePose(paths[0]));},1,ModFiles.DialogFolder(config.PoseImportFolder),true);
                if(posePath.Length>0)ImGui.TextWrapped(Path.GetFileName(posePath));
                ImGui.InputText("Toggle name",ref name,140);
                ImGui.Checkbox("Force export anyway (skip unmatched bones)",ref forceExport);
                if(forceExport)ImGui.TextWrapped("Skips missing bones and bones with no original animation track. All other validation remains active; skipped edits will not be baked.");
                ImGui.BeginDisabled(mod<0||active.Count==0||edits.Count==0||!client.IsLoggedIn);
                if(ImGui.Button("Export local .pmp"))
                    dialogs.SaveFileDialog("Save new Penumbra override",".pmp","Jam Pose",".pmp",(ok,path)=>{if(ok)StartActive(path);},ModFiles.DialogFolder(config.PoseExportFolder),true);
                ImGui.SameLine();
                ImGui.BeginDisabled(string.IsNullOrWhiteSpace(name));
                if(ImGui.Button("Add toggle to original mod"))StartActive(null,true);
                ImGui.EndDisabled();
                ImGui.EndDisabled();
            }
            if(status.Length>0){ImGui.Separator();ImGui.TextWrapped(status);}
        }
        ImGui.End();if(!busy)dialogs.Draw();
    }
    void DrawFolders()
    {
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
    async void StartActive(string? output,bool addToggle=false)
    {
        if(busy||disposed||mod<0||active.Count==0||edits.Count==0||!client.IsLoggedIn||(addToggle&&string.IsNullOrWhiteSpace(name)))return;
        busy=true;status="Checking active Penumbra configuration.";
        var selected=active.ToList();var race=activeRace;var offsetList=edits.ToList();bool force=forceExport;var modName=addToggle?name.Trim():Path.GetFileNameWithoutExtension(output??"").Trim();
        var modKey=mods[mod].Key;string? modDir=null;byte[]? originalManifest=null;
        try
        {
            if(!addToggle)
            {
                if(string.IsNullOrEmpty(output)||File.Exists(output))throw new IOException("Please use a new .pmp path; no files are overwritten.");
                if(!output.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(modName))throw new InvalidDataException("Choose a named .pmp file.");
            }
            if(selected.Count>32)throw new InvalidDataException("Too many active animation files (limit 32).");
            // Confirm the same game path and actual effective mod file immediately before the explicit export.
            await framework.RunOnFrameworkThread(()=>{
                if(disposed||!client.IsLoggedIn||CurrentRace()!=race||!ResolveActive(race).SequenceEqual(selected))
                    throw new InvalidOperationException("Your character or active Penumbra settings changed. Refresh active Penumbra settings and try again.");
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
                    clips+=parsed.Entries.Select(e=>e.Binding).Distinct().Count();if(clips>64)throw new InvalidDataException("Active animations exceed the 64-clip limit.");
                    list.Add((choice,bytes,parsed));
                }
                return list;
            });
            var generated=new Dictionary<string,byte[]>(StringComparer.Ordinal);long outputBytes=0;
            var skipped=new HashSet<string>(StringComparer.Ordinal);int changedClips=0,unchangedClips=0;
            var count=inputs.Sum(x=>x.Pap.Entries.Select(e=>e.Binding).Distinct().Count());int done=0;
            foreach(var input in inputs)
            {
                var bytes=input.Bytes;bool changedFile=false;
                string sourceRace="c"+input.Pap.ModelId.ToString("D4",System.Globalization.CultureInfo.InvariantCulture);
                string skPath=$"chara/human/{sourceRace}/skeleton/base/b0001/skl_{sourceRace}b0001.sklb";
                var indices=input.Pap.Entries.Select((e,i)=>(e.Binding,Index:i)).GroupBy(x=>x.Binding).Select(g=>g.First().Index).ToArray();
                foreach(var entry in indices)
                {
                    status=$"Baking clip {done+1}/{count}: {Path.GetFileName(input.Choice.GamePath)}";
                    try
                    {
                        var baked=await framework.RunOnFrameworkThread(()=>{
                            if(disposed||!client.IsLoggedIn||CurrentRace()!=race||!penumbraEnabled.InvokeFunc())throw new InvalidOperationException("Character or Penumbra changed during export.");
                            string resolved=resolvePlayer.InvokeFunc(input.Choice.GamePath);
                            if(!Path.IsPathFullyQualified(resolved)||!Path.GetFullPath(resolved).Equals(input.Choice.LocalPath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("The selected animation changed during export.");
                            byte[] skeleton=data.GetFile(skPath)?.Data??throw new InvalidDataException("Game skeleton unavailable.");
                            return Bake.Run(new AnimationNative(scanner),bytes,skeleton,entry,offsetList,Path.Combine(pi.GetPluginConfigDirectory(),"temporary-bake"),allEntries:true,force:force);
                        });
                        bytes=baked.Bytes;foreach(var skippedEdit in baked.Skipped)skipped.Add(skippedEdit);
                        if(baked.AppliedEdits>0){changedFile=true;changedClips++;}else unchangedClips++;
                    }
                    catch(Exception ex){throw new InvalidDataException(Path.GetFileName(input.Choice.GamePath)+" / "+input.Pap.Entries[entry].Name+": "+ex.Message,ex);}
                    done++;
                    // Yield between clips; no long continuous loop on the game thread.
                    await Task.Delay(20);
                }
                if(!changedFile)continue;
                outputBytes+=bytes.Length;if(outputBytes>256L*1024*1024)throw new InvalidDataException("Baked batch exceeds size limit.");
                generated.Add(input.Choice.GamePath,bytes);
            }
            if(disposed)return;
            string summary=skipped.Count==0?"":" Skipped "+skipped.Count+" unmatched edit(s): "+string.Join(", ",skipped.OrderBy(x=>x,StringComparer.Ordinal).Take(8))+(skipped.Count>8?$" (+{skipped.Count-8} more)":"")+".";
            if(unchangedClips>0)summary+=$" {unchangedClips} unchanged clip(s) left original.";
            if(generated.Count==0)throw new InvalidDataException("No supported edits could be baked; no output written."+summary);
            if(!addToggle)
            {
                await Task.Run(()=>ModFiles.Save(output!,modName,generated));
                status=$"Saved PMP ({generated.Count} files, {changedClips} edited clips)."+summary;
            }
            else
            {
                status="Adding the new disabled-by-default toggle to the original mod.";
                var receipt=await framework.RunOnFrameworkThread(()=>{
                    if(disposed||!client.IsLoggedIn||CurrentRace()!=race||!ResolveActive(race).SequenceEqual(selected)||modDir!=ModFiles.Under(root.InvokeFunc(),modKey))
                        throw new InvalidOperationException("The original mod or active settings changed. Refresh active Penumbra settings and try again.");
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
                await framework.RunOnFrameworkThread(()=>{maps=ModFiles.List(modDir!);RefreshActive();});
                status=$"Added {receipt.GroupName}. Enable Use LivePose in Penumbra."+summary;
            }
        }
        catch(Exception ex){if(!disposed)status="Not exported: "+ex.Message;}
        finally{busy=false;}
    }
    public void Dispose()
    {
        disposed=true;open=false;
        dialogs.Reset();
    }
}
