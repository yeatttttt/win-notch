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
    int disposed;
    internal SessionPrivacySubscription(Action<SessionSwitchEventHandler> subscribe,Action<SessionSwitchEventHandler> unsubscribe,
        Action<Action> post,Action<bool> apply)
    {
        this.unsubscribe=unsubscribe;this.post=post;this.apply=apply;
        subscribe(Changed);
    }
    void Changed(object sender,SessionSwitchEventArgs e)
    {
        if(e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)||Volatile.Read(ref disposed)!=0)return;
        bool locked=e.Reason==SessionSwitchReason.SessionLock;
        post(()=>{if(Volatile.Read(ref disposed)==0)apply(locked);});
    }
    public void Dispose()
    {if(Interlocked.Exchange(ref disposed,1)==0)unsubscribe(Changed);}
}