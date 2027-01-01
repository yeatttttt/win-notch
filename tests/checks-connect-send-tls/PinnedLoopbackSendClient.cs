#if !CONNECT_SEND_LOOPBACK_PROOF
#error The synthetic wire-proof client must never compile into a product assembly.
#endif
using System.Formats.Asn1;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;
using Queue=WinNotch.Integration.Connect.DeferredSendCoordinator;
using M=WinNotch.Integration.Connect.DeferredFileManifest;

// Isolated candidate wire adapter only. No DNS, proxy, redirects or production
// entry point. Every HTTP operation creates at most one exact selected TCP socket,
// with a new pinned mTLS handshake before any request bytes.
internal sealed class PinnedLoopbackSendClient : IDisposable
{
    readonly Send.PeerScope peer;
    readonly SendEndpointPlan? loopback;
    readonly PrivateSendRouteAuthority? authority;
    readonly Queue? queueOwner;
    readonly Queue.Attempt? exactAttempt;
#if CONNECT_SEND_PRIVATE_CANDIDATE
    readonly string? networkId;
#endif
    readonly CancellationTokenRegistration routeRevocation;
    readonly X509Certificate2 sender;
    readonly byte[] expectedPin;
    readonly Uri origin;
    internal int SocketAttempts{get;private set;}
    internal int SuccessfulPins{get;private set;}
    internal PinnedLoopbackSendClient(Send.PeerScope peer,X509Certificate2 sender)
    {
        authority=null;queueOwner=null;exactAttempt=null;routeRevocation=default;loopback=SendEndpointPlan.Loopback(peer);
        if(!loopback.IsLoopback||
           !sender.HasPrivateKey||!string.Equals(Pin(sender),peer.SenderFingerprint,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("proof only exact loopback and sender certificate");
        this.peer=peer;this.sender=sender;expectedPin=Convert.FromHexString(peer.RemoteFingerprint);
        if(expectedPin.Length!=32)throw new InvalidDataException("receiver pin bound");
        origin=new UriBuilder("https",peer.RemoteAddress,peer.RemotePort).Uri;
    }
#if CONNECT_SEND_PRIVATE_CANDIDATE
    // No executable candidate entry point exists: this factory requires the exact
    // authoritative native owner, not a synthetic snapshot or caller-created plan.
    // The owner must start its watch and retain it over the whole selected attempt.
    internal PinnedLoopbackSendClient(Send.PeerScope peer,X509Certificate2 sender,PrivateSendRouteAuthority nativeAuthority,Queue coordinator,Queue.Attempt exact,Queue.Fresh fresh)
    {
        if(!nativeAuthority.OwnsNativeScope(peer,fresh.Scope.NetworkId)||peer.RemotePort!=53317||
           !sender.HasPrivateKey||!string.Equals(Pin(sender),peer.SenderFingerprint,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("native candidate scope refused");
        loopback=null;authority=nativeAuthority;this.peer=peer;this.sender=sender;
        queueOwner=coordinator;exactAttempt=exact;networkId=fresh.Scope.NetworkId;
        expectedPin=Convert.FromHexString(peer.RemoteFingerprint);
        if(expectedPin.Length!=32)throw new InvalidDataException("receiver pin bound");
        origin=new UriBuilder("https",peer.RemoteAddress,peer.RemotePort).Uri;
        if(fresh.Peer!=peer||!coordinator.RevalidateActive(exact,fresh))throw new InvalidDataException("exact queue attempt refused");
        routeRevocation=authority.Token.Register(()=>coordinator.EndAttempt(exact));
    }
#endif
    async Task<SendEndpointPlan> FreshEndpoint(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(loopback is {IsLoopback:true})return loopback;
#if CONNECT_SEND_PRIVATE_CANDIDATE
        if(authority!=null&&networkId!=null&&authority.OwnsNativeScope(peer,networkId))
        {
            var fresh=await authority.BeforeRequestAsync(peer).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if(fresh!=null&&!fresh.IsLoopback)return fresh;
        }
#endif
        throw new IOException("route authority refused");
    }
    CancellationTokenSource OperationToken(CancellationToken cancel)
        =>authority==null?CancellationTokenSource.CreateLinkedTokenSource(cancel):CancellationTokenSource.CreateLinkedTokenSource(cancel,authority.Token);
    internal static string Pin(X509Certificate2 cert)=>Convert.ToHexString(SHA256.HashData(cert.RawData));
    // Native LocalSend v1.19.x self-signed RSA certificate policy for this proof.
    // Verify the self-signature itself with .NET crypto (not just name equality or
    // a trusted-chain exception); check strict validity, strong key, exact DER pin.
    internal static bool ValidPeer(X509Certificate? presented,byte[] pin,DateTimeOffset now)
    {
        if(presented==null)return false;
        try
        {
            byte[] raw=presented.GetRawCertData();if(raw.Length>16*1024)return false;
            using var cert=X509CertificateLoader.LoadCertificate(raw);
            if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.RawData),pin)||
               !cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData)||
               now<cert.NotBefore.ToUniversalTime()||now>cert.NotAfter.ToUniversalTime())return false;
            using RSA? key=cert.GetRSAPublicKey();if(key==null||key.KeySize is <2048 or >4096)return false;
            var usages=cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
            if(usages.Length>1||usages.Length==1&&!usages[0].EnhancedKeyUsages.Cast<Oid>().Any(o=>o.Value=="1.3.6.1.5.5.7.3.1"))return false;
            var keys=cert.Extensions.OfType<X509KeyUsageExtension>().ToArray();
            if(keys.Length>1||keys.Length==1&&(keys[0].KeyUsages&X509KeyUsageFlags.DigitalSignature)==0)return false;
            var reader=new AsnReader(cert.RawData,AsnEncodingRules.DER);var outer=reader.ReadSequence();
            var tbs=outer.ReadEncodedValue();var algorithm=outer.ReadSequence();string oid=algorithm.ReadObjectIdentifier();
            if(algorithm.HasData)algorithm.ReadNull();algorithm.ThrowIfNotEmpty();
            byte[] signature=outer.ReadBitString(out int unused);outer.ThrowIfNotEmpty();reader.ThrowIfNotEmpty();
            // Require identical algorithm identifiers inside and outside TBSCertificate.
            var tbsReader=new AsnReader(tbs,AsnEncodingRules.DER);var tbsSeq=tbsReader.ReadSequence();
            if(tbsSeq.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific,0)))_=tbsSeq.ReadEncodedValue();
            _=tbsSeq.ReadIntegerBytes();var inner=tbsSeq.ReadSequence();if(inner.ReadObjectIdentifier()!=oid)return false;
            if(inner.HasData)inner.ReadNull();inner.ThrowIfNotEmpty();
            HashAlgorithmName hash=oid switch{"1.2.840.113549.1.1.11"=>HashAlgorithmName.SHA256,
                "1.2.840.113549.1.1.12"=>HashAlgorithmName.SHA384,"1.2.840.113549.1.1.13"=>HashAlgorithmName.SHA512,_=>default};
            return unused==0&&hash.Name!=null&&key.VerifyData(tbs.Span,signature,hash,RSASignaturePadding.Pkcs1);
        }
        catch(Exception e) when(e is CryptographicException or AsnContentException or ArgumentException or InvalidOperationException){return false;}
    }
    sealed record Reply(int Status,byte[] Body);
    async Task<Reply> Request(string path,HttpContent content,int maxReply,TimeSpan limit,CancellationToken cancel)
    {
        if(path!="/api/localsend/v2/register"&&path!=Send.PreparePath&&!path.StartsWith(Send.UploadPath+"?",StringComparison.Ordinal)&&
           !path.StartsWith(Send.CancelPath+"?",StringComparison.Ordinal))throw new InvalidDataException("proof path refused");
        var uri=new Uri(origin,path);
        if(uri.Scheme!="https"||uri.Host!=peer.RemoteAddress||uri.Port!=peer.RemotePort||uri.UserInfo.Length!=0||uri.Fragment.Length!=0)
            throw new InvalidDataException("proof URI escaped endpoint");
        using var deadline=OperationToken(cancel);deadline.CancelAfter(limit);
        _=await FreshEndpoint(deadline.Token).ConfigureAwait(false);
        int attempts=0,pins=0;
        using var handler=new SocketsHttpHandler{
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
            MaxConnectionsPerServer=1,MaxResponseHeadersLength=8,PooledConnectionLifetime=TimeSpan.Zero,ConnectTimeout=TimeSpan.FromSeconds(4),
            ConnectCallback=async (context,ct)=>{
                if(Interlocked.Increment(ref attempts)!=1)throw new IOException("retry prohibited");
                SocketAttempts++;
                var endpoint=await FreshEndpoint(ct).ConfigureAwait(false);
                if(!endpoint.Dials(context.DnsEndPoint))throw new IOException("peer route refused");
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                try
                {
                    socket.Bind(endpoint.LocalBind);
                    await socket.ConnectAsync(endpoint.Remote,ct);
                    if(!endpoint.Matches(socket.LocalEndPoint,socket.RemoteEndPoint))
                        throw new IOException("socket endpoint refused");
                    return new NetworkStream(socket,ownsSocket:true);
                }
                catch{socket.Dispose();throw;}
            },
            SslOptions=new SslClientAuthenticationOptions{
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,AllowTlsResume=false,
                ClientCertificates=new X509CertificateCollection{sender},LocalCertificateSelectionCallback=(_,_,_,_,_)=>sender,
                CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                RemoteCertificateValidationCallback=(_,cert,_,errors)=>{
                    if(deadline.IsCancellationRequested||Interlocked.Increment(ref pins)!=1||(errors&~(SslPolicyErrors.RemoteCertificateChainErrors|SslPolicyErrors.RemoteCertificateNameMismatch))!=0||
                       !ValidPeer(cert,expectedPin,DateTimeOffset.UtcNow))return false;
                    SuccessfulPins++;return true;
                }
            }
        };
        using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Post,uri){Content=content,Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact};
        request.Headers.ConnectionClose=true;
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
        if(attempts!=1||pins!=1||response.Version!=HttpVersion.Version11)throw new IOException("proof transport not pinned HTTP/1.1");
        if(response.Content.Headers.ContentLength>maxReply)throw new InvalidDataException("reply bound");
        await using var body=await response.Content.ReadAsStreamAsync(deadline.Token);byte[] bytes=new byte[maxReply+1];int used=0;
        while(true){int read=await body.ReadAsync(bytes.AsMemory(used),deadline.Token);if(read==0)break;used+=read;if(used>maxReply)throw new InvalidDataException("reply bound");}
        deadline.Token.ThrowIfCancellationRequested();
        return new((int)response.StatusCode,bytes[..used]);
    }
    static StringContent Json(string json)=>new(json,Encoding.UTF8,"application/json");
    static bool ExpectedFailure(Exception e)=>e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or CryptographicException;
    internal async Task<bool> Register(CancellationToken cancel=default)
    {
        if(authority!=null)return false;
        try
        {
            var json=JsonSerializer.Serialize(new{alias="WinNotch",version="2.2",deviceModel="WinNotch",deviceType="desktop",
                fingerprint=peer.SenderFingerprint,port=peer.SenderPort,protocol="https",download=false});
            using var body=Json(json);var reply=await Request("/api/localsend/v2/register",body,4096,TimeSpan.FromSeconds(5),cancel);
            if(reply.Status!=200)return false;
            using var doc=JsonDocument.Parse(reply.Body,new JsonDocumentOptions{MaxDepth=4});var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=root.EnumerateObject().Count())return false;
            return root.TryGetProperty("fingerprint",out var fp)&&fp.ValueKind==JsonValueKind.String&&
                string.Equals(fp.GetString(),peer.RemoteFingerprint,StringComparison.OrdinalIgnoreCase)&&root.TryGetProperty("alias",out var alias)&&alias.ValueKind==JsonValueKind.String&&alias.GetString()==peer.RemoteAlias&&
                root.TryGetProperty("version",out var version)&&version.ValueKind==JsonValueKind.String&&version.GetString() is "2.0" or "2.1" or "2.2"&&
                (!root.TryGetProperty("port",out var port)||port.ValueKind==JsonValueKind.Number&&port.TryGetInt32(out int p)&&p==peer.RemotePort)&&
                (!root.TryGetProperty("protocol",out var protocol)||protocol.ValueKind==JsonValueKind.String&&protocol.GetString()=="https");
        }
        catch(Exception e) when(ExpectedFailure(e)||e is JsonException or InvalidOperationException){return false;}
    }
    static CancellationTokenSource Lease(Send gate,CancellationToken cancel)
    {
        var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var left=gate.RemainingLifetime;if(left<=TimeSpan.Zero)deadline.Cancel();else deadline.CancelAfter(left);
        return deadline;
    }
    static async Task<string> HashHeld(FileStream held,long size,CancellationToken cancel)
    {
        if(!held.CanRead||!held.CanSeek||size<0||size>Send.MaximumFileBytes||held.Length!=size)throw new InvalidDataException("held length mismatch");
        held.Position=0;using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[64*1024];long left=size;
        while(left>0){int read=await held.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,left)),cancel);if(read<=0)throw new IOException("held file shrank");hash.AppendData(buffer,0,read);left-=read;}
        if(await held.ReadAsync(buffer.AsMemory(0,1),cancel)!=0||held.Length!=size)throw new IOException("held file grew");
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal async Task<bool> Prepare(Send gate,Send.Approval approval,CancellationToken cancel=default)
    {
        if(authority!=null)return false;
        var permit=gate.BeginPrepare(approval,peer);if(permit==null)return false;
        using var lease=Lease(gate,cancel);
        try
        {
            using var body=Json(permit.Json);var reply=await Request(Send.PreparePath,body,Send.MaximumResponseBytes,TimeSpan.FromSeconds(30),lease.Token);
            return gate.ApplyPrepareResponse(permit,peer,reply.Status,reply.Body);
        }
        catch(Exception e) when(ExpectedFailure(e)){return gate.ApplyPrepareResponse(permit,peer,0,ReadOnlyMemory<byte>.Empty);}
    }
    internal async Task<bool> Upload(Send gate,string id,FileStream held,CancellationToken cancel=default)
    {
        if(authority!=null)return false;
        var permit=gate.BeginUpload(id,peer);if(permit==null)return false;
        using var lease=Lease(gate,cancel);
        ExactContent? content=null;
        try
        {
            // File is a synthetic fixture opened with FileShare.Read by the owner. Never
            // reread a path; prove this exact already-held stream before any request.
            lease.Token.ThrowIfCancellationRequested();
            string computed=await HashHeld(held,permit.File.Bytes,lease.Token);
            if(!string.Equals(computed,permit.File.Sha256,StringComparison.OrdinalIgnoreCase)||held.Length!=permit.File.Bytes)
                throw new InvalidDataException("held hash mismatch");
            held.Position=0;using(content=new(held,permit.File.Bytes))
            {
                var reply=await Request(permit.PathAndQuery,content,1024,TimeSpan.FromSeconds(30),lease.Token);
                return gate.CompleteUpload(permit,peer,reply.Status,content.Written,content.Hash??"");
            }
        }
        catch(Exception e) when(ExpectedFailure(e)){return gate.CompleteUpload(permit,peer,0,content?.Written??0,content?.Hash??"");}
    }
    internal async Task<bool> Cancel(Send gate,CancellationToken cancel=default)
    {
        if(authority!=null)return false;
        var permit=gate.Cancel(peer);if(permit==null)return false;
        using var lease=Lease(gate,cancel);
        try{using var body=new ByteArrayContent([]);return (await Request(permit.PathAndQuery,body,1024,TimeSpan.FromSeconds(3),lease.Token)).Status==200;}
        catch(Exception e) when(ExpectedFailure(e)){return false;}
    }
