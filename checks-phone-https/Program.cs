using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;
using Stage=WinNotch.Integration.PhoneReceiveStage;

// TEST ONLY. Closed-loop proof with generated, explicitly pinned test certificates, no installation,
// no production dependency/launch route, no LAN binding or forwarded identity. Never log query strings.
internal sealed class PhoneHttpsProof : IAsyncDisposable
{
    readonly WebApplication app;
    readonly Stage stage;
    readonly Proto protocol;
    readonly SemaphoreSlim dataSlot=new(1),cancelSlot=new(1); // deliberately small for deterministic priority check
    internal TaskCompletionSource? UploadEntered;
    internal Proto.LocalOffer? LastOffer;
    internal int Prompts;
    int ephemeralKeyFailure;
    internal bool EphemeralKeyFailure=>Volatile.Read(ref ephemeralKeyFailure)!=0;
    internal Uri Address {get;private set;}=null!;
    internal const int MaximumTarget=1024;

    internal PhoneHttpsProof(string root,X509Certificate2 receiver,IReadOnlyList<byte[]> pinnedPeers)
    {
        stage=new Stage(root);
        stage.SetEnabledLocally(true);
        protocol=new(stage,(offer,ct)=>{
            Prompts++;
            LastOffer=offer;
            return Task.FromResult<Proto.LocalDecision?>(new(offer.Offer,offer.Offer.Files.Select(x=>x.Id).ToArray()));
        });
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{
            Args=[],ContentRootPath=root,EnvironmentName="Production",ApplicationName=typeof(PhoneHttpsProof).Assembly.FullName
        });
        // Ignore inherited endpoint settings, appsettings, env and command-line configuration.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddProvider(new TlsDiagnosticProvider(()=>Interlocked.Exchange(ref ephemeralKeyFailure,1)));
        builder.WebHost.ConfigureKestrel(server=>{
            server.Configure(new ConfigurationBuilder().Build(),reloadOnChange:false);
            server.AddServerHeader=false;
            server.Limits.MaxConcurrentConnections=8;
            server.Limits.MaxConcurrentUpgradedConnections=0;
            server.Limits.MaxRequestLineSize=2048;
            server.Limits.MaxRequestHeaderCount=32;
            server.Limits.MaxRequestHeadersTotalSize=8*1024;
            server.Limits.MaxRequestBodySize=Stage.MaximumFileBytes;
            server.Limits.MaxResponseBufferSize=32*1024;
            server.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
            server.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(5);
            server.Limits.MinRequestBodyDataRate=new MinDataRate(240,TimeSpan.FromSeconds(5));
            server.Listen(IPAddress.Loopback,0,endpoint=>{
                endpoint.Protocols=HttpProtocols.Http1;
                endpoint.UseHttps(https=>{
                    https.ServerCertificate=receiver;
                    https.ClientCertificateMode=ClientCertificateMode.RequireCertificate;
                    https.ClientCertificateValidation=(cert,_,errors)=>Pinned(cert,errors,pinnedPeers);
                    https.SslProtocols=SslProtocols.Tls12|SslProtocols.Tls13;
                    https.HandshakeTimeout=TimeSpan.FromSeconds(5);
                });
            });
        });
        app=builder.Build();
        app.Run(Handle);
    }

    // Only TLS exception type/HResult, never category payload, URL, exception message or scope.
    sealed class TlsDiagnosticProvider(Action markEphemeralFailure):ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)=>new TlsDiagnostic(categoryName.Contains("Https",StringComparison.Ordinal),markEphemeralFailure);
        public void Dispose(){}
    }
    sealed class TlsDiagnostic(bool tlsCategory,Action markEphemeralFailure):ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel logLevel)=>tlsCategory;
        public void Log<TState>(LogLevel logLevel,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
        {
            if(!tlsCategory||exception==null)return;
            for(var current=exception;current!=null;current=current.InnerException)
            {
                if(current is System.ComponentModel.Win32Exception native&&native.NativeErrorCode==unchecked((int)0x8009030E))markEphemeralFailure();
                Console.Error.WriteLine("TLS diagnostic "+current.GetType().Name+" (0x"+current.HResult.ToString("X8")+")"+
                    (current is System.ComponentModel.Win32Exception code?" native=0x"+code.NativeErrorCode.ToString("X8"):""));
            }
        }
    }

    internal async Task StartAsync()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await app.StartAsync(deadline.Token);
        var server=app.Services.GetRequiredService<IServer>();
        var addresses=server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if(addresses?.Count!=1)throw new InvalidOperationException("expected one test endpoint");
        Address=new Uri(addresses.Single());
        if(Address.Scheme!="https"||Address.Host!="127.0.0.1"||Address.Port<=0)
            throw new InvalidOperationException("test endpoint not loopback HTTPS");
    }

    // Exact DER SHA256 pins replace public CA trust for the ephemeral test pair only.
    // Unknown peers, missing certificates, hostname mismatches and invalid dates are denied.
    internal static bool Pinned(X509Certificate? cert,SslPolicyErrors errors,IReadOnlyList<byte[]> pins)
    {
        if(cert==null||(errors&~SslPolicyErrors.RemoteCertificateChainErrors)!=0)return false;
        using var current=X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
        var now=DateTime.UtcNow;
        if(now<current.NotBefore.ToUniversalTime()||now>current.NotAfter.ToUniversalTime())return false;
        byte[] digest=SHA256.HashData(current.RawData);
        return pins.Any(pin=>CryptographicOperations.FixedTimeEquals(pin,digest));
    }

    internal static int ParseTarget(string? raw,out string path,out IReadOnlyList<KeyValuePair<string,string>> entries)
    {
        path="";entries=[];
        if(raw==null||raw.Length>MaximumTarget||raw.Any(c=>c<'!'||c>'~'||c=='#'))return 400;
        int splitter=raw.IndexOf('?');
        path=splitter<0?raw:raw[..splitter];
        string query=splitter<0?"":raw[splitter..];
        if(path is not(Proto.PreparePath or Proto.UploadPath or Proto.CancelPath))return 404;
        // Only canonical ASCII URL-safe IDs and opaque hex tokens are supported. Validate raw
        // shape and use framework query parsing while preserving duplicates as separate entries.
        if(query.Length>0&&(query.Length==1||query.Contains('%')||query.Contains('+')||
            query.LastIndexOf('?')!=0||query.EndsWith('&')||query.Contains("&&")||query.StartsWith("?&")))return 400;
        var parsed=new List<KeyValuePair<string,string>>();
        foreach(var pair in new QueryStringEnumerable(query))
        {
            if(parsed.Count>=3)return 400;
            string key=pair.DecodeName().ToString(),value=pair.DecodeValue().ToString();
            if(key.Length>16||value.Length>128)return 400;
            parsed.Add(new(key,value));
        }
        entries=parsed;
        return 0;
    }

    async Task Handle(HttpContext context)
    {
        // Derive both attributes from the actual TLS/socket. Do not use any forwarded headers.
        if(!context.Request.IsHttps||!IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress))
        {context.Response.StatusCode=403;return;}
        string? raw=context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        int targetStatus=ParseTarget(raw,out string path,out var entries);
        if(targetStatus!=0){context.Response.StatusCode=targetStatus;return;}
        if(context.Request.Method!="POST")
        {context.Response.StatusCode=405;return;}
        long maximum=path==Proto.PreparePath?Proto.MaximumMetadataBytes:path==Proto.CancelPath?0:Stage.MaximumFileBytes;
        if(context.Request.ContentLength>maximum){context.Response.StatusCode=413;return;}
        var size=context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if(size is not {IsReadOnly:false}){context.Response.StatusCode=500;return;}
        size.MaxRequestBodySize=maximum;
        // Reserve a separate application slot for cancel even while data processing is busy.
        // This is NOT a guarantee that cancel gets a TCP slot during transport-level saturation.
        var slot=path==Proto.CancelPath?cancelSlot:dataSlot;
        if(!slot.Wait(0)){context.Response.StatusCode=429;return;}
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            deadline.CancelAfter(path==Proto.CancelPath?TimeSpan.FromSeconds(5):TimeSpan.FromSeconds(15));
            var cert=await context.Connection.GetClientCertificateAsync(deadline.Token);
            if(cert==null){context.Response.StatusCode=403;return;}
            string fingerprint=Convert.ToHexString(SHA256.HashData(cert.RawData));
            if(path==Proto.UploadPath)UploadEntered?.TrySetResult();
            var response=await protocol.HandleAsync(new(context.Request.Method,path,new(true,
                context.Connection.RemoteIpAddress,fingerprint),entries,context.Request.ContentLength,context.Request.Body),deadline.Token);
            if(deadline.IsCancellationRequested){context.Abort();return;}
            context.Response.StatusCode=response.Status;
            if(response.Body!=null)
            {
                context.Response.ContentType="application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body,response.Body,cancellationToken:deadline.Token);
            }
        }
        catch(OperationCanceledException){context.Abort();}
        catch(Microsoft.AspNetCore.Http.BadHttpRequestException e){if(!context.Response.HasStarted)context.Response.StatusCode=e.StatusCode;else context.Abort();}
        catch(IOException){context.Abort();}
        finally{slot.Release();}
    }

    public async ValueTask DisposeAsync()
    {
        stage.SetEnabledLocally(false);
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await app.StopAsync(deadline.Token);
        }
        finally
        {
            await app.DisposeAsync();
            stage.SweepLocally();
        }
    }
}

