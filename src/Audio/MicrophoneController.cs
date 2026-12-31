using System.Threading;

namespace WinNotch.Audio;

internal readonly record struct MicrophoneReading(string EndpointId,string Name,bool Muted);
internal readonly record struct MicrophoneSnapshot(long Revision,MicrophoneReading? Reading,bool Busy);
internal readonly record struct MicrophoneIntent(long Revision,MicrophoneReading Reading,bool Desired);
internal interface IMicrophoneEndpoint:IDisposable
{
    MicrophoneReading Read();
    bool IsCurrentCommunicationsDefault();
    void SetMute(bool muted);
}

// One surface at a time. Native operations are serialized on the existing audio worker.
// A pending request is revocable; an admitted setter is irrevocable, and the slot
// remains occupied until native readback/cleanup finishes. No request chooses a new endpoint.
internal sealed class MicrophoneController
{
    readonly object gate=new();
    readonly Action<Action> worker,ui;
    readonly Func<Action,IMicrophoneEndpoint?> openEndpoint;
    object? owner;
    long revision,routeEpoch,binding;
    bool blocked,physicalLocked,disposed,busy,admitted;
    MicrophoneReading? reading;
    IMicrophoneEndpoint? endpoint; // worker only
    internal event Action? Changed;
    internal MicrophoneController(Action<Action> worker,Action<Action> ui,Func<Action,IMicrophoneEndpoint?> openEndpoint)
    {this.worker=worker;this.ui=ui;this.openEndpoint=openEndpoint;}
    internal MicrophoneSnapshot Snapshot(object token)
    {
        lock(gate)return owner==token&&!blocked&&!disposed?new(revision,reading,busy):default;
    }
    void Notify()=>ui(()=>Changed?.Invoke());
    internal void Refresh(object token)
    {
        long request;
        lock(gate)
        {
            if(blocked||disposed||busy||(owner!=null&&owner!=token))return;
            owner=token;reading=null;busy=true;admitted=false;request=++revision;binding=request;++routeEpoch;
        }
        Notify();worker(()=>Read(token,request));
    }
    void ReleaseEndpoint()
    {
        var old=endpoint;endpoint=null;
        try{old?.Dispose();}catch(Exception ex){Trace.TraceWarning(ex.GetType().Name);}
    }
    bool Current(object token,long request)
    {lock(gate)return !disposed&&!blocked&&owner==token&&revision==request;}
    static bool Valid(MicrophoneReading value)=>!string.IsNullOrWhiteSpace(value.EndpointId)&&!string.IsNullOrWhiteSpace(value.Name);
    void Read(object token,long request)
    {
        MicrophoneReading? observed=null;
        try
        {
            ReleaseEndpoint();
            if(!Current(token,request))return;
            endpoint=openEndpoint(()=>InvalidateVolume(request));
            if(endpoint is {} target&&target.IsCurrentCommunicationsDefault())
            {
                var value=target.Read();
                if(Valid(value)&&target.IsCurrentCommunicationsDefault())observed=value;
            }
        }
        catch(Exception ex){Trace.TraceWarning(ex.GetType().Name);}
        finally
        {
            lock(gate)
            {
                if(!disposed&&!blocked&&owner==token&&revision==request)reading=observed;
                busy=false;admitted=false;
            }
            Notify();
        }
    }
    internal bool Submit(object token,MicrophoneIntent intent)
    {
        lock(gate)
        {
            if(disposed||blocked||owner!=token||busy||revision!=intent.Revision||
                reading!=intent.Reading||intent.Desired==intent.Reading.Muted)return false;
            busy=true;admitted=false;
        }
        Notify();worker(()=>Write(token,intent));return true;
    }
    void Write(object token,MicrophoneIntent intent)
    {
        MicrophoneReading? confirmed=null;
        long readbackRevision=0,admittedRoute=0;
        try
        {
            if(!Current(token,intent.Revision)||endpoint is not {} target||
                !target.IsCurrentCommunicationsDefault()||target.Read()!=intent.Reading||
                !target.IsCurrentCommunicationsDefault())return;
            lock(gate)
            {
                if(disposed||blocked||owner!=token||revision!=intent.Revision||
                    reading!=intent.Reading||!busy||admitted)return;
                admitted=true;admittedRoute=routeEpoch;
            }
            target.SetMute(intent.Desired);
            // The setter may cause a volume callback. Re-read the very same
            // endpoint, not a replacement. A callback during this readback
            // invalidates publication, so it remains unavailable until Refresh.
            lock(gate)
            {
                if(disposed||blocked||owner!=token||routeEpoch!=admittedRoute)return;
                readbackRevision=revision;
            }
            if(!target.IsCurrentCommunicationsDefault())return;
            var value=target.Read();
            if(value.EndpointId==intent.Reading.EndpointId&&Valid(value)&&
                value.Muted==intent.Desired&&target.IsCurrentCommunicationsDefault())confirmed=value;
        }
        catch(Exception ex){Trace.TraceWarning(ex.GetType().Name);}
        finally
        {
            lock(gate)
            {
                if(!disposed&&!blocked&&owner==token)
                {
                    reading=revision==readbackRevision&&routeEpoch==admittedRoute?confirmed:null;
                    ++revision;
                }
                busy=false;admitted=false;
            }
            Notify();
        }
    }
    // Called synchronously on the existing endpoint event thread. No UI/COM work
    // under the gate. The stale UI button cannot submit a revoked intent.
    internal void InvalidateRoute()
    {
        lock(gate){if(disposed||owner==null)return;reading=null;++revision;++routeEpoch;}
        Notify();
    }
    void InvalidateVolume(long capturedBinding)
    {
        lock(gate){if(disposed||owner==null||binding!=capturedBinding)return;reading=null;++revision;}
        Notify();
    }
    void ReleaseIfUnowned()
    {
        lock(gate)if(owner!=null)return;
        ReleaseEndpoint();
    }
    internal void Close(object token)
    {
        lock(gate){if(owner!=token)return;owner=null;reading=null;++revision;++routeEpoch;binding=0;}
        Notify();worker(ReleaseIfUnowned);
    }
    internal void SessionEvent(bool locked)
    {
        lock(gate)
        {
            if(disposed)return;
            // Unlock cannot resurrect a pre-lock surface or a queued action.
            physicalLocked=locked;blocked=true;owner=null;reading=null;++revision;++routeEpoch;binding=0;
        }
        Notify();worker(ReleaseIfUnowned);
    }
    internal void ApplySessionUnlock()
    {
        lock(gate){if(disposed||physicalLocked)return;blocked=false;}
        Notify();
    }
    internal void Dispose()
    {
        lock(gate){if(disposed)return;disposed=true;owner=null;reading=null;++revision;++routeEpoch;binding=0;}
        worker(ReleaseEndpoint);
    }
}
