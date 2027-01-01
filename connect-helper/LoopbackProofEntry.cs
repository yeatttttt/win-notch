using System.Security.Cryptography;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;

namespace WinNotch.Connect.Helper;

// Only compiled into the opt-in synthetic loopback proof binary. Production default build has
// no command route to this class and never opens a workspace, key, listener, or receive lease.
internal static class LoopbackProofEntry
{
    sealed class ConsentBroker(Stream pipe)
    {
        readonly SemaphoreSlim writer=new(1);
        readonly object gate=new();
        Pending? pending;
        sealed record Pending(string Id,Proto.LocalOffer Offer,TaskCompletionSource<Proto.LocalDecision?> Decision);

        internal async Task Send(ProofFrame frame,CancellationToken cancel)
        {
            await writer.WaitAsync(cancel);
            try{await LoopbackProofWire.WriteAsync(pipe,frame,cancel);}
            finally{writer.Release();}
        }
        internal async Task<Proto.LocalDecision?> Consent(Proto.LocalOffer offer,CancellationToken cancel)
        {
            var current=new Pending(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),offer,
                new(TaskCreationOptions.RunContinuationsAsynchronously));
            lock(gate)
            {
                if(pending!=null)throw new InvalidOperationException("local prompt already pending");
                pending=current;
            }
            try
            {
                await Send(new("offer",Fingerprint:offer.CertificateSha256,OfferId:current.Id,
                    Alias:offer.Offer.Alias,Peer:offer.ActualPeer.ToString(),Files:offer.Offer.Files.Select(f=>
                        new ProofFile(f.Id,f.Name,f.Size,f.MediaType,f.Sha256)).ToArray()),cancel);
                return await current.Decision.Task.WaitAsync(cancel);
            }
            finally{lock(gate){if(ReferenceEquals(pending,current))pending=null;}}
        }
        internal bool Decide(ProofFrame frame)
        {
            lock(gate)
            {
                if(pending is not{ } current||frame.OfferId!=current.Id||frame.Selected==null||
                    frame.Selected.Length>WinNotch.Integration.PhoneReceiveStage.MaximumFiles)return false;
                if(frame.Selected.Length==0)return current.Decision.TrySetResult(null);
                if(frame.Selected.Distinct(StringComparer.Ordinal).Count()!=frame.Selected.Length||
                    frame.Selected.Any(id=>!current.Offer.Offer.Files.Any(f=>f.Id==id)))return false;
                return current.Decision.TrySetResult(new(current.Offer.Offer,frame.Selected));
            }
        }
    }

    static string SyntheticParent(string? value)
    {
        if(value==null||Path.GetDirectoryName(value)!=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)||
            !Path.GetFileName(value).StartsWith("wnc-host-proof-",StringComparison.Ordinal)||
            !Guid.TryParseExact(Path.GetFileName(value)["wnc-host-proof-".Length..],"N",out _))
            throw new InvalidDataException("not a synthetic parent fixture");
        return value;
    }

    internal static async Task<int> Run(string pipeName,int parentPid)
    {
        using var pipe=await ParentOwnedPipe.ConnectChildAsync(pipeName,parentPid);
        if(pipe==null)return 4;
        using var parentLifetime=new CancellationTokenSource();
        ProofFrame start;
        using(var handshake=new CancellationTokenSource(ParentOwnedPipe.HandshakeTimeout))
            start=await LoopbackProofWire.ReadAsync(pipe,handshake.Token)??throw new InvalidDataException("no explicit receive frame");
        if(start.Kind!="start"||start.LeaseMs<500||start.LeaseMs>120_000)throw new InvalidDataException("invalid proof receive lease");
        string parent=SyntheticParent(start.ParentPath);
        var broker=new ConsentBroker(pipe);
        var reader=ReadCommands(pipe,broker,parentLifetime); // independent EOF/stop detection even during startup/consent
        try
        {
            var workspace=start.ExistingRoot==null?OwnedReceiveWorkspace.CreateExplicitlyEnabled(parent,true)!:
                Path.GetDirectoryName(start.ExistingRoot)==parent?
                    OwnedReceiveWorkspace.OpenExplicitlyEnabled(start.ExistingRoot,true)!:throw new InvalidDataException("foreign proof root");
            await using var host=await LoopbackReceiveHost.StartExplicitAsync(workspace,broker.Consent,start.ExpectedPin,
                TimeSpan.FromMilliseconds(start.LeaseMs),parentLifetime.Token);
            await broker.Send(new("ready",Root:host.Root,Endpoint:host.Address.AbsoluteUri,Fingerprint:host.Fingerprint),host.Lifetime);
            try{await Task.Delay(Timeout.Infinite,host.Lifetime);}
            catch(OperationCanceledException){}
            return 0;
        }
        finally
        {
            parentLifetime.Cancel();
            try{await reader.WaitAsync(TimeSpan.FromSeconds(5));}
            catch(OperationCanceledException){}
        }
    }

    static async Task ReadCommands(Stream pipe,ConsentBroker broker,CancellationTokenSource parentLifetime)
    {
        try
        {
            while(!parentLifetime.IsCancellationRequested)
            {
                var frame=await LoopbackProofWire.ReadAsync(pipe,parentLifetime.Token);
                if(frame==null||frame.Kind=="stop")return;
                if(frame.Kind!="decision"||!broker.Decide(frame))throw new InvalidDataException("unknown/excess consent command");
            }
        }
        catch(Exception e) when(e is IOException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException){}
        finally{parentLifetime.Cancel();}
    }
}
