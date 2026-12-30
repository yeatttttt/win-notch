using System.IO;
using System.Threading;

namespace WinNotch.Windowing;

internal interface IMonitorLayoutAdapter
{
    MonitorTopology Read();
    void Validate(MonitorTopology expected,MonitorTopology desired);
    void Apply(MonitorTopology expected,MonitorTopology desired,bool persist);
}
internal sealed class MonitorTopologyChangedException(string message):InvalidOperationException(message);
internal sealed class MonitorTopologyUnavailableException(string message):IOException(message);

internal enum MonitorApplyStatus
{
    Unchanged, PendingConfirmation, Confirmed, Reverted, TimedOutReverted,
    Busy, Stale, Rejected, ExternalChange, RollbackFailed, ConfirmationFailed, RollbackPending
}
internal sealed record MonitorApplyResult(MonitorApplyStatus Status,Guid? Token=null,
    DateTimeOffset? DeadlineUtc=null,string? Detail=null,bool PersistenceUncertain=false)
{
    internal bool Pending=>Status==MonitorApplyStatus.PendingConfirmation ||
        Token.HasValue && Status is MonitorApplyStatus.RollbackPending or MonitorApplyStatus.RollbackFailed;
    internal bool CanConfirm=>Status==MonitorApplyStatus.PendingConfirmation;
}

// A shutdown attempt owns exactly one admission lease. It must survive the
// caller's asynchronous recording/voice checks and actual quit/update handoff.
internal sealed class MonitorShutdownLease(Action release):IDisposable
{
    Action? onDispose=release;
    public void Dispose()=>Interlocked.Exchange(ref onDispose,null)?.Invoke();
}
internal sealed record MonitorShutdownAttempt(MonitorShutdownLease? Lease,MonitorApplyResult Result,bool HadPending);

// Process-wide display transaction; timeout outlives WPF pages. No native
// mutation happens from discovery, Move, Rotate, Reset or timer alone.
internal sealed class MonitorLayoutController
{
    internal static readonly TimeSpan ConfirmationTime=TimeSpan.FromSeconds(15);
    internal static MonitorLayoutController Shared {get;}=new(new WindowsMonitorLayoutAdapter());
    readonly IMonitorLayoutAdapter adapter;
    readonly SemaphoreSlim mutex=new(1,1);
    readonly Func<TimeSpan,CancellationToken,Task> wait;
    readonly TimeSpan timeout;
    Pending? pending;
    int shutdownRequested;
    // A failed persistence call can leave the Windows database uncertain even
    // after active geometry is restored. Do not lose that warning on a later
    // rejected/unchanged preview; only a verified Keep establishes new saved state.
    bool persistenceUncertain;
    internal bool ShutdownInProgress=>Volatile.Read(ref shutdownRequested)!=0;
    MonitorApplyResult last=new(MonitorApplyStatus.Unchanged);
    internal MonitorApplyResult LastResult=>Volatile.Read(ref last);
    // Background notification; LastResult authoritative if superseded.
    internal event Action<MonitorApplyResult>? Changed;
    sealed record Pending(Guid Id,MonitorTopology Original,MonitorTopology Applied,bool Verified,long Started,
        DateTimeOffset Deadline,CancellationTokenSource Timer,bool PersistenceUncertain=false);
    internal MonitorLayoutController(IMonitorLayoutAdapter adapter,
        TimeSpan? confirmationTime=null,Func<TimeSpan,CancellationToken,Task>? wait=null)
    {
        this.adapter=adapter;
        timeout=confirmationTime??ConfirmationTime;
        if(timeout<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(confirmationTime));
        this.wait=wait??((delay,token)=>Task.Delay(delay,token));
    }

