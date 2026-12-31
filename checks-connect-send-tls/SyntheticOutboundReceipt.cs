#if CONNECT_SEND_PRIVATE_CANDIDATE
using System.Security.Cryptography.X509Certificates;
using WinNotch.Connect.Helper;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using Queue=WinNotch.Integration.Connect.DeferredSendCoordinator;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;

// Test-only observation seam, NOT a native NLM/peer discovery implementation.
// The expected pin comes from the independently generated synthetic receiver
// certificate, never from its announcement. A future actual owner must read
// the exact NLM NetworkId and corroborate the phone's certificate out of band.
internal sealed class SyntheticOutboundReceipt
{
    internal sealed record Observed(string NetworkId,IReadOnlyList<LocalSendDiscovery.NicSnapshot> Facts,string PeerDerPin);
    readonly ProtectedCandidateStage stage;
    readonly ProtectedCandidateStage.Receipt approvedStage;
    readonly Send.PeerScope peer;
    readonly Q.VerifiedScope scope;
    internal Q.VerifiedScope Scope=>scope;
    internal Send.PeerScope Peer=>peer;
    internal M.Manifest Manifest=>approvedStage.Manifest;
    internal SyntheticOutboundReceipt(ProtectedCandidateStage stage,ProtectedCandidateStage.Receipt exact,Send.PeerScope peer,
        Observed observed,X509Certificate2 independentlyKnownReceiver)
    {
        if(!ReferenceEquals(stage.ExactReceipt,exact)||!Guid.TryParseExact(observed.NetworkId,"D",out var network)||network==Guid.Empty||
           !string.Equals(PinnedLoopbackSendClient.Pin(independentlyKnownReceiver),peer.RemoteFingerprint,StringComparison.Ordinal)||
           !string.Equals(peer.RemoteFingerprint,observed.PeerDerPin,StringComparison.Ordinal))
            throw new InvalidDataException("synthetic trusted peer/stage receipt refusal");
        _=SendEndpointPlan.Private(peer,observed.Facts);
        _=stage.Fresh(exact);
        this.stage=stage;approvedStage=exact;this.peer=peer;
        scope=new(observed.NetworkId,peer.InterfaceId,peer.LocalAddress,peer.PrefixLength,peer.RemoteAddress,peer.RemotePort,peer.RemoteFingerprint);
    }
    internal Queue.Fresh? Fresh(ProtectedCandidateStage.Receipt exact,Observed actual)
    {
        if(!ReferenceEquals(exact,approvedStage)||actual.NetworkId!=scope.NetworkId||actual.PeerDerPin!=scope.PhoneDerSha256)return null;
        try
        {
            _=SendEndpointPlan.Private(peer,actual.Facts);
            return new(scope,peer,stage.Fresh(exact));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){return null;}
    }
    internal bool Revalidate(Queue coordinator,Queue.Attempt exact,ProtectedCandidateStage.Receipt displayed,Observed actual)
    {
        var fresh=Fresh(displayed,actual);
        if(fresh==null){coordinator.EndAttempt(exact);return false;}
        return coordinator.RevalidateActive(exact,fresh);
    }
}
#endif
