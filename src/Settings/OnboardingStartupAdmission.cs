// No runtime startup or WPF dependency.
using T=WinNotch.Settings.OnboardingStateStore;

namespace WinNotch.Settings;

// Dormant orchestration only. The future app must supply its single store for
// the exact approved profile and invoke this before any ordinary preference
// read/normalization/write. This class never discovers a profile, opens a
// window, changes settings, or starts a native service.
internal sealed class OnboardingStartupAdmission
{
    readonly Func<Task<T.Result>> reserve;
    readonly Func<T.Session,T.Action,Task<T.Result>> apply;
    readonly object gate=new();
    readonly TaskCompletionSource admissionComplete=new(TaskCreationOptions.RunContinuationsAsynchronously);
    T.Session? unclaimed;
    T.Status? admissionStatus;
    bool started,ready,abandoned;
    Task<T.Result?>? abandonTask;

    internal OnboardingStartupAdmission(T store):this(store.TryBeginAutomaticAsync,store.ApplyAsync){}
    internal OnboardingStartupAdmission(Func<Task<T.Result>> reserve,Func<T.Session,T.Action,Task<T.Result>> apply)
    {this.reserve=reserve;this.apply=apply;}

    internal T.Status? AdmissionStatus
    {get{lock(gate)return admissionStatus;}}

    // Ordering is the contract: durable Pending precedes the caller's normal
    // startup callback, even when that callback immediately saves preferences.
    // The returned value is the caller's normal result, not a tour bit.
    internal async Task<V> PrepareAsync<V>(Func<Task<V>> initialize)
    {
        lock(gate)
        {
            if(started||abandoned)throw new InvalidOperationException("Startup admission has ended or already started.");
            started=true;
        }
        try
        {
            T.Result result;
            try{result=await reserve();}
            catch(Exception){result=new(T.Status.PersistenceUnavailable);}
            lock(gate)
            {
                admissionStatus=result.Status;
                if(result.Status==T.Status.Started&&result.Session is {Kind:T.SessionKind.FirstRun} session&&
                   session.CurrentStep==T.Step.Capsule&&session.Progress.Outcome==T.Outcome.Pending&&
                   session.Progress.CurrentStep==T.Step.Capsule&&result.Progress==session.Progress)
                    unclaimed=session;
            }
        }
        finally{admissionComplete.TrySetResult();}
        try
        {
            // Preserve a caller synchronization context for the normal
            // startup callback; the store itself schedules storage off-thread.
            var initialized=await initialize();
            lock(gate)ready=true;
            return initialized;
        }
        catch
        {
            // Preserve a durable Pending marker for Settings Resume; never
            // present a tour after a failed normal startup.
            await AbandonAsync().ConfigureAwait(false);
            throw;
        }
    }

    // The eventual UI derives mayPresent from its real visibility/game/
    // presentation/recording/shutdown policy. Neither this method nor Prepare
    // can open a view. Only explicit allowed capsule expansion or Help action
    // may take the single reserved session. Manual Resume outside that session
    // remains the existing store's separate BeginManualAsync contract.
    internal T.Session? TakeReserved(bool explicitEntry,bool mayPresent)
    {
        lock(gate)
        {
            if(!ready||abandoned||!explicitEntry||!mayPresent)return null;
            var result=unclaimed;unclaimed=null;return result;
        }
    }

    // Dismiss an unclaimed offer, or close before initialization completes.
    // Await only reservation completion, not the normal startup callback.
    // Once handed to a view, that view alone owns its lifetime.
    internal Task<T.Result?> AbandonAsync()
    {
        lock(gate)
        {
            abandoned=true;
            if(abandonTask!=null)return abandonTask;
            if(!started)return abandonTask=Task.FromResult<T.Result?>(null);
            return abandonTask=CloseReservationAsync();
        }
    }
    async Task<T.Result?> CloseReservationAsync()
    {
        await admissionComplete.Task.ConfigureAwait(false);
        T.Session? owned;
        lock(gate){owned=unclaimed;unclaimed=null;}
        return owned==null?null:await OnboardingViewLifetime.CloseOwnedAsync(owned,apply).ConfigureAwait(false);
    }
}

// One explicitly admitted view owns one exact session. UI consumers must also
// verify their own route/generation before delivering a queued Dispatcher
// result. PresentationValid turns false immediately on CloseAsync, even while
// a durable Next/Back/Skip/Done is still in-flight.
internal sealed class OnboardingViewLifetime
{
    readonly Func<T.Session,T.Action,Task<T.Result>> apply;
    readonly object gate=new();
    T.Session? current;
    bool dismissed;
    TaskCompletionSource? pending;
    Task<T.Result?>? closeTask;

