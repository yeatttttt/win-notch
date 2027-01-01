using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using W=WinNotch.Integration.Connect.PhoneSendProtocol;
using M=WinNotch.Integration.Connect.DeferredFileManifest;

namespace WinNotch.Integration.Connect;

// Dormant bridge between exact, immutable selected stage manifest, deferred
// local consent and per-attempt protocol. No I/O or production caller. The
// future owner must derive Fresh from actual pinned transport and held local
// files, never peer JSON or a stale path; consume only returned wire permits
// with this attempt's token linked to every transport operation.
internal sealed class DeferredSendCoordinator : IDisposable
{
    internal readonly record struct Origin(Guid ViewInstance,long Revision);
    internal sealed record Fresh(Q.VerifiedScope Scope,W.PeerScope Peer,IReadOnlyList<M.Facts> Facts);
    internal sealed class Proposal
    {
        internal Q.Offer QueueOffer {get;}
        internal M.Manifest Manifest {get;}
        internal Origin Origin {get;}
        internal long Started {get;}
        internal TimeSpan Lifetime {get;}
        internal Proposal(Q.Offer offer,M.Manifest manifest,Origin origin,long started,TimeSpan lifetime)
        {QueueOffer=offer;Manifest=manifest;Origin=origin;Started=started;Lifetime=lifetime;}
    }
    // Transport owner releases only after all of its operations stopped. Do
    // not dispose a token source from a revocation callback while I/O may
    // still be unwinding or trying to register cancellation.
    internal sealed class Attempt : IDisposable
    {
        readonly CancellationTokenSource source=new();
        readonly object releaseGate=new();
        readonly Action<Attempt>? onReleased;
        readonly TaskCompletionSource releaseCompleted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? cancellation;
        bool released;
        internal CancellationToken Stop {get;}
        internal Task ReleaseCompleted=>releaseCompleted.Task;
        internal Attempt(Action<Attempt>? onReleased=null){this.onReleased=onReleased;Stop=source.Token;}
        internal void RequestStop()
        {lock(releaseGate){cancellation??=source.CancelAsync();}}
        public void Dispose()
        {
            lock(releaseGate)
            {
                if(released)return;
                if(cancellation==null)throw new InvalidOperationException("Release only after attempt is retired");
                released=true;
                _=cancellation.ContinueWith(t=>
                {
                    _=t.Exception;
                    try{source.Dispose();onReleased?.Invoke(this);releaseCompleted.TrySetResult();}
                    catch(Exception ex){releaseCompleted.TrySetException(ex);}
                },TaskScheduler.Default);
            }
        }
    }
    internal sealed record Prepare(Attempt Owner,W.PreparePermit Wire);
    internal sealed record Upload(Attempt Owner,W.UploadPermit Wire);
    sealed class Run
    {
        internal readonly Proposal Proposal;
        internal readonly Q.Attempt QueueAttempt;
        internal readonly W Wire;
        internal readonly W.Approval Approval;

