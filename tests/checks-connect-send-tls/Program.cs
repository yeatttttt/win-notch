#if !CONNECT_SEND_LOOPBACK_PROOF
#error Isolated TLS proof only.
#endif
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WinNotch.Connect.Helper;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;
using Queue=WinNotch.Integration.Connect.DeferredSendCoordinator;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using Phase=WinNotch.Integration.Connect.PhoneSendProtocol.Phase;
using ItemState=WinNotch.Integration.Connect.PhoneSendProtocol.ItemState;

internal static class Program
{
    const string Alias="Synthetic phone";
    static int checks;
    static readonly byte[] Bytes=[1,4,9,16,25,36,49,64];
    static readonly string Hash=Convert.ToHexString(SHA256.HashData(Bytes));
    static readonly Send.FileMetadata A=new("a","sample.bin",Bytes.Length,"application/octet-stream",Hash);
    static readonly Send.FileMetadata B=new("b","do-not-send.bin",0,"application/octet-stream",Convert.ToHexString(SHA256.HashData([])));
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException(label);checks++;Console.WriteLine("OK outbound wire "+label);}
    static string Pin(X509Certificate2 cert)=>PinnedLoopbackSendClient.Pin(cert);
    static Send Gate(Send.PeerScope peer,params Send.FileMetadata[] files)=>new(peer,files,TimeSpan.FromSeconds(60));
    static Send.Approval Approve(Send gate,params string[] files)=>gate.Approve(gate.CurrentOffer,gate.CurrentOffer.Peer,files)??throw new InvalidOperationException("synthetic approval missing");
    static ItemState State(Send gate,string id)=>gate.State.Items.Single(i=>i.File.Id==id).State;
    static X509Certificate2 Cert(RSA key,bool server,DateTimeOffset? start=null,DateTimeOffset? end=null)
    {
        var req=new CertificateRequest(server?"CN=synthetic receiver":"CN=synthetic sender",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        if(server)
        {
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},true));
            var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Loopback);req.CertificateExtensions.Add(san.Build());
        }
        return req.CreateSelfSigned(start??DateTimeOffset.UtcNow.AddMinutes(-5),end??DateTimeOffset.UtcNow.AddHours(1));
    }
    sealed class Fixture : IAsyncDisposable
    {
        internal enum Mode { Normal,ClaimMismatch,Redirect,Oversize,UnknownSubset,UploadError,StallUpload }
        internal Mode Behavior;
        internal int Registers,Prepares,Uploads,Cancels,Unexpected;
        internal byte[]? LastBytes;
        internal string? LastFile;
        internal bool MetadataExact;
        internal TaskCompletionSource UploadRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseUpload=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly WebApplication app;
        readonly string receiverPin,senderPin;
        internal int Port{get;private set;}
        Fixture(WebApplication app,string receiverPin,string senderPin){this.app=app;this.receiverPin=receiverPin;this.senderPin=senderPin;}
        internal static async Task<Fixture> Start(string root,X509Certificate2 receiver,X509Certificate2 sender)
        {
            var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=root,EnvironmentName="Production",ApplicationName=typeof(Program).Assembly.FullName});
            builder.Configuration.Sources.Clear();builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server=>{
                server.Configure(new ConfigurationBuilder().Build(),reloadOnChange:false);server.AddServerHeader=false;
                server.Limits.MaxConcurrentConnections=8;server.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(4);
                server.Limits.MaxRequestHeadersTotalSize=8*1024;server.Limits.MaxRequestBodySize=Send.MaximumFileBytes;
                server.Listen(IPAddress.Loopback,0,ep=>{ep.Protocols=HttpProtocols.Http1;
                    ep.UseHttps(https=>{
                        https.ServerCertificate=receiver;https.ClientCertificateMode=ClientCertificateMode.RequireCertificate;
                        https.ClientCertificateValidation=(cert,_,_)=>cert!=null&&Pin(cert)==Pin(sender);
                        https.CheckCertificateRevocation=false;https.SslProtocols=SslProtocols.Tls12|SslProtocols.Tls13;
                        https.HandshakeTimeout=TimeSpan.FromSeconds(4);https.OnAuthenticate=(_,ssl)=>{ssl.AllowTlsResume=false;
                            ssl.CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck};};
                    });});
            });
            var app=builder.Build();var fixture=new Fixture(app,Pin(receiver),Pin(sender));app.Run(fixture.Handle);
            using var timeout=new CancellationTokenSource(8000);await app.StartAsync(timeout.Token);
            var addresses=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
            if(addresses?.Count!=1)throw new InvalidOperationException("test server address count");
            var uri=new Uri(addresses.Single());if(uri.Host!="127.0.0.1"||uri.Scheme!="https"||uri.Port<=0)throw new InvalidOperationException("test server endpoint");
            fixture.Port=uri.Port;return fixture;
        }
        static async Task<byte[]> Read(Stream body,int max,CancellationToken cancel)
        {
            byte[] data=new byte[max+1];int used=0;
            while(true){int read=await body.ReadAsync(data.AsMemory(used),cancel);if(read==0)return data[..used];used+=read;if(used>max)throw new IOException("synthetic body bound");}
        }
        async Task Handle(HttpContext ctx)
        {
            if(ctx.Connection.RemoteIpAddress?.Equals(IPAddress.Loopback)!=true||ctx.Connection.LocalIpAddress?.Equals(IPAddress.Loopback)!=true||
               !ctx.Request.IsHttps||ctx.Request.Method!="POST"||ctx.Connection.ClientCertificate==null||Pin(ctx.Connection.ClientCertificate)!=senderPin)
            {ctx.Response.StatusCode=403;return;}
            string path=ctx.Request.Path.Value??"";
            if(path=="/api/localsend/v2/register")
            {
                Registers++;
                using var json=JsonDocument.Parse(await Read(ctx.Request.Body,4096,ctx.RequestAborted));
                if(json.RootElement.GetProperty("fingerprint").GetString()!=senderPin||json.RootElement.GetProperty("protocol").GetString()!="https")
                {ctx.Response.StatusCode=400;return;}
                if(Behavior==Mode.Redirect){ctx.Response.StatusCode=302;ctx.Response.Headers.Location=$"https://127.0.0.1:{Port}/unexpected";return;}
                await ctx.Response.WriteAsJsonAsync(new{alias=Alias,version="2.2",deviceType="mobile",fingerprint=Behavior==Mode.ClaimMismatch?new string('F',64):receiverPin,
                    port=Port,protocol="https",download=false});return;
            }
            if(path==Send.PreparePath)
            {
                Prepares++;
                using var json=JsonDocument.Parse(await Read(ctx.Request.Body,Send.MaximumMetadataBytes,ctx.RequestAborted));
                var info=json.RootElement.GetProperty("info");var files=json.RootElement.GetProperty("files");
                MetadataExact=info.GetProperty("fingerprint").GetString()==senderPin&&info.GetProperty("protocol").GetString()=="https"&&
                    files.TryGetProperty("a",out var a)&&a.GetProperty("sha256").GetString()==Hash&&a.GetProperty("fileName").GetString()==A.Name&&
                    a.GetProperty("size").GetInt64()==A.Bytes&&!a.TryGetProperty("preview",out _)&&!a.TryGetProperty("metadata",out _);
                if(Behavior==Mode.Oversize){await ctx.Response.WriteAsync(new string('x',Send.MaximumResponseBytes+1));return;}
                await ctx.Response.WriteAsJsonAsync(new{sessionId="synthetic-session",files=new Dictionary<string,string>{{Behavior==Mode.UnknownSubset?"foreign":"a","opaque-token"}}});return;
            }
            if(path==Send.UploadPath)
            {
                Uploads++;LastFile=ctx.Request.Query["fileId"].ToString();
                if(LastFile!="a"||ctx.Request.Query["sessionId"]!="synthetic-session"||ctx.Request.Query["token"]!="opaque-token")
                {ctx.Response.StatusCode=403;return;}
                LastBytes=await Read(ctx.Request.Body,1024,ctx.RequestAborted);
                if(Behavior==Mode.StallUpload)
                {
                    UploadRead.TrySetResult();
                    try{await ReleaseUpload.Task.WaitAsync(TimeSpan.FromSeconds(8),ctx.RequestAborted);}
                    catch(OperationCanceledException){return;}
                }
                ctx.Response.StatusCode=Behavior==Mode.UploadError?500:200;return;
            }
            if(path==Send.CancelPath)
            {Cancels++;ctx.Response.StatusCode=ctx.Request.Query["sessionId"]=="synthetic-session"?200:403;return;}
            Unexpected++;ctx.Response.StatusCode=404;
        }
        public async ValueTask DisposeAsync()
        {
            ReleaseUpload.TrySetResult();using var stop=new CancellationTokenSource(8000);try{await app.StopAsync(stop.Token);}finally{await app.DisposeAsync();}
        }
    }
    static async Task Test(Fixture host,X509Certificate2 receiver,X509Certificate2 sender,string file,string changed)
    {
        var peer=new Send.PeerScope(new string('A',64),Guid.NewGuid().ToString("D"),"127.0.0.1",32,"127.0.0.1",host.Port,Pin(receiver),Alias,Pin(sender),53317);
        var client=new PinnedLoopbackSendClient(peer,sender);
        var wrong=new PinnedLoopbackSendClient(peer with{RemoteFingerprint=new string('E',64)},sender);
        int before=host.Registers;
        Check(!await wrong.Register()&&host.Registers==before&&wrong.SocketAttempts==1&&wrong.SuccessfulPins==0,"wrong DER pin refused before HTTP bytes, one socket attempt");
        Check(await client.Register()&&client.SuccessfulPins==1&&host.Registers==before+1,"actual pinned mTLS register over exact loopback");
        var wrongGate=Gate(peer with{RemoteFingerprint=new string('E',64)},A);before=host.Prepares;
        Check(!await wrong.Prepare(wrongGate,Approve(wrongGate,"a"))&&host.Prepares==before&&wrong.SocketAttempts==2,"wrong pin denies actual file metadata before HTTP");
        var wrongUpload=Gate(wrongGate.CurrentOffer.Peer,A);var fakePrepare=wrongUpload.BeginPrepare(Approve(wrongUpload,"a"),wrongUpload.CurrentOffer.Peer)!;
        Check(wrongUpload.ApplyPrepareResponse(fakePrepare,wrongUpload.CurrentOffer.Peer,200,JsonSerializer.SerializeToUtf8Bytes(new{sessionId="synthetic-session",files=new Dictionary<string,string>{{"a","opaque-token"}}})),"synthetic wrong-pin upload admission fixture");
        before=host.Uploads;using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            Check(!await wrong.Upload(wrongUpload,"a",held)&&host.Uploads==before&&State(wrongUpload,"a")==ItemState.Uncertain,"wrong pin denies actual payload before HTTP");
        host.Behavior=Fixture.Mode.ClaimMismatch;Check(!await client.Register(),"pinned register claim mismatch refused");
        host.Behavior=Fixture.Mode.Redirect;before=host.Registers;int sockets=client.SocketAttempts;
        Check(!await client.Register()&&host.Registers==before+1&&host.Unexpected==0&&client.SocketAttempts==sockets+1,"HTTPS redirect not followed or retried");
        host.Behavior=Fixture.Mode.Normal;
        var gate=Gate(peer,A,B);var approval=Approve(gate,"a","b");
        Check(await client.Prepare(gate,approval)&&host.MetadataExact&&State(gate,"b")==ItemState.Declined,"actual pinned prepare limits metadata to exact child admission subset");
        before=host.Uploads;using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Check(!await client.Upload(gate,"b",held)&&host.Uploads==before,"unaccepted file never reaches HTTP");
            Check(await client.Upload(gate,"a",held)&&host.LastFile=="a"&&host.LastBytes!.SequenceEqual(Bytes)&&host.Uploads==before+1&&
                gate.State.State==Phase.PartialAcknowledgement,"held synthetic source exact bytes/hash and peer ACK, selected subset only");
            Check(!await client.Upload(gate,"a",held)&&host.Uploads==before+1,"upload token never replayed");
        }
        var cancel=Gate(peer,A);Check(await client.Prepare(cancel,Approve(cancel,"a")),"known cancel session admitted");
        before=host.Cancels;Check(await client.Cancel(cancel)&&!await client.Cancel(cancel)&&host.Cancels==before+1&&cancel.State.State==Phase.Cancelled,"single exact advisory cancel over pinned TLS");
        host.Behavior=Fixture.Mode.Oversize;var oversized=Gate(peer,A);Check(!await client.Prepare(oversized,Approve(oversized,"a"))&&oversized.State.State==Phase.Failed,"oversize response blocked before token use");
        host.Behavior=Fixture.Mode.UnknownSubset;var unknown=Gate(peer,A);Check(!await client.Prepare(unknown,Approve(unknown,"a"))&&unknown.State.State==Phase.Failed,"unselected foreign token rejected on wire");
        host.Behavior=Fixture.Mode.Normal;var altered=Gate(peer,A);Check(await client.Prepare(altered,Approve(altered,"a")),"changed-file proof admitted");
        before=host.Uploads;using(var held=File.Open(changed,FileMode.Open,FileAccess.Read,FileShare.Read))
            Check(!await client.Upload(altered,"a",held)&&host.Uploads==before&&State(altered,"a")==ItemState.Uncertain,"held source hash mismatch sends no request");
        host.Behavior=Fixture.Mode.UploadError;var ambiguous=Gate(peer,A);Check(await client.Prepare(ambiguous,Approve(ambiguous,"a")),"ambiguous upload proof admitted");
        before=host.Uploads;using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Check(!await client.Upload(ambiguous,"a",held)&&host.LastBytes!.SequenceEqual(Bytes)&&host.Uploads==before+1&&State(ambiguous,"a")==ItemState.Uncertain,"500 after entire body remains uncertain");
            Check(!await client.Upload(ambiguous,"a",held)&&host.Uploads==before+1,"ambiguous upload has no automatic retry");
        }
        host.Behavior=Fixture.Mode.StallUpload;var active=Gate(peer,A);Check(await client.Prepare(active,Approve(active,"a")),"active cancel proof admitted");
        using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        using(var abort=new Queue.Attempt())
        {
            before=host.Uploads;var pending=client.Upload(active,"a",held,abort.Stop);
            try{await host.UploadRead.Task.WaitAsync(TimeSpan.FromSeconds(5));abort.RequestStop();
                Check(!await pending.WaitAsync(TimeSpan.FromSeconds(6))&&host.Uploads==before+1&&State(active,"a")==ItemState.Uncertain,"exact attempt cancellation after body reached receiver cannot claim unsent");}
            finally{abort.RequestStop();host.ReleaseUpload.TrySetResult();}
        }
        host.UploadRead=new(TaskCreationOptions.RunContinuationsAsynchronously);host.ReleaseUpload=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var expiring=new Send(peer,[A],TimeSpan.FromSeconds(2));Check(await client.Prepare(expiring,Approve(expiring,"a")),"short lease wire admission");
        using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var pending=client.Upload(expiring,"a",held);
            try{await host.UploadRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(!await pending.WaitAsync(TimeSpan.FromSeconds(5))&&(expiring.State.State is Phase.Expired or Phase.Failed)&&State(expiring,"a")==ItemState.Uncertain,"lease timer cancels actual in-flight upload, uncertain and terminal without acknowledgement");}
            finally{host.ReleaseUpload.TrySetResult();}
        }
        Check(host.Unexpected==0,"only explicit v2 routes, no redirects or other endpoints");
    }
