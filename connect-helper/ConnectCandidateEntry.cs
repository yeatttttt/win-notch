using System.Security.Cryptography;
using System.Threading.Channels;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;

namespace WinNotch.Connect.Helper;

// Compile-gated local candidate. Production default has no invocation route; synthetic parent
// root/pointer and export subtree must have been explicitly provisioned by the verified parent.
internal static class ConnectCandidateEntry
{
    sealed class Broker(Stream pipe,CancellationToken parent)
    {
        readonly SemaphoreSlim writer=new(1);
        readonly object gate=new();
        Pending? pending;
        CancellationTokenSource? activeSave;
        Action? stopNetwork;
        bool stopRequested;
        internal void AttachStop(Action stop){lock(gate){stopNetwork=stop;if(stopRequested)stop();}}
        internal void SignalStop(){lock(gate){stopRequested=true;activeSave?.Cancel();stopNetwork?.Invoke();}}
        sealed record Pending(string Id,Proto.LocalOffer Offer,TaskCompletionSource<Proto.LocalDecision?> Decision);
        internal string? PendingId{get{lock(gate)return pending?.Id;}}
        internal async Task Send(ConnectFrame frame,CancellationToken cancel=default)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(parent,cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await writer.WaitAsync(timeout.Token);
            try{await ConnectControlWire.WriteAsync(pipe,frame,timeout.Token);}
            finally{writer.Release();}
        }
        internal async Task<Proto.LocalDecision?> Consent(Proto.LocalOffer offer,CancellationToken cancel)
        {
            var p=new Pending(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),offer,new(TaskCreationOptions.RunContinuationsAsynchronously));
            lock(gate){if(pending!=null)throw new InvalidOperationException("local prompt already active");pending=p;}
            try
            {
                await Send(new("offer",OfferId:p.Id,Alias:offer.Offer.Alias,Peer:offer.ActualPeer.ToString(),Fingerprint:offer.CertificateSha256,
                    Files:offer.Offer.Files.Select(x=>new ConnectWireFile(x.Id,x.Name,x.Size,x.Sha256)).ToArray()),cancel);
                return await p.Decision.Task.WaitAsync(cancel);
            }
            finally{lock(gate){if(ReferenceEquals(pending,p))pending=null;}}
        }
        internal bool Decide(ConnectFrame frame)
        {
            lock(gate)
            {
                if(pending is not{ } p||frame.OfferId!=p.Id||frame.Selected==null||frame.Selected.Length>WinNotch.Integration.PhoneReceiveStage.MaximumFiles||
                    frame.Selected.Distinct(StringComparer.Ordinal).Count()!=frame.Selected.Length||
                    frame.Selected.Any(id=>!p.Offer.Offer.Files.Any(f=>f.Id==id)))return false;
                return p.Decision.TrySetResult(frame.Selected.Length==0?null:new(p.Offer.Offer,frame.Selected));
            }
        }
        internal CancellationTokenSource BeginSave()
        {
            lock(gate){if(activeSave!=null)throw new InvalidOperationException("save busy");return activeSave=CancellationTokenSource.CreateLinkedTokenSource(parent);}
        }
        internal void EndSave(CancellationTokenSource token)
        {lock(gate){if(ReferenceEquals(activeSave,token))activeSave=null;}token.Dispose();}
        internal void CancelSave()
        {lock(gate){activeSave?.Cancel();}}
    }

    internal static async Task<int> Run(string pipeName,int parentPid)
    {
        using var pipe=await ParentOwnedPipe.ConnectChildAsync(pipeName,parentPid);
        if(pipe==null)return 4;
        using var parentLifetime=new CancellationTokenSource();
        ConnectFrame start;
        using(var opening=new CancellationTokenSource(ParentOwnedPipe.HandshakeTimeout))
            start=await ConnectControlWire.ReadAsync(pipe,opening.Token)??throw new InvalidDataException("no start frame");
        if(start.Kind!="start"||start.Root==null||start.Mode is not("loopback" or "private")||start.LeaseMs<500||start.LeaseMs>120_000)
            throw new InvalidDataException("invalid local receive lease");
        var paths=OwnedReceiveWorkspace.ValidateSyntheticCandidateRootLocally(start.Root);
        var broker=new Broker(pipe,parentLifetime.Token);
        var commands=Channel.CreateBounded<ConnectFrame>(new BoundedChannelOptions(8){SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
        var reader=ReadCommands(pipe,broker,commands,parentLifetime);
        bool hostStarted=false;
        try
        {
            var workspace=OwnedReceiveWorkspace.OpenExplicitlyEnabled(paths.Root,true)!;
            LoopbackReceiveHost host;
            DateTimeOffset expires=DateTimeOffset.UtcNow.AddMilliseconds(start.LeaseMs);
            Action changed=()=>commands.Writer.TryWrite(new("refresh"));
            if(start.Mode=="loopback")
                host=await LoopbackReceiveHost.StartExplicitAsync(workspace,broker.Consent,null,TimeSpan.FromMilliseconds(start.LeaseMs),
                    parentLifetime.Token,preserveAccepted:true,stateChanged:changed);
            else
            {
#if CONNECT_LAN_CANDIDATE
                LocalSendDiscovery.Binding selected;
                var facts=new WindowsConnectNicFacts();
                try
                {
                    if(start.InterfaceId==null||!System.Net.IPAddress.TryParse(start.Address,out var selectedIp))
                        throw new InvalidDataException("explicit selected NIC required");
                    selected=LocalSendDiscovery.SelectPrivate(await Task.Run(facts.Read).WaitAsync(TimeSpan.FromSeconds(2),parentLifetime.Token),start.InterfaceId,selectedIp);
                }
                catch{workspace.Dispose();throw;}
                host=await LoopbackReceiveHost.StartPrivateExplicitAsync(workspace,broker.Consent,null,TimeSpan.FromMilliseconds(start.LeaseMs),
                    parentLifetime.Token,selected,facts,changed);
#else
                workspace.Dispose();throw new InvalidDataException("LAN candidate not compiled");
#endif
            }
            hostStarted=true;
            await using(host)
            {
                broker.AttachStop(host.RequestNetworkStop);
                var networkDeadline=host.StopNetworkOnExpiryAsync();
                using var expirySave=host.Lifetime.Register(broker.CancelSave);
                bool stopped=false;
                DateTimeOffset? localDeadline=null;
                async Task State(string kind="state",string? requestId=null,string? error=null)
                {
                    var ready=host.ReadyLocally().Select(x=>new ConnectWireFile(x.File.Id,x.File.Name,x.File.Size,x.Sha256)).ToArray();
                    await broker.Send(new(kind,RequestId:requestId,Root:host.Root,Endpoint:stopped?null:host.Address.AbsoluteUri,
                        Fingerprint:stopped?null:host.Fingerprint,LeaseExpiresAt:stopped?null:expires,Files:ready,OfferId:stopped?null:broker.PendingId,
                        State:stopped?(ready.Length==0?"Off":"StoppedWithFiles"):"Receiving",Error:error));
                }
                await State("ready");
                async Task Stop()
                {
                    if(stopped)return;
                    stopped=true;localDeadline=DateTimeOffset.UtcNow.AddMinutes(10);
                    broker.CancelSave();
                    await host.StopNetworkAsync();
                    await networkDeadline;
                }

                while(!parentLifetime.IsCancellationRequested)
                {
                    if(!stopped&&host.Lifetime.IsCancellationRequested)
                    {
                        await Stop();await State();
                        if(host.ReadyLocally().Count==0)return 0;
                    }
                    if(stopped&&localDeadline<=DateTimeOffset.UtcNow)return 0; // preserve nonempty stage on local timeout
                    using var tick=CancellationTokenSource.CreateLinkedTokenSource(parentLifetime.Token);
                    if(!stopped)
                    {
                        using var wake=CancellationTokenSource.CreateLinkedTokenSource(tick.Token,host.Lifetime);
                        try{if(!await commands.Reader.WaitToReadAsync(wake.Token))break;}
                        catch(OperationCanceledException){continue;}
                    }
                    else
                    {
                        tick.CancelAfter(TimeSpan.FromSeconds(1));
                        try{if(!await commands.Reader.WaitToReadAsync(tick.Token))break;}
                        catch(OperationCanceledException){continue;}
                    }
                    while(commands.Reader.TryRead(out var frame))
                    {
                        if(parentLifetime.IsCancellationRequested)break;
                        if(!stopped&&host.Lifetime.IsCancellationRequested)await Stop();
                        if(frame.Kind=="refresh"){await State();continue;}
                        if(frame.RequestId==null||frame.RequestId.Length>64)throw new InvalidDataException("invalid command identity");
                        string? error=null;
                        switch(frame.Kind)
                        {
                            case "decision":
                                if(stopped||!broker.Decide(frame))error="stale-offer";
                                break;
                            case "save":
                                if(frame.FileId==null||frame.SavePath==null){error="save-refused";break;}
                                var save=broker.BeginSave();
                                try
                                {
                                    var result=await host.SaveLocally(frame.FileId,frame.SavePath,paths.ExportRoot,save.Token);
                                    if(result==LocalFileExport.Outcome.SavedSourceRetained)error="saved-source-retained";
                                }
                                catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException or WinNotch.Integration.PhoneReceiveStage.Refusal)
                                {error="save-refused";}
                                finally{broker.EndSave(save);}
                                break;
                            case "discard":
                                try{if(host.ReadyLocally().Count>0)host.DiscardLocally();}
                                catch(WinNotch.Integration.PhoneReceiveStage.Refusal){error="discard-refused";}
                                break;
                            case "stop":
                                await Stop();
                                break;
                            default:throw new InvalidDataException("unsupported local command");
                        }
                        if(!stopped&&host.Lifetime.IsCancellationRequested)await Stop();
                        await State("result",frame.RequestId,error);
                        if(stopped&&host.ReadyLocally().Count==0)return 0;
                    }
                }
                return 0;
            }
        }
        catch(Exception e) when(!hostStarted&&start.Mode=="private"&&LoopbackReceiveHost.IsAddressInUse(e))
        {
            // Fixed port conflict is a typed startup refusal, not permission to change
            // host configuration or choose a different port.
            try{await broker.Send(new("startup-error",Error:"port-in-use"));}
            catch(Exception sendError) when(sendError is IOException or OperationCanceledException or InvalidDataException){}
            return 7;
        }
        finally
        {
            parentLifetime.Cancel();
            try{await reader.WaitAsync(TimeSpan.FromSeconds(5));}
            catch(OperationCanceledException){}
        }
    }

    static async Task ReadCommands(Stream pipe,Broker broker,Channel<ConnectFrame> commands,CancellationTokenSource lifetime)
    {
        try
        {
            while(!lifetime.IsCancellationRequested)
            {
                var frame=await ConnectControlWire.ReadAsync(pipe,lifetime.Token);
                if(frame==null)return;
                if(frame.Kind=="stop")broker.SignalStop();
                else if(frame.Kind=="discard")broker.CancelSave();
                if(!commands.Writer.TryWrite(frame))throw new InvalidDataException("control backlog");
            }
        }
        catch(Exception e) when(e is IOException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException){}
        finally{lifetime.Cancel();commands.Writer.TryComplete();}
    }
}
