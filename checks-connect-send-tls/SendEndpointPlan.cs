#if !CONNECT_SEND_LOOPBACK_PROOF
#error Isolated outbound route proof only; no product entry point.
#endif
using System.Net;
using System.Net.Sockets;
using WinNotch.Connect.Helper;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;

// Data-only endpoint plan. No socket or OS fact acquisition here. The proof client
// can only connect to a loopback plan; a future candidate must acquire a native
// watcher before granting a private lease, poll authoritative fresh Windows facts,
// and link its token to every network operation.
internal sealed class SendEndpointPlan
{
    readonly IPAddress local,remote;
    readonly int port;
    private SendEndpointPlan(IPAddress local,IPAddress remote,int port)
    {this.local=local;this.remote=remote;this.port=port;}
    internal IPEndPoint LocalBind=>new(local,0);
    internal IPEndPoint Remote=>new(remote,port);
    internal bool IsLoopback=>local.Equals(IPAddress.Loopback)&&remote.Equals(IPAddress.Loopback);
    internal bool Dials(DnsEndPoint endpoint)=>endpoint.Host==remote.ToString()&&endpoint.Port==port;
    internal bool Matches(EndPoint? actualLocal,EndPoint? actualRemote)=>
        actualLocal is IPEndPoint l&&l.Address.Equals(local)&&l.Port>0&&
        actualRemote is IPEndPoint r&&r.Address.Equals(remote)&&r.Port==port;
    internal static SendEndpointPlan Loopback(Send.PeerScope peer)
    {
        if(peer.LocalAddress!="127.0.0.1"||peer.RemoteAddress!="127.0.0.1"||peer.PrefixLength!=32||
           peer.RemotePort is <1 or >65535)throw new InvalidDataException("loopback proof only");
        return new(IPAddress.Loopback,IPAddress.Loopback,peer.RemotePort);
    }
    internal static SendEndpointPlan Private(Send.PeerScope peer,IReadOnlyList<LocalSendDiscovery.NicSnapshot> fresh)
    {
        if(!Guid.TryParseExact(peer.InterfaceId,"D",out var id)||id==Guid.Empty||
           peer.RemotePort!=LocalSendDiscovery.DefaultTcpPort||peer.SenderPort!=LocalSendDiscovery.DefaultTcpPort||
           !IPAddress.TryParse(peer.LocalAddress,out var local)||local.ToString()!=peer.LocalAddress||
           !IPAddress.TryParse(peer.RemoteAddress,out var remote)||remote.ToString()!=peer.RemoteAddress)
            throw new InvalidDataException("exact private endpoint required");
        var selected=LocalSendDiscovery.SelectPrivate(fresh,peer.InterfaceId,local);
        if(selected.PrefixLength!=peer.PrefixLength||!selected.Accepts(remote))
            throw new InvalidDataException("peer outside selected private route");
        return new(selected.Address,remote,peer.RemotePort);
    }
}

// One explicit peer scope and one monotonic expiry; no renew/reselect. Native
// watcher cancellation must eventually own the outer lease before real LAN use.
// A failed fresh fact check permanently revokes this lease, even if facts recover.
internal sealed class PrivateSendRouteLease:IDisposable
{
    readonly Send.PeerScope peer;
    readonly CancellationTokenSource stop;
    readonly CancellationToken token;
    int disposed;
    internal PrivateSendRouteLease(Send.PeerScope selected,IReadOnlyList<LocalSendDiscovery.NicSnapshot> fresh,
        TimeSpan lifetime,CancellationToken watched,TimeProvider? clock=null)
    {
        if(lifetime<=TimeSpan.Zero||lifetime>Send.MaximumLifetime)throw new InvalidDataException("private route lease bound");
        _=SendEndpointPlan.Private(selected,fresh);
        peer=selected;stop=CancellationTokenSource.CreateLinkedTokenSource(watched);token=stop.Token;
        expiry=new CancellationTokenSource(lifetime,clock??TimeProvider.System);
        expiryRegistration=expiry.Token.Register(()=>Revoke());
    }
    readonly CancellationTokenSource expiry;
    readonly CancellationTokenRegistration expiryRegistration;
    internal CancellationToken Token=>token;
    internal SendEndpointPlan? Check(Send.PeerScope current,IReadOnlyList<LocalSendDiscovery.NicSnapshot> fresh)
    {
        if(token.IsCancellationRequested)return null;
        if(current!=peer){Revoke();return null;}
        try
        {
            var result=SendEndpointPlan.Private(current,fresh);
            return token.IsCancellationRequested?null:result;
        }
        catch(InvalidDataException){Revoke();return null;}
    }
    internal void Revoke(){try{stop.Cancel();}catch(ObjectDisposedException){}}
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        Revoke();expiryRegistration.Dispose();expiry.Dispose();stop.Dispose();
    }
}
