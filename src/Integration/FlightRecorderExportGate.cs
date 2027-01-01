using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using R=WinNotch.Integration.FlightRecorderTimeline;

namespace WinNotch.Integration;

// Dormant two-step explicit in-memory export boundary. Only a trusted view
// owner presents its actually displayed snapshot and current revision; a UI
// action echoes the opaque display grant, not user/peer-supplied metrics.
// A Ready receipt holds no bytes; final Take rechecks current view/privacy.
// No disk, network, startup hook, real save or production caller.
internal sealed class FlightRecorderExportGate : IDisposable
{
    internal sealed class Session { }
    internal sealed class Display
    {
        internal Session Owner{get;}
        internal long Revision{get;}
        internal Display(Session owner,long revision){Owner=owner;Revision=revision;}
    }
    internal sealed class Ready { }
    internal enum ProofBoundary { BeforeEncode, AfterEncode }
    sealed class Work
    {
        readonly object cancellationGate=new();
        readonly CancellationTokenSource stop=new();
        readonly CancellationTokenRegistration callerRegistration;
        Task? cancellation;
        bool closed;
        internal CancellationToken Caller{get;}
        internal CancellationToken Token{get;}
        internal Work(CancellationToken caller)
        {
            Caller=caller;Token=stop.Token;
            callerRegistration=caller.Register(RequestStop);
        }
        internal void RequestStop()
        {lock(cancellationGate){if(!closed)cancellation??=stop.CancelAsync();}}
        internal async Task CloseAsync()
        {
            // Never wait on arbitrary cancellation callbacks under the gate.
            await callerRegistration.DisposeAsync().ConfigureAwait(false);
            Task? task;lock(cancellationGate){closed=true;task=cancellation;}
            if(task!=null)try{await task.ConfigureAwait(false);}catch(Exception){/* cancellation callback failure does not authorize export */}
            stop.Dispose();
        }
    }
    sealed record Prepared(Display Display,Ready Receipt,byte[] Bytes,CancellationToken Caller)
    {internal CancellationTokenRegistration Registration;}
    readonly object gate=new();
    // Synthetic proof barrier only, tests exercise revocation even when the
    // fake worker defies cancellation until the exact boundary is released.
    readonly Func<ProofBoundary,CancellationToken,Task>? proofBarrier;
    bool privacyBlocked=true,disposed,consumed;
    long revision=-1;
    Session? session;
    Display? displayed;
    R.Snapshot? history;
    Work? pending;
    Prepared? ready;
    internal FlightRecorderExportGate(Func<ProofBoundary,CancellationToken,Task>? proofBarrier=null)=>this.proofBarrier=proofBarrier;
    internal void SetPrivacyBlocked(bool blocked)
    {
        lock(gate)
        {
            if(disposed)return;
            privacyBlocked=blocked;if(blocked)RetireSession();
            // Unlock does not reopen a view or revive a prior frozen grant.
        }
    }
    internal Session? OpenSession()
    {
        lock(gate)
        {
            if(disposed||privacyBlocked)return null;
            RetireSession();return session=new();
        }
    }
    internal bool CloseSession(Session exact)
    {lock(gate){if(!CurrentSession(exact))return false;RetireSession();return true;}}
    bool CurrentSession(Session? exact)=>!disposed&&!privacyBlocked&&exact!=null&&ReferenceEquals(session,exact);
    bool Current(Display? exact)=>exact!=null&&CurrentSession(exact.Owner)&&ReferenceEquals(displayed,exact)&&revision==exact.Revision&&history?.State==R.Mode.Frozen;
    internal Display? Present(Session exact,long currentRevision,R.Snapshot snapshot)
    {
        lock(gate)
        {
            if(!CurrentSession(exact)||currentRevision<0||currentRevision<revision||snapshot==null)return null;
            if(currentRevision==revision)
            {
                // A revision is immutable. A conflicting replacement cannot
                // keep any previous grant or silently authorize new history.
                if(ReferenceEquals(history,snapshot)&&displayed!=null)return displayed;
                if(displayed!=null)RetireSession();
                return null;
            }
            RevokeDisplay();revision=currentRevision;
            if(snapshot.State!=R.Mode.Frozen)return null;
            history=snapshot;return displayed=new(exact,currentRevision);
        }
    }
    internal async Task<Ready?> PrepareAsync(Display exact,CancellationToken cancel=default)
    {
        Work work;R.Snapshot snapshot;
        lock(gate)
        {
            if(!Current(exact)||consumed||pending!=null||cancel.IsCancellationRequested)return null;
            consumed=true;snapshot=history!;pending=work=new(cancel);
        }
        byte[]? bytes=null;Ready? result=null;
        try
        {
            bytes=await Task.Run(()=>Encode(snapshot,work.Token)).ConfigureAwait(false);
            lock(gate)
            {
                if(ReferenceEquals(pending,work)&&Current(exact)&&!work.Token.IsCancellationRequested&&!cancel.IsCancellationRequested)
                {
                    result=new();var candidate=new Prepared(exact,result,bytes,cancel);ready=candidate;bytes=null;
                    // A caller can cancel after encoding but before Take.
                    // Clear retained bytes immediately, including a cancel
                    // racing the registration itself.
                    candidate.Registration=cancel.Register(()=>CancelReady(candidate));
                    if(!ReferenceEquals(ready,candidate))candidate.Registration.Unregister();
                }
            }
        }
        catch(OperationCanceledException){/* no bytes or ready receipt */}
        catch(InvalidDataException){/* no bytes or ready receipt */}
        finally
        {
            if(bytes!=null)Array.Clear(bytes);
            // Drain the single worker and its cancellation callbacks before a
            // different display may start another export preparation.
            await work.CloseAsync().ConfigureAwait(false);
            lock(gate){if(ReferenceEquals(pending,work))pending=null;}
        }
        lock(gate)return result!=null&&ready is { } prepared&&ReferenceEquals(prepared.Receipt,result)&&Current(exact)?result:null;
    }
    async Task<byte[]> Encode(R.Snapshot snapshot,CancellationToken cancel)
    {
        byte[]? bytes=null;
        try
        {
            if(proofBarrier!=null)await proofBarrier(ProofBoundary.BeforeEncode,cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();bytes=FlightRecorderExport.SerializeFrozen(snapshot,cancel);
            if(proofBarrier!=null)await proofBarrier(ProofBoundary.AfterEncode,cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();var encoded=bytes;bytes=null;return encoded;
        }
        finally{if(bytes!=null)Array.Clear(bytes);}
    }
    // No bytes escape until this final synchronous, one-time owner boundary.
    // Returned in-memory bytes are caller-owned; the caller must discard them
    // at its own privacy boundary and must not automatically write or upload.
    internal byte[]? Take(Display exact,Ready receipt)
    {
        lock(gate)
        {
            var candidate=ready;
            if(candidate==null||receipt==null||!ReferenceEquals(candidate.Receipt,receipt)||!ReferenceEquals(candidate.Display,exact))return null;
            if(!Current(exact)||candidate.Caller.IsCancellationRequested){ClearReady();return null;}
            if(pending!=null)return null;
            candidate.Registration.Unregister();
            if(candidate.Caller.IsCancellationRequested){ClearReady();return null;}
            ready=null;return candidate.Bytes;
        }
    }
    void CancelReady(Prepared exact){lock(gate){if(ReferenceEquals(ready,exact))ClearReady();}}
    void ClearReady()
    {
        var value=ready;ready=null;
        if(value!=null){Array.Clear(value.Bytes);value.Registration.Unregister();}
    }
    void RevokeDisplay(){displayed=null;history=null;consumed=false;ClearReady();pending?.RequestStop();}
    void RetireSession(){session=null;revision=-1;RevokeDisplay();}
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;privacyBlocked=true;RetireSession();}}
}
