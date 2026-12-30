using System.Text;
using System.Text.Json;
using WinNotch.Integration.Connect;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;
using Phase=WinNotch.Integration.Connect.PhoneSendProtocol.Phase;
using ItemState=WinNotch.Integration.Connect.PhoneSendProtocol.ItemState;

static class Program
{
    static int checks;
    static readonly Send.PeerScope Peer=new(new string('C',64),"2e690ac9-dbd4-43fd-ab91-c4622941e20f","192.168.10.2",24,"192.168.10.3",53317,new string('A',64),"Untrusted phone",new string('B',64),53317);
    static readonly Send.FileMetadata A=new("a","file.txt",4,"text/plain",new string('1',64));
    static readonly Send.FileMetadata B=new("b","photo.jpg",7,"image/jpeg",new string('2',64));
    static readonly Send.FileMetadata C=new("c","other.png",0,"image/png",new string('3',64));
    static void Check(bool success,string message){if(!success)throw new InvalidOperationException(message);checks++;}
    static bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
    sealed class Clock:TimeProvider
    {
        long tick;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>tick;
        internal void Advance(TimeSpan value)=>tick+=(long)value.TotalMilliseconds;
    }
    static Send Create(Clock? clock=null,Send.PeerScope? peer=null,IReadOnlyList<Send.FileMetadata>? files=null,TimeSpan? ttl=null)=>
        new(peer??Peer,files??[A,B,C],ttl??TimeSpan.FromSeconds(30),clock);
    static byte[] Body(string json)=>Encoding.UTF8.GetBytes(json);
    static byte[] Admission(params (string File,string Token)[] items)=>
        JsonSerializer.SerializeToUtf8Bytes(new{sessionId="session-1",files=items.ToDictionary(i=>i.File,i=>i.Token,StringComparer.Ordinal)});
    static Send.PreparePermit Prepare(Send gate,params string[] ids)
    {
        var approval=gate.Approve(gate.CurrentOffer,Peer,ids);Check(approval!=null,"exact local consent");
        var permit=gate.BeginPrepare(approval!,Peer);Check(permit!=null,"exact single-use prepare permit");return permit!;
    }
    static ItemState State(Send gate,string id)=>gate.State.Items.Single(i=>i.File.Id==id).State;
    static void Admit(Send gate,params (string File,string Token)[] files)
    {
        var permit=Prepare(gate,"a","b");Check(gate.ApplyPrepareResponse(permit,Peer,200,Admission(files)),"admission subset accepted");
    }
    static void ValidateInputs()
    {
        foreach(var peer in new[]{Peer with{LeaseId=""},Peer with{InterfaceId="wrong"},Peer with{InterfaceId=Guid.Empty.ToString()},
            Peer with{LocalAddress="127.0.0.1"},Peer with{LocalAddress="127.0.0.1",RemoteAddress="127.0.0.1",PrefixLength=32,RemotePort=12345},Peer with{RemoteAddress="8.8.8.8"},Peer with{RemoteAddress="192.168.11.3"},
            Peer with{RemoteAddress=Peer.LocalAddress},Peer with{RemoteAddress="192.168.10.0"},Peer with{RemoteAddress="192.168.10.255"},
            Peer with{RemoteAddress="192.168.010.3"},Peer with{RemoteAddress="::1"},Peer with{PrefixLength=31},Peer with{PrefixLength=7},
            Peer with{RemotePort=0},Peer with{RemotePort=443},Peer with{SenderPort=0},Peer with{SenderPort=443},Peer with{RemoteFingerprint="x"},Peer with{SenderFingerprint=Peer.RemoteFingerprint},
            Peer with{RemoteAlias="bad\nname"},Peer with{RemoteAlias="name\u202e"},Peer with{LocalAddress="172.20.1.1",RemoteAddress="172.20.1.2",PrefixLength=8}})
            Check(Refused(()=>Create(peer:peer)),"invalid peer scope rejected");
        foreach(var file in new[]{A with{Id="bad&query"},A with{Id=""},A with{Id="a?b"},A with{Name="../secret"},A with{Name="C:\\secret"},
            A with{Name="file:stream"},A with{Name="CON.txt"},A with{Name="NUL"},A with{Name="COM\u00b9.txt"},A with{Name="LPT4"},
            A with{Name="file."},A with{Name="file "},A with{Name="bad\u202e.txt"},A with{Name="bad\ud800"},A with{Name=new string('x',256)},
            A with{Name=""},A with{MediaType="text/plain\r\nX:"},A with{MediaType="text//plain"},A with{Bytes=-1},
            A with{Bytes=Send.MaximumFileBytes+1},A with{Sha256="bad"}})
            Check(Refused(()=>Create(files:[file])),"invalid file metadata rejected");
        Check(Refused(()=>Create(files:[])),"empty batch refused");Check(Refused(()=>Create(files:[A,A])),"duplicate ids refused");
        Check(Refused(()=>Create(files:Enumerable.Range(0,17).Select(i=>A with{Id="id-"+i}).ToArray())),"count bound");
        Check(Refused(()=>Create(files:[A with{Bytes=Send.MaximumFileBytes},B with{Bytes=Send.MaximumFileBytes},C with{Bytes=1}])),"aggregate bytes bound");
        Check(Refused(()=>Create(ttl:TimeSpan.Zero))&&Refused(()=>Create(ttl:Send.MaximumLifetime+TimeSpan.FromMilliseconds(1))),"lease bound");
        var valid=Create(files:[A with{Name="写真😀.txt",Bytes=0},B with{Bytes=Send.MaximumFileBytes},C with{Bytes=Send.MaximumFileBytes}]);
        Check(valid.CurrentOffer.Files.Count==3,"Unicode safe names and bounded files allowed");
    }
    static void ConsentAndSubset()
    {
        var backing=new[]{A,B,C};var gate=Create(files:backing);backing[0]=A with{Name="changed.txt"};
        Check(gate.CurrentOffer.Files[0].Name==A.Name,"immutable offer manifest copied");
        var foreign=Create();Check(gate.Approve(foreign.CurrentOffer,Peer,["a"])==null,"foreign offer not accepted");
        Check(gate.Approve(gate.CurrentOffer,Peer,["missing"])==null&&gate.Approve(gate.CurrentOffer,Peer,["a","a"])==null&&
            gate.Approve(gate.CurrentOffer,Peer,[])==null&&gate.State.State==Phase.WaitingConsent,"explicit valid subset required");
        Check(gate.BeginPrepare(new Send.Approval(),Peer)==null&&gate.BeginUpload("a",Peer)==null,"no prepare/upload before consent");
        var selection=new[]{"a","b"};var approved=gate.Approve(gate.CurrentOffer,Peer,selection)!;selection[0]="c";
        Check(approved!=null&&gate.Approve(gate.CurrentOffer,Peer,["c"])==null,"consent cannot expand or repeat");
        Check(gate.BeginPrepare(new Send.Approval(),Peer)==null,"forged approval rejected");
        var permit=gate.BeginPrepare(approved!,Peer)!;
        Check(permit!=null&&gate.BeginPrepare(approved!,Peer)==null,"one-use consent");
        using(var json=JsonDocument.Parse(permit!.Json))
        {
            var info=json.RootElement.GetProperty("info");var files=json.RootElement.GetProperty("files");
            Check(info.GetProperty("protocol").GetString()=="https"&&info.GetProperty("fingerprint").GetString()==Peer.SenderFingerprint&&
                info.GetProperty("port").GetInt32()==53317&&!info.GetProperty("download").GetBoolean(),"bounded native sender metadata");
            Check(files.EnumerateObject().Count()==2&&files.TryGetProperty("a",out var a)&&a.GetProperty("sha256").GetString()==A.Sha256&&
                !a.TryGetProperty("preview",out _)&&!a.TryGetProperty("metadata",out _)&&!files.TryGetProperty("c",out _),"only selected metadata, no previews/source paths");
        }
        Check(!gate.ApplyPrepareResponse(new Send.PreparePermit(Peer,permit.Json),Peer,200,Admission(("a","t"))),"foreign prepare permit refused");
        Check(gate.ApplyPrepareResponse(permit,Peer,200,Admission(("a","token-1"))),"receiver partial admission");
        Check(!gate.ApplyPrepareResponse(permit,Peer,200,Admission(("b","token-2")))&&gate.BeginUpload("b",Peer)==null&&gate.BeginUpload("c",Peer)==null,"no replay or rejected file upload");
        var upload=gate.BeginUpload("a",Peer)!;
        Check(upload.PathAndQuery==Send.UploadPath+"?sessionId=session-1&fileId=a&token=token-1"&&gate.BeginUpload("a",Peer)==null,"exact one-use token consumed before transport");
        Check(!gate.CompleteUpload(new Send.UploadPermit(Peer,A,upload.PathAndQuery),Peer,200,A.Bytes,A.Sha256),"foreign upload result refused");
        Check(gate.CompleteUpload(upload,Peer,200,A.Bytes,A.Sha256)&&gate.State.State==Phase.PartialAcknowledgement,"exact acknowledged subset, not saved claim");
        Check(State(gate,"a")==ItemState.Acknowledged&&State(gate,"b")==ItemState.Declined&&State(gate,"c")==ItemState.NotSelected,"each item outcome preserved");
        Check(!gate.CompleteUpload(upload,Peer,200,A.Bytes,A.Sha256)&&gate.Cancel(Peer)==null,"terminal replay/cancel absent");
    }
    static void BadAdmission()
    {
        foreach(byte[] malformed in new[]{Body("{}"),Body("[]"),Body("{\"sessionId\":\"s\",\"files\":{},\"extra\":true}"),
            Body("{\"sessionId\":\"s\",\"sessionId\":\"x\",\"files\":{\"a\":\"t\"}}"),Body("{\"sessionId\":\"s\",\"files\":{\"a\":\"t\",\"a\":\"u\"}}"),
            Admission(("c","t")),Admission(("missing","t")),Admission(("a","t"),("b","t")),Admission(("a","bad&x")),Admission(("a","x+y")),
            Admission(("a","%2F")),Admission(("a",new string('x',129))),Body("{\"sessionId\":\"s?x\",\"files\":{\"a\":\"t\"}}"),
            Body("{\"sessionId\":\"s\",\"files\":{\"a\":42}}"),new byte[Send.MaximumResponseBytes+1]})
        {
            var gate=Create();var permit=Prepare(gate,"a","b");Check(!gate.ApplyPrepareResponse(permit,Peer,200,malformed)&&
                gate.State.State==Phase.Failed&&gate.BeginUpload("a",Peer)==null&&gate.Cancel(Peer)==null,"invalid response fail-closed without partial token");
        }
        foreach(var (status,phase) in new[]{(204,Phase.NoTransfer),(401,Phase.PinRequired),(403,Phase.Rejected),(409,Phase.Busy),(429,Phase.RateLimited),
            (400,Phase.Failed),(500,Phase.Failed),(301,Phase.Failed)})
        {
            var gate=Create();var permit=Prepare(gate,"a");Check(!gate.ApplyPrepareResponse(permit,Peer,status,ReadOnlyMemory<byte>.Empty)&&gate.State.State==phase&&gate.BeginUpload("a",Peer)==null,"native non-admission mapped, never sent");
        }
        var empty=Create();var p=Prepare(empty,"a");Check(!empty.ApplyPrepareResponse(p,Peer,200,Admission())&&empty.State.State==Phase.NoTransfer,"empty admission not acknowledgement");
    }
    static void FailureCancelAndExpiry()
    {
        foreach(var (status,size,hash) in new[]{(0,A.Bytes,A.Sha256),(422,A.Bytes,A.Sha256),(409,A.Bytes,A.Sha256),(200,A.Bytes+1,A.Sha256),(200,A.Bytes,"bad"),(200,A.Bytes,B.Sha256)})
        {
            var gate=Create();Admit(gate,("a","t1"),("b","t2"));var u=gate.BeginUpload("a",Peer)!;
            Check(!gate.CompleteUpload(u,Peer,status,size,hash)&&gate.State.State==Phase.Failed&&gate.BeginUpload("b",Peer)==null&&gate.BeginUpload("a",Peer)==null,"ambiguous/failed upload never retried");
            Check(State(gate,"a")==ItemState.Uncertain&&State(gate,"b")==ItemState.Cancelled,"uncertain in-flight vs unattempted distinguished");
            var cancel=gate.Cancel(Peer);Check(cancel?.PathAndQuery==Send.CancelPath+"?sessionId=session-1"&&gate.Cancel(Peer)==null,"single advisory remote cancel to same known peer");
        }
        var zero=Create(files:[A with{Bytes=0}]);var zp=Prepare(zero,"a");Check(zero.ApplyPrepareResponse(zp,Peer,200,Admission(("a","t"))),"zero-byte admission");
        var zu=zero.BeginUpload("a",Peer)!;Check(!zero.CompleteUpload(zu,Peer,500,0,A.Sha256)&&State(zero,"a")==ItemState.Uncertain,"zero-byte remote error remains uncertain");
        var success=Create();Admit(success,("a","t1"),("b","t2"));var first=success.BeginUpload("a",Peer)!;
        Check(success.BeginUpload("b",Peer)==null,"bounded sequential upload");
        Check(success.CompleteUpload(first,Peer,200,A.Bytes,A.Sha256),"first ack");var second=success.BeginUpload("b",Peer)!;
        Check(success.CompleteUpload(second,Peer,200,B.Bytes,B.Sha256)&&success.State.State==Phase.Acknowledged,"all selected acknowledged");
        var locallyCancelled=Create();Check(locallyCancelled.Cancel(Peer)==null&&locallyCancelled.State.State==Phase.Cancelled,"local cancel before session has no remote contact");
        var started=Create();Admit(started,("a","t1"),("b","t2"));var u1=started.BeginUpload("a",Peer)!;Check(started.CompleteUpload(u1,Peer,200,A.Bytes,A.Sha256),"first acknowledged before cancel");
        var u2=started.BeginUpload("b",Peer)!;Check(started.Cancel(Peer)!=null&&!started.CompleteUpload(u2,Peer,200,B.Bytes,B.Sha256)&&State(started,"a")==ItemState.Acknowledged&&State(started,"b")==ItemState.Uncertain,"cancel preserves earlier acknowledged bytes and marks in-flight result uncertain");
        var clock=new Clock();var stale=Create(clock);var consent=stale.Approve(stale.CurrentOffer,Peer,["a"])!;clock.Advance(TimeSpan.FromSeconds(30));
        Check(stale.RemainingLifetime==TimeSpan.Zero,"monotonic lease remainder exhausted");
        Check(stale.BeginPrepare(consent,Peer)==null&&stale.State.State==Phase.Expired&&stale.Cancel(Peer)==null,"consent expires before prepare");
        clock=new();var exp=Create(clock);Admit(exp,("a","t"));clock.Advance(TimeSpan.FromSeconds(30));Check(exp.BeginUpload("a",Peer)==null&&exp.Cancel(Peer)==null,"deadline prevents upload or remote cancel");
        clock=new();var active=Create(clock);Admit(active,("a","t"));var upload=active.BeginUpload("a",Peer)!;clock.Advance(TimeSpan.FromSeconds(30));
        Check(!active.CompleteUpload(upload,Peer,200,A.Bytes,A.Sha256)&&active.State.State==Phase.Expired&&State(active,"a")==ItemState.Uncertain&&active.Cancel(Peer)==null,"expired upload result never acknowledged");
    }
    static void ScopeAndConcurrency()
    {
        foreach(var changed in new[]{Peer with{RemoteFingerprint=new string('D',64)},Peer with{RemoteAddress="192.168.10.4"},Peer with{RemotePort=53318},
            Peer with{InterfaceId=Guid.NewGuid().ToString()},Peer with{LocalAddress="192.168.10.5"},Peer with{PrefixLength=25},
            Peer with{LeaseId=new string('E',64)},Peer with{SenderFingerprint=new string('F',64)}})
        {
            var pre=Create();var token=pre.Approve(pre.CurrentOffer,Peer,["a"])!;
            Check(pre.BeginPrepare(token,changed)==null&&pre.State.State==Phase.PeerChanged,"scope change before metadata prevents prepare");
            var gate=Create();var permit=Prepare(gate,"a");Check(!gate.ApplyPrepareResponse(permit,changed,200,Admission(("a","t")))&&
                gate.State.State==Phase.PeerChanged&&gate.Cancel(Peer)==null,"bound scope change prevents admission and retarget");
            var later=Create();Admit(later,("a","t"));Check(later.BeginUpload("a",changed)==null&&later.State.State==Phase.PeerChanged&&later.Cancel(Peer)==null,"scope change before upload prevents bytes/cancel");
            var inFlight=Create();Admit(inFlight,("a","t"));var pending=inFlight.BeginUpload("a",Peer)!;
            Check(!inFlight.CompleteUpload(pending,changed,200,A.Bytes,A.Sha256)&&State(inFlight,"a")==ItemState.Uncertain&&inFlight.Cancel(Peer)==null,"changed peer during upload cannot claim completion or send cancel");
        }
        var race=Create();var approval=race.Approve(race.CurrentOffer,Peer,["a"])!;
        var prepares=Enumerable.Range(0,16).AsParallel().Select(_=>race.BeginPrepare(approval,Peer)).Where(x=>x!=null).ToArray();
        Check(prepares.Length==1&&race.ApplyPrepareResponse(prepares[0]!,Peer,200,Admission(("a","t"))),"concurrent consent yields exactly one prepare");
        var uploads=Enumerable.Range(0,16).AsParallel().Select(_=>race.BeginUpload("a",Peer)).Where(x=>x!=null).ToArray();
        Check(uploads.Length==1,"concurrent token use yields exactly one upload");
        var results=Enumerable.Range(0,16).AsParallel().Count(_=>race.CompleteUpload(uploads[0]!,Peer,200,A.Bytes,A.Sha256));
        Check(results==1&&race.State.State==Phase.Acknowledged,"concurrent result acknowledged exactly once");
    }
    static void Main()
    {
        ValidateInputs();ConsentAndSubset();BadAdmission();FailureCancelAndExpiry();ScopeAndConcurrency();
        Console.WriteLine($"PASS pure outbound v2 protocol {checks} checks (no sockets/files)");
    }
}
