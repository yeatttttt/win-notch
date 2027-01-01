using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Scope=WinNotch.Integration.Connect.DeferredPhoneSendQueue.VerifiedScope;

namespace WinNotch.Integration.Connect;

// Dormant view projection. No production factory, transport, or file access.
// A future owner derives all verification, scope, revision and expiry facts from
// the existing coordinator and authoritative local/pinned transport evidence.
internal enum SendQueuePhase { Pending,Ready,Sending,Acknowledged,NeedsConfirmation,Failed,Cancelled,Revoked,Expired }
internal enum SendItemPhase { Pending,Sending,Acknowledged,Uncertain,NotSent }
internal sealed record SendPeerView(string Label,Scope ExactScope,bool PreviouslyVerified,bool Reachable);
internal sealed record SendFileView(string Id,string Name,long Bytes);
internal sealed record SendDraftView(Guid Nonce,Guid ViewInstance,long RouteRevision,string ManifestSha256,IReadOnlyList<SendFileView> Files,bool ShelfCopied);
internal sealed record SendQueueView(Guid Nonce,string Label,Scope ExactScope,DateTimeOffset ExpiresAt,SendQueuePhase Phase,
    IReadOnlyList<(SendFileView File,SendItemPhase State)> Files);
internal sealed record SendViewSnapshot(long Revision,IReadOnlyList<SendPeerView> Peers,SendDraftView? Draft,IReadOnlyList<SendQueueView> Queue);
internal sealed record SendApproval(long Revision,Guid Nonce,Guid ViewInstance,long RouteRevision,string ManifestSha256,
    Scope ExactScope,IReadOnlyList<string> SelectedIds,bool Defer,TimeSpan Lifetime);
internal interface IConnectSendViewOwner
{
    SendViewSnapshot Snapshot{get;}
    event Action<SendViewSnapshot>? Changed;
    // Owner must revalidate exact origin, digest, peer scope and selection under
    // its own lock; these presentation values are not authorization by themselves.
    Task ApproveAsync(SendApproval expected,CancellationToken cancel=default);
    Task CancelAsync(long expectedRevision,Guid nonce,Scope exactScope,CancellationToken cancel=default);
    Task DeclineDraftAsync(long expectedRevision,Guid nonce,Guid viewInstance,long routeRevision,CancellationToken cancel=default);
}
