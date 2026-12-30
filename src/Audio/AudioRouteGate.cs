namespace WinNotch.Audio;

// Endpoint ID is opaque and process-local evidence, never a friendly name.
// A new generation is assigned for each default-route request/reconnect even
// when Windows returns the same ID. Never persist or expose these as labels.
internal readonly record struct AudioRouteStamp(long Generation,string EndpointId);
internal readonly record struct AudioVolumeIntent(AudioRouteStamp? Route,float Level);

// Pure gate shared by the actual serial audio worker and synthetic fixtures.
// Device notification invalidates old intents immediately, before the queued
// Connect even runs. A native setter already entered cannot be cancelled;
// it only holds the original bound endpoint, never a replacement.
internal sealed class AudioRouteGate
{
    readonly object gate=new();
    long generation;
    bool closed,boundOnce;
    AudioRouteStamp? bound;
    internal long RequestRebind()
    {
        lock(gate)
        {
            if(closed)return 0;
            bound=null;boundOnce=false;
            return ++generation;
        }
    }
    internal bool IsRequested(long request){lock(gate)return !closed&&request!=0&&generation==request;}
    internal AudioRouteStamp? Bind(long request,string endpointId)
    {
        lock(gate)
        {
            if(closed||request==0||generation!=request||boundOnce||string.IsNullOrWhiteSpace(endpointId))return null;
            boundOnce=true;
            bound=new(request,endpointId);return bound;
        }
    }
    internal void Unavailable(long request)
    {
        lock(gate)if(!closed&&request!=0&&generation==request){bound=null;boundOnce=true;}
    }
    internal bool IsUnavailable(long request){lock(gate)return !closed&&request!=0&&generation==request&&bound==null;}
    internal bool IsBound(AudioRouteStamp? route){lock(gate)return !closed&&route.HasValue&&bound==route;}
    internal bool CanWrite(AudioRouteStamp? intent,AudioRouteStamp? endpoint)=>intent.HasValue&&intent==endpoint&&IsBound(intent);
    internal bool TryLevel(AudioVolumeIntent intent,AudioRouteStamp? endpoint,out float level)
    {
        level=0;
        if(!float.IsFinite(intent.Level)||!CanWrite(intent.Route,endpoint))return false;
        level=Math.Clamp(intent.Level,0,1);return true;
    }
    internal bool Close()
    {
        lock(gate)
        {
            if(closed)return false;
            closed=true;bound=null;return true;
        }
    }
}

// Every press/drag and discrete keyboard action captures the route displayed
// at input start. Stamp each paced value at submit, NOT when it drains. A route
// change nulls the old gesture even if WPF delivers a last input after release.
internal sealed class AudioVolumeGesture
{
    internal AudioRouteStamp? Displayed {get;private set;}
    AudioRouteStamp? captured;
    internal bool Update(VolumeState state)
    {
        var next=state.Available?state.Route:null;
        if(next==Displayed)return false;
        Displayed=next;captured=null;return true;
    }
    internal void Capture(bool active)=>captured=active?Displayed:null;
    internal AudioVolumeIntent Bind(double value)=>new(captured,(float)value);
}
