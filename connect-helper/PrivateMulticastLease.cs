using System.Net;
using System.Net.Sockets;

namespace WinNotch.Connect.Helper;

internal interface IPrivateMulticastSender
{
    ValueTask SendAsync(LocalSendDiscovery.MulticastPlan plan,CancellationToken cancel);
}

// A lease belongs to one explicit, already validated binding and the actual host's
// endpoint/certificate. It is never renewed automatically, and it has no receive socket.
// Any observable address/route/network availability change revokes the whole lease
// (including the host via the callback); category and route facts are also refreshed
// each second, immediately before sending. Failures never cause fallback or retry.
internal sealed class PrivateMulticastLease:IDisposable,IAsyncDisposable
{
    internal static readonly TimeSpan MaximumLifetime=TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan CheckInterval=TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan SendInterval=TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan FactTimeout=TimeSpan.FromSeconds(2);
    readonly LocalSendDiscovery.Binding binding;
    readonly LocalSendDiscovery discovery;
    readonly IConnectNicFacts facts;
    readonly IPrivateMulticastSender sender;
    readonly TimeProvider clock;
    readonly Action stoppedCallback;
    readonly bool existingWatch;
    readonly CancellationTokenSource stop=new();
    readonly CancellationTokenSource expiry;
    readonly CancellationTokenRegistration externalRegistration,expiryRegistration;
    readonly long started;
    int stopped;
    internal Task Completion{get;}
    internal bool IsStopped=>Volatile.Read(ref stopped)!=0;

    private PrivateMulticastLease(LocalSendDiscovery.Binding binding,LocalSendDiscovery discovery,IConnectNicFacts facts,
        IPrivateMulticastSender sender,CancellationToken cancel,Action stopped,TimeProvider clock,bool existingWatch=false)
    {
        this.binding=binding;this.discovery=discovery;this.facts=facts;this.sender=sender;
        this.clock=clock;stoppedCallback=stopped;started=clock.GetTimestamp();this.existingWatch=existingWatch;
        expiry=new CancellationTokenSource(MaximumLifetime,clock);
        externalRegistration=cancel.Register(static state=>((PrivateMulticastLease)state!).SignalStop(),this);
        expiryRegistration=expiry.Token.Register(static state=>((PrivateMulticastLease)state!).SignalStop(),this);
        Completion=Task.Run(RunAsync);
    }

    internal static PrivateMulticastLease Start(LocalSendDiscovery.Binding binding,LocalSendDiscovery discovery,
        IConnectNicFacts facts,IPrivateMulticastSender sender,CancellationToken cancel,Action stopped,TimeProvider? clock=null)
    {
        ArgumentNullException.ThrowIfNull(binding);ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(facts);ArgumentNullException.ThrowIfNull(sender);ArgumentNullException.ThrowIfNull(stopped);
        if(!Guid.TryParseExact(binding.InterfaceId,"D",out Guid guid)||guid==Guid.Empty)
            throw new InvalidDataException("explicit interface GUID required");
#if CONNECT_LAN_CANDIDATE
        if(sender is WindowsPrivateMulticastSender&&facts is not WindowsConnectNicFacts)
            throw new InvalidDataException("real sender requires authoritative Windows facts");
#endif
        // Reject accidental mismatch with an independently created discovery instance.
        if(!ValidPlan(binding,discovery.Announcement()))throw new InvalidDataException("announcement binding mismatch");
        return new(binding,discovery,facts,sender,cancel,stopped,clock??TimeProvider.System);
    }

#if CONNECT_LAN_CANDIDATE
    // Host already installed an authoritative Windows watcher before binding. Its lifetime
    // cancellation owns stop and disposal; keep the exact Windows fact provider for fresh polls.
    internal static PrivateMulticastLease StartWithExistingWindowsWatch(LocalSendDiscovery.Binding binding,LocalSendDiscovery discovery,
        WindowsConnectNicFacts facts,IDisposable installedWatch,CancellationToken cancel,Action stopped)
    {
        ArgumentNullException.ThrowIfNull(installedWatch);
        ArgumentNullException.ThrowIfNull(facts);
        if(!Guid.TryParseExact(binding.InterfaceId,"D",out Guid guid)||guid==Guid.Empty||!ValidPlan(binding,discovery.Announcement()))
            throw new InvalidDataException("announcement binding mismatch");
        return new(binding,discovery,facts,new WindowsPrivateMulticastSender(),cancel,stopped,TimeProvider.System,existingWatch:true);
    }
#endif

    internal static bool ValidPlan(LocalSendDiscovery.Binding binding,LocalSendDiscovery.MulticastPlan plan)
        =>plan.InterfaceId==binding.InterfaceId&&plan.LocalAddress.Equals(binding.Address)&&
          plan.Destination.Address.Equals(LocalSendDiscovery.MulticastAddress)&&
          plan.Destination.Port==LocalSendDiscovery.MulticastPort&&plan.Ttl==LocalSendDiscovery.MulticastTtl&&
          plan.Payload is{Length:>0 and <=1024};

