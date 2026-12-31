using Microsoft.Win32;
using System.Threading;

namespace WinNotch.Windowing;

// Desktop owns the actual Windows session subscription; fixtures inject
// only its event boundary/dispatcher. Never query or change session state.
internal sealed class SessionPrivacySubscription:IDisposable
{
    readonly Action<SessionSwitchEventHandler> unsubscribe;
    readonly Action<Action> post;
    readonly Action<bool> apply;
    readonly Action<SessionSwitchReason>? immediateCandidate;
    int disposed;
    internal SessionPrivacySubscription(Action<SessionSwitchEventHandler> subscribe,Action<SessionSwitchEventHandler> unsubscribe,
        Action<Action> post,Action<bool> apply,Action<SessionSwitchReason>? immediateCandidate=null)
    {
        this.unsubscribe=unsubscribe;this.post=post;this.apply=apply;this.immediateCandidate=immediateCandidate;
        subscribe(Changed);
    }
    void Changed(object sender,SessionSwitchEventArgs e)
    {
        if(Volatile.Read(ref disposed)!=0)return;
        // Candidate clears its RAM generation on the existing event thread
        // before any queued dispatcher update can republish a stale result.
        immediateCandidate?.Invoke(e.Reason);
        if(e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))return;
        bool locked=e.Reason==SessionSwitchReason.SessionLock;
        post(()=>{if(Volatile.Read(ref disposed)==0)apply(locked);});
    }
    public void Dispose()
    {if(Interlocked.Exchange(ref disposed,1)==0)unsubscribe(Changed);}
}