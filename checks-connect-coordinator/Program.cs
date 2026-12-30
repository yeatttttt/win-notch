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
    readonly List<Timer> timers=new();
    public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
    public override long GetTimestamp()=>now;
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
    static void Main()
    {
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
        Check(c.Dismiss(p),"dismiss route-changed attempt metadata");p=Approved(c);
        Check(c.TryBegin(p,Fresh,LeaseTime)==null,"fresh route cannot overlap old route transport drain");
        Release(routeOld);a=Begin(c,p);Check(!c.CompleteUpload(routeOld,u,Fresh,200,3,Hash),"late old route ack cannot revive or affect new claim");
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
        var old=a;Check(!c.CompleteUpload(a,u,Fresh,200,3,Hash)&&c.Dismiss(p),"late ack rejected after cancellation");
        p=Approved(c);Check(c.TryBegin(p,Fresh,LeaseTime)==null,"new approved proposal cannot overlap cancelled transport drain");
        first.Dispose();Check(c.TryBegin(p,Fresh,LeaseTime)==null,"old release cannot unblock unrelated draining transport");
        Release(old);a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        // A release call made while cancellation callbacks are still
        // unwinding is not completed until those callbacks actually finish.
        using(var entered=new ManualResetEventSlim())using(var resume=new ManualResetEventSlim())
        using(var registration=a.Stop.Register(()=>{entered.Set();if(!resume.Wait(TimeSpan.FromSeconds(2)))throw new TimeoutException();}))
        {
            Check(c.RevokePhone(Pin)==1&&a.Stop.IsCancellationRequested&&entered.Wait(TimeSpan.FromSeconds(2)),"revocation starts held callback without blocking coordinator");
            var held=a;Check(c.Dismiss(p),"dismiss metadata while callback drains");p=Approved(c);held.Dispose();
            try{Check(!held.ReleaseCompleted.IsCompleted&&c.TryBegin(p,Fresh,LeaseTime)==null,"explicit release waits for callback completion before next claim");}
            finally{resume.Set();}
            held.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        Check(c.RevokePhone(Pin)==1&&a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.Revoked,"pin revoke cancels active token");
        Check(!c.CompleteUpload(a,u,Fresh,200,3,Hash)&&c.Dismiss(p),"late ack after revoke");
        p=Approved(c,TimeSpan.FromSeconds(3));old.Dispose();Check(c.TryBegin(p,Fresh,LeaseTime)==null,"stale released token does not unblock newer revoked drain");
        Release(a);a=Begin(c,p);u=Admit(c,a,Id1,Id2);
        clock.Advance(TimeSpan.FromSeconds(3));Check(a.Stop.IsCancellationRequested,"queue expiry timer cancellation without inspection");
        Check(c.Inspect(p)!.State==Q.Phase.Expired&&c.Inspect(p)!.Items.Single(i=>i.Id==Id1).State==Q.ItemState.Uncertain&&!c.CompleteUpload(a,u,Fresh,200,3,Hash)&&c.Dismiss(p),"expired claim invalidated");Release(a);
        p=Approved(c);a=Begin(c,p,TimeSpan.FromSeconds(3));clock.Advance(TimeSpan.FromSeconds(3));
        Check(a.Stop.IsCancellationRequested&&c.Inspect(p)!.State==Q.Phase.ReviewRequired&&c.TryBegin(p,Fresh,LeaseTime)==null,"wire lease expiry conservative review, no automatic retry");
        Release(a);Check(c.Dismiss(p),"dismiss expired wire attempt");
        p=Approved(c);a=Begin(c,p);c.Dispose();Check(a.Stop.IsCancellationRequested&&c.TryBegin(p,Fresh,LeaseTime)==null,"dispose cancels token and all claims");Release(a);
        Console.WriteLine($"PASS {checks} pure deferred coordinator checks. Synthetic timer/facts/peer only; no file/network/persistence/UI operations.");
    }
}
