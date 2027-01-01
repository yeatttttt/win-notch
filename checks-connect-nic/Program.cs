using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WinNotch.Connect.Helper;
using Discovery=WinNotch.Connect.Helper.LocalSendDiscovery;
using Policy=WinNotch.Connect.Helper.ConnectNicPolicy;

static class Program
{
    static readonly Guid Selected=Guid.Parse("12345678-2345-3456-4567-56789abcdef0");
    static readonly Guid Other=Guid.Parse("65432198-5432-1234-3210-98765abcdef1");
    static readonly Guid Network=Guid.Parse("13572468-1234-4321-1234-123456789abc");
    static readonly IPAddress Ip=IPAddress.Parse("192.168.10.5");
    static readonly Policy.AddressFact Address=new(Ip,24,true);
    static readonly Policy.AdapterFact Nic=new(Selected,9,NetworkInterfaceType.Ethernet,true,true,[Address]);
    static readonly Policy.AdapterFact Loop=new(Other,1,NetworkInterfaceType.Loopback,true,true,[new(IPAddress.Loopback,8,true)]);
    static readonly Policy.NetworkFact Private=new(Selected,Network,true,Discovery.NicCategory.Private);
    static readonly Policy.HardwareFact Physical=new(Selected,9,true,false,false,6);
    static readonly Policy.RouteFact Subnet=Route(9,"192.168.10.0","255.255.255.0","0.0.0.0",3);
    static readonly Policy.RouteFact Multicast=Route(9,"224.0.0.0","240.0.0.0","0.0.0.0",3);
    static readonly Policy.RouteFact Default=Route(9,"0.0.0.0","0.0.0.0","192.168.10.1",4);
    static readonly Policy.RouteFact LoopMulticast=Route(1,"224.0.0.0","240.0.0.0","0.0.0.0",3);
    static readonly Policy.RouteFact[] Routes=[Subnet,Multicast,Default,LoopMulticast];
    static readonly Policy.AdapterFact Vpn=new(Other,12,NetworkInterfaceType.Tunnel,true,true,[new(IPAddress.Parse("10.0.0.2"),24,true)]);
    static readonly Policy.RouteFact VpnDefault=Route(12,"0.0.0.0","0.0.0.0","10.0.0.1",4,1);
    static readonly Policy.RouteFact VpnMulticast=Route(12,"224.0.0.0","240.0.0.0","0.0.0.0",3,1);
    static readonly Policy.HostModeFact[] StrongModes=[new(9,false,false),new(12,false,false)];
    static int checks;
    static Policy.RouteFact Route(uint i,string d,string m,string n,uint t,uint metric=10)=>new(i,IPAddress.Parse(d),IPAddress.Parse(m),IPAddress.Parse(n),t,metric);
    static void Check(bool ok,string label){checks++;if(!ok)throw new Exception(label);}
    static IReadOnlyList<Discovery.NicSnapshot> Facts(Policy.AdapterFact[]? adapters=null,Policy.NetworkFact[]? networks=null,
        Policy.HardwareFact[]? hardware=null,Policy.RouteFact[]? routes=null,Policy.HostModeFact[]? hostModes=null)
        =>Policy.Evaluate(adapters??[Nic,Loop],networks??[Private],hardware??[Physical],routes??Routes,hostModes??StrongModes);
    static bool Allowed(IReadOnlyList<Discovery.NicSnapshot> snapshots)
    {
        try{Discovery.SelectPrivate(snapshots,Selected.ToString("D"),Ip);return true;}
        catch(InvalidDataException){return false;}
    }
    static void Deny(IReadOnlyList<Discovery.NicSnapshot> f,string reason)=>Check(!Allowed(f),reason);

