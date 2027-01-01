using WinNotch.Settings;
using System.Windows.Threading;

namespace WinNotch;

public partial class Capsule
{
    Preferences? deferredDictationPreferences;
    bool? deferredDictationGame;
    (bool Visible,bool Animate)? deferredDictationVisibility;
    bool dictationTransitionsQueued;
    internal FrameworkElement? ActiveUtilityView=>PageOpen?PageScroll.Content as FrameworkElement:Expanded&&SelectedTab==CompactTab.Tools?tools?.ActivePinnedView:null;
    internal Voice.VoiceNote? ActiveDictationView=>ActiveUtilityView as Voice.VoiceNote;
    internal bool DictationBlocksImplicitClose=>ActiveDictationView?.BlocksImplicitClose==true;

    internal bool MonitorBlocksNavigation=>PageOpen&&PageScroll.Content is Widgets.ParallelMonitorLayout{BlocksNavigation:true};
    internal bool WeatherCitySaving=>Expanded&&!PageOpen&&CurrentWidget is Widgets.WeatherPage{CitySaving:true};
    bool ConnectChoosingPath=>PageOpen&&PageScroll.Content is Widgets.ParallelConnectReceivePage{IsChoosingPath:true};
    bool ProtectedPageBlocksImplicitClose=>ConnectChoosingPath||WeatherCitySaving||DictationBlocksImplicitClose||MonitorBlocksNavigation||PageScroll.Content is Options{BlocksNavigation:true};
    bool AllowDictationNavigation(Action resume,Action? abandon=null)
    {
        // A monitor preview transaction must retain the actual recovery controls
        // until its authoritative terminal result. Navigation never means Keep.
        if(ConnectChoosingPath||MonitorBlocksNavigation||WeatherCitySaving){abandon?.Invoke();return false;}
        return ActiveDictationView is not {} voice||voice.TryLeaveForNavigation(resume,abandon);
    }

    // Automatic policy, refresh and full-screen changes never solicit a destructive
    // confirmation or hide the only Stop action. Remember only the latest policy.
    // Queue after voice stage projection so a confirmed discard can resume the
    // original action first; recheck ownership again before every deferred action.
    void QueueDeferredDictationTransitions()
    {
        if(dictationTransitionsQueued||ProtectedPageBlocksImplicitClose||
            (deferredDictationPreferences==null&&deferredDictationGame==null&&deferredDictationVisibility==null))return;
        dictationTransitionsQueued=true;
        Dispatcher.BeginInvoke(()=>
        {
            dictationTransitionsQueued=false;
            if(ProtectedPageBlocksImplicitClose)return;
            if(deferredDictationPreferences is {} preferences)Configure(preferences);
            if(deferredDictationGame is bool active)SetGameActive(active);
            if(deferredDictationVisibility is {} visibility)SetDesktopVisibility(visibility.Visible,visibility.Animate);
        },DispatcherPriority.Background);
    }
}
