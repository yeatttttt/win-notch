using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WinNotch.Connect.Helper;
using Discovery=WinNotch.Connect.Helper.LocalSendDiscovery;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;

internal static class DiscoveryChecks
{
    static readonly IPAddress Local=IPAddress.Parse("192.168.10.20"),Peer=IPAddress.Parse("192.168.10.21");
    static readonly string Actual=new('A',64);
    static readonly Discovery.NicSnapshot Nic=new("physical-1",Local,24,Discovery.NicCategory.Private,Discovery.NicKind.Ethernet,true,false,false);

    sealed class Clock:TimeProvider
    {
        long seconds;
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>seconds;
        internal void Advance()=>seconds+=60;
    }
    static bool Refused(Action action)
    {try{action();return false;}catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException){return true;}}
    static Discovery.Binding Select(Discovery.NicSnapshot n)=>Discovery.SelectPrivate([n],n.InterfaceId,n.Address);
    static X509Certificate2 Cert(IPAddress san)
    {
        using var rsa=RSA.Create(2048);
        var req=new CertificateRequest("CN=synthetic discovery",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names=new SubjectAlternativeNameBuilder();names.AddIpAddress(san);req.CertificateExtensions.Add(names.Build());
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
    }
    static string Body(string claim= "")=>JsonSerializer.Serialize(new{alias="Synthetic untrusted phone",version="2.2",
        deviceModel="Synthetic",deviceType="mobile",fingerprint=claim.Length==0?Actual:claim,port=53317,protocol="https",download=true});
    static Discovery.RegisterRequest Req(string? body=null,Proto.Peer? peer=null,string path=Discovery.RegisterPath,string method="POST",
        KeyValuePair<string,string>[]? query=null,long? length=null,byte[]? raw=null)
    {
        byte[] bytes=raw??Encoding.UTF8.GetBytes(body??Body());
        return new(method,path,peer??new(true,Peer,Actual),query??[],length??bytes.Length,new MemoryStream(bytes));
    }
    static async Task<Discovery.Result> Call(Discovery d,Discovery.RegisterRequest req)
    {using(req.Body)return await d.RegisterAsync(req);}

    internal static async Task Run(Action<bool,string> check)
    {
        var bind=Discovery.SelectPrivate([Nic],Nic.InterfaceId,Nic.Address);
        check(LoopbackReceiveHost.ListenPort(bind)==53317&&LoopbackReceiveHost.ListenPort(null)==0,
            "private receive exact default TCP port; loopback proof ephemeral");
        check(LoopbackReceiveHost.IsAddressInUse(new IOException("synthetic",new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AddressAlreadyInUse)))&&
            !LoopbackReceiveHost.IsAddressInUse(new IOException("synthetic non-port failure")),"only actual address-in-use maps to fixed port refusal");
        check(bind.Address.Equals(Local)&&bind.InterfaceId==Nic.InterfaceId&&bind.Accepts(Peer),"explicit selected private IPv4");
        check(Refused(()=>Discovery.SelectPrivate([Nic],"",Local)),"no default NIC fallback");
        check(Refused(()=>Select(Nic with{Address=IPAddress.Any})),"wildcard NIC rejected");
        check(Refused(()=>Select(Nic with{Address=IPAddress.Parse("8.8.8.8")})),"public IP rejected");
        check(Refused(()=>Select(Nic with{Category=Discovery.NicCategory.Public})),"public network category rejected");
        check(Refused(()=>Select(Nic with{Category=Discovery.NicCategory.Unknown})),"unknown network category rejected");
        check(Refused(()=>Select(Nic with{VirtualOrVpn=true}))&&Refused(()=>Select(Nic with{Kind=Discovery.NicKind.Vpn})),"VPN/virtual rejected");
        check(Refused(()=>Select(Nic with{RouteAmbiguous=true})),"ambiguous route rejected");
        check(Refused(()=>Discovery.SelectPrivate([Nic,Nic with{InterfaceId="duplicate"}],Nic.InterfaceId,Local)),"duplicate address rejected");
        check(Refused(()=>Select(Nic with{Up=false}))&&Refused(()=>Select(Nic with{PrefixLength=8})),"down or nonprivate subnet rejected");
        check(Refused(()=>Select(Nic with{Address=IPAddress.Parse("192.168.10.0")}))&&
            Refused(()=>Select(Nic with{Address=IPAddress.Parse("192.168.10.255")})),"network/broadcast selected address rejected");
        check(!bind.Accepts(Local)&&!bind.Accepts(IPAddress.Parse("192.168.10.255"))&&
            !bind.Accepts(IPAddress.Parse("192.168.11.21"))&&!bind.Accepts(IPAddress.Parse("224.0.0.167")),"only same private subnet unicast peers");

        using var cert=Cert(Local);using var wrongSan=Cert(Peer);
        var endpoint=new IPEndPoint(Local,43123);
        check(Refused(()=>Discovery.ForSelectedPrivate(bind,endpoint,wrongSan,"WinNotch")),"receiver SAN mismatch rejected");
        check(Refused(()=>Discovery.ForSelectedPrivate(bind,new IPEndPoint(Peer,43123),cert,"WinNotch")),"bound endpoint mismatch rejected");
        check(Refused(()=>Discovery.ForSelectedPrivate(bind,new IPEndPoint(Local,0),cert,"WinNotch")),"unbound zero port rejected");
        var clock=new Clock();
        var discovery=Discovery.ForSelectedPrivate(bind,endpoint,cert,"WinNotch",clock);
        string fingerprint=Convert.ToHexString(SHA256.HashData(cert.RawData));
        var plan=discovery.Announcement();
        check(plan.Ttl==1&&plan.Destination.Port==53317&&plan.Destination.Address.Equals(IPAddress.Parse("224.0.0.167"))&&
            plan.LocalAddress.Equals(Local)&&plan.InterfaceId==Nic.InterfaceId,"multicast TTL1 and exact NIC data plan only");
        using(var json=JsonDocument.Parse(plan.Payload))
        {
            var obj=json.RootElement;
            check(obj.GetProperty("announce").GetBoolean()&&obj.GetProperty("fingerprint").GetString()==fingerprint&&
                obj.GetProperty("port").GetInt32()==43123&&obj.GetProperty("protocol").GetString()=="https"&&
                !obj.GetProperty("download").GetBoolean(),"announcement uses owned cert/live port no download");
        }
        using(var loopCert=Cert(IPAddress.Loopback))
        {
            var loop=Discovery.ForLoopbackProof(new IPEndPoint(IPAddress.Loopback,43210),loopCert,"WinNotch");
            check(Refused(()=>loop.Announcement()),"loopback cannot form multicast plan");
        }
        var result=await Call(discovery,Req(Body(Actual.ToLowerInvariant())));
        check(result.Status==200&&result.Body?.Fingerprint==fingerprint&&result.Body.Port==43123&&result.Body.Download==false&&
            result.Untrusted?.ActualFingerprint==Actual&&result.Untrusted.ActualIp.Equals(Peer)&&result.Untrusted.ClaimedPort==53317,
            "register returns actual receiver and untrusted peer notice only");
        check((await Call(discovery,Req(Body(new string('B',64))))).Status==403,"claimed TLS fingerprint mismatch rejected");
        check((await Call(discovery,Req(peer:new(false,Peer,Actual)))).Status==403,"HTTP/no TLS registration denied");
        check((await Call(discovery,Req(peer:new(true,Peer,null)))).Status==403,"missing client cert denied");
        check((await Call(discovery,Req(peer:new(true,IPAddress.Parse("192.168.11.21"),Actual)))).Status==403,"outside selected subnet denied");
        check((await Call(discovery,Req(Body(fingerprint),new(true,Peer,fingerprint)))).Status==403,"self discovery rejected");
        check((await Call(discovery,Req(method:"GET"))).Status==405,"register POST only");
        check((await Call(discovery,Req(path:"/api/localsend/v2/download"))).Status==404,"download route absent");
        check((await Call(discovery,Req(query:[new("pin","123456")]))).Status==400,"PIN query refused");
        check((await Call(discovery,Req(length:Discovery.MaximumRegisterBytes+1))).Status==413,"declared metadata bound");
        check((await Call(discovery,Req(raw:new byte[Discovery.MaximumRegisterBytes+1],length:0))).Status==413,"actual metadata bound");
        check((await Call(discovery,Req(Body().Replace("\"alias\":","\"alias\":\"spoof\",\"alias\":")))).Status==400,"duplicate register key rejected");
        check((await Call(discovery,Req(Body().Replace("https","http")))).Status==400,"claimed insecure transport rejected");
        check((await Call(discovery,Req(Body().Replace("53317","0")))).Status==400,"invalid claimed port rejected");
        clock.Advance();
        bool budget=true;
        for(int i=0;i<12;i++)budget&=(await Call(discovery,Req())).Status==200;
        check(budget&&(await Call(discovery,Req())).Status==429,"bounded per-peer register rate");
        clock.Advance();
        check((await Call(discovery,Req())).Status==200,"monotonic register rate resets");
        clock.Advance();
        bool global=true;
        for(int p=30;p<34;p++)for(int i=0;i<12;i++)
            global&=(await Call(discovery,Req(peer:new(true,IPAddress.Parse("192.168.10."+p),Actual)))).Status==200;
        check(global&&(await Call(discovery,Req(peer:new(true,IPAddress.Parse("192.168.10.34"),Actual)))).Status==429,
            "bounded global register rate");
        clock.Advance();
        bool table=true;
        for(int p=30;p<46;p++)
            table&=(await Call(discovery,Req(peer:new(true,IPAddress.Parse("192.168.10."+p),Actual)))).Status==200;
        check(table&&(await Call(discovery,Req(peer:new(true,IPAddress.Parse("192.168.10.46"),Actual)))).Status==429,
            "bounded register peer table");
    }
}