    internal static bool ValidFresh(LocalSendDiscovery.Binding binding,IReadOnlyList<LocalSendDiscovery.NicSnapshot> fresh)
    {
        // The authoritative provider now proves the exact selected subnet/multicast
        // routes and strong-host mode with multiple interfaces. A second isolated
        // interface is not a reason to revoke a valid selection. SelectPrivate still
        // rejects duplicate/overlapping addresses or an explicit route refusal.
        if(fresh==null||fresh.Count is <1 or >64||fresh.Any(n=>n==null))return false;
        try
        {
            var current=LocalSendDiscovery.SelectPrivate(fresh,binding.InterfaceId,binding.Address);
            return current.PrefixLength==binding.PrefixLength;
        }
        catch(InvalidDataException){return false;}
    }

    async Task RunAsync()
    {
        IDisposable? watch=null;
        try
        {
            if(stop.IsCancellationRequested)return;
            // Windows must be observed before any send. Pure test sources can inject a
            // fake watch, and cannot accidentally run the Windows observer.
            if(!existingWatch&&facts is IConnectNetworkChangeSource changes)watch=changes.Watch(SignalStop);


            long lastSend=started;
            bool first=true;
            while(!stop.IsCancellationRequested&&clock.GetElapsedTime(started)<MaximumLifetime)
            {
                // Bound the caller's wait for COM/WMI. An unresponsive OS read is terminal.
                // The abandoned (read-only) worker cannot issue sends or renew this lease.
                var read=Task.Run(facts.Read);
                var fresh=await read.WaitAsync(FactTimeout,clock,stop.Token).ConfigureAwait(false);
                if(!ValidFresh(binding,fresh))break;
                stop.Token.ThrowIfCancellationRequested();
                long now=clock.GetTimestamp();
                if(clock.GetElapsedTime(started,now)>=MaximumLifetime)break;
                if(first||clock.GetElapsedTime(lastSend,now)>=SendInterval)
                {
                    var plan=discovery.Announcement();
                    if(!ValidPlan(binding,plan))break;
                    stop.Token.ThrowIfCancellationRequested();
                    // A fixed two-second maximum also applies to the actual transport wait.
                    // Production transport respects cancellation and disposes its own socket.
                    using var sendTimeout=new CancellationTokenSource(FactTimeout,clock);
                    using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,sendTimeout.Token);
                    try
                    {
                        await sender.SendAsync(plan,linked.Token).AsTask().WaitAsync(FactTimeout,clock,stop.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        // If WaitAsync wins the timer race, still cancel the in-flight socket
                        // before disposing the linked registration. No abandoned datagram work.
                        linked.Cancel();
                    }
                    first=false;lastSend=clock.GetTimestamp();
                }
                await Task.Delay(CheckInterval,clock,stop.Token).ConfigureAwait(false);
            }
        }
        catch(Exception e) when(e is not OutOfMemoryException){ }
        finally
        {
            SignalStop();
            try{watch?.Dispose();}catch(Exception e) when(e is not OutOfMemoryException){ }
            externalRegistration.Dispose();expiryRegistration.Dispose();expiry.Dispose();stop.Dispose();
        }
    }

    void SignalStop()
    {
        if(Interlocked.Exchange(ref stopped,1)!=0)return;
        try{stop.Cancel();}catch(Exception e) when(e is not OutOfMemoryException){ }
        try{stoppedCallback();}catch(Exception e) when(e is not OutOfMemoryException){ }
    }

    public void Dispose()=>SignalStop();
    public async ValueTask DisposeAsync()
    {
        SignalStop();
        await Completion.ConfigureAwait(false);
    }
}

#if CONNECT_LAN_CANDIDATE
// Only candidate builds contain a real multicast transport. It creates a fresh IPv4
// UDP socket per datagram, sets its explicit source address AND multicast interface,
// disables local echo, and sends only the protocol multicast group with TTL 1.
// https://learn.microsoft.com/windows/win32/winsock/ipproto-ip-socket-options
internal sealed class WindowsPrivateMulticastSender:IPrivateMulticastSender
{
    public async ValueTask SendAsync(LocalSendDiscovery.MulticastPlan plan,CancellationToken cancel)
    {
        if(!Guid.TryParseExact(plan.InterfaceId,"D",out Guid guid)||guid==Guid.Empty||
           plan.LocalAddress.AddressFamily!=AddressFamily.InterNetwork||
           !plan.Destination.Address.Equals(LocalSendDiscovery.MulticastAddress)||
           plan.Destination.Port!=LocalSendDiscovery.MulticastPort||plan.Ttl!=1||
           plan.Payload is not{Length:>0 and <=1024})
            throw new InvalidDataException("multicast plan denied");
        byte[] address=plan.LocalAddress.GetAddressBytes();
        if(!(address[0]==10||address[0]==172&&address[1] is >=16 and <=31||
             address[0]==192&&address[1]==168))throw new InvalidDataException("private IPv4 address required");
        cancel.ThrowIfCancellationRequested();
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
        socket.Bind(new IPEndPoint(plan.LocalAddress,0));
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,address);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,1);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastLoopback,false);
        cancel.ThrowIfCancellationRequested();
        int sent=await socket.SendToAsync(plan.Payload.AsMemory(),SocketFlags.None,plan.Destination,cancel).ConfigureAwait(false);
        if(sent!=plan.Payload.Length)throw new IOException("incomplete multicast datagram");
    }
}
#endif