#if CONNECT_SEND_PRIVATE_CANDIDATE
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    readonly record struct FixtureFileId(ulong Volume,ulong Low,ulong High);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h,int kind,out FixtureFileId id,uint size);
    static void SmokeInputProof()
    {
        Check(!SmokeInputs.Enabled([],true,true)&&!SmokeInputs.Enabled([SmokeInputs.EnableFlag],false,true)&&
            !SmokeInputs.Enabled([SmokeInputs.EnableFlag],true,false)&&!SmokeInputs.Enabled([SmokeInputs.EnableFlag,"extra"],true,true)&&
            SmokeInputs.Enabled([SmokeInputs.EnableFlag],true,true),"smoke entry exact flag/local interactive/Windows x64 only");
        Check(!SmokeInputs.Confirmed("send")&&!SmokeInputs.Confirmed("")&&!SmokeInputs.Confirmed(null)&&SmokeInputs.Confirmed("SEND"),"explicit local SEND required");
        string pin=new('A',64),sender=new('B',64),lease=new('C',64);
        Check(SmokeInputs.Pin(new string('a',64))==pin&&SmokeInputs.Pin(pin)==pin&&SmokeInputs.Pin(pin[..63])==null&&
            SmokeInputs.Pin(pin+" ")==null&&SmokeInputs.Pin(new string('G',64))==null&&SmokeInputs.Pin("certificate:"+pin)==null,
            "full exact local certificate hex only; no short code or entire page");
        Check(SmokeInputs.CanonicalIpv4("192.168.10.3")!=null&&SmokeInputs.CanonicalIpv4("192.168.10.3:53317")==null&&
            SmokeInputs.CanonicalIpv4("192.168.010.3")==null&&SmokeInputs.CanonicalIpv4("::ffff:192.168.10.3")==null,
            "canonical IPv4 only, no port or IPv6 fallback");
        var nic=new LocalSendDiscovery.NicSnapshot(Guid.NewGuid().ToString("D"),IPAddress.Parse("192.168.10.2"),24,
            LocalSendDiscovery.NicCategory.Private,LocalSendDiscovery.NicKind.Wifi,true,false,false);
        var peer=SmokeInputs.SelectedPeer(nic,[nic],"192.168.10.3",pin,sender,lease);
        Check(peer!=null&&peer.RemotePort==53317&&peer.LocalAddress=="192.168.10.2"&&peer.RemoteFingerprint==pin&&peer.SenderFingerprint==sender,
            "exact smoke peer source/target/DER pin/port");
        Check(SmokeInputs.SelectedPeer(nic,[nic],"192.168.11.3",pin,sender,lease)==null&&
            SmokeInputs.SelectedPeer(nic,[nic with{Category=LocalSendDiscovery.NicCategory.Public}],"192.168.10.3",pin,sender,lease)==null&&
            SmokeInputs.SelectedPeer(nic,[nic],"192.168.10.3",pin,pin,lease)==null,
            "smoke denies off-subnet/public or same client and peer pin");
        var data=SmokeInputs.SyntheticBytes();var name=SmokeInputs.SyntheticName;
        Check(name=="WinNotch-transfer-test.txt"&&data.Length<128&&data.SequenceEqual(SmokeInputs.SyntheticBytes()),"only fixed harmless generated payload");
    }
    static void NlmIdentityProof()
    {
        Guid nic=Guid.NewGuid(),net=Guid.NewGuid(),other=Guid.NewGuid();var ip=IPAddress.Parse("192.168.10.2");
        var selected=new LocalSendDiscovery.NicSnapshot(nic.ToString("D"),ip,24,LocalSendDiscovery.NicCategory.Private,LocalSendDiscovery.NicKind.Wifi,true,false,false);
        var row=new ConnectNicPolicy.NetworkFact(nic,net,true,LocalSendDiscovery.NicCategory.Private);
        var unrelated=new ConnectNicPolicy.NetworkFact(other,Guid.NewGuid(),true,LocalSendDiscovery.NicCategory.Public);
        WindowsConnectNicFacts.SelectedNetwork? Bind(ConnectNicPolicy.NetworkFact[] before,ConnectNicPolicy.NetworkFact[] after,
            LocalSendDiscovery.NicSnapshot[]? facts=null,int prefix=24,string? selectedId=null)=>
            WindowsConnectNicFacts.BindSelectedNetwork(facts??[selected],before,after,selectedId??nic.ToString("D"),ip,prefix);
        var exact=Bind([row,unrelated],[row,unrelated]);
        Check(exact?.NetworkId==net.ToString("D")&&exact.Facts.Count==1,"same exact private NLM network GUID corroborates selected source");
        Check(Bind([row,unrelated],[row,unrelated with{NetworkId=Guid.NewGuid()}])?.NetworkId==net.ToString("D"),"unrelated NLM identity not substituted for selected NIC");
        Check(Bind([row],[row with{NetworkId=Guid.NewGuid()}])==null,"same IP on changed private NLM network refused");
        Check(Bind([row,row],[row])==null&&Bind([row],[row,row])==null,"duplicate connected NLM rows refused both sides");
        Check(Bind([row],[row with{Connected=false}])==null&&Bind([unrelated],[row])==null,"missing/disconnected exact NLM row refused");
        Check(Bind([row],[row with{Category=LocalSendDiscovery.NicCategory.Public}])==null&&
            Bind([row with{Category=LocalSendDiscovery.NicCategory.Domain}],[row with{Category=LocalSendDiscovery.NicCategory.Domain}])==null,
            "non-private NLM identity refused");
        Check(Bind([row with{NetworkId=Guid.Empty}],[row with{NetworkId=Guid.Empty}])==null,"empty NLM identity refused");
        Check(Bind([row],[row],prefix:25)==null&&Bind([row],[row],selectedId:other.ToString("D"))==null,"changed prefix or adapter identity refused");
        Check(Bind([row],[row],[selected with{VirtualOrVpn=true}])==null&&Bind([row],[row],[selected with{RouteAmbiguous=true}])==null,
            "NLM private category cannot override VPN or ambiguous route");
        Check(Bind([row],[row],[selected,selected])==null,"ambiguous selected route refused despite matching NLM");
    }
    static void HeldCandidateProof(string syntheticPath)
    {
        using var held=File.Open(syntheticPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!GetFileInformationByHandleEx(held.SafeFileHandle,18,out FixtureFileId id,(uint)System.Runtime.InteropServices.Marshal.SizeOf<FixtureFileId>()))
            throw new IOException("synthetic identity fixture unavailable");
        Guid batch=Guid.NewGuid();var root=Path.GetDirectoryName(syntheticPath)!;
        var fact=new M.Facts(batch,M.StageKind.ProtectedCache,root,syntheticPath,true,true,true,true,true,1,
            new(id.Volume,999,0),new(id.Volume,id.Low,id.High),held.Length,Hash);
        string fileId=$"{batch:N}-00";
        Check(PinnedLoopbackSendClient.MatchesHeld(held,fileId,[fact]),"candidate verifies actual held synthetic file identity, length, path and single link");
        Check(!PinnedLoopbackSendClient.MatchesHeld(held,fileId,[fact with{Identity=new(id.Volume,id.Low^1,id.High)}])&&
            !PinnedLoopbackSendClient.MatchesHeld(held,fileId,[fact with{Path=Path.Combine(root,"other.bin")}])&&
            !PinnedLoopbackSendClient.MatchesHeld(held,fileId,[fact with{Bytes=held.Length+1}])&&
            !PinnedLoopbackSendClient.MatchesHeld(held,"different-id",[fact]),"candidate rejects mismatched held source identity, path, length and manifest id");
    }
    static async Task ProtectedOwnerProof(X509Certificate2 receiver,X509Certificate2 sender)
    {
        // The entire selected batch consists of these generated bytes. No user
        // path, drop receipt or external content is accepted by this fixture.
        using var stage=ProtectedCandidateStage.Create([new("synthetic.bin",Bytes)]);
        var receipt=stage.ExactReceipt;string id=receipt.Manifest.WireFiles[0].Id;
        try
        {
            string nic=Guid.NewGuid().ToString("D");
            var peer=new Send.PeerScope(new string('F',64),nic,"192.168.10.2",24,"192.168.10.3",53317,Pin(receiver),Alias,Pin(sender),53317);
            var row=new LocalSendDiscovery.NicSnapshot(nic,IPAddress.Parse(peer.LocalAddress),24,LocalSendDiscovery.NicCategory.Private,LocalSendDiscovery.NicKind.Wifi,true,false,false);
            var observation=new SyntheticOutboundReceipt.Observed(Guid.NewGuid().ToString("D"),[row],Pin(receiver));
            var approved=new SyntheticOutboundReceipt(stage,receipt,peer,observation,receiver);
            var fresh=approved.Fresh(receipt,observation)!;
            Check(fresh!=null&&receipt.Manifest.WireFiles.Count==1&&receipt.Manifest.WireFiles[0].Sha256==Hash&&
                receipt.Manifest.WireFiles[0].Bytes==Bytes.Length&&receipt.Manifest.Root==stage.Root,"exact protected selected batch derives from held native file");
            Check(PinnedLoopbackSendClient.MatchesHeld(stage.Held(receipt,id),id,fresh!.Facts)&&stage.DeniesMutationOpen(receipt,id),
                "actual synthetic handle identity and denied writer/delete open");
            var stale=new ProtectedCandidateStage.Receipt(receipt.Manifest);
            Check(approved.Fresh(stale,observation)==null,"reference-bound stale receipt refused");
            Check(approved.Fresh(receipt,observation with{NetworkId=Guid.NewGuid().ToString("D")})==null&&
                approved.Fresh(receipt,observation with{PeerDerPin=Pin(sender)})==null&&
                approved.Fresh(receipt,observation with{Facts=[row with{Category=LocalSendDiscovery.NicCategory.Public}]})==null,
                "changed NLM network GUID, pin and private route refused");
            bool pinRefused=false;try{_=new SyntheticOutboundReceipt(stage,receipt,peer,observation,sender);}catch(InvalidDataException){pinRefused=true;}
            Check(pinRefused,"announcement cannot replace independently known synthetic pin");
            using var coordinator=new Queue();var origin=new Queue.Origin(Guid.NewGuid(),0);
            var proposal=coordinator.Propose(receipt.Manifest,approved.Scope,origin,TimeSpan.FromMinutes(1))!;
            Check(coordinator.TryBegin(proposal,fresh,TimeSpan.FromSeconds(30))==null,"no implicit stage receipt consent");
            Check(coordinator.Approve(proposal,receipt.Manifest,origin,approved.Scope,fresh.Facts),"owner explicit exact selected manifest approved");
            var attempt=coordinator.TryBegin(proposal,fresh,TimeSpan.FromSeconds(30))!;
            Check(approved.Revalidate(coordinator,attempt,receipt,observation),"same protected receipt and observed route ready");
            Check(!approved.Revalidate(coordinator,attempt,receipt,observation with{NetworkId=Guid.NewGuid().ToString("D")})&&attempt.Stop.IsCancellationRequested,
                "network change retires exact queue before request");
            attempt.Dispose();await attempt.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2));
            Check(coordinator.TryBegin(proposal,fresh,TimeSpan.FromSeconds(30))==null,"stale retired queue cannot replay");
            using var c2=new Queue();var p2=c2.Propose(receipt.Manifest,approved.Scope,origin,TimeSpan.FromMinutes(1))!;
            Check(c2.Approve(p2,receipt.Manifest,origin,approved.Scope,fresh.Facts),"second explicit fixture consent");
            var a2=c2.TryBegin(p2,fresh,TimeSpan.FromSeconds(30))!;
            var native=PrivateSendRouteAuthority.Native(peer,approved.Scope.NetworkId,TimeSpan.FromSeconds(30),CancellationToken.None);
            // Real native authority deliberately unstarted. Candidate's exact
            // protected stage + queue can never send to the synthetic private IP.
            using var client=new PinnedLoopbackSendClient(peer,sender,native,c2,a2,fresh);
            Check(!await client.QueuePrepare(c2,a2,fresh)&&client.SocketAttempts==0&&a2.Stop.IsCancellationRequested&&
                !await client.QueueUpload(c2,a2,id,fresh,stage.Held(receipt,id))&&client.SocketAttempts==0,
                "actual protected stage plus exact queue cannot bypass unstarted native route");
            a2.Dispose();await a2.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2));
            Check(await native.StopAsync(),"candidate exact native owner stopped with no OS calls");
            bool unselected=false;try{_=stage.Held(receipt,"not-selected");}catch(InvalidDataException){unselected=true;}
            Check(unselected,"protected owner refuses file outside exact selected manifest");
            using var c3=new Queue();var p3=c3.Propose(receipt.Manifest,approved.Scope,origin,TimeSpan.FromMinutes(1))!;
            Check(c3.Approve(p3,receipt.Manifest,origin,approved.Scope,fresh.Facts),"third explicit synthetic approval");
            var a3=c3.TryBegin(p3,fresh,TimeSpan.FromSeconds(30))!;
            var f3=fresh.Facts[0] with{Identity=fresh.Facts[0].Identity with{FileIdLow=fresh.Facts[0].Identity.FileIdLow^1}};
            Check(!c3.RevalidateActive(a3,fresh with{Facts=[f3]})&&a3.Stop.IsCancellationRequested,
                "changed claimed held identity retires exact protection attempt");
            a3.Dispose();await a3.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2));
            using var c4=new Queue();var p4=c4.Propose(receipt.Manifest,approved.Scope,origin,TimeSpan.FromMinutes(1))!;
            Check(c4.Approve(p4,receipt.Manifest,origin,approved.Scope,fresh.Facts),"fourth explicit synthetic approval");
            var a4=c4.TryBegin(p4,fresh,TimeSpan.FromSeconds(30))!;
            Check(c4.Cancel(p4)&&a4.Stop.IsCancellationRequested&&!approved.Revalidate(c4,a4,receipt,observation),
                "explicit cancellation retires protected stage attempt without touching held bytes");
            a4.Dispose();await a4.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2));
            Check(approved.Fresh(receipt,observation)!=null,"cancel leaves held synthetic stage unchanged for explicit later disposition");
        }
        finally{stage.CleanupSynthetic(receipt);}
        Check(!Directory.Exists(stage.Root),"exact synthetic protected stage cleaned without recursion");
    }
    static async Task CandidateRefusals(X509Certificate2 receiver,X509Certificate2 sender)
    {
        string nic=Guid.NewGuid().ToString("D");
        var peer=new Send.PeerScope(new string('A',64),nic,"192.168.10.2",24,"192.168.10.3",53317,
            Pin(receiver),Alias,Pin(sender),53317);
        var row=new LocalSendDiscovery.NicSnapshot(nic,IPAddress.Parse(peer.LocalAddress),24,
            LocalSendDiscovery.NicCategory.Private,LocalSendDiscovery.NicKind.Wifi,true,false,false);
        var facts=new RouteProvider(row);
        var fake=PrivateSendRouteAuthority.Synthetic(peer,facts,facts,TimeSpan.FromSeconds(30),CancellationToken.None,TimeSpan.FromSeconds(1));


        // Deliberately never StartAsync: no actual WMI/NLM/watch or real LAN socket.

        using var c=new Queue();
        string root=@"C:\Synthetic\Shelf",path=@"C:\Synthetic\Shelf\a.bin";Guid batch=Guid.NewGuid();
        var fact=new M.Facts(batch,M.StageKind.Shelf,root,path,true,true,true,true,true,1,new(9,999,0),new(9,1,0),A.Bytes,Hash);
        var manifest=M.Create(batch,M.StageKind.Shelf,root,[path],_=>fact);
        var scope=new Q.VerifiedScope(Guid.NewGuid().ToString("D"),nic,peer.LocalAddress,24,peer.RemoteAddress,53317,peer.RemoteFingerprint);
        var fresh=new Queue.Fresh(scope,peer,[fact]);var origin=new Queue.Origin(Guid.NewGuid(),0);
        var native=PrivateSendRouteAuthority.Native(peer,scope.NetworkId,TimeSpan.FromSeconds(30),CancellationToken.None);
        var offer=c.Propose(manifest,scope,origin,TimeSpan.FromMinutes(1))!;
        if(!c.Approve(offer,manifest,origin,scope,[fact]))throw new InvalidOperationException("synthetic exact consent");
        var attempt=c.TryBegin(offer,fresh,TimeSpan.FromSeconds(30))!;
        bool refused=false;try{_=new PinnedLoopbackSendClient(peer,sender,fake,c,attempt,fresh);}catch(InvalidDataException){refused=true;}
        Check(refused&&facts.Watches==0&&facts.Reads==0&&await fake.StopAsync(),"private candidate refuses synthetic route authority before any native work");
        var wrongNetwork=PrivateSendRouteAuthority.Native(peer,Guid.NewGuid().ToString("D"),TimeSpan.FromSeconds(30),CancellationToken.None);
        bool networkRefused=false;try{_=new PinnedLoopbackSendClient(peer,sender,wrongNetwork,c,attempt,fresh);}catch(InvalidDataException){networkRefused=true;}
        Check(networkRefused&&await wrongNetwork.StopAsync(),"native candidate refuses mismatched queue NLM GUID before socket or watcher");
        using var candidate=new PinnedLoopbackSendClient(peer,sender,native,c,attempt,fresh);
        Check(!await candidate.Register()&&candidate.SocketAttempts==0,"private candidate cannot bypass consent with proof register");
        var gate=Gate(peer,A);
        Check(!await candidate.Prepare(gate,Approve(gate,"a"))&&candidate.SocketAttempts==0,"private candidate rejects direct wire-only approval");
        Check(!await candidate.QueuePrepare(c,attempt,fresh)&&candidate.SocketAttempts==0&&attempt.Stop.IsCancellationRequested,
            "unstarted authoritative watch refuses exact queue attempt before socket");
        attempt.Dispose();await attempt.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Check(await native.StopAsync(),"unstarted native authority exact cleanup without OS read");
        using var c2=new Queue();var offer2=c2.Propose(manifest,scope,origin,TimeSpan.FromMinutes(1))!;
        if(!c2.Approve(offer2,manifest,origin,scope,[fact]))throw new InvalidOperationException("synthetic second consent");
        var attempt2=c2.TryBegin(offer2,fresh,TimeSpan.FromSeconds(30))!;
        var native2=PrivateSendRouteAuthority.Native(peer,scope.NetworkId,TimeSpan.FromSeconds(30),CancellationToken.None);
        using var candidate2=new PinnedLoopbackSendClient(peer,sender,native2,c2,attempt2,fresh);
        var foreign=new Queue.Attempt();
        try{Check(!await candidate2.QueuePrepare(c2,foreign,fresh)&&candidate2.SocketAttempts==0&&!attempt2.Stop.IsCancellationRequested,
            "foreign queue attempt cannot use candidate client");}
        finally{foreign.RequestStop();foreign.Dispose();}
        Check(await native2.StopAsync()&&SpinWait.SpinUntil(()=>attempt2.Stop.IsCancellationRequested,TimeSpan.FromSeconds(2))&&candidate2.SocketAttempts==0,
            "authority stop between requests retires exact queue without socket");
        attempt2.Dispose();await attempt2.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(2));
    }
