using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WinNotch.Integration.Connect;

// Pure UI contract. Default shell has no controller and exposes no Connect route.
internal enum ConnectReceiveState { Off,Starting,Receiving,Stopping,StoppedWithFiles,Error }
internal sealed record ConnectNicOption(string Id,string Address,string Label);
internal sealed record ConnectFile(string Id,string Name,long Size,string? Sha256);
internal sealed record ConnectOffer(string OfferId,string Alias,string Peer,string Fingerprint,IReadOnlyList<ConnectFile> Files);
internal sealed record ConnectSnapshot(ConnectReceiveState State,string? Error,IReadOnlyList<ConnectNicOption> Interfaces,
    ConnectOffer? Offer,IReadOnlyList<ConnectFile> Ready,DateTimeOffset? LeaseExpiresAt=null,string? ReceiveEndpoint=null,string? ReceiverFingerprint=null,string? ExportFolder=null,ConnectSetupSnapshot? Setup=null);
internal interface IConnectReceiveController
{
    ConnectSnapshot Snapshot{get;}
    event Action<ConnectSnapshot>? Changed;
    Task RefreshInterfacesAsync(CancellationToken cancel=default);
    Task StartAsync(ConnectNicOption selected,CancellationToken cancel=default);
    Task StopAsync(CancellationToken cancel=default);
    Task DecideAsync(string offerId,IReadOnlyList<string> selectedIds,CancellationToken cancel=default);
    Task SaveAsync(string fileId,string chosenPath,CancellationToken cancel=default);
    Task DiscardAsync(CancellationToken cancel=default);
}

// Dormant setup owner boundary. This DTO is not permission proof by itself;
// the future owner must verify installed package, exact private rule and
// current NIC immediately before Start. No production setup owner is wired.
internal enum ConnectAddonState { Unavailable,Missing,Installing,Verified,Refused,InstallFailed }
internal enum ConnectPermissionState { Unknown,NotGranted,Requesting,Granted,Denied,Revoking,Revoked,Failed }
internal sealed record ConnectPermissionScope(ConnectNicOption Interface,string LocalPrefix,string RemoteScope,
    string HelperPath,string HelperVersion,int TcpPort,bool PrivateOnly);
internal sealed record ConnectSetupSnapshot(long Revision,ConnectAddonState Addon,ConnectPermissionState Permission,
    string? VerifiedVersion=null,IReadOnlyList<ConnectPermissionScope>? RequestScopes=null,ConnectPermissionScope? GrantedScope=null,
    bool CanInstall=false,bool CanRequestPermission=false,bool CanRevokePermission=false,string? StatusCode=null);
internal interface IConnectSetupController:IConnectReceiveController
{
    // These are the only positive admission commands for a setup-capable owner.
    // The owner must atomically revalidate the displayed revision, exact grant,
    // verified package and active rule; acceptance also validates the current lease and offer.
    Task StartVerifiedAsync(long expectedRevision,ConnectPermissionScope expectedGrant,CancellationToken cancel=default);
    Task DecideVerifiedAsync(long expectedRevision,ConnectPermissionScope expectedGrant,DateTimeOffset expectedLeaseExpiresAt,string offerId,IReadOnlyList<string> selectedIds,CancellationToken cancel=default);
    Task RefreshSetupAsync(long expectedRevision,CancellationToken cancel=default);
    Task InstallAddonAsync(long expectedRevision,CancellationToken cancel=default);
    Task RequestPrivatePermissionAsync(long expectedRevision,ConnectNicOption selected,CancellationToken cancel=default);
    // Not now is explicit local consent refusal only; it must not write an OS rule.
    Task DeclinePrivatePermissionAsync(long expectedRevision,ConnectNicOption selected,CancellationToken cancel=default);
    // The owner stops networking first; only exact owned-rule readback can
    // publish Revoked. Ready bytes remain available and are not auto-discarded.
    Task RevokePrivatePermissionAsync(long expectedRevision,CancellationToken cancel=default);
}
