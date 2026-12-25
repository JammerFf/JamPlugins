using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Plugin.Ipc;

namespace JamsOverlayTool;

internal sealed class OverlayWindow : IDisposable
{
    private const int Priority = 100000;
    private const string Tag = "XIVKit.OverlayTool.PrivatePreview";
    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly ITextureProvider textures;
    private readonly IPluginLog log;
    private readonly FileDialogManager dialogs = new();
    private readonly ICallGateSubscriber<bool> penumbraEnabled;
    private readonly ICallGateSubscriber<int,(bool ObjectValid,bool IndividualSet,(Guid Id,string Name) EffectiveCollection)> collectionForObject;
    private readonly ICallGateSubscriber<byte,(Guid Id,string Name)?> getCollection;
    private readonly ICallGateSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]> resourcePaths;
    private readonly ICallGateSubscriber<string,string> resolvePath;
    private readonly ICallGateSubscriber<string,string,int,bool,Task> convert;
    private readonly ICallGateSubscriber<string,Guid,Dictionary<string,string>,string,int,int> add;
    private readonly ICallGateSubscriber<string,Guid,int,int> remove;
    private readonly ICallGateSubscriber<int,int,object> redraw;
    private const byte CollectionYourself=0, CollectionDefault=224;
    private const int TexturePng=0, TextureRgba=3, RedrawImmediate=0;
    private const int TemporarySuccess=0, TemporaryNothingChanged=1, TemporaryCollectionMissing=2, TemporaryModMissing=3;
    private readonly List<Layer> layers = [];
    private readonly string workspace;
    private string gamePath = "", overrideBase = "", status = "Scan your character to pick a skin texture.";
    private string[] choices = [];
    private string? picture;
    private Guid? activeCollection;
    private bool open, busy, disposed;
    private bool editorOpen, dragging, resizingPiece, editorAutoPreview;
    private int editorLayer, editorPiece;
    private float editorZoom=1;
    private Vector2 dragStart;
    private AtlasRect dragRect;
    private string? editorBasePath;
    private string editorBaseTarget="",editorBaseOverride="";
    private bool allowSharedPreview = OverlayEngine.DefaultAllowSharedPreview;
    private bool bakeOtherUvs, gen2KeepLeft;
    private int sourceUvChoice = 0; // Bibo+; choose the layout of the imported PNGs explicitly.
    private readonly string uvCache;
    private readonly string? proteusMaps;
    private readonly CancellationTokenSource bakeLifetime = new();
    private (string Label,string Path)[] bakedPictures = [];

    public OverlayWindow(IDalamudPluginInterface pi, IFramework framework, IObjectTable objects,
        IDataManager data, ITextureProvider textures, IPluginLog log)
    {
        this.framework=framework; this.objects=objects;
        this.data=data; this.textures=textures; this.log=log;
        penumbraEnabled=pi.GetIpcSubscriber<bool>("Penumbra.GetEnabledState");
        collectionForObject=pi.GetIpcSubscriber<int,(bool,bool,(Guid,string))>("Penumbra.GetCollectionForObject.V5");
        getCollection=pi.GetIpcSubscriber<byte,(Guid,string)?>("Penumbra.GetCollection");
        resourcePaths=pi.GetIpcSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]>("Penumbra.GetGameObjectResourcePaths.V5");
        resolvePath=pi.GetIpcSubscriber<string,string>("Penumbra.ResolvePlayerPath");
        convert=pi.GetIpcSubscriber<string,string,int,bool,Task>("Penumbra.ConvertTextureFile");
        add=pi.GetIpcSubscriber<string,Guid,Dictionary<string,string>,string,int,int>("Penumbra.AddTemporaryMod.V5");
        remove=pi.GetIpcSubscriber<string,Guid,int,int>("Penumbra.RemoveTemporaryMod.V5");
        redraw=pi.GetIpcSubscriber<int,int,object>("Penumbra.RedrawObject.V5");
        string config=pi.GetPluginConfigDirectory();
        workspace=Path.Combine(config,"overlay-renders",Guid.NewGuid().ToString("N"));
        uvCache=Path.Combine(config,"uv-maps");
        var parent=Path.GetDirectoryName(config);
        proteusMaps=parent is null?null:Path.Combine(parent,"Proteus","uvmaps");
    }
    internal bool Busy => busy;
    internal void Toggle() { if (disposed) return; if (open) TryClose(); else open=true; }
    internal bool TryClose()
    {
        if(busy) {status="Wait for the current job before closing."; open=true; return false;}
        try { Clear(); open=false; editorOpen=false; dragging=false; editorAutoPreview=false; dialogs.Reset(); return true; }
        catch(Exception ex) { status=ex.Message; open=true; return false; }
    }

    private ushort PlayerIndex() => objects.LocalPlayer?.ObjectIndex
        ?? throw new InvalidOperationException("Log in on the character you want to edit.");
    private void RequirePenumbra()
    {
        if(!penumbraEnabled.InvokeFunc()) throw new InvalidOperationException("Enable Penumbra and its mods first.");
    }
    private string[] FindTargets(ushort player) => FindResources(player,OverlayEngine.IsBodyColor);

    private string[] FindResources(ushort player,Func<string,bool> accepts)
    {
        var map=resourcePaths.InvokeFunc(new ushort[]{player}).FirstOrDefault();
        return map?.Values.SelectMany(x=>x).Where(accepts)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() ?? [];
    }
    private Guid PreviewCollection(ushort player,bool allowShared)
    {
        var c=collectionForObject.InvokeFunc(player);
        var self=getCollection.InvokeFunc(CollectionYourself);
        var defaults=getCollection.InvokeFunc(CollectionDefault);
        return OverlayEngine.ValidatePreviewCollection(c.ObjectValid,c.EffectiveCollection.Id,defaults?.Id,self?.Id,
            c.IndividualSet,allowShared);
    }
    private void Clear()
    {
        if(activeCollection is not Guid id) return;
        var ec=remove.InvokeFunc(Tag,id,Priority);
        if(ec is not (TemporarySuccess or TemporaryNothingChanged or TemporaryCollectionMissing or TemporaryModMissing))
            throw new InvalidOperationException("Penumbra couldn't clear the preview: "+ec);
        activeCollection=null;
        if(objects.LocalPlayer is { } p) redraw.InvokeAction(p.ObjectIndex,RedrawImmediate);
    }

    internal void Draw()
    {
        if(!open || disposed) return;
        ImGui.SetNextWindowSize(new Vector2(640,610),ImGuiCond.FirstUseEver);
        bool show=true;
        if(ImGui.Begin("Jam's Overlay Tool##XIVKitOverlayTool",ref show))
        {
            ImGui.TextColored(new Vector4(1f,0.65f,0.83f,1f),"Stack tattoos without changing the original skin.");
            ImGui.TextWrapped("Use transparent PNGs made for the same body layout. Matching proportions resize automatically. The top row goes down first.");
            ImGui.Separator();
            ImGui.BeginDisabled(busy||editorOpen);
            if(ImGui.Button("Scan worn skin")) Run(async () =>
            {
                choices=await framework.RunOnFrameworkThread(() => {RequirePenumbra(); return FindTargets(PlayerIndex());});
                gamePath=OverlayEngine.PickScannedTarget(choices);
                if(bakeOtherUvs){picture=null;bakedPictures=[];editorBasePath=null;}
                status=choices.Length==0 ? "No exposed body color texture found. Try a glamour that shows skin and redraw in Penumbra, or paste its game path." : $"Found {choices.Length} skin texture(s).";
            });
            if(choices.Length>0 && ImGui.BeginCombo("Detected skin",gamePath.Length==0?"Pick one":gamePath))
            {
                foreach(var choice in choices)
                    if(ImGui.Selectable(choice,gamePath==choice)) gamePath=choice;
                ImGui.EndCombo();
            }
            ImGui.InputText("Body color game path",ref gamePath,256);
            if(ImGui.Button("Choose base PNG (optional)"))
                dialogs.OpenFileDialog("Choose a local base skin PNG",".png",(ok,path)=>{if(ok)overrideBase=path;});
            if(overrideBase.Length>0)
            {
                ImGui.SameLine();
                if(ImGui.SmallButton("Use current skin instead")) overrideBase="";
            }
            ImGui.TextUnformatted(overrideBase.Length==0?"Base: currently active skin from Penumbra":"Base: "+Path.GetFileName(overrideBase));
            ImGui.Separator();
            if(ImGui.Checkbox("Bake to other body UVs",ref bakeOtherUvs))
            {
                picture=null; bakedPictures=[]; editorBasePath=null;
            }
            if(bakeOtherUvs)
            {
                if(ImGui.Combo("Source PNG UV (all layers)",ref sourceUvChoice,"Bibo+\0Gen3 / Eve\0Gen2 / vanilla\0"))
                {picture=null;bakedPictures=[];editorBasePath=null;}
                ImGui.Checkbox("Gen2: keep left side instead of right",ref gen2KeepLeft);
                ImGui.TextWrapped("Bibo+, Gen3/Eve and Gen2 female-body layouts. Gen2 mirrors one side, so asymmetric artwork cannot be preserved exactly. First use may download a verified 128 MiB map per direction. Normal-map orientation is experimental.");
            }
            ImGui.BeginDisabled(layers.Count>=OverlayEngine.MaxLayers);
            if(ImGui.Button("Add tattoo PNG"))
                dialogs.OpenFileDialog("Add a transparent tattoo PNG",".png",(ok,path)=>
                {
                    if(ok && layers.Count<OverlayEngine.MaxLayers) layers.Add(new Layer(path));
                });
            ImGui.EndDisabled();
            int moveFrom=-1,moveTo=-1,delete=-1;
            for(int i=0;i<layers.Count;i++)
            {
                ImGui.PushID(i);
                var l=layers[i]; var on=l.Visible; var opacity=l.Opacity;
                ImGui.Checkbox("##On",ref on); ImGui.SameLine();
                ImGui.TextUnformatted(Path.GetFileName(l.Path)); ImGui.SameLine();
                if(ImGui.SmallButton("Up") && i>0) {moveFrom=i;moveTo=i-1;} ImGui.SameLine();
                if(ImGui.SmallButton("Down") && i+1<layers.Count) {moveFrom=i;moveTo=i+1;} ImGui.SameLine();
                if(ImGui.SmallButton("Remove")) delete=i;
                ImGui.SetNextItemWidth(200);
                ImGui.SliderInt("Opacity",ref opacity,0,100);
                var fit=l.FitDifferentAspectRatio;
                ImGui.SameLine();
                ImGui.Checkbox("Stretch to fit",ref fit);
                if(ImGui.IsItemHovered())
                    ImGui.SetTooltip("Allow different width-to-height proportions for this layer. This cannot convert between body layouts.");
                var normal=l.NormalPath;
                bool blendNormalBlue=l.BlendNormalBlue;
                if(ImGui.SmallButton(normal is null?"Add normal PNG":"Change normal PNG"))
                {
                    int slot=i;
                    string colorFile=l.Path;
                    dialogs.OpenFileDialog("Choose the matching transparent normal PNG",".png",(ok,path)=>
                    {
                        if(ok && slot<layers.Count && layers[slot].Path==colorFile)
                            layers[slot]=layers[slot] with{NormalPath=path,Edit=null,BlendNormalBlue=layers[slot].NormalPath is null || layers[slot].BlendNormalBlue};
                    });
                }
                if(ImGui.IsItemHovered() && l.Edit is { Changed:true })
                    ImGui.SetTooltip("Changing a normal map resets this layer's piece edits. Add the normal before editing.");
                if(normal is not null)
                {
                    ImGui.SameLine();
                    if(ImGui.SmallButton("Remove normal")) normal=null;
                    else
                    {
                        ImGui.SameLine();
                        ImGui.TextUnformatted(Path.GetFileName(normal));
                    }
                }
                if(normal is not null)
                {
                    ImGui.Checkbox("Blend extra normal detail",ref blendNormalBlue);
                    if(ImGui.IsItemHovered())
                        ImGui.SetTooltip("Also blend the normal PNG's blue channel where the layer has coverage. When off, keep the base skin's blue channel. This does not change tattoo color.");
                }
                layers[i]=l with{Visible=on,Opacity=opacity,FitDifferentAspectRatio=fit,NormalPath=normal,
                    BlendNormalBlue=blendNormalBlue,Edit=normal==l.NormalPath?l.Edit:null};
                ImGui.PopID();
            }
            if(delete>=0) layers.RemoveAt(delete);
            else if(moveFrom>=0) (layers[moveFrom],layers[moveTo])=(layers[moveTo],layers[moveFrom]);
            ImGui.Separator();
            ImGui.Checkbox("Allow preview in Default or inherited collection",ref allowSharedPreview);
            if(ImGui.Button("Preview image")) Render(Mode.Image);
            ImGui.SameLine();
            if(ImGui.Button("Edit preview")) OpenEditor();
            ImGui.SameLine();
            if(ImGui.Button("Preview on character")) Render(Mode.Character);
            ImGui.SameLine();
            if(ImGui.Button("Clear game preview"))
                Run(async () => {await framework.RunOnFrameworkThread(Clear);status="Original appearance restored.";});
            ImGui.SameLine();
            if(ImGui.Button("Save local .pmp"))
                dialogs.SaveFileDialog("Save local Penumbra pack",".pmp","Jam Overlay",".pmp",
                    (ok,path)=>{if(ok)Render(Mode.Export,path);});
            ImGui.EndDisabled();
            ImGui.TextWrapped("Character preview uses your active collection. Pause appearance sync first if you want to keep edits private. Other characters in the same collection may also show the preview on your client.");
            ImGui.TextWrapped(status);
            if(bakedPictures.Length>1 && ImGui.BeginCombo("Preview UV",bakedPictures.FirstOrDefault(x=>x.Path==picture).Label??"Select layout"))
            {
                foreach(var option in bakedPictures)if(ImGui.Selectable(option.Label,option.Path==picture))picture=option.Path;
                ImGui.EndCombo();
            }
            if(picture is { } pic && textures.GetFromFile(pic).TryGetWrap(out var wrap,out _) && wrap is not null)
            {
                float side=Math.Min(260,ImGui.GetContentRegionAvail().X);
                float scale=side/Math.Max(wrap.Width,wrap.Height);
                if(scale>0) ImGui.Image(wrap.Handle,new Vector2(wrap.Width*scale,wrap.Height*scale));
            }
            dialogs.Draw();
        }
        ImGui.End();
        if(!show) TryClose(); else DrawEditor();
    }
        private void OpenEditor()
    {
        if(layers.Count==0){status="Add a tattoo PNG first.";return;}
        editorOpen=true;
        editorAutoPreview=!bakeOtherUvs && activeCollection is null && OverlayEngine.IsBodyColor(gamePath.Trim().ToLowerInvariant()) &&
            (editorBasePath is null || editorBaseTarget!=gamePath.Trim().ToLowerInvariant() || editorBaseOverride!=overrideBase);
        SelectEditorLayer(Math.Clamp(editorLayer,0,layers.Count-1));
    }
    private void SelectEditorLayer(int index)
    {
        editorLayer=index;editorPiece=0;dragging=false;editorZoom=1;
        if(layers[index].Edit is not null)return;
        var layer=layers[index];
        Run(async()=>
        {
            var layout=await Task.Run(()=>EditLayout.Detect(layer.Path,layer.NormalPath));
            await framework.RunOnFrameworkThread(()=>
            {
                Alive();
                // Main layer controls are disabled while the editor is open.
                if(index<layers.Count && layers[index].Path==layer.Path)
                {
                    layers[index]=layers[index] with{Edit=layout};
                    status=$"Found {layout.Pieces.Count} editable piece(s).";
                }
            });
        });
    }
    private void SetEditorLayout(EditLayout layout)
    {
        layers[editorLayer]=layers[editorLayer] with{Edit=layout};
    }
    private void DrawEditor()
    {
        if(!editorOpen)return;
        if(editorAutoPreview && !busy)
        {
            editorAutoPreview=false;
            if(editorLayer<layers.Count && layers[editorLayer].Edit is not null) Render(Mode.Image);
        }
        if(layers.Count==0){editorOpen=false;return;}
        editorLayer=Math.Clamp(editorLayer,0,layers.Count-1);
        ImGui.SetNextWindowSize(new Vector2(740,800),ImGuiCond.FirstUseEver);
        bool show=true;
        if(ImGui.Begin("Edit preview##XIVKitOverlayEditor",ref show))
        {
            ImGui.TextWrapped("Select a piece, drag to move it, or drag its pink corner to resize. Edits are non-destructive. Preview on character to check placement.");
            ImGui.BeginDisabled(busy);
            if(ImGui.BeginCombo("Layer",Path.GetFileName(layers[editorLayer].Path)))
            {
                for(int i=0;i<layers.Count;i++)
                    if(ImGui.Selectable($"{i+1}: {Path.GetFileName(layers[i].Path)}",i==editorLayer))
                        SelectEditorLayer(i);
                ImGui.EndCombo();
            }
            var layer=layers[editorLayer];
            var layout=layer.Edit;
            if(layout is null)
            {
                if(ImGui.Button("Detect pieces")) SelectEditorLayer(editorLayer);
                ImGui.TextWrapped(status);
            }
            else
            {
                editorPiece=Math.Clamp(editorPiece,0,layout.Pieces.Count-1);
                var piece=layout.Pieces[editorPiece];
                if(ImGui.BeginCombo("Piece",$"{editorPiece+1} / {layout.Pieces.Count}"))
                {
                    for(int i=0;i<layout.Pieces.Count;i++)
                        if(ImGui.Selectable($"Piece {i+1}"+(layout.Pieces[i].Visible?"":" (hidden)"),editorPiece==i))
                        {editorPiece=i;dragging=false;}
                    ImGui.EndCombo();
                }
                piece=layout.Pieces[editorPiece];
                var b=piece.Destination;
                var pos=new Vector2(b.X,b.Y);
                var size=new Vector2(b.W,b.H);
                var scale=100f*b.W/piece.Source.W;
                bool visible=piece.Visible;
                bool moved=ImGui.DragFloat2("Position (pixels)",ref pos,1,0,Math.Max(layout.Width,layout.Height),"%.0f",ImGuiSliderFlags.AlwaysClamp);
                bool sized=ImGui.DragFloat2("Size (pixels)",ref size,1,1,Math.Max(layout.Width,layout.Height),"%.0f",ImGuiSliderFlags.AlwaysClamp);
                if(ImGui.SliderFloat("Proportional scale",ref scale,10,400,"%.0f%%",ImGuiSliderFlags.AlwaysClamp))
                {size=new Vector2(piece.Source.W,piece.Source.H)*(scale/100);sized=true;}
                bool toggled=ImGui.Checkbox("Show piece",ref visible);
                if(moved||sized||toggled)
                {
                    layout=layout.Set(editorPiece,(int)MathF.Round(pos.X),(int)MathF.Round(pos.Y),(int)MathF.Round(size.X),(int)MathF.Round(size.Y),visible);
                    SetEditorLayout(layout);
                }
                if(ImGui.Button("Reset piece")){layout=layout.Reset(editorPiece);SetEditorLayout(layout);}
                ImGui.SameLine();
                if(ImGui.Button("Reset all pieces")){layout=layout.ResetAll();SetEditorLayout(layout);}
                ImGui.SameLine();
                if(ImGui.Button("Preview image")) Render(Mode.Image);
                ImGui.SameLine();
                if(ImGui.Button("Preview on character")) Render(Mode.Character);
                ImGui.SameLine();
                if(ImGui.Button("Clear game preview"))
                    Run(async()=>{await framework.RunOnFrameworkThread(Clear);status="Original appearance restored.";});
                ImGui.SliderFloat("Zoom",ref editorZoom,1,6,"%.1fx",ImGuiSliderFlags.AlwaysClamp);
                ImGui.TextWrapped("UV islands are not a 3D model: moving across a seam may place a design on another body part. Use the character preview to verify. Add a matching normal before editing. Preview image loads the underlying skin when available.");
                ImGui.TextWrapped(status);
                ImGui.EndDisabled();
                DrawAtlas(layer,layout);
                ImGui.BeginDisabled(busy);
            }
            ImGui.EndDisabled();
        }
        ImGui.End();
        if(!show){editorOpen=false;dragging=false;editorAutoPreview=false;}
    }
    private void DrawAtlas(Layer layer,EditLayout layout)
    {
        if(!textures.GetFromFile(layer.Path).TryGetWrap(out var wrap,out var error)||wrap is null)
        {
            ImGui.TextUnformatted(error is null?"Loading atlas...":"Could not display the atlas.");
            return;
        }
        if(wrap.Width!=layout.Width||wrap.Height!=layout.Height)
        {ImGui.TextUnformatted("PNG dimensions changed. Remove and re-add the layer.");return;}
        if(ImGui.BeginChild("Atlas##XIVKitOverlayAtlas",new Vector2(0,Math.Max(180,ImGui.GetContentRegionAvail().Y)),true,ImGuiWindowFlags.HorizontalScrollbar))
        {
            Vector2 avail=ImGui.GetContentRegionAvail();
            float factor=Math.Max(.025f,Math.Min((avail.X-18)/layout.Width,(avail.Y-18)/layout.Height))*editorZoom;
            Vector2 dims=new Vector2(layout.Width,layout.Height)*factor;
            Vector2 origin=ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##AtlasInput",dims,ImGuiButtonFlags.MouseButtonLeft);
            bool hovered=ImGui.IsItemHovered();
            var mouse=ImGui.GetMousePos();
            Vector2 local=(mouse-origin)/factor;
            if(!busy && hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                // Pick the visually topmost piece (edited pieces are rendered last).
                int selected=-1;
                resizingPiece=false;
                var current=layout.Pieces[editorPiece];
                var corner=origin+new Vector2(current.Destination.Right,current.Destination.Bottom)*factor;
                if(current.Visible && mouse.X>=corner.X-6 && mouse.X<=corner.X+1 && mouse.Y>=corner.Y-6 && mouse.Y<=corner.Y+1)
                {
                    selected=editorPiece;resizingPiece=true;
                }
                for(int pass=0;pass<2 && selected<0;pass++)
                    for(int j=layout.Pieces.Count-1;j>=0;j--)
                    {
                        var p=layout.Pieces[j];
                        if(p.Visible && p.Changed==(pass==0) && p.Destination.Contains(local.X,local.Y))
                        {selected=j;break;}
                    }
                if(selected>=0)
                {
                    editorPiece=selected;dragging=true;dragStart=local;
                    dragRect=layout.Pieces[selected].Destination;
                }
            }
            if(dragging)
            {
                if(busy||!ImGui.IsMouseDown(ImGuiMouseButton.Left))dragging=false;
                else
                {
                    Vector2 delta=local-dragStart;
                    var p=layout.Pieces[editorPiece];
                    EditLayout newLayout;
                    if(resizingPiece)
                    {
                        // Corner resizing preserves aspect ratio. Numeric Size can stretch axes separately.
                        float scale=Math.Clamp(1+(delta.X*dragRect.W+delta.Y*dragRect.H)/
                            ((float)dragRect.W*dragRect.W+(float)dragRect.H*dragRect.H),.01f,
                            Math.Min((float)(layout.Width-dragRect.X)/dragRect.W,(float)(layout.Height-dragRect.Y)/dragRect.H));
                        newLayout=layout.Set(editorPiece,dragRect.X,dragRect.Y,(int)MathF.Round(dragRect.W*scale),(int)MathF.Round(dragRect.H*scale),p.Visible);
                    }
                    else newLayout=layout.Set(editorPiece,dragRect.X+(int)MathF.Round(delta.X),dragRect.Y+(int)MathF.Round(delta.Y),dragRect.W,dragRect.H,p.Visible);
                    if(newLayout.Pieces[editorPiece]!=p){layout=newLayout;SetEditorLayout(layout);}
                }
            }
            var list=ImGui.GetWindowDrawList();
            list.PushClipRect(origin,origin+dims,true);
            list.AddRectFilled(origin,origin+dims,0xff484848);
            if(editorBasePath is { } bp && editorBaseTarget==gamePath.Trim().ToLowerInvariant() && editorBaseOverride==overrideBase &&
                textures.GetFromFile(bp).TryGetWrap(out var baseWrap,out _) && baseWrap is not null)
                list.AddImage(baseWrap.Handle,origin,origin+dims);
            else
            {
                // Checkerboard distinguishes transparent white and black artwork, even without skin.
                const float cell=24;
                Vector2 win=ImGui.GetWindowPos(),winEnd=win+ImGui.GetWindowSize();
                float startX=Math.Max(0,MathF.Floor((win.X-origin.X)/cell)*cell);
                float startY=Math.Max(0,MathF.Floor((win.Y-origin.Y)/cell)*cell);
                float stopX=Math.Min(dims.X,winEnd.X-origin.X),stopY=Math.Min(dims.Y,winEnd.Y-origin.Y);
                for(float y=startY;y<stopY;y+=cell)for(float x=startX;x<stopX;x+=cell)
                    if(((int)(x/cell)+(int)(y/cell))%2==0)
                        list.AddRectFilled(origin+new Vector2(x,y),origin+new Vector2(Math.Min(x+cell,dims.X),Math.Min(y+cell,dims.Y)),0xff666666);
            }
            Vector2 At(int x,int y)=>origin+new Vector2(x,y)*factor;
            Vector2 UV(int x,int y)=>new((float)x/layout.Width,(float)y/layout.Height);
            uint tint=((uint)(layer.Opacity*255/100)<<24)|0x00ffffff;
            for(int pass=0;pass<2;pass++)
                foreach(var p in layout.Pieces)
                {
                    if(!p.Visible||p.Changed!=(pass==1))continue;
                    var s=p.Source;var d=p.Destination;
                    list.AddImage(wrap.Handle,At(d.X,d.Y),At(d.Right,d.Bottom),UV(s.X,s.Y),UV(s.Right,s.Bottom),tint);
                }
            for(int i=0;i<layout.Pieces.Count;i++)
            {
                var p=layout.Pieces[i];var r=p.Destination;
                list.AddRect(At(r.X,r.Y),At(r.Right,r.Bottom),i==editorPiece?0xffd0a6ff:p.Visible?0xffa0a0a0:0xff707070,0,ImDrawFlags.None,i==editorPiece?2:1);
            }
            var selectedPiece=layout.Pieces[editorPiece];
            if(selectedPiece.Visible)
            {
                var corner=At(selectedPiece.Destination.Right,selectedPiece.Destination.Bottom);
                list.AddRectFilled(corner-new Vector2(6),corner,0xffd0a6ff);
            }
            list.PopClipRect();
        }
        ImGui.EndChild();
    }

    private enum Mode{Image,Character,Export}
    private void Render(Mode mode,string? export=null)
    {
        if(bakeOtherUvs){RenderBaked(mode,export);return;}
        bakedPictures=[];
        string target=gamePath.Trim().ToLowerInvariant(), baseFile=overrideBase;
        Layer[] stack=layers.ToArray();
        bool allowShared=allowSharedPreview;
        if (!busy && !disposed) picture=null;
        Run(async() =>
        {
            if(!OverlayEngine.IsBodyColor(target)) throw new InvalidDataException("Pick the body's base color texture, ending in _base.tex or _d.tex.");
            if(!stack.Any(x=>x.Visible&&x.Opacity>0)) throw new InvalidDataException("Add at least one visible tattoo PNG.");
            string render=Path.Combine(workspace,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(render);
            bool hasNormal=stack.Any(x=>x.Visible&&x.Opacity>0&&!string.IsNullOrEmpty(x.NormalPath));
            var (player,collection,source,normalTarget,normalSource)=await framework.RunOnFrameworkThread(()=>
            {
                Alive(); RequirePenumbra();
                ushort idx=PlayerIndex();
                Guid id=mode==Mode.Character?PreviewCollection(idx,allowShared):Guid.Empty;
                Clear(); // Never composite a previous preview into its own base.
                string? paired=null;
                if(hasNormal)
                {
                    var candidates=FindResources(idx,p=>OverlayEngine.IsMatchingNormal(target,p));
                    if(candidates.Length!=1)
                        throw new InvalidOperationException(candidates.Length==0
                            ?"Couldn't find a matching normal texture on your character. Show the area you're editing, redraw, and scan again."
                            :"More than one normal matches this skin. Remove the normal PNG to preview just the color.");
                    paired=candidates[0];
                }
                return (idx,id,baseFile.Length==0?resolvePath.InvokeFunc(target):"",paired,paired is null?null:resolvePath.InvokeFunc(paired));
            });
            async Task<string> ReadBase(string gameTarget,string resolvedPath,string label)
            {
                string input=resolvedPath;
                if(!Path.IsPathFullyQualified(input))
                {
                    string vanilla=string.IsNullOrEmpty(input)?gameTarget:input;
                    string local=Path.Combine(render,label+".tex");
                    // Game file only, not configuration or external files.
                    byte[] contents=await framework.RunOnFrameworkThread(()=>
                        data.GetFile(vanilla)?.Data ?? throw new FileNotFoundException("Couldn't read the active game texture."));
                    await File.WriteAllBytesAsync(local,contents);
                    input=local;
                }
                string png=Path.Combine(render,label+".png");
                var read=input;
                await framework.RunOnFrameworkThread(async()=>{Alive(); await convert.InvokeFunc(read,png,TexturePng,false);});
                if(!File.Exists(png)) throw new IOException("Penumbra couldn't read the "+label+" texture.");
                return png;
            }
            if(baseFile.Length==0) baseFile=await ReadBase(target,source,"base");
            string bitmap=Path.Combine(render,"composite.png");
            await Task.Run(()=>OverlayEngine.Composite(baseFile,stack,bitmap));
            string? normalBitmap=null;
            if(normalTarget is not null)
            {
                string baseNormal=await ReadBase(normalTarget,normalSource??"","base-normal");
                normalBitmap=Path.Combine(render,"composite-normal.png");
                await Task.Run(()=>OverlayEngine.CompositeNormals(baseNormal,stack,normalBitmap));
            }
            if(mode!=Mode.Image)
            {
                string tex=Path.Combine(render,"overlay.tex");
                await framework.RunOnFrameworkThread(async()=>{Alive();await convert.InvokeFunc(bitmap,tex,TextureRgba,true);});
                if(!File.Exists(tex) || new FileInfo(tex).Length<=80) throw new IOException("Penumbra didn't produce a texture.");
                string? normalTex=null;
                if(normalBitmap is not null)
                {
                    normalTex=Path.Combine(render,"overlay-normal.tex");
                    await framework.RunOnFrameworkThread(async()=>{Alive();await convert.InvokeFunc(normalBitmap,normalTex,TextureRgba,true);});
                    if(!File.Exists(normalTex) || new FileInfo(normalTex).Length<=80)
                        throw new IOException("Penumbra didn't produce a normal texture.");
                }
                if(mode==Mode.Character)
                    await framework.RunOnFrameworkThread(()=>
                    {
                        Alive(); ushort current=PlayerIndex();
                        if(current!=player || PreviewCollection(current,allowShared)!=collection || !FindTargets(current).Contains(target))
                            throw new InvalidOperationException("The selected skin isn't on your current character. Scan again before previewing.");
                        var replacements=new Dictionary<string,string>{{target,tex}};
                        if(normalTarget is not null && normalTex is not null)
                        {
                            if(!FindResources(current,p=>p==normalTarget).Contains(normalTarget))
                                throw new InvalidOperationException("The selected normal isn't on your current character. Scan again before previewing.");
                            replacements.Add(normalTarget,normalTex);
                        }
                        var result=add.InvokeFunc(Tag,collection,replacements,string.Empty,Priority);
                        if(result!=TemporarySuccess) throw new InvalidOperationException("Penumbra declined the preview: "+result);
                        activeCollection=collection;
                        redraw.InvokeAction(current,RedrawImmediate);
                    });
                else
                {
                    if(export is null || !Path.IsPathFullyQualified(export) || export.StartsWith(@"\\",StringComparison.Ordinal) ||
                        !string.Equals(Path.GetExtension(export),".pmp",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a local .pmp filename.");
                    if(File.Exists(export)) throw new IOException("This file already exists. Choose a new filename.");
                    Alive();
                    await Task.Run(()=>OverlayEngine.ExportPack(tex,target,export,Path.GetFileNameWithoutExtension(export),"Local texture composite. Check the original artists' terms before sharing.",normalTex,normalTarget));
                }
            }
            await framework.RunOnFrameworkThread(()=>
            {
                Alive(); picture=bitmap; editorBasePath=baseFile; editorBaseTarget=target; editorBaseOverride=overrideBase;
                status=mode switch {Mode.Character=>"Temporary preview in your active collection. Clear game preview to revert.",
                    Mode.Export=>"Saved "+Path.GetFileName(export!)+". Import it into Penumbra when ready.",
                    _=>hasNormal?"Color preview ready. Normal detail is visible in the character preview.":"Image preview ready. No mod is active."};
            });
        });
    }
    private sealed record ResolvedBake(UvBakeTarget Target,string ColorSource,string? NormalSource);
    private IReadOnlyList<ResolvedBake> ResolveBakeTargets(ushort player,string target,bool normals)
    {
        if(objects.LocalPlayer?.Customize[(int)Dalamud.Game.ClientState.Objects.Enums.CustomizeIndex.Gender]!=1)
            throw new InvalidOperationException("Cross-UV baking currently supports female Bibo+, Gen3 and Gen2 body layouts only.");
        var worn=resourcePaths.InvokeFunc(new ushort[]{player}).FirstOrDefault()?.Values.SelectMany(x=>x).Distinct(StringComparer.Ordinal).ToArray()??[];
        if(!worn.Contains(target,StringComparer.Ordinal))throw new InvalidOperationException("Scan your worn skin first.");
        byte[]? ReadMaterial(string path)
        {
            string resolved=resolvePath.InvokeFunc(path);
            if(!Path.IsPathFullyQualified(resolved))return data.GetFile(string.IsNullOrEmpty(resolved)?path:resolved)?.Data;
            if(resolved.StartsWith(@"\\",StringComparison.Ordinal)||!File.Exists(resolved))return null;
            var info=new FileInfo(resolved);
            if(info.Length is <16 or >65535)throw new InvalidDataException("Invalid body material file size.");
            return File.ReadAllBytes(resolved);
        }
        bool Exists(string path)
        {
            var resolved=resolvePath.InvokeFunc(path);
            return Path.IsPathFullyQualified(resolved)?!resolved.StartsWith(@"\\",StringComparison.Ordinal)&&File.Exists(resolved):data.FileExists(string.IsNullOrEmpty(resolved)?path:resolved);
        }
        return BodyUvMaterials.Discover(target,worn,ReadMaterial,Exists,normals)
            .Select(t=>new ResolvedBake(t,resolvePath.InvokeFunc(t.Color),t.Normal is null?null:resolvePath.InvokeFunc(t.Normal))).ToArray();
    }
    private void RenderBaked(Mode mode,string? export)
    {
        if(busy||disposed)return;
        string target=gamePath.Trim().ToLowerInvariant(),baseFile=overrideBase;
        Layer[] stack=layers.ToArray();
        bool allowShared=allowSharedPreview,left=gen2KeepLeft;
        int sourceChoice=sourceUvChoice;
        picture=null;bakedPictures=[];
        var cancel=bakeLifetime.Token;
        Run(async()=>
        {
            if(!OverlayEngine.IsBodyColor(target)||!stack.Any(x=>x.Visible&&x.Opacity>0))throw new InvalidDataException("Scan a body skin and add a visible tattoo PNG first.");
            bool normals=stack.Any(x=>x.Visible&&x.Opacity>0&&x.NormalPath is not null);
            if(mode==Mode.Export && (export is null||!Path.IsPathFullyQualified(export)||export.StartsWith(@"\\",StringComparison.Ordinal)||
                !string.Equals(Path.GetExtension(export),".pmp",StringComparison.OrdinalIgnoreCase)||File.Exists(export)))
                throw new IOException("Choose a new local .pmp filename.");
            var (player,collection,plan)=await framework.RunOnFrameworkThread(()=>
            {
                Alive();RequirePenumbra();
                ushort idx=PlayerIndex();Guid id=PreviewCollection(idx,mode==Mode.Character?allowShared:true);
                Clear();
                return (idx,id,ResolveBakeTargets(idx,target,normals));
            });
            if(plan.Select(x=>x.Target.Layout).Distinct().Count()<2)
                throw new InvalidOperationException("No other compatible body materials are enabled. Enable your body's Gen2/Gen3/Bibo compatibility textures and scan again.");
            BodyUv source=BodyUvMaterials.SourceFromIndex(sourceChoice);
            string render=Path.Combine(workspace,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(render);
            var results=new List<OverlayEngine.BakedTexture>();
            var previewFiles=new List<(string Label,string Path)>();
            string? sourceBase=null;
            int index=0;
            async Task<string> ReadBase(string path,string resolved,string folder,string label)
            {
                string input=resolved;
                if(!Path.IsPathFullyQualified(input))
                {
                    string vanilla=string.IsNullOrEmpty(input)?path:input;
                    string local=Path.Combine(folder,label+".tex");
                    var contents=await framework.RunOnFrameworkThread(()=>data.GetFile(vanilla)?.Data??throw new FileNotFoundException("Couldn't read the active game texture."));
                    await File.WriteAllBytesAsync(local,contents,cancel);input=local;
                }
                string png=Path.Combine(folder,label+".png"),read=input;
                await framework.RunOnFrameworkThread(async()=>{Alive();await convert.InvokeFunc(read,png,TexturePng,false);});
                if(!File.Exists(png))throw new IOException("Penumbra couldn't read a target base texture.");
                return png;
            }
            async Task<string> Texture(string png,string output)
            {
                await framework.RunOnFrameworkThread(async()=>{Alive();await convert.InvokeFunc(png,output,TextureRgba,true);});
                if(!File.Exists(output)||new FileInfo(output).Length<=80)throw new IOException("Penumbra didn't produce a texture.");
                return output;
            }
            // One target at a time; maps/pixels aren't kept by the plugin once the job finishes.
            // Reuse a single direction within this job if Gen2 is reached through the same map.
            var maps=new Dictionary<(BodyUv From,BodyUv To),UvMapData>();
            foreach(var item in plan)
            {
                cancel.ThrowIfCancellationRequested();Alive();
                string folder=Path.Combine(render,(index++).ToString());Directory.CreateDirectory(folder);
                var t=item.Target;
                await framework.RunOnFrameworkThread(()=>status=$"Baking {t.Layout} ({index}/{plan.Count})...");
                string basePng=t.Color==target&&baseFile.Length>0?baseFile:await ReadBase(t.Color,item.ColorSource,folder,"base");
                if(t.Layout==source&&sourceBase is null)sourceBase=basePng;
                UvBaker? baker=null;
                if(source!=t.Layout)
                {
                    UvMapData? map=null;
                    if(UvBaker.RequiredMap(source,t.Layout) is { } pair)
                    {
                        if(!maps.TryGetValue(pair,out map))
                        {
                            await framework.RunOnFrameworkThread(()=>status="Loading verified UV map (downloads once if missing)...");
                            map=await UvMapData.GetAsync(uvCache,proteusMaps,pair.From,pair.To,cancel);
                            maps.Add(pair,map);
                        }
                    }
                    baker=new UvBaker(source,t.Layout,map,left);
                }
                string colorPng=Path.Combine(folder,"composite.png");
                await Task.Run(()=>OverlayEngine.CompositeBaked(basePng,stack,colorPng,false,baker,cancel),cancel);
                previewFiles.Add(($"{t.Layout} ({Path.GetFileName(t.Color)})",colorPng));
                string? normalPng=null;
                if(t.Normal is not null)
                {
                    var normalBase=await ReadBase(t.Normal,item.NormalSource??"",folder,"base-normal");
                    normalPng=Path.Combine(folder,"composite-normal.png");
                    await Task.Run(()=>OverlayEngine.CompositeBaked(normalBase,stack,normalPng,true,baker,cancel),cancel);
                }
                if(mode!=Mode.Image)
                {
                    string color=await Texture(colorPng,Path.Combine(folder,"overlay.tex"));
                    string? normal=normalPng is null?null:await Texture(normalPng,Path.Combine(folder,"overlay-normal.tex"));
                    results.Add(new(t,color,normal));
                }
            }
            maps.Clear();
            if(mode!=Mode.Image)
                await framework.RunOnFrameworkThread(()=>
                {
                    Alive();RequirePenumbra();
                    ushort now=PlayerIndex();
                    if(now!=player||PreviewCollection(now,mode==Mode.Character?allowShared:true)!=collection||
                        !ResolveBakeTargets(now,target,normals).SequenceEqual(plan))
                        throw new InvalidOperationException("Character, skin, or Penumbra collection changed during the bake. Scan and try again.");
                    if(mode==Mode.Character)
                    {
                        var replacements=new Dictionary<string,string>(StringComparer.Ordinal);
                        foreach(var t in results){replacements.Add(t.Target.Color,t.ColorFile);if(t.Target.Normal is not null&&t.NormalFile is not null)replacements.Add(t.Target.Normal,t.NormalFile);}
                        int result=add.InvokeFunc(Tag,collection,replacements,string.Empty,Priority);
                        if(result!=TemporarySuccess)throw new InvalidOperationException("Penumbra declined the preview: "+result);
                        activeCollection=collection;redraw.InvokeAction(now,RedrawImmediate);
                    }
                });
            if(mode==Mode.Export)
            {
                Alive();cancel.ThrowIfCancellationRequested();
                await Task.Run(()=>OverlayEngine.ExportBakedPack(results,export!,Path.GetFileNameWithoutExtension(export!)),cancel);
            }
            await framework.RunOnFrameworkThread(()=>
            {
                Alive();bakedPictures=previewFiles.ToArray();picture=bakedPictures[0].Path;
                editorBasePath=sourceBase;editorBaseTarget=target;editorBaseOverride=baseFile;
                var layouts=plan.Select(p=>p.Target.Layout).Distinct().ToArray();
                var missing=Enum.GetValues<BodyUv>().Where(x=>!layouts.Contains(x)).ToArray();
                string summary=$"Baked {string.Join(", ",layouts)}. "+(missing.Length>0?$"Missing compatible materials: {string.Join(", ",missing)}. ":"");
                status=summary+(mode==Mode.Export?"Saved "+Path.GetFileName(export!)+".":mode==Mode.Character?"Temporary preview applied.":"Choose a Preview UV to inspect.");
            });
        });
    }
    private void Alive(){if(Volatile.Read(ref disposed))throw new OperationCanceledException();}
    private async void Run(Func<Task> action)
    {
        if(busy || disposed)return;
        busy=true;status="Working…";
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            if(!disposed) await framework.RunOnFrameworkThread(()=>status=ex.Message);
        }
        finally
        {
            if(!disposed) await framework.RunOnFrameworkThread(()=>busy=false);
        }
    }
    public void Dispose()
    {
        Volatile.Write(ref disposed,true);
        bakeLifetime.Cancel();
        open=false; editorOpen=false; dragging=false; editorAutoPreview=false;
        dialogs.Reset();
        try{Clear();}
        catch(Exception e){log.Warning("Jam Overlay: preview cleanup failed ({Type}); Penumbra restart clears temporary mods.",e.GetType().Name);}
    }
}