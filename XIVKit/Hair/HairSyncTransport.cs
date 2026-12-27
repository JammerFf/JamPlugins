using System.Text.Json;
#if !HAIR_SYNC_PAYLOAD_ONLY
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
#endif

namespace JTweaks.Hair;

/// <summary>Versioned, immutable recipe, not a streamed pose. Only automatic Hair A + red-axis mode.
/// No native pointers, actor identifiers, filesystem paths, resources, or unrelated pose data.</summary>
internal sealed record HairSyncPayload
{
    internal const int Version=1;
    internal const int MaxLength=512;
    internal string ModelHash { get; }
    internal string HairHash { get; }
    internal HairPoseSolver.Settings Settings { get; }
    internal HairPoseSolver.HairALiftSettings Lift { get; }

    private HairSyncPayload(string modelHash,string hairHash,HairPoseSolver.Settings settings,HairPoseSolver.HairALiftSettings lift)
        {ModelHash=modelHash;HairHash=hairHash;Settings=settings;Lift=lift;}

    private static bool HashOk(string? s)=>s is {Length:64}&&s.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    private static bool Range(float value,float min,float max)=>float.IsFinite(value)&&value>=min&&value<=max;

    internal static bool TryCreate(string? modelHash,string? hairHash,HairPoseSolver.Settings? settings,
        HairPoseSolver.HairALiftSettings? lift,out HairSyncPayload? payload)
    {
        payload=null;
        if(!HashOk(modelHash)||!HashOk(hairHash)||settings is null||lift is null||
            !lift.Auto||!lift.BodyRelative||!lift.Combine||!lift.RedOnly||
            !Range(settings.Clearance,.035f,.20f)||!Range(settings.ExtraUpperClearance,0,.20f)||
            !Range(settings.SmoothingSeconds,0,.50f)||!Range(settings.IdleDeadband,0,.025f)||
            !Range(lift.Amount,0,.45f)||!Range(lift.ChainStrength,.1f,1f)||!Range(lift.ChainRotation,0,100f))return false;
        // Legacy full-chain controls are irrelevant in this mode and intentionally not transmitted.
        var safeSettings=new HairPoseSolver.Settings(Clearance:settings.Clearance,ExtraUpperClearance:settings.ExtraUpperClearance,
            SmoothingSeconds:settings.SmoothingSeconds,IdleDeadband:settings.IdleDeadband);
        var safeLift=new HairPoseSolver.HairALiftSettings(Amount:lift.Amount,Auto:true,BodyRelative:true,Combine:true,
            ChainStrength:lift.ChainStrength,ChainRotation:lift.ChainRotation,RedOnly:true,
            ReverseRed:lift.ReverseRed,SuppressProne:lift.SuppressProne);
        payload=new(modelHash!,hairHash!,safeSettings,safeLift);return true;
    }

    internal string Encode()
        =>JsonSerializer.Serialize(new {v=Version,m=ModelHash,h=HairHash,c=Settings.Clearance,u=Settings.ExtraUpperClearance,
            s=Settings.SmoothingSeconds,d=Settings.IdleDeadband,a=Lift.Amount,q=Lift.ChainStrength,
            r=Lift.ChainRotation,x=Lift.ReverseRed,p=Lift.SuppressProne});

    internal static bool TryDecode(string? value,out HairSyncPayload? payload)
    {
        payload=null;
        if(string.IsNullOrEmpty(value)||value.Length>MaxLength)return false;
        try{
            using var doc=JsonDocument.Parse(value,new JsonDocumentOptions{MaxDepth=2});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return false;
            // Do not accept duplicate or unknown fields, missing values or ambiguous schema.
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var field in root.EnumerateObject()){
                if(field.Name is not ("v" or "m" or "h" or "c" or "u" or "s" or "d" or "a" or "q" or "r" or "x" or "p")
                    ||!seen.Add(field.Name))return false;
            }
            if(seen.Count!=12||!root.GetProperty("v").TryGetInt32(out int ver)||ver!=Version)return false;
            string? model=root.GetProperty("m").GetString(),hair=root.GetProperty("h").GetString();
            var settings=new HairPoseSolver.Settings(Clearance:root.GetProperty("c").GetSingle(),
                ExtraUpperClearance:root.GetProperty("u").GetSingle(),SmoothingSeconds:root.GetProperty("s").GetSingle(),
                IdleDeadband:root.GetProperty("d").GetSingle());
            var lift=new HairPoseSolver.HairALiftSettings(Amount:root.GetProperty("a").GetSingle(),Auto:true,BodyRelative:true,
                Combine:true,ChainStrength:root.GetProperty("q").GetSingle(),ChainRotation:root.GetProperty("r").GetSingle(),
                RedOnly:true,ReverseRed:root.GetProperty("x").GetBoolean(),SuppressProne:root.GetProperty("p").GetBoolean());
            return TryCreate(model,hair,settings,lift,out payload);
        }catch(Exception e)when(e is JsonException or InvalidOperationException or FormatException or OverflowException){
            return false;
        }
    }
}

