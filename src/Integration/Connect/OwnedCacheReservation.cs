using System;
using System.Collections.Generic;
using System.Linq;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using W=WinNotch.Integration.Connect.PhoneSendProtocol;

namespace WinNotch.Integration.Connect;

// Dormant pre-creation accounting for the future *single* protected-cache
// filesystem owner. The delivery queue's later admission does not bound bytes
// written before a manifest exists. This ledger never touches paths, opens
// files, schedules retry or grants transfer/deletion authority. A real owner
// must enforce these exact per-file bounds while copying, synchronize all
// writers/transport leases and retain reservations until trusted proof of
// absence. No persistence, recovery, eviction or time-based release.
internal sealed class OwnedCacheReservation
{
    internal enum Phase { Reserved, Creating, Owned, Retained, CleanupPending }
    internal enum CleanupOutcome { Ambiguous, ExactCacheAbsent }
    internal sealed class Reservation
    {
        internal Guid BatchId {get;}=Guid.NewGuid();
        internal IReadOnlyList<long> FileBytes {get;}
        internal long Bytes {get;}
        internal Reservation(long[] fileBytes,long bytes)
        {FileBytes=Array.AsReadOnly(fileBytes.ToArray());Bytes=bytes;}
    }
    internal sealed class Creation
    {
        internal Reservation Owner {get;}
        internal Creation(Reservation owner)=>Owner=owner;
    }
    // One session root authority for this volatile accounting owner. A
    // failed/disposed session is never silently replaced or recovered.
    internal sealed class NativeSessionClaim
    {internal NativeSessionClaim(){}}
    // One native create-new root operation per creation token. The active
    // claim also prevents completion/cancellation from dropping accounting
    // while the trusted filesystem owner is still creating its directory.
    internal sealed class NativeRootClaim
    {
        internal Creation Creation {get;}
        internal NativeRootClaim(Creation creation)=>Creation=creation;
    }
    internal sealed class NativeIngressClaim
    {
        internal Creation Creation {get;}
        internal NativeIngressClaim(Creation creation)=>Creation=creation;
    }
    internal sealed class Cleanup
    {
        internal Reservation Owner {get;}
        internal M.Manifest? Manifest {get;}
        internal Cleanup(Reservation owner,M.Manifest? manifest){Owner=owner;Manifest=manifest;}
    }
    internal sealed record Snapshot(Guid BatchId,Phase State,int Files,long Bytes);
    internal sealed record Capacity(int Batches,long Bytes);
    sealed class Entry(Reservation owner)
    {
        internal readonly Reservation Owner=owner;
        internal Phase State=Phase.Reserved;
        internal Creation? Creation;
        internal bool RootClaimed;
        internal NativeRootClaim? RootClaim;
        internal bool IngressClaimed;
        internal NativeIngressClaim? IngressClaim;
        internal M.Manifest? Manifest;
        internal Cleanup? Cleanup;
    }
    readonly object gate=new();
    readonly Dictionary<Guid,Entry> entries=new();
    NativeSessionClaim? nativeSession;
    long ChargedBytes()=>entries.Values.Sum(e=>e.Owner.Bytes);
    bool Find(Reservation? exact,out Entry entry)
    {
        entry=null!;
        return exact!=null&&entries.TryGetValue(exact.BatchId,out entry!)&&ReferenceEquals(entry.Owner,exact);
    }
    internal Capacity Usage
    {get{lock(gate)return new(entries.Count,ChargedBytes());}}
    internal Snapshot? Inspect(Reservation exact)
    {
        lock(gate)return Find(exact,out var e)?new(e.Owner.BatchId,e.State,e.Owner.FileBytes.Count,e.Owner.Bytes):null;
    }

    // Reserve BEFORE any stage directory/file creation. Freeze and validate
    // the complete intended batch of generated or future locally selected
    // file lengths; callers cannot mutate the bound after admission.
    internal Reservation? Reserve(long[]? bytesPerFile)
    {
        if(bytesPerFile==null||bytesPerFile.Length is <1 or >W.MaximumFiles)return null;
        var copy=bytesPerFile.ToArray();long total=0;
        foreach(long size in copy)
        {
            if(size<0||size>W.MaximumFileBytes||size>Q.MaximumCachedBytes-total)return null;
            total+=size;
        }
        lock(gate)
        {
            if(entries.Count>=Q.MaximumEntries||total>Q.MaximumCachedBytes-ChargedBytes())return null;
            var owner=new Reservation(copy,total);
            entries.Add(owner.BatchId,new Entry(owner));return owner;
        }
    }

    // Only the never-started reservation may be abandoned without filesystem
    // evidence. Begin and abandon arbitrate on the same lock.
    internal bool AbandonUnstarted(Reservation exact)
    {lock(gate)return Find(exact,out var e)&&e.State==Phase.Reserved&&entries.Remove(exact.BatchId);}
    internal Creation? BeginCreation(Reservation exact)
    {
        lock(gate)
        {
            if(!Find(exact,out var e)||e.State!=Phase.Reserved)return null;
            e.State=Phase.Creating;return e.Creation=new Creation(exact);
        }
    }
    bool FindCreation(Creation? exact,out Entry entry)
    {entry=null!;return exact!=null&&Find(exact.Owner,out entry)&&entry.State==Phase.Creating&&ReferenceEquals(entry.Creation,exact);}

