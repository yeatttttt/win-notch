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

// Isolated test adapter only. No DNS, proxy, redirects, real-LAN mode or production
// entry point. Every HTTP operation creates at most one exact loopback TCP socket,
// with a new pinned mTLS handshake before any request bytes.
internal sealed class PinnedLoopbackSendClient
{
    readonly Send.PeerScope peer;
    readonly X509Certificate2 sender;
    readonly byte[] expectedPin;
    readonly Uri origin;
    internal int SocketAttempts{get;private set;}
    internal int SuccessfulPins{get;private set;}
    internal PinnedLoopbackSendClient(Send.PeerScope peer,X509Certificate2 sender)
    {
        if(peer.LocalAddress!="127.0.0.1"||peer.RemoteAddress!="127.0.0.1"||peer.PrefixLength!=32||peer.RemotePort is <1 or >65535||
           !sender.HasPrivateKey||!string.Equals(Pin(sender),peer.SenderFingerprint,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("proof only exact loopback and sender certificate");
        this.peer=peer;this.sender=sender;expectedPin=Convert.FromHexString(peer.RemoteFingerprint);
        if(expectedPin.Length!=32)throw new InvalidDataException("receiver pin bound");
        origin=new UriBuilder("https",peer.RemoteAddress,peer.RemotePort).Uri;
    }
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
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);deadline.CancelAfter(limit);
        int attempts=0,pins=0;
        using var handler=new SocketsHttpHandler{
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
            MaxConnectionsPerServer=1,MaxResponseHeadersLength=8,PooledConnectionLifetime=TimeSpan.Zero,ConnectTimeout=TimeSpan.FromSeconds(4),
            ConnectCallback=async (context,ct)=>{
                if(Interlocked.Increment(ref attempts)!=1)throw new IOException("retry prohibited");
                SocketAttempts++;
                if(context.DnsEndPoint.Host!=peer.RemoteAddress||context.DnsEndPoint.Port!=peer.RemotePort)throw new IOException("peer route refused");
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback,peer.RemotePort),ct);
                    if(socket.LocalEndPoint is not IPEndPoint l||!l.Address.Equals(IPAddress.Loopback)||
                       socket.RemoteEndPoint is not IPEndPoint r||!r.Address.Equals(IPAddress.Loopback)||r.Port!=peer.RemotePort)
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
                    if(Interlocked.Increment(ref pins)!=1||(errors&~(SslPolicyErrors.RemoteCertificateChainErrors|SslPolicyErrors.RemoteCertificateNameMismatch))!=0||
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
        return new((int)response.StatusCode,bytes[..used]);
    }
    static StringContent Json(string json)=>new(json,Encoding.UTF8,"application/json");
    static bool ExpectedFailure(Exception e)=>e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or CryptographicException;
    internal async Task<bool> Register(CancellationToken cancel=default)
    {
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
        var permit=gate.Cancel(peer);if(permit==null)return false;
        using var lease=Lease(gate,cancel);
        try{using var body=new ByteArrayContent([]);return (await Request(permit.PathAndQuery,body,1024,TimeSpan.FromSeconds(3),lease.Token)).Status==200;}
        catch(Exception e) when(ExpectedFailure(e)){return false;}
    }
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
