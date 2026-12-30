using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;

namespace WinNotch.Connect.Helper;

// Pure LocalSend v2 discovery/register model. The future local OS adapter must obtain real NIC
// facts and exact explicit user selection; no live interface enumeration, multicast socket,
// HTTP fallback, scan, forwarding, pairing, PIN or download implementation exists here.
internal sealed class LocalSendDiscovery
{
    internal const string RegisterPath="/api/localsend/v2/register";
    internal const int MaximumRegisterBytes=4096,DefaultTcpPort=53317,MulticastPort=53317,MulticastTtl=1;
    internal static IPAddress MulticastAddress=>new(new byte[]{224,0,0,167});
    internal enum NicCategory { Unknown,Public,Private,Domain }
    internal enum NicKind { Unknown,Ethernet,Wifi,Virtual,Vpn,Loopback }
    internal enum NicRefusal { None,InterfaceDown,NetworkNotPrivate,NonPhysical,AddressAmbiguous,AddressUnsupported,
        InterfaceIsolationUnknown,PeerRouteMissing,PeerRouteConflict,MulticastRouteMissing,MulticastRouteConflict,RouteFactsUnavailable }
    internal sealed record NicSnapshot(string InterfaceId,IPAddress Address,int PrefixLength,NicCategory Category,
        NicKind Kind,bool Up,bool VirtualOrVpn,bool RouteAmbiguous,NicRefusal Refusal=NicRefusal.None);
    internal sealed class Binding
    {
        internal string InterfaceId{get;}
        internal IPAddress Address=>Ip(address);
        internal int PrefixLength{get;}
        readonly uint address,mask;
        private Binding(string interfaceId,IPAddress ip,int prefix)
        {InterfaceId=interfaceId;PrefixLength=prefix;address=Number(ip);mask=uint.MaxValue<<(32-prefix); }
        internal bool Accepts(IPAddress peer)
        {
            if(peer.AddressFamily!=AddressFamily.InterNetwork||!Private(peer))return false;
            uint p=Number(peer),network=address&mask,broadcast=network|~mask;
            return p!=address&&p!=network&&p!=broadcast&&(p&mask)==network;
        }
        // No implicit default adapter or route fallback. Reject ambiguous duplicate address/selection,
        // public/unknown/domain categories, virtual/tunnel interfaces and non-RFC1918 IPv4 addresses.
        internal static Binding Select(IReadOnlyList<NicSnapshot> snapshot,string selectedId,IPAddress selectedAddress)
        {
            if(snapshot==null||snapshot.Count is <1 or >64||string.IsNullOrWhiteSpace(selectedId)||selectedId.Length>128||
               selectedId.Any(char.IsControl)||snapshot.Any(n=>n==null||n.Address==null)||selectedAddress==null||!Private(selectedAddress))
                throw new InvalidDataException("explicit private interface selection required");
            var matches=snapshot.Where(n=>n.InterfaceId==selectedId&&n.Address.Equals(selectedAddress)).ToArray();
            if(matches.Length!=1||snapshot.Count(n=>n.InterfaceId==selectedId)!=1||snapshot.Count(n=>n.Address.Equals(selectedAddress))!=1)
                throw new InvalidDataException("ambiguous selected interface address");
            var selected=matches[0];
            if(!selected.Up||selected.Category!=NicCategory.Private||selected.Kind is not(NicKind.Ethernet or NicKind.Wifi)||
               selected.VirtualOrVpn||selected.RouteAmbiguous||selected.Refusal!=NicRefusal.None||selected.PrefixLength is <8 or >30)
                throw new InvalidDataException("private physical route not established");
            uint address=Number(selectedAddress),mask=uint.MaxValue<<(32-selected.PrefixLength);
            uint network=address&mask,broadcast=network|~mask;
            IPAddress first=Ip(network),last=Ip(broadcast);
            if(address==network||address==broadcast||!Private(first)||!Private(last)||PrivateBlock(first)!=PrivateBlock(last))
                throw new InvalidDataException("private subnet boundary invalid");
            // Another active local address inside the selected peer subnet is ambiguous
            // even if a future fact provider omits its route-conflict flag.
            if(snapshot.Any(n=>n.Up&&n.InterfaceId!=selectedId&&n.Address.AddressFamily==AddressFamily.InterNetwork&&
                (Number(n.Address)&mask)==network))
                throw new InvalidDataException("overlapping local address");
            return new(selectedId,selectedAddress,selected.PrefixLength);
        }
    }

