using WinNotch.Settings;
using System.Windows.Threading;

namespace WinNotch;

public partial class Capsule
{
    Preferences? deferredDictationPreferences;
    bool? deferredDictationGame;
    (bool Visible,bool Animate)? deferredDictationVisibility;
    bool dictationTransitionsQueued;
    internal bool DictationBlocksImplicitClose=>PageOpen&&PageScroll.Content is Voice.VoiceNote{BlocksImplicitClose:true};

    bool AllowDictationNavigation(Action resume,Action? abandon=null)=>
        PageScroll.Content is not Voice.VoiceNote voice||voice.TryLeaveForNavigation(resume,abandon);

    // Automatic policy, refresh and full-screen changes never solicit a destructive
    // confirmation or hide the only Stop action. Remember only the latest policy.
    // Queue after voice stage projection so a confirmed discard can resume the
    // original action first; recheck ownership again before every deferred action.
    void QueueDeferredDictationTransitions()
    {
        if(dictationTransitionsQueued||DictationBlocksImplicitClose||
            (deferredDictationPreferences==null&&deferredDictationGame==null&&deferredDictationVisibility==null))return;
        dictationTransitionsQueued=true;
        Dispatcher.BeginInvoke(()=>
        {
            dictationTransitionsQueued=false;
            if(DictationBlocksImplicitClose)return;
            if(deferredDictationPreferences is {} preferences)Configure(preferences);
            if(deferredDictationGame is bool active)SetGameActive(active);
            if(deferredDictationVisibility is {} visibility)SetDesktopVisibility(visibility.Visible,visibility.Animate);
        },DispatcherPriority.Background);
    }
}
