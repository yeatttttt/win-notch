using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace WinNotch.Integration.Connect;

// Pure, volatile authorization ledger. No file, network, persistence, retry scheduler,
// pin discovery, or production caller. The future adapter must derive VerifiedScope
// from fresh authoritative route/TLS evidence and revalidate the cached bytes/hash
// before every attempt. A queue authorization is not a wire upload permit.
internal sealed class DeferredPhoneSendQueue
{
    internal const int MaximumEntries = 8, MaximumFiles = 16, MaximumAttempts = 3;
    internal const long MaximumCachedBytes = 128L * 1024 * 1024;
    internal static readonly TimeSpan MaximumLifetime = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    internal enum Phase { WaitingConsent, Queued, Attempting, Uploading, Acknowledged, ReviewRequired, Cancelled, Revoked, Expired }
    internal enum ItemState { Pending, Uploading, Acknowledged, Uncertain }
    internal sealed record VerifiedScope(string NetworkId, string InterfaceId, string LocalAddress, int PrefixLength, string RemoteAddress, int RemotePort, string PhoneDerSha256);
    internal sealed record ItemResult(string Id, ItemState State);
    internal sealed record Snapshot(Guid Nonce, Phase State, int Attempts, IReadOnlyList<ItemResult> Items, long Revision);
    internal sealed class Offer
    {
        internal Guid Nonce { get; } = Guid.NewGuid();
        internal VerifiedScope Scope { get; }
        internal string ManifestSha256 { get; }
        internal long CachedBytes { get; }
        internal IReadOnlyList<string> SelectedIds { get; }
        internal Offer(VerifiedScope scope, string digest, long bytes, string[] ids)
        { Scope = scope; ManifestSha256 = digest; CachedBytes = bytes; SelectedIds = Array.AsReadOnly(ids); }
    }
    internal sealed class Attempt
    {
        internal Offer Offer { get; }
        internal Attempt(Offer offer) => Offer = offer;
    }
    internal sealed class UploadBoundary
    {
        internal string Id { get; }
        internal UploadBoundary(string id) => Id = id;
    }
    sealed class Entry
    {
        internal Offer Offer { get; }
        internal long Started { get; }
        internal TimeSpan Lifetime { get; }
        internal long? FailedAt;
        internal Phase State = Phase.WaitingConsent;
        internal int Attempts;
        internal long Revision;
        internal Attempt? Active;
        internal UploadBoundary? Upload;
        internal bool WireTouched;
        internal Dictionary<string, ItemState> Items { get; }
        internal Entry(Offer offer, long started, TimeSpan lifetime)
        {
            Offer = offer; Started = started; Lifetime = lifetime;
            Items = offer.SelectedIds.ToDictionary(id => id, _ => ItemState.Pending, StringComparer.Ordinal);
        }
    }

    readonly object gate = new();
    readonly TimeProvider clock;
    readonly Dictionary<Guid, Entry> entries = new();
    internal DeferredPhoneSendQueue(TimeProvider? time = null) => clock = time ?? TimeProvider.System;

    internal Offer? Propose(VerifiedScope scope, string manifestSha256, long bytes, IReadOnlyList<string> selected, TimeSpan lifetime)
    {
        lock (gate)
        {
            Sweep();
            if (!ValidScope(scope) || !Digest(manifestSha256) || bytes < 0 || bytes > MaximumCachedBytes ||
                lifetime <= TimeSpan.Zero || lifetime > MaximumLifetime || entries.Count >= MaximumEntries ||
                entries.Values.Sum(e => e.Offer.CachedBytes) > MaximumCachedBytes - bytes ||
                !TryIds(selected, out var ids)) return null;
            var offer = new Offer(scope, manifestSha256, bytes, ids);
            entries.Add(offer.Nonce, new Entry(offer, clock.GetTimestamp(), lifetime));
            return offer;
        }
    }

