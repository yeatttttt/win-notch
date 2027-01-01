using System.Collections.Concurrent;
using R=WinNotch.Integration.Connect.OwnedCacheReservation;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using W=WinNotch.Integration.Connect.PhoneSendProtocol;
using M=WinNotch.Integration.Connect.DeferredFileManifest;

static class OwnedCacheReservationChecks
{
    internal static void Run(Action<bool,string> check)
    {
        static M.Manifest Manifest(Guid batch,M.StageKind kind,params long[] sizes)
        {
            // Lexical synthetic namespace, no path is opened or created.
            string root=@"C:\synthetic-cache\"+batch.ToString("N");
            var paths=sizes.Select((_,i)=>root+"\\sample-"+i+".bin").ToArray();
            var rootId=new M.FileIdentity(1,1,1);
            return M.Create(batch,kind,root,paths,p=>
            {
                int i=Array.IndexOf(paths,p);
                return new M.Facts(batch,kind,root,p,true,true,true,true,true,1,rootId,
                    new M.FileIdentity(1,(ulong)i+2,1),sizes[i],new string('A',64));
            });
        }
        var budget=new R();
        check(budget.Reserve(null)==null&&budget.Reserve([])==null&&budget.Reserve(new long[W.MaximumFiles+1])==null,"cache reservation bounded item count");
        check(budget.Reserve([-1])==null&&budget.Reserve([W.MaximumFileBytes+1])==null&&budget.Reserve([W.MaximumFileBytes,W.MaximumFileBytes,1])==null,
            "cache reservation bounds per-file and aggregate lengths before create");
        check(budget.Usage==new R.Capacity(0,0),"invalid reservation has no charge");
        long[] sizes=[7,0];var reserved=budget.Reserve(sizes)!;sizes[0]=500;
        check(reserved.FileBytes.SequenceEqual(new long[]{7,0})&&budget.Usage==new R.Capacity(1,7)&&budget.Inspect(reserved)?.State==R.Phase.Reserved,
            "exact immutable intended lengths charged before creation");
        var foreign=new R();var forged=new R.Reservation([7,0],7);
        check(foreign.BeginCreation(reserved)==null&&foreign.Inspect(reserved)==null&&budget.BeginCreation(forged)==null&&
              !budget.AbandonUnstarted(forged)&&budget.BeginCleanup(reserved,null)==null,"foreign reservation, forge and unstarted cleanup denied");
        var creating=budget.BeginCreation(reserved)!;
        check(creating!=null&&budget.BeginCreation(reserved)==null&&!budget.AbandonUnstarted(reserved)&&budget.BeginCleanup(reserved,null)==null,
            "begin once; no cancellation or cleanup while creation active");
        var manifest=Manifest(reserved.BatchId,M.StageKind.ProtectedCache,7,0);
        check(!budget.BindCreated(new R.Creation(reserved),manifest)&&!foreign.BindCreated(creating!,manifest)&&!budget.RetainIncomplete(new R.Creation(reserved)),
            "creation callback must be reference exact and owner-bound");
        check(budget.BindCreated(creating!,manifest)&&budget.Inspect(reserved)?.State==R.Phase.Owned&&budget.Usage==new R.Capacity(1,7)&&
            !budget.BindCreated(creating!,manifest)&&!budget.RetainIncomplete(creating!),"exact created manifest binds once without decreasing charge");
        var equalCopy=Manifest(reserved.BatchId,M.StageKind.ProtectedCache,7,0);
        check(equalCopy.Digest==manifest.Digest&&budget.BeginCleanup(reserved,equalCopy)==null&&budget.BeginCleanup(reserved,null)==null,
            "even identical digest cannot stand in for exact owned manifest");
        var cleanup=budget.BeginCleanup(reserved,manifest)!;
        check(cleanup!=null&&budget.BeginCleanup(reserved,manifest)==null&&!budget.AbandonUnstarted(reserved)&&
              !budget.CompleteCleanup(new R.Cleanup(reserved,manifest),R.CleanupOutcome.ExactCacheAbsent)&&
              !foreign.CompleteCleanup(cleanup!,R.CleanupOutcome.ExactCacheAbsent),"cleanup one-shot exact ticket, no forged or cross-owner release");
        check(!budget.CompleteCleanup(cleanup!,R.CleanupOutcome.Ambiguous)&&budget.Inspect(reserved)?.State==R.Phase.Retained&&
              budget.Usage==new R.Capacity(1,7)&&!budget.CompleteCleanup(cleanup!,R.CleanupOutcome.ExactCacheAbsent),
              "ambiguous cleanup retains full charge and invalidates ticket");
        var retry=budget.BeginCleanup(reserved,manifest)!;
        check(retry!=null&&!ReferenceEquals(cleanup,retry)&&!budget.CompleteCleanup(cleanup!,R.CleanupOutcome.ExactCacheAbsent)&&
              !budget.CompleteCleanup(retry!,(R.CleanupOutcome)99)&&budget.Usage==new R.Capacity(1,7),"invalid/late cleanup evidence stays retained");
        var last=budget.BeginCleanup(reserved,manifest)!;
        check(budget.CompleteCleanup(last,R.CleanupOutcome.ExactCacheAbsent)&&budget.Usage==new R.Capacity(0,0)&&
            budget.Inspect(reserved)==null&&!budget.CompleteCleanup(last,R.CleanupOutcome.ExactCacheAbsent),"exact reported absence releases once; stale ticket cannot replay");
        var replacement=budget.Reserve([7,0])!;
        check(replacement.BatchId!=reserved.BatchId&&!budget.AbandonUnstarted(reserved)&&budget.AbandonUnstarted(replacement)&&
             !budget.AbandonUnstarted(replacement)&&budget.Usage==new R.Capacity(0,0),"replacement never inherits reservation or cleanup");

        foreach(var wrong in new Func<R.Reservation,M.Manifest?>[]{
            _=>null,
            r=>Manifest(Guid.NewGuid(),M.StageKind.ProtectedCache,3,4),
            r=>Manifest(r.BatchId,M.StageKind.Shelf,3,4),
            r=>Manifest(r.BatchId,M.StageKind.ProtectedCache,7),
            r=>Manifest(r.BatchId,M.StageKind.ProtectedCache,4,3),
            r=>Manifest(r.BatchId,M.StageKind.ProtectedCache,3,5)})
        {
            var owner=budget.Reserve([3,4])!;var admission=budget.BeginCreation(owner)!;
            check(!budget.BindCreated(admission,wrong(owner))&&budget.Inspect(owner)?.State==R.Phase.Retained&&budget.Usage==new R.Capacity(1,7),
                "malformed/mismatched held manifest retains bounded allocation");
            check(!budget.BindCreated(admission,Manifest(owner.BatchId,M.StageKind.ProtectedCache,3,4))&&budget.BeginCreation(owner)==null&&
                budget.BeginCleanup(owner,Manifest(owner.BatchId,M.StageKind.ProtectedCache,3,4))==null&&!budget.AbandonUnstarted(owner),
                "mismatch cannot restart/adopt/uncharge stage");
            var ticket=budget.BeginCleanup(owner,null)!;
            check(ticket!=null&&budget.CompleteCleanup(ticket!,R.CleanupOutcome.ExactCacheAbsent)&&budget.Usage==new R.Capacity(0,0),
                "unbound partial cleanup needs separate explicit exact-batch absence report");
        }

        // Charge partial/failed/no-ack creation even when no manifest exists.
        var full=budget.Reserve([W.MaximumFileBytes,W.MaximumFileBytes])!;
        var started=budget.BeginCreation(full)!;
        check(budget.Reserve([1])==null&&budget.RetainIncomplete(started)&&!budget.RetainIncomplete(started)&&
              budget.Usage==new R.Capacity(1,Q.MaximumCachedBytes)&&budget.Reserve([1])==null,"partial stage retains all pre-create cap");
        var held=budget.BeginCleanup(full,null)!;
        check(!budget.CompleteCleanup(held,R.CleanupOutcome.Ambiguous)&&budget.Reserve([1])==null&&budget.Inspect(full)?.State==R.Phase.Retained,
              "uncertain partial cleanup does not reclaim capacity");
        var explicitAgain=budget.BeginCleanup(full,null)!;
        check(budget.CompleteCleanup(explicitAgain,R.CleanupOutcome.ExactCacheAbsent)&&budget.Usage==new R.Capacity(0,0),"explicit confirmed absence releases held charge");

        // Exact session/root creation authority: active native work keeps
        // the ledger in Creating until its one-shot completion.
        var rootBudget=new R();var rootReserved=rootBudget.Reserve([3])!;var creatingRoot=rootBudget.BeginCreation(rootReserved)!;
        var session=rootBudget.TryClaimNativeSession()!;
        check(session!=null&&rootBudget.TryClaimNativeSession()==null&&rootBudget.TryClaimNativeRoot(new R.NativeSessionClaim(),creatingRoot)==null,
            "one exact native session authority per volatile owner");
        var rootClaim=rootBudget.TryClaimNativeRoot(session!,creatingRoot)!;
        check(rootClaim!=null&&rootBudget.TryClaimNativeRoot(session!,creatingRoot)==null&&
            !rootBudget.BindCreated(creatingRoot,Manifest(rootReserved.BatchId,M.StageKind.ProtectedCache,3))&&
            !rootBudget.RetainIncomplete(creatingRoot)&&rootBudget.BeginCleanup(rootReserved,null)==null&&!rootBudget.IsNativeCreationCurrent(session!,creatingRoot),
            "active native creation claim blocks all accounting completion and retry");
        check(!rootBudget.CompleteNativeRootClaim(new R.NativeRootClaim(creatingRoot),true)&&
            rootBudget.CompleteNativeRootClaim(rootClaim!,true)&&!rootBudget.CompleteNativeRootClaim(rootClaim!,true)&&
            rootBudget.TryClaimNativeRoot(session!,creatingRoot)==null&&rootBudget.IsNativeCreationCurrent(session!,creatingRoot)&&
            !rootBudget.BindCreated(creatingRoot,Manifest(rootReserved.BatchId,M.StageKind.ProtectedCache,3)),"native root result exact one-shot, no bypass of actual writer");
        check(rootBudget.RetainIncomplete(creatingRoot)&&!rootBudget.IsNativeCreationCurrent(session!,creatingRoot)&&rootBudget.Usage==new R.Capacity(1,3),"successful native root without manifest retains charge on incomplete creation");
        check(rootBudget.CompleteCleanup(rootBudget.BeginCleanup(rootReserved,null)!,R.CleanupOutcome.ExactCacheAbsent),"explicit trusted absent outcome for generated pure failure");
        var failing=rootBudget.Reserve([4])!;var failedCreation=rootBudget.BeginCreation(failing)!;var failedRoot=rootBudget.TryClaimNativeRoot(session!,failedCreation)!;
        check(rootBudget.CompleteNativeRootClaim(failedRoot,false)&&rootBudget.Inspect(failing)?.State==R.Phase.Retained&&
            rootBudget.Usage==new R.Capacity(1,4)&&rootBudget.TryClaimNativeRoot(session!,failedCreation)==null&&
            !rootBudget.BindCreated(failedCreation,Manifest(failing.BatchId,M.StageKind.ProtectedCache,4)),
            "ambiguous native root creation retains full bytes and cannot adopt/retry");
        var ingressOwner=rootBudget.Reserve([5])!;var ingressCreation=rootBudget.BeginCreation(ingressOwner)!;
        var ingressRoot=rootBudget.TryClaimNativeRoot(session!,ingressCreation)!;
        check(rootBudget.CompleteNativeRootClaim(ingressRoot,true),"native root ready for exact writer");
        var ingressClaim=rootBudget.TryClaimNativeIngress(session!,ingressCreation)!;
        check(ingressClaim!=null&&rootBudget.TryClaimNativeIngress(session!,ingressCreation)==null&&
            !rootBudget.IsNativeCreationCurrent(session!,ingressCreation)&&!rootBudget.RetainIncomplete(ingressCreation)&&
            !rootBudget.BindCreated(ingressCreation,Manifest(ingressOwner.BatchId,M.StageKind.ProtectedCache,5))&&rootBudget.BeginCleanup(ingressOwner,null)==null,
            "active ingress serializes accounting and native writer replay");
        var ingressManifest=Manifest(ingressOwner.BatchId,M.StageKind.ProtectedCache,5);
        check(!rootBudget.CompleteNativeIngress(new R.NativeIngressClaim(ingressCreation),ingressManifest)&&
            rootBudget.CompleteNativeIngress(ingressClaim!,ingressManifest)&&rootBudget.Inspect(ingressOwner)?.State==R.Phase.Owned&&
            !rootBudget.CompleteNativeIngress(ingressClaim!,ingressManifest),"exact ingress completion binds once");
        var partialOwner=rootBudget.Reserve([6])!;var partialCreating=rootBudget.BeginCreation(partialOwner)!;
        check(rootBudget.CompleteNativeRootClaim(rootBudget.TryClaimNativeRoot(session!,partialCreating)!,true),"partial test root claim");
        var partialIngress=rootBudget.TryClaimNativeIngress(session!,partialCreating)!;
        check(!rootBudget.CompleteNativeIngress(partialIngress,null)&&rootBudget.Inspect(partialOwner)?.State==R.Phase.Retained&&
            !rootBudget.RetainIncomplete(partialCreating)&&rootBudget.Usage.Bytes==15,"partial writer retains full reservation");
        // Simultaneous reservations, including zero-byte entries, share one
        // exact process owner. No filesystem, actual transfer or scheduler.
        var reservations=new ConcurrentBag<R.Reservation>();
        Parallel.For(0,64,_=>{if(budget.Reserve([32L*1024*1024]) is {} r)reservations.Add(r);});
        check(reservations.Count==4&&budget.Usage==new R.Capacity(4,Q.MaximumCachedBytes),"concurrent reservations cannot overbook bytes");
        Parallel.For(0,64,_=>{if(budget.Reserve([0]) is {} r)reservations.Add(r);});
        check(reservations.Count==Q.MaximumEntries&&budget.Usage==new R.Capacity(Q.MaximumEntries,Q.MaximumCachedBytes)&&budget.Reserve([0])==null,
            "zero-byte concurrent reservations still obey finite stage cap");
        Parallel.ForEach(reservations,r=>{if(!budget.AbandonUnstarted(r))throw new Exception("unstarted cancellation lost");});
        check(budget.Usage==new R.Capacity(0,0),"independent reservations release only their charge");

        // Deterministic simultaneous admission/cancel races: exactly one gate winner.
        for(int i=0;i<32;i++)
        {
            var owner=budget.Reserve([1])!;R.Creation? winner=null;bool abandoned=false;
            Parallel.Invoke(()=>winner=budget.BeginCreation(owner),()=>abandoned=budget.AbandonUnstarted(owner));
            check((winner!=null)^abandoned,"begin-vs-abandon serialized");
            if(winner!=null)
            {
                check(!budget.AbandonUnstarted(owner)&&budget.RetainIncomplete(winner)&&budget.Usage==new R.Capacity(1,1),"begun create retains charge after failed cancel");
                var tickets=new ConcurrentBag<R.Cleanup>();
                Parallel.For(0,8,_=>{if(budget.BeginCleanup(owner,null) is {} t)tickets.Add(t);});
                check(tickets.Count==1,"one concurrent cleanup claim");
                int completions=0;var exact=tickets.Single();
                Parallel.For(0,8,_=>{if(budget.CompleteCleanup(exact,R.CleanupOutcome.ExactCacheAbsent))Interlocked.Increment(ref completions);});
                check(completions==1,"one concurrent completion releases charge");
            }
            else
            {
                check(!budget.AbandonUnstarted(owner)&&budget.Inspect(owner)==null,"abandon winner removes only never-started reservation");
                check(budget.BeginCreation(owner)==null&&budget.BeginCleanup(owner,null)==null,"abandoned reservation cannot begin or claim cleanup");
                check(!budget.CompleteCleanup(new R.Cleanup(owner,null),R.CleanupOutcome.ExactCacheAbsent),"abandoned reservation cannot report cleanup");
            }
            check(budget.Usage==new R.Capacity(0,0),"race ends without double release or leak");
        }
    }
}
