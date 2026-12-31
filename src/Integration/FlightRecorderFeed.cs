using System;

namespace WinNotch.Integration;

// Dormant admission/publication adapter for the existing LiveData sampler.
// Only detached proof construction injects it today; no runtime caller,
// preference, timer, collector, OS hook, export, or startup activation.
internal sealed class FlightRecorderFeed : IDisposable
{
    readonly object gate=new();
    readonly Func<long> monotonicMs;
    readonly FlightRecorderTimeline timeline=new();
    FlightRecorderTimeline.Generation? generation;
    bool privacyBlocked=true,attached,disposed;
    internal FlightRecorderFeed(Func<long> monotonicMs)=>this.monotonicMs=monotonicMs??throw new ArgumentNullException(nameof(monotonicMs));
    // One existing sampler owns this feed; no second sampler may attach.
    internal bool Attach()
    {lock(gate){if(disposed||attached)return false;attached=true;return true;}}
    internal void SetPrivacyBlocked(bool blocked)
    {
        lock(gate)
        {
            if(disposed)return;
            privacyBlocked=blocked;
            if(blocked)ClearLocked();
            // Unlock merely allows a future explicit arm. Never resumes data
            // collection, and the previous generation remains invalid.
        }
    }
    bool TryNow(out long now)
    {
        try{now=monotonicMs();if(now>=0)return true;}
        catch(Exception){/* fail closed; never interfere with ordinary feed */}
        now=0;ClearLocked();return false;
    }
    internal bool Arm()
    {
        lock(gate)
        {
            if(disposed||!attached||privacyBlocked||generation!=null||!TryNow(out long now))return false;
            generation=timeline.Arm(now);return generation!=null;
        }
    }
    // Capture only when the shared sampler actually admits its one request.
    // The generation is captured before Task.Run, never on result arrival.
    internal FlightRecorderTimeline.Generation? CaptureAdmission()
    {lock(gate){return !disposed&&attached&&!privacyBlocked?generation:null;}}
    internal bool Publish(FlightRecorderTimeline.Generation? exact,PerformanceSample.Values values)
    {
        lock(gate)
        {
            if(disposed||privacyBlocked||exact==null||!ReferenceEquals(generation,exact)||!TryNow(out long now))return false;
            return timeline.Record(exact,now,new(values.Cpu,values.Gpu,values.Ram));
        }
    }
    internal bool MarkIncident()
    {lock(gate){return !disposed&&!privacyBlocked&&generation!=null&&TryNow(out long now)&&timeline.MarkIncident(generation,now);}}
    internal bool Freeze()
    {
        lock(gate)
        {
            if(disposed||privacyBlocked||generation==null||!TryNow(out long now)||!timeline.Freeze(generation,now))return false;
            generation=null;return true;
        }
    }
    internal FlightRecorderTimeline.Snapshot Inspect()
    {
        lock(gate)
        {
            // No clock read in the disabled/frozen path. Any consumer must
            // discard previous independently-owned snapshot on privacy clear.
            if(timeline.State!=FlightRecorderTimeline.Mode.Armed)return timeline.Inspect(0);
            return TryNow(out long now)?timeline.Inspect(now):timeline.Inspect(0);
        }
    }
    internal void Clear(){lock(gate)ClearLocked();}
    void ClearLocked(){generation=null;timeline.Clear();}
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;privacyBlocked=true;generation=null;timeline.Dispose();}}
}