    async Task<T> Serialize<T>(Func<T> operation,CancellationToken token=default)
    {
        await mutex.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            // Never abandon a started native transaction just because its
            // initiating page closes or its cancellation token is signaled.
            return await Task.Run(operation).ConfigureAwait(false);
        }
        finally {mutex.Release();}
    }

    MonitorApplyResult Publish(MonitorApplyResult result)
    {
        if(result.Status==MonitorApplyStatus.Confirmed)persistenceUncertain=false;
        else if(result.PersistenceUncertain)persistenceUncertain=true;
        if(persistenceUncertain && !result.PersistenceUncertain)result=result with {PersistenceUncertain=true};
        Volatile.Write(ref last,result);
        if(Changed is { } observers)_=Task.Run(()=>
        {
            if(!ReferenceEquals(LastResult,result))return;
            foreach(Action<MonitorApplyResult> observer in observers.GetInvocationList())
                try {observer(result);} catch(Exception) {}
        });
        return result;
    }

    internal Task<MonitorLayoutDraft> ReadAsync(CancellationToken token=default)=>
        Serialize(()=>new MonitorLayoutDraft(adapter.Read()),token);
    // Profile-specific fresh evidence. Terminal rejected/stale/external results
    // are not themselves a current snapshot; a new successful serialized read
    // can requalify them without hiding the authoritative past outcome.
    internal sealed record ProfileObservation(MonitorLayoutDraft? Draft,MonitorApplyResult Outcome,MonitorApplyResult? ReadProof);
    internal Task<ProfileObservation> ReadProfileAsync(CancellationToken token=default)=>Serialize(() =>
    {
        var outcome=LastResult;
        if(ShutdownInProgress||pending!=null||outcome.Pending||outcome.PersistenceUncertain||outcome.Token.HasValue||
            outcome.DeadlineUtc.HasValue||outcome.Status is not (MonitorApplyStatus.Unchanged or MonitorApplyStatus.Confirmed or
                MonitorApplyStatus.Reverted or MonitorApplyStatus.TimedOutReverted or MonitorApplyStatus.Stale or MonitorApplyStatus.Rejected or MonitorApplyStatus.ExternalChange))
            return new ProfileObservation(null,outcome,null);
        var draft=new MonitorLayoutDraft(adapter.Read());
        if(!draft.Editable||ShutdownInProgress)return new ProfileObservation(draft,outcome,null);
        var proof=outcome.Status is MonitorApplyStatus.Stale or MonitorApplyStatus.Rejected or MonitorApplyStatus.ExternalChange
            ?new MonitorApplyResult(MonitorApplyStatus.Unchanged):outcome;
        return new ProfileObservation(draft,outcome,proof);
    },token);

    MonitorApplyResult ShutdownBusy()
    {
        var current=LastResult;
        return new(MonitorApplyStatus.Busy,current.Token,current.DeadlineUtc,
            "Display changes are paused while WinNotch prepares to exit.",current.PersistenceUncertain);
    }

    internal Task<MonitorApplyResult> ApplyAsync(MonitorLayoutDraft draft,CancellationToken token=default)=>
        ShutdownInProgress?Task.FromResult(ShutdownBusy()):Serialize(()=>Apply(draft),token);
    internal Task<MonitorApplyResult> ConfirmAsync(Guid id)=>
        ShutdownInProgress?Task.FromResult(ShutdownBusy()):Serialize(()=>Confirm(id));
    internal Task<MonitorApplyResult> RevertAsync(Guid id)=>Serialize(()=>Revert(id,false));
    internal Task<MonitorApplyResult> RevertPendingAsync()=>Serialize(()=>
        pending is { } transaction?Revert(transaction.Id,false):LastResult);

    // Synchronous admission flag prevents a queued or new Apply/Keep from
    // slipping in while the native transaction/recording shutdown is awaited.
    // The owner retains the returned lease until process shutdown is committed.
    // A native call already entered cannot be cancelled; the mutex drains it
    // before inspecting/restoring the transaction, never abandoning a write.
    internal async Task<MonitorShutdownAttempt> BeginShutdownAsync()
    {
        if(Interlocked.CompareExchange(ref shutdownRequested,1,0)!=0)
            return new(null,ShutdownBusy(),false);
        bool handed=false;
        try
        {
            return await Serialize(()=>
            {
                bool hadPending=pending!=null;
                var result=pending is { } transaction?Revert(transaction.Id,false):LastResult;
                // Check the transaction itself as well as result state. A failed
                // rollback keeps its original/token and the normal exit declines.
                if(pending!=null || result.Pending)return new MonitorShutdownAttempt(null,result,hadPending);
                var lease=new MonitorShutdownLease(()=>Volatile.Write(ref shutdownRequested,0));
                handed=true;
                return new MonitorShutdownAttempt(lease,result,hadPending);
            }).ConfigureAwait(false);
        }
        finally {if(!handed)Volatile.Write(ref shutdownRequested,0);}
    }

    // GDI may briefly describe the old surface while CCD switches modes.
    // Retry an unreadable or same-target-but-not-expected read; an identified
    // different physical set is definitive and must never be written over.
    MonitorTopology? ReadBack(MonitorTopology expected)
    {
        MonitorTopology? latest=null;
        for(int i=0;i<5;i++)
        {
            try
            {
                latest=adapter.Read();
                if(latest.Editable && (expected.SameLayout(latest) || !expected.SameTargets(latest)))return latest;
            }
            catch(Exception){latest=null;}
            if(i<4)Thread.Sleep(100);
        }
        // A read-only fallback carries no reliable physical target identity.
        return latest is {Editable:true}?latest:null;
    }

    MonitorApplyResult Arm(MonitorTopology original,MonitorTopology expected,bool verified,string? detail=null,bool persistenceUncertain=false)
    {
        var transaction=new Pending(Guid.NewGuid(),original,expected,verified,Stopwatch.GetTimestamp(),
            DateTimeOffset.UtcNow+timeout,new CancellationTokenSource(),persistenceUncertain);
        pending=transaction;
        var result=Publish(new(verified?MonitorApplyStatus.PendingConfirmation:MonitorApplyStatus.RollbackPending,
            transaction.Id,transaction.Deadline,detail,persistenceUncertain));
        _=Expire(transaction);
        return result;
    }

    MonitorApplyResult Apply(MonitorLayoutDraft draft)
    {
        if(ShutdownInProgress)return ShutdownBusy();
        if(pending!=null)return new(MonitorApplyStatus.Busy,pending.Id,pending.Deadline);
        if(!MonitorLayout.Candidate(draft.Original,draft.Preview))
            return Publish(new(MonitorApplyStatus.Rejected,Detail:"Unsupported or invalid layout."));
        if(!draft.Dirty)return Publish(new(MonitorApplyStatus.Unchanged));
        var original=ReadBack(draft.Original);
        if(original==null || !draft.Original.SameLayout(original))
            return Publish(new(MonitorApplyStatus.Stale,Detail:"Displays changed or unavailable; refresh the preview."));
        var candidate=original.WithTiles(draft.Preview.Tiles);
        if(!MonitorLayout.Candidate(original,candidate))
            return Publish(new(MonitorApplyStatus.Stale,Detail:"Rotation convention or mode changed; refresh the preview."));
        try {adapter.Validate(original,candidate);}
        catch(Exception ex){return Publish(new(MonitorApplyStatus.Rejected,Detail:ex.Message));}
        if(ShutdownInProgress)return ShutdownBusy();
        try
        {
            adapter.Apply(original,candidate,persist:false);
            var active=ReadBack(candidate);
            if(active==null)
                return Arm(original,candidate,false,"Display mode is transitioning; confirmation disabled until original layout can safely be restored.");
            if(original.SameLayout(active))
                return Arm(original,candidate,false,"Display mode has not settled; confirmation disabled, rollback pending.");
            if(!candidate.SameLayout(active))
                return RecoverAfterWrite(original,active,"Windows did not apply the exact preview.",false);
            return Arm(original,active,true);
        }
        catch(MonitorTopologyChangedException ex)
        {return Publish(new(MonitorApplyStatus.ExternalChange,Detail:ex.Message));}
        catch(Exception ex)
        {
            var active=ReadBack(candidate);
            return active==null?Arm(original,candidate,false,"Apply could not be verified; rollback pending. "+ex.Message):
                RecoverAfterWrite(original,active,ex.Message,false);
        }
    }

    async Task Expire(Pending transaction)
    {
        try
        {
            await wait(timeout,transaction.Timer.Token).ConfigureAwait(false);
            // A transient failure must not permanently drop the rollback.
            // Five bounded retries, then retain token for explicit Retry/Revert.
            for(int i=0;i<5;i++)
            {
                var result=await Serialize(()=>Revert(transaction.Id,true)).ConfigureAwait(false);
                if(!result.Pending)return;
                if(i<4)await Task.Delay(350,transaction.Timer.Token).ConfigureAwait(false);
            }
            await Serialize(()=>
            {
                if(pending is { } current && current.Id==transaction.Id)
                    return Publish(new(MonitorApplyStatus.RollbackFailed,current.Id,current.Deadline,
                        "Original layout could not be verified/restored after retries. Retry revert; persistence status may be uncertain.",current.PersistenceUncertain));
                return LastResult;
            }).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(transaction.Timer.IsCancellationRequested){}
        catch(Exception)
        {
            try
            {
                await Serialize(()=>
                {
                    if(pending?.Id!=transaction.Id)return LastResult;
                    return Revert(transaction.Id,true);
                }).ConfigureAwait(false);
            }
            catch(Exception)
            {
                // Even an unexpected timer/rollback error must report only the
                // still-current transaction under the same mutex. Never publish
                // a stale token after a newer transaction or shutdown resolved it.
                try
                {
                    await Serialize(()=>pending is { } current && current.Id==transaction.Id
                        ?Publish(new(MonitorApplyStatus.RollbackFailed,current.Id,current.Deadline,
                            "Original layout could not be verified/restored. Retry revert.",current.PersistenceUncertain))
                        :LastResult).ConfigureAwait(false);
                }
                catch(Exception){}
            }
        }
        finally {transaction.Timer.Dispose();}
    }

    void Clear(Pending transaction)
    {
        if(pending?.Id!=transaction.Id)return;
        pending=null;
        try {transaction.Timer.Cancel();} catch(AggregateException) {} catch(ObjectDisposedException) {}
    }
    MonitorApplyResult WaitRollback(Pending transaction,string detail)
    {
        pending=transaction with {Verified=false};
        return Publish(new(MonitorApplyStatus.RollbackPending,transaction.Id,transaction.Deadline,detail,transaction.PersistenceUncertain));
    }

    MonitorApplyResult Confirm(Guid id)
    {
        if(ShutdownInProgress)return ShutdownBusy();
        if(pending is not { } tx || tx.Id!=id)return new(MonitorApplyStatus.Stale);
        if(!tx.Verified || Stopwatch.GetElapsedTime(tx.Started)>=timeout)return Revert(id,true);
        var active=ReadBack(tx.Applied);
        if(active==null)return WaitRollback(tx,"Display state unavailable; no configuration saved. Rollback pending.");
        if(!active.SameLayout(tx.Applied))
        {
            Clear(tx);
            return Publish(tx.Original.SameLayout(active)?new(MonitorApplyStatus.Reverted):
                new(MonitorApplyStatus.ExternalChange,Detail:"Displays changed outside the preview; no changes saved."));
        }
        try
        {
            adapter.Validate(active,active);
            // Keep entered before quit but not yet at its native persist step:
            // yield to the shutdown rollback instead of persisting afterwards.
            if(ShutdownInProgress)return ShutdownBusy();
            if(Stopwatch.GetElapsedTime(tx.Started)>=timeout)return Revert(id,true);
            pending=tx=tx with {PersistenceUncertain=true};
            adapter.Apply(active,active,persist:true);
            var verified=ReadBack(active);
            if(verified==null)
                return WaitRollback(tx,"Persistence could not be verified; rollback pending.");
            Clear(tx);
            if(!active.SameLayout(verified))
                return RecoverAfterWrite(tx.Original,verified,"Windows did not confirm the exact configuration.",true,true);
            return Publish(new(MonitorApplyStatus.Confirmed));
        }
        catch(MonitorTopologyUnavailableException ex)
        {
            // The adapter did not reach SetDisplayConfig. This is not proof
            // of changed hardware or successful persistence. Retain the
            // original/temporary snapshots and block Keep until rollback.
            tx=tx with {PersistenceUncertain=false};
            return WaitRollback(tx,"Display state unavailable before confirmation; rollback pending. "+ex.Message);
        }
        catch(MonitorTopologyChangedException ex)
        {
            Clear(tx);
            return Publish(new(MonitorApplyStatus.ExternalChange,Detail:ex.Message));
        }
        catch(Exception ex)
        {
            var observed=ReadBack(tx.Applied);
            if(observed==null)return WaitRollback(tx,"Persistence could not be verified; rollback pending. "+ex.Message);
            Clear(tx);
            return RecoverAfterWrite(tx.Original,observed,ex.Message,true,tx.PersistenceUncertain);
        }
    }

    MonitorApplyResult Revert(Guid id,bool timedOut)
    {
        if(pending is not { } tx || tx.Id!=id)return new(MonitorApplyStatus.Stale);
        pending=tx=tx with {Verified=false}; // never Keep after requesting undo
        var success=timedOut?MonitorApplyStatus.TimedOutReverted:MonitorApplyStatus.Reverted;
        var active=ReadBack(tx.Applied);
        if(active==null)return WaitRollback(tx,"Display state temporarily unavailable. Rollback pending.");
        if(tx.Original.SameLayout(active))
        {Clear(tx);return Publish(new(success,Detail:tx.PersistenceUncertain?"Original active layout restored; database persistence could not be verified.":null,PersistenceUncertain:tx.PersistenceUncertain));}
        // Unknown/changed states are distinct. Never overwrite another
        // physical target or a known external rearrangement.
        if(!active.SameLayout(tx.Applied))
        {
            Clear(tx);
            return Publish(new(MonitorApplyStatus.ExternalChange,Detail:"Displays changed; original layout could not be safely restored.",PersistenceUncertain:tx.PersistenceUncertain));
        }
        try
        {
            adapter.Validate(active,tx.Original);
            adapter.Apply(active,tx.Original,persist:false);
            var restored=ReadBack(tx.Original);
            if(restored==null)return WaitRollback(tx,"Rollback was attempted; display state still unavailable.");
            if(tx.Original.SameLayout(restored))
            {Clear(tx);return Publish(new(success,Detail:tx.PersistenceUncertain?"Original active layout restored; database persistence could not be verified.":null,PersistenceUncertain:tx.PersistenceUncertain));}
            if(!tx.Applied.SameLayout(restored))
            {
                Clear(tx);return Publish(new(MonitorApplyStatus.ExternalChange,Detail:"Displays changed while restoring.",PersistenceUncertain:tx.PersistenceUncertain));
            }
            return WaitRollback(tx,"Windows has not restored the original layout. Retry revert.");
        }
        catch(Exception ex)
        {
            // Validate/Apply may have failed during a mode switch. Re-read on
            // retry before making any more writes, keep original/token alive.
            return WaitRollback(tx,"Original layout not yet restored. "+ex.Message);
        }
    }

    MonitorApplyResult RecoverAfterWrite(MonitorTopology original,MonitorTopology active,string detail,bool confirmAttempt,bool persistenceUncertain=false)
    {
        var status=confirmAttempt?MonitorApplyStatus.ConfirmationFailed:MonitorApplyStatus.Rejected;
        if(persistenceUncertain)detail="Persistence could not be verified. "+detail;
        if(original.SameLayout(active))
            return Publish(new(status,Detail:detail,PersistenceUncertain:persistenceUncertain));
        if(!original.SameTargets(active))
            return Publish(new(MonitorApplyStatus.ExternalChange,Detail:"Display topology changed; no blind rollback. "+detail,PersistenceUncertain:persistenceUncertain));
        try
        {
            adapter.Validate(active,original);
            adapter.Apply(active,original,persist:false);
            var restored=ReadBack(original);
            if(restored!=null && original.SameLayout(restored))
                return Publish(new(status,Detail:"Original active layout restored. "+detail,PersistenceUncertain:persistenceUncertain));
            if(restored!=null && !active.SameLayout(restored))
                return Publish(new(MonitorApplyStatus.ExternalChange,Detail:"Display state changed during rollback. "+detail,PersistenceUncertain:persistenceUncertain));
        }
        catch(MonitorTopologyChangedException ex)
        {return Publish(new(MonitorApplyStatus.ExternalChange,Detail:detail+" "+ex.Message,PersistenceUncertain:persistenceUncertain));}
        catch(Exception ex){detail+=" "+ex.Message;}
        // This was an immediate known read-back of our own failed write; only
        // that exact same physical/config state can later be restored safely.
        return Arm(original,active,false,"Original layout not yet restored; retry pending. "+detail,persistenceUncertain);
    }
}