    // Only the exact displayed proposal can be approved, once. Selection and digest
    // are echoed from the current UI/cache snapshot, never implicitly accepted.
    internal bool Approve(Offer exact, VerifiedScope scope, string digest, IReadOnlyList<string> selected)
    {
        lock (gate)
        {
            Sweep();
            if (!Find(exact, out var e) || e.State != Phase.WaitingConsent ||
                !Matches(e.Offer, scope, digest, selected)) return false;
            if(!Advance(e))return false;
            e.State = Phase.Queued; return true;
        }
    }

    // A caller cannot claim a different peer, route, digest or subset. A mismatch
    // permanently requires a fresh explicit review; no automatic retargeting.
    internal Attempt? TryBegin(Offer exact, VerifiedScope freshScope, string freshDigest, IReadOnlyList<string> freshSelected)
    {
        lock (gate)
        {
            Sweep();
            if (!Find(exact, out var e) || e.State != Phase.Queued) return null;
            if (!Matches(e.Offer, freshScope, freshDigest, freshSelected))
            { Terminate(e, Phase.ReviewRequired); return null; }
            if (entries.Values.Any(x => x.Active != null) ||
                e.FailedAt is long failed && clock.GetElapsedTime(failed) < RetryDelay) return null;
            if(!Advance(e))return null;
            e.Attempts++; e.Active = new Attempt(e.Offer); e.State = Phase.Attempting;
            return e.Active;
        }
    }

    // Safe retry only if adapter proved that no request bytes or upload permit were
    // issued for this attempt; calling MarkRequestStarted irrevocably closes retry.
    internal bool PreRequestFailure(Attempt exact)
    {
        lock (gate)
        {
            Sweep();
            if (!FindAttempt(exact, out var e) || e.State != Phase.Attempting || e.WireTouched) return false;
            if(!Advance(e))return false;
            e.Active = null; e.FailedAt = clock.GetTimestamp();
            e.State = e.Attempts < MaximumAttempts ? Phase.Queued : Phase.ReviewRequired;
            return true;
        }
    }
    internal bool MarkRequestStarted(Attempt exact, VerifiedScope freshScope, string freshDigest, IReadOnlyList<string> freshSelected)
    {
        lock (gate)
        {
            Sweep();
            if (!FindAttempt(exact, out var e) || e.State != Phase.Attempting || e.WireTouched) return false;
            if (!Matches(e.Offer, freshScope, freshDigest, freshSelected))
            { Terminate(e, Phase.ReviewRequired); return false; }
            if(!Advance(e))return false;
            e.WireTouched = true; return true;
        }
    }
    internal UploadBoundary? MarkUploadPermitIssued(Attempt exact, string id, VerifiedScope freshScope, string freshDigest, IReadOnlyList<string> freshSelected)
    {
        lock (gate)
        {
            Sweep();
            if (!FindAttempt(exact, out var e) || e.State != Phase.Attempting || !e.WireTouched) return null;
            if (!Matches(e.Offer, freshScope, freshDigest, freshSelected))
            { Terminate(e, Phase.ReviewRequired); return null; }
            if (id == null || !e.Items.TryGetValue(id, out var state) || state != ItemState.Pending) return null;
            if(!Advance(e))return null;
            e.Items[id] = ItemState.Uploading; e.State = Phase.Uploading;
            return e.Upload = new UploadBoundary(id);
        }
    }

    // Acknowledgement is supplied only after the independent protocol verifier
    // confirms exact HTTP 200 + body length/hash. Any other status or missing
    // evidence after permit issuance is ambiguous, including zero-byte uploads.
    internal bool CompleteUpload(Attempt exact, UploadBoundary boundary, int status, bool exactBodyConfirmed)
    {
        lock (gate)
        {
            Sweep();
            if (!FindAttempt(exact, out var e) || e.State != Phase.Uploading || boundary == null ||
                !ReferenceEquals(e.Upload, boundary)) return false;
            if (status != 200 || !exactBodyConfirmed)
            { Terminate(e, Phase.ReviewRequired); return false; }
            if(!Advance(e))return false;
            e.Items[boundary.Id] = ItemState.Acknowledged; e.Upload = null;
            if (e.Items.Values.All(s => s == ItemState.Acknowledged))
                SetTerminal(e, Phase.Acknowledged);
            else e.State = Phase.Attempting;
            return true;
        }
    }

