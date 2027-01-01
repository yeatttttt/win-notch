using Q = WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using static WinNotch.Integration.Connect.DeferredPhoneSendQueue;
sealed class Clock : TimeProvider
{
    long now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => now;
    internal void Advance(TimeSpan span) => now += span.Ticks;
}
static class Program
{
    static int checks;
    static readonly string Pin = new('A',64), Hash = new('B',64);
    static readonly string[] Ids = ["a","b"];
    static readonly VerifiedScope Scope = new("22222222-2222-3333-4444-555555555555","11111111-2222-3333-4444-555555555555","192.168.1.5",24,"192.168.1.9",53317,Pin);
    static void Check(bool yes,string name)
    { if(!yes)throw new Exception(name);checks++; }
    static Offer New(Q q, TimeSpan? life=null,long bytes=4)
       => q.Propose(Scope,Hash,bytes,Ids,life??MaximumLifetime)??throw new Exception("proposal");
    static Offer Ready(Q q)
    {var offer=New(q);Check(q.Approve(offer,Scope,Hash,Ids),"approve");return offer;}
    static Attempt Begin(Q q,Offer offer)
       => q.TryBegin(offer,Scope,Hash,Ids)??throw new Exception("attempt");
    static void ExactActions()
    {
        var clock=new Clock();var q=new Q(clock);var a=New(q,bytes:MaximumCachedBytes);
        var waiting=q.Inspect(a)!;
        Check(waiting.Revision==0&&!q.Dismiss(a,waiting.Revision,a.Nonce,Scope),"no active/awaiting-consent eviction");
        Check(q.Approve(a,Scope,Hash,Ids),"explicit approval for action fixture");
        var queued=q.Inspect(a)!;
        Check(queued.Revision>waiting.Revision&&!q.Cancel(a,waiting.Revision,a.Nonce,Scope),"stale consent revision cannot cancel");
        Check(!q.Cancel(a,queued.Revision,Guid.NewGuid(),Scope)&&!q.Cancel(a,queued.Revision,a.Nonce,Scope with{PhoneDerSha256=Hash})&&
            !q.Cancel(a,long.MaxValue,a.Nonce,Scope)&&!q.Cancel(a,-1,a.Nonce,Scope),"wrong exact id/scope or invalid revision refused");
        var attempt=Begin(q,a);var attempting=q.Inspect(a)!;
        Check(attempting.Revision>queued.Revision&&!q.Cancel(a,queued.Revision,a.Nonce,Scope),"active attempt revision not stale queued");
        Check(q.MarkRequestStarted(attempt,Scope,Hash,Ids)&&q.Inspect(a)!.Revision>attempting.Revision,"request boundary advances revision");
        var beforeUpload=q.Inspect(a)!;var u=q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!;var uploading=q.Inspect(a)!;
        Check(uploading.Revision>beforeUpload.Revision&&!q.Cancel(a,beforeUpload.Revision,a.Nonce,Scope)&&
            !q.Dismiss(a,uploading.Revision,a.Nonce,Scope),"stale or in-flight dismiss cannot free ledger");
        Check(q.Cancel(a,uploading.Revision,a.Nonce,Scope),"exact current revision cancel");
        var terminal=q.Inspect(a)!;
        Check(terminal.Revision>uploading.Revision&&terminal.State==Phase.Cancelled&&terminal.Items[0].State==ItemState.Uncertain&&
            !q.CompleteUpload(attempt,u,200,true)&&q.TryBegin(a,Scope,Hash,Ids)==null,"cancel remains ambiguous terminal, no ACK/retry");
        Check(!q.Dismiss(a,uploading.Revision,a.Nonce,Scope)&&!q.Dismiss(a,terminal.Revision,Guid.NewGuid(),Scope)&&
            !q.Dismiss(a,terminal.Revision,a.Nonce,Scope with{RemoteAddress="192.168.1.10"}),"stale or wrong terminal action refused");
        Check(q.Propose(Scope,Hash,1,Ids,MaximumLifetime)==null,"terminal byte capacity retained pending explicit dismissal");
        Check(q.Dismiss(a,terminal.Revision,a.Nonce,Scope)&&!q.Dismiss(a,terminal.Revision,a.Nonce,Scope)&&
            !q.Cancel(a,terminal.Revision,a.Nonce,Scope),"exact terminal dismissal once; replay rejected");
        var replacement=New(q,bytes:1);
        Check(replacement.Nonce!=a.Nonce&&q.Inspect(replacement)!.State==Phase.WaitingConsent&&
            !q.Cancel(replacement,terminal.Revision,a.Nonce,Scope)&&!q.Dismiss(replacement,terminal.Revision,a.Nonce,Scope)&&
            q.TryBegin(replacement,Scope,Hash,Ids)==null,"released capacity does not inherit approval or permit");
        // Entry count is also retained until exact terminal dismissal.
        var q2=new Q(clock);var entries=Enumerable.Range(0,MaximumEntries).Select(_=>New(q2,bytes:0)).ToArray();
        foreach(var entry in entries)Check(q2.Cancel(entry,q2.Inspect(entry)!.Revision,entry.Nonce,Scope),"terminal exact cancel");
        Check(q2.Propose(Scope,Hash,0,Ids,MaximumLifetime)==null,"terminal entries still count against capacity");
        var first=entries[0];var snapshot=q2.Inspect(first)!;
        Check(q2.Dismiss(first,snapshot.Revision,first.Nonce,Scope)&&q2.Propose(Scope,Hash,0,Ids,MaximumLifetime)!=null,
            "one exact terminal dismissal frees one entry without auto send");
    }
    static void Main()
    {
        OwnedCacheReservationChecks.Run(Check);
        ExactActions();
        var clock=new Clock(); var q=new Q(clock); var a=New(q);
        Check(q.Inspect(a)!.State==Phase.WaitingConsent,"wait explicit");
        Check(q.TryBegin(a,Scope,Hash,Ids)==null,"not approved");
        Check(!q.Approve(a,Scope,Pin,Ids),"wrong digest");
        Check(!q.Approve(a,Scope,Hash,["b"]),"wrong selection");
        Check(!q.Approve(a,Scope,Hash,["a","a"]),"dup selection");
        Check(!q.Approve(a,Scope with {PhoneDerSha256=Hash},Hash,Ids),"wrong pin");
        var forged=new Offer(Scope,Hash,4,Ids);
        Check(!q.Approve(forged,Scope,Hash,Ids),"foreign offer");
        Check(new Q(clock).TryBegin(a,Scope,Hash,Ids)==null,"foreign queue");
        Check(q.Approve(a,Scope,Hash,["b","a"]),"canonical selection");
        Check(!q.Approve(a,Scope,Hash,Ids),"approval replay");
        var attempt=Begin(q,a);
        Check(q.TryBegin(a,Scope,Hash,Ids)==null,"duplicate active");
        Check(q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)==null,"before request");
        Check(q.PreRequestFailure(attempt),"safe pre-request");
        Check(!q.PreRequestFailure(attempt),"old attempt replay");
        Check(q.TryBegin(a,Scope,Hash,Ids)==null,"retry delay");
        clock.Advance(RetryDelay); attempt=Begin(q,a);
        Check(q.PreRequestFailure(attempt),"second failure");
        clock.Advance(RetryDelay); attempt=Begin(q,a);
        Check(q.PreRequestFailure(attempt),"third failure");
        Check(q.Inspect(a)!.State==Phase.ReviewRequired,"cap terminal");
        clock.Advance(RetryDelay);Check(q.TryBegin(a,Scope,Hash,Ids)==null,"cap no retry");
        Check(q.Dismiss(a),"dismiss terminal");
        Check(!q.Approve(a,Scope,Hash,Ids),"dismiss replay");
        foreach(var changed in new[]{
            Scope with {PhoneDerSha256=Hash},Scope with {RemoteAddress="192.168.1.10"},
            Scope with {RemotePort=53318},Scope with {LocalAddress="192.168.1.6"},
            Scope with {NetworkId="22222222-2222-3333-4444-555555555556"},Scope with {PrefixLength=25},Scope with {InterfaceId="11111111-2222-3333-4444-555555555556"}})
        {
            a=Ready(q);Check(q.TryBegin(a,changed,Hash,Ids)==null,"stale route/pin");
            Check(q.Inspect(a)!.State==Phase.ReviewRequired,"no auto-retarget");
            Check(q.Dismiss(a),"dismiss stale");
        }
        foreach(var stale in new[]{(Pin,Ids),(Hash,new[]{"a"}),(Hash,new[]{"a","a"})})
        {a=Ready(q);Check(q.TryBegin(a,Scope,stale.Item1,stale.Item2)==null,"stale manifest");Check(q.Dismiss(a),"dismiss manifest");}
        a=Ready(q); attempt=Begin(q,a);
        Check(q.MarkRequestStarted(attempt,Scope,Hash,Ids),"request boundary");
        Check(!q.MarkRequestStarted(attempt,Scope,Hash,Ids),"request replay");
        Check(!q.PreRequestFailure(attempt),"no retry after request");
        Check(q.MarkUploadPermitIssued(attempt,"x",Scope,Hash,Ids)==null,"foreign id");
        var upload=q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!;
        Check(upload!=null,"permit boundary");
        Check(q.MarkUploadPermitIssued(attempt,"b",Scope,Hash,Ids)==null,"one in flight");
        Check(!q.CompleteUpload(attempt,new UploadBoundary("a"),200,true),"foreign upload");
        Check(q.CompleteUpload(attempt,upload!,200,true),"first ack");
        Check(!q.CompleteUpload(attempt,upload!,200,true),"ack replay");
        Check(q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)==null,"no duplicate upload");
        var next=q.MarkUploadPermitIssued(attempt,"b",Scope,Hash,Ids)!;
        Check(!q.CompleteUpload(attempt,next,500,true),"500 ambiguous");
        var snap=q.Inspect(a)!;
        Check(snap.State==Phase.ReviewRequired && snap.Items[0].State==ItemState.Acknowledged &&
            snap.Items[1].State==ItemState.Uncertain,"partial acknowledged preserved");
        Check(q.TryBegin(a,Scope,Hash,Ids)==null,"no ambiguous retry");
        Check(q.Dismiss(a),"dismiss partial");
        foreach(int status in new[]{0,204,400,403,429,500,503,600})
        {
            a=Ready(q);attempt=Begin(q,a);q.MarkRequestStarted(attempt,Scope,Hash,Ids);upload=q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!;
            Check(!q.CompleteUpload(attempt,upload,status,true),"non-200");
            Check(q.Inspect(a)!.Items[0].State==ItemState.Uncertain,"non-200 uncertain");
            q.Dismiss(a);
        }
        a=Ready(q);attempt=Begin(q,a);q.MarkRequestStarted(attempt,Scope,Hash,Ids);upload=q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!;
        Check(!q.CompleteUpload(attempt,upload,200,false),"unverified body");
        Check(q.Inspect(a)!.Items[0].State==ItemState.Uncertain,"lost evidence uncertain");q.Dismiss(a);
        a=Ready(q);attempt=Begin(q,a);q.MarkRequestStarted(attempt,Scope,Hash,Ids);
        Check(q.EndAttempt(attempt),"request failed before upload");
        Check(q.Inspect(a)!.Items.All(i=>i.State==ItemState.Pending),"no false ack");
        Check(q.TryBegin(a,Scope,Hash,Ids)==null,"remote prompt may exist");q.Dismiss(a);
        a=Ready(q);attempt=Begin(q,a);q.MarkRequestStarted(attempt,Scope,Hash,Ids);upload=q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!;
        Check(q.Cancel(a),"active cancel");Check(q.Inspect(a)!.Items[0].State==ItemState.Uncertain,"cancel ambiguous");
        Check(!q.CompleteUpload(attempt,upload,200,true),"late callback canceled");q.Dismiss(a);
        a=Ready(q);attempt=Begin(q,a);q.MarkRequestStarted(attempt,Scope,Hash,Ids);
        Check(q.MarkUploadPermitIssued(attempt,"a",Scope with {NetworkId=Guid.NewGuid().ToString()},Hash,Ids)==null,"changed network before upload");
        Check(q.Inspect(a)!.State==Phase.ReviewRequired,"stale before upload terminal");q.Dismiss(a);
        a=Ready(q);attempt=Begin(q,a);
        Check(!q.MarkRequestStarted(attempt,Scope,Pin,Ids),"stale cache before prepare");
        Check(q.Inspect(a)!.State==Phase.ReviewRequired,"stale prepare terminal");q.Dismiss(a);
        a=Ready(q);var b=Ready(q);attempt=Begin(q,a);
        Check(q.TryBegin(b,Scope,Hash,Ids)==null,"global serial");
        Check(q.RevokePhone(Hash)==0,"other pin revoke");
        Check(q.RevokePhone(Pin)==2,"all exact pin revoked");
        Check(q.Inspect(a)!.State==Phase.Revoked&&q.Inspect(b)!.State==Phase.Revoked,"revocation state");
        Check(q.RevokePhone(Pin)==0,"revocation idempotent");
        q.Dismiss(a);q.Dismiss(b);
        a=New(q,TimeSpan.FromSeconds(1));clock.Advance(TimeSpan.FromSeconds(1));
        Check(!q.Approve(a,Scope,Hash,Ids),"expiry before consent");q.Dismiss(a);
        a=New(q,TimeSpan.FromSeconds(1));q.Approve(a,Scope,Hash,Ids);attempt=Begin(q,a);
        q.MarkRequestStarted(attempt,Scope,Hash,Ids);upload=q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!;
        clock.Advance(TimeSpan.FromSeconds(1));
        Check(q.Inspect(a)!.State==Phase.Expired&&q.Inspect(a)!.Items[0].State==ItemState.Uncertain,"inflight expiry");
        Check(!q.CompleteUpload(attempt,upload,200,true),"expired callback");q.Dismiss(a);
        a=Ready(q);attempt=Begin(q,a);q.MarkRequestStarted(attempt,Scope,Hash,Ids);
        Check(q.CompleteUpload(attempt,q.MarkUploadPermitIssued(attempt,"a",Scope,Hash,Ids)!,200,true),"first ack");
        Check(q.CompleteUpload(attempt,q.MarkUploadPermitIssued(attempt,"b",Scope,Hash,Ids)!,200,true),"second ack");
        Check(q.Inspect(a)!.State==Phase.Acknowledged,"all acknowledged");
        Check(!q.Cancel(a),"terminal immutable");q.Dismiss(a);
        var list=new[]{"a","b"};a=q.Propose(Scope,Hash,1,list,MaximumLifetime)!;list[0]="x";
        Check(a.SelectedIds.SequenceEqual(Ids),"immutable selection");
        Check(!q.Dismiss(a),"no active evict");q.Cancel(a);q.Dismiss(a);
        for(int i=0;i<MaximumEntries;i++)Check(New(q,bytes:0)!=null,"entry cap fill");
        Check(q.Propose(Scope,Hash,0,Ids,MaximumLifetime)==null,"entry cap");
        q=new Q(clock);a=New(q,bytes:MaximumCachedBytes);
        Check(q.Propose(Scope,Hash,1,Ids,MaximumLifetime)==null,"aggregate byte cap");
        q.Cancel(a);Check(q.Propose(Scope,Hash,1,Ids,MaximumLifetime)==null,"terminal metadata retained");
        q.Dismiss(a);Check(q.Propose(Scope,Hash,1,Ids,MaximumLifetime)!=null,"explicit release ledger");
        foreach(var invalid in new[]{Scope with{RemoteAddress="8.8.8.8"},Scope with{RemoteAddress="192.168.2.9"},
            Scope with{RemoteAddress="192.168.1.255"},Scope with{RemoteAddress=Scope.LocalAddress},
            Scope with{RemoteAddress="192.168.1.0"},Scope with{PhoneDerSha256=Pin.ToLowerInvariant()},
            Scope with{RemotePort=0},Scope with{InterfaceId=Guid.Empty.ToString()},Scope with{PrefixLength=0}})
            Check(q.Propose(invalid,Hash,1,Ids,MaximumLifetime)==null,"invalid scope");
        Check(q.Propose(Scope,Hash,-1,Ids,MaximumLifetime)==null,"negative bytes");
        Check(q.Propose(Scope,Hash,MaximumCachedBytes+1,Ids,MaximumLifetime)==null,"oversize");
        Check(q.Propose(Scope,Hash,1,Ids,MaximumLifetime+TimeSpan.FromSeconds(1))==null,"ttl cap");
        Check(q.Propose(Scope,Hash,1,Ids,TimeSpan.Zero)==null,"zero ttl");
        Check(q.Propose(Scope,"bad",1,Ids,MaximumLifetime)==null,"bad digest");
        Check(q.Propose(Scope,Hash,1,Array.Empty<string>(),MaximumLifetime)==null,"empty ids");
        Check(q.Propose(Scope,Hash,1,["a","a"],MaximumLifetime)==null,"duplicate ids");
        Check(q.Propose(Scope,Hash,1,["../x"],MaximumLifetime)==null,"bad id");
        Check(q.Propose(Scope,Hash,1,Enumerable.Range(0,17).Select(x=>x.ToString()).ToArray(),MaximumLifetime)==null,"too many ids");
        Console.WriteLine($"PASS {checks} deferred queue policy checks");
    }
}
