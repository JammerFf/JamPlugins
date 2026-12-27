using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace JTweaks.Hair;

/// <summary>Optional experimental compatibility output through the existing SimpleHeels tag API.
/// No calls to LivePose.SetPose and no direct network traffic.</summary>
internal sealed class HairBoneBroadcastTransport : IDisposable
{
    const string Tag="LivePose_v2";
    readonly IFramework framework;
    readonly ICallGateSubscriber<(int,int)> livePoseApi;
    readonly ICallGateSubscriber<ushort,string> getPose;
    readonly ICallGateSubscriber<int,string,string?> getTag;
    readonly ICallGateSubscriber<int,string,string,object?> setTag;
    readonly ICallGateSubscriber<int,string,object?> removeTag;
    readonly HairBoneBroadcastPublisher publisher;
    public string Status=>publisher.Status;
    public bool OwnsTag=>publisher.OwnsTag;
    bool disposed;

    public HairBoneBroadcastTransport(IDalamudPluginInterface pi,IFramework framework)
    {
        this.framework=framework;
        livePoseApi=pi.GetIpcSubscriber<(int,int)>("LivePose.ApiVersion");
        getPose=pi.GetIpcSubscriber<ushort,string>("LivePose.GetPose");
        getTag=pi.GetIpcSubscriber<int,string,string?>("SimpleHeels.GetTag");
        setTag=pi.GetIpcSubscriber<int,string,string,object?>("SimpleHeels.SetTag");
        removeTag=pi.GetIpcSubscriber<int,string,object?>("SimpleHeels.RemoveTag");
        publisher=new(ReadPose,()=>getTag.InvokeFunc(0,Tag),value=>setTag.InvokeAction(0,Tag,value),()=>removeTag.InvokeAction(0,Tag),()=>Environment.TickCount64);
    }
    string? ReadPose(){try{return livePoseApi.InvokeFunc()==(1,0)?getPose.InvokeFunc(0):null;}catch{return null;}}
    public void Tick(HairBoneSyncFrame? frame,float idleDeadband,bool hybrid=false)
    {
        if(disposed||!framework.IsInFrameworkUpdateThread)return;
        publisher.Tick(frame,idleDeadband,hybrid);
    }
    public bool Clear()=>!publisher.OwnsTag||framework.IsInFrameworkUpdateThread&&publisher.Clear();
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        if(!publisher.OwnsTag)return;
        if(framework.IsInFrameworkUpdateThread)publisher.Clear();
        else try{_=framework.RunOnFrameworkThread(()=>publisher.Clear());}catch{}
    }
}
