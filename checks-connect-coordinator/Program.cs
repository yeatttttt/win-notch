using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using W=WinNotch.Integration.Connect.PhoneSendProtocol;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using C=WinNotch.Integration.Connect.DeferredSendCoordinator;

// Deterministic local monotonic timer only, no wall clock wait or actual I/O.
sealed class Clock:TimeProvider
{
    long now;
    int readsBeforeCross;long crossingTicks;
    internal bool Crossed{get;private set;}
    readonly List<Timer> timers=new();
    public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
    public override long GetTimestamp()
    {
        long result=now;
        if(readsBeforeCross>0&&--readsBeforeCross==0){now+=crossingTicks;Crossed=true;}
        return result;
    }
    // Simulates expiry crossing between consecutive monotonic reads while
    // the real timer callback is delayed. No callback is fired here.
    internal void CrossAfterReads(int count,TimeSpan span){readsBeforeCross=count;crossingTicks=span.Ticks;Crossed=false;}
    public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
    {var timer=new Timer(this,callback,state);timers.Add(timer);timer.Change(dueTime,period);return timer;}
    internal void Advance(TimeSpan span)
    {now+=span.Ticks;foreach(var timer in timers.ToArray())timer.Fire(now);}
    sealed class Timer(Clock clock,TimerCallback callback,object? state):ITimer
    {
        long due=long.MaxValue;bool disposed;
        public bool Change(TimeSpan dueTime,TimeSpan period)
        {if(disposed)return false;if(period!=Timeout.InfiniteTimeSpan)throw new NotSupportedException();due=dueTime==Timeout.InfiniteTimeSpan?long.MaxValue:clock.now+dueTime.Ticks;return true;}
        public void Dispose(){disposed=true;clock.timers.Remove(this);}
        public ValueTask DisposeAsync(){Dispose();return ValueTask.CompletedTask;}
        internal void Fire(long now){if(!disposed&&now>=due){due=long.MaxValue;callback(state);}}
    }
}
static class Program
{
    static int checks;
    const string Root=@"C:\Synthetic\Shelf", A=@"C:\Synthetic\Shelf\a.txt",B=@"C:\Synthetic\Shelf\b.txt";
    static readonly Guid Batch=Guid.Parse("08010203-0405-0607-0809-0a0b0c0d0e0f");
    static readonly C.Origin Origin=new(Guid.Parse("aaaa0000-bbbb-cccc-dddd-eeee00000000"),7);
    static readonly string Pin=new('A',64),Sender=new('B',64),Lease=new('C',64),Hash=Convert.ToHexString(SHA256.HashData(new byte[]{1,2,3}));
    static readonly Q.VerifiedScope Scope=new("22222222-2222-3333-4444-555555555555","11111111-2222-3333-4444-555555555555","192.168.1.5",24,"192.168.1.9",53317,Pin);
    static readonly W.PeerScope Peer=new(Lease,Scope.InterfaceId,Scope.LocalAddress,Scope.PrefixLength,Scope.RemoteAddress,Scope.RemotePort,Pin,"Synthetic phone",Sender,53317);
    static readonly M.Facts[] Facts=[new(Batch,M.StageKind.Shelf,Root,A,true,true,true,true,true,1,new(9,999,0),new(9,1,0),3,Hash),new(Batch,M.StageKind.Shelf,Root,B,true,true,true,true,true,1,new(9,999,0),new(9,2,0),3,Hash)];
    static readonly M.Manifest Manifest=M.Create(Batch,M.StageKind.Shelf,Root,[A,B],p=>Facts.Single(f=>f.Path==p));
    static readonly C.Fresh Fresh=new(Scope,Peer,Facts);
    static readonly string Id1=Manifest.WireFiles[0].Id,Id2=Manifest.WireFiles[1].Id;
    static readonly TimeSpan LeaseTime=TimeSpan.FromSeconds(60),LongLife=TimeSpan.FromMinutes(5);
    static void Check(bool success,string detail){if(!success)throw new Exception(detail);checks++;}
    static C.Proposal Proposed(C c,TimeSpan? ttl=null)=>c.Propose(Manifest,Scope,Origin,ttl??LongLife)??throw new Exception("proposal");
    static C.Proposal Approved(C c,TimeSpan? ttl=null){var p=Proposed(c,ttl);Check(c.Approve(p,Manifest,Origin,Scope,Facts),"approve exact current origin and facts");return p;}
    static C.Attempt Begin(C c,C.Proposal p,TimeSpan? lease=null)=>c.TryBegin(p,Fresh,lease??LeaseTime)??throw new Exception("attempt");
    static C.Prepare Prepare(C c,C.Attempt a)=>c.BeginPrepare(a,Fresh)??throw new Exception("prepare");
    static byte[] Admission(params string[] ids)=>JsonSerializer.SerializeToUtf8Bytes(new{sessionId="synthetic",files=ids.Select((id,i)=>(id,token:$"token{i}")).ToDictionary(x=>x.id,x=>x.token,StringComparer.Ordinal)});
    static C.Upload Admit(C c,C.Attempt a,params string[] ids){var p=Prepare(c,a);Check(c.ApplyPrepare(a,p,Fresh,200,Admission(ids)),"admit selected");return c.BeginUpload(a,ids[0],Fresh)??throw new Exception("upload");}
    static void Release(C.Attempt attempt)
    {attempt.Dispose();attempt.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();}
    static void ExactActionsAndCapacity()
    {
        var clock=new Clock();using var c=new C(clock);
        // Synthetic maximum-size manifest metadata only: no allocation or
        // access of those files and no actual transport.
        var bigFacts=Facts.Select(f=>f with{Bytes=W.MaximumFileBytes}).ToArray();
        var big=M.Create(Batch,M.StageKind.Shelf,Root,[A,B],path=>bigFacts.Single(f=>f.Path==path));
        var fresh=Fresh with{Facts=bigFacts};var p=c.Propose(big,Scope,Origin,LongLife)!;
        Check(c.Approve(p,big,Origin,Scope,bigFacts),"maximum cached metadata approval fixture");
        var queued=c.Inspect(p)!;var attempt=c.TryBegin(p,fresh,LeaseTime)!;var active=c.Inspect(p)!;
        Check(active.Revision>queued.Revision&&!c.Cancel(p,queued.Revision,p.QueueOffer.Nonce,Scope)&&!attempt.Stop.IsCancellationRequested,
            "stale active cancellation cannot retire exact transport");
        Check(!c.Cancel(p,active.Revision,Guid.NewGuid(),Scope)&&!c.Cancel(p,active.Revision,p.QueueOffer.Nonce,Scope with{PhoneDerSha256=Sender})&&
            !attempt.Stop.IsCancellationRequested,"wrong nonce/scope cannot retire active transport");
        Check(c.Cancel(p,active.Revision,p.QueueOffer.Nonce,Scope)&&attempt.Stop.IsCancellationRequested,"exact action cancels attempt");
        var terminal=c.Inspect(p)!;
        Check(terminal.State==Q.Phase.Cancelled&&terminal.Revision>active.Revision&&!c.Dismiss(p,terminal.Revision,p.QueueOffer.Nonce,Scope),
            "terminal exact dismissal refused while held transport drains");
        Guid otherBatch=Guid.NewGuid();string otherRoot=@"C:\Synthetic\Other",otherPath=@"C:\Synthetic\Other\c.txt";
        var otherFact=new M.Facts(otherBatch,M.StageKind.Shelf,otherRoot,otherPath,true,true,true,true,true,1,new(9,998,0),new(9,3,0),1,Hash);
        var other=M.Create(otherBatch,M.StageKind.Shelf,otherRoot,[otherPath],_=>otherFact);
        Check(c.Propose(other,Scope,Origin,LongLife)==null&&c.Propose(big,Scope,Origin,LongLife)==null,"old exact terminal still owns full ledger capacity");
        Release(attempt);
        Check(c.Propose(other,Scope,Origin,LongLife)==null,"release alone does not dismiss terminal ledger");
        var released=c.Inspect(p)!;
        Check(released.Revision>terminal.Revision&&!c.Dismiss(p,terminal.Revision,p.QueueOffer.Nonce,Scope),
            "drain completion changes exact action revision");
        Check(!c.Dismiss(p,released.Revision,Guid.NewGuid(),Scope)&&!c.Dismiss(p,released.Revision,p.QueueOffer.Nonce,Scope with{PhoneDerSha256=Sender}),
            "wrong exact terminal identity never frees capacity");
        Check(c.Dismiss(p,released.Revision,p.QueueOffer.Nonce,Scope)&&!c.Dismiss(p,released.Revision,p.QueueOffer.Nonce,Scope),
            "explicit released terminal action exactly once");
        var replacement=c.Propose(other,Scope,Origin,LongLife)!;
        Check(replacement!=null&&c.Inspect(replacement)!.State==Q.Phase.WaitingConsent&&
            !c.Cancel(replacement,released.Revision,p.QueueOffer.Nonce,Scope)&&c.TryBegin(replacement,Fresh with{Facts=[otherFact]},LeaseTime)==null,
            "capacity restored without inherited approval or replay");
    }
    static void DismissExpiryRace()
    {
        foreach(bool revisionBound in new[]{false,true})
        {
            var clock=new Clock();using var c=new C(clock);
            var p=Approved(c,TimeSpan.FromSeconds(60));var active=Begin(c,p,TimeSpan.FromSeconds(60));
            var u=Admit(c,active,Id1,Id2);
            clock.Advance(TimeSpan.FromSeconds(59));var before=c.Inspect(p)!;
            Check(before.State==Q.Phase.Uploading&&!active.Stop.IsCancellationRequested,"active upload before crossing deadline");
            // SweepRun sees both wire and proposal at 59 seconds. The next
            // queue timestamp would see 60 seconds and could terminalize the
            // ledger despite active transport; do not enter queue.Dismiss.
            // A guessed future revision must not match that independent sweep.
            clock.CrossAfterReads(2,TimeSpan.FromSeconds(1));
            bool dismissed=revisionBound?
                c.Dismiss(p,checked(before.Revision+1),p.QueueOffer.Nonce,Scope):
                c.Dismiss(p);
            Check(clock.Crossed&&!dismissed&&!active.Stop.IsCancellationRequested,
                "expiry crossing refuses active terminal dismissal before independent sweep: "+revisionBound);
            var terminal=c.Inspect(p)!;
            Check(terminal.State==Q.Phase.Expired&&terminal.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Uncertain&&
                active.Stop.IsCancellationRequested&&c.Propose(Manifest,Scope,Origin,LongLife)==null,
                "crossed expiry preserves uncertain exact terminal ledger and retires transport");
            Check(!c.Dismiss(p)&&!c.Dismiss(p,terminal.Revision,p.QueueOffer.Nonce,Scope)&&
                !c.CompleteUpload(active,u,Fresh,200,3,Hash),"both overloads refuse exact draining proposal and late ACK");
            Release(active);var released=c.Inspect(p)!;
            Check(released.Revision>terminal.Revision&&!c.Dismiss(p,terminal.Revision,p.QueueOffer.Nonce,Scope)&&
                c.Dismiss(p,released.Revision,p.QueueOffer.Nonce,Scope),
                "release advances revision; only refreshed exact dismissal frees ledger");
        }
    }
    static void Main()
    {
        DismissExpiryRace();
        ExactActionsAndCapacity();
        var clock=new Clock();using var c=new C(clock);
        var p=Proposed(c);Check(c.TryBegin(p,Fresh,LeaseTime)==null,"no implicit consent");
        Check(c.Propose(Manifest,Scope,Origin,LongLife)==null,"duplicate batch proposal refused while retained");
        Check(!c.Approve(p,Manifest,Origin with{Revision=8},Scope,Facts)&&c.Inspect(p)!.State==Q.Phase.Cancelled,"stale originating route rejects");
        Check(c.Dismiss(p),"dismiss stale origin before fresh proposal");
        p=Proposed(c);var changedFacts=Facts.ToArray();changedFacts[0]=Facts[0] with{Identity=new(9,3,0)};
        Check(!c.Approve(p,Manifest,Origin,Scope,changedFacts)&&c.Inspect(p)!.State==Q.Phase.Cancelled,"stale source before consent");
        Check(c.Dismiss(p),"dismiss stale source before fresh proposal");
        p=Approved(c);Check(!c.Approve(p,Manifest,Origin with{Revision=8},Scope,Facts)&&c.Inspect(p)!.State==Q.Phase.Queued,"late UI echo cannot change existing approval");
        var a=Begin(c,p);Check(c.TryBegin(p,Fresh,LeaseTime)==null,"one active claim");
        var other=new C.Attempt();Check(c.BeginPrepare(other,Fresh)==null,"foreign attempt");
                try{a.Dispose();throw new Exception("active release accepted");}catch(InvalidOperationException){checks++;}
        Check(c.PreRequestFailure(a)&&a.Stop.IsCancellationRequested&&c.TryBegin(p,Fresh,LeaseTime)==null,"safe pre-request retry delay and old cancellation");
        var first=a;other.RequestStop();Release(other);
        clock.Advance(Q.RetryDelay);Check(c.TryBegin(p,Fresh,LeaseTime)==null,"retry delay alone cannot overlap draining owner");
        Release(first);a=Begin(c,p);first.Dispose();Check(c.TryBegin(p,Fresh,LeaseTime)==null,"stale double release cannot clear active owner");var prep=Prepare(c,a);
        Check(c.BeginPrepare(a,Fresh)==null&&!c.PreRequestFailure(a),"prepare permit once, retry closed before exposure");
        Check(!c.ApplyPrepare(a,new C.Prepare(a,prep.Wire),Fresh,200,Admission(Id1,Id2)),"forged wrapper rejected");
        Check(c.ApplyPrepare(a,prep,Fresh,200,Admission(Id1,Id2)),"actual admission");
        Check(!c.ApplyPrepare(a,prep,Fresh,200,Admission(Id1,Id2)),"duplicate admission");
        var u=c.BeginUpload(a,Id1,Fresh)!;Check(u!=null&&c.BeginUpload(a,Id2,Fresh)==null,"one upload permit");
        Check(!c.CompleteUpload(a,new C.Upload(a,u!.Wire),Fresh,200,3,Hash),"forged upload completion");
        Check(c.CompleteUpload(a,u,Fresh,200,3,Hash),"first ack");
        Check(c.BeginUpload(a,Id1,Fresh)==null,"acknowledged id never reissued");
        u=c.BeginUpload(a,Id2,Fresh)!;Check(c.CompleteUpload(a,u,Fresh,200,3,Hash),"second ack");
        Check(c.Inspect(p)!.State==Q.Phase.Acknowledged&&a.Stop.IsCancellationRequested&&!c.EndAttempt(a),"complete terminal claim invalidated");
        Release(a);Check(c.Dismiss(p),"terminal dismiss");
        p=Approved(c);a=Begin(c,p);u=Admit(c,a,Id1);
        Check(c.CompleteUpload(a,u,Fresh,200,3,Hash)&&c.Inspect(p)!.State==Q.Phase.ReviewRequired&&a.Stop.IsCancellationRequested,"partial admission requires review after ack");
        Check(c.Inspect(p)!.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Acknowledged&&c.TryBegin(p,Fresh,LeaseTime)==null,"partial ack retained, no automatic retry");
        Release(a);Check(c.Dismiss(p),"dismiss partial");
        p=Approved(c);Check(c.TryBegin(p,Fresh with{Peer=Peer with{RemotePort=53318}},LeaseTime)==null&&c.Inspect(p)!.State==Q.Phase.ReviewRequired,"wrong wire scope mismatch");
        Check(c.Dismiss(p),"dismiss wrong scope");
        p=Approved(c);Check(c.TryBegin(p,Fresh with{Facts=changedFacts},LeaseTime)==null&&c.Inspect(p)!.State==Q.Phase.ReviewRequired,"changed staged identity before claim");
                Check(c.Dismiss(p),"dismiss stale claim");
        p=Approved(c);a=Begin(c,p);Check(c.RevalidateActive(a,Fresh),"fresh active watcher check");
        Check(!c.RevalidateActive(a,Fresh with{Facts=changedFacts})&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.ReviewRequired,"watcher cancels without waiting for next request");
        Release(a);Check(c.Dismiss(p),"dismiss watcher revoked");
        p=Approved(c);a=Begin(c,p);Check(c.BeginPrepare(a,Fresh with{Facts=changedFacts})==null&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.ReviewRequired,"stale source before metadata request");
        Release(a);Check(c.Dismiss(p),"dismiss stale prep");
        p=Approved(c);a=Begin(c,p);prep=Prepare(c,a);
        Check(!c.ApplyPrepare(a,prep,Fresh with{Scope=Scope with{NetworkId="22222222-2222-3333-4444-555555555556"}},200,Admission(Id1))&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.ReviewRequired,"network change revokes before admission");
        Release(a);Check(c.Dismiss(p),"dismiss route change");
        p=Approved(c);a=Begin(c,p);prep=Prepare(c,a);Check(c.ApplyPrepare(a,prep,Fresh,200,Admission(Id1,Id2)),"admission");
        Check(c.BeginUpload(a,Id1,Fresh with{Facts=changedFacts})==null&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.ReviewRequired,"fresh facts before payload");
        Release(a);Check(c.Dismiss(p),"dismiss stale payload");
        p=Approved(c);a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        var routeOld=a;var routeChanged=Fresh with{Scope=Scope with{NetworkId="22222222-2222-3333-4444-555555555556"}};
        Check(!c.RevalidateActive(a,routeChanged)&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Uncertain,"route change cancels in-flight upload, preserves uncertainty");
        Check(!c.Dismiss(p)&&c.Propose(Manifest,Scope,Origin,LongLife)==null,"terminal route-changed batch retained while exact old transport drains");
        Check(c.TryBegin(p,Fresh,LeaseTime)==null,"fresh route cannot overlap old route transport drain");
        Release(routeOld);Check(c.Dismiss(p),"dismiss route-changed terminal only after release");p=Approved(c);a=Begin(c,p);Check(!c.CompleteUpload(routeOld,u,Fresh,200,3,Hash),"late old route ack cannot revive or affect new claim");
        Check(c.Cancel(p),"cancel replacement route claim");Release(a);Check(c.Dismiss(p),"dismiss replacement route claim");
        p=Approved(c);a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        Check(!c.CompleteUpload(a,u,Fresh,200,3,Sender)&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Uncertain,"wrong body hash uncertain, no retry");
        Release(a);Check(c.TryBegin(p,Fresh,LeaseTime)==null&&c.Dismiss(p),"ambiguous terminal");
        p=Approved(c);a=Begin(c,p);u=Admit(c,a,Id1,Id2);
                var callback=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var registered=a.Stop.Register(()=>callback.TrySetResult(c.Inspect(p)!.State==Q.Phase.Cancelled)))
        {
            Check(c.Cancel(p)&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.Cancelled&&c.Inspect(p)!.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Uncertain,"cancel active upload immediately");
            Check(callback.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(),"cancellation callback reenters coordinator without lock deadlock");
        }
        var old=a;Check(!c.CompleteUpload(a,u,Fresh,200,3,Hash)&&!c.Dismiss(p),"late ack rejected and terminal retained after cancellation");
        Check(c.Propose(Manifest,Scope,Origin,LongLife)==null&&c.TryBegin(p,Fresh,LeaseTime)==null,"same batch cannot be reproposed while cancelled transport drains");
        first.Dispose();Check(c.TryBegin(p,Fresh,LeaseTime)==null,"old release cannot unblock unrelated draining transport");
        Release(old);Check(c.Dismiss(p),"cancelled terminal dismiss after drain");p=Approved(c);a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        // A release call made while cancellation callbacks are still
        // unwinding is not completed until those callbacks actually finish.
        using(var entered=new ManualResetEventSlim())using(var resume=new ManualResetEventSlim())
        using(var registration=a.Stop.Register(()=>{entered.Set();if(!resume.Wait(TimeSpan.FromSeconds(2)))throw new TimeoutException();}))
        {
            Check(c.RevokePhone(Pin)==1&&a.Stop.IsCancellationRequested&&entered.Wait(TimeSpan.FromSeconds(2)),"revocation starts held callback without blocking coordinator");
            var held=a;var drainingSnapshot=c.Inspect(p)!;Check(!c.Dismiss(p)&&!c.Dismiss(p,drainingSnapshot.Revision,p.QueueOffer.Nonce,Scope),"no terminal dismiss while callback drains");held.Dispose();
            try{Check(!held.ReleaseCompleted.IsCompleted&&c.TryBegin(p,Fresh,LeaseTime)==null&&!c.Dismiss(p),"explicit release waits for callback completion before next claim or dismiss");}
            finally{resume.Set();}
            held.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            var releasedSnapshot=c.Inspect(p)!;Check(releasedSnapshot.Revision>drainingSnapshot.Revision&&!c.Dismiss(p,drainingSnapshot.Revision,p.QueueOffer.Nonce,Scope)&&
                c.Dismiss(p,releasedSnapshot.Revision,p.QueueOffer.Nonce,Scope),"release refreshes exact terminal revision before dismissal");p=Approved(c);
        }
        a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        Check(c.RevokePhone(Pin)==1&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.Revoked,"pin revoke cancels active token");
        Check(!c.CompleteUpload(a,u,Fresh,200,3,Hash)&&!c.Dismiss(p),"late ack after revoke, no premature dismissal");
        old.Dispose();Check(!c.Dismiss(p)&&c.TryBegin(p,Fresh,LeaseTime)==null,"stale released token does not unblock newer revoked drain");
        Release(a);Check(c.Dismiss(p),"revoked terminal dismissed after exact drain");p=Approved(c,TimeSpan.FromSeconds(3));a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        clock.Advance(TimeSpan.FromSeconds(3));Check(a.Stop.IsCancellationRequested,"queue expiry timer cancellation without inspection");
        Check(c.Inspect(p)!.State==Q.Phase.Expired&&c.Inspect(p)!.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Uncertain&&!c.CompleteUpload(a,u,Fresh,200,3,Hash)&&!c.Dismiss(p),"expired claim invalidated, terminal retained");Release(a);Check(c.Dismiss(p),"expired terminal dismissed after release");
        p=Approved(c);a=Begin(c,p,TimeSpan.FromSeconds(3));clock.Advance(TimeSpan.FromSeconds(3));
        Check(a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.ReviewRequired&&c.TryBegin(p,Fresh,LeaseTime)==null,"wire lease expiry conservative review, no automatic retry");
        Release(a);Check(c.Dismiss(p),"dismiss expired wire attempt");
        p=Approved(c);a=Begin(c,p);c.Dispose();Check(a.Stop.IsCancellationRequested&&c.TryBegin(p,Fresh,LeaseTime)==null,"dispose cancels token and all claims");Release(a);
        Console.WriteLine($"PASS {checks} pure deferred coordinator checks. Synthetic timer/facts/peer only; no file/network/persistence/UI operations.");
    }
}
