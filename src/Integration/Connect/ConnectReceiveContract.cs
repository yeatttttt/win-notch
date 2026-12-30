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
    ConnectOffer? Offer,IReadOnlyList<ConnectFile> Ready,DateTimeOffset? LeaseExpiresAt=null,string? ReceiveEndpoint=null,string? ReceiverFingerprint=null,string? ExportFolder=null);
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
