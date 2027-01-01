using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WinNotch.Connect.Helper;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;
using Workspace=WinNotch.Connect.Helper.OwnedReceiveWorkspace;

internal static class Program
{
    static int checks;
    static readonly byte[] Bytes=[1,4,9,16];
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        checks++;Console.WriteLine("OK helper host "+label);
    }
    static Process Launch(string exe,params string[] args)
    {
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        foreach(string arg in args)info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new InvalidOperationException("test process start failed");
    }
    static async Task<int> Wait(Process child,int ms=10000)
    {
        using var timeout=new CancellationTokenSource(ms);
        try{await child.WaitForExitAsync(timeout.Token);return child.ExitCode;}
        finally
        {
            if(!child.HasExited){child.Kill(entireProcessTree:false);await child.WaitForExitAsync();}
        }
    }

    sealed class ProofSession: IAsyncDisposable
    {
        readonly NamedPipeServerStream pipe;
        internal readonly Process Child;
        internal ProofFrame Ready=null!;
        ProofSession(NamedPipeServerStream pipe,Process child){this.pipe=pipe;Child=child;}
        internal static async Task<ProofSession> Start(string helper,string parent,int ms=30_000,string? expected=null,string? existing=null)
        {
            string name=ParentOwnedPipe.NewName();
            var pipe=ParentOwnedPipe.Server(name);
            var child=Launch(helper,"--parent-owned-loopback-proof",name,Environment.ProcessId.ToString());
            var session=new ProofSession(pipe,child);
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await pipe.WaitForConnectionAsync(deadline.Token);
                if(!await ParentOwnedPipe.ParentHandshakeAsync(pipe,child.Id,deadline.Token))throw new InvalidOperationException("proof parent handshake");
                await LoopbackProofWire.WriteAsync(pipe,new("start",ParentPath:parent,ExistingRoot:existing,ExpectedPin:expected,LeaseMs:ms),deadline.Token);
                session.Ready=await LoopbackProofWire.ReadAsync(pipe,deadline.Token)??throw new InvalidDataException("receive not ready");
                if(session.Ready.Kind!="ready"||session.Ready.Root==null||session.Ready.Endpoint==null||session.Ready.Fingerprint==null||
                    Path.GetDirectoryName(session.Ready.Root)!=parent||new Uri(session.Ready.Endpoint).Host!="127.0.0.1")
                    throw new InvalidDataException("unexpected proof readiness");
                return session;
            }
            catch{await session.DisposeAsync();throw;}
        }
        internal async Task<ProofFrame> Offer()
        {
            using var timeout=new CancellationTokenSource(5000);
            var result=await LoopbackProofWire.ReadAsync(pipe,timeout.Token);
            if(result?.Kind!="offer")throw new InvalidOperationException("no offer");
            return result;
        }
        internal async Task Decide(ProofFrame offer,string[] ids)
        {
            using var timeout=new CancellationTokenSource(3000);
            await LoopbackProofWire.WriteAsync(pipe,new("decision",OfferId:offer.OfferId,Selected:ids),timeout.Token);
        }
        internal async Task Stop()
        {
            using var timeout=new CancellationTokenSource(3000);
            await LoopbackProofWire.WriteAsync(pipe,new("stop"),timeout.Token);
            Check(await Wait(Child)==0,"explicit stop exits helper");
        }
        public async ValueTask DisposeAsync()
        {pipe.Dispose();try{await Wait(Child);}finally{Child.Dispose();}}
    }

    static X509Certificate2 ClientCert(RSA rsa,DateTimeOffset? expires=null)
    {
        var req=new CertificateRequest("CN=Synthetic peer",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.2")},true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),expires??DateTimeOffset.UtcNow.AddHours(1));
    }
    // Native LocalSend v1.19.x creates a self-signed RSA2048 certificate without
    // explicit EKU, KeyUsage or SAN. This is an independently generated fixture.
    static X509Certificate2 NativeShapeClientCert(RSA rsa,DateTimeOffset? notBefore=null,DateTimeOffset? notAfter=null)
    {
        var req=new CertificateRequest("CN=LocalSend User",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var now=DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(notBefore??now.AddDays(-2),notAfter??now.AddHours(1));
    }
    static bool TimeValidAt(X509Certificate2 cert,DateTimeOffset time)=>
        time>=cert.NotBefore.ToUniversalTime()&&time<=cert.NotAfter.ToUniversalTime();
    static void CheckReceiverIssuance(RSA rsa)
    {
        var issued=DateTimeOffset.FromUnixTimeSeconds(1798675200);
        using var cert=LoopbackReceiveHost.CreateReceiverCertificate(rsa,IPAddress.Loopback,true,issued);
        Check(cert.NotBefore.ToUniversalTime()==issued.AddMinutes(-5)&&cert.NotAfter.ToUniversalTime()==issued.AddHours(1),"deterministic receiver issuance window only backdated five minutes");
        Check(TimeValidAt(cert,issued.AddSeconds(-112)),"receiver certificate valid with observed 112-second peer clock lag");
        Check(TimeValidAt(cert,issued.AddMinutes(-5))&&!TimeValidAt(cert,issued.AddMinutes(-5).AddSeconds(-1))&&
            !TimeValidAt(cert,issued.AddHours(1).AddSeconds(1)),"strict validity boundaries remain bounded");
        var san=cert.Extensions.Cast<X509Extension>().Single(e=>e.Oid?.Value=="2.5.29.17");
        var usages=cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single();
        Check(new X509SubjectAlternativeNameExtension(san.RawData,san.Critical).EnumerateIPAddresses().Single().Equals(IPAddress.Loopback)&&
            usages.EnhancedKeyUsages.Cast<Oid>().Single().Value=="1.3.6.1.5.5.7.3.1"&&cert.HasPrivateKey,
            "receiver SAN server EKU and signing key preserved");
    }
    static string Pin(X509Certificate2 cert)=>Convert.ToHexString(SHA256.HashData(cert.RawData));
    static HttpClient Client(ProofFrame ready,X509Certificate2? sender,string? pin=null,TimeSpan? peerClockOffset=null)
    {
        var expected=Convert.FromHexString(pin??ready.Fingerprint!);
        var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(5),
            SslOptions=new SslClientAuthenticationOptions{
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,AllowTlsResume=false,
                ClientCertificates=sender==null?new X509CertificateCollection():new X509CertificateCollection{sender},
                LocalCertificateSelectionCallback=(_,_,_,_,_)=>sender!,
                CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                RemoteCertificateValidationCallback=(_,cert,_,errors)=>cert!=null&&(errors&~SslPolicyErrors.RemoteCertificateChainErrors)==0&&
                    CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.GetRawCertData()),expected)&&
                    ReceiverTimeValid(cert,DateTimeOffset.UtcNow+(peerClockOffset??TimeSpan.Zero))
            }};
        return new(handler){BaseAddress=new Uri(ready.Endpoint!),Timeout=TimeSpan.FromSeconds(12),
            DefaultRequestVersion=HttpVersion.Version11,DefaultVersionPolicy=HttpVersionPolicy.RequestVersionExact};
    }
    static bool ReceiverTimeValid(X509Certificate cert,DateTimeOffset now)
    {using var leaf=X509CertificateLoader.LoadCertificate(cert.GetRawCertData());return TimeValidAt(leaf,now);}
    static StringContent Metadata(string claim)=>new(JsonSerializer.Serialize(new{info=new{alias="Synthetic untrusted peer",
        version="2.2",protocol="https",fingerprint=claim},files=new Dictionary<string,object>{{"a",new{
        id="a",fileName="test.png",size=Bytes.Length,fileType="image/png",sha256=Convert.ToHexString(SHA256.HashData(Bytes))}}}}),Encoding.UTF8,"application/json");
    static StringContent Registration(string claim)=>new(JsonSerializer.Serialize(new{alias="Synthetic untrusted registration",version="2.2",
        deviceModel="Synthetic",deviceType="mobile",fingerprint=claim,port=53317,protocol="https",download=true}),Encoding.UTF8,"application/json");
    static async Task FailedTls(HttpClient client,string label)
    {
        try{using var response=await client.GetAsync(Proto.PreparePath);Check(false,label);}
        catch(HttpRequestException){Check(true,label);}
    }

    static void Cleanup(string root)
    {
        // Only exact root returned by our synthetic helper or locally created here; validate and
        // reconcile via owner boundary first, then remove only exact empty known directories/files.
        using(var owner=Workspace.OpenExplicitlyEnabled(root,true)!)
            Check(!Directory.EnumerateFileSystemEntries(owner.KeysRoot).Any()&&!Directory.EnumerateFileSystemEntries(owner.StageRoot).Any(),"owner workspace reopened, empty and key journal clear");
        Directory.Delete(Path.Combine(root,"stage"),false);
        Directory.Delete(Path.Combine(root,"keys"),false);
        File.Delete(Path.Combine(root,"root.marker"));
        File.Delete(Path.Combine(root,"root.lock"));
        Directory.Delete(root,false);
    }

    static async Task DeadlineDuringSave(X509Certificate2 sender)
    {
        string parent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"wnc-candidate-"+Guid.NewGuid().ToString("N"));
        var paths=Workspace.PrepareSyntheticCandidateRootLocally(parent);
        string destination=Path.Combine(paths.ExportRoot,"deadline-save.txt");
        var owner=Workspace.OpenExplicitlyEnabled(paths.Root,true)!;
        await using(var host=await LoopbackReceiveHost.StartExplicitAsync(owner,(offer,_)=>Task.FromResult<Proto.LocalDecision?>(new(offer.Offer,["a"])),
            null,TimeSpan.FromSeconds(6),CancellationToken.None,preserveAccepted:true))
        {
            var expiry=host.StopNetworkOnExpiryAsync();
            var ready=new ProofFrame("ready",Endpoint:host.Address.AbsoluteUri,Fingerprint:host.Fingerprint);
            using var client=Client(ready,sender);
            using var prepare=await client.PostAsync(Proto.PreparePath,Metadata(Pin(sender)));
            Check(prepare.StatusCode==HttpStatusCode.OK,"deadline proof explicit synthetic admission");
            var admission=JsonSerializer.Deserialize<Proto.AdmissionBody>(await prepare.Content.ReadAsStringAsync())!;
            using var upload=await client.PostAsync(Proto.UploadPath+"?sessionId="+admission.SessionId+"&fileId=a&token="+admission.Files["a"],new ByteArrayContent(Bytes));
            Check(upload.StatusCode==HttpStatusCode.OK&&host.ReadyLocally().Count==1,"deadline proof actual ready bytes");
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            LocalFileExport.BeforeCommitForProof=()=>{entered.TrySetResult();return release.Task;};
            var save=host.SaveLocally("a",destination,paths.ExportRoot,host.Lifetime);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
                Check(!save.IsCompleted&&!File.Exists(destination),"actual Save As held after owned partial copy, before atomic publish");
                await expiry.WaitAsync(TimeSpan.FromSeconds(12));
                using var fresh=Client(ready,sender);
                await FailedTls(fresh,"lease deadline closed listener independently of held local Save");
                Check(!save.IsCompleted&&host.ReadyLocally().Count==1,"held export preserves ready bytes after independent network stop");
            }
            finally{release.TrySetResult();LocalFileExport.BeforeCommitForProof=null;}
            try{await save;Check(false,"expired held export canceled");}
            catch(OperationCanceledException){Check(!File.Exists(destination)&&!Directory.GetFiles(paths.ExportRoot,"*.partial").Any()&&host.ReadyLocally().Count==1,"expired held export cancels publish and retains ready bytes");}
            Check(await host.SaveLocally("a",destination,paths.ExportRoot,CancellationToken.None)==LocalFileExport.Outcome.Saved&&
                File.ReadAllBytes(destination).SequenceEqual(Bytes),"explicit local retry after deadline verifies exact bytes");
        }
        File.Delete(destination);Cleanup(paths.Root);Directory.Delete(paths.ExportRoot,false);
        File.Delete(Path.Combine(parent,"candidate.marker"));File.Delete(Path.Combine(parent,"root.pointer"));Directory.Delete(parent,false);
    }

    sealed record DeathInfo(string Root,int ChildPid,long StartTicks);
    static async Task DeathParent(string helper,string parent,string marker)
    {
        var session=await ProofSession.Start(helper,parent,30_000);
        using var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(file,new DeathInfo(session.Ready.Root!,session.Child.Id,session.Child.StartTime.ToUniversalTime().Ticks));
        file.Flush(flushToDisk:true);
        file.Dispose();
        GC.KeepAlive(session);
        Environment.Exit(0); // genuine parent process death, no disposal/stop frame
    }

    static async Task<int> Main(string[] args)
    {
        try
        {
            if(args.Length==4&&args[0]=="--death-parent"){await DeathParent(args[1],args[2],args[3]);return 0;}
            if(args.Length!=2||!Path.IsPathFullyQualified(args[0])||!Path.IsPathFullyQualified(args[1]))return 2;
            await Run(args[0],args[1]);Console.WriteLine("PASS helper host "+checks+" checks");return 0;
        }
        catch(Exception e){Console.Error.WriteLine("FAIL helper host "+e.GetType().Name+" (0x"+e.HResult.ToString("X8")+")");return 1;}
    }

    static async Task Run(string helper,string defaultHelper)
    {
        await DiscoveryChecks.Run(Check);
        await RetentionChecks.Run(Check);
        var parent=Path.Combine(Path.GetTempPath(),"wnc-host-proof-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            using(var off=Launch(defaultHelper))Check(await Wait(off)==0,"default off exits");
            using(var blocked=Launch(defaultHelper,"--parent-owned-loopback-proof",ParentOwnedPipe.NewName(),Environment.ProcessId.ToString()))
                Check(await Wait(blocked)==2,"production default excludes proof route");
            Check(!Directory.EnumerateFileSystemEntries(parent).Any(),"default off creates no fixture files");

            // StartExplicitAsync owns the workspace on entry even if validation fails before
            // allocating a stage or key. Prove a second open succeeds without relying on process exit.
            for(int invalid=0;invalid<3;invalid++)
            {
                var abandoned=Workspace.CreateExplicitlyEnabled(parent,true)!;
                string abortedRoot=abandoned.Root;
                using var token=new CancellationTokenSource();
                if(invalid==0)token.Cancel();
                try
                {
                    await using var unexpected=await LoopbackReceiveHost.StartExplicitAsync(abandoned,(_,_)=>Task.FromResult<Proto.LocalDecision?>(null),
                        invalid==2?"bad":null,invalid==1?TimeSpan.Zero:TimeSpan.FromSeconds(10),token.Token);
                    Check(false,"invalid owner startup");
                }
                catch(Exception e) when(invalid==0&&e is OperationCanceledException||invalid!=0&&e is ArgumentException)
                {
                    Check(true,invalid==0?"canceled start refused":invalid==1?"invalid receive lease refused":"invalid expected pin refused");
                }
                Cleanup(abortedRoot);
            }

            string senderRoot;
            var sender=Workspace.CreateExplicitlyEnabled(parent,true)!;
            senderRoot=sender.Root;
            using(sender)
            {
                sender.BeginStageLocally();
                using var a=sender.CreateKeyLocally();using var b=sender.CreateKeyLocally();
                using var aRsa=a.OpenSigningKey();using var bRsa=b.OpenSigningKey();
                using var certA=NativeShapeClientCert(aRsa);using var certB=ClientCert(bRsa);
                CheckReceiverIssuance(aRsa);
                using(var future=NativeShapeClientCert(aRsa,DateTimeOffset.UtcNow.AddMinutes(2)))
                    Check(!LoopbackReceiveHost.ValidClient(future,null,SslPolicyErrors.None,null),"future native client remains rejected");
                await DeadlineDuringSave(certA);
                using(var weak=RSA.Create(1024))
                using(var weakCert=ClientCert(weak))
                    Check(!LoopbackReceiveHost.ValidClient(weakCert,null,SslPolicyErrors.None,null),"weak RSA client policy rejected");
                using(var expired=ClientCert(aRsa,DateTimeOffset.UtcNow.AddDays(-1)))
                    Check(!LoopbackReceiveHost.ValidClient(expired,null,SslPolicyErrors.None,null),"expired client policy rejected");
                string root,previousReceiverPin;
                await using(var session=await ProofSession.Start(helper,parent))
                {
                    root=session.Ready.Root!;
                    previousReceiverPin=session.Ready.Fingerprint!;
                    using var client=Client(session.Ready,certA,peerClockOffset:TimeSpan.FromSeconds(-112));
                    using var wrong=Client(session.Ready,certB);
                    using var missing=Client(session.Ready,null);
                    using var wrongReceiver=Client(session.Ready,certA,new string('0',64));
                    using(var valid=await client.GetAsync(Proto.PreparePath))
                        Check(valid.StatusCode==HttpStatusCode.MethodNotAllowed,"unknown strong TLS identity preflight (not paired)");
                    await FailedTls(missing,"client certificate required");
                    await FailedTls(wrongReceiver,"receiver pin mismatch rejected");
                    using(var plain=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(5)})
                    {
                        try{using var response=await plain.GetAsync(new UriBuilder(session.Ready.Endpoint!){Scheme="http"}.Uri);
                            Check(!response.IsSuccessStatusCode,"clear HTTP refused");}
                        catch(HttpRequestException){Check(true,"clear HTTP connection refused");}
                    }
                    using(var mismatch=await client.PostAsync(Proto.PreparePath,Metadata(Pin(certB))))
                        Check(mismatch.StatusCode==HttpStatusCode.Forbidden,"native claim mismatch rejected");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For","192.0.2.77");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-Proto","http");
                    using(var registration=await client.PostAsync(LocalSendDiscovery.RegisterPath,Registration(Pin(certA))))
                    {
                        var actual=JsonSerializer.Deserialize<LocalSendDiscovery.ReceiverInfo>(await registration.Content.ReadAsStringAsync());
                        Check(registration.StatusCode==HttpStatusCode.OK&&actual!=null&&actual.Fingerprint==session.Ready.Fingerprint&&
                            actual.Port==new Uri(session.Ready.Endpoint!).Port&&actual.Protocol=="https"&&!actual.Download,
                            "wire register actual receiver cert/live loopback port, no download");
                    }
                    using(var mismatch=await wrong.PostAsync(LocalSendDiscovery.RegisterPath,Registration(Pin(certA))))
                        Check(mismatch.StatusCode==HttpStatusCode.Forbidden,"wire register claimed fingerprint mismatch refused");
                    using(var validOther=await wrong.PostAsync(LocalSendDiscovery.RegisterPath,Registration(Pin(certB))))
                        Check(validOther.StatusCode==HttpStatusCode.OK,"wire register unknown alternate cert remains unpaired");
                    Check(!Directory.EnumerateFileSystemEntries(Path.Combine(root,"stage")).Any(),"register creates no transfer or staging");
                    var rejected=client.PostAsync(Proto.PreparePath,Metadata(Pin(certA)));
                    var offer=await session.Offer();
                    Check(offer.Fingerprint==Pin(certA)&&offer.Peer=="127.0.0.1"&&offer.Files?.Length==1&&offer.Files[0].Name=="test.png",
                        "local offer exact metadata from actual cert/socket, no spoofed header");
                    Check(!rejected.IsCompleted&&!Directory.EnumerateFileSystemEntries(Path.Combine(root,"stage")).Any(),"offer waits for explicit local decision; no staged payload");
                    await session.Decide(offer,[]);
                    using(var denied=await rejected)Check(denied.StatusCode==HttpStatusCode.Forbidden,"explicit reject returns403");
                    Check(!Directory.EnumerateFileSystemEntries(Path.Combine(root,"stage")).Any(),"rejected offer publishes no payload");
                    var prepare=client.PostAsync(Proto.PreparePath,Metadata(Pin(certA)));
                    offer=await session.Offer();
                    await session.Decide(offer,["a"]);
                    Proto.AdmissionBody admission;
                    using(var response=await prepare)
                    {
                        Check(response.StatusCode==HttpStatusCode.OK,"explicit file consent admits");
                        admission=JsonSerializer.Deserialize<Proto.AdmissionBody>(await response.Content.ReadAsStringAsync())!;
                    }
                    string upload=Proto.UploadPath+"?sessionId="+admission.SessionId+"&fileId=a&token="+admission.Files["a"];
                    using(var stolen=await wrong.PostAsync(upload,new ByteArrayContent(Bytes)))
                        Check(stolen.StatusCode==HttpStatusCode.Forbidden,"unknown alternate TLS cert cannot reuse token");
                    using(var sent=await client.PostAsync(upload,new ByteArrayContent(Bytes)))
                        Check(sent.StatusCode==HttpStatusCode.OK,"consented synthetic upload");
                    var stages=Directory.GetFiles(Path.Combine(root,"stage"),"*.ready",SearchOption.AllDirectories);
                    Check(stages.Length==1&&File.ReadAllBytes(stages[0]).SequenceEqual(Bytes),"exact staged bytes, no external export");
                    using(var replay=await client.PostAsync(upload,new ByteArrayContent(Bytes)))
                        Check(replay.StatusCode==HttpStatusCode.Forbidden,"single-use wire admission");
                    await session.Stop();
                }
                Cleanup(root);

                await using(var session=await ProofSession.Start(helper,parent,30_000,Pin(certA)))
                {
                    root=session.Ready.Root!;
                    using var known=Client(session.Ready,certA);using var wrong=Client(session.Ready,certB);
                    Check(session.Ready.Fingerprint!=previousReceiverPin,"new receive lease has a fresh identity");
                    using(var stale=Client(session.Ready,certA,previousReceiverPin))
                        await FailedTls(stale,"stale discovery pin fails closed; only fresh selection works");
                    using(var valid=await known.GetAsync(Proto.PreparePath))Check(valid.StatusCode==HttpStatusCode.MethodNotAllowed,"known expected pin positive TLS");
                    await FailedTls(wrong,"known expected pin mismatch rejected at TLS");
                    await session.Stop();
                }
                Cleanup(root);

                await using(var session=await ProofSession.Start(helper,parent,4000))
                {
                    root=session.Ready.Root!;
                    using var client=Client(session.Ready,certA);
                    var pending=client.PostAsync(Proto.PreparePath,Metadata(Pin(certA)));
                    _=await session.Offer();
                    Check(await Wait(session.Child,10000)==0,"receive deadline exits helper during unresolved consent");
                    try{using var result=await pending;Check(!result.IsSuccessStatusCode,"deadline cannot approve pending offer");}
                    catch(HttpRequestException){Check(true,"deadline aborts pending offer");}
                }
                Cleanup(root);
            }
            Cleanup(senderRoot);

            string badRoot;
            using(var owner=Workspace.CreateExplicitlyEnabled(parent,true)!)
            {
                badRoot=owner.Root;
                Workspace.WriteRecord(Path.Combine(owner.StageRoot,"ambiguous.partial"),"synthetic preserve",new System.Security.Principal.SecurityIdentifier(owner.OwnerSid));
            }
            try{await using var unexpected=await ProofSession.Start(helper,parent,30_000,existing:badRoot);Check(false,"ambiguous recovery");}
            catch(InvalidDataException){Check(true,"ambiguous owner recovery refuses host startup");}
            Check(File.ReadAllText(Path.Combine(badRoot,"stage","ambiguous.partial"))=="synthetic preserve","ambiguous payload preserved");
            File.Delete(Path.Combine(badRoot,"stage","ambiguous.partial")); // exact synthetic file
            Cleanup(badRoot);

            string marker=Path.Combine(parent,"death.json"),exe=Environment.ProcessPath!;
            var args=new List<string>();
            if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))args.Add(Assembly.GetExecutingAssembly().Location);
            args.AddRange(["--death-parent",helper,parent,marker]);
            using(var child=Launch(exe,args.ToArray()))Check(await Wait(child)==0,"actual synthetic parent exits without stop");
            var death=JsonSerializer.Deserialize<DeathInfo>(File.ReadAllText(marker))!;
            File.Delete(marker);
            try
            {
                using var orphan=Process.GetProcessById(death.ChildPid);
                if(orphan.StartTime.ToUniversalTime().Ticks==death.StartTicks)
                {
                    using var end=new CancellationTokenSource(10_000);
                    await orphan.WaitForExitAsync(end.Token); // never kill process looked up by PID
                }
            }
            catch(ArgumentException){}
            Check(true,"helper exits after actual parent death/pipe EOF");
            Cleanup(death.Root);
            Check(!Directory.EnumerateFileSystemEntries(parent).Any(),"no synthetic roots or journals left");
            Directory.Delete(parent,false);
        }
        finally
        {
            if(Directory.Exists(parent))
            {
                if(!Directory.EnumerateFileSystemEntries(parent).Any())Directory.Delete(parent,false);
                else Console.Error.WriteLine("Preserved synthetic helper fixture "+parent);
            }
        }
    }
}
