// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Plugin.Ipc;
using InstantEdit.Services.Animations;

namespace JamsPoseTool;

internal sealed class PoseWindow : IDisposable
{
    readonly IDalamudPluginInterface pi;

    readonly IFramework framework;
    readonly IDataManager data;
    readonly ISigScanner scanner;
    readonly IClientState client;
    readonly FileDialogManager dialogs=new();
    readonly ICallGateSubscriber<string> root;
    readonly ICallGateSubscriber<Dictionary<string,string>> modList;

    KeyValuePair<string,string>[] mods=[];
    List<PapChoice> maps=[];
    List<BoneEdit> edits=[];
    AnimationPap? pap;
    byte[]? source;
    int mod=-1,map=-1,clip=0;
    string filter="",mapFilter="",posePath="",skeletonPath="",skeletonOverride="",status="Refresh mods to begin.",name="LivePose adjustment";
    bool open,busy,ack,disposed;
    public PoseWindow(IDalamudPluginInterface pi,IFramework framework,IDataManager data,ISigScanner scanner,IClientState client)
    {
        this.pi=pi;this.framework=framework;this.data=data;this.scanner=scanner;this.client=client;
        root=pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        modList=pi.GetIpcSubscriber<Dictionary<string,string>>("Penumbra.GetModList");

    }
    public bool Busy=>busy;
    public void Show()=>open=true;
    void Try(Action a){try{a();}catch(Exception e){status=e.Message;}}
    void Refresh()
    {
        mods=modList.InvokeFunc().OrderBy(x=>x.Value,StringComparer.OrdinalIgnoreCase).ToArray();
        mod=-1;maps=[];ResetPap();status=mods.Length+" mods found. Select the original animation mod.";
    }
    void ResetPap(){map=-1;clip=0;source=null;pap=null;skeletonPath="";skeletonOverride="";ack=false;}
    void SelectMod(int i)
    {
        mod=i;maps=[];mapFilter="";ResetPap();
        string dir=ModFiles.Under(root.InvokeFunc(),mods[i].Key);
        maps=ModFiles.List(dir);
        status=maps.Count+" body PAP mappings in this mod. Choose the exact option and file.";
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
            ImGui.TextWrapped("Select the original animation and the .livepose saved for it. Export a separate override; your original stays untouched.");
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
                if(ImGui.Button("Choose LivePose"))
                    dialogs.OpenFileDialog("Choose saved Heels LivePose",".livepose",(ok,path)=>{if(ok)Try(()=>ChoosePose(path));});
                if(posePath.Length>0)ImGui.TextWrapped(Path.GetFileName(posePath));
                foreach(var e in edits.Take(12))ImGui.BulletText(e.Name+(PoseInput.Protected(e.Name)?" (protected)":e.Slot!=0||e.Partial!=0?" (skipped non-body)":e.Stacks.Any(s=>s.Ik && s.Position.LengthSquared()>1e-12f)?" (positional IK unsupported)":""));
                if(edits.Count>12)ImGui.TextDisabled("+"+(edits.Count-12)+" more");
                ImGui.InputText("New mod name",ref name,140);
                ImGui.TextWrapped("Head/neck/root offsets never baked. Review the selected race/file and clip; LivePose does not store its source animation.");
                ImGui.Checkbox("This is the matching animation and skeleton",ref ack);
                ImGui.BeginDisabled(!ack||source==null||edits.Count==0||string.IsNullOrWhiteSpace(name)||!client.IsLoggedIn);
                if(ImGui.Button("Export local .pmp"))
                    dialogs.SaveFileDialog("Save new Penumbra override",".pmp","Jam Pose",".pmp",(ok,path)=>{if(ok)Start(path);});
                ImGui.EndDisabled();
                ImGui.TextWrapped("Import the new pack above the original mod. Turn off the original LivePose offset before testing. Native Havok baking is experimental; use trusted files.");
            }
            ImGui.Separator();ImGui.TextWrapped(status);
        }
        ImGui.End();if(!busy)dialogs.Draw();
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
                return Bake.Run(native,input,skeleton,entry,offsetList,Path.Combine(pi.GetPluginConfigDirectory(),"temporary-bake"));
            });
            if(disposed)return;
            await Task.Run(()=>ModFiles.Save(output,modName,selected.GamePath,generated));
            status="Saved local PMP. Import it in Penumbra and enable above the original. No original files changed.";
        }
        catch(Exception ex){if(!disposed)status="Not exported: "+ex.Message;}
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