        internal readonly Attempt Token;
        internal ITimer? Timer;
        internal Prepare? Prepare;
        internal Upload? Upload;
        internal Q.UploadBoundary? Boundary;
        internal Run(Proposal proposal,Q.Attempt queueAttempt,W wire,W.Approval approval,Action<Attempt> released)
        {Proposal=proposal;QueueAttempt=queueAttempt;Wire=wire;Approval=approval;Token=new(released);}
    }
    readonly object gate=new();
    readonly TimeProvider clock;
    readonly Q queue;
    readonly Dictionary<Guid,Proposal> proposals=new();
    Run? active;
    Attempt? draining;
    Proposal? drainingProposal;
    bool disposed;
    internal DeferredSendCoordinator(TimeProvider? clock=null)
    {this.clock=clock??TimeProvider.System;queue=new(this.clock);}
    static bool ValidOrigin(Origin o)=>o.ViewInstance!=Guid.Empty&&o.Revision>=0;
    bool Known(Proposal p)=>!disposed&&p!=null&&proposals.TryGetValue(p.QueueOffer.Nonce,out var exact)&&ReferenceEquals(p,exact);
    static bool ExactFacts(M.Manifest manifest,IReadOnlyList<M.Facts>? facts)
    {
        if(facts==null||facts.Count!=manifest.Entries.Count)return false;
        for(int i=0;i<manifest.Entries.Count;i++)if(!manifest.MatchesFreshFacts(i,facts[i]))return false;
        return true;
    }
    static bool PeerMatches(Q.VerifiedScope? scope,W.PeerScope? peer)=>scope!=null&&peer!=null&&
        scope.InterfaceId==peer.InterfaceId&&scope.LocalAddress==peer.LocalAddress&&scope.PrefixLength==peer.PrefixLength&&
        scope.RemoteAddress==peer.RemoteAddress&&scope.RemotePort==peer.RemotePort&&scope.PhoneDerSha256==peer.RemoteFingerprint;
    static bool FreshFor(Proposal p,Fresh? fresh)=>fresh!=null&&fresh.Scope==p.QueueOffer.Scope&&
        PeerMatches(fresh.Scope,fresh.Peer)&&ExactFacts(p.Manifest,fresh.Facts);
    internal Proposal? Propose(M.Manifest manifest,Q.VerifiedScope scope,Origin origin,TimeSpan lifetime)
    {
        lock(gate)
        {
            SweepRun();if(disposed||manifest==null||!ValidOrigin(origin)||proposals.Values.Any(p=>p.Manifest.BatchId==manifest.BatchId))return null;
            // Caller supplies a manifest of ONLY the selected items. Queue
            // never needs to hold content for any unselected item.
            long started=clock.GetTimestamp();
            var offer=queue.Propose(scope,manifest.Digest,manifest.Bytes,manifest.WireFiles.Select(f=>f.Id).ToArray(),lifetime);
            if(offer==null)return null;
            var p=new Proposal(offer,manifest,origin,started,lifetime);proposals.Add(offer.Nonce,p);return p;
        }
    }
    internal bool Approve(Proposal exact,M.Manifest displayed,Origin current,Q.VerifiedScope scope,IReadOnlyList<M.Facts> facts)
    {
        lock(gate)
        {
            SweepRun();if(!Known(exact)||queue.Inspect(exact.QueueOffer)?.State!=Q.Phase.WaitingConsent)return false;
            if(exact.Origin!=current||!ReferenceEquals(exact.Manifest,displayed)||!ExactFacts(exact.Manifest,facts)||scope!=exact.QueueOffer.Scope)
            {queue.Cancel(exact.QueueOffer);return false;}
            // Explicit consent survives non-security UI navigation afterward;
            // fresh route and held-file facts are checked at every wire boundary.
            return queue.Approve(exact.QueueOffer,scope,displayed.Digest,exact.QueueOffer.SelectedIds);
        }
    }
    internal Attempt? TryBegin(Proposal exact,Fresh fresh,TimeSpan wireLease)
    {
        lock(gate)
        {
            SweepRun();if(!Known(exact)||active!=null||draining!=null)return null;
            if(!FreshFor(exact,fresh))
            {queue.TryBegin(exact.QueueOffer,exact.QueueOffer.Scope,"",exact.QueueOffer.SelectedIds);return null;}
            TimeSpan left=exact.Lifetime-clock.GetElapsedTime(exact.Started);
            if(wireLease<=TimeSpan.Zero||wireLease>W.MaximumLifetime||left<=TimeSpan.Zero)return null;
            if(left<wireLease)wireLease=left;
            var claim=queue.TryBegin(exact.QueueOffer,fresh.Scope,exact.Manifest.Digest,exact.QueueOffer.SelectedIds);
            if(claim==null)return null;
            W wire;W.Approval? approval;
            try{wire=new(fresh.Peer,exact.Manifest.WireFiles,wireLease,clock);approval=wire.Approve(wire.CurrentOffer,fresh.Peer,exact.QueueOffer.SelectedIds);}
            catch(InvalidDataException){queue.EndAttempt(claim);return null;}
            if(approval==null){queue.EndAttempt(claim);return null;}
            var run=new Run(exact,claim,wire,approval,Released);active=run;
            try{run.Timer=clock.CreateTimer(_=>Deadline(run),null,wire.RemainingLifetime,Timeout.InfiniteTimeSpan);}
            catch{Finish(run);run.Token.Dispose();throw;}
            if(!ReferenceEquals(active,run)){run.Timer?.Dispose();run.Token.Dispose();return null;}
            return run.Token;
        }
    }
    Run? Current(Attempt exact,Fresh fresh)
    {
        SweepRun();var run=active;if(run==null||!ReferenceEquals(run.Token,exact))return null;
        if(!FreshFor(run.Proposal,fresh)||fresh.Peer!=run.Wire.CurrentOffer.Peer)
        {Finish(run);return null;}
        return run;
    }
    internal Prepare? BeginPrepare(Attempt exact,Fresh fresh)
    {
        lock(gate)
        {
            var run=Current(exact,fresh);if(run==null||run.Prepare!=null)return null;
            var wire=run.Wire.BeginPrepare(run.Approval,fresh.Peer);if(wire==null)return null;
            // Close retry BEFORE exposing a request permit; even a lost reply
            // or cancelled zero-byte request is not an automatic retry.
            if(!queue.MarkRequestStarted(run.QueueAttempt,fresh.Scope,run.Proposal.Manifest.Digest,run.Proposal.QueueOffer.SelectedIds))
            {Finish(run);return null;}
            return run.Prepare=new(exact,wire);
        }
    }
    internal bool ApplyPrepare(Attempt exact,Prepare permit,Fresh fresh,int status,ReadOnlyMemory<byte> body)
    {
        lock(gate)
        {
            var run=Current(exact,fresh);if(run==null||permit==null||!ReferenceEquals(run.Prepare,permit))return false;
            run.Prepare=null;
            if(!run.Wire.ApplyPrepareResponse(permit.Wire,fresh.Peer,status,body)){Finish(run);return false;}
            return true;
        }
    }
    internal Upload? BeginUpload(Attempt exact,string fileId,Fresh fresh)
    {
        lock(gate)
        {
            var run=Current(exact,fresh);if(run==null||run.Upload!=null)return null;
            var wire=run.Wire.BeginUpload(fileId,fresh.Peer);if(wire==null)return null;
            var boundary=queue.MarkUploadPermitIssued(run.QueueAttempt,fileId,fresh.Scope,run.Proposal.Manifest.Digest,run.Proposal.QueueOffer.SelectedIds);
            if(boundary==null){Finish(run);return null;}
            run.Boundary=boundary;return run.Upload=new(exact,wire);
        }
    }
    internal bool CompleteUpload(Attempt exact,Upload permit,Fresh fresh,int status,long bytes,string sha256)
    {
        lock(gate)
        {
            var run=Current(exact,fresh);if(run==null||permit==null||!ReferenceEquals(run.Upload,permit)||run.Boundary==null)return false;
            bool acknowledged=run.Wire.CompleteUpload(permit.Wire,fresh.Peer,status,bytes,sha256);
            bool recorded=queue.CompleteUpload(run.QueueAttempt,run.Boundary,status,acknowledged);
            run.Upload=null;run.Boundary=null;
            if(!recorded||!acknowledged){Finish(run);return false;}
            switch(run.Wire.State.State)
            {
                case W.Phase.Acknowledged: Retire(run);break;
                case W.Phase.PartialAcknowledgement: Finish(run);break;
            }
            return true;
        }
    }
    // Only the adapter's proven pre-request failure can safely schedule retry,
    // and only the queue decides whether its bounded retry admission remains.
    internal bool PreRequestFailure(Attempt exact)
    {
        lock(gate)
        {
            SweepRun();var run=active;
            if(run==null||!ReferenceEquals(run.Token,exact)||!queue.PreRequestFailure(run.QueueAttempt))return false;
            Retire(run);return true;
        }
    }
    // The future route/cache watcher calls this boundary immediately upon
    // invalidation (or EndAttempt if fresh authoritative facts are absent),
    // not after waiting for an in-flight HTTP operation to finish.
    internal bool RevalidateActive(Attempt exact,Fresh fresh)
    {lock(gate){return Current(exact,fresh)!=null;}}
    internal bool EndAttempt(Attempt exact)
    {lock(gate){SweepRun();var run=active;if(run==null||!ReferenceEquals(run.Token,exact))return false;Finish(run);return true;}}
    internal bool Cancel(Proposal exact)
    {lock(gate){SweepRun();if(!Known(exact))return false;bool result=queue.Cancel(exact.QueueOffer);if(active is { } run&&ReferenceEquals(run.Proposal,exact))Retire(run);return result;}}
    internal bool Cancel(Proposal exact,long expectedRevision,Guid nonce,Q.VerifiedScope scope)
    {
        lock(gate)
        {
            SweepRun();if(!Known(exact))return false;
            bool result=queue.Cancel(exact.QueueOffer,expectedRevision,nonce,scope);
            if(active is { } run&&ReferenceEquals(run.Proposal,exact)&&(result||queue.Inspect(exact.QueueOffer)?.Revision==long.MaxValue))Retire(run);return result;
        }
    }
    internal int RevokePhone(string pin)
    {lock(gate){SweepRun();int n=queue.RevokePhone(pin);if(active is { } run&&run.Proposal.QueueOffer.Scope.PhoneDerSha256==pin)Retire(run);return n;}}
    internal Q.Snapshot? Inspect(Proposal exact)
    {lock(gate){SweepRun();return Known(exact)?queue.Inspect(exact.QueueOffer):null;}}
    internal bool Dismiss(Proposal exact)
    {lock(gate){SweepRun();return Known(exact)&&!ReferenceEquals(active?.Proposal,exact)&&!ReferenceEquals(drainingProposal,exact)&&queue.Dismiss(exact.QueueOffer)&&proposals.Remove(exact.QueueOffer.Nonce);}}
    // Same exact row cannot release capacity while active OR draining. The
    // independent queue sweep can cross expiry after SweepRun; checking
    // terminal state alone would drop an active transport's ledger.
    internal bool Dismiss(Proposal exact,long expectedRevision,Guid nonce,Q.VerifiedScope scope)
    {lock(gate){SweepRun();return Known(exact)&&!ReferenceEquals(active?.Proposal,exact)&&!ReferenceEquals(drainingProposal,exact)&&queue.Dismiss(exact.QueueOffer,expectedRevision,nonce,scope)&&proposals.Remove(nonce);}}
    void Deadline(Run expected){lock(gate){if(ReferenceEquals(active,expected))Finish(expected);}}
    void SweepRun(){if(active is { } run&&(run.Token.Stop.IsCancellationRequested||run.Wire.RemainingLifetime<=TimeSpan.Zero||clock.GetElapsedTime(run.Proposal.Started)>=run.Proposal.Lifetime))Finish(run);}
    void Finish(Run run){queue.EndAttempt(run.QueueAttempt);Retire(run);}
    void Retire(Run run)
    {
        if(!ReferenceEquals(active,run))return;
        // The authorization has ended, but the retired transport may still
        // be unwinding its sockets. No other claim may start until that exact
        // owner explicitly releases after all operations stopped.
        active=null;draining=run.Token;drainingProposal=run.Proposal;
        // Request cancellation synchronously without executing external token
        // callbacks under the coordinator lock. No HTTP cancel is sent here.
        run.Token.RequestStop();
        run.Timer?.Dispose();
    }
    void Released(Attempt exact)
    {
        lock(gate)
        {
            // Old or forged releases cannot clear a different draining claim.
            if(active is { } run&&ReferenceEquals(run.Token,exact)&&exact.Stop.IsCancellationRequested)Finish(run);
            if(ReferenceEquals(draining,exact))
            {
                if(drainingProposal is { } released)queue.MarkTransportReleased(released.QueueOffer);
                draining=null;drainingProposal=null;
            }
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;disposed=true;
            foreach(var p in proposals.Values)queue.Cancel(p.QueueOffer);
            if(active is { } run)Retire(run);proposals.Clear();
        }
    }
}
