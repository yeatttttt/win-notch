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
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;
using Stage=WinNotch.Integration.PhoneReceiveStage;

namespace WinNotch.Connect.Helper;

// Dormant receive host. Deliberately only IPv4 loopback; no discovery, HTTP, proxy headers,
// forwarding, file export, automatic pairing or real-device route. Caller must hold a verified
// parent-owned explicit local Receive lease and cancel it independently on pipe EOF.
internal sealed class LoopbackReceiveHost : IAsyncDisposable
{
    readonly OwnedReceiveWorkspace workspace;
    readonly Stage stage;
    readonly OwnedReceiveWorkspace.KeyLease key;
    readonly X509Certificate2 certificate;
    readonly Proto protocol;
    LocalSendDiscovery? discovery;
    readonly WebApplication app;
    readonly CancellationTokenSource lifetime;
    readonly SemaphoreSlim dataSlots=new(Stage.MaximumFiles),cancelSlot=new(1);
    bool disposed,networkStopped;
    internal Uri Address{get;private set;}=null!;
    internal string Fingerprint=>Convert.ToHexString(SHA256.HashData(certificate.RawData));
    internal string Root=>workspace.Root;

    LoopbackReceiveHost(OwnedReceiveWorkspace workspace,Stage stage,OwnedReceiveWorkspace.KeyLease key,
        X509Certificate2 certificate,Func<Proto.LocalOffer,CancellationToken,Task<Proto.LocalDecision?>> consent,
        string? expectedPin,CancellationTokenSource lifetime)
    {
        this.workspace=workspace;this.stage=stage;this.key=key;this.certificate=certificate;this.lifetime=lifetime;
        protocol=new(stage,consent);
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{
            Args=[],ContentRootPath=workspace.Root,EnvironmentName="Production",ApplicationName=typeof(LoopbackReceiveHost).Assembly.FullName
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders(); // never log URL/query/session tokens or peer payload
        builder.WebHost.ConfigureKestrel(server=>{
            server.Configure(new ConfigurationBuilder().Build(),reloadOnChange:false);
            server.AddServerHeader=false;
            server.Limits.MaxConcurrentConnections=24;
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
                    https.ServerCertificate=certificate;
                    https.ClientCertificateMode=ClientCertificateMode.RequireCertificate;
                    https.ClientCertificateValidation=(cert,chain,errors)=>ValidClient(cert,chain,errors,expectedPin);
                    https.SslProtocols=SslProtocols.Tls12|SslProtocols.Tls13;
                    https.CheckCertificateRevocation=false; // direct self-signed identities, no PKI revocation service
                    https.HandshakeTimeout=TimeSpan.FromSeconds(5);
                    https.OnAuthenticate=(_,ssl)=>{
                        ssl.AllowTlsResume=false;
                        ssl.CertificateChainPolicy=new X509ChainPolicy{
                            DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck};
                    };
                });
            });
        });
        app=builder.Build();
        app.Run(Handle);
    }

    internal static async Task<LoopbackReceiveHost> StartExplicitAsync(OwnedReceiveWorkspace workspace,
        Func<Proto.LocalOffer,CancellationToken,Task<Proto.LocalDecision?>> consent,string? expectedPin,TimeSpan lease,
        CancellationToken parentLifetime,bool preserveAccepted=false)
    {
        // Ownership transfers on entry, including every validation/early cancellation failure.
        CancellationTokenSource? stop=null;
        Stage? stage=null;
        OwnedReceiveWorkspace.KeyLease? key=null;
        X509Certificate2? cert=null;
        LoopbackReceiveHost? host=null;
        try
        {
            parentLifetime.ThrowIfCancellationRequested();
            if(lease<=TimeSpan.Zero||lease>Stage.SessionLifetime)throw new ArgumentOutOfRangeException(nameof(lease));
            if(expectedPin!=null&&(expectedPin.Length!=64||!expectedPin.All(Uri.IsHexDigit)))throw new ArgumentException("expected pin invalid");
            stop=CancellationTokenSource.CreateLinkedTokenSource(parentLifetime);
            stop.CancelAfter(lease);
            stop.Token.ThrowIfCancellationRequested();
            stage=workspace.BeginStageLocally(preserveAccepted);
            stop.Token.ThrowIfCancellationRequested();
            key=workspace.CreateKeyLocally();
            using(var rsa=key.OpenSigningKey())
            {
                var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},true));
                var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Loopback);san.AddDnsName("localhost");
                request.CertificateExtensions.Add(san.Build());
                cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
            }
            using(var actual=cert.GetRSAPrivateKey())
                if(actual is not RSACng named||named.Key.KeyName!=key.Name||named.Key.ExportPolicy!=CngExportPolicies.None)
                    throw new InvalidOperationException("receiver certificate ownership mismatch");
            stop.Token.ThrowIfCancellationRequested();
            host=new(workspace,stage,key,cert,consent,expectedPin?.ToUpperInvariant(),stop);
            using var startup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(10));
            await host.app.StartAsync(startup.Token);
            var addresses=host.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
            if(addresses?.Count!=1)throw new InvalidOperationException("unexpected host endpoint count");
            host.Address=new Uri(addresses.Single());
            if(host.Address.Scheme!="https"||host.Address.Host!="127.0.0.1"||host.Address.Port<=0)
                throw new InvalidOperationException("unexpected host endpoint");
            Volatile.Write(ref host.discovery,LocalSendDiscovery.ForLoopbackProof(new IPEndPoint(IPAddress.Loopback,host.Address.Port),cert,"WinNotch"));
            return host;
        }
        catch
        {
            if(host!=null)await host.DisposeAsync();
            else
            {
                try{stop?.Cancel();}
                finally
                {
                    stop?.Dispose();
                    try{cert?.Dispose();}
                    finally{try{key?.Dispose();}finally{workspace.Dispose();}}
                }
            }
            throw;
        }
    }

    internal CancellationToken Lifetime=>lifetime.Token;

    // Unknown self-issued cert = cryptographic identity, not trusted/paired/favorite.
    // TLS still verifies possession during handshake. An expected pin is an explicit receive
    // session restriction, not a credential learned from claimed alias, fingerprint or IP.
    internal static bool ValidClient(X509Certificate2? certificate,X509Chain? chain,SslPolicyErrors errors,string? expectedPin)
    {
        if(certificate==null||certificate.RawData.Length>16*1024||
            (errors&~SslPolicyErrors.RemoteCertificateChainErrors)!=0||
            !certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))return false;
        DateTime now=DateTime.UtcNow;
        if(now<certificate.NotBefore.ToUniversalTime()||now>certificate.NotAfter.ToUniversalTime())return false;
        if(certificate.SignatureAlgorithm.Value is not("1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.2" or "1.2.840.10045.4.3.3" or "1.2.840.10045.4.3.4"))return false;
        if(errors==SslPolicyErrors.RemoteCertificateChainErrors&&(chain==null||chain.ChainElements.Count!=1||
            chain.ChainStatus.Any(s=>(s.Status&~X509ChainStatusFlags.UntrustedRoot)!=0)))return false;
        var usages=certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        if(usages.Length>1||usages.Length==1&&!usages[0].EnhancedKeyUsages.Cast<Oid>().Any(oid=>oid.Value=="1.3.6.1.5.5.7.3.2"))return false;
        var keyUses=certificate.Extensions.OfType<X509KeyUsageExtension>().ToArray();
        if(keyUses.Length>1||keyUses.Length==1&&(keyUses[0].KeyUsages&X509KeyUsageFlags.DigitalSignature)==0)return false;
        using var rsa=certificate.GetRSAPublicKey();
        using var ec=certificate.GetECDsaPublicKey();
        if(rsa!=null)
        {
            if(rsa.KeySize<2048||rsa.KeySize>4096)return false;
        }
        else if(ec==null||ec.ExportParameters(false).Curve.Oid.Value is not("1.2.840.10045.3.1.7" or "1.3.132.0.34" or "1.3.132.0.35"))return false;
        return expectedPin==null||CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData),Convert.FromHexString(expectedPin));
    }

    internal static int ParseTarget(string? raw,out string path,out IReadOnlyList<KeyValuePair<string,string>> entries)
    {
        path="";entries=[];
        if(raw==null||raw.Length>1024||raw.Any(c=>c<'!'||c>'~'||c=='#'))return 400;
        int split=raw.IndexOf('?');
        path=split<0?raw:raw[..split];
        string query=split<0?"":raw[split..];
        if(path is not(Proto.PreparePath or Proto.UploadPath or Proto.CancelPath or LocalSendDiscovery.RegisterPath))return 404;
        if(query.Length>0&&(query.Length==1||query.Contains('%')||query.Contains('+')||query.LastIndexOf('?')!=0||
            query.EndsWith('&')||query.Contains("&&")||query.StartsWith("?&")))return 400;
        var list=new List<KeyValuePair<string,string>>();
        foreach(var pair in new QueryStringEnumerable(query))
        {
            if(list.Count>=3)return 400;
            string name=pair.DecodeName().ToString(),value=pair.DecodeValue().ToString();
            if(name.Length>16||value.Length>128)return 400;
            list.Add(new(name,value));
        }
        entries=list;return 0;
    }

    async Task Handle(HttpContext context)
    {
        if(lifetime.IsCancellationRequested){context.Response.StatusCode=403;return;}
        if(!context.Request.IsHttps||!IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress))
        {context.Response.StatusCode=403;return;}
        int target=ParseTarget(context.Features.Get<IHttpRequestFeature>()?.RawTarget,out string path,out var query);
        if(target!=0){context.Response.StatusCode=target;return;}
        if(context.Request.Method!="POST"){context.Response.StatusCode=405;return;}
        long maximum=path==LocalSendDiscovery.RegisterPath?LocalSendDiscovery.MaximumRegisterBytes:
            path==Proto.PreparePath?Proto.MaximumMetadataBytes:path==Proto.CancelPath?0:Stage.MaximumFileBytes;
        if(context.Request.ContentLength>maximum){context.Response.StatusCode=413;return;}
        if(context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not{IsReadOnly:false} size)
        {context.Response.StatusCode=500;return;}
        size.MaxRequestBodySize=maximum;
        var slot=path==Proto.CancelPath?cancelSlot:dataSlots;
        if(!slot.Wait(0)){context.Response.StatusCode=429;return;}
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted,lifetime.Token);
            deadline.CancelAfter(path is Proto.CancelPath or LocalSendDiscovery.RegisterPath?TimeSpan.FromSeconds(5):path==Proto.PreparePath?
                TimeSpan.FromSeconds(135):Stage.SessionLifetime);
            var cert=await context.Connection.GetClientCertificateAsync(deadline.Token);
            if(cert==null){context.Response.StatusCode=403;return;}
            string fingerprint=Convert.ToHexString(SHA256.HashData(cert.RawData));
            if(path==LocalSendDiscovery.RegisterPath)
            {
                var registration=Volatile.Read(ref discovery);
                if(registration==null){context.Response.StatusCode=503;return;}
                var registered=await registration.RegisterAsync(new(context.Request.Method,path,new(true,
                    context.Connection.RemoteIpAddress,fingerprint),query,context.Request.ContentLength,context.Request.Body),deadline.Token);
                if(deadline.IsCancellationRequested){context.Abort();return;}
                context.Response.StatusCode=registered.Status;
                if(registered.Body!=null)
                {
                    context.Response.ContentType="application/json";
                    await JsonSerializer.SerializeAsync(context.Response.Body,registered.Body,cancellationToken:deadline.Token);
                }
                return; // discard untrusted peer notice; no pairing/cache/outgoing connection
            }
            var response=await protocol.HandleAsync(new(context.Request.Method,path,new(true,
                context.Connection.RemoteIpAddress,fingerprint),query,context.Request.ContentLength,context.Request.Body),deadline.Token);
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

    internal IReadOnlyList<Stage.Received> ReadyLocally()
    {
        var admission=protocol.CurrentAdmissionLocally();
        if(admission==null)return [];
        try{return stage.ReadyLocally(admission);}
        catch(Stage.Refusal e) when(e.Reason==Stage.Code.Forbidden){return [];}
    }
    internal Task<LocalFileExport.Outcome> SaveLocally(string fileId,string chosenPath,CancellationToken cancel)
        =>LocalFileExport.SaveAsync(stage,protocol.CurrentAdmissionLocally()??throw new Stage.Refusal(Stage.Code.NotReady),fileId,chosenPath,cancel);
    internal void DiscardLocally()
    {
        var admission=protocol.CurrentAdmissionLocally();
        if(admission!=null)stage.DiscardLocally(admission);
    }

    internal async Task StopNetworkAsync()
    {
        if(networkStopped)return;networkStopped=true;
        try{lifetime.Cancel();stage.SetEnabledLocally(false);}
        finally
        {
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await app.StopAsync(deadline.Token);
            }
            finally
            {
                try{await app.DisposeAsync();}
                finally
                {
                    try{certificate.Dispose();}
                    finally{key.Dispose();}
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        try{await StopNetworkAsync();}
        finally{try{workspace.Dispose();}finally{lifetime.Dispose();}}
    }
}
