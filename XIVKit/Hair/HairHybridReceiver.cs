using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace JTweaks.Hair;

// Optional pre-application integration with the matching LivePose patch. The
// installed standard LivePose simply never calls these providers.
internal sealed class HairHybridReceiver : IDisposable
{
    readonly IFramework framework;
    readonly ICallGateSubscriber<int> version;
    readonly ICallGateSubscriber<ushort,object?> refresh;
    readonly ICallGateProvider<ushort,string,string?> filter;
    readonly ICallGateProvider<ushort,bool,object?> applied;
    bool disposed;
    internal HairHybridReceiver(IDalamudPluginInterface pi,IFramework framework,Func<ushort,string,string?> receive,Action<ushort,bool> notify)
    {
        this.framework=framework;
        version=pi.GetIpcSubscriber<int>("LivePose.XIVKitHairFilterVersion");
        refresh=pi.GetIpcSubscriber<ushort,object?>("LivePose.XIVKitHairRefresh");
        filter=pi.GetIpcProvider<ushort,string,string?>("XIVKit.Hair.FilterIncomingPose.v1");
        applied=pi.GetIpcProvider<ushort,bool,object?>("XIVKit.Hair.FilterApplied.v1");
        filter.RegisterFunc((i,raw)=>!disposed&&framework.IsInFrameworkUpdateThread?receive(i,raw):null);
        applied.RegisterAction((i,active)=>{if(!disposed&&framework.IsInFrameworkUpdateThread)notify(i,active);});
    }
    internal bool Available {get{try{return !disposed&&framework.IsInFrameworkUpdateThread&&version.InvokeFunc()==1;}catch{return false;}}}
    internal bool Refresh(ushort index)
    {
        if(index is <2 or >199||!Available)return false;
        try{refresh.InvokeAction(index);return true;}catch{return false;}
    }
    public void Dispose(){if(disposed)return;disposed=true;filter.UnregisterFunc();applied.UnregisterAction();}
}