    // Any end after request began (reject, partial ack, lost reply, route loss etc.)
    // is terminal for this approval. A fresh proposal must be reviewed manually.
    internal bool EndAttempt(Attempt exact)
    {
        lock (gate)
        {
            Sweep();
            if (!FindAttempt(exact, out var e)) return false;
            return Terminate(e, Phase.ReviewRequired);
        }
    }
    internal bool Cancel(Offer exact)
    {
        lock (gate)
        {
            Sweep();
            if (!Find(exact, out var e) || Terminal(e.State)) return false;
            return Terminate(e, Phase.Cancelled);
        }
    }
    // User-facing exact action guard: no stale display revision, wrong ID/scope
    // or foreign offer can cancel/dismiss a replacement. Internal route/owner
    // invalidation still uses its reference-exact overload directly.
    internal bool Cancel(Offer exact,long expectedRevision,Guid nonce,VerifiedScope scope)
    {
        lock(gate)
        {
            Sweep();
            if(!FindAction(exact,expectedRevision,nonce,scope,out var e)||Terminal(e.State))return false;
            return Terminate(e,Phase.Cancelled);
        }
    }
    internal int RevokePhone(string exactPin)
    {
        lock (gate)
        {
            Sweep();
            if (!Digest(exactPin)) return 0;
            int n = 0;
            foreach (var e in entries.Values.Where(e => !Terminal(e.State) && e.Offer.Scope.PhoneDerSha256 == exactPin))
            { if(Terminate(e, Phase.Revoked))n++; }
            return n;
        }
    }

    internal Snapshot? Inspect(Offer exact)
    {
        lock (gate)
        {
            Sweep();
            if (!Find(exact, out var e)) return null;
            return new Snapshot(e.Offer.Nonce, e.State, e.Attempts,
                Array.AsReadOnly(e.Items.Select(kv => new ItemResult(kv.Key, kv.Value)).ToArray()),e.Revision);
        }
    }
    // Explicit dismiss only after terminal; active authorization never evicted.
    // This drops metadata only, not cached bytes (future cache owner must handle).
    internal bool Dismiss(Offer exact)
    {
        lock (gate)
        {
            Sweep();
            return Find(exact, out var e) && e.Revision<long.MaxValue && Terminal(e.State) && entries.Remove(exact.Nonce);
        }
    }