    internal static Binding SelectPrivate(IReadOnlyList<NicSnapshot> snapshot,string selectedId,IPAddress selectedAddress)
        =>Binding.Select(snapshot,selectedId,selectedAddress);

    // Fixed privacy-safe reason codes for an empty selection. A route-eligible NIC
    // does not prove that a VPN/WFP firewall or a phone permits LAN traffic.
    internal static string? RefusalCode(IReadOnlyList<NicSnapshot> facts)
    {
        if(facts==null||facts.Count==0)return "interfaces-unavailable";
        foreach(var n in facts)
        {
            if(n==null)continue;
            try{_ = SelectPrivate(facts,n.InterfaceId,n.Address);return null;}
            catch(InvalidDataException){}
        }
        var preferred=facts.Where(n=>n!=null&&n.Up&&!n.VirtualOrVpn&&n.Kind is NicKind.Ethernet or NicKind.Wifi).ToArray();
        var rows=preferred.Where(n=>n.Category==NicCategory.Private).ToArray();
        if(rows.Length==0)rows=preferred.Length>0?preferred:facts.Where(n=>n!=null&&n.Up).ToArray();
        var reasons=rows.Select(n=>n.Refusal).ToHashSet();
        // Prefer actionable route/isolation causes over the unrelated VPN interface's category.
        foreach(var reason in new[]{NicRefusal.PeerRouteConflict,NicRefusal.MulticastRouteConflict,NicRefusal.InterfaceIsolationUnknown,
            NicRefusal.AddressAmbiguous,NicRefusal.PeerRouteMissing,NicRefusal.MulticastRouteMissing,NicRefusal.RouteFactsUnavailable,
            NicRefusal.AddressUnsupported,NicRefusal.NetworkNotPrivate,NicRefusal.NonPhysical,NicRefusal.InterfaceDown})
            if(reasons.Contains(reason))return reason switch
            {
                NicRefusal.PeerRouteConflict=>"nic-peer-route-conflict",
                NicRefusal.MulticastRouteConflict=>"nic-multicast-route-conflict",
                NicRefusal.InterfaceIsolationUnknown=>"nic-interface-isolation-unavailable",
                NicRefusal.AddressAmbiguous=>"nic-address-ambiguous",
                NicRefusal.PeerRouteMissing or NicRefusal.MulticastRouteMissing or NicRefusal.RouteFactsUnavailable=>"nic-route-unavailable",
                NicRefusal.AddressUnsupported=>"nic-address-unsupported",
                NicRefusal.NetworkNotPrivate=>"nic-not-private",
                NicRefusal.NonPhysical=>"nic-not-physical",
                _=>"interfaces-unavailable"
            };
        return "interfaces-unavailable";
    }
    internal sealed record ReceiverInfo(
        [property:JsonPropertyName("alias")]string Alias,
        [property:JsonPropertyName("version")]string Version,
        [property:JsonPropertyName("deviceModel")]string DeviceModel,
        [property:JsonPropertyName("deviceType")]string DeviceType,
        [property:JsonPropertyName("fingerprint")]string Fingerprint,
        [property:JsonPropertyName("port")]int Port,
        [property:JsonPropertyName("protocol")]string Protocol,
        [property:JsonPropertyName("download")]bool Download);
    internal sealed record MulticastPlan(string InterfaceId,IPAddress LocalAddress,IPEndPoint Destination,int Ttl,byte[] Payload);
    internal sealed record UntrustedPeer(string Alias,IPAddress ActualIp,string ActualFingerprint,int ClaimedPort);
    internal sealed record Result(int Status,ReceiverInfo? Body=null,UntrustedPeer? Untrusted=null);
    internal sealed record RegisterRequest(string Method,string Path,Proto.Peer Connection,IReadOnlyList<KeyValuePair<string,string>> Query,long? ContentLength,Stream Body);
    readonly Binding? binding;
    readonly ReceiverInfo receiver;
    readonly TimeProvider time;
    readonly object gate=new();
    readonly Dictionary<IPAddress,int> peerCounts=[];
    readonly SemaphoreSlim capacity=new(4);
    long window;
    int total;

