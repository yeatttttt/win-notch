#if FLIGHT_RECORDER_CANDIDATE
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinNotch.Integration;

// Candidate-only privacy owner. Existing session/power hooks call immediate
// boundaries; the injected local-unlocked query runs outside the gate and a
// stale result cannot unblock after lock/suspend/exit. No auto-arm on unlock.
internal sealed class FlightRecorderCandidatePrivacy:IDisposable
{
    readonly object gate=new();
    readonly FlightRecorderFeed feed;
    readonly Func<bool> authoritativeLocalUnlocked;
    long generation;
    bool hooksReady,suspended,disposed,allowed,queryActive;
    long? pendingRefresh;
    internal FlightRecorderCandidatePrivacy(FlightRecorderFeed feed,Func<bool> authoritativeLocalUnlocked)
    {this.feed=feed;this.authoritativeLocalUnlocked=authoritativeLocalUnlocked;}
    bool Verify(){try{return authoritativeLocalUnlocked();}catch(Exception){return false;}}
    void BlockLocked(){generation++;pendingRefresh=null;allowed=false;feed.SetPrivacyBlocked(true);}
    // One reserved query across event refresh and explicit Arm. Lock/suspend/
    // exit do not wait for a native query: they revoke its generation and
    // remove any queued refresh. Repeated unlock/resume coalesce to the latest
    // generation; a stalled query never spawns replacement workers.
    internal bool ProofPending {get{lock(gate)return queryActive||pendingRefresh.HasValue;}}
    internal void InitializeAfterHooks()
    {lock(gate){if(disposed||hooksReady)return;hooksReady=true;RefreshLocked();}}
    void Refresh()
    {lock(gate)RefreshLocked();}
    void RefreshLocked()
    {
        if(disposed||!hooksReady)return;
        BlockLocked();
        if(suspended)return;
        pendingRefresh=generation;
        StartRefreshLocked();
    }
    void StartRefreshLocked()
    {
        if(queryActive||!pendingRefresh.HasValue||disposed)return;
        queryActive=true;
        _=Task.Run(RefreshWorker);
    }
    void RefreshWorker()
    {
        while(true)
        {
            long exact;
            lock(gate)
            {
                if(disposed||suspended||!pendingRefresh.HasValue){queryActive=false;return;}
                exact=pendingRefresh.Value;pendingRefresh=null;
            }
            bool verified=Verify();
            lock(gate)
            {
                if(!disposed&&hooksReady&&!suspended&&generation==exact)
                {allowed=verified;feed.SetPrivacyBlocked(!verified);}
                // A later refresh may have arrived while Verify blocked.
                // Keep the reservation until it is consumed or revoked.
                if(disposed||suspended||!pendingRefresh.HasValue){queryActive=false;return;}
            }
        }
    }
    internal void SessionChanged(SessionSwitchReason reason)
    {
        switch(reason)
        {
            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.SessionLogon: Refresh();break;
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.SessionLogoff:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteConnect:
            case SessionSwitchReason.RemoteDisconnect:
                lock(gate){if(!disposed)BlockLocked();}break;
        }
    }
    internal void Suspend(){lock(gate){if(disposed)return;suspended=true;BlockLocked();}}
    internal void Resume(){lock(gate){if(disposed)return;suspended=false;RefreshLocked();}}
    internal bool TryAction(long expectedRevision,FlightRecorderFeed.Command command,CancellationToken cancel=default)
    {
        long exact;
        lock(gate)
        {
            if(disposed||!hooksReady||!allowed||suspended||cancel.IsCancellationRequested)return false;
            if(command!=FlightRecorderFeed.Command.Arm)return feed.TryAction(expectedRevision,command);
            if(queryActive)return false;
            queryActive=true;exact=generation;
        }
        // Explicit arm requires a fresh authoritative proof, not merely the
        // previous event, but no new query is added to the sampling loop.
        try
        {
            bool verified=Verify();
            lock(gate)
            {
                if(disposed||!hooksReady||!allowed||suspended||generation!=exact||cancel.IsCancellationRequested)return false;
                if(!verified){BlockLocked();return false;}
                return feed.TryAction(expectedRevision,command);
            }
        }
        finally
        {
            lock(gate){queryActive=false;StartRefreshLocked();}
        }
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;BlockLocked();}}
}
#endif
