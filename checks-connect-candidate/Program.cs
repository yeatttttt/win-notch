using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WinNotch.Integration.Connect;
using WinNotch.Connect.Helper;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;
using Workspace=WinNotch.Connect.Helper.OwnedReceiveWorkspace;

internal static class Program
{
    static int checks;
    static readonly byte[] Bytes=[4,8,15,16,23,42];
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException(label);checks++;Console.WriteLine("OK integrated candidate "+label);}
    static async Task Until(Func<bool> condition,string label,int ms=10000)
    {
        using var timeout=new CancellationTokenSource(ms);
        while(!condition())await Task.Delay(25,timeout.Token);
        Check(true,label);
    }
    static bool Refused(Action action)
    {try{action();return false;}catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException){return true;}}
    static string NewParent()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"wnc-candidate-"+Guid.NewGuid().ToString("N"));
    static string Root(string parent)
    {
        string id=File.ReadAllLines(Path.Combine(parent,"root.pointer"))[2];
        if(id.Length!=64||!id.All(Uri.IsHexDigit))throw new InvalidDataException();
        return Path.Combine(parent,Workspace.RootPrefix+id);
    }

    static X509Certificate2 Sender(RSA rsa)
    {
        var req=new CertificateRequest("CN=Synthetic candidate sender",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.2")},true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
    }
    static string Pin(X509Certificate2 cert)=>Convert.ToHexString(SHA256.HashData(cert.RawData));
    static HttpClient Client(string endpoint,string fingerprint,X509Certificate2 sender)
    {
        byte[] pin=Convert.FromHexString(fingerprint);
        return new(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(5),
            SslOptions=new SslClientAuthenticationOptions{EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,AllowTlsResume=false,
                ClientCertificates=new X509CertificateCollection{sender},LocalCertificateSelectionCallback=(_,_,_,_,_)=>sender,
                CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                RemoteCertificateValidationCallback=(_,c,_,errors)=>c!=null&&(errors&~SslPolicyErrors.RemoteCertificateChainErrors)==0&&
                    CryptographicOperations.FixedTimeEquals(SHA256.HashData(c.GetRawCertData()),pin)
            }}){BaseAddress=new Uri(endpoint),Timeout=TimeSpan.FromSeconds(20),DefaultRequestVersion=HttpVersion.Version11,
                DefaultVersionPolicy=HttpVersionPolicy.RequestVersionExact};
    }
    static StringContent Metadata(string fingerprint,bool second=false)
    {
        var files=new Dictionary<string,object>{{"a",new{id="a",fileName="synthetic.txt",size=Bytes.Length,fileType="text/plain",sha256=Convert.ToHexString(SHA256.HashData(Bytes))}}};
        if(second)files.Add("b",new{id="b",fileName="held.txt",size=Bytes.Length,fileType="text/plain"});
        return new(JsonSerializer.Serialize(new{info=new{alias="Synthetic untrusted sender",version="2.2",protocol="https",fingerprint},files}),Encoding.UTF8,"application/json");
    }
    static string Upload(Proto.AdmissionBody admission,string id)=>Proto.UploadPath+"?sessionId="+admission.SessionId+"&fileId="+id+"&token="+admission.Files[id];
    static async Task Transfer(ConnectReceiveController c,X509Certificate2 sender)
    {
        using var client=Client(c.Snapshot.ReceiveEndpoint!,c.Snapshot.ReceiverFingerprint!,sender);
        var pending=client.PostAsync(Proto.PreparePath,Metadata(Pin(sender)));
        await Until(()=>c.Snapshot.Offer!=null,"real helper UI controller receives exact offer");
        var offer=c.Snapshot.Offer!;
        Check(offer.Fingerprint==Pin(sender)&&offer.Peer=="127.0.0.1"&&offer.Files.Single().Name=="synthetic.txt","actual controller consent metadata");
        await c.DecideAsync(offer.OfferId,["a"]);
        using var prepare=await pending;
        Check(prepare.StatusCode==HttpStatusCode.OK,"explicit parent controller consent admits");
        var admission=JsonSerializer.Deserialize<Proto.AdmissionBody>(await prepare.Content.ReadAsStringAsync())!;
        using var uploaded=await client.PostAsync(Upload(admission,"a"),new ByteArrayContent(Bytes));
        Check(uploaded.StatusCode==HttpStatusCode.OK,"actual helper synthetic file upload");
        await Until(()=>c.Snapshot.Ready.Count==1,"controller receives ready metadata");
    }

    static async Task Start(ConnectReceiveController c)
    {
        await c.RefreshInterfacesAsync();
        Check(c.Snapshot.Interfaces.Count==1&&c.Snapshot.Interfaces[0].Address=="127.0.0.1","loopback candidate no NIC enumeration");
        await c.StartAsync(c.Snapshot.Interfaces.Single());
        if(c.Snapshot.State!=ConnectReceiveState.Receiving)Console.Error.WriteLine("Start status "+c.Snapshot.State+"/"+c.Snapshot.Error);
        Check(c.HelperPackageForProof?.StageRoot!=null&&Directory.Exists(c.HelperPackageForProof.StageRoot),"actual child uses private verified staged package");
        Check(c.Snapshot.State==ConnectReceiveState.Receiving&&c.Snapshot.LeaseExpiresAt!=null&&c.Snapshot.ReceiveEndpoint!=null&&
            c.Snapshot.ReceiverFingerprint?.Length==64,"actual controller starts verified helper lease");
    }

    static void CleanupWorkspace(string root)
    {
        using(var owner=Workspace.OpenExplicitlyEnabled(root,true)!)
            Check(!Directory.EnumerateFileSystemEntries(owner.StageRoot).Any()&&!Directory.EnumerateFileSystemEntries(owner.KeysRoot).Any(),"exact workspace empty and journal-free");
        Directory.Delete(Path.Combine(root,"stage"),false);Directory.Delete(Path.Combine(root,"keys"),false);
        File.Delete(Path.Combine(root,"root.marker"));File.Delete(Path.Combine(root,"root.lock"));Directory.Delete(root,false);
    }
    static void CleanupCandidate(string parent)
    {
        CleanupWorkspace(Root(parent));Directory.Delete(Path.Combine(parent,"exports"),false);
        File.Delete(Path.Combine(parent,"root.pointer"));File.Delete(Path.Combine(parent,"candidate.marker"));Directory.Delete(parent,false);
    }

    // Synthetic proof cleanup only: exact child-reported owned wrapper, verified source manifest,
    // file hashes, no extra entries/reparse, and no recursion. Never a production scavenger.
    static void CleanupDeathPackage(string parent,string wrapper,string digest,string version)
    {
        if(Path.GetDirectoryName(wrapper)!=parent||!Path.GetFileName(wrapper).StartsWith("wnc-helper-",StringComparison.Ordinal)||
            Path.GetFileName(wrapper).Length!="wnc-helper-".Length+64)throw new InvalidDataException("unexpected proof package");
        HelperPackageManifest.ValidateTrustedBase(wrapper);
        string payload=Path.Combine(wrapper,"payload"),manifest=Path.Combine(wrapper,"package.manifest.json");
        var names=Directory.EnumerateFileSystemEntries(wrapper).Select(Path.GetFileName).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
        if(!names.SequenceEqual(new[]{"package.manifest.json","payload"}))throw new InvalidDataException("unexpected proof wrapper");
        _=HelperPackageManifest.Verify(payload,manifest,digest,version);
        var entries=JsonSerializer.Deserialize<HelperPackageManifest.Manifest>(File.ReadAllText(manifest))!.Files;
        var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in entries)
        {
            string file=Path.Combine(payload,entry.RelativePath.Replace('/',Path.DirectorySeparatorChar));
            for(string? dir=Path.GetDirectoryName(file);dir!=null&&dir!=payload;dir=Path.GetDirectoryName(dir))dirs.Add(dir);
            File.Delete(file);
        }
        foreach(string dir in dirs.OrderByDescending(x=>x.Length))Directory.Delete(dir,false);
        Directory.Delete(payload,false);File.Delete(manifest);Directory.Delete(wrapper,false);
        Check(true,"exact verified synthetic orphan package removed by proof owner only");
    }
    sealed record DeathInfo(string Endpoint,string Fingerprint,int Pid,long StartTicks,string PackageStage);
    static async Task DeathParent(string[] args)
    {
        // Test process only; intentionally bypass Dispose after explicit synthetic consent and ready
        // signal, while outer test sender has a second upload body held active.
        var c=new ConnectReceiveController(args[1],args[2],args[3],args[4],args[5],"loopback");
        await Start(c);
        var identity=c.HelperIdentityForProof!.Value;
        using(var file=new FileStream(args[6],FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(file,new DeathInfo(c.Snapshot.ReceiveEndpoint!,c.Snapshot.ReceiverFingerprint!,identity.Pid,identity.StartTicks,c.HelperPackageForProof!.StageRoot!));
            file.Flush(true);
        }
        await Until(()=>c.Snapshot.Offer!=null,"death parent offer");
        await c.DecideAsync(c.Snapshot.Offer!.OfferId,["a","b"]);
        await Until(()=>c.Snapshot.Ready.Any(f=>f.Id=="a"),"death parent ready first file");
        await Until(()=>File.Exists(args[7]),"death parent active-upload signal");
        GC.KeepAlive(c);Environment.Exit(0);
    }
    sealed class HeldContent:HttpContent
    {
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override bool TryComputeLength(out long length){length=Bytes.Length;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>Write(stream,CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken cancel)=>Write(stream,cancel);
        async Task Write(Stream stream,CancellationToken cancel)
        {await stream.WriteAsync(Bytes.AsMemory(0,1),cancel);await stream.FlushAsync(cancel);await Release.Task.WaitAsync(cancel);await stream.WriteAsync(Bytes.AsMemory(1),cancel);}
    }

    static async Task<int> Main(string[] args)
    {
        try
        {
            if(args.Length==8&&args[0]=="--death-parent"){await DeathParent(args);return 0;}
            if(args.Length==5&&args[0] is "--idle-expiry" or "--idle-expiry-benign"){await IdleExpiry(args[1],args[2],args[3],args[4],args[0]=="--idle-expiry-benign");Console.WriteLine("PASS idle expiry "+checks+" checks");return 0;}
            if(args.Length!=1||!Path.IsPathFullyQualified(args[0]))return 2;
            await Run(args[0]);Console.WriteLine("PASS integrated candidate "+checks+" checks");return 0;
        }
        catch(Exception e){Console.Error.WriteLine("FAIL integrated candidate "+e.GetType().Name+" (0x"+e.HResult.ToString("X8")+")");return 1;}
    }
    static async Task IdleExpiry(string helperRoot,string manifest,string digest,string version,bool benignOuter)
    {
        string parent=NewParent();
        try
        {
            if(benignOuter)
            {
                _=Workspace.PrepareSyntheticCandidateRootLocally(parent);
                var dir=new DirectoryInfo(parent);var acl=dir.GetAccessControl();
                if(acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Count==2)
                {
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),
                        FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,AccessControlType.Allow));
                    dir.SetAccessControl(acl); // new synthetic test fixture only, never actual candidate
                }
                Check(dir.GetAccessControl().GetAccessRules(true,true,typeof(SecurityIdentifier)).Count==3,"synthetic outer grants exactly one benign read/traverse ACE");
                HelperPackageManifest.ValidateCandidateContainer(parent);
            }
            await using(var c=new ConnectReceiveController(parent,helperRoot,manifest,digest,version,"loopback",leaseMs:3000))
            {
                for(int attempt=0;attempt<(benignOuter?2:4);attempt++)
                {
                    await Start(c);
                    string wrapper=c.HelperPackageForProof!.StageRoot!;
                    await Until(()=>c.Snapshot.State is ConnectReceiveState.Off or ConnectReceiveState.Error,"natural idle lease reaches terminal without user Stop",25000);
                    Console.WriteLine("Idle "+attempt+" terminal "+c.Snapshot.State+"/"+c.Snapshot.Error+" "+c.LastCleanupForProof);
                    Check(c.Snapshot.State==ConnectReceiveState.Off&&c.HelperIdentityForProof==null&&!Directory.Exists(wrapper),
                        "natural idle expiry permits clean restart and exact package removal");
                }
            }
            CleanupCandidate(parent);
        }
        finally{if(Directory.Exists(parent))Console.Error.WriteLine("Preserved synthetic idle fixture "+parent);}
    }

    sealed class NonPumpingContext:SynchronizationContext
    {
        public override void Post(SendOrPostCallback d,object? state){}
    }
    static async Task Run(string helperRoot)
    {
        string fixture=Path.Combine(Path.GetTempPath(),"wnc-integrated-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string parent=NewParent(),deathParent=NewParent();
        try
        {
            string version=FileVersionInfo.GetVersionInfo(Path.Combine(helperRoot,"WinNotch.Connect.Helper.dll")).ProductVersion!;
            string manifest=Path.Combine(fixture,"manifest.json");
            byte[] manifestBytes=HelperPackageManifest.BuildProofManifest(helperRoot,version);
            File.WriteAllBytes(manifest,manifestBytes);
            string digest=Convert.ToHexString(SHA256.HashData(manifestBytes));
            Check(HelperPackageManifest.Verify(helperRoot,manifest,digest,version).Version==version,"pinned full package manifest verified");
            Check(Refused(()=>HelperPackageManifest.Verify(helperRoot,manifest,new string('0',64),version)),"wrong manifest pin rejected");
            Check(Refused(()=>HelperPackageManifest.Verify(helperRoot,manifest,digest,"wrong version")),"wrong version rejected");
            var small=Path.Combine(fixture,"small-package");Directory.CreateDirectory(small);
            foreach(string name in new[]{"WinNotch.Connect.Helper.exe","WinNotch.Connect.Helper.dll"})File.Copy(Path.Combine(helperRoot,name),Path.Combine(small,name));
            string data=Path.Combine(small,"test.txt"),smallManifest=Path.Combine(fixture,"small.json");
            File.WriteAllText(data,"original");byte[] sm=HelperPackageManifest.BuildProofManifest(small,version);File.WriteAllBytes(smallManifest,sm);
            string smDigest=Convert.ToHexString(SHA256.HashData(sm));
            Check(HelperPackageManifest.Verify(small,smallManifest,smDigest,version).Version==version,"synthetic manifest baseline");
            File.WriteAllText(data,"tampered");
            Check(Refused(()=>HelperPackageManifest.Verify(small,smallManifest,smDigest,version)),"changed dependency rejected");
            File.WriteAllText(data,"original");
            string extra=Path.Combine(small,"extra.txt");File.WriteAllText(extra,"extra");
            Check(Refused(()=>HelperPackageManifest.Verify(small,smallManifest,smDigest,version)),"extra dependency rejected");
            File.Delete(extra);File.Delete(data);File.Delete(smallManifest);
            foreach(string name in new[]{"WinNotch.Connect.Helper.exe","WinNotch.Connect.Helper.dll"})File.Delete(Path.Combine(small,name));
            Directory.Delete(small,false);

            string senderRoot;
            using(var owner=Workspace.CreateExplicitlyEnabled(fixture,true)!)
            {
                senderRoot=owner.Root;owner.BeginStageLocally();
                using var key=owner.CreateKeyLocally();using var rsa=key.OpenSigningKey();using var sender=Sender(rsa);
                await using(var c=new ConnectReceiveController(parent,helperRoot,manifest,digest,version,"loopback"))
                {
                    Check(!Directory.Exists(parent)&&c.Snapshot.State==ConnectReceiveState.Off,"controller default off creates no root/process");
                    await Start(c);
                    await Transfer(c,sender);
                    using(var stopped=new CancellationTokenSource()){stopped.Cancel();await c.StopAsync(stopped.Token);}
                    await Until(()=>c.Snapshot.State==ConnectReceiveState.StoppedWithFiles,"canceled caller Stop still stops actual network and retains ready");
                    Check(c.Snapshot.ReceiveEndpoint==null&&c.Snapshot.Ready.Count==1,"network stopped, accepted file remains for local Save");
                    string exports=c.Snapshot.ExportFolder!,existing=Path.Combine(exports,"existing.txt"),saved=Path.Combine(exports,"saved.txt");
                    File.WriteAllText(existing,"untouched");
                    await c.SaveAsync("a",Path.Combine(fixture,"outside.txt"));
                    Check(c.Snapshot.Error=="save-refused"&&!File.Exists(Path.Combine(fixture,"outside.txt")),"outside protected export folder refused");
                    await c.SaveAsync("a",existing);
                    Check(c.Snapshot.Error=="save-refused"&&File.ReadAllText(existing)=="untouched"&&c.Snapshot.Ready.Count==1,"existing destination no overwrite");
                    await c.SaveAsync("a",saved);
                    await Until(()=>c.Snapshot.State==ConnectReceiveState.Off,"saved last retained file exits exact helper");
                    Check(File.ReadAllBytes(saved).SequenceEqual(Bytes),"actual atomic Save As bytes");
                    File.Delete(existing);File.Delete(saved);

                    await Start(c);await Transfer(c,sender);await c.StopAsync();
                    await Until(()=>c.Snapshot.State==ConnectReceiveState.StoppedWithFiles,"second receive stops retaining");
                    await c.DiscardAsync();await Until(()=>c.Snapshot.State==ConnectReceiveState.Off,"explicit discard exits exact helper");
                    Check(c.Snapshot.Ready.Count==0,"discard removes only accepted batch");

                    await Start(c);
                    await Task.WhenAll(c.StopAsync(),c.StopAsync(),c.StopAsync()).WaitAsync(TimeSpan.FromSeconds(15));
                    await Until(()=>c.Snapshot.State==ConnectReceiveState.Off,"concurrent Stop shares verified actual child exit");
                    Check(c.HelperIdentityForProof==null,"terminal Off has no owned child");

                    await Start(c);
                    using var pendingClient=Client(c.Snapshot.ReceiveEndpoint!,c.Snapshot.ReceiverFingerprint!,sender);
                    var pendingPrepare=pendingClient.PostAsync(Proto.PreparePath,Metadata(Pin(sender)));
                    await Until(()=>c.Snapshot.Offer!=null,"pending actual consent before dispatcherless shutdown");
                    string pendingOffer=c.Snapshot.Offer!.OfferId;
                    await Task.Run(()=>{
                        var original=SynchronizationContext.Current;
                        try
                        {
                            SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
                            var decision=c.DecideAsync(pendingOffer,[]);
                            c.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                            try{decision.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();}catch(OperationCanceledException){}
                        }
                        finally{SynchronizationContext.SetSynchronizationContext(original);}
                    }).WaitAsync(TimeSpan.FromSeconds(20));
                    try{using var ended=await pendingPrepare;Check(!ended.IsSuccessStatusCode,"pending consent not admitted on shutdown");}
                    catch(HttpRequestException){Check(true,"pending consent connection closed on shutdown");}
                    Check(c.HelperIdentityForProof==null,"pending command shutdown without dispatcher pump closes exact child");
                }
                CleanupCandidate(parent);

                string ready=Path.Combine(fixture,"death-ready.json"),signal=Path.Combine(fixture,"death-signal");
                string exe=Environment.ProcessPath!;
                var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
                if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
                foreach(string arg in new[]{"--death-parent",deathParent,helperRoot,manifest,digest,version,ready,signal})info.ArgumentList.Add(arg);
                using var dying=Process.Start(info)??throw new InvalidOperationException("parent process failed");
                await Until(()=>File.Exists(ready)&&new FileInfo(ready).Length>0,"actual parent process published readiness");
                DeathInfo death;
                while(true){try{death=JsonSerializer.Deserialize<DeathInfo>(File.ReadAllText(ready))!;break;}catch(IOException){await Task.Delay(20);}}
                using var client=Client(death.Endpoint,death.Fingerprint,sender);
                using var prepare=await client.PostAsync(Proto.PreparePath,Metadata(Pin(sender),true));
                Check(prepare.StatusCode==HttpStatusCode.OK,"actual second parent consent admits two files");
                var admission=JsonSerializer.Deserialize<Proto.AdmissionBody>(await prepare.Content.ReadAsStringAsync())!;
                using(var first=await client.PostAsync(Upload(admission,"a"),new ByteArrayContent(Bytes)))
                    Check(first.StatusCode==HttpStatusCode.OK,"first accepted file ready before parent death");
                string root=Root(deathParent),stage=Path.Combine(root,"stage");
                using var held=new HeldContent();
                var active=client.PostAsync(Upload(admission,"b"),held);
                try
                {
                    await Until(()=>Directory.GetFiles(stage,"*.partial",SearchOption.AllDirectories).Length==1,"second upload actually staging before parent death");
                    using(var marker=new FileStream(signal,FileMode.CreateNew,FileAccess.Write,FileShare.None)){marker.WriteByte(1);marker.Flush(true);}
                    using var timeout=new CancellationTokenSource(10000);await dying.WaitForExitAsync(timeout.Token);
                    Check(dying.ExitCode==0,"actual parent exits without stop during active upload");
                    try
                    {
                        using var orphan=Process.GetProcessById(death.Pid);
                        if(orphan.StartTime.ToUniversalTime().Ticks==death.StartTicks)
                        {using var end=new CancellationTokenSource(10000);await orphan.WaitForExitAsync(end.Token);}
                    }
                    catch(ArgumentException){}
                    Check(true,"exact helper exits on parent EOF with active receive");
                }
                finally{held.Release.TrySetResult();}
                try{using var interrupted=await active;Check(!interrupted.IsSuccessStatusCode,"active upload interrupted");}
                catch(HttpRequestException){Check(true,"active upload disconnected");}
                Check(!Directory.GetFiles(stage,"*.partial",SearchOption.AllDirectories).Any(),"interrupted own partial removed");
                var readyFiles=Directory.GetFiles(stage,"*.ready",SearchOption.AllDirectories);
                Check(readyFiles.Length==1&&File.ReadAllBytes(readyFiles[0]).SequenceEqual(Bytes)&&
                    !Directory.EnumerateFileSystemEntries(Path.Combine(root,"keys")).Any(),"accepted ready bytes survive parent death, key journal cleared");
                Check(Refused(()=>{using var blocked=Workspace.OpenExplicitlyEnabled(root,true);}),"nonempty recovery blocks new receive");
                // Test-only cleanup of exact synthetic retained payload after verifying byte identity.
                string retained=readyFiles.Single(),sessionDir=Path.GetDirectoryName(retained)!;
                File.Delete(retained);Directory.Delete(sessionDir,false);
                Check(Refused(()=>Workspace.PrepareSyntheticCandidateRootLocally(deathParent)),"unreconciled owned package blocks new receive");
                CleanupDeathPackage(deathParent,death.PackageStage,digest,version);
                CleanupCandidate(deathParent);
                File.Delete(ready);File.Delete(signal);
            }
            CleanupWorkspace(senderRoot);
            File.Delete(manifest);Directory.Delete(fixture,false);
        }
        finally
        {
            if(Directory.Exists(fixture))Console.Error.WriteLine("Preserved synthetic fixture "+fixture);
            if(Directory.Exists(parent))Console.Error.WriteLine("Preserved synthetic candidate "+parent);
            if(Directory.Exists(deathParent))Console.Error.WriteLine("Preserved synthetic candidate "+deathParent);
        }
    }
}
