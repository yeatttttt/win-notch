using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using C=WinNotch.Integration.Connect.DeferredSendCoordinator;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using M=WinNotch.Integration.Connect.DeferredFileManifest;

namespace WinNotch.Integration.Connect;

// Dormant local recovery metadata codec, not a durable queue implementation.
// A crash can leave even a formerly Queued record stale or ambiguous. Decoded
// records ALWAYS need fresh user confirmation; no old token, attempt, lease,
// timestamp, absolute expiry or prior authorization is recoverable. A future
// storage owner must protect exact stage ownership, atomically invalidate the
// durable record before wire work, and revalidate the held manifest/peer. No IO.
internal static class DeferredQueueRecovery
{
    internal const int Version=1,MaximumRecordBytes=64*1024;
    internal const string Schema="winnotch.deferred-recovery";
    internal enum ReviewState { NeedsConfirmation }
    internal sealed class Reference
    {
        internal Guid RecordId{get;}
        internal Guid BatchId{get;}
        internal M.StageKind Kind{get;}
        internal string ManifestSha256{get;}
        internal string PeerDerSha256{get;}
        internal string RouteSha256{get;}
        internal long CachedBytes{get;}
        internal IReadOnlyList<string> SelectedIds{get;}
        internal Reference(Guid id,Guid batch,M.StageKind kind,string manifest,string peer,string route,long bytes,IEnumerable<string> selected)
        {RecordId=id;BatchId=batch;Kind=kind;ManifestSha256=manifest;PeerDerSha256=peer;RouteSha256=route;CachedBytes=bytes;SelectedIds=Array.AsReadOnly(selected.ToArray());}
    }
    // Distinct types: an inspected explicit queued record may be encoded;
    // a recovered review reference cannot be cast back into a queued record.
    internal sealed class QueuedRecord
    {
        internal Reference Value{get;}
        readonly WeakReference<C> owner;
        readonly WeakReference<C.Proposal> proposal;
        private QueuedRecord(Reference value,C owner,C.Proposal proposal)
        {Value=value;this.owner=new(owner);this.proposal=new(proposal);}
        internal bool StillQueued()=>owner.TryGetTarget(out var source)&&proposal.TryGetTarget(out var exact)&&IsQueued(source,exact);
        static bool IsQueued(C owner,C.Proposal exact)
        {
            var snapshot=owner.Inspect(exact);var offer=exact.QueueOffer;var manifest=exact.Manifest;
            return snapshot!=null&&snapshot.Nonce==offer.Nonce&&snapshot.State==Q.Phase.Queued&&
                snapshot.Items.Count==offer.SelectedIds.Count&&snapshot.Items.All(i=>i.State==Q.ItemState.Pending)&&
                snapshot.Items.Select(i=>i.Id).OrderBy(i=>i,StringComparer.Ordinal).SequenceEqual(offer.SelectedIds,StringComparer.Ordinal)&&
                offer.ManifestSha256==manifest.Digest&&offer.CachedBytes==manifest.Bytes&&
                manifest.WireFiles.Select(f=>f.Id).OrderBy(i=>i,StringComparer.Ordinal).SequenceEqual(offer.SelectedIds,StringComparer.Ordinal);
        }
        internal static QueuedRecord? Capture(C owner,C.Proposal exact)
        {
            if(owner==null||exact==null||!IsQueued(owner,exact))return null;
            var offer=exact.QueueOffer;var manifest=exact.Manifest;
            string? route=RouteDigest(offer.Scope);if(route==null)return null;
            var value=new Reference(offer.Nonce,manifest.BatchId,manifest.Kind,manifest.Digest,offer.Scope.PhoneDerSha256,route,manifest.Bytes,offer.SelectedIds);
            return Valid(value)?new(value,owner,exact):null;
        }
    }
    internal sealed class RecoveredBatch
    {
        internal Reference Value{get;}
        internal ReviewState State=>ReviewState.NeedsConfirmation;
        internal RecoveredBatch(Reference value)=>Value=value;
    }
    internal sealed class ReviewCatalog
    {
        readonly object gate=new();
        readonly Dictionary<Guid,RecoveredBatch> entries;
        internal ReviewCatalog(IEnumerable<Reference> refs)=>entries=refs.ToDictionary(r=>r.RecordId,r=>new RecoveredBatch(r));
        internal IReadOnlyList<RecoveredBatch> Items{get{lock(gate)return Array.AsReadOnly(entries.Values.ToArray());}}
        bool Exact(RecoveredBatch exact)=>exact!=null&&entries.TryGetValue(exact.Value.RecordId,out var stored)&&ReferenceEquals(stored,exact);
        // Match is ONLY evidence for presenting a fresh confirmation. It is
        // not an approval or a queue/transport permit; caller still needs a
        // new authorized Proposal and actual verified local/TLS evidence.
        internal bool MatchesCurrentForReview(RecoveredBatch exact,M.Manifest manifest,Q.VerifiedScope fresh)
        {
            lock(gate)
            {
                if(!Exact(exact)||manifest==null||fresh==null)return false;
                var r=exact.Value;
                return manifest.BatchId==r.BatchId&&manifest.Kind==r.Kind&&manifest.Digest==r.ManifestSha256&&manifest.Bytes==r.CachedBytes&&
                    manifest.WireFiles.Select(f=>f.Id).OrderBy(i=>i,StringComparer.Ordinal).SequenceEqual(r.SelectedIds,StringComparer.Ordinal)&&
                    fresh.PhoneDerSha256==r.PeerDerSha256&&RouteDigest(fresh)==r.RouteSha256;
            }
        }
        // Cancel/dismiss metadata only; no file deletion or cleanup authority.
        internal bool Dismiss(RecoveredBatch exact){lock(gate)return Exact(exact)&&entries.Remove(exact.Value.RecordId);}
    }
    internal static byte[] Encode(IReadOnlyList<QueuedRecord> queued)
    {
        if(queued==null||queued.Count>Q.MaximumEntries)throw Invalid();
        var records=new List<QueuedRecord>();var values=new List<Reference>();foreach(var item in queued)
        {if(item==null||values.Count>=Q.MaximumEntries||!item.StillQueued())throw Invalid();records.Add(item);values.Add(item.Value);}
        if(values.Count!=queued.Count||!ValidSet(values))throw Invalid();
        using var buffer=new MemoryStream();using(var writer=new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();writer.WriteString("schema",Schema);writer.WriteNumber("version",Version);writer.WriteStartArray("queued");
            foreach(var r in values)
            {
                writer.WriteStartObject();writer.WriteString("recordId",r.RecordId.ToString("N"));writer.WriteString("batchId",r.BatchId.ToString("N"));
                writer.WriteString("stageKind",r.Kind==M.StageKind.Shelf?"shelf":"protectedCache");writer.WriteString("manifestSha256",r.ManifestSha256);
                writer.WriteString("peerDerSha256",r.PeerDerSha256);writer.WriteString("routeSha256",r.RouteSha256);writer.WriteNumber("cachedBytes",r.CachedBytes);
                writer.WriteStartArray("selectedIds");foreach(string id in r.SelectedIds)writer.WriteStringValue(id);writer.WriteEndArray();writer.WriteEndObject();
            }
            writer.WriteEndArray();writer.WriteEndObject();writer.Flush();
        }
        if(buffer.Length>MaximumRecordBytes||records.Any(r=>!r.StillQueued()))throw Invalid();return buffer.ToArray();
    }
    internal static ReviewCatalog Decode(ReadOnlyMemory<byte> bytes)
    {
        if(bytes.Length==0||bytes.Length>MaximumRecordBytes)throw Invalid();
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=5});var root=doc.RootElement;
            if(!Fields(root,"schema","version","queued")||Text(root,"schema")!=Schema||
               root.GetProperty("version").ValueKind!=JsonValueKind.Number||!root.GetProperty("version").TryGetInt32(out int version)||version!=Version)throw Invalid();
            var queue=root.GetProperty("queued");if(queue.ValueKind!=JsonValueKind.Array||queue.GetArrayLength()>Q.MaximumEntries)throw Invalid();
            var values=new List<Reference>();
            foreach(var r in queue.EnumerateArray())
            {
                if(!Fields(r,"recordId","batchId","stageKind","manifestSha256","peerDerSha256","routeSha256","cachedBytes","selectedIds")||
                   !GuidN(Text(r,"recordId"),out var id)||!GuidN(Text(r,"batchId"),out var batch)||
                   !r.GetProperty("cachedBytes").TryGetInt64(out long size))throw Invalid();
                var kind=Text(r,"stageKind") switch{"shelf"=>M.StageKind.Shelf,"protectedCache"=>M.StageKind.ProtectedCache,_=>(M.StageKind)(-1)};
                var ids=r.GetProperty("selectedIds");if(ids.ValueKind!=JsonValueKind.Array||ids.GetArrayLength() is <1 or >Q.MaximumFiles)throw Invalid();
                var selected=ids.EnumerateArray().Select(e=>e.ValueKind==JsonValueKind.String?e.GetString()!:throw Invalid()).ToArray();
                values.Add(new(id,batch,kind,Text(r,"manifestSha256"),Text(r,"peerDerSha256"),Text(r,"routeSha256"),size,selected));
            }
            if(!ValidSet(values))throw Invalid();return new ReviewCatalog(values);
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or ArgumentException){throw Invalid();}
    }
    static bool Fields(JsonElement e,params string[] names)=>e.ValueKind==JsonValueKind.Object&&
        e.EnumerateObject().Select(p=>p.Name).OrderBy(n=>n,StringComparer.Ordinal).SequenceEqual(names.OrderBy(n=>n,StringComparer.Ordinal),StringComparer.Ordinal);
    static string Text(JsonElement e,string key)=>e.GetProperty(key) is {ValueKind:JsonValueKind.String} value?value.GetString()!:throw Invalid();
    static bool GuidN(string value,out Guid guid)=>Guid.TryParseExact(value,"N",out guid)&&guid!=Guid.Empty&&guid.ToString("N")==value;
    static bool Digest(string? value)=>value is {Length:64}&&value.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    static bool Valid(Reference r)=>r.RecordId!=Guid.Empty&&r.BatchId!=Guid.Empty&&r.Kind is (M.StageKind.Shelf or M.StageKind.ProtectedCache)&&
        Digest(r.ManifestSha256)&&Digest(r.PeerDerSha256)&&Digest(r.RouteSha256)&&r.CachedBytes>=0&&r.CachedBytes<=Q.MaximumCachedBytes&&
        r.SelectedIds.Count is >=1 and <=Q.MaximumFiles&&r.SelectedIds.SequenceEqual(Enumerable.Range(0,r.SelectedIds.Count).Select(i=>$"{r.BatchId:N}-{i:D2}"),StringComparer.Ordinal);
    static bool ValidSet(IReadOnlyList<Reference> values)
    {
        if(values.Count>Q.MaximumEntries)return false;
        var ids=new HashSet<Guid>();var batches=new HashSet<Guid>();long bytes=0;
        foreach(var r in values)
        {if(!Valid(r)||!ids.Add(r.RecordId)||!batches.Add(r.BatchId)||r.CachedBytes>Q.MaximumCachedBytes-bytes)return false;bytes+=r.CachedBytes;}
        return true;
    }
    // Not a route verifier: the live owner must independently derive a valid
    // VerifiedScope. Hash bounded canonical fields only, never store the raw
    // network/interface IDs or IP addresses in the recovery format.
    static string? RouteDigest(Q.VerifiedScope scope)
    {
        if(scope==null||scope.NetworkId is not{Length:36}||scope.InterfaceId is not{Length:36}||scope.LocalAddress is not{Length:>0 and <=15}||
           scope.RemoteAddress is not{Length:>0 and <=15}||scope.RemotePort!=53317||scope.PrefixLength is <8 or >30||!Digest(scope.PhoneDerSha256))return null;
        using var buffer=new MemoryStream();using(var w=new BinaryWriter(buffer,Encoding.UTF8,true))
        {w.Write("WinNotch.DeferredRoute/1");w.Write(scope.NetworkId);w.Write(scope.InterfaceId);w.Write(scope.LocalAddress);w.Write(scope.PrefixLength);w.Write(scope.RemoteAddress);w.Write(scope.RemotePort);w.Write(scope.PhoneDerSha256);}
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }
    static InvalidDataException Invalid()=>new("Invalid deferred recovery metadata");
}
