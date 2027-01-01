using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using R=WinNotch.Integration.Connect.OwnedCacheReservation;

namespace WinNotch.Integration.Connect;

// Candidate session owner: no production construction, startup path creation,
// peer admission, transport, or recovery. A dropped selection is a local-copy
// proposal, not authority to touch bytes until the exact displayed action.
// Do not attach this owner to ordinary startup: the generated metadata-only
// drop-to-Prepare continuity/no-recall path still needs real provider proof;
// exact normal cleanup/orphan policy and verified peer/transport are absent.
// Production also needs bounded off-dispatcher metadata capture for slow filter drivers; this generated-only drop performs small synchronous metadata queries.
// Current candidate retains and charges cache until separate exact proof.
internal sealed class LocalConnectCacheOwner : IConnectSendViewOwner,IDisposable
{
    internal enum Phase { Empty,Review,Preparing,Stopping,Cached,Cancelled,Retained,Failed,ReviewChanged }
    internal sealed record LocalView(long Revision,Guid Nonce,long Generation,IReadOnlyList<string> Names,IReadOnlyList<long> Sizes,
        Phase State,bool ShelfRequested,int? ShelfSaved,int? ShelfFailed,long ChargedBytes);
    readonly object gate=new();
    readonly string authorizedParent;
    readonly string[] forbiddenRoots;
    readonly R ledger=new();
    readonly Guid viewInstance=Guid.NewGuid();
    long revision;
    LocalView local=new(0,Guid.Empty,-1,Array.Empty<string>(),Array.Empty<long>(),Phase.Empty,false,null,null,0);
    OwnedCacheRootLease.SelectedSource.SelectionSnapshot? selection;
    OwnedCacheRootLease? root;
    OwnedCacheRootLease.IngressResult? result;
    CancellationTokenSource? active;
    bool retired;
    internal LocalConnectCacheOwner(string authorizedGeneratedParent,params string[] forbiddenRoots)
    {authorizedParent=authorizedGeneratedParent;this.forbiddenRoots=forbiddenRoots.Append(authorizedParent).ToArray();}
    internal LocalView Local{get{lock(gate)return local;}}
    internal bool CanOffer{get{lock(gate)return !retired&&(local.State is Phase.Empty or Phase.Cancelled or Phase.Failed or Phase.ReviewChanged)&&ledger.Usage.Batches==0;}}
    public SendViewSnapshot Snapshot
    {
        get
        {
            lock(gate)
            {
                SendDraftView? draft=null;
                if(local.State==Phase.Cached&&result?.Manifest is {} m)
                    draft=new(local.Nonce,viewInstance,local.Generation,m.Digest,
                        Array.AsReadOnly(m.WireFiles.Select(f=>new SendFileView(f.Id,f.Name,f.Bytes)).ToArray()),
                        local.ShelfRequested&&local.ShelfFailed==0&&local.ShelfSaved==m.Entries.Count);
                return new(local.Revision,Array.Empty<SendPeerView>(),draft,Array.Empty<SendQueueView>());
            }
        }
    }
    public event Action<SendViewSnapshot>? Changed;
    void Publish()=>Changed?.Invoke(Snapshot);
    void Update(Phase state)=>local=local with{Revision=++revision,State=state,ChargedBytes=ledger.Usage.Bytes};
    internal bool Offer(string[] input,long generation,bool shelf)
    {
        var frozen=OwnedCacheRootLease.FreezeSelectedPaths(input);
        if(frozen==null||generation<0||frozen.Any(path=>forbiddenRoots.Any(prefix=>
            path.Equals(prefix,StringComparison.OrdinalIgnoreCase)||path.StartsWith(prefix.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))))return false;
        if(!CanOffer)return false;
        // Exact drop metadata only; this does not create cache or open a
        // payload stream. The short-lived metadata handles all close here.
        OwnedCacheRootLease.SelectedSource.SelectionSnapshot captured;
        try{captured=OwnedCacheRootLease.SelectedSource.SelectionSnapshot.Capture(frozen);}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException)
        {return false;}
        lock(gate)
        {
            if(!CanOffer)return false;
            selection=captured;local=new(++revision,Guid.NewGuid(),generation,
                Array.AsReadOnly(captured.Files.Select(file=>Path.GetFileName(file.Path)!).ToArray()),
                Array.AsReadOnly(captured.Files.Select(file=>file.Bytes).ToArray()),Phase.Review,shelf,null,null,0);
        }
        Publish();return true;
    }
    internal void ShelfCompleted(Guid exact,int? saved,int? failed)
    {
        lock(gate)
        {
            if(local.Nonce!=exact||!local.ShelfRequested||retired)return;
            local=local with{Revision=++revision,ShelfSaved=saved,ShelfFailed=failed};
        }
        Publish();
    }
    // Called only by the explicit button attached to the exact rendered review.
    internal Task<bool> PrepareAsync(LocalView expected)
    {
        OwnedCacheRootLease.SelectedSource.SelectionSnapshot exact;CancellationTokenSource stop;
        lock(gate)
        {
            if(retired||local.State!=Phase.Review||!ReferenceEquals(expected,local)||selection==null)return Task.FromResult(false);
            exact=selection;selection=null;active=stop=new();Update(Phase.Preparing);
        }
        Publish();
        return Task.Run(()=>Prepare(exact,stop));
    }
    bool Prepare(OwnedCacheRootLease.SelectedSource.SelectionSnapshot exact,CancellationTokenSource stop)
    {
        R.Reservation? reservation=null;R.Creation? creation=null;
        OwnedCacheRootLease? created=null;OwnedCacheRootLease.IngressResult? receipt=null;bool changed=false;
        try
        {
            using var source=OwnedCacheRootLease.SelectedSource.Open(exact,stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            reservation=ledger.Reserve(source.Entries.Select(e=>e.File.Bytes).ToArray())??throw new InvalidDataException("local cache cap");
            stop.Token.ThrowIfCancellationRequested();
            creation=ledger.BeginCreation(reservation)??throw new InvalidDataException("local cache creation");
            created=OwnedCacheRootLease.CreateNew(authorizedParent,ledger);
            var batch=created.TryCreateBatch(creation)??throw new InvalidDataException("local cache batch");
            receipt=created.CopyFromSelection(batch,source,stop.Token);
        }
        catch(OwnedCacheRootLease.SelectedSource.SelectionChanged){changed=true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException or System.Security.SecurityException)
        { }
        finally
        {
            if(reservation!=null)
            {
                if(creation==null)ledger.AbandonUnstarted(reservation);
                else ledger.RetainIncomplete(creation); // succeeds only on uncompleted creation
            }
            lock(gate)
            {
                root=created;result=receipt;
                bool cached=!retired&&!stop.IsCancellationRequested&&receipt?.Owned==true;
                // Any charged ambiguity or a cancelled admitted copy remains
                // preserved; do not silently free capacity or delete paths.
                Update(cached?Phase.Cached:ledger.Usage.Batches!=0?Phase.Retained:
                    retired||stop.IsCancellationRequested?Phase.Cancelled:changed?Phase.ReviewChanged:Phase.Failed);
                active=null;
                if(retired||!cached)created?.Dispose();
                stop.Dispose();
            }
            Publish();
        }
        return Local.State==Phase.Cached;
    }
    internal bool CancelReview(LocalView expected)
    {
        lock(gate)
        {
            if(!ReferenceEquals(expected,local)||local.State is not(Phase.Review or Phase.Preparing or Phase.Cached))return false;
            RetireLocked();
        }
        Publish();return true;
    }
    void RetireLocked()
    {
        selection=null;retired=true;
        if(active!=null){Update(Phase.Stopping);_ = active.CancelAsync();return;} // do not wait on I/O from session event/UI
        root?.Dispose();
        Update(ledger.Usage.Batches==0?Phase.Cancelled:Phase.Retained);
    }
    // Closing an uncharged changed/declined review permits a NEW drop only;
    // never revive the prior displayed selection. Physical session loss and
    // any charged stage remain permanently retired for this candidate owner.
    internal void CloseSurface()
    {
        lock(gate)
        {
            if(retired)return;
            if(active==null&&ledger.Usage.Batches==0)
            {selection=null;Update(Phase.Cancelled);}
            else RetireLocked();
        }
        Publish();
    }
    internal void Retire()
    {lock(gate){if(retired)return;RetireLocked();}Publish();}
    public Task ApproveAsync(SendApproval expected,CancellationToken cancel=default)=>
        Task.FromException(new InvalidOperationException("No verified phone transport available"));
    public Task CancelAsync(long expectedRevision,Guid nonce,DeferredPhoneSendQueue.VerifiedScope exactScope,CancellationToken cancel=default)=>
        Task.FromException(new InvalidOperationException("No approved phone queue"));
    public Task DeclineDraftAsync(long expectedRevision,Guid nonce,Guid view,long routeRevision,CancellationToken cancel=default)
    {
        LocalView exact=Local;
        if(exact.Revision!=expectedRevision||exact.Nonce!=nonce||view!=viewInstance||exact.Generation!=routeRevision||!CancelReview(exact))
            return Task.FromException(new InvalidOperationException("Local review retired"));
        return Task.CompletedTask;
    }
    // Explicit fixture-only diagnostic receipt; not transport/deletion authority.
    internal (OwnedCacheRootLease? Root,OwnedCacheRootLease.IngressResult? Result,R.Capacity Usage) InspectLocal()
    {lock(gate)return(root,result,ledger.Usage);}
    public void Dispose()=>Retire();
}