    internal bool Dismiss(Offer exact,long expectedRevision,Guid nonce,VerifiedScope scope)
    {
        lock(gate)
        {
            Sweep();
            return FindAction(exact,expectedRevision,nonce,scope,out var e)&&Terminal(e.State)&&entries.Remove(nonce);
        }
    }
    // Coordinator calls only after the exact retired transport has released its
    // callbacks/handles. A displayed terminal action captured before readiness
    // changed must be refreshed, even though its delivery state is unchanged.
    internal bool MarkTransportReleased(Offer exact)
    {
        lock(gate)
        {
            Sweep();
            return Find(exact,out var e)&&e.Active==null&&Advance(e);
        }
    }
    bool FindAction(Offer exact,long expectedRevision,Guid nonce,VerifiedScope scope,out Entry e)
    {
        e=null!;
        return expectedRevision>=0&&expectedRevision<long.MaxValue&&nonce!=Guid.Empty&&Find(exact,out e)&&
            e.Revision==expectedRevision&&e.Offer.Nonce==nonce&&e.Offer.Scope==scope&&ValidScope(scope);
    }
    void Sweep()
    {
        foreach (var e in entries.Values)
            if (!Terminal(e.State) && clock.GetElapsedTime(e.Started) >= e.Lifetime)
                Terminate(e, Phase.Expired);
    }
    static bool Terminate(Entry e, Phase phase)
    {
        if(!Advance(e))return false;
        SetTerminal(e,phase);return true;
    }
    static bool Advance(Entry e)
    {
        // Attempt/file caps make exhaustion unreachable in ordinary use. Yet
        // reserve MaxValue as fail-closed: no wrap, permit, or action replay.
        if(e.Revision>=long.MaxValue-1){e.Revision=long.MaxValue;SetTerminal(e,Phase.ReviewRequired);return false;}
        e.Revision=checked(e.Revision+1);return true;
    }
    static void SetTerminal(Entry e,Phase phase)
    {
        if (e.Upload != null) e.Items[e.Upload.Id] = ItemState.Uncertain;
        e.Upload = null; e.Active = null; e.State = phase;
    }
    static bool Terminal(Phase p) => p is Phase.Acknowledged or Phase.ReviewRequired or Phase.Cancelled or Phase.Revoked or Phase.Expired;
    bool Find(Offer exact, out Entry e)
    {
        e = null!;
        if (exact == null || !entries.TryGetValue(exact.Nonce, out var found) || !ReferenceEquals(found.Offer, exact)) return false;
        e = found; return true;
    }
    bool FindAttempt(Attempt exact, out Entry e)
    {
        e = null!;
        return exact != null && Find(exact.Offer, out e) && ReferenceEquals(exact, e.Active);
    }
    static bool Matches(Offer offer, VerifiedScope scope, string digest, IReadOnlyList<string> selected) =>
        ValidScope(scope) && offer.Scope == scope && offer.ManifestSha256 == digest &&
        TryIds(selected, out var ids) && offer.SelectedIds.SequenceEqual(ids, StringComparer.Ordinal);

    static bool TryIds(IReadOnlyList<string> values, out string[] ids)
    {
        ids = Array.Empty<string>();
        if (values == null || values.Count is < 1 or > MaximumFiles) return false;
        var copy = new List<string>();
        foreach (var id in values)
        {
            if (copy.Count >= MaximumFiles || !ValidSelectedId(id) || copy.Contains(id, StringComparer.Ordinal)) return false;
            copy.Add(id);
        }
        if (copy.Count != values.Count) return false;
        ids = copy.OrderBy(id => id, StringComparer.Ordinal).ToArray(); return true;
    }
    internal static bool ValidSelectedId(string? id) => id is {Length:>0 and <=128} && id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_');
    internal static bool ValidManifestDigest(string value)=>Digest(value);
    static bool Digest(string value) => value != null && value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    internal static bool ValidScope(VerifiedScope s)
    {
        if (s == null || !CanonicalGuid(s.NetworkId) || !CanonicalGuid(s.InterfaceId) ||
            s.PrefixLength is < 8 or > 30 || s.RemotePort != 53317 ||
            !Digest(s.PhoneDerSha256) || !PrivateIp(s.LocalAddress, out uint local) ||
            !PrivateIp(s.RemoteAddress, out uint remote) || local == remote) return false;
        uint mask = uint.MaxValue << (32 - s.PrefixLength);
        uint network = local & mask, broadcast = network | ~mask;
        return (remote & mask) == network && local != network && local != broadcast && remote != network && remote != broadcast;
    }
    static bool CanonicalGuid(string value) => Guid.TryParseExact(value, "D", out var guid) && guid != Guid.Empty && guid.ToString("D") == value;
    static bool PrivateIp(string value, out uint n)
    {
        n = 0;
        if (!IPAddress.TryParse(value, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != value) return false;
        var b = ip.GetAddressBytes();
        if (!(b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168)) return false;
        n = (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3]; return true;
    }
}
