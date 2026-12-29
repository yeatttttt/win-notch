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
                string timePrefix=english?"Resets ":"Сброс ";
                string[] Texts()=>Labels(view).Select(t=>t.Text).ToArray();
                int Timers()=>Labels(view).Count(t=>t.Text.StartsWith("↻ ",StringComparison.Ordinal)&&
                    t.ToolTip is string text&&text.StartsWith(timePrefix,StringComparison.Ordinal));
                Check(!Texts().Contains(orphan)&&Timers()==0,
                    "detached "+(english?"EN":"RU")+" empty provider overview has no unbound reset label or fake timer");
                var reset=DateTimeOffset.Now.AddHours(2);
                var updated=DateTime.Now;
                view.RenderLimits([new(35,300,reset),new(60,10080,null)],updated,false);
                Check(!Texts().Contains(orphan)&&Texts().Contains("35%")&&Texts().Contains("60%")&&Timers()==1,
                    "real individual horizon timer appears only for its reported timestamp");
                view.RenderLimits([new(60,10080,null)],updated,false);
                Check(!Texts().Contains(orphan)&&Timers()==0&&Texts().Contains("60%")&&Texts().Contains("—"),
                    "missing reset and missing primary horizon do not fabricate timing");
                view.RenderLimits([new(35,300,reset),new(60,10080,reset.AddDays(2))],updated,true);
                Check(!Texts().Contains(orphan)&&Timers()==2&&
                    Texts().Contains(english?"Data is stale":"Данные устарели"),
                    "stale snapshot retains two genuine window timers and visible stale warning");
            }
        }
        finally{WinNotch.Ui.Apply(new System.Windows.ResourceDictionary(),prior);}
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