    internal NativeSessionClaim? TryClaimNativeSession()
    {
        lock(gate)
        {
            if(nativeSession!=null)return null;
            return nativeSession=new NativeSessionClaim();
        }
    }
    internal NativeRootClaim? TryClaimNativeRoot(NativeSessionClaim session,Creation exact)
    {
        lock(gate)
        {
            if(session==null||!ReferenceEquals(nativeSession,session)||!FindCreation(exact,out var e)||e.RootClaimed)return null;
            e.RootClaimed=true;return e.RootClaim=new NativeRootClaim(exact);
        }
    }
    // This is the exact trusted adapter's result, not standalone proof of
    // filesystem ownership. Failure retains charge with no further creation.
    internal bool CompleteNativeRootClaim(NativeRootClaim exact,bool created)
    {
        lock(gate)
        {
            if(exact==null||!FindCreation(exact.Creation,out var e)||!ReferenceEquals(e.RootClaim,exact))return false;
            e.RootClaim=null;
            if(!created){e.Creation=null;e.State=Phase.Retained;}
            return true;
        }
    }

    // Only the active creation can use the completed native root claim as
    // a creation lease. Retaining/binding/cleanup retires writer authority;
    // a future read/cleanup adapter must establish its own exact held proof.
    internal bool IsNativeCreationCurrent(NativeSessionClaim session,Creation exact)
    {
        lock(gate)return session!=null&&ReferenceEquals(nativeSession,session)&&FindCreation(exact,out var e)&&
            e.RootClaimed&&e.RootClaim==null&&!e.IngressClaimed;
    }

    // One writer operation per completed native-root claim. While the
    // actual owner copies, no competing Bind/Retain/cleanup may retire it.
    internal NativeIngressClaim? TryClaimNativeIngress(NativeSessionClaim session,Creation exact)
    {
        lock(gate)
        {
            if(session==null||!ReferenceEquals(nativeSession,session)||!FindCreation(exact,out var e)||
               !e.RootClaimed||e.RootClaim!=null||e.IngressClaimed)return null;
            e.IngressClaimed=true;return e.IngressClaim=new NativeIngressClaim(exact);
        }
    }
    // Only the exact writer may complete. A null/mismatched manifest keeps
    // the whole charge, including a partial file which cannot be proven safe.
    internal bool CompleteNativeIngress(NativeIngressClaim exact,M.Manifest? manifest)
    {
        lock(gate)
        {
            if(exact==null||!FindCreation(exact.Creation,out var e)||!ReferenceEquals(e.IngressClaim,exact))return false;
            e.IngressClaim=null;return BindCompleted(e,manifest);
        }
    }

    // Adapter calls only AFTER all creation I/O has stopped and the complete
    // exact held-file manifest is available, not when merely planned. Any
    // mismatch is retained/ambiguous, not a second creation attempt.
    internal bool BindCreated(Creation exact,M.Manifest? manifest)
    {
        lock(gate)
        {
            // Legacy pure manifest admission has no native root. A real
            // root must complete its exact ingress claim instead.
            if(!FindCreation(exact,out var e)||e.RootClaimed||e.IngressClaim!=null)return false;
            return BindCompleted(e,manifest);
        }
    }
    static bool BindCompleted(Entry e,M.Manifest? manifest)
    {
        e.Creation=null;
        if(manifest==null||manifest.Kind!=M.StageKind.ProtectedCache||manifest.BatchId!=e.Owner.BatchId||
           manifest.Bytes!=e.Owner.Bytes||!manifest.WireFiles.Select(f=>f.Bytes).SequenceEqual(e.Owner.FileBytes))
        {e.State=Phase.Retained;return false;}
        e.Manifest=manifest;e.State=Phase.Owned;return true;
    }
    // A canceled/partial/exceptional creation is charged even if no valid
    // manifest could be built. Owner reports this only after stopping writers.
    internal bool RetainIncomplete(Creation exact)
    {
        lock(gate)
        {
            if(!FindCreation(exact,out var e)||e.RootClaim!=null||e.IngressClaim!=null)return false;
            e.Creation=null;e.State=Phase.Retained;return true;
        }
    }

    // Accounting boundary, not a delete permission. Future trusted adapter
    // must independently establish no live stage/transport handles and use
    // exact owned ancestry/file handle disposition; unbound partial stages
    // need exact reserved batch absence proof, never path guessing.
    internal Cleanup? BeginCleanup(Reservation exact,M.Manifest? expectedManifest)
    {
        lock(gate)
        {
            if(!Find(exact,out var e)||e.State is not(Phase.Owned or Phase.Retained)||
               !ReferenceEquals(e.Manifest,expectedManifest))return null;
            e.State=Phase.CleanupPending;
            return e.Cleanup=new Cleanup(exact,e.Manifest);
        }
    }
    // A pure model cannot attest the filesystem. Only the exact future owner
    // may report ExactCacheAbsent after actual independent proof. Unknown or
    // partial outcomes invalidate the ticket but retain the entire charge;
    // a later explicit cleanup gets a fresh ticket, never an automatic retry.
    internal bool CompleteCleanup(Cleanup exact,CleanupOutcome outcome)
    {
        lock(gate)
        {
            if(exact==null||!Find(exact.Owner,out var e)||e.State!=Phase.CleanupPending||
               !ReferenceEquals(e.Cleanup,exact)||!ReferenceEquals(e.Manifest,exact.Manifest))return false;
            e.Cleanup=null;
            if(outcome==CleanupOutcome.ExactCacheAbsent)return entries.Remove(exact.Owner.BatchId);
            e.State=Phase.Retained;return false;
        }
    }
}
