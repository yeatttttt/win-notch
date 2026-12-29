using System.Linq;
using static WinNotch.Capsule;

namespace WinNotch.Settings;

// Persist section routing separately from the legacy Home/sidebar model so
// switching the experiment off never discards pinned widgets or tab choices.
internal static class SectionNavigation
{
    internal static readonly CompactTab[] Order = [CompactTab.Codex,CompactTab.Player,CompactTab.System,
        CompactTab.Files,CompactTab.Devices,CompactTab.Calendar,CompactTab.Weather,CompactTab.Notifications,
        CompactTab.Tools,CompactTab.Mixer,CompactTab.Brightness];

    internal static bool IsRoute(CompactTab tab) => tab==CompactTab.Clipboard || Order.Contains(tab);
    // Fresh section-first layout hides Notifications by default. Explicit
    // experiment choices (including zero) override the default entirely;
    // legacy sidebar preferences remain untouched.
    internal static int Hidden(Preferences p) => p.SectionHiddenTabs ??
        ((p.HiddenTabs & ~(1<<(int)CompactTab.Player | 1<<(int)CompactTab.Codex)) | (1<<(int)CompactTab.Notifications));

    internal static bool Visible(Preferences p, CompactTab tab, bool? codexInstalled)
    {
        // AI Usage is a generic section even when no adapter is configured.
        // Keep Codex's persisted tab ID; installation still gates its own strip.
        if (!IsRoute(tab)) return false;
        int mask=Hidden(p);
        // Keep the existing file shelf and Tools always reachable; the
        // combined clipboard remains independently configurable.
        return tab is CompactTab.Files or CompactTab.Tools || (mask & (1<<(int)tab))==0;
    }

    internal static CompactTab[] StartupTabs(Preferences p,bool? codexInstalled) =>
        Order.Where(tab=>Visible(p,tab,codexInstalled)).ToArray();

    internal static CompactTab? Resolve(Preferences p,bool? installed,bool quotaReady,bool mediaReady)
    {
        bool Usable(CompactTab tab)=>Visible(p,tab,installed) &&
            (tab!=CompactTab.Codex || quotaReady) && (tab!=CompactTab.Player || mediaReady);
        var chosen=p.StartupSection??p.LastSection;
        if(chosen is CompactTab valid && Usable(valid))return valid;
        foreach(var tab in new[]{CompactTab.Codex,CompactTab.System,CompactTab.Tools})
            if(Usable(tab))return tab;
        return Order.Where(Usable).Cast<CompactTab?>().FirstOrDefault();
    }
}