#endif
    static void Cleanup(string root)
    {
        using(var owner=OwnedReceiveWorkspace.OpenExplicitlyEnabled(root,true)!)
            Check(!Directory.EnumerateFileSystemEntries(owner.KeysRoot).Any()&&!Directory.EnumerateFileSystemEntries(owner.StageRoot).Any(),"exact synthetic key journals and staging empty");
        Directory.Delete(Path.Combine(root,"stage"),false);Directory.Delete(Path.Combine(root,"keys"),false);
        File.Delete(Path.Combine(root,"root.marker"));File.Delete(Path.Combine(root,"root.lock"));Directory.Delete(root,false);
    }
    static void PrivateRouteProof()
    {
        string nic=Guid.NewGuid().ToString("D");
        var peer=new Send.PeerScope(new string('A',64),nic,"192.168.10.2",24,"192.168.10.3",53317,
            new string('B',64),Alias,new string('C',64),53317);
        var row=new LocalSendDiscovery.NicSnapshot(nic,IPAddress.Parse(peer.LocalAddress),24,
            LocalSendDiscovery.NicCategory.Private,LocalSendDiscovery.NicKind.Wifi,true,false,false);
        var fresh=new[]{row};
        var route=SendEndpointPlan.Private(peer,fresh);
        Check(!route.IsLoopback&&route.LocalBind.Equals(new IPEndPoint(IPAddress.Parse(peer.LocalAddress),0))&&
            route.Remote.Equals(new IPEndPoint(IPAddress.Parse(peer.RemoteAddress),53317)),"private route exact selected source/target");
        Check(route.Dials(new System.Net.DnsEndPoint(peer.RemoteAddress,53317))&&
            !route.Dials(new System.Net.DnsEndPoint("phone.local",53317))&&
            !route.Dials(new System.Net.DnsEndPoint(peer.RemoteAddress,443)),"no DNS or port fallback");
        Check(route.Matches(new IPEndPoint(IPAddress.Parse(peer.LocalAddress),32000),route.Remote)&&
            !route.Matches(new IPEndPoint(IPAddress.Loopback,32000),route.Remote)&&
            !route.Matches(new IPEndPoint(IPAddress.Parse(peer.LocalAddress),32000),new IPEndPoint(IPAddress.Parse("192.168.10.4"),53317)),
            "socket evidence exact source and receiver");
        void Refused(Send.PeerScope scope,LocalSendDiscovery.NicSnapshot[] rows,string why)
        {
            bool refused=false;try{_=SendEndpointPlan.Private(scope,rows);}catch(InvalidDataException){refused=true;}
            Check(refused,"private route refuses "+why);
        }
        Refused(peer with{RemotePort=443},fresh,"changed receiver port");
        Refused(peer with{RemoteAddress="192.168.11.3"},fresh,"off-subnet peer");
        Refused(peer with{RemoteAddress="192.168.10.255"},fresh,"broadcast peer");
        Refused(peer with{RemoteAddress=peer.LocalAddress},fresh,"own address");
        Refused(peer with{RemoteAddress="127.0.0.1"},fresh,"loopback fallback");
        Refused(peer with{PrefixLength=25},fresh,"changed prefix");
        Refused(peer with{InterfaceId=Guid.NewGuid().ToString("D")},fresh,"changed NIC");
        Refused(peer,[row with{Category=LocalSendDiscovery.NicCategory.Public}],"public NIC");
        Refused(peer,[row with{VirtualOrVpn=true}],"VPN route");
        Refused(peer,[row with{RouteAmbiguous=true}],"ambiguous route");
        Refused(peer,[row with{Refusal=LocalSendDiscovery.NicRefusal.InterfaceIsolationUnknown}],"unproved strong-host isolation");
        Refused(peer,[row,row],"duplicate route identity");
        using var watch=new CancellationTokenSource();
        using var lease=new PrivateSendRouteLease(peer,fresh,TimeSpan.FromSeconds(30),watch.Token);
        Check(lease.Check(peer,fresh)!=null&&!lease.Token.IsCancellationRequested,"fresh private lease admits exact scoped plan");
        Check(lease.Check(peer,[row with{Up=false}])==null&&lease.Token.IsCancellationRequested&&lease.Check(peer,fresh)==null,
            "changed facts permanently revoke, no recovered-route retry");
        using var lease2=new PrivateSendRouteLease(peer,fresh,TimeSpan.FromSeconds(30),watch.Token);
        Check(lease2.Check(peer with{RemoteFingerprint=new string('E',64)},fresh)==null&&lease2.Token.IsCancellationRequested,
            "changed peer pin revokes exact route lease");
        using var lease3=new PrivateSendRouteLease(peer,fresh,TimeSpan.FromSeconds(30),watch.Token);
        watch.Cancel();Check(lease3.Token.IsCancellationRequested&&lease3.Check(peer,fresh)==null,"watch cancellation immediately reaches operation token");
        using var timerLease=new PrivateSendRouteLease(peer,fresh,TimeSpan.FromMilliseconds(20),CancellationToken.None);
        Check(SpinWait.SpinUntil(()=>timerLease.Token.IsCancellationRequested,TimeSpan.FromSeconds(2))&&timerLease.Check(peer,fresh)==null,
            "lease deadline automatically revokes route");
        bool noReal=false;try{_=SendEndpointPlan.Loopback(peer);}catch(InvalidDataException){noReal=true;}
        Check(noReal,"loopback execution plan cannot be created for private destination");
    }
    sealed class RouteProvider(LocalSendDiscovery.NicSnapshot first):IConnectNicFacts,IConnectNetworkChangeSource
    {
        internal LocalSendDiscovery.NicSnapshot Row=first;
        internal Action? Change;
        internal int Watches,Reads,Disposals;
        internal bool WatchFail,ChangeDuringWatch;
        internal ManualResetEventSlim? Block;
        public IReadOnlyList<LocalSendDiscovery.NicSnapshot> Read()
        {
            if(Change==null)throw new InvalidOperationException("read before watch");
            Interlocked.Increment(ref Reads);Block?.Wait();return [Row];
        }
        public IDisposable Watch(Action stop)
        {
            Interlocked.Increment(ref Watches);
            if(WatchFail)throw new IOException("synthetic watch unavailable");
            Change=stop;if(ChangeDuringWatch)stop();return new WatchReceipt(this);
        }
        sealed class WatchReceipt(RouteProvider provider):IDisposable
        {public void Dispose(){Interlocked.Increment(ref provider.Disposals);}}
    }
    static async Task AuthorityProof()
    {
        string nic=Guid.NewGuid().ToString("D");
        var peer=new Send.PeerScope(new string('A',64),nic,"192.168.10.2",24,"192.168.10.3",53317,
            new string('B',64),Alias,new string('C',64),53317);
        var row=new LocalSendDiscovery.NicSnapshot(nic,IPAddress.Parse(peer.LocalAddress),24,
            LocalSendDiscovery.NicCategory.Private,LocalSendDiscovery.NicKind.Wifi,true,false,false);
        PrivateSendRouteAuthority Owner(RouteProvider fake,int ms=1000,CancellationToken cancel=default)=>
            PrivateSendRouteAuthority.Synthetic(peer,fake,fake,TimeSpan.FromSeconds(30),cancel,TimeSpan.FromMilliseconds(ms));
        var provider=new RouteProvider(row);var owner=Owner(provider);
        Check(await owner.StartAsync()&&provider.Watches==1&&provider.Reads==1,"authoritative watch installed before first fresh read");
        Check(await owner.BeforeRequestAsync(peer)!=null&&provider.Reads==2,"every request obtains new exact facts");
        provider.Row=row with{Category=LocalSendDiscovery.NicCategory.Public};
        Check(await owner.BeforeRequestAsync(peer)==null&&owner.Token.IsCancellationRequested,"fresh public category revokes owner");
        provider.Row=row;Check(await owner.BeforeRequestAsync(peer)==null&&!await owner.StartAsync()&&provider.Reads==3,"no restart or new read after revocation");
        Check(await owner.StopAsync()&&await owner.StopAsync()&&provider.Disposals==1,"exact watcher terminated once");
        provider=new(row);owner=Owner(provider);
        Check(await owner.StartAsync(),"watch cancellation fixture");
        provider.Change!();Check(owner.Token.IsCancellationRequested&&await owner.BeforeRequestAsync(peer)==null&&provider.Reads==1,"watch callback cancels before request");
        Check(await owner.StopAsync(),"watch canceled cleanup");
        provider=new(row){ChangeDuringWatch=true};owner=Owner(provider);
        Check(!await owner.StartAsync()&&provider.Reads==0&&owner.Token.IsCancellationRequested&&await owner.StopAsync()&&provider.Disposals==1,"change during watch startup fails closed");
        provider=new(row){WatchFail=true};owner=Owner(provider);
        Check(!await owner.StartAsync()&&provider.Reads==0&&owner.Token.IsCancellationRequested&&await owner.StopAsync(),"failed watcher refuses all route reads");
        provider=new(row);owner=Owner(provider);
        Check(await owner.StartAsync()&&await owner.BeforeRequestAsync(peer with{RemoteFingerprint=new string('E',64)})==null&&
            owner.Token.IsCancellationRequested&&provider.Reads==1&&await owner.StopAsync(),"changed exact peer scope revoked before fresh read");
        using var release=new ManualResetEventSlim();
        provider=new(row);owner=Owner(provider,100);
        Check(await owner.StartAsync(),"timed native proof fixture");
        provider.Block=release;
        try
        {
            Check(await owner.BeforeRequestAsync(peer)==null&&owner.Token.IsCancellationRequested,"bounded stalled read cancels route");
            Check(await owner.BeforeRequestAsync(peer)==null&&provider.Reads==2&&!await owner.StopAsync()&&provider.Disposals==0,
                "no replacement native worker or false terminal cleanup");
        }
        finally{release.Set();}
        Check(SpinWait.SpinUntil(()=>Volatile.Read(ref provider.Disposals)==1,TimeSpan.FromSeconds(3))&&await owner.StopAsync(),"deferred exact watcher cleanup after stalled read exits");
        using var cancel=new CancellationTokenSource();
        provider=new(row);owner=Owner(provider,cancel:cancel.Token);Check(await owner.StartAsync(),"external cancellation proof fixture");
        cancel.Cancel();Check(owner.Token.IsCancellationRequested&&await owner.BeforeRequestAsync(peer)==null&&await owner.StopAsync(),"external lease cancellation reaches owner without extra read");
    }
    sealed class BoundaryClock:TimeProvider
    {
        internal long Now;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Now;
    }
    static void LeaseBoundaryProof()
    {
        var peer=new Send.PeerScope(new string('F',64),Guid.NewGuid().ToString("D"),"192.168.10.2",24,"192.168.10.3",53317,
            new string('A',64),Alias,new string('B',64),53317);
        foreach(var delta in new[]{1999L,2000L})
        {
            var clock=new BoundaryClock();var gate=new Send(peer,[A],TimeSpan.FromSeconds(2),clock);
            var p=gate.BeginPrepare(Approve(gate,"a"),peer)!;
            if(!gate.ApplyPrepareResponse(p,peer,200,JsonSerializer.SerializeToUtf8Bytes(new{sessionId="synthetic",files=new Dictionary<string,string>{{"a","opaque-token"}}})))
                throw new InvalidOperationException("deterministic lease fixture");
            var u=gate.BeginUpload("a",peer)!;clock.Now=delta;
            // Host's rounded timer may cancel just before the monotonic boundary.
            // A transport failure before expiry and expiry at boundary both
            // produce terminal uncertain, not ACK or reusable token.
            Check(!gate.CompleteUpload(u,peer,0,A.Bytes,Hash)&&State(gate,"a")==ItemState.Uncertain&&
                gate.State.State==(delta<2000?Phase.Failed:Phase.Expired)&&gate.BeginUpload("a",peer)==null&&
                !gate.CompleteUpload(u,peer,200,A.Bytes,Hash),"deterministic timer before/at lease boundary is uncertain terminal, never retry or late ACK");
        }
    }
    static async Task Main(string[] args)
    {
        if(args.Length>0)
        {
#if CONNECT_SEND_PRIVATE_CANDIDATE
#if CONNECT_OWNED_CACHE_LIFECYCLE_PROOF
            if(args.SequenceEqual(["--protected-ingress"]))
            {
                ProtectedCandidateStage.ReservationIngressProof(Check);
                Console.WriteLine($"PASS outbound protected ingress {checks} checks (test-only, no network)");
                return;
            }
            if(args.SequenceEqual(["--protected-root-lease"]))
            {
                ProtectedCandidateStage.ReservationRootLeaseProof(Check);
                Console.WriteLine($"PASS outbound protected root lease {checks} checks (test-only, no network)");
                return;
            }
            if(args.SequenceEqual(["--protected-reservation-lifecycle"]))
            {
                ProtectedCandidateStage.ReservationLifecycleProof(Check);
                Console.WriteLine($"PASS outbound protected reservation lifecycle {checks} checks (test-only, no network)");
                return;
            }
#endif
            if(args.SequenceEqual(["--protected-stage-cleanup"]))
            {
                ProtectedCandidateStage.CleanupProof(Check);
                Console.WriteLine($"PASS outbound protected stage {checks} checks (test-only, no network)");
                return;
            }
#endif
            throw new InvalidOperationException("Unknown proof argument");
        }
        LeaseBoundaryProof();
        await AuthorityProof();
        PrivateRouteProof();
        string fixture=Path.Combine(Path.GetTempPath(),"wnc-send-tls-proof-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
        string file=Path.Combine(fixture,"sample.bin"),changed=Path.Combine(fixture,"changed.bin");
        File.WriteAllBytes(file,Bytes);File.WriteAllBytes(changed,new byte[Bytes.Length]);string? root=null;
        try
        {
            using(var owner=OwnedReceiveWorkspace.CreateExplicitlyEnabled(fixture,true)!)
            {
                root=owner.Root;owner.BeginStageLocally();using var a=owner.CreateKeyLocally();using var b=owner.CreateKeyLocally();
                using var ar=a.OpenSigningKey();using var br=b.OpenSigningKey();using var receiver=Cert(ar,true);using var sender=Cert(br,false);
                #if CONNECT_SEND_PRIVATE_CANDIDATE
                SmokeInputProof();
                NlmIdentityProof();
                ProtectedCandidateStage.CleanupProof(Check);
#if CONNECT_OWNED_CACHE_LIFECYCLE_PROOF
                ProtectedCandidateStage.ReservationLifecycleProof(Check);
                ProtectedCandidateStage.ReservationRootLeaseProof(Check);
                ProtectedCandidateStage.ReservationIngressProof(Check);
#endif
                HeldCandidateProof(file);
                await CandidateRefusals(receiver,sender);
                await ProtectedOwnerProof(receiver,sender);
#endif
                var pin=Convert.FromHexString(Pin(receiver));var now=DateTimeOffset.UtcNow;
                Check(PinnedLoopbackSendClient.ValidPeer(receiver,pin,now)&&!PinnedLoopbackSendClient.ValidPeer(receiver,pin,now.AddHours(2)),"strict leaf validity and self-signature");
                byte[] tampered=receiver.RawData.ToArray();tampered[^1]^=1;using var wrong=X509CertificateLoader.LoadCertificate(tampered);
                Check(!PinnedLoopbackSendClient.ValidPeer(wrong,SHA256.HashData(tampered),now),"even matching DER pin cannot accept forged self-signature");
                await using var host=await Fixture.Start(fixture,receiver,sender);await Test(host,receiver,sender,file,changed);
            }
            Cleanup(root!);root=null;
        }
        finally
        {
            File.Delete(file);File.Delete(changed);
            if(root==null&&Directory.Exists(fixture)&&!Directory.EnumerateFileSystemEntries(fixture).Any())Directory.Delete(fixture,false);
            else if(Directory.Exists(fixture))Console.Error.WriteLine("Preserved exact synthetic test workspace on failure.");
        }
        Console.WriteLine($"PASS outbound loopback mTLS {checks} checks (test-only)");
    }
}