internal enum HairSyncOutput { None, Recipe, Compatibility }

/// <summary>Choose one output for the whole visible sync audience. Heels has a single
/// outgoing pose tag, so never send both representations to a mixed audience.
/// Stabilize opt-in capability changes and leave a brief clear period between modes.</summary>
internal sealed class HairSyncModeGate
{
    HairSyncOutput selected;
    long? readySince;
    long outputAt;
    internal HairSyncOutput Select(bool broadcast,bool preferSmooth,bool allReady,bool recipeAvailable,long now)
    {
        bool eligible=broadcast&&preferSmooth&&recipeAvailable&&allReady;
        if(eligible)readySince??=now;else readySince=null;
        bool smooth=!broadcast||(eligible&&(selected==HairSyncOutput.Recipe||now-readySince!.Value>=1500));
        HairSyncOutput desired=smooth?HairSyncOutput.Recipe:HairSyncOutput.Compatibility;
        if(selected!=desired){
            outputAt=selected==HairSyncOutput.None?now:now+1000;
            selected=desired;
        }
        return now>=outputAt?selected:HairSyncOutput.None;
    }
    internal void Reset(){selected=HairSyncOutput.None;readySince=null;outputAt=0;}
}

#if !HAIR_SYNC_PAYLOAD_ONLY
/// <summary>Optional local-only IPC with SimpleHeels (API 2.4+) and PlayerSync.
/// All IPC calls happen on the framework thread. Incoming callbacks only enqueue indices;
/// the receiver must separately verify PlayerSync-managed addresses and actor/resource identity.
/// The transport never makes a native write or a network request.</summary>
internal sealed class HairSyncTransport : IDisposable
{
    internal const string TagName="XIVKit.HairCorrection.v1";
    internal const string HybridTag="XIVKit.HairCorrection.Hybrid.v1";
    internal const string ReceiverTag="XIVKit.HairCorrection.Receiver.v1";
    internal const string ReceiverReady="1";
    private const int RemoteMin=2,RemoteMax=199,QueueLimit=64,ReadBudget=32;
    private const long DebounceMs=750,ProbeMs=2000;
    private readonly string tagName;
    private readonly IFramework framework;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly Func<long> clock;
    private readonly ICallGateSubscriber<(int,int)> api;
    private readonly ICallGateSubscriber<int,string,string,object?> setTag;
    private readonly ICallGateSubscriber<int,string,string?> getTag;
    private readonly ICallGateSubscriber<int,string,object?> removeTag;
    private readonly ICallGateSubscriber<int,string,string?,object?> tagChanged;
    private readonly ICallGateSubscriber<List<nint>> managedAddresses;
    private readonly object inboxLock=new();
    private readonly HashSet<ushort> changed=new();
    private volatile bool available,disposed;
    private bool subscribed,localKnown,heelsAvailable;
    private long nextProbe,nextLocalRead,nextPublish,readBudgetStart;
    private int reads;
    private string? pending,lastSent;
    private long nextReceiverRead;
    private bool receiverWanted,receiverOwned;

    internal HairSyncTransport(IDalamudPluginInterface pluginInterface,IFramework framework,Func<long>? clock=null,string? recipeTag=null)
    {
        this.tagName=recipeTag??TagName;this.framework=framework;this.pluginInterface=pluginInterface;this.clock=clock??(()=>Environment.TickCount64);
        api=pluginInterface.GetIpcSubscriber<(int,int)>("SimpleHeels.ApiVersion");
        setTag=pluginInterface.GetIpcSubscriber<int,string,string,object?>("SimpleHeels.SetTag");
        getTag=pluginInterface.GetIpcSubscriber<int,string,string?>("SimpleHeels.GetTag");
        removeTag=pluginInterface.GetIpcSubscriber<int,string,object?>("SimpleHeels.RemoveTag");
        tagChanged=pluginInterface.GetIpcSubscriber<int,string,string?,object?>("SimpleHeels.TagChanged");
        managedAddresses=pluginInterface.GetIpcSubscriber<List<nint>>("PlayerSync.GetHandledAddresses");
    }

