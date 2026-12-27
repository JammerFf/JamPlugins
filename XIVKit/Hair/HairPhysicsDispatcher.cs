using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using System.Threading;

namespace JTweaks.Hair;

/// <summary>One framework-thread post-physics registration for all verified hair sessions.
/// A detached lease removes only its own callback. No hook is retired by a detour.
/// Callback arrays are immutable snapshots, so an in-flight dispatch cannot observe a
/// partially changed list. Stopped callbacks still refuse writes inside their session.</summary>
internal sealed class HairPhysicsDispatcher : IDisposable
{
    internal const int MaxRemoteSessions=4;
    // Same post-physics stage documented by LivePose (see third-party notices).
    const string PostPhysicsSignature="48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 56 48 83 EC ?? 48 8B 59 ?? 45 33 E4";
    delegate nint PostPhysicsDelegate(nint arg);
    readonly IFramework framework;
    readonly IPluginLog log;
    readonly ISigScanner scanner;
    readonly IGameInteropProvider interop;
    readonly object gate=new();
    Lease[] leases=[];
    PhysicsHook? native;
    bool disposed,retirementFailed;

    public HairPhysicsDispatcher(IFramework framework,IPluginLog log,ISigScanner scanner,IGameInteropProvider interop)
    {
        this.framework=framework;this.log=log;this.scanner=scanner;this.interop=interop;
        framework.Update+=OnUpdate;
    }

    /// <summary>Called on framework after a session has validated its actor and resources.
    /// The caller can detach the lease without affecting other registered actors.</summary>
    public IDisposable Register(ushort playerIndex,bool remote,Action after)
    {
        if(!framework.IsInFrameworkUpdateThread)throw new InvalidOperationException("Register hair physics on the framework thread.");
        lock(gate)
        {
            if(disposed)throw new ObjectDisposedException(nameof(HairPhysicsDispatcher));
            if(retirementFailed)throw new InvalidOperationException("A previous hair physics hook could not retire. Reload XIVKit.");
            var current=Volatile.Read(ref leases);
            if(current.Any(x=>x.PlayerIndex==playerIndex)||(!remote&&current.Any(x=>!x.Remote)))
                throw new InvalidOperationException("Another hair correction already owns this player slot.");
            if(remote&&(playerIndex is <2 or >199||current.Count(x=>x.Remote)>=MaxRemoteSessions))
                throw new InvalidOperationException("Synchronized hair correction session limit reached.");
            if(native is { Enabled:false })
            {
                TryRetire();
                if(native is not null)throw new InvalidOperationException("A previous hair physics hook is still retiring.");
            }
            if(native is null)
            {
                if(!scanner.TryScanText(PostPhysicsSignature,out var address)||address==0)
                    throw new InvalidOperationException("Post-physics stage is not supported on this game build. Try framework mode instead.");
                try
                {
                    native=new PhysicsHook(interop,address,Dispatch);
                    native.Enable();
                }
                catch(Exception e)
                {
                    TryRetire();
                    log.Warning("Post-physics hook creation failed ({Type}).",e.GetType().Name);
                    throw new InvalidOperationException("Post-physics hook could not be created. Disable competing posing plugins or use framework mode.");
                }
            }
            var lease=new Lease(this,playerIndex,remote,after);
            Volatile.Write(ref leases,[..current,lease]);
            return lease;
        }
    }

    sealed class Lease(HairPhysicsDispatcher dispatcher,ushort index,bool remote,Action callback) : IDisposable
    {
        public readonly ushort PlayerIndex=index;
        public readonly bool Remote=remote;
        public readonly Action Callback=callback;
        int detached;
        public bool Active=>Volatile.Read(ref detached)==0;
        public void Cancel()=>Interlocked.Exchange(ref detached,1);
        public void Dispose()
        {
            if(Interlocked.Exchange(ref detached,1)==0)dispatcher.Detach(this);
        }
    }

    void Detach(Lease lease)
    {
        lock(gate)Volatile.Write(ref leases,Volatile.Read(ref leases).Where(x=>!ReferenceEquals(x,lease)).ToArray());
        // Retire only on the next framework update; this method never disposes a native hook.
    }

    void Dispatch()
    {
        foreach(var lease in Volatile.Read(ref leases))
        {
            if(!lease.Active)continue;
            try{lease.Callback();}
            catch(Exception e){log.Warning("Hair physics callback failed ({Type}).",e.GetType().Name);}
        }
    }

    // The bridge owns its immutable original function. Disable before checking whether
    // callbacks have drained; do not dispose a hook while a dispatched call still owns it.
    sealed class PhysicsHook : IDisposable
    {
        readonly Hook<PostPhysicsDelegate> hook;
        readonly Action after;
        int inFlight;
        public bool Enabled{get;private set;}
        public bool Idle=>Volatile.Read(ref inFlight)==0;
        public PhysicsHook(IGameInteropProvider interop,nint address,Action after)
        {
            this.after=after;
            hook=interop.HookFromAddress<PostPhysicsDelegate>(address,Detour);
        }
        public void Enable(){Enabled=true;hook.Enable();}
        public void Disable(){hook.Disable();Enabled=false;}
        nint Detour(nint arg)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                nint result=hook.Original(arg); // Exactly once; preserve input and output.
                after();
                return result;
            }
            finally{Interlocked.Decrement(ref inFlight);}
        }
        public void Dispose()=>hook.Dispose();
    }

    void OnUpdate(IFramework _)
    {
        lock(gate)
        {
            if(!disposed&&!retirementFailed&&Volatile.Read(ref leases).Length==0)
                TryRetire();
        }
    }

    // All callers hold gate, and none are invoked by the detour. The field stays valid until
    // disposal completes. A failure is fatal to future registrations rather than risking two hooks.
    void TryRetire()
    {
        if(native is not { } hook)return;
        try
        {
            if(hook.Enabled)hook.Disable();
            if(!hook.Idle)return;
            hook.Dispose();native=null;
        }
        catch(Exception e)
        {
            retirementFailed=true;
            log.Warning("Hair physics hook cleanup failed ({Type}); reload XIVKit before restarting.",e.GetType().Name);
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;
            framework.Update-=OnUpdate;
            foreach(var lease in Volatile.Read(ref leases))lease.Cancel();
            Volatile.Write(ref leases,[]);
            // The plugin unload is not a detour callback. Disable first, then drain any native
            // invocation (including its original call) before disposing. Never wait on session locks.
            try
            {
                if(native is { } hook)
                {
                    if(hook.Enabled)hook.Disable();
                    if(SpinWait.SpinUntil(()=>hook.Idle,250)){hook.Dispose();native=null;}
                    else log.Warning("Hair physics hook is disabled but an original invocation is still in flight; restart the game before reloading XIVKit.");
                }
            }
            catch(Exception e){log.Warning("Hair physics hook disposal failed ({Type}).",e.GetType().Name);}
        }
    }
}