    LocalSendDiscovery(Binding? binding,IPEndPoint liveEndpoint,X509Certificate2 certificate,string alias,TimeProvider? clock)
    {
        if(liveEndpoint.Port<=0||!liveEndpoint.Address.Equals(binding?.Address??IPAddress.Loopback)||!SafeAlias(alias)||
           !certificate.HasPrivateKey||DateTime.UtcNow<certificate.NotBefore.ToUniversalTime()||DateTime.UtcNow>certificate.NotAfter.ToUniversalTime())
            throw new InvalidDataException("receiver endpoint/cert invalid");
        var sans=certificate.Extensions.Cast<X509Extension>().Where(e=>e.Oid?.Value=="2.5.29.17").ToArray();
        if(sans.Length!=1||!new X509SubjectAlternativeNameExtension(sans[0].RawData,sans[0].Critical)
            .EnumerateIPAddresses().Any(ip=>ip.Equals(liveEndpoint.Address)))
            throw new InvalidDataException("receiver cert SAN does not match endpoint");
        this.binding=binding;
        receiver=new(alias,"2.2","WinNotch","desktop",Convert.ToHexString(SHA256.HashData(certificate.RawData)),liveEndpoint.Port,"https",false);
        time=clock??TimeProvider.System;
        window=time.GetTimestamp();
    }

    // Endpoint and certificate are supplied only by the owning host, from its actual bound port
    // and owned key. No caller-provided advertised IP/port may replace those facts.
    internal static LocalSendDiscovery ForSelectedPrivate(Binding binding,IPEndPoint liveEndpoint,X509Certificate2 ownedCertificate,
        string localAlias,TimeProvider? clock=null)=>new(binding??throw new ArgumentNullException(nameof(binding)),liveEndpoint,ownedCertificate,localAlias,clock);
    internal static LocalSendDiscovery ForLoopbackProof(IPEndPoint liveEndpoint,X509Certificate2 ownedCertificate,
        string localAlias,TimeProvider? clock=null)=>new(null,liveEndpoint,ownedCertificate,localAlias,clock);

    internal ReceiverInfo Info=>receiver;

