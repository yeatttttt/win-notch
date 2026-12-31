using System;

namespace WinNotch.Integration;

// Admission/publication adapter for the existing LiveData sampler. Ordinary
// production has no owner; detached proof and explicit candidate build can
// attach exactly one. No timer, collector, persistence or startup arm.
internal sealed class FlightRecorderFeed : IDisposable
{
    internal enum Command { Arm,Freeze,MarkIncident,Clear }
    internal sealed record ViewState(long Revision,FlightRecorderTimeline.Snapshot History,bool PrivacyBlocked);
    readonly object gate=new();
    readonly Func<long> monotonicMs;
    readonly FlightRecorderTimeline timeline=new();
    FlightRecorderTimeline.Generation? generation;
    bool privacyBlocked=true,attached,disposed;
    long revision;
    internal event Action? Changed;
    internal FlightRecorderFeed(Func<long> monotonicMs)=>this.monotonicMs=monotonicMs??throw new ArgumentNullException(nameof(monotonicMs));
    internal bool Attach()
    {lock(gate){if(disposed||attached)return false;attached=true;return true;}}
    void Notify(){try{Changed?.Invoke();}catch(Exception){/* observer must not break shared sampling */}}
    internal void SetPrivacyBlocked(bool blocked)
    {
        lock(gate)
        {
            if(disposed||privacyBlocked==blocked&&!blocked)return;
            privacyBlocked=blocked;if(blocked)ClearLocked();revision++;
            // Unlock merely allows a future explicit arm, no resume.
        }
        Notify();
    }
    bool TryNow(out long now)
    {
        try{now=monotonicMs();if(now>=0)return true;}
        catch(Exception){/* fail closed; never interfere with ordinary feed */}
        now=0;ClearLocked();revision++;return false;
    }
    internal bool Arm()=>Try(null,Command.Arm);
    internal bool Freeze()=>Try(null,Command.Freeze);
    internal bool MarkIncident()=>Try(null,Command.MarkIncident);
    internal bool TryAction(long expectedRevision,Command command)=>Try(expectedRevision,command);
    bool Try(long? expected,Command command)
    {
        bool result=false,changed;
        lock(gate)
        {
            if(disposed||!attached||privacyBlocked||expected.HasValue&&expected.Value!=revision)return false;
            long before=revision;
            switch(command)
            {
                case Command.Arm when generation==null:
                    if(TryNow(out long start)){generation=timeline.Arm(start);result=generation!=null;}break;
                case Command.Freeze when generation!=null:
                    if(TryNow(out long stop)&&timeline.Freeze(generation,stop)){generation=null;result=true;}break;
                case Command.MarkIncident when generation!=null:
                    if(TryNow(out long mark))result=timeline.MarkIncident(generation,mark);break;
                case Command.Clear when timeline.State!=FlightRecorderTimeline.Mode.Disabled:
                    ClearLocked();result=true;break;
            }
            if(result)revision++;changed=revision!=before;
        }
        if(changed)Notify();return result;
    }
    // Capture before the existing shared Task.Run, never on result arrival.
    internal FlightRecorderTimeline.Generation? CaptureAdmission()
    {lock(gate){return !disposed&&attached&&!privacyBlocked?generation:null;}}
    internal bool Publish(FlightRecorderTimeline.Generation? exact,PerformanceSample.Values values)
    {
        bool result=false,changed;
        lock(gate)
        {
            if(disposed||privacyBlocked||exact==null||!ReferenceEquals(generation,exact))return false;
            long before=revision;
            if(TryNow(out long now)){result=timeline.Record(exact,now,new(values.Cpu,values.Gpu,values.Ram));if(result)revision++;}
            changed=revision!=before;
        }
        if(changed)Notify();return result;
    }
    FlightRecorderTimeline.Snapshot InspectLocked()
    {
        if(timeline.State!=FlightRecorderTimeline.Mode.Armed)return timeline.Inspect(0);
        return TryNow(out long now)?timeline.Inspect(now):timeline.Inspect(0);
    }
    internal FlightRecorderTimeline.Snapshot Inspect(){lock(gate)return InspectLocked();}
    internal ViewState ReadState()
    {
        lock(gate){var history=InspectLocked();return new(revision,history,privacyBlocked||disposed);}
    }
    internal void Clear(){lock(gate){if(disposed)return;ClearLocked();revision++;}Notify();}
    void ClearLocked(){generation=null;timeline.Clear();}
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;privacyBlocked=true;generation=null;timeline.Dispose();revision++;}Notify();}
}
