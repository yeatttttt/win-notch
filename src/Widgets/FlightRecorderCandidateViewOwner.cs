#if FLIGHT_RECORDER_CANDIDATE
using System;
using System.Threading;
using System.Threading.Tasks;
using WinNotch.Integration;
using R=WinNotch.Integration.FlightRecorderTimeline;

namespace WinNotch.Widgets;

// Compile-gated actual candidate adapter. The shared feed/privacy boundary
// owns collection and OS admission. This per-page owner retains no history,
// collector, disk export, settings, timer or OS hook of its own.
internal sealed class FlightRecorderCandidateViewOwner:IFlightRecorderViewSessionOwner,IDisposable
{
    static readonly R.Snapshot Empty=new(R.Mode.Disabled,0,[],[]);
    readonly FlightRecorderFeed feed;
    readonly FlightRecorderCandidatePrivacy privacy;
    readonly object actionGate=new();
    readonly CancellationTokenSource close=new();Task? pendingArm;
    int closed;
    long lastRevision;
    internal FlightRecorderCandidateViewOwner(FlightRecorderFeed feed,FlightRecorderCandidatePrivacy privacy)
    {
        this.feed=feed;this.privacy=privacy;feed.Changed+=OnFeedChanged;
    }
    public event Action<FlightRecorderViewState>? Changed;
    public FlightRecorderViewState State
    {
        get
        {
            if(Volatile.Read(ref closed)!=0)return new(Interlocked.Read(ref lastRevision),Empty,true);
            var state=feed.ReadState();Interlocked.Exchange(ref lastRevision,state.Revision);
            if(Volatile.Read(ref closed)!=0||state.PrivacyBlocked)return new(state.Revision,Empty,true);
            return new(state.Revision,state.History,false);
        }
    }
    void OnFeedChanged()
    {
        if(Volatile.Read(ref closed)!=0)return;var state=State;
        if(Volatile.Read(ref closed)==0)Changed?.Invoke(state);
    }
    public Task RequestAsync(long expectedRevision,FlightRecorderViewAction action)
    {
        var command=action switch
        {
            FlightRecorderViewAction.Arm=>FlightRecorderFeed.Command.Arm,
            FlightRecorderViewAction.Freeze=>FlightRecorderFeed.Command.Freeze,
            FlightRecorderViewAction.MarkIncident=>FlightRecorderFeed.Command.MarkIncident,
            FlightRecorderViewAction.Clear=>FlightRecorderFeed.Command.Clear,
            _=>throw new InvalidOperationException("Unknown recorder action")
        };
        // Privacy performs current-state and exact-revision admission under
        // its authoritative boundary; never call raw feed.Arm from this view.
        lock(actionGate)
        {
            if(Volatile.Read(ref closed)!=0)throw new InvalidOperationException("Retired recorder view");
            if(pendingArm is {IsCompleted:false})throw new InvalidOperationException("Recorder arm still pending");
            var token=close.Token;
            if(command==FlightRecorderFeed.Command.Arm)
            {
                // The authoritative local session query can be slow. Never
                // run it on WPF; retired routes cancel its final admission.
                return pendingArm=Task.Run(()=>
                {
                    if(!privacy.TryAction(expectedRevision,command,token))throw new InvalidOperationException("Recorder action not admitted");
                });
            }
            if(!privacy.TryAction(expectedRevision,command,token))throw new InvalidOperationException("Recorder action not admitted");
            return Task.CompletedTask;
        }
    }
    public void CloseView()=>Dispose();
    public void Dispose()
    {
        lock(actionGate)
        {
            if(Interlocked.Exchange(ref closed,1)!=0)return;
            feed.Changed-=OnFeedChanged;Changed=null;
            // Cancel admission without waiting on the UI. Dispose cancellation
            // resources only after an in-flight authoritative query drains.
            _=Task.WhenAll(pendingArm??Task.CompletedTask,close.CancelAsync()).ContinueWith(t=>{_=t.Exception;close.Dispose();},TaskScheduler.Default);
        }
    }
}
#endif
