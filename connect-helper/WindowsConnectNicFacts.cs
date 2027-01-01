using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Discovery = WinNotch.Connect.Helper.LocalSendDiscovery;

namespace WinNotch.Connect.Helper;

// Public COM-visible sink interface solely for NLM connection point marshaling.
[ComVisible(true),Guid("DCB00004-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IConnectNlmEvents
{
    [PreserveSig] int NetworkAdded(Guid id);
    [PreserveSig] int NetworkDeleted(Guid id);
    [PreserveSig] int NetworkConnectivityChanged(Guid id,int connectivity);
    [PreserveSig] int NetworkPropertyChanged(Guid id,int flags);
}
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class ConnectNlmSink:IConnectNlmEvents
{
    readonly Action changed;
    internal ConnectNlmSink(Action changed)=>this.changed=changed;
    public int NetworkAdded(Guid id){changed();return 0;}
    public int NetworkDeleted(Guid id){changed();return 0;}
    public int NetworkConnectivityChanged(Guid id,int connectivity){changed();return 0;}
    public int NetworkPropertyChanged(Guid id,int flags){if((flags&0x11)!=0)changed();return 0;}
}

internal interface IConnectNicFacts
{
    IReadOnlyList<Discovery.NicSnapshot> Read();
}

internal interface IConnectNetworkChangeSource
{
    IDisposable Watch(Action stop);
}

// The policy does not take friendly names, interface descriptions, or caller assertions as evidence.
// A fresh Windows snapshot must corroborate the same adapter GUID/index in independent OS APIs.
internal static class ConnectNicPolicy
{
    internal sealed record AddressFact(IPAddress Address, int Prefix, bool Preferred);
    internal sealed record AdapterFact(Guid Id, uint Index, NetworkInterfaceType Type, bool Up, bool Multicast,
        IReadOnlyList<AddressFact> Addresses);
    internal sealed record NetworkFact(Guid AdapterId, Guid NetworkId, bool Connected, Discovery.NicCategory Category);
    internal sealed record HardwareFact(Guid Id, uint Index, bool Hardware, bool Virtual, bool Endpoint, uint Type);
    internal sealed record RouteFact(uint Index, IPAddress Destination, IPAddress Mask, IPAddress NextHop, uint Type,uint Metric=1);
    internal sealed record HostModeFact(uint Index,bool WeakSend,bool WeakReceive,bool Known=true);

    internal static IReadOnlyList<Discovery.NicSnapshot> Evaluate(IReadOnlyList<AdapterFact> adapters,
        IReadOnlyList<NetworkFact> networks, IReadOnlyList<HardwareFact> hardware, IReadOnlyList<RouteFact> routes,
        IReadOnlyList<HostModeFact> hostModes)
    {
        if(adapters.Count is <1 or >64 || networks.Count >128 || hardware.Count >128 || hostModes.Count>128 ||
           routes.Count is <1 or >4096 || adapters.Any(a=>a.Id==Guid.Empty || a.Addresses.Count>16) ||
           adapters.Select(a=>a.Id).Distinct().Count()!=adapters.Count ||
           adapters.Where(a=>a.Index!=0).Select(a=>a.Index).Distinct().Count()!=adapters.Count(a=>a.Index!=0))
            return Array.Empty<Discovery.NicSnapshot>();

        var loopback=adapters.Where(a=>a.Type==NetworkInterfaceType.Loopback).Select(a=>a.Index).ToHashSet();
        var live=adapters.Where(a=>a.Up&&a.Type!=NetworkInterfaceType.Loopback&&a.Addresses.Count!=0).ToArray();
        // Route-only VPNs are also interfaces, even if they expose no preferred IPv4 address.
        var relevant=routes.Where(r=>r.Type!=2&&!loopback.Contains(r.Index)).Select(r=>r.Index)
            .Concat(live.Select(a=>a.Index)).ToHashSet();
        bool multihomed=relevant.Count>1;
        bool isolated=relevant.All(index=>index!=0&&hostModes.Count(h=>h.Index==index)==1&&
            hostModes.Any(h=>h.Index==index&&h.Known&&!h.WeakSend&&!h.WeakReceive));
        // Previous single-interface proof remains available if the new optional OS fact is
        // unsupported. Never extend that fallback to a second active or route-only interface.
        // If a single interface is known to be weak or duplicated, refuse it too.
        if(!multihomed&&hostModes.Count==0&&relevant.Count==1&&!relevant.Contains(0))isolated=true;

        var output=new List<Discovery.NicSnapshot>();
        foreach(var nic in adapters.Where(a=>a.Type!=NetworkInterfaceType.Loopback))
        {
            var n=networks.Where(x=>x.AdapterId==nic.Id&&x.Connected).ToArray();
            var h=hardware.Where(x=>x.Id==nic.Id).ToArray();
            var kind=nic.Type switch
            {
                NetworkInterfaceType.Ethernet=>Discovery.NicKind.Ethernet,
                NetworkInterfaceType.Wireless80211=>Discovery.NicKind.Wifi,
                NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel=>Discovery.NicKind.Vpn,
                _=>Discovery.NicKind.Unknown
            };
            bool verifiedPhysical=h.Length==1&&h[0].Index==nic.Index&&h[0].Hardware&&!h[0].Virtual&&!h[0].Endpoint&&
                h[0].Type==(uint)nic.Type&&kind is Discovery.NicKind.Ethernet or Discovery.NicKind.Wifi;
            var category=n.Length==1&&n[0].NetworkId!=Guid.Empty?n[0].Category:Discovery.NicCategory.Unknown;
            foreach(var address in nic.Addresses)
            {
                var reason=!nic.Up?Discovery.NicRefusal.InterfaceDown:
                    !verifiedPhysical?Discovery.NicRefusal.NonPhysical:
                    category!=Discovery.NicCategory.Private?Discovery.NicRefusal.NetworkNotPrivate:
                    nic.Addresses.Count!=1||nic.Index==0||!address.Preferred||
                    adapters.Sum(a=>a.Addresses.Count(x=>x.Address.Equals(address.Address)))!=1?Discovery.NicRefusal.AddressAmbiguous:
                    !PrivateSubnet(address)?Discovery.NicRefusal.AddressUnsupported:
                    !isolated?Discovery.NicRefusal.InterfaceIsolationUnknown:
                    !nic.Multicast?Discovery.NicRefusal.MulticastRouteMissing:
                    RouteReason(nic.Index,address,routes,adapters,live);
                output.Add(new(nic.Id.ToString("D"),address.Address,address.Prefix,category,kind,
                    nic.Up,!verifiedPhysical,reason!=Discovery.NicRefusal.None,reason));
                if(output.Count>64)return Array.Empty<Discovery.NicSnapshot>();
            }
        }
        return output.AsReadOnly();
    }

    static int PrivateBlock(uint ip)=>ip>>24==10?1:(ip&0xfff00000)==0xac100000?2:(ip&0xffff0000)==0xc0a80000?3:0;
    static bool PrivateSubnet(AddressFact address)
    {
        if(address.Address.AddressFamily!=AddressFamily.InterNetwork||address.Prefix is <8 or >30)return false;
        uint ip=Number(address.Address),mask=uint.MaxValue<<(32-address.Prefix),network=ip&mask,broadcast=network|~mask;
        int block=PrivateBlock(ip);
        return block!=0&&ip!=network&&ip!=broadcast&&PrivateBlock(network)==block&&PrivateBlock(broadcast)==block;
    }

    static Discovery.NicRefusal RouteReason(uint index,AddressFact address,IReadOnlyList<RouteFact> routes,
        IReadOnlyList<AdapterFact> adapters,IReadOnlyList<AdapterFact> live)
    {
        uint ip=Number(address.Address),mask=uint.MaxValue<<(32-address.Prefix),subnet=ip&mask;
        const uint groupMask=0xf0000000,groupNetwork=0xe0000000;
        uint group=Number(Discovery.MulticastAddress);
        int connected=0,multicast=0;
        // A competing local address actually inside the chosen subnet would also be
        // ambiguous, regardless of the advertised route metric/prefix.
        if(live.Any(a=>a.Index!=index&&a.Addresses.Any(x=>x.Address.AddressFamily==AddressFamily.InterNetwork&&
            (Number(x.Address)&mask)==subnet)))return Discovery.NicRefusal.PeerRouteConflict;
        // Windows route selection uses longest prefix first, then lower metric for
        // equal prefix. We deliberately reject equal or more-specific *foreign*
        // peer-subnet routes even if their metric is worse; no VPN route fallback.
        // https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-tcpip-interfaces-interface-routes-route-metric
        foreach(var r in routes)
        {
            if(r.Destination.AddressFamily!=AddressFamily.InterNetwork||r.Mask.AddressFamily!=AddressFamily.InterNetwork||
               r.NextHop.AddressFamily!=AddressFamily.InterNetwork)return Discovery.NicRefusal.RouteFactsUnavailable;
            uint rd=Number(r.Destination),rm=Number(r.Mask),rh=Number(r.NextHop);
            if(r.Type==2)continue;
            if(r.Type is not(3 or 4)||r.Index==0||(rd&rm)!=rd||(~rm&(~rm+1))!=0)
                return Discovery.NicRefusal.RouteFactsUnavailable;
            bool direct=r.Type==3&&(rh==0||rh==ip);
            // Metric1 is the combined route/interface metric in the Windows MIB row.
            // Unknown metric on a relevant route is not proof of an on-link path.
            if(rm>=mask&&(rd&mask)==subnet)
            {
                if(r.Index!=index||!direct||r.Metric==uint.MaxValue)return Discovery.NicRefusal.PeerRouteConflict;
                if(rd==subnet&&rm==mask)connected++;
            }
            if(rm>=groupMask&&(group&rm)==rd)
            {
                if(r.Index==index)
                {
                    if(!direct||r.Metric==uint.MaxValue)return Discovery.NicRefusal.MulticastRouteConflict;
                    if(rd==groupNetwork&&rm==groupMask)multicast++;
                }
                else
                {
                    // The normal direct /4 on other NICs (including loopback/VPN)
                    // is not an alternate socket path: source bind + IP_MULTICAST_IF
                    // pins this datagram to the chosen physical interface. Refuse a
                    // more-specific foreign route or a foreign gateway for the group.
                    bool ordinary=rm==groupMask&&rd==groupNetwork&&r.Type==3&&r.Metric!=uint.MaxValue&&
                        (rh==0||adapters.Any(a=>a.Index==r.Index&&a.Addresses.Any(x=>
                            x.Address.AddressFamily==AddressFamily.InterNetwork&&Number(x.Address)==rh)));
                    if(!ordinary)return Discovery.NicRefusal.MulticastRouteConflict;
                }
            }
        }
        if(connected!=1)return connected==0?Discovery.NicRefusal.PeerRouteMissing:Discovery.NicRefusal.PeerRouteConflict;
        if(multicast!=1)return multicast==0?Discovery.NicRefusal.MulticastRouteMissing:Discovery.NicRefusal.MulticastRouteConflict;
        return Discovery.NicRefusal.None;
    }
    static uint Number(IPAddress ip)=>BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
}

internal sealed class WindowsConnectNicFacts : IConnectNicFacts,IConnectNetworkChangeSource
{
    // Do not call from a UI event handler. COM/WMI and IP Helper are local OS reads.
    // Inability to establish any independent source is a denial, never a fallback to an IP heuristic.
    public IReadOnlyList<Discovery.NicSnapshot> Read()
    {
        if(!OperatingSystem.IsWindows())return Array.Empty<Discovery.NicSnapshot>();
        try
        {
            var adapters=ReadAdapters();
            var networks=ReadCategories();
            var hardware=ReadHardware();
            var routes=ReadRoutes();
            var hostModes=ReadHostModes(); // read-only IPv4 active-store strong-host facts
            return ConnectNicPolicy.Evaluate(adapters,networks,hardware,routes,hostModes);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {return Array.Empty<Discovery.NicSnapshot>();}
    }

#if CONNECT_SEND_PRIVATE_CANDIDATE
    // Exact outbound NLM identity seam, using the same read-only NetworkFact
    // snapshot already used by the receive policy. No friendly names/SSIDs.
    internal sealed record SelectedNetwork(string NetworkId,IReadOnlyList<Discovery.NicSnapshot> Facts);
    internal static SelectedNetwork? BindSelectedNetwork(IReadOnlyList<Discovery.NicSnapshot> facts,
        IReadOnlyList<ConnectNicPolicy.NetworkFact> before,IReadOnlyList<ConnectNicPolicy.NetworkFact> after,
        string selectedId,IPAddress address,int prefix)
    {
        if(!Guid.TryParseExact(selectedId,"D",out var id)||id==Guid.Empty||before==null||after==null||
           before.Count is <1 or >128||after.Count is <1 or >128)return null;
        try
        {
            var route=Discovery.SelectPrivate(facts,selectedId,address);
            if(route.PrefixLength!=prefix)return null;
            var first=before.Where(n=>n.AdapterId==id&&n.Connected).ToArray();
            var last=after.Where(n=>n.AdapterId==id&&n.Connected).ToArray();
            if(first.Length!=1||last.Length!=1||first[0]!=last[0]||
               first[0].NetworkId==Guid.Empty||first[0].Category!=Discovery.NicCategory.Private)return null;
            // Do not export the NLM rows or any other adapter's identity.
            // Route facts remain bounded in owner memory for exact endpoint policy.
            return new(first[0].NetworkId.ToString("D"),Array.AsReadOnly(facts.ToArray()));
        }
        catch(Exception e) when(e is InvalidDataException or ArgumentException or NullReferenceException){return null;}
    }
    internal SelectedNetwork? ReadSelectedNetwork(string selectedId,IPAddress address,int prefix)
    {
        if(!OperatingSystem.IsWindows())return null;
        try
        {
            // NLM identity brackets the same fresh authoritative physical NIC,
            // address, route and strong-host checks. Existing watcher detects any
            // observable change; a switched private network with same IP fails.
            var before=ReadCategories();
            var facts=ConnectNicPolicy.Evaluate(ReadAdapters(),before,ReadHardware(),ReadRoutes(),ReadHostModes());
            var after=ReadCategories();
            return BindSelectedNetwork(facts,before,after,selectedId,address,prefix);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }
#endif
    public IDisposable Watch(Action stop)=>new WindowsWatch(stop);

    static List<ConnectNicPolicy.AdapterFact> ReadAdapters()
    {
        var result=new List<ConnectNicPolicy.AdapterFact>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(result.Count>=64||!Guid.TryParse(nic.Id,out Guid id)||id==Guid.Empty)throw new InvalidDataException();
            var props=nic.GetIPProperties();
            var addresses=new List<ConnectNicPolicy.AddressFact>();
            uint index=0;
            if(nic.Supports(NetworkInterfaceComponent.IPv4))
            {
                index=checked((uint)props.GetIPv4Properties().Index);
                foreach(var a in props.UnicastAddresses.Where(x=>x.Address.AddressFamily==AddressFamily.InterNetwork))
                {
                    if(addresses.Count>=16)throw new InvalidDataException();
                    addresses.Add(new(new IPAddress(a.Address.GetAddressBytes()),a.PrefixLength,
                        a.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred));
                }
            }
            result.Add(new(id,index,nic.NetworkInterfaceType,nic.OperationalStatus==OperationalStatus.Up,nic.SupportsMulticast,addresses));
        }
        return result;
    }

    // Microsoft NLM ABI, exact adapter ID rather than network name or default profile.
    // https://learn.microsoft.com/windows/win32/api/netlistmgr/nf-netlistmgr-inetworkconnection-getadapterid
    // https://learn.microsoft.com/windows/win32/api/netlistmgr/nf-netlistmgr-inetwork-getcategory
    // ABI declarations from SDK netlistmgr.h (interfaces are dual / IDispatch).
    [ComImport,Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetworkList
    {
        [PreserveSig] int GetNetworks(int flags,out IntPtr networks);
        [PreserveSig] int GetNetwork(Guid id,out INetwork network);
        [PreserveSig] int GetNetworkConnections(out IConnections connections);
    }
    [ComImport,Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IConnections
    {
        [PreserveSig] int GetNewEnum(out IntPtr enumerator);
        [PreserveSig] int Next(uint count,out IConnection? connection,ref uint fetched);
    }
    [ComImport,Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IConnection
    {
        [PreserveSig] int GetNetwork(out INetwork network);
        [PreserveSig] int GetInternet(out short connected);
        [PreserveSig] int GetIsConnected(out short connected);
        [PreserveSig] int GetConnectivity(out int connectivity);
        [PreserveSig] int GetConnectionId(out Guid id);
        [PreserveSig] int GetAdapterId(out Guid id);
    }
    [ComImport,Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetwork
    {
        [PreserveSig] int GetName(out IntPtr name);
        [PreserveSig] int SetName(IntPtr name);
        [PreserveSig] int GetDescription(out IntPtr description);
        [PreserveSig] int SetDescription(IntPtr description);
        [PreserveSig] int GetNetworkId(out Guid id);
        [PreserveSig] int GetDomainType(out int type);
        [PreserveSig] int GetConnections(out IConnections connections);
        [PreserveSig] int GetTime(out uint a,out uint b,out uint c,out uint d);
        [PreserveSig] int GetInternet(out short connected);
        [PreserveSig] int GetIsConnected(out short connected);
        [PreserveSig] int GetConnectivity(out int connectivity);
        [PreserveSig] int GetCategory(out int category);
    }

    static List<ConnectNicPolicy.NetworkFact> ReadCategories()
    {
        var result=new List<ConnectNicPolicy.NetworkFact>();
        object? manager=null;IConnections? list=null;
        try
        {
            manager=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true)!);
            if(manager is not INetworkList nlm||nlm.GetNetworkConnections(out list)!=0||list==null)throw new InvalidDataException();
            int seen=0;
            while(true)
            {
                uint fetched=0;
                int hr=list.Next(1,out IConnection? connection,ref fetched);
                try
                {
                    if(hr==1&&fetched==0&&connection==null)break;
                    if(hr!=0||fetched!=1||connection==null||++seen>128)throw new InvalidDataException();
                    if(connection.GetIsConnected(out short connected)!=0||connection.GetAdapterId(out Guid adapter)!=0||adapter==Guid.Empty)
                        throw new InvalidDataException();
                    if(connected==0)continue;
                    if(connected!=-1||connection.GetConnectivity(out int connectionMode)!=0||
                       connection.GetNetwork(out INetwork network)!=0||network==null)throw new InvalidDataException();
                    try
                    {
                        if(network.GetNetworkId(out Guid netId)!=0||network.GetCategory(out int category)!=0||
                           network.GetDomainType(out int domain)!=0||network.GetIsConnected(out short active)!=0)
                            throw new InvalidDataException();
                        var kind=category switch{0=>Discovery.NicCategory.Public,1=>Discovery.NicCategory.Private,
                            2=>Discovery.NicCategory.Domain,_=>Discovery.NicCategory.Unknown};
                        if(domain!=0||active!=-1||(connectionMode&0x70)==0)kind=Discovery.NicCategory.Unknown;
                        result.Add(new(adapter,netId,true,kind));
                    }
                    finally{Release(network);}
                }
                finally{Release(connection);}
            }
            return result;
        }
        finally{Release(list);Release(manager);}
    }

    // Local WMI MSFT_NetAdapter, HardwareInterface + !Virtual + !EndPointInterface
    // corroborated by the same OS GUID, IPv4 interface index and physical Ethernet/Wi-Fi type.
    // https://learn.microsoft.com/previous-versions/windows/desktop/legacy/hh968170(v=vs.85)
    static List<ConnectNicPolicy.HardwareFact> ReadHardware()
    {
        object? locator=null,services=null,rows=null;
        var result=new List<ConnectNicPolicy.HardwareFact>();
        try
        {
            locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!);
            services=((dynamic)locator!).ConnectServer(".",@"root\StandardCimv2");
            // SWbemObjectSet's forward-only flag (0x20) is incompatible with the
            // .NET COM IEnumerable adapter: actual Windows GetEnumerator returned
            // DISP_E_EXCEPTION (0x80020009). Use semisynchronous 0x10 without
            // forward-only, still project only the six required properties and cap
            // enumeration. Caller's read deadline continues to bound the wait.
            // https://learn.microsoft.com/windows/win32/wmisdk/swbemservices-execquery
            rows=((dynamic)services).ExecQuery("SELECT InterfaceGuid,InterfaceIndex,HardwareInterface,Virtual,EndPointInterface,InterfaceType FROM MSFT_NetAdapter","WQL",16);
            int seen=0;
            foreach(object row in (System.Collections.IEnumerable)rows)
            {
                object? properties=null;
                try
                {
                    if(++seen>128)throw new InvalidDataException();
                    // Use the documented WMI property collection instead of late-bound
                    // dynamic instance properties (which are provider/interop dependent).
                    properties=((dynamic)row).Properties_;
                    if(properties==null)throw new InvalidDataException();
                    if(!Guid.TryParse(WmiValue(properties,"InterfaceGuid") as string,out Guid guid)||guid==Guid.Empty)continue;
                    object? hardware=WmiValue(properties,"HardwareInterface"),virt=WmiValue(properties,"Virtual"),
                        endpoint=WmiValue(properties,"EndPointInterface");
                    if(hardware is not bool hw||virt is not bool v||endpoint is not bool ep||
                       !WmiPositiveUInt(WmiValue(properties,"InterfaceIndex"),out uint index)||
                       !WmiPositiveUInt(WmiValue(properties,"InterfaceType"),out uint type))continue;
                    result.Add(new(guid,index,hw,v,ep,type));
                }
                finally{Release(properties);Release(row);}
            }
            return result;
        }
        finally{Release(rows);Release(services);Release(locator);}
    }

    // Multihoming requires a strong-host proof, including interfaces represented
    // solely by IPv4 routes. WeakHostReceive on an unrelated interface could otherwise
    // accept traffic addressed to the bound physical NIC. Never modify these settings.
    // https://learn.microsoft.com/windows/win32/fwp/wmi/nettcpipprov/msft-netipinterface
    // https://learn.microsoft.com/windows/win32/api/netioapi/ns-netioapi-mib_ipinterface_row
    static List<ConnectNicPolicy.HostModeFact> ReadHostModes()
    {
        object? locator=null,services=null,rows=null;
        var result=new List<ConnectNicPolicy.HostModeFact>();
        try
        {
            locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!);
            services=((dynamic)locator!).ConnectServer(".", @"root\StandardCimv2");
            rows=((dynamic)services).ExecQuery("SELECT InterfaceIndex,AddressFamily,Store,WeakHostSend,WeakHostReceive FROM MSFT_NetIPInterface WHERE AddressFamily=2 AND Store=1","WQL",16);
            int seen=0;
            foreach(object row in (System.Collections.IEnumerable)rows)
            {
                object? properties=null;
                try
                {
                    if(++seen>128)throw new InvalidDataException();
                    properties=((dynamic)row).Properties_;
                    if(properties==null)throw new InvalidDataException();
                    if(!WmiPositiveUInt(WmiValue(properties,"InterfaceIndex"),out uint index))throw new InvalidDataException();
                    if(!WmiSmallNumber(WmiValue(properties,"AddressFamily"),out uint family)||family!=2||
                       !WmiSmallNumber(WmiValue(properties,"Store"),out uint store)||store!=1||
                       !WmiSmallNumber(WmiValue(properties,"WeakHostSend"),out uint send)||send>1||
                       !WmiSmallNumber(WmiValue(properties,"WeakHostReceive"),out uint receive)||receive>1)
                    {
                        // Retain a known index with unknown flags so a duplicate valid
                        // row cannot mask an incomplete or ambiguous active-store fact.
                        result.Add(new(index,false,false,Known:false));continue;
                    }
                    result.Add(new(index,send==1,receive==1));
                }
                finally{Release(properties);Release(row);}
            }
            return result;
        }
        catch(Exception e) when(e is not OutOfMemoryException){return [];}
        finally{Release(rows);Release(services);Release(locator);}
    }
    static bool WmiSmallNumber(object? value,out uint number)
    {
        number=value switch{byte b=>b,ushort s=>s,short s when s>=0=>(uint)s,uint i=>i,int i when i>=0=>(uint)i,_=>uint.MaxValue};
        return number!=uint.MaxValue;
    }
    // https://learn.microsoft.com/windows/win32/wmisdk/swbemobject-properties-
    // https://learn.microsoft.com/windows/win32/wmisdk/swbemproperty-value
    static object? WmiValue(object properties,string name)
    {
        object? property=null;
        try
        {
            property=((dynamic)properties).Item(name);
            return property==null?null:((dynamic)property).Value;
        }
        finally{Release(property);}
    }
    static bool WmiPositiveUInt(object? value,out uint number)
    {
        number=value switch{uint u=>u,int i when i>0=>(uint)i,_=>0};
        return number>0;
    }
    static void Release(object? obj)
    {
        if(obj!=null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
    }

    // GetIpForwardTable reports current IPv4 routes. Each DWORD in the MIB row has
    // native alignment; addresses are network byte order. No route changes are made.
    // https://learn.microsoft.com/windows/win32/api/iphlpapi/nf-iphlpapi-getipforwardtable
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    static extern uint GetIpForwardTable(IntPtr table,ref uint size,[MarshalAs(UnmanagedType.Bool)] bool sorted);
    [StructLayout(LayoutKind.Sequential)]
    struct RouteRow
    {
        public uint Destination,Mask,Policy,NextHop,Index,Type,Protocol,Age,NextHopAs,Metric1,Metric2,Metric3,Metric4,Metric5;
    }
    static List<ConnectNicPolicy.RouteFact> ReadRoutes()
    {
        uint size=0;
        if(GetIpForwardTable(IntPtr.Zero,ref size,false)!=122||size<4||size>4+4096*56)throw new InvalidDataException();
        IntPtr buffer=Marshal.AllocHGlobal(checked((int)size));
        try
        {
            uint capacity=size;
            if(GetIpForwardTable(buffer,ref size,false)!=0||size>capacity)throw new InvalidDataException();
            int count=Marshal.ReadInt32(buffer),stride=Marshal.SizeOf<RouteRow>();
            if(stride!=56||count is <1 or >4096||4L+(long)count*stride>size)throw new InvalidDataException();
            var routes=new List<ConnectNicPolicy.RouteFact>(count);
            for(int i=0;i<count;i++)
            {
                var row=Marshal.PtrToStructure<RouteRow>(IntPtr.Add(buffer,4+i*stride));
                routes.Add(new(row.Index,NativeIp(row.Destination),NativeIp(row.Mask),NativeIp(row.NextHop),row.Type,row.Metric1));
            }
            return routes;
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    static IPAddress NativeIp(uint native)=>new(BitConverter.GetBytes(native));

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void RouteChanged(IntPtr context,IntPtr row,int kind);
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    static extern uint NotifyRouteChange2(ushort family,RouteChanged callback,IntPtr context,
        [MarshalAs(UnmanagedType.U1)]bool initialNotification,out IntPtr handle);
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    static extern uint CancelMibChangeNotify2(IntPtr handle);

    sealed class WindowsWatch:IDisposable
    {
        readonly Action stop;
        readonly RouteChanged routeChanged;
        IntPtr routeHandle;
        object? nlmManager;
        IConnectionPoint? nlmPoint;
        ConnectNlmSink? nlmSink;
        int cookie;
        int disposed;

        internal WindowsWatch(Action stop)
        {
            this.stop=stop;
            routeChanged=(_,_,_)=>Changed();
            NetworkChange.NetworkAddressChanged+=AddressChanged;
            try
            {
                NetworkChange.NetworkAvailabilityChanged+=AvailabilityChanged;
                // Route notifications are in addition to fresh per-send facts.
                if(NotifyRouteChange2(2,routeChanged,IntPtr.Zero,false,out routeHandle)!=0||routeHandle==IntPtr.Zero)
                    throw new InvalidDataException("route monitor unavailable");
                // Events catch category or network identity changes even when IP/route stay equal.
                nlmManager=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true)!);
                if(nlmManager is not IConnectionPointContainer container)throw new InvalidDataException("NLM monitor unavailable");
                Guid eventsId=typeof(IConnectNlmEvents).GUID;
                container.FindConnectionPoint(ref eventsId,out nlmPoint);
                if(nlmPoint==null)throw new InvalidDataException("NLM events unavailable");
                nlmSink=new ConnectNlmSink(Changed);
                nlmPoint.Advise(nlmSink,out cookie);
                if(cookie==0)throw new InvalidDataException("NLM subscription failed");
            }
            catch{Dispose();throw;}
        }
        void AddressChanged(object? sender,EventArgs args)=>Changed();
        void AvailabilityChanged(object? sender,NetworkAvailabilityEventArgs args)=>Changed();
        void Changed()
        {
            if(Volatile.Read(ref disposed)!=0)return;
            try{stop();}catch(Exception e) when(e is not OutOfMemoryException){ }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            NetworkChange.NetworkAddressChanged-=AddressChanged;
            NetworkChange.NetworkAvailabilityChanged-=AvailabilityChanged;
            IntPtr handle=Interlocked.Exchange(ref routeHandle,IntPtr.Zero);
            try
            {
                if(handle!=IntPtr.Zero)CancelMibChangeNotify2(handle);
            }
            finally
            {
                try{if(cookie!=0)nlmPoint?.Unadvise(cookie);}
                finally{Release(nlmPoint);Release(nlmManager);GC.KeepAlive(nlmSink);GC.KeepAlive(routeChanged);}
            }
        }
    }
}
