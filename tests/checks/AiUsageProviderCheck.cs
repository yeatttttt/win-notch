using WinNotch.Integration;

internal static class AiUsageProviderCheck
{
    static void Check(bool passed,string name)
    {
        if(!passed)throw new InvalidOperationException("AI Usage: "+name);
        Console.WriteLine("OK AI Usage "+name);
    }

    internal static void Run()
    {
        var reset=DateTimeOffset.Now.AddMinutes(29);
        var weekly=reset.AddDays(4);
        var updated=DateTime.Now;
        CodexLimits.Window[] raw=[new(31,300,reset),new(83,10080,weekly)];
        var real=AiUsageProviders.CodexSnapshot(true,raw,updated,false);
        Check(real.Status==AiUsageStatus.Ready&&real.Provider.Id==AiUsageProviders.Codex&&
            real.Provider.Capabilities.HasFlag(AiUsageCapability.QuotaWindows)&&real.Windows.SequenceEqual(
                [new AiUsageQuotaWindow(31,300,reset),new AiUsageQuotaWindow(83,10080,weekly)])&&real.Updated==updated&&
            CodexLimits.DisplayWindow(raw)?.Remaining==31,
            "actual 5-hour/weekly Codex windows and legacy display selection preserved");
        var stale=AiUsageProviders.CodexSnapshot(true,raw,updated,true);
        Check(stale.Status==AiUsageStatus.Unavailable&&stale.Windows.SequenceEqual(real.Windows)&&stale.Updated==updated,
            "temporarily failed Codex retains real last-known readings and timestamp, not new fake values");
        Check(AiUsageProviders.CodexSnapshot(false,raw,updated,false) is {Status:AiUsageStatus.NotInstalled,Updated:null} absent&&absent.Windows.Count==0&&
            AiUsageProviders.CodexSnapshot(null,[],null,false).Status==AiUsageStatus.Detecting&&
            AiUsageProviders.CodexSnapshot(true,[],null,false).Status==AiUsageStatus.Loading&&
            AiUsageProviders.CodexSnapshot(true,[],null,true).Status==AiUsageStatus.Unavailable&&
            AiUsageProviders.CodexSnapshot(null,[],null,true).Status==AiUsageStatus.Unavailable,
            "detection, not installed, loading and unavailable are distinct and never fabricate limits");

        using(var feeds=new LiveData())
        {
            // LiveData is never activated: no CLI, accounts, provider credentials
            // or network access. Future providers remain inert even when selected.
            var entries=feeds.AiUsage;
            Check(entries.Select(p=>p.Provider.Id).SequenceEqual([AiUsageProviders.Codex,AiUsageProviders.Claude,AiUsageProviders.Antigravity,AiUsageProviders.Cursor]),
                "stable provider IDs exposed in registry order");
            Check(entries.Skip(1).All(p=>p.Status==AiUsageStatus.NotConfigured&&p.Windows.Count==0&&p.Updated==null&&
                p.Provider.Capabilities==AiUsageCapability.None),"Claude/Antigravity/Cursor honest not-configured, no credentials or synthetic bars");
            var visibility=typeof(LiveData).GetField("limitsVisible",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            feeds.SetAiUsageVisible(AiUsageProviders.Codex,true);
            Check((bool)visibility.GetValue(feeds)!,"real Codex foreground adapter retains source polling switch");
            feeds.SetAiUsageVisible(AiUsageProviders.Claude,true);
            feeds.SetAiUsageVisible(AiUsageProviders.Codex,false);
            Check(!(bool)visibility.GetValue(feeds)!&&feeds.AiUsage[1].Status==AiUsageStatus.NotConfigured,
                "switch to unconfigured provider releases Codex foreground without starting new collection");
            feeds.SetAiUsageVisible(AiUsageProviders.Antigravity,true);
            Check(!(bool)visibility.GetValue(feeds)!,"unconfigured Antigravity does not enable any real collector");
        }

        // Synthetic future implementation, registered through the same
        // interface rather than a Codex-specific switch in the UI/core.
        var first=new Fixture("first",real.Windows);var future=new Fixture("future",real.Windows);
        var bad=new Fixture("unavailable",[]){Fail=true};
        using(var registry=new AiUsageProviderRegistry([first,future,bad]))
        {
            int changes=0;registry.Changed+=()=>changes++;
            registry.SetVisible(first.Descriptor.Id,true);
            registry.SetVisible(future.Descriptor.Id,true);
            registry.SetVisible(first.Descriptor.Id,false);
            registry.SetVisible("unknown",true);
            future.Publish();
            Check(first.Visibility.SequenceEqual([true,false])&&future.Visibility.SequenceEqual([true])&&changes==1,
                "future adapter subscribes independently, old unload/unknown selection cannot cancel it");
            Check(registry.Snapshots[1].Status==AiUsageStatus.Ready&&registry.Snapshots[2].Status==AiUsageStatus.Unavailable&&
                registry.Snapshots[2].Windows.Count==0,"failed provider is isolated from other real snapshots");
        }
        Check(future.Visibility.SequenceEqual([true,false]),"registry disposal releases selected adapter");
        CheckResetPresentation();
        CheckHiddenPresentation();
    }

    // Detached real UI, no activation, no live quota/CLI source. The top
    // header has no shared reset value: resets belong to individual windows.
    static void CheckResetPresentation()
    {
        bool prior=WinNotch.Ui.English;
        try
        {
            foreach(bool english in new[]{false,true})
            {
                WinNotch.Ui.Apply(new System.Windows.ResourceDictionary(),english);
                using var data=new LiveData();
                var view=new WinNotch.Widgets.UsagePage(data,sectionFirst:true);
                string orphan=english?"Reset in":"До сброса";
                string timePrefix=english?"Estimated reset for this window":"Расчётное время сброса этого периода";
                string[] Texts()=>Labels(view).Select(t=>t.Text).ToArray();
                int Timers()=>Labels(view).Count(t=>t.Text.StartsWith("≈ ",StringComparison.Ordinal)&&
                    Equals(t.Tag,"quota-reset-estimate")&&t.ToolTip is string text&&text.StartsWith(timePrefix,StringComparison.Ordinal));
                bool TimerFor(string percent,DateTimeOffset at)=>Labels(view).Count(t=>
                    Equals(t.Tag,"quota-reset-estimate")&&t.ToolTip is string text&&text.Contains(at.ToLocalTime().ToString("dd.MM · HH:mm"),StringComparison.Ordinal)&&
                    t.Parent is System.Windows.Controls.StackPanel row&&row.Children.OfType<System.Windows.Controls.TextBlock>().Any(label=>label.Text==percent))==1;
                Check(!Texts().Contains(orphan)&&Timers()==0,
                    "detached "+(english?"EN":"RU")+" empty provider overview has no unbound reset label or fake timer");
                var reset=DateTimeOffset.Now.AddHours(2);
                var updated=DateTime.Now;
                view.RenderLimits([new(35,300,reset),new(60,10080,null)],updated,false);
                Check(!Texts().Contains(orphan)&&Texts().Contains("35%")&&Texts().Contains("60%")&&Timers()==1&&TimerFor("35%",reset),
                    "real individual horizon timer appears only for its reported timestamp");
                view.RenderLimits([new(60,10080,null)],updated,false);
                Check(!Texts().Contains(orphan)&&Timers()==0&&Texts().Contains("60%")&&Texts().Contains("—"),
                    "missing reset and missing primary horizon do not fabricate timing");
                view.RenderLimits([new(35,300,reset),new(60,10080,reset.AddDays(2))],updated,true);
                Check(!Texts().Contains(orphan)&&Timers()==2&&TimerFor("35%",reset)&&TimerFor("60%",reset.AddDays(2))&&!Labels(view).Any(t=>Equals(t.Tag,"quota-reset-imminent"))&&
                    Texts().Contains(english?"Data is stale":"Данные устарели"),
                    "stale snapshot retains two genuine window timers and visible stale warning");
            }
        }
        finally{WinNotch.Ui.Apply(new System.Windows.ResourceDictionary(),prior);}
    }

    // Real retained Parallel provider route, detached with synthetic lifecycle.
    // PublishLimits is the normal collector's state publication boundary; no
    // active collector, CLI, account, network or actual HWND is activated.
    static void CheckHiddenPresentation()
    {
        const System.Reflection.BindingFlags Hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var folder=System.IO.Directory.CreateTempSubdirectory("WinNotch-usage-hidden-");
        bool prior=WinNotch.Ui.English;
        try
        {
            var shell=new WinNotch.Capsule(folder.FullName,dismissOnOutsideClick:false);
            try
            {
                shell.CapsuleMode=WinNotch.Settings.CapsuleStyle.Notch;
                shell.Feeds.SetCodexInstalled(true);
                shell.Configure(new WinNotch.Settings.Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:true,StartupSection:WinNotch.Capsule.CompactTab.Codex));
                shell.OpenCollapsedSection(WinNotch.Capsule.CompactTab.Codex);
                var view=shell.CurrentWidget as WinNotch.Widgets.UsagePage??throw new InvalidOperationException("fixture did not open real Usage route");
                view.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.LoadedEvent,view));
                shell.Toggle();
                Check(!shell.Expanded&&ReferenceEquals(shell.CurrentWidget,view)&&!view.IsVisible&&System.Windows.PresentationSource.FromVisual(shell)==null,
                    "actual collapse retains the detached provider view without a native HWND");
                var cards=(System.Windows.Controls.Grid)typeof(WinNotch.Widgets.UsagePage).GetField("providerCards",Hidden)!.GetValue(view)!;
                var publish=typeof(LiveData).GetMethod("PublishLimits",Hidden)!;
                var reset=DateTimeOffset.Now.AddHours(2);
                void Publish(int remaining)=>publish.Invoke(shell.Feeds,[new CodexLimits.Window[]{new(remaining,300,reset),new(60,10080,null)}]);
                for(int i=0;i<5;i++)Publish(i);
                int paint=0,geometry=0;
                view.SectionHeightChanged+=()=>paint++;
                view.AmbientGeometryChanged+=()=>geometry++;
                var before=cards.Children.Cast<System.Windows.UIElement>().ToArray();
                var bytes=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<100;i++)Publish(i%100);
                long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
                bool same=before.SequenceEqual(cards.Children.Cast<System.Windows.UIElement>());
                Console.WriteLine($"INFO hidden usage publications=100 paints={paint} geometryEvents={geometry} sameCards={same} currentThreadAllocatedBytes={allocated}");
                Check(shell.Feeds.Limits[0].Remaining==99&&shell.Feeds.AiUsage[0].Windows[0].RemainingPercent==99,
                    "shared provider data and collapsed readings remain authoritative while page is hidden");
                Check(same&&paint==0&&geometry==0,"hidden retained Usage does not rebuild cards or issue geometry callbacks");
                // Real WPF IsVisibleChanged/Loaded call this private admission
                // boundary; detached fixture cannot synthesize HWND visibility.
                var set=typeof(WinNotch.Widgets.UsagePage).GetMethod("SetProviderPresentation",Hidden)!;
                var subscription=typeof(WinNotch.Widgets.UsagePage).GetField("providerRefresh",Hidden)!;
                var visible=typeof(LiveData).GetField("limitsVisible",Hidden)!;
                void Present(bool value)=>set.Invoke(view,[value]);
                bool Has(string value)=>Labels(view).Any(t=>t.Text==value);
                Check(subscription.GetValue(view)==null&&!(bool)visible.GetValue(shell.Feeds)!,
                    "hidden routed Loaded leaves no presentation subscription or foreground polling demand");
                shell.OpenCollapsedSection(WinNotch.Capsule.CompactTab.Codex);
                Check(shell.Expanded&&ReferenceEquals(shell.CurrentWidget,view),"actual explicit AI Usage reopen reuses retained view");
                Present(true);
                var first=(Action)subscription.GetValue(view)!;
                Check(paint==1&&geometry==1&&Has("99%")&&(bool)visible.GetValue(shell.Feeds)!,
                    "visible admission paints exactly one latest authoritative state, foreground demand restored");
                Present(true);
                Check(paint==1&&geometry==1&&ReferenceEquals(first,subscription.GetValue(view)),
                    "repeat visible and load-equivalent admission is idempotent");
                Publish(22);
                Check(paint==2&&geometry==2&&Has("22%")&&!Has("99%"),"active visible provider publication paints exactly once");
                Present(false);shell.Toggle();var retired=cards.Children.Cast<System.Windows.UIElement>().ToArray();
                Publish(77);first();Present(false);
                Check(!shell.Expanded&&subscription.GetValue(view)==null&&!(bool)visible.GetValue(shell.Feeds)!&&
                    paint==2&&geometry==2&&retired.SequenceEqual(cards.Children.Cast<System.Windows.UIElement>()),
                    "hide retires one subscription and late captured callback while hidden cannot paint");
                shell.OpenCollapsedSection(WinNotch.Capsule.CompactTab.Codex);Present(true);
                var second=(Action)subscription.GetValue(view)!;
                Check(paint==3&&geometry==3&&Has("77%")&&!ReferenceEquals(first,second),"second reopen paints latest snapshot once with new presentation version");
                first();
                Check(paint==3&&geometry==3&&Has("77%"),"callback captured before hide stays retired after reopen");
                view.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.UnloadedEvent,view));
                view.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.UnloadedEvent,view));
                Publish(65);second();
                Check(subscription.GetValue(view)==null&&!(bool)visible.GetValue(shell.Feeds)!&&paint==3&&geometry==3&&Has("77%")&&
                    shell.Feeds.AiUsage[0].Windows[0].RemainingPercent==65,
                    "actual routed Unloaded retires demand idempotently; later shared update stays current, retired callbacks do not paint");
                Present(true);var third=(Action)subscription.GetValue(view)!;
                Check(paint==4&&geometry==4&&Has("65%"),"fresh admission after unload still takes latest shared snapshot only");
                shell.Feeds.Dispose();
                Publish(13);
                Check(paint==4&&geometry==4&&Has("65%"),"disposed provider registry no longer relays a late publication to retained view");
                view.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.UnloadedEvent,view));third();
                Check(subscription.GetValue(view)==null&&paint==4&&geometry==4,"unload after provider disposal retires captured presentation callback");
            }
            finally{shell.Close();}
        }
        finally{WinNotch.Ui.Apply(new System.Windows.ResourceDictionary(),prior);folder.Delete();}
    }

    static IEnumerable<System.Windows.Controls.TextBlock> Labels(System.Windows.DependencyObject root)
    {
        if(root is System.Windows.Controls.TextBlock text)yield return text;
        foreach(var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
            foreach(var item in Labels(child))yield return item;
    }
    sealed class Fixture(string id,IReadOnlyList<AiUsageQuotaWindow> windows):IAiUsageProviderAdapter
    {
        public AiUsageProviderDescriptor Descriptor{get;}=new(id,id,AiUsageCapability.QuotaWindows);
        internal bool Fail;
        internal List<bool> Visibility{get;}=[];
        public AiUsageProviderState Snapshot()=>Fail?throw new InvalidOperationException("Synthetic failure"):
            new(Descriptor,AiUsageStatus.Ready,windows,DateTime.Now);
        public event Action? Changed;
        public void SetVisible(bool visible)=>Visibility.Add(visible);
        internal void Publish()=>Changed?.Invoke();
    }
}