    internal MulticastPlan Announcement()
    {
        if(binding==null)throw new InvalidOperationException("loopback proof cannot announce");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new{alias=receiver.Alias,version=receiver.Version,
            deviceModel=receiver.DeviceModel,deviceType=receiver.DeviceType,fingerprint=receiver.Fingerprint,
            port=receiver.Port,protocol=receiver.Protocol,download=false,announce=true});
        if(bytes.Length>1024)throw new InvalidDataException("announcement bound");
        // Data only: future sender must pin IP_MULTICAST_IF to this selected address, TTL=1;
        // never send to broadcast, default interface, or public/VPN route.
        return new(binding.InterfaceId,binding.Address,new IPEndPoint(MulticastAddress,MulticastPort),MulticastTtl,bytes);
    }

    internal async Task<Result> RegisterAsync(RegisterRequest request,CancellationToken cancel=default)
    {
        if(request.Connection is not{Tls:true,RemoteAddress:not null,ClientCertificateSha256:var actual}||
           !Digest(actual))return new(403);
        IPAddress suppliedPeer=request.Connection.RemoteAddress!;
        if(suppliedPeer.AddressFamily!=AddressFamily.InterNetwork)return new(403);
        IPAddress peer=new(suppliedPeer.GetAddressBytes());
        if(!(binding?.Accepts(peer)??peer.Equals(IPAddress.Loopback))||
           string.Equals(actual,receiver.Fingerprint,StringComparison.OrdinalIgnoreCase))return new(403);
        if(cancel.IsCancellationRequested)return new(403);
        if(!TakeRate(peer))return new(429);
        if(request.Path!=RegisterPath)return new(404);
        if(request.Method!="POST")return new(405);
        if(request.Query==null||request.Query.Count!=0||request.Body==null||!request.Body.CanRead||request.ContentLength is <0)return new(400);
        if(request.ContentLength>MaximumRegisterBytes)return new(413);
        if(!capacity.Wait(0))return new(429);
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            byte[] data=new byte[MaximumRegisterBytes+1];
            int length=0;
            while(true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                int read=await request.Body.ReadAsync(data.AsMemory(length),timeout.Token);
                if(read==0)break;
                if(read<0||read>data.Length-length)return new(400);
                length+=read;
                if(length>MaximumRegisterBytes)return new(413);
            }
            if(request.ContentLength.HasValue&&request.ContentLength.Value!=length)return new(400);
            using var doc=JsonDocument.Parse(data.AsMemory(0,length),new JsonDocumentOptions{MaxDepth=5});
            var info=doc.RootElement;
            Unique(info);
            if(info.ValueKind!=JsonValueKind.Object)return new(400);
            string alias=String(info,"alias"),version=String(info,"version"),claimed=String(info,"fingerprint");
            if(!Digest(claimed)||!string.Equals(claimed,actual,StringComparison.OrdinalIgnoreCase))return new(403);
            if(!SafeAlias(alias)||version is not("2.0" or "2.1" or "2.2")||String(info,"protocol")!="https"||
               !info.TryGetProperty("port",out var portValue)||portValue.ValueKind!=JsonValueKind.Number||
               !portValue.TryGetInt32(out int port)||port is <1 or >65535)return new(400);
            if(info.TryGetProperty("deviceType",out var type)&&type.ValueKind!=JsonValueKind.Null&&
               (type.ValueKind!=JsonValueKind.String||type.GetString() is not("mobile" or "desktop" or "web" or "headless" or "server")))return new(400);
            if(info.TryGetProperty("deviceModel",out var model)&&model.ValueKind!=JsonValueKind.Null&&
               (model.ValueKind!=JsonValueKind.String||!SafeAlias(model.GetString())))return new(400);
            if(info.TryGetProperty("download",out var download)&&download.ValueKind is not(JsonValueKind.True or JsonValueKind.False))return new(400);
            // Metadata only; claimed port/alias is untrusted. No peer cache, connection, pairing or
            // receive token is created by register; any later upload still needs explicit consent.
            return new(200,receiver,new(alias,peer,actual!.ToUpperInvariant(),port));
        }
        catch(JsonException){return new(400);}
        catch(InvalidDataException){return new(400);}
        catch(InvalidOperationException){return new(400);}
        catch(OperationCanceledException){return new(403);}
        catch(IOException){return new(500);}
        finally{capacity.Release();}
    }

    bool TakeRate(IPAddress peer)
    {
        lock(gate)
        {
            long now=time.GetTimestamp();
            if(time.GetElapsedTime(window,now)>=TimeSpan.FromMinutes(1)){window=now;total=0;peerCounts.Clear();}
            if(total>=48||!peerCounts.TryGetValue(peer,out int count)&&peerCounts.Count>=16||count>=12)return false;
            total++;peerCounts[peer]=count+1;return true;
        }
    }
    static string String(JsonElement info,string name)=>info.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?
        value.GetString()!:throw new InvalidDataException("invalid register string");
    static void Unique(JsonElement element)
    {
        if(element.ValueKind==JsonValueKind.Object)
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var p in element.EnumerateObject()){if(!names.Add(p.Name))throw new InvalidDataException("duplicate key");Unique(p.Value);}
        }
        else if(element.ValueKind==JsonValueKind.Array)foreach(var e in element.EnumerateArray())Unique(e);
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static bool SafeAlias(string? s)=>s is{Length:>0 and <=80}&&s.Trim()==s&&s.All(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&
        char.GetUnicodeCategory(c) is not(UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
    static int PrivateBlock(IPAddress ip)
    {
        if(ip.AddressFamily!=AddressFamily.InterNetwork)return 0;
        var bytes=ip.GetAddressBytes();
        return bytes[0]==10?1:bytes[0]==172&&bytes[1] is >=16 and <=31?2:bytes[0]==192&&bytes[1]==168?3:0;
    }
    static bool Private(IPAddress ip)=>PrivateBlock(ip)!=0;
    static uint Number(IPAddress ip)=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
    static IPAddress Ip(uint value)
    {Span<byte> b=stackalloc byte[4];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b,value);return new(b);}
}