#if CONNECT_SEND_PRIVATE_CANDIDATE
    static Queue.Fresh FreezeFresh(Queue.Fresh fresh)
    {
        if(fresh.Facts.Count is <1 or >Send.MaximumFiles)throw new InvalidDataException("fresh manifest bound");
        var copy=fresh.Facts.Take(Send.MaximumFiles+1).ToArray();
        if(copy.Length!=fresh.Facts.Count||copy.Length>Send.MaximumFiles||copy.Any(f=>f==null))throw new InvalidDataException("fresh manifest changed");
        return fresh with{Facts=Array.AsReadOnly(copy)};
    }
    internal async Task<bool> QueuePrepare(Queue coordinator,Queue.Attempt exact,Queue.Fresh fresh)
    {
        if(authority==null||!ReferenceEquals(queueOwner,coordinator)||!ReferenceEquals(exactAttempt,exact)||fresh.Peer!=peer||fresh.Scope.NetworkId!=networkId)return false;
        using var cancel=OperationToken(exact.Stop);
        // Stop is bound to this exact coordinator attempt; invalidation retires
        // locally before the network can continue. No advisory HTTP cancel here.
        try
        {
            fresh=FreezeFresh(fresh);
            _=await FreshEndpoint(cancel.Token).ConfigureAwait(false);
            var permit=coordinator.BeginPrepare(exact,fresh);if(permit==null)return false;
            using var body=Json(permit.Wire.Json);
            var reply=await Request(Send.PreparePath,body,Send.MaximumResponseBytes,TimeSpan.FromSeconds(30),cancel.Token);
            return coordinator.ApplyPrepare(exact,permit,fresh,reply.Status,reply.Body);
        }
        catch(Exception e) when(ExpectedFailure(e)){coordinator.EndAttempt(exact);return false;}
    }
    // Additional candidate defense: prove the actual file handle's immutable
    // identity against the exact admitted manifest facts. FileShare.Read acquisition
    // and protected root ownership still belong to the stage owner, not this layer.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    readonly record struct HeldIdentity(ulong VolumeSerial,ulong Low,ulong High);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct HeldAttributes{internal uint Attributes,Tag;}
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct HeldStandard{internal long AllocationSize,EndOfFile;internal uint Links;internal byte DeletePending,Directory;}
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h,int kind,out HeldIdentity info,uint size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h,int kind,out HeldAttributes info,uint size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h,int kind,out HeldStandard info,uint size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle h,StringBuilder name,uint size,uint flags);
    internal static bool MatchesHeld(FileStream held,string id,IReadOnlyList<M.Facts> facts)
    {
        if(!OperatingSystem.IsWindows()||held.CanWrite||!held.CanRead||!held.CanSeek||facts.Count is <1 or >Send.MaximumFiles)return false;
        int ordinal=-1;
        for(int i=0;i<facts.Count;i++)if(id==$"{facts[i].BatchId:N}-{i:D2}"){if(ordinal>=0)return false;ordinal=i;}
        if(ordinal<0)return false;var expected=facts[ordinal];var h=held.SafeFileHandle;
        if(!expected.StableReadHandle||!expected.OwnedExactBatch||!expected.NoReparseTraversal||!expected.LocalVolume||!expected.RegularFile||expected.LinkCount!=1||
           !GetFileInformationByHandleEx(h,18,out HeldIdentity identity,(uint)System.Runtime.InteropServices.Marshal.SizeOf<HeldIdentity>())||
           identity.VolumeSerial!=expected.Identity.VolumeSerial||identity.Low!=expected.Identity.FileIdLow||identity.High!=expected.Identity.FileIdHigh||
           !GetFileInformationByHandleEx(h,9,out HeldAttributes attrs,(uint)System.Runtime.InteropServices.Marshal.SizeOf<HeldAttributes>())||
           (attrs.Attributes&(uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
           !GetFileInformationByHandleEx(h,1,out HeldStandard standard,(uint)System.Runtime.InteropServices.Marshal.SizeOf<HeldStandard>())||
           standard.Directory!=0||standard.DeletePending!=0||standard.Links!=1||standard.EndOfFile!=expected.Bytes||held.Length!=expected.Bytes)
            return false;
        var path=new StringBuilder(2048);uint length=GetFinalPathNameByHandleW(h,path,(uint)path.Capacity,0);
        return length>0&&length<path.Capacity&&string.Equals(path.ToString(),@"\\?\"+expected.Path,StringComparison.OrdinalIgnoreCase);
    }
    internal async Task<bool> QueueUpload(Queue coordinator,Queue.Attempt exact,string id,Queue.Fresh fresh,FileStream held)
    {
        if(authority==null||!ReferenceEquals(queueOwner,coordinator)||!ReferenceEquals(exactAttempt,exact)||fresh.Peer!=peer||fresh.Scope.NetworkId!=networkId)return false;
        using var cancel=OperationToken(exact.Stop);
        Queue.Upload? permit=null;ExactContent? content=null;
        try
        {
            fresh=FreezeFresh(fresh);
            _=await FreshEndpoint(cancel.Token).ConfigureAwait(false);
            permit=coordinator.BeginUpload(exact,id,fresh);if(permit==null)return false;
            if(!MatchesHeld(held,id,fresh.Facts))throw new InvalidDataException("held identity mismatch");
            cancel.Token.ThrowIfCancellationRequested();
            // The future stage owner must supply the actual no-write/delete handle
            // and independently verified exact manifest facts. This layer never
            // opens a caller path; it hashes and serializes that same held stream.
            string computed=await HashHeld(held,permit.Wire.File.Bytes,cancel.Token);
            if(!string.Equals(computed,permit.Wire.File.Sha256,StringComparison.OrdinalIgnoreCase)||held.Length!=permit.Wire.File.Bytes)
                throw new InvalidDataException("held hash mismatch");
            if(!MatchesHeld(held,id,fresh.Facts))throw new InvalidDataException("held identity changed");
            held.Position=0;using(content=new(held,permit.Wire.File.Bytes))
            {
                var reply=await Request(permit.Wire.PathAndQuery,content,1024,TimeSpan.FromSeconds(30),cancel.Token);
                return coordinator.CompleteUpload(exact,permit,fresh,reply.Status,content.Written,content.Hash??"");
            }
        }
        catch(Exception e) when(ExpectedFailure(e))
        {
            if(permit!=null)coordinator.CompleteUpload(exact,permit,fresh,0,content?.Written??0,content?.Hash??"");
            coordinator.EndAttempt(exact);return false;
        }
    }
#endif
    // Caller disposes only after all request tasks have unwound; queue owner releases the exact attempt separately.
    public void Dispose(){if(queueOwner!=null&&exactAttempt!=null)queueOwner.EndAttempt(exactAttempt);routeRevocation.Dispose();}
    sealed class ExactContent(FileStream held,long size):HttpContent
    {
        int serialized;
        internal long Written{get;private set;}
        internal string? Hash{get;private set;}
        protected override bool TryComputeLength(out long length){length=size;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken cancel)
        {
            if(Interlocked.Exchange(ref serialized,1)!=0)throw new IOException("upload serialization retry refused");
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[64*1024];
            while(Written<size)
            {
                int read=await held.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,size-Written)),cancel);
                if(read<=0)throw new IOException("held file shrank");
                await stream.WriteAsync(buffer.AsMemory(0,read),cancel);hash.AppendData(buffer,0,read);Written+=read;
            }
            if(await held.ReadAsync(buffer.AsMemory(0,1),cancel)!=0||held.Length!=size)throw new IOException("held file grew");
            Hash=Convert.ToHexString(hash.GetHashAndReset());
        }
    }
}
