#if !CONNECT_SEND_LOOPBACK_PROOF
#error Isolated candidate authority proof only; no product entry point.
#endif
using WinNotch.Connect.Helper;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;

// A single-use owner of the verified Windows fact provider + change subscription.
// No network operations. A future candidate must acquire a fresh plan at every
// request/handshake and link Token before any I/O. Failed/slow native operations
// permanently revoke this owner; never submit another native call after a timeout.
internal sealed class PrivateSendRouteAuthority
{
    readonly Send.PeerScope peer;
    readonly IConnectNicFacts facts;
    readonly IConnectNetworkChangeSource changes;
    readonly TimeSpan factTimeout;
    readonly string? expectedNetworkId;
    readonly CancellationTokenSource stop;
    readonly CancellationToken token;
    readonly CancellationTokenSource deadline;
    readonly CancellationTokenRegistration deadlineRegistration,externalRegistration;
    readonly object sync=new(),cancelSync=new();
    Task? cancellationWork;
    Task? work;
    IDisposable? watcher;
    Task? cleanup;
    bool started,ready,checking;
    internal CancellationToken Token=>token;
#if CONNECT_SEND_PRIVATE_CANDIDATE
    internal bool OwnsNativeScope(Send.PeerScope exact,string networkId)=>peer==exact&&expectedNetworkId==networkId&&facts is WindowsConnectNicFacts&&ReferenceEquals(facts,changes);
#endif
    private PrivateSendRouteAuthority(Send.PeerScope peer,IConnectNicFacts facts,IConnectNetworkChangeSource changes,
        TimeSpan lifetime,CancellationToken cancel,TimeSpan factTimeout,string? expectedNetworkId=null)
    {
        if(lifetime<=TimeSpan.Zero||lifetime>Send.MaximumLifetime||factTimeout<=TimeSpan.Zero||factTimeout>TimeSpan.FromSeconds(2))
            throw new InvalidDataException("outbound authority bounds");
        this.peer=peer;this.facts=facts;this.changes=changes;this.factTimeout=factTimeout;this.expectedNetworkId=expectedNetworkId;
        stop=new CancellationTokenSource();token=stop.Token;
        externalRegistration=cancel.Register(Revoke);
        deadline=new CancellationTokenSource(lifetime);deadlineRegistration=deadline.Token.Register(Revoke);
    }

    // Only the exact native implementation for the future candidate; no caller-
    // supplied facts under this factory. The proof executable never calls this.
#if CONNECT_SEND_PRIVATE_CANDIDATE
    internal static PrivateSendRouteAuthority Native(Send.PeerScope peer,string networkId,TimeSpan lifetime,CancellationToken cancel)
    {
        if(!Guid.TryParseExact(networkId,"D",out var id)||id==Guid.Empty||id.ToString("D")!=networkId)throw new InvalidDataException("exact NLM identity required");
        var native=new WindowsConnectNicFacts();
        return new(peer,native,native,lifetime,cancel,TimeSpan.FromSeconds(2),networkId);
    }
#endif
    internal static PrivateSendRouteAuthority Synthetic(Send.PeerScope peer,IConnectNicFacts facts,IConnectNetworkChangeSource changes,
        TimeSpan lifetime,CancellationToken cancel,TimeSpan timeout)=>new(peer,facts,changes,lifetime,cancel,timeout);

    SendEndpointPlan FreshPlan(Send.PeerScope current)
    {
#if CONNECT_SEND_PRIVATE_CANDIDATE
        if(facts is WindowsConnectNicFacts native)
        {
            if(expectedNetworkId==null||!System.Net.IPAddress.TryParse(current.LocalAddress,out var address))
                throw new InvalidDataException("exact NLM scope unavailable");
            var selected=native.ReadSelectedNetwork(current.InterfaceId,address,current.PrefixLength);
            if(selected==null||selected.NetworkId!=expectedNetworkId)
                throw new InvalidDataException("selected NLM identity changed");
            return SendEndpointPlan.Private(current,selected.Facts);
        }
#endif
        // Synthetic only in this proof executable; real Native branch above
        // can never downgrade to caller facts in a candidate build.
        if(expectedNetworkId!=null)throw new InvalidDataException("native NLM authority unavailable");
        return SendEndpointPlan.Private(current,facts.Read());
    }
    void Revoke()
    {
        // OS event callback must never block on a transport callback or native cleanup.
        lock(cancelSync)
            cancellationWork??=stop.CancelAsync();
    }
    async Task<SendEndpointPlan?> Bounded(Task<SendEndpointPlan> task)
    {
        try
        {
            var plan=await task.WaitAsync(factTimeout,token).ConfigureAwait(false);
            if(token.IsCancellationRequested){Revoke();return null;}
            return plan;
        }
        catch(Exception e) when(e is not OutOfMemoryException){Revoke();return null;}
    }
    internal async Task<bool> StartAsync()
    {
        Task<SendEndpointPlan> start;
        lock(sync)
        {
            if(started||cleanup!=null||token.IsCancellationRequested)return false;
            started=true;
            // Watch before first read; a synchronous notification also revokes
            // this startup. No native calls from dispatcher or change callback.
            start=Task.Run(()=>{
                token.ThrowIfCancellationRequested();
                watcher=changes.Watch(Revoke);
                if(watcher==null)throw new InvalidDataException("watch unavailable");
                token.ThrowIfCancellationRequested();
                return FreshPlan(peer);
            });work=start;
        }
        var result=await Bounded(start).ConfigureAwait(false);
        lock(sync)
        {
            ready=result!=null&&!token.IsCancellationRequested&&cleanup==null;
            return ready;
        }
    }
    internal Task<SendEndpointPlan?> BeforeRequestAsync(Send.PeerScope current)
    {
        lock(sync)
        {
            if(!ready||cleanup!=null||token.IsCancellationRequested)return Task.FromResult<SendEndpointPlan?>(null);
            if(current!=peer||checking||work?.IsCompleted!=true){Revoke();return Task.FromResult<SendEndpointPlan?>(null);}
            checking=true;
            var read=Task.Run(()=>{
                token.ThrowIfCancellationRequested();
                return FreshPlan(current);
            });work=read;
            return FinishRead(read);
        }
    }
    async Task<SendEndpointPlan?> FinishRead(Task<SendEndpointPlan> read)
    {
        var plan=await Bounded(read).ConfigureAwait(false);
        lock(sync){checking=false;return token.IsCancellationRequested||cleanup!=null?null:plan;}
    }
    // A caller receives terminal cleanup only when the exact monitor is actually
    // disposed. On a stuck COM call, return false with permanent revocation; one
    // deferred cleanup task awaits that call, and no new native worker is created.
    internal async Task<bool> StopAsync()
    {
        Task finish;
        lock(sync)
        {
            Revoke();ready=false;
            if(cleanup==null)
            {
                var inFlight=work;
                cleanup=Task.Run(async ()=>{
                    if(inFlight!=null)try{await inFlight.ConfigureAwait(false);}catch(Exception e) when(e is not OutOfMemoryException){}
                    try{try{watcher?.Dispose();}finally{await cancellationWork!.ConfigureAwait(false);}}
                    finally{deadlineRegistration.Dispose();externalRegistration.Dispose();deadline.Dispose();stop.Dispose();}
                });
            }
            finish=cleanup;
        }
        try{await finish.WaitAsync(factTimeout).ConfigureAwait(false);return true;}
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }
}