    private long Now=>clock();
    internal bool Available=>!disposed&&(framework.IsInFrameworkUpdateThread?Probe():available);
    private bool Probe()
    {
        if(disposed||!framework.IsInFrameworkUpdateThread)return false;
        long now=Now;
        if(now<nextProbe)return available;
        nextProbe=now+ProbeMs;
        bool before=heelsAvailable;
        try{
            var version=api.InvokeFunc();
            heelsAvailable=version.Item1==2&&version.Item2>=4;
            if(heelsAvailable&&!subscribed){tagChanged.Subscribe(OnTagChanged);subscribed=true;}
        }catch{heelsAvailable=false;}
        if(!heelsAvailable||!before){localKnown=false;lastSent=null;nextLocalRead=0;nextReceiverRead=0;receiverOwned=false;}
        available=false;
        if(heelsAvailable)try{
            // The currently verified PlayerSync build uses the historical MareSempiterne
            // internal name. Require its installed plugin AND working IPC before publishing.
            if(PlayerSyncLoaded())
                available=managedAddresses.InvokeFunc() is not null;
        }catch{}
        return available;
    }

    private bool PlayerSyncLoaded()=>pluginInterface.InstalledPlugins.Any(p=>p.IsLoaded&&(p.InternalName is "MareSempiterne" or "PlayerSync"));
    private void OnTagChanged(int index,string tag,string? value)
    {
        if(disposed||index<RemoteMin||index>RemoteMax||!string.Equals(tag,tagName,StringComparison.Ordinal))return;
        // Never trust the supplied value or retain arbitrary payloads. Queue even removal/invalid
        // notifications; the framework consumer re-reads current data through the verified provider.
        lock(inboxLock){if(!disposed&&changed.Count<QueueLimit)changed.Add((ushort)index);}
    }

    internal ushort[] DrainChanged()
    {
        if(!framework.IsInFrameworkUpdateThread||disposed)return [];
        lock(inboxLock){var items=changed.ToArray();changed.Clear();return items;}
    }

    internal List<nint> ManagedAddresses()
    {
        if(!framework.IsInFrameworkUpdateThread||!Available)return [];
        try{
            var addresses=managedAddresses.InvokeFunc();
            if(addresses is null||addresses.Count>512)return [];
            return addresses.Where(a=>a!=0).Distinct().Take(200).ToList();
        }catch{return [];}
    }

    // True means the IPC read completed; null means absent or invalid. False means temporarily
    // unavailable (or budget exhausted) and is not proof that the remote tag was removed.
    internal bool TryRead(ushort index,out HairSyncPayload? payload)
    {
        payload=null;
        if(index<RemoteMin||index>RemoteMax||!framework.IsInFrameworkUpdateThread||!Available)return false;
        long now=Now;
        if(now-readBudgetStart>=1000){readBudgetStart=now;reads=0;}
        if(reads>=ReadBudget)return false;
        ++reads;
        try{
            string? raw=getTag.InvokeFunc(index,tagName);
            HairSyncPayload.TryDecode(raw,out payload);
            return true;
        }catch{return false;}
    }

    // Tiny, versioned capability flag. No identity, settings, or continuous updates.
    // Always verify the current actor through the caller's managed-address guard.
    internal bool TryReceiver(ushort index)
    {
        if(index<RemoteMin||index>RemoteMax||!framework.IsInFrameworkUpdateThread||!Available)return false;
        try{return string.Equals(getTag.InvokeFunc(index,ReceiverTag),ReceiverReady,StringComparison.Ordinal);}catch{return false;}
    }
    internal void TickReceiver(bool want)
    {
        if(disposed||!framework.IsInFrameworkUpdateThread)return;
        long now=Now;want=want&&Available;
        if(receiverWanted!=want){receiverWanted=want;nextReceiverRead=0;}
        if(now<nextReceiverRead)return;
        nextReceiverRead=now+ProbeMs;
        _=Probe();if(!heelsAvailable)return;
        try{
            string? existing=getTag.InvokeFunc(0,ReceiverTag);
            if(want){
                if(existing!=ReceiverReady)setTag.InvokeAction(0,ReceiverTag,ReceiverReady);
                receiverOwned=true;
            }else{
                if(existing==ReceiverReady)removeTag.InvokeAction(0,ReceiverTag);
                receiverOwned=false;
            }
        }catch{}
    }

