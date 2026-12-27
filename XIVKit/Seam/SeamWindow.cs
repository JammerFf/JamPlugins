using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using JamsOverlayTool;

namespace JTweaks.Seam;

internal sealed class SeamWindow : IDisposable
{
    const string Tag="XIVKit.SeamFix.PrivatePreview";
    const int Priority=100010;
    readonly IFramework framework;
    readonly IObjectTable objects;
    readonly IDataManager data;
    readonly IPluginLog log;
    readonly ICallGateSubscriber<bool> enabled;
    readonly ICallGateSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]> resources;
    readonly ICallGateSubscriber<int,(bool ObjectValid,bool IndividualSet,(Guid Id,string Name) EffectiveCollection)> collection;
    readonly ICallGateSubscriber<byte,(Guid Id,string Name)?> getCollection;
    readonly ICallGateSubscriber<string,string> resolve;
    readonly ICallGateSubscriber<string,string,int,bool,Task> convert;
    readonly ICallGateSubscriber<string,Guid,Dictionary<string,string>,string,int,int> add;
    readonly ICallGateSubscriber<string,Guid,int,int> remove;
    readonly ICallGateSubscriber<int,int,object> redraw;
    readonly FileDialogManager dialogs=new();
    readonly string workspace;
    readonly CancellationTokenSource lifetime=new();
    bool closeAdvancedOnOpen=true;
    bool open,busy,disposed,editFace=true,matchColor=true,matchSkin=true,matchMask=true,softNormal,matchPores=true,matchSurface=true,bilateralColor,matchSubsurface=true,matchLight,shaderUvPores=true,restoreConnection=true,repairConnector=true,relaxPores=true;
    float strength=1,width=.03f,brightnessBias,roughnessBias;
    Vector2 poreMultiplier=Vector2.One;
    ulong previewObject;long lastPreviewCheck;
    string status="Scan your character with the neck visible.";
    Guid? active;
    string? activeRender;
    Dictionary<string,string>? previewFiles;

    Candidate[] candidates=[];
    int selected;
    Snapshot? scanned;
    sealed record Skin(string Material,string Color,string? Normal,string? Mask,string ParameterSignature,SeamMaterial.Tile? Pores,bool IsStandardBody,bool IsOrdinarySkinLighting,SeamMaterial.LightingSettings? Lighting);
    sealed record Candidate(string FaceModel,string BodyModel,Skin Face,Skin Body,SeamModels.Ring Ring,int FaceConnections);
    sealed record Snapshot(ushort Player,ulong ObjectId,Guid Collection,Dictionary<string,string> Files);
    internal bool Busy=>busy;

    public SeamWindow(IDalamudPluginInterface pi,IFramework framework,IObjectTable objects,IDataManager data,IPluginLog log)
    {
        this.framework=framework;this.objects=objects;this.data=data;this.log=log;
        enabled=pi.GetIpcSubscriber<bool>("Penumbra.GetEnabledState");
        resources=pi.GetIpcSubscriber<ushort[],Dictionary<string,HashSet<string>>?[]>("Penumbra.GetGameObjectResourcePaths.V5");
        collection=pi.GetIpcSubscriber<int,(bool,bool,(Guid,string))>("Penumbra.GetCollectionForObject.V5");
        getCollection=pi.GetIpcSubscriber<byte,(Guid,string)?>("Penumbra.GetCollection");
        resolve=pi.GetIpcSubscriber<string,string>("Penumbra.ResolvePlayerPath");
        convert=pi.GetIpcSubscriber<string,string,int,bool,Task>("Penumbra.ConvertTextureFile");
        add=pi.GetIpcSubscriber<string,Guid,Dictionary<string,string>,string,int,int>("Penumbra.AddTemporaryMod.V5");
        remove=pi.GetIpcSubscriber<string,Guid,int,int>("Penumbra.RemoveTemporaryMod.V5");
        redraw=pi.GetIpcSubscriber<int,int,object>("Penumbra.RedrawObject.V5");
        workspace=Path.Combine(pi.GetPluginConfigDirectory(),"seam-renders",Guid.NewGuid().ToString("N"));
    }

    private void Alive(){lifetime.Token.ThrowIfCancellationRequested();}
    private Snapshot Capture(bool preview=false)
    {
        Alive();if(!enabled.InvokeFunc())throw new InvalidOperationException("Enable Penumbra first.");
        var p=objects.LocalPlayer??throw new InvalidOperationException("Log in on the character you want to edit.");
        var c=collection.InvokeFunc(p.ObjectIndex);
        Guid id=preview?OverlayEngine.ValidatePreviewCollection(c.ObjectValid,c.EffectiveCollection.Id,
            getCollection.InvokeFunc(224)?.Id,getCollection.InvokeFunc(0)?.Id,c.IndividualSet,true):
            c.ObjectValid?c.EffectiveCollection.Id:Guid.Empty;
        if(id==Guid.Empty)throw new InvalidOperationException("No active Penumbra collection.");
        var loaded=resources.InvokeFunc(new[]{p.ObjectIndex}).FirstOrDefault()??new();
        var paths=loaded.Values.SelectMany(x=>x).Distinct(StringComparer.Ordinal).ToArray();
        var picked=paths.Where(x=>SeamModels.IsFaceModel(x)||SeamModels.IsBodyModel(x)||
            SeamModels.SafeGamePath(x,".mtrl")&&x.Contains("/obj/")||
            SeamModels.SafeGamePath(x,".tex")&&(x.Contains("/obj/face/")||x.Contains("/obj/body/")||x.StartsWith("chara/bibo_"))).ToArray();
        // Include other loaded chara textures for nonstandard skin paths; only read a texture bound
        // by the matched skin material, never arbitrary files.
        picked=picked.Concat(paths.Where(x=>SeamModels.SafeGamePath(x,".tex"))).Distinct().ToArray();
        if(picked.Length>2048)throw new InvalidOperationException("Too many active resources. Try a simpler outfit.");
        var files=picked.ToDictionary(x=>x,x=>resolve.InvokeFunc(x),StringComparer.Ordinal);
        // Resource paths can identify a vanilla shared-race model under a different actual path.
        // Fall back only to a unique observed game-model path, not an arbitrary external path.
        foreach(var path in picked.Where(x=>SeamModels.IsFaceModel(x)||SeamModels.IsBodyModel(x)))
        {
            if(!string.IsNullOrEmpty(files[path])&&files[path]!=path)continue;
            var actual=loaded.Where(x=>x.Value.Contains(path)&&SeamModels.SafeGamePath(x.Key,".mdl")).Select(x=>x.Key).Distinct().ToArray();
            if(actual.Length==1)files[path]=actual[0];
        }
        return new(p.ObjectIndex,(ulong)p.GameObjectId,id,files);
    }
    static bool Same(Snapshot a,Snapshot b,IEnumerable<string> paths)=>
        a.Player==b.Player&&a.ObjectId==b.ObjectId&&a.Collection==b.Collection&&paths.All(p=>
            a.Files.TryGetValue(p,out var x)&&b.Files.TryGetValue(p,out var y)&&StringComparer.OrdinalIgnoreCase.Equals(x,y));
    static string SafeLocal(string path,string ext)
    {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!path.EndsWith(ext,StringComparison.OrdinalIgnoreCase)||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)
            throw new InvalidDataException("A skin resource is not a supported local file.");
        for(FileSystemInfo? e=new FileInfo(path);e!=null;e=e switch{FileInfo f=>f.Directory,DirectoryInfo d=>d.Parent,_=>null})
            if((e.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked skin files aren't supported.");
        return path;
    }
    async Task<byte[]> Read(Snapshot s,string game,int limit)
    {
        if(!s.Files.TryGetValue(game,out var file))throw new InvalidDataException("An expected resource is no longer loaded.");
        byte[] bytes;
        if(Path.IsPathFullyQualified(file))
        {
            var local=SafeLocal(file,Path.GetExtension(game));
            var info=new FileInfo(local);if(info.Length<=0||info.Length>limit)throw new InvalidDataException("Unsupported skin resource size.");
            bytes=await File.ReadAllBytesAsync(local,lifetime.Token);
        }
        else
        {
            var path=string.IsNullOrEmpty(file)?game:file;
            if(!SeamModels.SafeGamePath(path,Path.GetExtension(game)))throw new InvalidDataException("Unexpected game resource path.");
            bytes=await framework.RunOnFrameworkThread(()=>data.GetFile(path)?.Data??throw new FileNotFoundException("Couldn't read an active game resource."));
        }
        if(bytes.Length<=0||bytes.Length>limit)throw new InvalidDataException("Unsupported skin resource size.");
        return bytes;
    }

    // Only the active skin shader, with exact loaded texture paths. Do not copy entire material
    // constants (face/body shader keys differ by design) or edit gear, eyes, hair or shaders.
    static Skin? ReadSkin(string path,byte[] b,Snapshot s)
    {
        var maps=SeamMaterial.Parse(b);if(maps is null)return null;
        var color=SeamMaterial.LoadedPath(maps.Color,s.Files.Keys);if(color is null)return null;
        return new(path,color,SeamMaterial.LoadedPath(maps.Normal,s.Files.Keys),
            SeamMaterial.LoadedPath(maps.Mask,s.Files.Keys),maps.ParameterSignature,maps.Pores,maps.IsStandardBody,maps.IsOrdinarySkinLighting,maps.Lighting);
    }
    async Task<Candidate[]> Scan(Snapshot s)
    {
        var paths=s.Files.Keys.ToArray();
        var faceModels=paths.Where(SeamModels.IsFaceModel).ToArray();
        var bodyModels=paths.Where(SeamModels.IsBodyModel).ToArray();
        if(faceModels.Length==0||bodyModels.Length==0)throw new InvalidOperationException("No face and upper-body model detected. Show your neck and try again.");
        if(faceModels.Length>8||bodyModels.Length>12)throw new InvalidOperationException("Too many models. Try a simple outfit.");
        var materialPaths=paths.Where(p=>SeamModels.SafeGamePath(p,".mtrl")&&
            (p.Contains("/obj/face/")||p.Contains("/obj/body/"))).ToArray();
        var skins=new List<Skin>();
        foreach(var path in materialPaths.Take(48))
        {
            Alive();try{var skin=ReadSkin(path,await Read(s,path,65535),s);if(skin!=null)skins.Add(skin);}
            catch(InvalidDataException){}
        }
        var meshes=new List<(string Model,SeamModels.Mesh Mesh,Skin Skin,bool Face,int Connections)>();
        foreach(var path in faceModels.Concat(bodyModels))
        {
            Alive();
            SeamModels.Mesh[] parsed;int connections=-1;
            try
            {
                var bytes=await Read(s,path,64*1024*1024);
                parsed=await Task.Run(()=>SeamModels.Read(bytes),lifetime.Token);
                if(SeamModels.IsFaceModel(path)&&bytes.Length>=4&&BinaryPrimitives.ReadUInt32LittleEndian(bytes)==0x01000006)
                    try{connections=SeamNeckConnection.Count(bytes);}catch(InvalidDataException){}
            }
            catch(InvalidDataException){continue;}
            catch(FileNotFoundException){continue;}
            bool face=SeamModels.IsFaceModel(path);
            foreach(var mesh in parsed)
            {
                string name=Path.GetFileName(mesh.Material);
                                var possible=skins.Where(k=>k.Material.Contains(face?"/obj/face/":"/obj/body/")).ToArray();
                var matches=possible.Where(k=>Path.GetFileName(k.Material)==name).ToArray();
                // Skin material loading can remap the model's base race to the character race.
                // Only accept one unambiguous exact suffix (body number and layout unchanged).
                if(matches.Length==0&&name.StartsWith("mt_c")&&name.Length>8)
                    matches=possible.Where(k=>{var n=Path.GetFileName(k.Material);return n.StartsWith("mt_c")&&n.Length>8&&n[8..]==name[8..];}).ToArray();
                if(matches.Length==1)meshes.Add((path,mesh,matches[0],face,connections));
            }
        }
        var result=new List<Candidate>();
        var references=new Dictionary<string,SeamModels.Mesh[]>();
        foreach(var f in meshes.Where(m=>m.Face))
        foreach(var b in meshes.Where(m=>!m.Face))
        {
            Alive();if(f.Skin.Color==b.Skin.Color&&!SeamGeometry.IsConnector(b.Model))continue;
            var ring=SeamModels.FindRing(f.Mesh.Boundary,b.Mesh.Boundary);
            if(ring is null)
            {
                static string Race(string material)=>material.Length>=8&&material.StartsWith("mt_c")&&material.AsSpan(4,4).ToString().All(char.IsAsciiDigit)?material.Substring(3,5):"";
                string baseRace=Race(b.Mesh.Material),headRace=Race(f.Mesh.Material);
                if(baseRace.Length==5&&headRace.Length==5&&baseRace!=headRace)
                {
                    if(!references.TryGetValue(baseRace,out var refMeshes))
                    {
                        string vanilla=$"chara/human/{baseRace}/obj/face/f0001/model/{baseRace}f0001_fac.mdl";
                        byte[]? bytes=await framework.RunOnFrameworkThread(()=>data.GetFile(vanilla)?.Data);
                        references[baseRace]=refMeshes=bytes is null?[]:SeamModels.Read(bytes);
                    }
                    var matched=refMeshes.Where(m=>m.Material.EndsWith("_fac_a.mtrl")).Select(m=>SeamModels.FindRing(m.Boundary,b.Mesh.Boundary)).FirstOrDefault(m=>m is not null);
                    if(matched is not null)ring=SeamModels.AlignReference(f.Mesh,matched);
                }
            }
            if(ring is not null)result.Add(new(f.Model,b.Model,f.Skin,b.Skin,ring,f.Connections));
        }
        return result.GroupBy(x=>(x.Face.Material,x.Body.Material)).Select(g=>g.OrderByDescending(c=>SeamGeometry.IsConnector(c.BodyModel)&&!c.Ring.RaceAdjusted).ThenByDescending(c=>c.Ring.Points.Length).First())
            .OrderByDescending(x=>SeamGeometry.IsConnector(x.BodyModel)&&!x.Ring.RaceAdjusted).ThenBy(x=>x.Ring.RaceAdjusted).ThenBy(x=>x.Ring.Gap).ThenByDescending(x=>x.Ring.Points.Length).ToArray();
    }
    IEnumerable<string> Required(Candidate c)=>new[]{c.FaceModel,c.BodyModel,c.Face.Material,c.Body.Material,c.Face.Color,c.Body.Color,
        c.Face.Normal,c.Body.Normal,c.Face.Mask,c.Body.Mask}.OfType<string>().Distinct();
    void Clear()
    {
        if(active is not Guid id)return;
        int ec=remove.InvokeFunc(Tag,id,Priority);
        if(ec is not (0 or 1 or 2 or 3))throw new InvalidOperationException("Penumbra couldn't remove the preview. Try Clear again.");
        active=null;previewFiles=null;
        try{if(objects.LocalPlayer is { } p)redraw.InvokeAction(p.ObjectIndex,0);}
        finally { if(activeRender is { } dir){activeRender=null;Retire(dir);} }

    }
    void Retire(string folder)
    {
        if(Path.GetDirectoryName(folder)!=workspace)return;
        _=Task.Run(async()=>
        {
            await Task.Delay(2000);
            try
            {
                if(!Directory.Exists(folder)||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return;
                foreach(var f in Directory.EnumerateFiles(folder))
                    if((File.GetAttributes(f)&FileAttributes.ReparsePoint)==0)File.Delete(f);
                Directory.Delete(folder,false);
                if(Directory.Exists(workspace)&&!Directory.EnumerateFileSystemEntries(workspace).Any())Directory.Delete(workspace,false);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        });
    }
    internal bool TryClose()
    {
        if(busy){status="Wait for the current job.";return false;}
        try{Clear();open=false;dialogs.Reset();return true;}catch(Exception ex){status=ex.Message;return false;}
    }
    internal void Toggle(){if(open)TryClose();else if(!disposed){closeAdvancedOnOpen=true;open=true;if(scanned is null)StartScan();}}
    void StartScan()
    {
        Run(async()=>
        {
            await framework.RunOnFrameworkThread(Clear);
            var snap=await framework.RunOnFrameworkThread(()=>Capture());
            var found=await Task.Run(()=>Scan(snap),lifetime.Token);
            await framework.RunOnFrameworkThread(()=>
            {
                Alive();scanned=snap;candidates=found;selected=0;
                status=found.Length==0?"No compatible neck ring found. Show the neck and scan again.":
                    $"Ready to preview. {found.Length} compatible neck pair(s) detected.";
            });
        });
    }
    async Task<string> ToPng(Snapshot s,string path,string directory,string label)
    {
        byte[] bytes=await Read(s,path,160*1024*1024);
        string input=Path.Combine(directory,label+"-input.tex"),output=Path.Combine(directory,label+".png");
        await File.WriteAllBytesAsync(input,bytes,lifetime.Token);
        await framework.RunOnFrameworkThread(async()=>{Alive();await convert.InvokeFunc(input,output,0,false);});
        if(!File.Exists(output))throw new IOException("Penumbra could not decode a texture.");
        return output;
    }
    enum PoreMode { Normal, MatchOnly, DisableBoth, SurfaceOnly, CombinedWithoutPores, BodyTileOnly, BilateralOnly, MatteOnly, MaterialLightingOnly, ConnectionOnly }
    void Render(bool isPreview,string? export=null,PoreMode mode=PoreMode.Normal)
    {
        if(scanned is not { } old||selected<0||selected>=candidates.Length)return;
        var candidate=candidates[selected];bool face=editFace,texture=mode is PoreMode.Normal or PoreMode.CombinedWithoutPores;
        bool connection=mode==PoreMode.ConnectionOnly||texture&&restoreConnection&&candidate.FaceConnections==0;bool ordinary=candidate.Face.IsOrdinarySkinLighting&&candidate.Body.IsOrdinarySkinLighting;bool lighting=mode==PoreMode.MaterialLightingOnly||texture&&matchLight&&ordinary&&candidate.Face.Lighting is not null&&candidate.Body.Lighting is not null;bool color=mode==PoreMode.BilateralOnly||texture&&matchColor,bothColor=mode==PoreMode.BilateralOnly||texture&&matchColor&&bilateralColor,skin=texture&&matchSkin,mask=texture&&matchMask,subsurface=texture&&matchSubsurface&&ordinary,surface=mode==PoreMode.SurfaceOnly||texture&&matchSurface&&SeamSurface.Available(candidate.Ring),detail=texture&&softNormal&&!surface;
        bool pores=mode is PoreMode.MatchOnly or PoreMode.DisableBoth or PoreMode.CombinedWithoutPores||mode==PoreMode.Normal&&matchPores&&candidate.Face.Pores is not null&&candidate.Body.Pores is not null;
        var multiplier=poreMultiplier;var poreRing=SeamModels.PoreRing(candidate.Ring,shaderUvPores);
        bool correctConnector=texture&&repairConnector&&SeamGeometry.IsConnector(candidate.BodyModel)&&!candidate.Ring.RaceAdjusted;
        bool relax=mode==PoreMode.Normal&&relaxPores&&face&&pores&&shaderUvPores&&SeamModels.HasFaceTileUv(candidate.Ring);
        float amount=mode is PoreMode.BodyTileOnly or PoreMode.MatteOnly?1:strength,range=width,brightness=brightnessBias,roughness=roughnessBias;
        Run(async()=>
        {
            await framework.RunOnFrameworkThread(Clear);
            var snap=await framework.RunOnFrameworkThread(()=>Capture(isPreview));
            if(!Same(old,snap,Required(candidate)))throw new InvalidOperationException("Active skin or collection changed. Scan again.");
            // Diagnostics must verify the live skin shader immediately before editing packed
            // mask channels; an in-place material edit could otherwise reinterpret alpha/SSS.
            if(subsurface||lighting||mode is PoreMode.BodyTileOnly or PoreMode.MatteOnly)
            {
                foreach(var material in new[]{candidate.Face,candidate.Body})
                {
                    var current=ReadSkin(material.Material,await Read(snap,material.Material,65535),snap);
                    if(current!=material||current is null||!current.IsOrdinarySkinLighting)
                        throw new InvalidOperationException("Skin material mode changed. Scan again.");
                }
            }
            var folder=Path.Combine(workspace,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            bool keep=false;
            try {
            var files=new Dictionary<string,string>(StringComparer.Ordinal);float before=0,after=0,surfaceBefore=0,surfaceAfter=0;int serial=0,lightChanges=0,lightCompared=0,colorSides=0;
            SeamMaterial.Tile? matchedFaceTile=null;bool connectionRestored=false;var geometryNotes=new List<string>();
            var src=face?candidate.Body:candidate.Face;var dst=face?candidate.Face:candidate.Body;
            async Task Edit(string target,string reference,SeamBlend.Channels channel,bool side,bool flatten=false,bool shade=false,bool skipChannel=false,bool blendBoth=false,bool sss=false)
            {
                if(target==reference) return;
                int index=serial++;var a=await ToPng(snap,target,folder,$"t{index}");var b=await ToPng(snap,reference,folder,$"r{index}");
                string png=Path.Combine(folder,$"fixed{index}.png");
                var res=await Task.Run(()=>
                {
                    using var t=OverlayEngine.LoadPng(a);using var r=OverlayEngine.LoadPng(b);
                    var result=blendBoth?SeamBilateralColor.Apply(t,r,candidate.Ring,side,amount,range,lifetime.Token):skipChannel?new SeamBlend.Result(0,0,0):SeamBlend.ApplyAdjusted(t,r,candidate.Ring,side,channel,amount,range,channel==SeamBlend.Channels.Color?brightness:channel==SeamBlend.Channels.Mask?roughness:0,lifetime.Token);
                    if(shade)
                    {
                        var more=SeamSurface.Apply(t,r,candidate.Ring,side,amount,range,lifetime.Token);
                        surfaceBefore=more.DifferenceBefore;surfaceAfter=more.EstimatedAfter;
                        result=result with{ChangedPixels=result.ChangedPixels+more.ChangedPixels};
                    }
                    if(flatten){var more=SeamBlend.Apply(t,r,candidate.Ring,side,SeamBlend.Channels.NormalDetail,amount,range,lifetime.Token);result=result with{ChangedPixels=result.ChangedPixels+more.ChangedPixels};} if(sss){var more=SeamBlend.Apply(t,r,candidate.Ring,side,SeamBlend.Channels.Subsurface,amount,range,lifetime.Token);result=result with{ChangedPixels=result.ChangedPixels+more.ChangedPixels};}
                    using var fs=new FileStream(png,FileMode.CreateNew,FileAccess.Write);t.Save(fs);return result;
                },lifetime.Token);
                if(channel==SeamBlend.Channels.Color){before+=res.DifferenceBefore;after+=res.EstimatedAfter;colorSides++;}
                if(res.ChangedPixels==0)return;
                string tex=Path.Combine(folder,$"fixed{index}.tex");
                await framework.RunOnFrameworkThread(async()=>{Alive();await convert.InvokeFunc(png,tex,3,true);});
                if(!File.Exists(tex)||new FileInfo(tex).Length<=80)throw new IOException("Penumbra could not encode a corrected texture.");
                files.Add(target,tex);
            }
            if(color){await Edit(dst.Color,src.Color,SeamBlend.Channels.Color,face,blendBoth:bothColor);if(bothColor)await Edit(src.Color,dst.Color,SeamBlend.Channels.Color,!face,blendBoth:true);}
            if((skin||detail||surface)&&dst.Normal is { } dn&&src.Normal is { } sn)
            {
                await Edit(dn,sn,skin?SeamBlend.Channels.SkinTint:SeamBlend.Channels.NormalDetail,face,detail&&skin,surface,surface&&!skin);
                if(detail)await Edit(sn,dn,SeamBlend.Channels.NormalDetail,!face);
            }
            if((mask||subsurface)&&dst.Mask is { } dm&&src.Mask is { } sm)await Edit(dm,sm,mask?SeamBlend.Channels.Mask:SeamBlend.Channels.Subsurface,face,sss:mask&&subsurface);
            if(mode==PoreMode.BodyTileOnly)
            {
                if(!ordinary||!candidate.Body.IsStandardBody||candidate.Body.Normal is not { } dry||candidate.Face.Normal is not { } fn||dry==fn)
                    throw new InvalidOperationException("The selected body does not expose a distinct, standard body tile mask.");
                await Edit(dry,fn,SeamBlend.Channels.BodyTileMask,false);
            }
            if(mode==PoreMode.MatteOnly)
            {
                if(!ordinary||candidate.Face.Mask is not { } fm||candidate.Body.Mask is not { } bm||fm==bm)
                    throw new InvalidOperationException("The selected skins do not expose distinct ordinary specular masks.");
                await Edit(fm,bm,SeamBlend.Channels.MatteDiagnostic,true);
                await Edit(bm,fm,SeamBlend.Channels.MatteDiagnostic,false);
            }
            bool aliasFace=new[]{candidate.Face.Color,candidate.Face.Normal,candidate.Face.Mask}.OfType<string>().Any(files.ContainsKey);
            if(pores||lighting||aliasFace)
            {
                async Task<byte[]> ReadOriginalMaterial(Skin material)
                {
                    var bytes=await Read(snap,material.Material,65535);
                    var current=SeamMaterial.Parse(bytes);
                    if(current is null||current.ParameterSignature!=material.ParameterSignature||
                        current.Pores!=material.Pores||current.IsOrdinarySkinLighting!=material.IsOrdinarySkinLighting)
                        throw new InvalidOperationException("Skin material settings changed. Scan again.");
                    return bytes;
                }
                async Task AddMaterial(Skin material,byte[] source,byte[] output)
                {
                    if(source.AsSpan().SequenceEqual(output))return;
                    string path=Path.Combine(folder,$"fixed-material-{serial++}.mtrl");
                    await File.WriteAllBytesAsync(path,output,lifetime.Token);
                    if(!files.TryAdd(material.Material,path))throw new InvalidDataException("Duplicate skin material redirect.");
                }
                var f=await ReadOriginalMaterial(candidate.Face);var b=await ReadOriginalMaterial(candidate.Body);
                byte[] fOut=f,bOut=b;
                if(lighting)
                {
                    if(!ordinary)throw new InvalidOperationException("Nonstandard skin shader lighting cannot be matched safely.");
                    var result=SeamMaterial.MatchLighting(face?f:b,face?b:f);
                    lightChanges=result.ChangedFields;lightCompared=result.ComparedFields;
                    if(face)fOut=result.Bytes;else bOut=result.Bytes;
                }
                if(pores)
                {
                    if(candidate.Face.Pores is not { } fp||candidate.Body.Pores is not { } bp)
                        throw new InvalidOperationException("The selected skin pair does not expose supported tile constants.");
                    if(mode is PoreMode.DisableBoth or PoreMode.CombinedWithoutPores)
                    {
                        fOut=SeamMaterial.PatchTile(fOut,fp with{Alpha=0});
                        bOut=SeamMaterial.PatchTile(bOut,bp with{Alpha=0});
                    }
                    else
                    {
                        var matched=SeamMaterial.MatchPores(face?fp:bp,face?bp:fp,poreRing,face,multiplier);
                        if(face){fOut=SeamMaterial.PatchTile(fOut,matched.Settings);matchedFaceTile=matched.Settings;}
                        else bOut=SeamMaterial.PatchTile(bOut,matched.Settings);
                    }
                }
                if(aliasFace)
                {
                    try{
                        var aliases=SeamMaterial.AliasCorrectedFaceMaps(fOut,candidate.Face.Material,snap.Files.Keys,files,new[]{candidate.Face.Color,candidate.Face.Normal,candidate.Face.Mask});
                        fOut=aliases.Bytes;
                        if(aliases.Count>0)geometryNotes.Add("Face texture corrections isolated to the selected material.");
                    }catch(InvalidDataException){foreach(var path in new[]{candidate.Face.Color,candidate.Face.Normal,candidate.Face.Mask}.OfType<string>())files.Remove(path);geometryNotes.Add("Face texture corrections skipped (shared paths could not be isolated).");}
                }
                await AddMaterial(candidate.Face,f,fOut);
                await AddMaterial(candidate.Body,b,bOut);
            }
            if(connection||relax||correctConnector)
            {
                var originalFace=await Read(snap,candidate.FaceModel,64*1024*1024);byte[] faceOutput=originalFace;
                if(connection)
                {
                    try{
                        if(candidate.FaceConnections!=0||SeamNeckConnection.Count(originalFace)!=0)throw new InvalidDataException("Face connection state changed.");
                var vanilla=await framework.RunOnFrameworkThread(()=>data.GetFile(candidate.FaceModel)?.Data);
                // The two clans may use separate face paths. Only attempt the same-race
                // base face if the exact vanilla variant does not have connector data.
                // Restore validates actual rim position, normal, weights and remaps bone slots.
                if(vanilla is null||SeamNeckConnection.Count(vanilla)==0)
                {
                    var path=candidate.FaceModel;
                    var m=System.Text.RegularExpressions.Regex.Match(path,@"^chara/human/(c\d{4})/obj/face/f(01\d{2})/model/\1f\2_fac\.mdl$");
                    if(!m.Success||!int.TryParse(m.Groups[2].Value,out int faceNumber)||faceNumber is <101 or >199)
                        throw new InvalidOperationException("No compatible vanilla face reference found.");
                    var race=m.Groups[1].Value;var baseFace=(faceNumber-100).ToString("0000");
                    vanilla=await framework.RunOnFrameworkThread(()=>data.GetFile($"chara/human/{race}/obj/face/f{baseFace}/model/{race}f{baseFace}_fac.mdl")?.Data);
                }
                if(vanilla is null)throw new InvalidOperationException("No compatible vanilla face reference found.");
                faceOutput=await Task.Run(()=>SeamNeckConnection.Restore(faceOutput,vanilla),lifetime.Token);
                if(SeamNeckConnection.Count(faceOutput)<=0)throw new InvalidDataException("Neck connection restoration did not validate.");
                        connectionRestored=true;
                    }catch(InvalidDataException){if(mode==PoreMode.ConnectionOnly)throw;geometryNotes.Add("Face connection restoration skipped (incompatible reference).");}
                    catch(InvalidOperationException){if(mode==PoreMode.ConnectionOnly)throw;geometryNotes.Add("Face connection restoration skipped (no verified reference).");}
                }
                if(correctConnector)
                {
                    try{
                        var source=await Read(snap,candidate.BodyModel,64*1024*1024);
                        var result=await Task.Run(()=>SeamGeometry.RepairConnector(faceOutput,source,candidate.Ring),lifetime.Token);
                        if(!source.AsSpan().SequenceEqual(result.Bytes)){string model=Path.Combine(folder,$"fixed-connector-{serial++}.mdl");await File.WriteAllBytesAsync(model,result.Bytes,lifetime.Token);files.Add(candidate.BodyModel,model);geometryNotes.Add($"Connector aligned ({1000*result.GapBefore:F2} mm).");}
                    }catch(InvalidDataException){geometryNotes.Add("Connector alignment skipped (unsupported topology or weights).");}
                }
                if(relax&&matchedFaceTile is { } ft&&candidate.Body.Pores is { } bt)
                {
                    try{
                        var result=await Task.Run(()=>SeamGeometry.RelaxPores(faceOutput,candidate.Ring,ft.Scale,bt.Scale),lifetime.Token);
                        faceOutput=result.Bytes;geometryNotes.Add($"Pore stretching reduced ({result.StretchBefore:F1} → {result.StretchAfter:F1}).");
                    }catch(InvalidDataException){geometryNotes.Add("Pore relaxation skipped (no verified improvement).");}
                }
                if(!originalFace.AsSpan().SequenceEqual(faceOutput))
                {
                    string model=Path.Combine(folder,$"fixed-face-{serial++}.mdl");await File.WriteAllBytesAsync(model,faceOutput,lifetime.Token);files.Add(candidate.FaceModel,model);
                }
            }
            if(files.Count==0)throw new InvalidOperationException(lighting?$"Verified material lighting: {lightCompared} comparable field(s), {lightChanges} changed. No correction was needed or available.":"Selected settings already match or no correction was available.");
            await framework.RunOnFrameworkThread(()=>
            {
                Alive();var now=Capture(isPreview);
                if(!Same(snap,now,Required(candidate)))throw new InvalidOperationException("Skin or collection changed while rendering. Scan again.");
                if(isPreview)
                {
                    int ec=add.InvokeFunc(Tag,now.Collection,files,string.Empty,Priority);
                    if(ec!=0)throw new InvalidOperationException("Penumbra declined the preview: "+ec);
                    active=now.Collection;previewObject=now.ObjectId;activeRender=folder;previewFiles=mode==PoreMode.Normal?new(files,StringComparer.Ordinal):null;keep=true;
                    redraw.InvokeAction(now.Player,0);
                }
            });
            if(!isPreview)
            {
                Alive();if(export is null)throw new IOException("Choose a local PMP filename.");
                await Task.Run(()=>SeamBlend.Export(files,export),lifetime.Token);
            }
            await framework.RunOnFrameworkThread(()=>status=(isPreview?"Preview applied. Clear to revert.":"Saved local PMP. Import above your skin mods.")+
                $" {files.Count} resource(s)."+(mode is PoreMode.DisableBoth or PoreMode.CombinedWithoutPores?" Tile opacity set to zero on both sides.":"")+(color?$" {(bothColor?"Edge-to-midpoint colour mismatch":"Raw colour mismatch")} {before/Math.Max(1,colorSides):F1} -> {after/Math.Max(1,colorSides):F1}.":"")+(mode==PoreMode.BodyTileOnly?" Body neck tile mask faded toward zero; face untouched.":"")+(mode==PoreMode.MatteOnly?" Neck specular suppressed on both sides.":"")+(lighting?$" Material lighting: {lightChanges}/{lightCompared} verified fields changed.":"")+(connectionRestored?" Missing vanilla neck connections restored.":"")+(geometryNotes.Count>0?" "+string.Join(" ",geometryNotes):"")+(surface?$" Surface tilt mismatch {surfaceBefore:F1}° -> {surfaceAfter:F1}° (estimated).":""));
            }finally{if(!keep)Retire(folder);}
        });
    }
    void SavePreview(string path)
    {
        if(active is not Guid id||previewFiles is not { } shown)return;
        var files=new Dictionary<string,string>(shown,StringComparer.Ordinal);
        Run(async()=>{
            await framework.RunOnFrameworkThread(()=>{Alive();var p=objects.LocalPlayer;if(p is null||(ulong)p.GameObjectId!=previewObject||active!=id||collection.InvokeFunc(p.ObjectIndex).EffectiveCollection.Id!=id)throw new InvalidOperationException("Preview changed. Scan again.");});
            await Task.Run(()=>SeamBlend.Export(files,path),lifetime.Token);
            await framework.RunOnFrameworkThread(()=>status="Saved the displayed preview as a local PMP.");
        });
    }
    void ResetRecommended(){editFace=true;matchColor=matchSkin=matchMask=matchPores=matchSurface=matchSubsurface=shaderUvPores=restoreConnection=repairConnector=relaxPores=true;softNormal=bilateralColor=matchLight=false;strength=1;width=.03f;brightnessBias=roughnessBias=0;poreMultiplier=Vector2.One;}
    async void Run(Func<Task> action)
    {
        if(busy||disposed)return;busy=true;status="Working.";
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception ex){if(!disposed)await framework.RunOnFrameworkThread(()=>status=ex is FileNotFoundException?"An active resource disappeared. Redraw and scan again.":ex.Message);}
        finally{if(!disposed)await framework.RunOnFrameworkThread(()=>busy=false);}
    }
    internal void Draw()
    {
        if(!open||disposed)return;
        if(active is Guid id&&!busy&&Environment.TickCount64-lastPreviewCheck>1000)
        {
            lastPreviewCheck=Environment.TickCount64;
            try
            {
                var player=objects.LocalPlayer;
                if(player is null||(ulong)player.GameObjectId!=previewObject||collection.InvokeFunc(player.ObjectIndex).EffectiveCollection.Id!=id)
                {Clear();status="Preview cleared because your character or collection changed.";}
            }catch{status="Could not verify the preview collection. Clear the preview before switching character.";}
        }
        bool show=true;ImGui.SetNextWindowSize(new Vector2(560,430),ImGuiCond.FirstUseEver);
        if(ImGui.Begin("Seam Fix##XIVKitSeam",ref show))
        {
            ImGui.BeginDisabled(busy);
            if(ImGui.Button("Scan neck"))StartScan();
            if(candidates.Length>0)
            {
                var c=candidates[Math.Clamp(selected,0,candidates.Length-1)];
                if(candidates.Length>1&&ImGui.BeginCombo("Neck pair",Path.GetFileName(c.Body.Material)))
                {
                    for(int i=0;i<candidates.Length;i++)if(ImGui.Selectable(Path.GetFileName(candidates[i].Face.Material)+" / "+Path.GetFileName(candidates[i].Body.Material)+$"##{i}",i==selected))selected=i;
                    ImGui.EndCombo();
                }
                ImGui.TextWrapped(SeamGeometry.IsConnector(c.BodyModel)?"Neck connector detected.":"Face and body detected.");
                if(ImGui.Button("Preview on character"))Render(true);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Temporary preview uses your active collection; other characters sharing it may be affected.");
                ImGui.SameLine();ImGui.BeginDisabled(active is null||previewFiles is null);
                if(ImGui.Button("Save local .pmp"))dialogs.SaveFileDialog("Save displayed seam preview",".pmp","Neck Seam Fix",".pmp",(ok,p)=>{if(ok)SavePreview(p);});
                ImGui.EndDisabled();
                if(closeAdvancedOnOpen){ImGui.SetNextItemOpen(false,ImGuiCond.Always);closeAdvancedOnOpen=false;}
                if(ImGui.CollapsingHeader("Advanced options"))
                {
                if(ImGui.Button("Reset recommended settings"))ResetRecommended();
                ImGui.TextWrapped(c.Ring.RaceAdjusted?$"Matched {c.Ring.Points.Length} neck points using shared-body race adjustment. Check preview carefully.":$"Matched {c.Ring.Points.Length} neck points; largest gap {1000*c.Ring.Gap:F1} mm.");
                if(ImGui.CollapsingHeader("Active materials"))
                {ImGui.TextWrapped("Face: "+Path.GetFileName(c.Face.Material));ImGui.TextWrapped("Body: "+Path.GetFileName(c.Body.Material));
                 ImGui.TextWrapped(c.Face.ParameterSignature==c.Body.ParameterSignature?"Material parameters match.":"Material parameters differ. Pore matching changes only the three tile constants.");}
                int direction=editFace?1:0;
                if(ImGui.Combo("Match",ref direction,new[]{"Body to face","Face to body"},2))editFace=direction==1;
                ImGui.Checkbox("Skin colour",ref matchColor);
                ImGui.BeginDisabled(!SeamGeometry.IsConnector(c.BodyModel)||c.Ring.RaceAdjusted);ImGui.Checkbox("Align neck connector geometry",ref repairConnector);ImGui.EndDisabled();
                ImGui.BeginDisabled(!matchPores||!shaderUvPores||!editFace);ImGui.Checkbox("Relax stretched face pores",ref relaxPores);ImGui.EndDisabled();
                ImGui.BeginDisabled(!matchColor);
                ImGui.Checkbox("Blend colour on both sides",ref bilateralColor);
                ImGui.EndDisabled();
                if(ImGui.Button("Preview bilateral colour"))Render(true,null,PoreMode.BilateralOnly);
                if(c.FaceConnections==0)
                {
                    ImGui.TextWrapped("Face has no neck connection records. A verified vanilla reference may repair edge shading.");
                    ImGui.Checkbox("Restore missing neck connection (face model)",ref restoreConnection);
                    if(ImGui.Button("Preview neck connection repair"))Render(true,null,PoreMode.ConnectionOnly);
                }
                else ImGui.TextDisabled(c.FaceConnections>0?$"Face neck connections: {c.FaceConnections} (present).":"Face neck connections could not be inspected.");
                bool hasNormal=c.Face.Normal is not null&&c.Body.Normal is not null&&c.Face.Normal!=c.Body.Normal;
                ImGui.BeginDisabled(!hasNormal);ImGui.Checkbox("Skin colour influence",ref matchSkin);
                if(ImGui.Checkbox("Soften normal detail on both sides",ref softNormal)&&softNormal)matchSurface=false;ImGui.EndDisabled();
                bool hasSurface=hasNormal&&SeamSurface.Available(c.Ring);
                ImGui.BeginDisabled(!hasSurface);
                if(ImGui.Checkbox("Match normal-map shading",ref matchSurface)&&matchSurface)softNormal=false;
                if(ImGui.Button("Preview shading match"))Render(true,null,PoreMode.SurfaceOnly);
                ImGui.EndDisabled();
                if(hasSurface)ImGui.TextDisabled($"Mesh neck normals differ by up to {SeamSurface.MeshAngle(c.Ring):F1}° (bind pose).");
                else ImGui.TextDisabled("Shading matching requires compatible tangent frames.");
                bool hasMask=c.Face.Mask is not null&&c.Body.Mask is not null&&c.Face.Mask!=c.Body.Mask;bool ordinary=c.Face.IsOrdinarySkinLighting&&c.Body.IsOrdinarySkinLighting;bool hasLight=ordinary&&c.Face.Lighting is not null&&c.Body.Lighting is not null;
                ImGui.BeginDisabled(!hasMask);ImGui.Checkbox("Specular / roughness",ref matchMask);ImGui.EndDisabled();ImGui.BeginDisabled(!hasMask||!ordinary);
                ImGui.Checkbox("Match subsurface scattering",ref matchSubsurface);
                if(ImGui.Button("Test matte neck"))Render(true,null,PoreMode.MatteOnly);
                ImGui.EndDisabled();
                ImGui.BeginDisabled(!hasLight);
                ImGui.Checkbox("Match material lighting (whole skin)",ref matchLight);
                if(ImGui.Button("Preview material lighting match"))Render(true,null,PoreMode.MaterialLightingOnly);
                ImGui.EndDisabled();
                ImGui.BeginDisabled(!hasNormal||!ordinary||!c.Body.IsStandardBody);
                if(ImGui.Button("Test body wetness / tile mask"))Render(true,null,PoreMode.BodyTileOnly);
                ImGui.EndDisabled();
                bool hasPores=c.Face.Pores is not null&&c.Body.Pores is not null&&c.Face.Material!=c.Body.Material;
                ImGui.BeginDisabled(!hasPores);
                ImGui.Checkbox("Match pore detail (material)",ref matchPores);
                ImGui.EndDisabled();
                if(hasPores&&c.Face.Pores is { } fp&&c.Body.Pores is { } bp)
                {
                    poreMultiplier=float.IsFinite(poreMultiplier.X)&&float.IsFinite(poreMultiplier.Y)?Vector2.Clamp(poreMultiplier,new(.25f),new(4f)):Vector2.One;
                    var suggestion=SeamMaterial.MatchPores(editFace?fp:bp,editFace?bp:fp,SeamModels.PoreRing(c.Ring,shaderUvPores),editFace,poreMultiplier);
                    if(ImGui.CollapsingHeader("Pore detail settings"))
                    {
                        ImGui.TextWrapped($"Face: tile {fp.Index:0}, scale {fp.Scale.X:0.##} x {fp.Scale.Y:0.##}, opacity {fp.Alpha:0.##}");
                        ImGui.TextWrapped($"Body: tile {bp.Index:0}, scale {bp.Scale.X:0.##} x {bp.Scale.Y:0.##}, opacity {bp.Alpha:0.##}");
                        ImGui.BeginDisabled(!SeamModels.HasFaceTileUv(c.Ring));ImGui.Checkbox("Use secondary face UV for pore density",ref shaderUvPores);ImGui.EndDisabled();ImGui.SliderFloat2("Density multiplier",ref poreMultiplier,.25f,4f,"%.2f",ImGuiSliderFlags.AlwaysClamp);
                        if(ImGui.Button("Reset density"))poreMultiplier=Vector2.One;
                        ImGui.TextWrapped($"Proposed scale: {suggestion.Settings.Scale.X:0.##} x {suggestion.Settings.Scale.Y:0.##}"+(suggestion.DensityMeasured?" (estimated from mesh UVs).":" (current scale; adjust manually)."));
                        ImGui.TextWrapped("Material detail changes affect the whole selected skin material.");
                    }
                    if(ImGui.Button("Preview pore match"))Render(true,null,PoreMode.MatchOnly);
                    ImGui.SameLine();
                    if(ImGui.Button("Test without pores"))Render(true,null,PoreMode.DisableBoth); if(ImGui.Button("Test selected fixes without pores"))Render(true,null,PoreMode.CombinedWithoutPores);
                }
                else ImGui.TextDisabled("Tile constants unavailable for this pair.");
                if(ImGui.CollapsingHeader("Fine tune"))
                {
                    ImGui.SliderFloat("Strength",ref strength,0,1,"%.2f");
                    ImGui.SliderFloat("Blend width",ref width,.005f,.06f,"%.3f");
                    ImGui.BeginDisabled(bilateralColor);ImGui.SliderFloat("Brightness bias",ref brightnessBias,-64,64,"%.0f");ImGui.EndDisabled();
                    ImGui.SliderFloat("Roughness bias",ref roughnessBias,-64,64,"%.0f");
                    if(ImGui.Button("Reset tuning")){strength=1;width=.025f;brightnessBias=roughnessBias=0;}
                }
                }
            }
            if(active is not null){if(ImGui.Button("Clear preview"))Run(async()=>{await framework.RunOnFrameworkThread(Clear);status="Original appearance restored.";});}
            ImGui.EndDisabled();
            ImGui.TextWrapped(status);
            ImGui.TextDisabled("Pause appearance sync before previewing.");
            ImGui.TextDisabled("Check the preview in motion; rescan after gear changes.");
            dialogs.Draw();
        }
        ImGui.End();if(!show)TryClose();
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();open=false;dialogs.Reset();
        try{Clear();}catch(Exception e){log.Warning("Seam Fix cleanup failed ({Type}); Penumbra restart clears temporary mods.",e.GetType().Name);}
    }
}
