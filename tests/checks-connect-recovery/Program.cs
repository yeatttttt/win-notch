using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using C=WinNotch.Integration.Connect.DeferredSendCoordinator;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using R=WinNotch.Integration.Connect.DeferredQueueRecovery;

sealed class Clock:TimeProvider
{
    long ticks;public override long TimestampFrequency=>TimeSpan.TicksPerSecond;public override long GetTimestamp()=>ticks;
    public void Advance(TimeSpan span)=>ticks+=span.Ticks;
    // Pure test: no actual timer or scheduler is ever installed.
    public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)=>new Timer();
    sealed class Timer:ITimer{public bool Change(TimeSpan a,TimeSpan b)=>true;public void Dispose(){}public ValueTask DisposeAsync()=>ValueTask.CompletedTask;}
}
static class Program
{
    static int checks;
    static readonly List<C> Owners=new();
    static readonly string Pin=new('A',64),Hash=new('B',64);
    static readonly Q.VerifiedScope Scope=new("22222222-2222-3333-4444-555555555555","11111111-2222-3333-4444-555555555555","192.168.1.5",24,"192.168.1.9",53317,Pin);
    static readonly C.Origin Origin=new(Guid.NewGuid(),1);
    const string Root=@"C:\Synthetic\Shelf",Path1=@"C:\Synthetic\Shelf\private-fixture.txt";
    static void Check(bool ok,string detail){if(!ok)throw new Exception(detail);checks++;}
    static void Reject(Action work,string detail){try{work();}catch(InvalidDataException){checks++;return;}throw new Exception(detail);}
    static M.Facts Facts(Guid batch,long bytes=3)=>new(batch,M.StageKind.Shelf,Root,Path1,true,true,true,true,true,1,new(9,99,0),new(9,1,0),bytes,Hash);
    static M.Manifest Manifest(M.Facts facts)=>M.Create(facts.BatchId,facts.Kind,facts.Root,[facts.Path],_=>facts);
    static R.QueuedRecord Capture(M.Facts fact,Q.VerifiedScope? scope=null)
    {var c=new C(new Clock());Owners.Add(c);var m=Manifest(fact);var s=scope??Scope;var p=c.Propose(m,s,Origin,TimeSpan.FromMinutes(3))!;Check(c.Approve(p,m,Origin,s,[fact]),"explicit approved fixture");return R.QueuedRecord.Capture(c,p)??throw new Exception("capture");}
    static byte[] Bytes(JsonNode node)=>Encoding.UTF8.GetBytes(node.ToJsonString());
    static void Main()
    {
        var clock=new Clock();using var c=new C(clock);var fact=Facts(Guid.NewGuid());var m=Manifest(fact);var p=c.Propose(m,Scope,Origin,TimeSpan.FromSeconds(5))!;
        Check(R.QueuedRecord.Capture(c,p)==null,"unapproved offer never durable");Check(c.Approve(p,m,Origin,Scope,[fact]),"explicit queue approval");
        var record=R.QueuedRecord.Capture(c,p)??throw new Exception("capture refused");Check(true,"exact queued captured");using var unrelated=new C(clock);Check(R.QueuedRecord.Capture(unrelated,p)==null,"foreign coordinator cannot capture");
        byte[] encoded=R.Encode([record!]);Check(encoded.SequenceEqual(R.Encode([record!]))&&encoded.Length<R.MaximumRecordBytes,"canonical bounded encoding");
        string text=Encoding.UTF8.GetString(encoded);
        foreach(string forbidden in new[]{"Synthetic","private-fixture","192.168.1.",Scope.NetworkId,Scope.InterfaceId,"token","credential","timestamp","absolute","expires","leaseId"})Check(!text.Contains(forbidden,StringComparison.OrdinalIgnoreCase),"private refs/absolute clock/credentials omitted");
        var review=R.Decode(encoded);var item=review.Items.Single();Check(item.State==R.ReviewState.NeedsConfirmation&&review.MatchesCurrentForReview(item,m,Scope),"restart matching evidence still needs confirmation");
        Check(R.Decode(encoded).Items.Single().State==R.ReviewState.NeedsConfirmation,"replayed disk bytes never auto authorize");
        Check(!review.MatchesCurrentForReview(R.Decode(encoded).Items.Single(),m,Scope),"foreign/replayed review reference rejected");
        Check(!review.MatchesCurrentForReview(item,Manifest(fact with{Identity=new(9,2,0)}),Scope)&&!review.MatchesCurrentForReview(item,m,Scope with{RemoteAddress="192.168.1.10"})&&!review.MatchesCurrentForReview(item,m,Scope with{PhoneDerSha256=Hash}),"changed staged identity/route/peer mismatch");
        Check(review.Dismiss(item)&&!review.Dismiss(item)&&!review.MatchesCurrentForReview(item,m,Scope),"cancel review exact reference invalidated, metadata only");
        clock.Advance(TimeSpan.FromSeconds(5));Check(R.QueuedRecord.Capture(c,p)==null,"expired live queue no new capture");
        Check(R.Decode(encoded).Items.Single().State==R.ReviewState.NeedsConfirmation,"old persisted record has no surviving lease even after expiry");
        Reject(()=>R.Encode([record]),"capture cannot be encoded after live expiry");
        var p2=c.Propose(m,Scope,Origin,TimeSpan.FromMinutes(1));Check(p2==null,"retained batch can't duplicate");Check(c.Dismiss(p),"dismiss old expired live batch");
        p=c.Propose(m,Scope,Origin,TimeSpan.FromMinutes(1))!;Check(c.Approve(p,m,Origin,Scope,[fact]),"approve before cancel");var cancelledRecord=R.QueuedRecord.Capture(c,p)!;Check(c.Cancel(p)&&R.QueuedRecord.Capture(c,p)==null,"cancelled live queue cannot capture");Reject(()=>R.Encode([cancelledRecord]),"cancelled captured record cannot encode");Check(c.Dismiss(p),"dismiss cancelled");
        p=c.Propose(m,Scope,Origin,TimeSpan.FromMinutes(1))!;Check(c.Approve(p,m,Origin,Scope,[fact]),"new explicit queue");
        var peer=new WinNotch.Integration.Connect.PhoneSendProtocol.PeerScope(new string('C',64),Scope.InterfaceId,Scope.LocalAddress,Scope.PrefixLength,Scope.RemoteAddress,Scope.RemotePort,Pin,"fixture",Hash,53317);
        var attempt=c.TryBegin(p,new C.Fresh(Scope,peer,[fact]),TimeSpan.FromSeconds(10))??throw new Exception("claim refused");Check(R.QueuedRecord.Capture(c,p)==null,"in-flight claim never captured");
        Check(c.BeginPrepare(attempt!,new C.Fresh(Scope,peer,[fact]))!=null&&c.EndAttempt(attempt)&&R.QueuedRecord.Capture(c,p)==null,"potentially ambiguous request never captured");attempt.Dispose();attempt.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        // Strict parse and aggregate quotas; all fixtures are synthetic JSON.
        Reject(()=>R.Decode(Array.Empty<byte>()),"empty bytes");Reject(()=>R.Decode(new byte[R.MaximumRecordBytes+1]),"oversize input");Reject(()=>R.Decode(Encoding.UTF8.GetBytes("{")),"malformed JSON");
        var freshRecord=Capture(fact);Reject(()=>R.Encode([freshRecord,freshRecord]),"duplicate record replay");Reject(()=>R.Encode([freshRecord,Capture(fact)]),"same batch different nonce replay");
        foreach(var field in new[]{"manifestSha256","peerDerSha256","routeSha256","batchId","recordId","stageKind"})
        {var node=JsonNode.Parse(encoded)!;node["queued"]![0]![field]="invalid";Reject(()=>R.Decode(Bytes(node)),"invalid field "+field);}
        foreach(long bad in new[]{-1L,Q.MaximumCachedBytes+1}){var node=JsonNode.Parse(encoded)!;node["queued"]![0]!["cachedBytes"]=bad;Reject(()=>R.Decode(Bytes(node)),"byte bounds");}
        {var node=JsonNode.Parse(encoded)!;node["version"]=2;Reject(()=>R.Decode(Bytes(node)),"unknown version");}
        {var node=JsonNode.Parse(encoded)!;node["queued"]![0]!["selectedIds"]=new JsonArray("private-fixture.txt");Reject(()=>R.Decode(Bytes(node)),"raw filename/path ID forbidden");}
        {var node=JsonNode.Parse(encoded)!;node["queued"]![0]!["token"]="foreign";Reject(()=>R.Decode(Bytes(node)),"unknown sensitive field forbidden");}
        Reject(()=>R.Decode(Encoding.UTF8.GetBytes(text.Replace("\"version\":1","\"version\":1,\"version\":1"))),"duplicate field");
        {var node=JsonNode.Parse(encoded)!;var array=(JsonArray)node["queued"]!;array.Add(array[0]!.DeepClone());Reject(()=>R.Decode(Bytes(node)),"duplicate persisted reference");}
        var full=Enumerable.Range(0,Q.MaximumEntries).Select(_=>Capture(Facts(Guid.NewGuid(),Q.MaximumCachedBytes/Q.MaximumEntries))).ToArray();
        Check(R.Decode(R.Encode(full)).Items.Count==Q.MaximumEntries,"exact record/byte quota");
        Reject(()=>R.Encode(full.Append(freshRecord).ToArray()),"record cap");Reject(()=>R.Encode([full[0],Capture(Facts(Guid.NewGuid(),Q.MaximumCachedBytes))]),"total byte quota");
        {var node=JsonNode.Parse(R.Encode(full))!;node["queued"]![0]!["cachedBytes"]=Q.MaximumCachedBytes;Reject(()=>R.Decode(Bytes(node)),"decoded aggregate quota");}
        Check(R.Decode(R.Encode([])).Items.Count==0,"empty local catalog valid");
        foreach(var owner in Owners)owner.Dispose();
        Console.WriteLine($"PASS {checks} pure deferred recovery checks. Synthetic queued metadata only; no persistence/files/network or recovered authorization.");
    }
}