    internal OnboardingViewLifetime(T.Session initial,Func<T.Session,T.Action,Task<T.Result>> apply)
    {current=initial;this.apply=apply;}
    internal T.Session? Current
    {get{lock(gate)return dismissed?null:current;}}
    internal bool PresentationValid
    {get{lock(gate)return !dismissed;}}

    // Null means no result may be displayed (stale, duplicate or dismissed
    // caller). A single captured action can reach the store at a time.
    internal async Task<T.Result?> SubmitAsync(T.Session expected,T.Action action)
    {
        TaskCompletionSource signal;
        lock(gate)
        {
            if(dismissed||pending!=null||current==null||current!=expected||action==T.Action.Close)
                return null;
            pending=signal=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        T.Result safe;
        try
        {
            T.Result result=await apply(expected,action).ConfigureAwait(false);
            safe=Validate(expected,action,result);
        }
        catch(Exception){safe=new(T.Status.PersistenceUnavailable,expected,expected.Progress);}
        lock(gate)
        {
            if(safe.Status==T.Status.Changed)current=safe.Session;
            else if(safe.Status is T.Status.Completed or T.Status.Skipped or T.Status.Closed)current=null;
            pending=null;
            signal.TrySetResult();
            return dismissed?null:safe;
        }
    }

    static T.Result Validate(T.Session expected,T.Action action,T.Result result)
    {
        if(result.Status==T.Status.Changed&&T.Navigate(expected.CurrentStep,action) is { } next&&
           result.Session is { } updated&&updated.Id==expected.Id&&updated.Kind==expected.Kind&&
           updated.Sequence==expected.Sequence+1&&updated.CurrentStep==next&&result.Progress==updated.Progress&&
           (expected.Kind==T.SessionKind.Replay?updated.Progress==expected.Progress:
                updated.Progress.Outcome==T.Outcome.Pending&&updated.Progress.CurrentStep==next))
            return result;
        if(action==T.Action.Done&&expected.CurrentStep==T.Step.Overlay&&result.Status==T.Status.Completed&&
           result.Session==null&&result.Progress is {Outcome:T.Outcome.Completed,CurrentStep:null})
            return result;
        if(action==T.Action.Skip&&result.Session==null&&
           (expected.Kind==T.SessionKind.Replay?result.Status==T.Status.Closed&&result.Progress==expected.Progress:
               result.Status==T.Status.Skipped&&result.Progress is {Outcome:T.Outcome.Skipped,CurrentStep:null}))
            return result;
        // Never expose or adopt a returned unrelated/newer session or progress
        // merely because the store says a request was stale/conflicting.
        var status=result.Status is T.Status.StaleSession or T.Status.Conflict or T.Status.PersistenceUnavailable
            or T.Status.InvalidAction?result.Status:T.Status.Conflict;
        return new(status,expected,expected.Progress);
    }

    internal Task<T.Result?> CloseAsync()
    {
        lock(gate)
        {
            dismissed=true;
            return closeTask??=CloseAfterPendingAsync(pending?.Task??Task.CompletedTask);
        }
    }
    async Task<T.Result?> CloseAfterPendingAsync(Task outstanding)
    {
        await outstanding.ConfigureAwait(false);
        T.Session? owned;
        lock(gate){owned=current;current=null;}
        return owned==null?null:await CloseOwnedAsync(owned,apply).ConfigureAwait(false);
    }

    // Store.Close performs no persistence. If a stale response names the same
    // session with a newer sequence, close that exact returned version once;
    // never close a different session belonging to another view.
    internal static async Task<T.Result?> CloseOwnedAsync(T.Session owned,
        Func<T.Session,T.Action,Task<T.Result>> apply)
    {
        try
        {
            var result=await apply(owned,T.Action.Close).ConfigureAwait(false);
            if(result.Status==T.Status.StaleSession&&result.Session is { } newer&&
               newer.Id==owned.Id&&newer.Kind==owned.Kind&&newer.Sequence>owned.Sequence)
            {
                owned=newer;
                result=await apply(owned,T.Action.Close).ConfigureAwait(false);
            }
            return result.Status==T.Status.Closed&&result.Session==null&&result.Progress==owned.Progress?result:null;
        }
        catch(Exception){return null;}
    }
}