    // Supply null when live correction is inactive or sharing is opted out.
    // Send only stable changed settings; an occasional read repairs plugin reload/lost tags
    // without rebroadcasting an unchanged recipe. Never use SetTag for a remote object.
    internal void Tick(HairSyncPayload? wanted)
    {
        if(disposed||!framework.IsInFrameworkUpdateThread)return;
        long now=Now;
        if(wanted is null){Clear();return;}
        string encoded=wanted.Encode();
        if(encoded.Length>HairSyncPayload.MaxLength){Clear();return;}
        if(!string.Equals(pending,encoded,StringComparison.Ordinal)){
            pending=encoded;nextPublish=now+DebounceMs;
        }
        if(!Available){Clear();return;}
        try{
            if(!localKnown&&now<nextLocalRead)return;
            if(!localKnown||now>=nextLocalRead){
                string? raw=getTag.InvokeFunc(0,tagName);lastSent=raw is {Length:>HairSyncPayload.MaxLength}?string.Empty:raw;
                localKnown=true;nextLocalRead=now+ProbeMs;
            }
            if(now<nextPublish||string.Equals(lastSent,encoded,StringComparison.Ordinal))return;
            if(!PlayerSyncLoaded()){available=false;Clear();return;}
            nextPublish=now+DebounceMs;
            setTag.InvokeAction(0,tagName,encoded);
            lastSent=encoded;localKnown=true;nextLocalRead=now+ProbeMs;
        }catch{
            localKnown=false;nextPublish=now+ProbeMs;nextLocalRead=now+ProbeMs;
        }
    }

    // Compatibility mode must not publish the same correction as both a recipe and a pose.
    internal bool LocalTagAbsent()
    {
        if(disposed||!framework.IsInFrameworkUpdateThread||!Available)return false;
        try{return getTag.InvokeFunc(0,tagName) is null;}catch{return false;}
    }
    internal void Clear()=>ClearCore(false);
    private void ClearCore(bool force)
    {
        if(disposed||!framework.IsInFrameworkUpdateThread)return;
        pending=null;nextPublish=0;
        _=Probe(); // removal still works if PlayerSync disconnected while Heels remains loaded.
        if(!heelsAvailable)return;
        long now=Now;
        try{
            if(!force&&!localKnown&&now<nextLocalRead)return;
            if(!force&&localKnown&&lastSent is null&&now<nextLocalRead)return;
            string? raw=lastSent;
            if(force||!localKnown||now>=nextLocalRead)raw=getTag.InvokeFunc(0,tagName);
            if(raw is not null)removeTag.InvokeAction(0,tagName);
            lastSent=null;localKnown=true;nextLocalRead=now+ProbeMs;
        }catch{localKnown=false;nextLocalRead=now+ProbeMs;}
    }

    public void Dispose()
    {
        if(disposed)return;
        // Usual lifecycle stops on the framework thread. If disposal was made off-thread,
        // queue a guarded cleanup for our last published value, not any replacement tag.
        if(framework.IsInFrameworkUpdateThread){ClearCore(true);nextReceiverRead=0;TickReceiver(false);}
        else if(lastSent is not null||receiverOwned){
            string? own=lastSent;bool receiver=receiverOwned;
            try{
                _=framework.RunOnFrameworkThread(()=>{
                    try{if(own is not null&&string.Equals(getTag.InvokeFunc(0,tagName),own,StringComparison.Ordinal))removeTag.InvokeAction(0,tagName);}
                    catch{}
                    try{if(receiver&&getTag.InvokeFunc(0,ReceiverTag)==ReceiverReady)removeTag.InvokeAction(0,ReceiverTag);}
                    catch{}
                });
            }catch{}
        }
        disposed=true;
        if(subscribed)try{tagChanged.Unsubscribe(OnTagChanged);}catch{}
        lock(inboxLock)changed.Clear();
    }
}
#endif
