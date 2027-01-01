using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using MenuItem=System.Windows.Controls.MenuItem;
using CheckBox=System.Windows.Controls.CheckBox;
using DockPosition=WinNotch.Settings.DockPosition;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Voice;
using WinNotch.Widgets;
using WinNotch.Windowing;
using static WinNotch.Capsule;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;

internal static class NavigationModeCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(Capsule shell,string name)=>(T)typeof(Capsule).GetField(name,Hidden)!.GetValue(shell)!;
    static void Check(bool success,string label)
    { if(!success)throw new InvalidOperationException("navigation mode: "+label);Console.WriteLine("OK navigation mode "+label); }
    static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    static Button Nav(Capsule shell,CompactTab tab)=>Field<Button[]>(shell,"compactButtons")[(int)tab];
    static void Invoke(Button button)
    {
        Check(button.Focusable&&button.IsTabStop&&button.IsEnabled&&!string.IsNullOrEmpty(AutomationProperties.GetName(button)),
            "keyboard-accessible actual route has name and hit target");
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        Idle();
    }
    static void ClickRoute(Capsule shell,CompactTab tab)
    {
        var button=Nav(shell,tab);
        Check(button!=null,"current header owns "+tab);
        if(button!.Visibility==Visibility.Visible){Click(button);return;}
        var menu=Field<Button>(shell,"compactOverflow")?.ContextMenu;
        var item=menu?.Items.OfType<MenuItem>().SingleOrDefault(i=>Equals(i.Tag,tab));
        Check(item!=null&&item.Focusable&&item.IsEnabled,"actual overflow owns "+tab);
        item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
    }
    static void Header(Capsule shell,bool sections)
    {
        var buttons=Field<Button[]>(shell,"compactButtons");
        var panel=Field<System.Windows.Controls.Panel>(shell,"compactTabs");
        var expected=sections?SectionNavigation.Order:new[]{CompactTab.Home,CompactTab.Player,CompactTab.System,CompactTab.Files,
            CompactTab.Devices,CompactTab.Calendar,CompactTab.Weather,CompactTab.Notifications,CompactTab.Codex,CompactTab.Tools,CompactTab.Mixer,CompactTab.Brightness};
        Check(shell.CompactMode&&shell.SectionFirstMode==sections&&Field<Grid>(shell,"compactHeader")!=null&&
            expected.All(t=>buttons[(int)t]!=null&&panel.Children.Contains(buttons[(int)t]))&&
            Enum.GetValues<CompactTab>().Where(t=>!expected.Contains(t)).All(t=>buttons[(int)t]==null),
            "header generation has exactly the active route set without orphan slots");
    }
    static void Routes(Capsule shell,bool sections)
    {
        Header(shell,sections);
        var routes=(sections?SectionNavigation.Order:new[]{CompactTab.Home,CompactTab.Player,CompactTab.System,CompactTab.Files,
            CompactTab.Devices,CompactTab.Calendar,CompactTab.Weather,CompactTab.Notifications,CompactTab.Codex,CompactTab.Tools,CompactTab.Mixer,CompactTab.Brightness});
        foreach(var route in routes)
        {
            ClickRoute(shell,route);
            var view=shell.CurrentWidget;
            bool expected=route switch
            {
                CompactTab.Home=>view is Home,
                CompactTab.Codex=>view is UsagePage,
                CompactTab.Player=>view is Viewbox box&&ReferenceEquals(box.Child,shell.Player),
                CompactTab.System=>view is PerformancePage,
                CompactTab.Files=>view is TransferPage,
                CompactTab.Devices=>view is ScrollViewer{Content:Batteries},
                CompactTab.Calendar=>view is AgendaPage,
                CompactTab.Weather=>view is WeatherPage,
                CompactTab.Notifications=>view is InboxPage,
                CompactTab.Tools=>view is ToolsPanel,
                CompactTab.Mixer=>view is SoundAndDisplay,
                CompactTab.Brightness=>view is ScrollViewer{Content:BrightnessPanel},
                _=>false
            };
            Check(shell.SelectedTab==route&&expected,"actual direct route mounts "+route);
        }
    }

    static void Idle()
    {
        var frame=new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void Await(Task task)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&clock.Elapsed<TimeSpan.FromSeconds(8)){Idle();Thread.Sleep(1);}
        if(!task.IsCompleted)throw new TimeoutException("navigation fixture timed out");
        task.GetAwaiter().GetResult();
    }

    internal static void Run()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-navigation-mode-fixture-");
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            foreach(bool en in new[]{false,true})
            {
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try{Run(shell,en,folder.FullName);}
                finally{shell.Close();}
            }
        }
        finally{SynchronizationContext.SetSynchronizationContext(prior);folder.Delete(true);}
    }

    static void Run(Capsule shell,bool en,string folder)
    {
        var runtime=new Preferences(SectionFirst:true,Compact:true,SectionHiddenTabs:0,HiddenTabs:0,
            ShowPlayerTab:true,ShowCodexTab:true,AutoClipboard:false,English:en,City:"",Accent:6);
        var durable=runtime;
        int writes=0,applies=0;
        Options view=null!;
        void Open(Options.ReopenState? carry=null)
        {
            var baseline=runtime;
            var options=new Options(baseline,shell.Feeds,startupReader:()=>Task.FromResult(false),
                persist:(desired,before,startup)=>{if(startup!=null)throw new InvalidOperationException("unexpected registry write");writes++;durable=Preferences.MergeOptions(durable,before,desired);return Task.CompletedTask;},
                autoApply:baseline.SectionFirst,
                checkedPersist:(desired,before)=>{writes++;durable=Preferences.MergeOptions(durable,before,desired);return Task.FromResult(durable);},
                startupPersist:(_,_)=>throw new InvalidOperationException("unexpected registry write"),
                checkedRead:()=>Task.FromResult(durable),
                vaultReader:()=>Task.FromResult(new ObsidianNotes.VaultSettingSnapshot(Path.Combine(folder,"fixture-vault.txt"),"",null)),
                vaultPersist:(_,_)=>throw new InvalidOperationException("unexpected vault write"),
                cityReader:()=>Task.FromResult(durable.City),
                cityPersist:(_,_)=>throw new InvalidOperationException("unexpected forecast write"));
            view=options;
            options.Cancelled+=shell.ClosePage;
            options.Saved+=desired=>{applies++;runtime=Preferences.MergeOptions(runtime,baseline,desired);shell.ClosePage();shell.Configure(runtime);};
            // Same actual callback order as Core.OpenSettings for a live editor.
            options.Applied+=(before,desired)=>
            {
                applies++;
                var state=options.CaptureReopenState();
                runtime=Preferences.MergeOptions(runtime,before,desired);
                shell.Configure(runtime);
                if(!ReferenceEquals(shell.PageScroll.Content,options)&&shell.Expanded)Open(state);
            };
            if(carry!=null)options.RestoreReopenState(carry);
            Await(options.ReadStartupAsync());
            shell.OpenPage(Ui.Pick("Настройки","Settings"),options);
        }
        void Settings()=>Open();
        shell.SettingsRequested+=Settings;
        shell.CapsuleMode=CapsuleStyle.Notch;
        shell.Feeds.SetCodexInstalled(true); // synthetic availability, never a CLI request
        shell.Configure(runtime);
        shell.Toggle();
        shell.ShowCompactTab(CompactTab.Player,false,remember:false);
        var retiredMenu=Field<Button>(shell,"compactOverflow").ContextMenu.Items.OfType<MenuItem>().FirstOrDefault();
        shell.ShowCompactTab(CompactTab.System,false,remember:false);
        var retiredAi=Nav(shell,CompactTab.Codex);
        var retiredGear=Field<Button>(shell,"compactSettings");
        Click(retiredGear);
        Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,view)&&view.AutoApplyEnabled,"actual Settings button mounts inline editor");
        view.SelectCategory(Options.Category.Appearance);
        view.SectionFirstMode.IsChecked=false;
        Check(view.HasExplicitChanges&&!view.HasOrdinaryChanges,"actual checkbox requires explicit Apply");
        var task=view.SaveDraftAsync();Await(task);
        Console.WriteLine("INFO navigation mode explicit Apply returned "+task.Result);
        if(shell.PageOpen)shell.ClosePage();
        // Reproduces the user's actual next Button.Click following a caught
        // runtime Apply error. On the old source this throws in
        // RefreshCompactNavigation because the legacy Home slot is null.
        Click(Nav(shell,CompactTab.Codex));
        Check(task.Result&&writes==1&&applies==1&&!runtime.SectionFirst&&!shell.SectionFirstMode&&
            shell.SelectedTab==CompactTab.Codex&&shell.CurrentWidget is UsagePage,
            "explicit opt-out then actual AI navigation succeeds");
        Header(shell,false);
        ClickRoute(shell,CompactTab.Home);
        var beforeDiscard=applies;
        Click(retiredAi);Click(retiredGear);
        retiredMenu?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,retiredMenu));
        Check(shell.SelectedTab==CompactTab.Home&&!shell.PageOpen&&applies==beforeDiscard,
            "retired header and overflow callbacks cannot act on replacement workspace");
        Routes(shell,false);
        // Actual keyboard/automation Invoke uses Button's own routed action,
        // not a call to ShowCompactTab or a live keyboard/desktop.
        Invoke(Nav(shell,CompactTab.Home));
        Check(shell.SelectedTab==CompactTab.Home,"legacy Home keyboard route remains functional");

        void Gear()=>Click(Field<Button>(shell,"compactSettings"));
        void CloseEditor(){if(shell.PageOpen)shell.ClosePage();Check(!shell.PageOpen,"actual completed Settings can close");}
        void Apply()
        {
            int before=writes;
            var save=view.SaveDraftAsync();Await(save);
            Check(save.Result&&writes==before+1,"explicit settings transition commits once and applies successfully");
            CloseEditor();
        }
        // Roll back both old flags, then reopen through the actual legacy Tools
        // Settings control. No forced Home header remains attached.
        Gear();view.Compact.IsChecked=false;Apply();
        Check(!runtime.SectionFirst&&!runtime.Compact&&!shell.CompactMode&&shell.Expanded&&
            Field<Grid>(shell,"compactHeader")==null&&Field<Button[]>(shell,"compactButtons").All(b=>b==null),
            "both legacy toggles OFF retires compact header without freezing");
        shell.ShowWorkspaceTab(false);Click(shell.Tools.SettingsButton);
        Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,view),"legacy workspace actual Settings still opens");
        view.SectionFirstMode.IsChecked=true;Apply();
        Header(shell,true);Routes(shell,true);

        // A direct opt-out from the inline section-first editor with BOTH
        // switches false exercises the original failing teardown path again.
        Gear();view.SectionFirstMode.IsChecked=false;view.Compact.IsChecked=false;Apply();
        Check(!runtime.SectionFirst&&!runtime.Compact&&!shell.CompactMode&&
            Field<Button[]>(shell,"compactButtons").All(b=>b==null)&&!shell.PageOpen,
            "inline explicit opt-out to both flags OFF leaves no stale tab workspace");
        shell.ShowWorkspaceTab(false);Click(shell.Tools.SettingsButton);
        view.SectionFirstMode.IsChecked=true;Apply();
        Header(shell,true);

        // Actual hidden tab edit rebuilds route availability while keeping
        // the inline settings transaction, then the new header remains usable.
        ClickRoute(shell,CompactTab.Codex);var hiddenAi=Nav(shell,CompactTab.Codex);
        Gear();view.SelectCategory(Options.Category.Sections);
        view.TabChoices.Children.OfType<CheckBox>().Single(b=>Equals(b.Tag,1<<(int)CompactTab.Codex)).IsChecked=false;
        var hide=view.FlushAutosaveAsync();Await(hide);
        Check(hide.Result&&runtime.SectionHiddenTabs==(1<<(int)CompactTab.Codex),"actual hidden-tab autosave rebuilt availability");
        CloseEditor();Header(shell,true);
        Check(Nav(shell,CompactTab.Codex).Visibility==Visibility.Collapsed&&shell.SelectedTab!=CompactTab.Codex,"hidden current tab falls back to actual visible route");
        var fallback=shell.SelectedTab;Click(hiddenAi);
        Check(shell.SelectedTab==fallback,"retired previously visible hidden route cannot navigate");
        Gear();view.SelectCategory(Options.Category.Sections);
        view.TabChoices.Children.OfType<CheckBox>().Single(b=>Equals(b.Tag,1<<(int)CompactTab.Codex)).IsChecked=true;
        var show=view.FlushAutosaveAsync();Await(show);
        Check(show.Result&&runtime.SectionHiddenTabs==0,"actual re-enabled tab persisted independently");
        CloseEditor();shell.ShowCompactTab(CompactTab.System,false,remember:false);
        Invoke(Nav(shell,CompactTab.Codex));
        Check(shell.SelectedTab==CompactTab.Codex&&shell.CurrentWidget is UsagePage,"new AI keyboard route remains functional after rebuild");

        // WPF/LiveData callbacks during Configure are synchronous. A stale
        // click and a newer reentrant setting cannot resurrect old header.
        shell.ShowCompactTab(CompactTab.System,false,remember:false);
        var retiredWeather=Nav(shell,CompactTab.Weather);
        var first=runtime with{English=!runtime.English};
        var latest=first with{Accent=runtime.Accent==4?3:4};
        bool reentered=false;
        void Changed()
        {
            if(reentered)return;reentered=true;
            Click(retiredWeather);
            shell.Configure(latest);
        }
        shell.Feeds.Changed+=Changed;
        shell.Configure(first);
        shell.Feeds.Changed-=Changed;
        runtime=latest;
        Header(shell,true);
        Check(reentered&&Ui.English==latest.English&&shell.SelectedTab==CompactTab.System&&
            ((SolidColorBrush)shell.Resources["Accent"]).Color==((SolidColorBrush)Oled.Accent(latest.Accent)).Color,
            "synchronous reentrant Configure applies latest coherent preferences without retired route action");

        // Selection notification is synchronous too; rebuilding while the
        // original activation unwinds must not dereference a retired host.
        bool selectedRebuilt=false;
        Action<CompactTab> OnSection=tab=>
        {
            if(tab!=CompactTab.Weather||selectedRebuilt)return;
            selectedRebuilt=true;runtime=runtime with{English=!runtime.English};shell.Configure(runtime);
        };
        shell.SectionChanged+=OnSection;
        ClickRoute(shell,CompactTab.Weather);
        shell.SectionChanged-=OnSection;
        Header(shell,true);
        Check(selectedRebuilt&&shell.SelectedTab==CompactTab.Weather&&shell.CurrentWidget is WeatherPage,
            "synchronous route callback can rebuild header without stale host use");

        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        foreach(double dpi in new[]{1d,1.25,1.5})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(dpi,dpi));
            shell.Body.Measure(new Size(952,376));shell.Body.Arrange(new Rect(0,0,952,376));shell.Body.UpdateLayout();
            shell.Configure(runtime);
            Header(shell,true);
            ClickRoute(shell,CompactTab.System);ClickRoute(shell,CompactTab.Codex);
            Check(shell.SelectedTab==CompactTab.Codex&&shell.CurrentWidget is UsagePage,"repeated configure and resize preserves direct AI route "+edge+" "+dpi);
        }
        shell.SettingsRequested-=Settings;
        Check(!shell.IsVisible,"synthetic actual workspace never shows an HWND");
        Console.WriteLine("OK navigation mode all direct categories and Home reachable across repeated Settings mode switches");
    }
}