    static void PolicyChecks()
    {
        Check(Allowed(Facts()),"single physical private route");
        Check(Allowed(Facts(adapters:[Nic with{Type=NetworkInterfaceType.Wireless80211},Loop],
            hardware:[Physical with{Type=71}])),"single physical WiFi");
        Check(Allowed(Facts(routes:[Subnet,Multicast,LoopMulticast])),"private network without default route");
        Check(Allowed(Facts(routes:[Subnet with{NextHop=Ip},Multicast with{NextHop=Ip},Default,LoopMulticast])),"valid on-link self next-hop");
        foreach(var category in new[]{Discovery.NicCategory.Public,Discovery.NicCategory.Domain,Discovery.NicCategory.Unknown})
            Deny(Facts(networks:[Private with{Category=category}]),"non-private NLM");
        Deny(Facts(networks:[]),"missing NLM");
        Deny(Facts(networks:[Private,Private]),"duplicate connected NLM");
        Deny(Facts(networks:[Private with{AdapterId=Other}]),"wrong NLM GUID");
        Deny(Facts(networks:[Private with{Connected=false}]),"NLM disconnected");
        Deny(Facts(networks:[Private with{NetworkId=Guid.Empty}]),"missing NLM network GUID");
        Deny(Facts(hardware:[]),"missing WMI");
        Deny(Facts(hardware:[Physical,Physical]),"duplicate WMI");
        Deny(Facts(hardware:[Physical with{Id=Other}]),"wrong WMI GUID");
        Deny(Facts(hardware:[Physical with{Index=10}]),"wrong WMI index");
        Deny(Facts(hardware:[Physical with{Hardware=false}]),"nonphysical WMI");
        Deny(Facts(hardware:[Physical with{Virtual=true}]),"virtual WMI");
        Deny(Facts(hardware:[Physical with{Endpoint=true}]),"endpoint WMI");
        Deny(Facts(hardware:[Physical with{Type=71}]),"WMI kind mismatch");
        Deny(Facts(adapters:[Nic with{Type=NetworkInterfaceType.Tunnel},Loop]),"VPN tunnel");
        Deny(Facts(adapters:[Nic with{Type=NetworkInterfaceType.Ppp},Loop]),"PPP");
        Deny(Facts(adapters:[Nic with{Up=false},Loop]),"down interface");
        Deny(Facts(adapters:[Nic with{Multicast=false},Loop]),"multicast unsupported");
        Deny(Facts(adapters:[Nic with{Index=0},Loop]),"invalid index");
        Deny(Facts(adapters:[Nic with{Addresses=[Address with{Preferred=false}]},Loop]),"duplicate tentative IP");
        Deny(Facts(adapters:[Nic with{Addresses=[Address with{Prefix=31}]},Loop]),"bad prefix");
        Deny(Facts(adapters:[Nic with{Addresses=[Address,new(IPAddress.Parse("192.168.10.6"),24,true)]},Loop]),"secondary address");
        Check(Allowed(Facts(adapters:[Nic,Vpn with{Type=NetworkInterfaceType.Ethernet}],routes:[Subnet,Multicast,Default,VpnMulticast])),"isolated physical multihoming");
        Check(Allowed(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Default,VpnDefault,VpnMulticast])),"PC VPN independent default allowed");
        Check(Allowed(Facts(adapters:[Nic,Vpn with{Type=NetworkInterfaceType.Ethernet,Addresses=[new(IPAddress.Parse("169.254.1.2"),16,true)]}],
            routes:[Subnet,Multicast,VpnMulticast])),"isolated APIPA second interface");
        Deny(Facts(adapters:[Nic,Vpn with{Addresses=[new(IPAddress.Parse("192.168.10.8"),24,true)]}]),"second active address inside local subnet");
        Deny(Facts(adapters:[Nic,Nic]),"duplicate interface GUID/index");
        Deny(Facts(adapters:[Nic,new(Other,9,NetworkInterfaceType.Loopback,true,true,[])]),"duplicate index");
        Deny(Facts(routes:[Multicast,Default]),"missing connected route");
        Deny(Facts(routes:[Subnet,Default]),"missing pinned multicast route");
        Deny(Facts(routes:[Subnet,Subnet,Multicast]),"duplicate subnet route");
        Deny(Facts(routes:[Subnet,Multicast,Multicast]),"duplicate multicast route");
        Check(Allowed(Facts(routes:[Subnet,Multicast,Default,Default])),"duplicate broader defaults do not affect peer prefix");
        Check(Allowed(Facts(routes:[Subnet,Multicast,Default,VpnDefault])),"route-only VPN broader default with strong-host proof");
        Deny(Facts(routes:[Subnet,Multicast,Default,VpnDefault],hostModes:[new(9,false,false)]),"route-only VPN missing host-mode proof");
        Deny(Facts(routes:[Subnet,Multicast,Default,VpnDefault],hostModes:[]),"no multihomed fallback on unavailable host modes");
        Check(Allowed(Facts(hostModes:[])),"single-interface original safe route proof retained without new ABI");
        Deny(Facts(hostModes:[new(9,true,false)]),"known weak selected send");
        Deny(Facts(hostModes:[new(9,false,true)]),"known weak selected receive");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault],hostModes:[new(9,false,false),new(12,false,true)]),"VPN weak receive rejected");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault],hostModes:[new(9,false,false),new(12,true,false)]),"VPN weak send rejected");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault],hostModes:[new(9,false,false),new(12,false,false),new(12,false,false)]),"duplicate VPN host-mode rows rejected");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault],hostModes:[new(9,false,false),new(12,false,false,Known:false)]),"unknown VPN host-mode flags rejected");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault],hostModes:[new(9,false,false),new(12,false,false),new(12,false,false,Known:false)]),"unknown duplicate VPN flags cannot be masked");
        Check(Allowed(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"192.168.0.0","255.255.0.0","10.0.0.1",4,0)])),
            "broader VPN prefix loses to direct LAN /24 regardless metric");
        Check(Allowed(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"128.0.0.0","128.0.0.0","10.0.0.1",4,0)])),
            "split-tunnel VPN /1 loses to direct LAN /24");
        foreach(uint metric in new uint[]{0,10,999,uint.MaxValue})
        {
            var overlap=Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"192.168.10.0","255.255.255.0","10.0.0.1",4,metric)]);
            Deny(overlap,"equal peer-prefix VPN competitor regardless metric");
            Check(Discovery.RefusalCode(overlap)=="nic-peer-route-conflict","peer conflict reason");
        }
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"192.168.10.128","255.255.255.128","10.0.0.1",4,999)]),"more-specific VPN peer route");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"192.168.10.22","255.255.255.255","10.0.0.1",4)]),"VPN host route to peer");
        Deny(Facts(routes:[Subnet with{Metric=uint.MaxValue},Multicast]),"unknown selected peer metric");
        Deny(Facts(routes:[Subnet,Multicast with{Metric=uint.MaxValue}]),"unknown selected multicast metric");
        foreach(uint metric in new uint[]{0,10,999})
            Check(Allowed(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault,VpnMulticast with{Metric=metric}])),
                "normal equal multicast route isolated by exact selected IP+interface pin");
        var groupConflict=Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"224.0.0.167","255.255.255.255","10.0.0.1",4)]);
        Deny(groupConflict,"more-specific VPN multicast route");
        Check(Discovery.RefusalCode(groupConflict)=="nic-multicast-route-conflict","multicast conflict reason");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnMulticast with{Type=4,NextHop=IPAddress.Parse("10.0.0.1")}]),
            "foreign multicast routed gateway, not normal direct route");
        Deny(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnMulticast with{Metric=uint.MaxValue}]),"unknown foreign multicast metric");
        Check(Discovery.RefusalCode(Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault],hostModes:[]))==
            "nic-interface-isolation-unavailable","strong-host isolation reason");
        Check(Discovery.RefusalCode(Facts(networks:[Private with{Category=Discovery.NicCategory.Public}]))==
            "nic-not-private","non-private reason");
        Check(Discovery.RefusalCode(Facts())==null,"eligible selection omits refusal");
        Deny(Facts(routes:[Subnet,Multicast,Route(9,"224.0.0.167","255.255.255.255","192.168.10.1",4)]),"group redirected to gateway");
        Deny(Facts(routes:[Subnet,Multicast,Route(9,"192.168.10.22","255.255.255.255","192.168.10.1",4)]),"peer redirected to gateway");
        Deny(Facts(routes:[Subnet,Multicast,Route(1,"192.168.10.22","255.255.255.255","0.0.0.0",3)]),"peer redirected to loopback");
        Deny(Facts(routes:[Subnet,Multicast,Route(1,"224.0.0.167","255.255.255.255","0.0.0.0",3)]),"multicast redirected to loopback");
        Deny(Facts(routes:[Subnet,Multicast,Route(9,"192.168.0.0","255.0.255.0","0.0.0.0",3)]),"noncontiguous route mask");
        Deny(Facts(routes:[Subnet,Multicast,Route(9,"192.168.11.0","255.255.255.0","0.0.0.0",0)]),"unknown route type");
        Deny(Facts(routes:[Subnet with{Type=4},Multicast]),"connected route indirect");
        Deny(Facts(routes:[Subnet,Multicast with{Type=4}]),"multicast route indirect");
        try{Discovery.SelectPrivate(Facts(),Other.ToString("D"),Ip);Check(false,"wrong explicit GUID");}
        catch(InvalidDataException){Check(true,"wrong explicit GUID");}
    }

    sealed class FakeWatch(Action dispose):IDisposable{public void Dispose()=>dispose();}
    sealed class FakeFacts:IConnectNicFacts,IConnectNetworkChangeSource
    {
        internal IReadOnlyList<Discovery.NicSnapshot> Current=Facts();
        internal Action? OnChange;
        internal Action? OnRead;
        internal bool ThrowRead,ThrowWatch;
        internal int Watches,Disposals,Reads;
        public IReadOnlyList<Discovery.NicSnapshot> Read()
        {
            Interlocked.Increment(ref Reads);OnRead?.Invoke();
            if(ThrowRead)throw new IOException("synthetic read failure");
            return Volatile.Read(ref Current);
        }
        public IDisposable Watch(Action stop)
        {
            Interlocked.Increment(ref Watches);
            if(ThrowWatch)throw new IOException("synthetic watch failure");
            OnChange=stop;
            return new FakeWatch(()=>Interlocked.Increment(ref Disposals));
        }
    }

    sealed class FakeSender:IPrivateMulticastSender
    {
        internal readonly TaskCompletionSource First=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Count, Canceled;
        internal bool Throw,Hang;
        internal LocalSendDiscovery.MulticastPlan? Plan;
        public async ValueTask SendAsync(LocalSendDiscovery.MulticastPlan plan,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();Plan=plan;Interlocked.Increment(ref Count);First.TrySetResult();
            if(Throw)throw new IOException("synthetic sender failure");
            if(Hang)try{await Task.Delay(Timeout.Infinite,cancel);}catch(OperationCanceledException){Interlocked.Increment(ref Canceled);throw;}
        }
    }
    sealed class TestClock:TimeProvider
    {
        long offset;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Interlocked.Read(ref offset);
        internal void Advance(TimeSpan diff)=>Interlocked.Add(ref offset,diff.Ticks);
    }
    static async Task WaitCount(FakeSender sender,int count)
    {
        using var limit=new CancellationTokenSource(5000);
        while(Volatile.Read(ref sender.Count)<count)await Task.Delay(15,limit.Token);
    }

    static async Task LeaseChecks()
    {
        var binding=Discovery.SelectPrivate(Facts(),Selected.ToString("D"),Ip);
        using var key=RSA.Create(2048);
        var req=new CertificateRequest("CN=WinNotch Synthetic Test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(Ip);req.CertificateExtensions.Add(san.Build());
        using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(10));
        var discover=Discovery.ForSelectedPrivate(binding,new IPEndPoint(Ip,53317),cert,"Synthetic WinNotch");
#if CONNECT_LAN_CANDIDATE
        {
            using var cancel=new CancellationTokenSource();cancel.Cancel();int stopped=0,disposed=0;
            using var alreadyInstalled=new FakeWatch(()=>disposed++);
            await using var exact=PrivateMulticastLease.StartWithExistingWindowsWatch(binding,discover,new WindowsConnectNicFacts(),alreadyInstalled,cancel.Token,()=>Interlocked.Increment(ref stopped));
            await exact.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(exact.IsStopped&&stopped==1&&disposed==0,"candidate host preinstalled watcher wiring accepts exact Windows facts, owns cancellation but not watcher disposal");
            bool refused=false;
            try{using var no=PrivateMulticastLease.Start(binding,discover,new FakeFacts(),new WindowsPrivateMulticastSender(),cancel.Token,()=>{});}
            catch(InvalidDataException){refused=true;}
            Check(refused,"candidate real sender still rejects synthetic provider");
        }
#endif
        Check(PrivateMulticastLease.ValidFresh(binding,Facts()),"fresh valid");
        Check(!PrivateMulticastLease.ValidFresh(binding,Facts(networks:[Private with{Category=Discovery.NicCategory.Public}])),"fresh public denied");
        Check(!PrivateMulticastLease.ValidFresh(binding,[Facts()[0] with{PrefixLength=25}]),"changed prefix denied");
        Check(PrivateMulticastLease.ValidFresh(binding,Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault,VpnMulticast])),
            "fresh selected route remains isolated alongside PC VPN");
        Check(!PrivateMulticastLease.ValidFresh(binding,[Facts()[0],Facts()[0] with{InterfaceId=Other.ToString("D"),Address=IPAddress.Parse("192.168.10.8")}]),
            "fresh overlapping local address defense");
        Check(!PrivateMulticastLease.ValidFresh(binding,[Facts()[0],Facts()[0] with{Address=IPAddress.Parse("10.0.0.8")}]),
            "fresh duplicate selected GUID even with different address rejected");
        Check(!PrivateMulticastLease.ValidFresh(binding,Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,Route(12,"192.168.10.0","255.255.255.0","10.0.0.1",4)])),
            "fresh overlapping VPN route denied");
        Check(!PrivateMulticastLease.ValidPlan(binding,discover.Announcement() with{Ttl=2}),"TTL invariant");
        Check(!PrivateMulticastLease.ValidPlan(binding,discover.Announcement() with{Destination=new(IPAddress.Broadcast,53317)}),"broadcast denied");
        Check(!PrivateMulticastLease.ValidPlan(binding,discover.Announcement() with{LocalAddress=IPAddress.Any}),"wildcard denied");
        Check(!PrivateMulticastLease.ValidPlan(binding,discover.Announcement() with{InterfaceId=Other.ToString("D")}),"wrong NIC denied");
        {
            var f=new FakeFacts();var sender=new FakeSender();var clock=new TestClock();
            int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped),clock);
            await sender.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(sender.Count==1&&!lease.IsStopped&&f.Watches==1&&f.Reads>=1,"first send after fresh watch");
            Check(sender.Plan is not null&&PrivateMulticastLease.ValidPlan(binding,sender.Plan),"exact datagram plan");
            // Advancing synthetic monotonic time proves interval and expiry without sleeping two minutes.
            clock.Advance(TimeSpan.FromSeconds(4));await Task.Delay(1250);
            Check(sender.Count==1,"no early repeat");
            clock.Advance(TimeSpan.FromSeconds(1));await WaitCount(sender,2);
            Check(sender.Count==2,"rate-bounded repeat");
            clock.Advance(PrivateMulticastLease.MaximumLifetime);
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&f.Disposals==1&&sender.Count==2,"lease expiry terminal");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender();int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await sender.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.OnChange!();f.OnChange!();
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1&&f.Disposals==1,"network event terminal exactly once");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender();int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await sender.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref f.Current,Facts(networks:[Private with{Category=Discovery.NicCategory.Public}]));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1,"fresh category change stops host without event");
        }
        {
            // Stable VPN/split routing eligible at start; later overlapping route
            // revokes lease even without explicit OS notification.
            var f=new FakeFacts{Current=Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault,VpnMulticast])};
            var sender=new FakeSender();int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await sender.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref f.Current,Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault,
                Route(12,"192.168.10.0","255.255.255.0","10.0.0.1",4)]));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1,"new VPN peer conflict revokes existing isolated lease");
        }
        {
            // Any actual network change notification requires a new explicit consent,
            // even if the next snapshot would once again be isolated and valid.
            var f=new FakeFacts{Current=Facts(adapters:[Nic,Vpn],routes:[Subnet,Multicast,VpnDefault,VpnMulticast])};
            var sender=new FakeSender();int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await sender.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.OnChange!();
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1,"VPN network event always revokes consent");
        }        {
            var f=new FakeFacts{ThrowRead=true};var sender=new FakeSender();int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==0&&f.Disposals==1,"fact failure no send");
        }
        {
            var f=new FakeFacts{ThrowWatch=true};var sender=new FakeSender();int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==0,"watch failure no send");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender{Throw=true};int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1,"transport failure no retry");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender{Hang=true};int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await sender.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.OnChange!();
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1,"in-flight send cancellation");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender();int stopped=0;using var cancel=new CancellationTokenSource();
            cancel.Cancel();
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,cancel.Token,()=>Interlocked.Increment(ref stopped));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check(lease.IsStopped&&stopped==1&&sender.Count==0&&f.Watches==0,"already-cancelled start");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender{Hang=true};int stopped=0;
            await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
            await lease.Completion.WaitAsync(TimeSpan.FromSeconds(6));
            Check(lease.IsStopped&&stopped==1&&sender.Count==1,"bounded send timeout");
            using var timeout=new CancellationTokenSource(2000);
            while(Volatile.Read(ref sender.Canceled)==0)await Task.Delay(10,timeout.Token);
            Check(sender.Canceled==1,"timed-out transport itself canceled");
        }
        {
            var f=new FakeFacts();var sender=new FakeSender();int stopped=0;
            using var block=new ManualResetEventSlim(false);
            f.OnRead=()=>block.Wait(TimeSpan.FromSeconds(10));
            try
            {
                await using var lease=PrivateMulticastLease.Start(binding,discover,f,sender,CancellationToken.None,()=>Interlocked.Increment(ref stopped));
                await lease.Completion.WaitAsync(TimeSpan.FromSeconds(6));
                Check(lease.IsStopped&&stopped==1&&sender.Count==0,"bounded fact timeout no send");
            }
            finally{block.Set();}
        }
    }

    static async Task<int> Main()
    {
        PolicyChecks();await LeaseChecks();
#if CONNECT_LAN_CANDIDATE
        Check(typeof(PrivateMulticastLease).Assembly.GetType("WinNotch.Connect.Helper.WindowsPrivateMulticastSender")!=null,"candidate transport compiled");
#else
        Check(typeof(PrivateMulticastLease).Assembly.GetType("WinNotch.Connect.Helper.WindowsPrivateMulticastSender")==null,"default transport absent");
#endif
        Console.WriteLine($"PASS {checks} synthetic NIC/discovery lease checks; no OS NIC read, socket or firewall operation.");
        return 0;
    }
}