internal static class Program
{
    static int checks;
    sealed class ProofFailure(string label):Exception(label){}
    sealed class EphemeralTlsBlocked:Exception{}
    static readonly byte[] Bytes=[1,3,5,7];
    static void Check(bool success,string label)
    {
        if(!success)throw new ProofFailure(label);
        checks++;Console.WriteLine("OK HTTPS proof "+label);
    }

    sealed class Credential(X509Certificate2 cert,IDisposable? lease=null):IDisposable
    {
        internal X509Certificate2 Cert=>cert;
        public void Dispose(){try{cert.Dispose();}finally{lease?.Dispose();}}
    }

    // Default remains memory-only. Named CNG is a distinct explicit test mode, never a fallback.
    static Credential Certificate(bool server,string root,bool namedCng)
    {
        if(namedCng)
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            var lease=new NamedCngProofKey(root);
            try{return new Credential(lease.CreateCertificate(rsa=>BuildCertificate(server,rsa)),lease);}
            catch{lease.Dispose();throw;}
        }
        using RSA memory=RSA.Create(2048);
        return new Credential(BuildCertificate(server,memory));
    }
    static X509Certificate2 BuildCertificate(bool server,RSA rsa)
    {
        var req=new CertificateRequest(server?"CN=localhost":"CN=WinNotch test client",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{
            new Oid(server?"1.3.6.1.5.5.7.3.1":"1.3.6.1.5.5.7.3.2")},true));
        if(server)
        {
            var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Loopback);san.AddDnsName("localhost");
            req.CertificateExtensions.Add(san.Build());
        }
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
    }

    static HttpClient Client(Uri address,X509Certificate2? sender,byte[] serverPin)
    {
        var handler=new SocketsHttpHandler{
            UseProxy=false,AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(5),
            SslOptions=new SslClientAuthenticationOptions{
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                ClientCertificates=sender==null?new X509CertificateCollection():new X509CertificateCollection{sender},
                LocalCertificateSelectionCallback=(_,_,_,_,_)=>sender!,
                AllowTlsResume=false,
                RemoteCertificateValidationCallback=(_,cert,_,errors)=>PhoneHttpsProof.Pinned(cert,errors,[serverPin])
            }
        };
        return new HttpClient(handler){BaseAddress=address,Timeout=TimeSpan.FromSeconds(20),
            DefaultRequestVersion=HttpVersion.Version11,DefaultVersionPolicy=HttpVersionPolicy.RequestVersionExact};
    }

    static string claimedFingerprint="";
    static StringContent Metadata(string name="test.png",string? fingerprint=null)
    {
        string json=JsonSerializer.Serialize(new{info=new{alias="Synthetic phone",version="2.2",protocol="https",fingerprint=fingerprint??claimedFingerprint},
            files=new Dictionary<string,object>{{"a",new{id="a",fileName=name,size=Bytes.Length,fileType="image/png",
                sha256=Convert.ToHexString(SHA256.HashData(Bytes))}}}});
        return new(json,Encoding.UTF8,"application/json");
    }
    static string Upload(Proto.AdmissionBody admission)=>Proto.UploadPath+"?sessionId="+admission.SessionId+"&fileId=a&token="+admission.Files["a"];
    static string Cancel(Proto.AdmissionBody admission)=>Proto.CancelPath+"?sessionId="+admission.SessionId;
    static async Task Expect(HttpClient client,string path,HttpContent content,int status,string label)
    {
        using(content)
        using(var response=await client.PostAsync(path,content))
            Check((int)response.StatusCode==status,label);
    }
    static async Task<Proto.AdmissionBody> Prepare(HttpClient client)
    {
        using var content=Metadata();
        using var response=await client.PostAsync(Proto.PreparePath,content);
        Check(response.StatusCode==HttpStatusCode.OK,"wire prepare approved");
        return JsonSerializer.Deserialize<Proto.AdmissionBody>(await response.Content.ReadAsStringAsync())??throw new InvalidOperationException("no admission");
    }
    static async Task FailedTls(HttpClient client,string label)
    {
        try
        {
            using var response=await client.PostAsync(Proto.PreparePath,Metadata());
            Check(false,label);
        }
        catch(HttpRequestException){Check(true,label);}
    }
    sealed class HeldContent:HttpContent
    {
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override bool TryComputeLength(out long length){length=Bytes.Length;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>Write(stream,CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken cancel)=>Write(stream,cancel);
        async Task Write(Stream stream,CancellationToken cancel)
        {
            await stream.WriteAsync(Bytes.AsMemory(0,1),cancel);
            await stream.FlushAsync(cancel);
            await Release.Task.WaitAsync(cancel);
            await stream.WriteAsync(Bytes.AsMemory(1),cancel);
        }
    }

    static async Task<int> Main(string[] args)
    {
        if(args.Length>1||args.Length==1&&args[0] is not ("--named-cng-proof" or "--named-cng-lifecycle-only"))return 1;
        bool named=args.Length==1;
        try
        {
            if(named&&args[0]=="--named-cng-lifecycle-only")RunLifecycleOnly();
            else await RunAsync(named);
            if(named)VerifyNamedCleanup();
            return 0;
        }
        catch(EphemeralTlsBlocked){Console.Error.WriteLine("BLOCKED HTTPS proof: Windows Schannel rejected memory-only credential (0x8009030E); no keys persisted, no wire interoperability established");return 2;}
        catch(ProofFailure e){Console.Error.WriteLine("FAIL HTTPS proof "+e.Message);return 1;}
        catch(Exception e){for(Exception? current=e;current!=null;current=current.InnerException)Console.Error.WriteLine("FAIL HTTPS proof "+current.GetType().Name+" (0x"+current.HResult.ToString("X8")+")");return 1;}
    }

    static void RunLifecycleOnly()
    {
        var root=Path.Combine(Path.GetTempPath(),"wnc-cng-lifecycle-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using(var normal=Certificate(true,root,true))Check(normal.Cert.HasPrivateKey,"named CNG certificate made");
            try
            {
                using var faulted=Certificate(false,root,true);
                throw new ProofFailure("synthetic post-create exception");
            }
            catch(ProofFailure e) when(e.Message=="synthetic post-create exception"){}
            Check(Directory.GetFileSystemEntries(root).Length==0,"normal and faulted named CNG journals removed");
        }
        finally{Directory.Delete(root,false);}
    }

    static void VerifyNamedCleanup()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        Check(NamedCngProofKey.Created>0&&NamedCngProofKey.Created==NamedCngProofKey.Deleted,"all created named CNG keys verified deleted");
    }

    static async Task RunAsync(bool namedCng)
    {
        var root=Path.Combine(Path.GetTempPath(),"wnc-https-proof-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var receiverLease=Certificate(true,root,namedCng); var receiver=receiverLease.Cert;
            using var senderLease=Certificate(false,root,namedCng); var sender=senderLease.Cert;
            using var otherLease=Certificate(false,root,namedCng); var other=otherLease.Cert;
            using var unknownLease=Certificate(false,root,namedCng); var unknown=unknownLease.Cert;
            var serverPin=SHA256.HashData(receiver.RawData);
            var senderPin=SHA256.HashData(sender.RawData);
            claimedFingerprint=Convert.ToHexString(senderPin);
            var otherPin=SHA256.HashData(other.RawData);
            Check(PhoneHttpsProof.Pinned(sender,SslPolicyErrors.RemoteCertificateChainErrors,[senderPin]),"memory-only known pin policy");
            Check(!PhoneHttpsProof.Pinned(sender,SslPolicyErrors.None,[otherPin]),"memory-only wrong pin policy");
            Check(!PhoneHttpsProof.Pinned(sender,SslPolicyErrors.RemoteCertificateNameMismatch,[senderPin]),"memory-only name mismatch policy");
            Check(!PhoneHttpsProof.Pinned(null,SslPolicyErrors.RemoteCertificateNotAvailable,[senderPin]),"memory-only cert required policy");
            Check(PhoneHttpsProof.ParseTarget(Proto.PreparePath,out string path,out var pairs)==0&&path==Proto.PreparePath&&pairs.Count==0,"memory-only exact raw route");
            Check(PhoneHttpsProof.ParseTarget("/api/localsend/v2/%70repare-upload",out _,out _)==404,"memory-only encoded path not normalized");
            Check(PhoneHttpsProof.ParseTarget(Proto.UploadPath+"?sessionId=x&fileId=a&fileId=b",out _,out pairs)==0&&pairs.Count==3&&pairs[1].Key==pairs[2].Key,"memory-only duplicate query entries preserved");
            foreach(string query in new[]{"?token=%41","?token=a+b","?token=a&&fileId=x","?token=a&","?&token=a","?","?a=b?c=d","?a=b&b=c&c=d&d=e"})
                Check(PhoneHttpsProof.ParseTarget(Proto.UploadPath+query,out _,out _)==400,"memory-only malformed query rejected");
            Check(PhoneHttpsProof.ParseTarget(Proto.PreparePath+"?"+new string('x',PhoneHttpsProof.MaximumTarget),out _,out _)==400,"memory-only raw target bound");
            await using var host=new PhoneHttpsProof(root,receiver,[senderPin,otherPin]);
            await host.StartAsync();
            Check(host.Address.Scheme=="https"&&host.Address.Host=="127.0.0.1","only loopback random-port endpoint");
            using var client=Client(host.Address,sender,serverPin);
            // Positive handshake FIRST: failed negative tests are meaningless if no valid key works.
            try
            {
                using var preflight=await client.GetAsync(Proto.PreparePath);
                Check(preflight.StatusCode==HttpStatusCode.MethodNotAllowed,"positive pinned mTLS preflight");
            }
            catch(HttpRequestException) when(!namedCng&&host.EphemeralKeyFailure){throw new EphemeralTlsBlocked();}
            using var wrong=Client(host.Address,other,serverPin);
            using var untrusted=Client(host.Address,unknown,serverPin);
            using var certless=Client(host.Address,null,serverPin);
            using var wrongReceiver=Client(host.Address,sender,new byte[32]);
            await FailedTls(untrusted,"unpinned client TLS rejected");
            await FailedTls(certless,"missing client cert TLS rejected");
            await FailedTls(wrongReceiver,"wrong receiver pin TLS rejected");
            Check(host.Prompts==0,"TLS failures never enter consent");
            // HTTPS port must not accept clear HTTP as an admission route.
            using(var plain=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(5)})
            {
                var uri=new UriBuilder(host.Address){Scheme="http"}.Uri;
                try
                {
                    using var response=await plain.PostAsync(new Uri(uri,Proto.PreparePath),Metadata());
                    Check(!response.IsSuccessStatusCode,"plain HTTP refused");
                }
                catch(HttpRequestException){Check(true,"plain HTTP connection refused");}
            }
            Check(host.Prompts==0,"no cleartext consent");
            await Expect(client,Proto.PreparePath,new StringContent(new string('x',Proto.MaximumMetadataBytes+1)),413,"wire metadata body limit");
            await Expect(client,Proto.PreparePath+"?pin=123456",Metadata(),400,"PIN query not implemented");
            await Expect(client,Proto.UploadPath+"?sessionId=x&fileId=a&token=t&token=t",new ByteArrayContent(Bytes),400,"duplicate query preserved and rejected");
            await Expect(client,Proto.PreparePath+"/",Metadata(),404,"raw trailing slash rejected");
            await Expect(client,"/api/localsend/v2/download",Metadata(),404,"reverse transfer not exposed");
            using(var get=await client.GetAsync(Proto.PreparePath))
                Check(get.StatusCode==HttpStatusCode.MethodNotAllowed,"GET refused");
            Check(host.Prompts==0,"invalid wire requests never enter consent");
            await Expect(client,Proto.PreparePath,Metadata(fingerprint:"untrusted"),403,"claimed fingerprint mismatch rejected");
            // Spoofed proxy identity intentionally disagrees with actual TLS facts.
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For","192.0.2.77");
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-Proto","http");
            var admission=await Prepare(client);
            Check(host.LastOffer?.CertificateSha256==Convert.ToHexString(senderPin)&&
                IPAddress.Loopback.Equals(host.LastOffer?.ActualPeer),"actual TLS fingerprint/socket, not headers");
            await Expect(wrong,Upload(admission),new ByteArrayContent(Bytes),403,"different valid pinned cert cannot use admission");
            await Expect(client,Upload(admission),new ByteArrayContent(Bytes),200,"wire file uploaded");
            await Expect(client,Upload(admission),new ByteArrayContent(Bytes),403,"wire upload replay rejected");
            await Expect(client,Cancel(admission),new ByteArrayContent([]),200,"late wire cancel harmless");
            string ready=Directory.GetFiles(root,"*.ready",SearchOption.AllDirectories).Single();
            Check(File.ReadAllBytes(ready).SequenceEqual(Bytes),"staged bytes correct");
            Check(!Directory.GetFiles(root,"*.partial",SearchOption.AllDirectories).Any(),"no partial residue after success");
        }
        finally
        {
            // Nonrecursive cleanup only; host must remove its own stage.
            Directory.Delete(root,false);
        }

        // Separate stage/session for the application-level cancellation priority proof.
        var second=Path.Combine(Path.GetTempPath(),"wnc-https-proof-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(second);
        try
        {
            using var receiverLease=Certificate(true,second,namedCng); var receiver=receiverLease.Cert;
            using var senderLease=Certificate(false,second,namedCng); var sender=senderLease.Cert;
            var pin=SHA256.HashData(receiver.RawData);
            claimedFingerprint=Convert.ToHexString(SHA256.HashData(sender.RawData));
            await using var host=new PhoneHttpsProof(second,receiver,[SHA256.HashData(sender.RawData)]);
            await host.StartAsync();
            using var client=Client(host.Address,sender,pin);
            var admission=await Prepare(client);
            host.UploadEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var held=new HeldContent();
            var pending=client.PostAsync(Upload(admission),held);
            try
            {
                await host.UploadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Expect(client,Proto.PreparePath,Metadata(),429,"data route saturated");
                await Expect(client,Cancel(admission),new ByteArrayContent([]),200,"cancel retains independent application slot");
            }
            finally{held.Release.TrySetResult();}
            try
            {
                using var result=await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Check(!result.IsSuccessStatusCode,"cancelled wire upload fails");
            }
            catch(HttpRequestException){Check(true,"cancelled wire upload disconnected");}
            Check(Directory.GetFiles(second,"*.ready",SearchOption.AllDirectories).Length==0,"cancel produced no committed file");
        }
        finally{Directory.Delete(second,false);}
        Console.WriteLine("PASS loopback HTTPS proof "+checks+" checks");
    }
}
