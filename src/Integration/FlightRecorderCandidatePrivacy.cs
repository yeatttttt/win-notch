#if FLIGHT_RECORDER_CANDIDATE
using System;
using System.Threading;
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
    bool hooksReady,suspended,disposed,allowed;
    internal FlightRecorderCandidatePrivacy(FlightRecorderFeed feed,Func<bool> authoritativeLocalUnlocked)
    {this.feed=feed;this.authoritativeLocalUnlocked=authoritativeLocalUnlocked;}
    bool Verify(){try{return authoritativeLocalUnlocked();}catch(Exception){return false;}}
    void BlockLocked(){generation++;allowed=false;feed.SetPrivacyBlocked(true);}
    internal void InitializeAfterHooks()
    {lock(gate){if(disposed||hooksReady)return;hooksReady=true;}Refresh();}
    void Refresh()
    {
        long exact;
        lock(gate){if(disposed||!hooksReady)return;BlockLocked();if(suspended)return;exact=generation;}
        bool verified=Verify();
        lock(gate){if(disposed||!hooksReady||suspended||generation!=exact)return;allowed=verified;feed.SetPrivacyBlocked(!verified);}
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
    internal void Resume(){lock(gate){if(disposed)return;suspended=false;BlockLocked();}Refresh();}
    internal bool TryAction(long expectedRevision,FlightRecorderFeed.Command command,CancellationToken cancel=default)
    {
        long exact;
        lock(gate)
        {
            if(disposed||!hooksReady||!allowed||suspended||cancel.IsCancellationRequested)return false;
            if(command!=FlightRecorderFeed.Command.Arm)return feed.TryAction(expectedRevision,command);
            exact=generation;
        }
        // Explicit arm requires a fresh authoritative proof, not merely the
        // previous event, but no new query is added to the sampling loop.
        bool verified=Verify();
        lock(gate)
        {
            if(disposed||!hooksReady||!allowed||suspended||generation!=exact||cancel.IsCancellationRequested)return false;
            if(!verified){BlockLocked();return false;}
            return feed.TryAction(expectedRevision,command);
        }
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;BlockLocked();}}
}
#endif
