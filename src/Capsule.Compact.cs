using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Collections.Generic;
using System.Linq;

using WinNotch.Integration;
using WinNotch.Integration.Connect;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;

namespace WinNotch;

public partial class Capsule
{
    internal enum CompactTab { Codex, Player, System, Clipboard, Devices, Notifications, Calendar, Weather, Tools, Files, Mixer, Home, Brightness }

    internal static string TabName(CompactTab tab) => tab switch
    {
        CompactTab.Home => Ui.Pick("Главная", "Home"),
        CompactTab.Brightness => Ui.Pick("Яркость", "Brightness"),
        CompactTab.Codex => "Codex",
        CompactTab.Player => Ui.Pick("Плеер", "Player"),
        CompactTab.System => Ui.Pick("Система", "System"),
        CompactTab.Clipboard => Ui.Pick("Буфер", "Clipboard"),
        CompactTab.Devices => Ui.Pick("Устройства", "Devices"),
        CompactTab.Notifications => Ui.Pick("Уведомления", "Notifications"),
        CompactTab.Calendar => Ui.Pick("Календарь", "Calendar"),
        CompactTab.Weather => Ui.Pick("Погода", "Weather"),
        CompactTab.Tools => Ui.Pick("Утилиты", "Tools"),
        CompactTab.Files => Ui.Pick("Файлы", "Files"),
        _ => Ui.Pick("Микшер", "Mixer")
    };

    internal static string SectionTabName(CompactTab tab)=>tab==CompactTab.Mixer?Ui.Pick("Звук","Sound"):tab==CompactTab.Codex?Ui.Pick("Использование ИИ","AI Usage"):TabName(tab);

    internal static bool Optional(CompactTab tab) => tab is not (CompactTab.Home or CompactTab.Tools or CompactTab.Files);
    ClipboardGroupCatalog clipGroups=ClipboardGroupCatalog.Memory();
    internal void LoadClipGroups(ClipboardGroupCatalog catalog)=>clipGroups=catalog;
    internal Task FlushClipGroups()=>clipGroups.FlushAsync();
    readonly List<ClipBoardPage.Snippet> clips = [];
    readonly ClipboardTemplateSession clipboardTemplateSession=new();
    readonly Agenda agenda;
    int hiddenTabs;
    bool showPlayerTab, showCodexTab, sectionFirst;
    Preferences sectionPreferences=new(SectionFirst:false);
    internal bool SectionFirstMode => sectionFirst && compactMode;
    internal bool ImpulsePaletteActive=>SectionFirstMode&&sectionPreferences.Palette==VisualPalette.Impulse&&compactTab==CompactTab.Files;
    void RefreshScopedPalette(){if(workspace!=null)Oled.ApplyImpulse(workspace.Resources,ImpulsePaletteActive);}
    internal event Action<CompactTab>? SectionChanged;
    internal static bool SectionTabVisible(Preferences p,CompactTab tab,bool? installed) => SectionNavigation.Visible(p,tab,installed);
    internal static CompactTab[] SectionStartupTabs(Preferences p,bool? installed) => SectionNavigation.StartupTabs(p,installed);
    CompactTab[] NavigationOrder=>sectionFirst?SectionNavigation.Order:Primary;
    string city = "";
    Brush surface = Brushes.Black;
    UsagePage? usage;
    WeatherPage? weather;
    Batteries? devices;
    ScrollViewer? devicesView;
    const double TabSize = 24, TabGap = 4, HeaderHeight = 32, PanelInset = 12;
    static readonly CompactTab[] Primary = [CompactTab.Home, CompactTab.Player, CompactTab.System,
        CompactTab.Files, CompactTab.Devices, CompactTab.Calendar, CompactTab.Weather, CompactTab.Notifications,
        CompactTab.Codex, CompactTab.Tools, CompactTab.Mixer, CompactTab.Brightness];
    Grid? compactHeader;
    System.Windows.Controls.Panel? compactTabs;
    TextBlock? compactClock;
    Button? compactCustomize, compactRefresh;
    TextBlock? compactCustomizeLabel, compactContextLabel;
    TransferPage? transfer;
    DispatcherTimer? clockTimer;

    readonly NotificationInbox inbox = new();
    readonly GameStrip gameStrip = new();
    readonly Button[] compactButtons = new Button[Enum.GetValues<CompactTab>().Length];
    Viewbox? playerHost;
    Border? compactContent;

    MonthWidget? calendar;
    CompactTab compactTab = CompactTab.Home;
    bool compactMode, gameActive;
    GameMetrics gameMetrics;
    StripWidgets strip = StripWidgets.All;
    internal bool StripPlayer => strip.HasFlag(StripWidgets.Player);

    internal NotificationInbox Inbox => inbox;
    internal FrameworkElement? CurrentWidget => compactContent?.Child as FrameworkElement;
    internal bool CompactMode => compactMode;
    internal CompactTab SelectedTab => compactTab;
    internal bool GameVisible => gameActive && !Expanded && IsVisible;
    internal const double CompactWidth = 680, CompactHeight = 206, NotchRadius = 24;

    bool configuring,retiringWorkspace,compactNavigationReady;
    Preferences? queuedConfiguration;
    CompactTab[] compactNavigationOrder=[];

    internal void Configure(Preferences preferences)
    {
        // WPF resource, feed and visibility callbacks can be synchronous.
        // Coalesce a reentrant Apply and finish one coherent workspace first.
        if(configuring){queuedConfiguration=preferences;return;}
        configuring=true;
        try
        {
            while(true)
            {
                queuedConfiguration=null;
                ConfigureCore(preferences);
                if(queuedConfiguration is not {} next||next==preferences)break;
                preferences=next;
            }
        }
        finally{configuring=false;retiringWorkspace=false;queuedConfiguration=null;}
    }

    void ConfigureCore(Preferences preferences)
    {
        if(ProtectedPageBlocksImplicitClose){deferredDictationPreferences=preferences;return;}
        deferredDictationPreferences=null;

        var normalized=preferences.Normalized();
        bool nextSectionFirst=preferences.SectionFirst;
        bool nextCompact=preferences.Compact||nextSectionFirst;
        bool translate=Ui.English!=preferences.English;
        bool rebuild=sectionFirst!=nextSectionFirst||sectionPreferences.Palette!=normalized.Palette||
            sectionPreferences.SectionHiddenTabs!=normalized.SectionHiddenTabs||showPlayerTab!=preferences.ShowPlayerTab||
            showCodexTab!=preferences.ShowCodexTab||captureText!=preferences.AutoClipboard||hiddenTabs!=preferences.HiddenTabs||city!=preferences.City;
        bool replaceWorkspace=compactMode!=nextCompact||translate||rebuild;
        bool hadWorkspace=workspace!=null;

        if(replaceWorkspace)
        {
            // Inline Settings belongs to the OLD header. Close/restore it
            // before publishing the new routing mode. In particular legacy Home
            // must never be enumerated against a section-first button array.
            retiringWorkspace=true;
            ReleaseForKeyboardRoute();
            if(inlineTool)
            {
                ClosePage();
                if(inlineTool){deferredDictationPreferences=preferences;retiringWorkspace=false;return;}
            }
            RetireCompactNavigation();
            if(workspace!=null)
            {
                if(playerHost!=null)playerHost.Child=null;
                if(calendar?.Parent is Border calendarHost)calendarHost.Child=null;
                if(workspaceContent!=null)workspaceContent.Content=null;
                if(compactContent!=null)compactContent.Child=null;
                InvalidateFileDropReceipt();transfer?.DetachShelf();transfer=null;
                Panel.Children.Remove(workspace);
                workspace=null;workspaceContent=null;compactContent=null;playerHost=null;
            }
            if(translate||rebuild)
            {
                home=null;usage=null;weather=null;
                devices?.Dispose();devices=null;devicesView=null;
            }
            if(translate)calendar=null;
        }

        // All synchronous events from these assignments now see either the
        // old intact workspace (unchanged routing) or no retired header.
        sectionFirst=nextSectionFirst;
        sectionPreferences=normalized;
        compactMode=nextCompact;
        Oled.Apply(Resources,preferences.Accent);
        strip=preferences.Strip&StripWidgets.All;
        showCollapsedCodec=preferences.ShowCollapsedCodec;
        hiddenTabs=preferences.HiddenTabs;
        showPlayerTab=preferences.ShowPlayerTab;showCodexTab=preferences.ShowCodexTab;
        pinnedHome=preferences.PinnedHome&HomeWidgets.All;
        city=preferences.City??"";
        captureText=preferences.AutoClipboard;
        gameMetrics=preferences.GameOverlay?preferences.Metrics & GameMetrics.All:GameMetrics.None;
        surface=preferences.Theme switch
        {
            1=>new LinearGradientBrush(Color.FromRgb(35,25,55),Color.FromRgb(10,9,17),40),
            2=>new LinearGradientBrush(Color.FromRgb(11,39,51),Color.FromRgb(6,13,22),65),
            _=>Brushes.Black
        };
        data.SetCodexWatch(preferences.CodexRecoveryNotifications);
        data.SetBatteryThreshold(preferences.LowBatteryThreshold);
        readings?.Configure(AvailableStrip,sectionPreferences);
        if(!StripPlayer&&!SystemNotice)toast.Stop();
        home?.SetPinned(pinnedHome);
        data.SetCity(city);
        ConfigureClipboard();
        if(translate)
        {
            Ui.Apply(Resources,preferences.English);
            Player.RefreshLanguage();
            tools?.RefreshLanguage();
        }
        retiringWorkspace=false;
        if(replaceWorkspace&&hadWorkspace&&Expanded)EnsureWorkspace();
        Panel.Margin=SectionFirstMode?new Thickness(0):new Thickness(0,8,0,0);
        Player.ConfigureSectionFirst(SectionFirstMode);
        if(SectionFirstMode)MiniMeter.Resources["Accent"]=Widgets.Parallel.Media;else MiniMeter.Resources.Remove("Accent");
        ConfigureToolsSection();
        RefreshScopedPalette();
        UpdateShape();
    }

    void RetireCompactNavigation()
    {
        compactNavigationReady=false;
        compactNavigationOrder=[];
        clockTimer?.Stop();
        if(compactOverflow?.ContextMenu is {} menu)menu.IsOpen=false;
        compactOverflow=null;playerOverflowTabs=[];
        compactHeader=null;compactTabs=null;compactClock=null;
        compactSettings=null;compactSettingsMark=null;compactRefresh=null;
        compactCustomize=null;compactCustomizeLabel=null;compactContextLabel=null;
        Array.Clear(compactButtons);
    }

    bool CurrentCompactHeader(Grid? header)=>header!=null&&compactNavigationReady&&!retiringWorkspace&&ReferenceEquals(compactHeader,header);

    internal void SetGameActive(bool active)
    {
        if(ProtectedPageBlocksImplicitClose){deferredDictationGame=active;return;}
        deferredDictationGame=null;
        if (gameActive == active) return;
        EndFirstAppearance();
        gameActive = active;
        if (active)
        {
            ReleaseAllKeyboardInput();
            dwell.Stop();
            leave.Stop();
            hovering = false;
            if (dragging) EndFileDrag(false);
            if (Expanded) Toggle();
        }
        SyncInput();
        UpdateShape();
    }

    void UpdateGame()
    {
        bool show = GameVisible && gameMetrics != 0;
        GameHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) gameStrip.Run(gameMetrics);
        else gameStrip.Run(0);
        SyncGameDemand();
        RenderGameOverlay();
        Body.Background = show ? GameBackground : Expanded && !PageOpen && !SectionFirstMode ? surface : Brushes.Black;
    }

    void SyncGameDemand()=>data.SetGameOverlayDemand(GameOverlayDemand.Visible(IsVisible,gameActive,Expanded,sliding,wantsVisible,gameMetrics));
    void RenderGameOverlay()=>gameStrip.Render(data.GameOverlay);

    static readonly Brush GameBackground = Oled.BrushFrom("#E8000000");

    void BuildCompact()
    {
        workspace!.Margin = new(0,0,0,0);
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new());
        compactNavigationReady=false;
        var header=compactHeader = new Grid { Margin = new(PanelInset,0,PanelInset,0) };
        var order=NavigationOrder.ToArray();
        if(sectionFirst)Widgets.Parallel.ApplyHeader(compactHeader.Resources);
        compactHeader.RowDefinitions.Add(new() { Height = new GridLength(sectionFirst?36:HeaderHeight) });
        compactHeader.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var separator = new Border { BorderThickness = new(0,0,0,1), VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false };
        separator.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        Grid.SetRowSpan(separator,2);
        if(!sectionFirst)compactHeader.Children.Add(separator);

        compactClock = Oled.Text("", 12);
        compactClock.FontFamily=sectionFirst?Widgets.Parallel.Font:Instrument.Font; compactClock.FontWeight=sectionFirst?FontWeights.Normal:FontWeights.SemiBold;
        if(sectionFirst)compactClock.FontSize=10.5;
        compactClock.HorizontalAlignment = HorizontalAlignment.Center;
        compactClock.VerticalAlignment = VerticalAlignment.Center;
        compactClock.SetResourceReference(TextBlock.ForegroundProperty, "LinearMuted");
        Typography.SetNumeralAlignment(compactClock, FontNumeralAlignment.Tabular);
        System.Windows.Controls.Panel.SetZIndex(compactClock, 1);
        compactClock.IsHitTestVisible = false;
        compactHeader.Children.Add(compactClock);
        TickCompactClock(null, EventArgs.Empty);
        clockTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        clockTimer.Tick -= TickCompactClock;
        clockTimer.Tick += TickCompactClock;
        compactHeader.IsVisibleChanged += (_,_) => SyncCompactClock();

        // A narrow/high-DPI display can be smaller than all eleven square tabs.
        // Wrap only the experimental section nav; legacy spacing stays unchanged.
        compactTabs = sectionFirst
            ? new WrapPanel { Orientation=Orientation.Horizontal,
                HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top }
            : new StackPanel { Orientation = Orientation.Horizontal, Height = HeaderHeight,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        KeyboardNavigation.SetTabNavigation(compactTabs, sectionFirst?KeyboardNavigationMode.Continue:KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(compactTabs, KeyboardNavigationMode.Cycle);
        string[] icons = ["\uE943","\uE8D6","\uE9D9","\uE77F","\uE83F","\uEA8F","\uE787","\uE753","\uE90F","\uE8B7","\uE767","\uE80F","\uE706"];
        Array.Clear(compactButtons);
        foreach (var tab in order)
        {
            var label = tab == CompactTab.Files && VisibleTab(CompactTab.Clipboard) ? Ui.Pick("Буфер и файлы","Clipboard & files") : sectionFirst?SectionTabName(tab):TabName(tab);
            var button = CompactNavButton(icons[(int)(tab == CompactTab.Files && VisibleTab(CompactTab.Clipboard) ? CompactTab.Clipboard : tab)], label);
            if(sectionFirst)button.Style=(Style)FindResource("SectionNav");
            button.Click += (_,_) =>
            {
                if(!CurrentCompactHeader(header)||!ReferenceEquals(compactButtons[(int)tab],button))return;
                if (Expanded && preview)
                {
                    preview = false;
                    leave.Stop();
                    SyncInput();
                }
                using var keyboardTransfer=tab==CompactTab.Tools?BeginKeyboardRouteTransfer():null;
                ShowCompactTab(tab == CompactTab.Files && VisibleTab(CompactTab.Clipboard) ? CompactTab.Clipboard : tab);
                if(tab==CompactTab.Tools)FocusPinnedKeyboardSurface();
            };
            var nav = new Grid { Width=22, Height=22 };
            nav.Children.Add(sectionFirst&&tab==CompactTab.Codex?AiUsageGlyph(button):new TextBlock{Text=(string)button.Content, FontFamily=button.FontFamily, FontSize=16, HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center});
            var underline=new Border{Width=10,Height=2,CornerRadius=new(1),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,-1),Visibility=Visibility.Collapsed};
            underline.SetResourceReference(Border.BackgroundProperty,"Accent");
            nav.Children.Add(underline);button.Content=nav;
            compactButtons[(int)tab] = button;
            // Let collapsed items measure to zero. A fixed WrapPanel.ItemWidth
            // would leave a blank slot for hidden routes and wrap a live icon.
            double vertical=sectionFirst?(36-TabSize)/2:0;
            button.Margin = new(0,vertical,TabGap,vertical);
            compactTabs.Children.Add(button);
        }
        BuildPlayerOverflow();
        compactHeader.Children.Add(compactTabs);
        var settings = compactSettings=CompactNavButton("\uE713", Ui.Pick("Настройки", "Settings"));
        compactSettingsMark=null;
        if(sectionFirst)
        {
            var nav=new Grid{Width=22,Height=22};nav.Children.Add(new TextBlock{Text="\uE713",FontFamily=settings.FontFamily,FontSize=16,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
            compactSettingsMark=new Border{Width=10,Height=2,CornerRadius=new(1),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,-1),Visibility=Visibility.Collapsed};
            compactSettingsMark.SetResourceReference(Border.BackgroundProperty,"Accent");nav.Children.Add(compactSettingsMark);settings.Content=nav;
        }
        if(sectionFirst)settings.Style=(Style)FindResource("SectionNav");
        settings.HorizontalAlignment = HorizontalAlignment.Right;
        settings.Click += (_,_) => {if(CurrentCompactHeader(header)&&(!InlineSettings||!PageOpen)) SettingsRequested?.Invoke();};
        compactHeader.Children.Add(settings);
        compactRefresh=sectionFirst?CompactNavButton("\uE72C",Ui.Pick("Обновить лимиты","Refresh limits")):null;
        if(compactRefresh!=null)
        {
            compactRefresh.Style=(Style)FindResource("SectionNav");
            compactRefresh.HorizontalAlignment=HorizontalAlignment.Right;compactRefresh.Margin=new(0,0,TabSize+4,0);
            compactRefresh.Click+=(_,_)=>{if(CurrentCompactHeader(header))data.RefreshAiUsage();};
            compactHeader.Children.Add(compactRefresh);
        }
        compactCustomizeLabel = new TextBlock { Text=Ui.Pick("Виджеты","Widgets"),FontFamily=Instrument.Font,FontSize=11,VerticalAlignment=VerticalAlignment.Center,Foreground=Instrument.Muted,Margin=new(6,0,0,0) };
        var widgetContent=new StackPanel { Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center };
        widgetContent.Children.Add(new TextBlock { Text="+",FontFamily=Instrument.Font,FontSize=18,VerticalAlignment=VerticalAlignment.Center,Foreground=Instrument.Muted });
        widgetContent.Children.Add(compactCustomizeLabel);
        compactCustomize=CompactNavButton("",Ui.Pick("Настроить главную","Customize Home"));
        compactCustomize.Width=100;compactCustomize.Content=widgetContent;compactCustomize.HorizontalAlignment=HorizontalAlignment.Right;compactCustomize.Margin=new(0,0,38,0);
        compactCustomize.Click+=(_,_)=>{if(CurrentCompactHeader(header))home?.ShowWidgetMenu(compactCustomize);};
        compactHeader.Children.Add(compactCustomize);
        compactContextLabel=Oled.Text("",11);
        compactContextLabel.Foreground=sectionFirst?Widgets.Parallel.Muted:Instrument.Muted;
        if(sectionFirst){compactContextLabel.FontFamily=Widgets.Parallel.Font;compactContextLabel.FontSize=10.5;}
        compactContextLabel.HorizontalAlignment=HorizontalAlignment.Right;
        compactContextLabel.VerticalAlignment=VerticalAlignment.Center;
        compactContextLabel.TextAlignment=TextAlignment.Right;
        compactContextLabel.TextTrimming=TextTrimming.CharacterEllipsis;
        compactContextLabel.Width=92; compactContextLabel.Margin=new(0,0,38,0);
        compactContextLabel.IsHitTestVisible=false; compactContextLabel.Visibility=Visibility.Collapsed;
        compactHeader.Children.Add(compactContextLabel);
        workspace.Children.Add(compactHeader);

        compactContent = new Border { ClipToBounds = true, Padding = new(PanelInset,0,PanelInset,0) };
        Grid.SetRow(compactContent,1);
        workspace.Children.Add(compactContent);
        Panel.Children.Add(workspace);
        compactNavigationOrder=order;
        compactNavigationReady=true;
        RefreshCompactNavigation();
        if(sectionFirst)
        {
            var initial = VisibleTab(compactTab)?compactTab:ResolveStartupSection();
            if(initial is CompactTab chosen)ShowCompactTab(DefaultRoute(chosen),false,remember:false);
        }
        else ShowCompactTab(!filesSelected && compactTab == CompactTab.Files && VisibleTab(CompactTab.Clipboard) ? CompactTab.Clipboard : VisibleTab(compactTab) ? compactTab : CompactTab.Home, false);
    }

    // Original provider-neutral rising chart silhouette, matching the
    // approved compact Parallel navigation grammar without external assets.
    static FrameworkElement AiUsageGlyph(Button owner)
    {
        var path=new System.Windows.Shapes.Path
        {
            Data=Geometry.Parse("M 3,16 L 3,12 M 7,16 L 7,10 M 11,16 L 11,7 M 15,16 L 15,5 M 2,9 L 6,6 L 9,8 L 15,2 M 12,2 L 15,2 L 15,5"),
            Width=18,Height=18,Stretch=Stretch.Uniform,StrokeThickness=1.2,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
        };
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=owner});
        return path;
    }

    Button CompactNavButton(string icon, string label)
    {
        var button = new Button { Content = icon, Height = TabSize, Width = TabSize, Padding = new(0),
            Style = (Style)FindResource("LinearNav"), VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, ToolTip = label };
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    void TickCompactClock(object? sender, EventArgs e)
    {
        if (compactClock == null) return;
        var now = DateTime.Now.ToString("HH:mm");
        if (compactClock.Text != now) compactClock.Text = now;
    }

    void SyncCompactClock()
    {
        if (clockTimer == null) return;
        if (compactMode && Expanded && compactHeader?.IsVisible == true && !PageOpen)
        {
            if (!clockTimer.IsEnabled) { TickCompactClock(null, EventArgs.Empty); clockTimer.Start(); }
        }
        else clockTimer.Stop();
    }

    int Order(CompactTab tab) => Array.IndexOf(NavigationOrder, tab);
    CompactTab DefaultRoute(CompactTab tab)=>tab==CompactTab.Files && VisibleTab(CompactTab.Clipboard)?CompactTab.Clipboard:tab;
    internal CompactTab? ResolveStartupSection()=>SectionNavigation.Resolve(sectionPreferences,data.CodexInstalled,data.AiUsage.Any(p=>p.Status==AiUsageStatus.Ready),Playing);
    void OpenStartupSection()
    {
        if(!SectionFirstMode)return;
        if(ResolveStartupSection() is CompactTab tab)ShowCompactTab(DefaultRoute(tab),false,remember:false);
        else SettingsRequested?.Invoke();
    }
    void RememberSection(CompactTab tab)
    {
        if(!SectionFirstMode || !VisibleTab(tab))return;
        if(tab==CompactTab.Clipboard)tab=CompactTab.Files;
        if(sectionPreferences.LastSection==tab)return;
        sectionPreferences=sectionPreferences with { LastSection=tab };
        SectionChanged?.Invoke(tab);
    }

    bool VisibleTab(CompactTab tab) => sectionFirst ? SectionNavigation.Visible(sectionPreferences,tab,data.CodexInstalled) : (tab != CompactTab.Codex || data.CodexInstalled == true)
        && (tab is CompactTab.Player or CompactTab.Codex || !Optional(tab) || (hiddenTabs & (1 << (int)tab)) == 0);

    bool HeaderTab(CompactTab tab) => VisibleTab(tab) && (sectionFirst || (tab != CompactTab.Player || showPlayerTab) && (tab != CompactTab.Codex || showCodexTab));

    Button? compactSettings;Border? compactSettingsMark;
    void RefreshCompactNavigation()
    {
        var header=compactHeader;
        if(!CurrentCompactHeader(header))return;
        bool settingsActive=InlineSettings&&PageOpen;
        if(compactSettingsMark!=null)compactSettingsMark.Visibility=settingsActive?Visibility.Visible:Visibility.Collapsed;
        if(compactSettings!=null&&sectionFirst){compactSettings.SetResourceReference(Control.ForegroundProperty,settingsActive?"LinearText":"LinearMuted");System.Windows.Automation.AutomationProperties.SetItemStatus(compactSettings,settingsActive?Ui.Pick("Выбрано","Selected"):"");}
        if(compactRefresh!=null)compactRefresh.Visibility=sectionFirst&&!settingsActive&&compactTab==CompactTab.Codex?Visibility.Visible:Visibility.Collapsed;
        if(compactCustomize!=null) compactCustomize.Visibility=!sectionFirst && compactTab==CompactTab.Home?Visibility.Visible:Visibility.Collapsed;
        UpdateCompactContext();
        if(settingsActive&&compactContextLabel!=null)compactContextLabel.Visibility=Visibility.Collapsed;
        foreach (var tab in compactNavigationOrder)
        {
            if(!CurrentCompactHeader(header))return;
            if(compactButtons[(int)tab] is not {} button)continue;
            var active = compactTab == tab&&!settingsActive;
            button.Visibility = HeaderTab(tab) ? Visibility.Visible : Visibility.Collapsed;
            button.SetResourceReference(Control.ForegroundProperty, active ? (sectionFirst?"LinearText":"Accent") : "LinearMuted");
            if (active&&!sectionFirst) button.SetResourceReference(Control.BackgroundProperty,"LinearPressed");
            else button.ClearValue(Control.BackgroundProperty);
            if(button.Content is Grid nav && nav.Children[1] is Border underline) underline.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, active ? Ui.Pick("Выбрано","Selected") : "");
        }
    }

    internal static (double Width, double Height, bool SplitHeader) CompactDimensions(CompactTab tab, double availableWidth,
        int tabs, double availableHeight,bool parallel=false,bool side=false,double maxParallelWidth=760)
    {
        // Width and the choice of one- or two-row header are per display, not per page.
        var width = parallel?Math.Min(maxParallelWidth-(side?0:24),Math.Max(260,availableWidth)):Math.Min(CompactWidth, Math.Max(338, availableWidth));
        double inset=parallel&&side&&width>=700?24:PanelInset;
        bool split = tabs * (TabSize + TabGap) + 4 > (width - (parallel?0:24) - 2 * inset - 60) / 2;
        double height = tab switch
        {
            CompactTab.Home => CompactHeight + (width < 560 ? 34 : 0),
            CompactTab.Clipboard or CompactTab.Files or CompactTab.Calendar => 302,
            CompactTab.Player => 266,
            CompactTab.System => 332,
            CompactTab.Tools => 278,
            CompactTab.Devices => 178,
            CompactTab.Notifications => 242,
            CompactTab.Brightness or CompactTab.Mixer => 258,
            CompactTab.Weather => 304,
            CompactTab.Codex when parallel => 200,
            _ => 254
        };
        return (width, Math.Min(height + (split ? (parallel?36:HeaderHeight) : 0), Math.Max(160, availableHeight)), split);
    }

    internal (double Width, double Height) FitCompact()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double availableWidth = dockScreen is { } display ? display.WorkArea.Width / dpi.DpiScaleX - 28 : 952;
        double availableHeight = dockScreen is { } screen ? screen.WorkArea.Height / dpi.DpiScaleY - 64 : 540;
        if(sectionFirst&&Side)availableHeight=Math.Max(136,availableHeight-24);
        if(sectionFirst&&inlineTool&&PageOpen&&ParallelUtility(PageScroll.Content))
        {double nativeWidth=PageScroll.Content is Options settings?settings.SettingsWidth:PageScroll.Content is SonyPage sonyDetail?sonyDetail.ConnectedSnapshot?760:620:PageScroll.Content is ParallelQrPage or ParallelCleanLinkPage?520:PageScroll.Content is ParallelImageReader or NoteBook or ParallelMonitorLayout or RecordingSetup or ParallelOnboardingPage or ParallelConnectReceivePage or ParallelConnectQueueStatusPage or ParallelFlightRecorderPage?620:460;availableWidth=Math.Min(availableWidth,nativeWidth-(Side?0:24));}
        if(sectionFirst&&!InlineSettings&&!InlineGuide&&compactTab==CompactTab.Player)availableWidth=Math.Min(availableWidth,Side?440:416);
        if(sectionFirst&&!InlineSettings&&!InlineGuide&&compactTab==CompactTab.Notifications)availableWidth=Math.Min(availableWidth,Side?620:596);
        if(sectionFirst&&!PageOpen&&compactTab==CompactTab.Brightness)availableWidth=Math.Min(availableWidth,Side?460:436);
        double pinWidth=sectionFirst&&!PageOpen&&compactTab==CompactTab.Tools?tools?.PreferredParallelWidth??620:760;
        if(sectionFirst&&!PageOpen&&compactTab==CompactTab.Tools)availableWidth=Math.Min(availableWidth,pinWidth-(Side?0:24));
        if(sectionFirst&&compactTab==CompactTab.Devices&&devices!=null&&!InlineSectionDetail)
        {double nativeWidth=!devices.HasSnapshot?620:devices.DisplayCount==0?460:devices.DisplayCount<5?620:760;availableWidth=Math.Min(availableWidth,nativeWidth-(Side?0:24));}
        if(sectionFirst&&compactTab==CompactTab.Mixer&&compactContent?.Child is SoundAndDisplay soundWidth)
        {double nativeWidth=soundWidth.HasSony?760:soundWidth.HasSnapshot&&!soundWidth.HasSessions?460:620;availableWidth=Math.Min(availableWidth,nativeWidth-(Side?0:24));}
        if(sectionFirst&&!InlineSettings&&!InlineGuide&&compactTab==CompactTab.Weather&&weather is { HasForecast:false })
            availableWidth=Math.Min(availableWidth,Side?620:596);
        int count=NavigationOrder.Count(HeaderTab);
        bool parallel=sectionFirst;
        double headerHeight=parallel?36:HeaderHeight;
        var (w,h,split) = CompactDimensions(compactTab,availableWidth,count,availableHeight,parallel,Side,Math.Max(760,pinWidth));
        double inset=parallel&&Side&&(w>=700||compactTab==CompactTab.Player&&w>=440||compactTab==CompactTab.Notifications&&w>=620||compactTab==CompactTab.Mixer&&w>=460||compactTab==CompactTab.Tools&&w>=620||compactTab==CompactTab.Brightness&&w>=460||compactTab==CompactTab.Devices&&w>=460||inlineTool&&PageOpen&&ParallelUtility(PageScroll.Content)&&w>=460)?24:PanelInset;
        double contentWidth=w-(parallel?0:24)-2*inset;
        if(InlineSettings&&PageScroll.Content is Options draft)draft.PrepareLayout(contentWidth);
        if(compactHeader!=null)compactHeader.Margin=new(inset,0,inset,0);
        if(compactContent!=null)compactContent.Padding=new(inset,0,inset,0);
        bool compactSingleHeader=parallel&&(compactTab is CompactTab.Player or CompactTab.Notifications||compactTab is CompactTab.Mixer or CompactTab.Devices or CompactTab.Tools or CompactTab.Brightness&&w<700||inlineTool&&PageOpen&&ParallelUtility(PageScroll.Content)&&w<700);
        if(compactSingleHeader){count=FitPlayerOverflow(contentWidth);split=false;}else RestorePlayerOverflow();
        double headerWidth=contentWidth;
        // Keep 24-DIP hit targets. On the smallest display a 2-DIP gap is
        // enough to fit all current tabs on one nav row; wrap if even that fails.
        double navGap=!parallel&&sectionFirst&&count*(TabSize+TabGap)>headerWidth&&count*(TabSize+2)<=headerWidth?2:TabGap;
        int columns=Math.Max(1,(int)Math.Floor(headerWidth/(TabSize+navGap)));
        // Balanced wrapped rows avoid an isolated final icon at 510px/150%.
        if(parallel&&split&&count>columns)columns=(count+(count+columns-1)/columns-1)/((count+columns-1)/columns);
        int extraRows=sectionFirst&&split?Math.Max(0,(count+columns-1)/columns-1):0;
        double extraHeader=(split?headerHeight:0)+extraRows*headerHeight;
        if(extraRows>0) h=Math.Min(Math.Max(160,availableHeight),h+extraRows*headerHeight);
        if(sectionFirst&&compactTabs is WrapPanel wrap)
        {
            wrap.Width=Math.Min(count,columns)*(TabSize+navGap);
            wrap.HorizontalAlignment=split?HorizontalAlignment.Center:HorizontalAlignment.Left;
            double vertical=(headerHeight-TabSize)/2;
            foreach(Button button in wrap.Children)button.Margin=new(0,vertical,navGap,vertical);
        }
        if (compactTab == CompactTab.Home && home != null)
        {
            home.FitWidth(w - 48);
            h = Math.Min(availableHeight, Math.Max(92,home.DesiredHeight(w-48) + 36 + extraHeader));
        }
        if (compactTab == CompactTab.Devices && devices != null)
        {
            // Measure at the real content width before the scroller is constrained. A
            // short display still scrolls; a roomy portrait display fits both rows.
            var fit=Math.Ceiling(devices.HeightAt(contentWidth))+4+headerHeight+extraHeader+6;
            double nominal=sectionFirst?(devices.HasSnapshot&&devices.DisplayCount==0?160:devices.DisplayCount>5?300:devices.DisplayCount==5?220:200):h;
            h=Math.Min(availableHeight,Math.Max(nominal,fit));
        }
        if(sectionFirst&&!PageOpen&&compactTab==CompactTab.Brightness&&compactContent?.Child is ScrollViewer{Content:BrightnessPanel brightness})
            h=Math.Min(availableHeight,Math.Max(186,brightness.HeightAt(contentWidth)+headerHeight+extraHeader+10));
        if(Expanded&&sectionFirst&&!PageOpen&&compactTab==CompactTab.Tools&&tools!=null)
            h=Math.Min(availableHeight,Math.Max(240,tools.HeightAt(contentWidth)+headerHeight+extraHeader+10));
        if (sectionFirst&&compactTab==CompactTab.System)
            h=Math.Min(availableHeight,(PerformancePage.NeedsStack(contentWidth)?390:240)+extraHeader);
        if(sectionFirst&&compactTab==CompactTab.Files)
            h=Math.Min(availableHeight,240+extraHeader+(contentWidth<620&&VisibleTab(CompactTab.Clipboard)?30:0));
        if(sectionFirst&&compactTab==CompactTab.Notifications)h=Math.Min(availableHeight,contentWidth<430&&compactContent?.Child is InboxPage notifications?notifications.HasDetailBody?400:notifications.HasVisibleDetail?300:250:250);
        if(sectionFirst&&compactTab==CompactTab.Mixer&&compactContent?.Child is SoundAndDisplay soundHeight)
            h=Math.Min(availableHeight,(soundHeight.HasMicrophone?Math.Min(470,Math.Max(240,Math.Ceiling(soundHeight.HeightAt(contentWidth))+headerHeight+10)):soundHeight.HasSony?contentWidth<590?Math.Min(470,Math.Max(390,Math.Ceiling(soundHeight.HeightAt(contentWidth))+headerHeight+10)):240:soundHeight.HasSnapshot&&!soundHeight.HasSessions?180:230)+extraHeader);
        if(sectionFirst&&compactTab==CompactTab.Calendar&&compactContent?.Child is AgendaPage planner)
        {
            double chrome=headerHeight+extraHeader+12;
            planner.Height=Math.Max(88,Math.Min(availableHeight-chrome,planner.HeightAt(contentWidth)));
            h=Math.Min(availableHeight,planner.Height+chrome);
        }
        if(sectionFirst&&compactTab==CompactTab.Weather&&weather!=null)
            h=Math.Min(availableHeight,Math.Max(weather.HasForecast?240:220,Math.Ceiling(weather.HeightAt(contentWidth))+headerHeight+extraHeader+10));
        if(sectionFirst&&compactTab==CompactTab.Codex&&usage!=null)
            h=Math.Min(availableHeight,Math.Max(parallel?200:108,Math.Ceiling(usage.HeightAt(contentWidth))+headerHeight+extraHeader+12));
        if (compactTab == CompactTab.Player)
        {
            Player.Width = parallel?contentWidth:Math.Clamp(w - 56, 320, 620);
            var playerHeight=Player.Height + headerHeight+(parallel?4:12) + extraHeader;
            h = Math.Min(availableHeight, sectionFirst?playerHeight:Math.Max(h,playerHeight));
        }
        if (inlineTool && PageOpen && PageScroll.Content is FrameworkElement content && SizeInlineUtility(content))
        {
            // Inline pages occupy the existing workspace after global navigation.
            // Measure their actual body at that width; reserve both headers and all
            // scroll margins so the capsule mask cannot hide the perceived viewport.
            double width=contentWidth-PageScroll.Margin.Left-PageScroll.Margin.Right;
            if(content is NoteBook{ParallelPresentation:true} notes)notes.ConfigureParallelWidth(Math.Max(1,width));
            if(content is RecordingSetup{ParallelPresentation:true} recordingSetup)recordingSetup.ConfigureParallelWidth(Math.Max(1,width));
            if(content is ParallelOnboardingPage guide)
            {
                double guideChrome=Page.RowDefinitions[0].Height.Value+PageScroll.Margin.Top+PageScroll.Margin.Bottom+4+4+headerHeight+extraHeader;
                guide.Height=double.NaN;
                guide.Height=Math.Max(0,Math.Min(availableHeight-guideChrome,guide.HeightAt(Math.Max(1,width))));
            }
            if(content is ParallelMonitorLayout displayLayout)
            {
                double monitorChrome=Page.RowDefinitions[0].Height.Value+PageScroll.Margin.Top+PageScroll.Margin.Bottom+4+4+headerHeight+extraHeader;
                displayLayout.Height=Math.Max(88,Math.Min(availableHeight-monitorChrome,Math.Max(220,displayLayout.HeightAt(width))));
            }
            content.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));
            double pageHeight=Page.RowDefinitions[0].Height.Value+PageScroll.Margin.Top+PageScroll.Margin.Bottom
                +Math.Ceiling(content.DesiredSize.Height)+4;
            double chrome=4+headerHeight+extraHeader;
            h=Math.Min(availableHeight,Math.Max(InlineSettings?260:160,pageHeight+chrome));
        }
        // An edge move changes screen placement, never the expanded content size.
        if (compactTabs != null) Grid.SetRow(compactTabs, split ? 1 : 0);
        if(sectionFirst&&compactContextLabel!=null)
            {
            bool refresh=compactRefresh?.Visibility==Visibility.Visible;
            compactContextLabel.Margin=new(0,0,refresh?66:38,0);
            compactContextLabel.Width=Math.Max(0,Math.Min(92,(w-48)/2-(refresh?90:62)));
        }
        if(compactCustomize!=null && compactCustomizeLabel!=null){ compactCustomize.Width=w<400?24:100; compactCustomizeLabel.Visibility=w<400?Visibility.Collapsed:Visibility.Visible; }
        if (compactClock != null) TickCompactClock(null, EventArgs.Empty);
        if (workspace != null && compactMode)
        {
            workspace.Width = w - (parallel?0:24);
            workspace.Height = h - 4;
        }
        return (w,h);
    }

    internal void ShowCompactTab(CompactTab tab, bool animate = true, bool explicitRoute=false, bool remember=true)
    {
        if (retiringWorkspace || !compactMode || !VisibleTab(tab) && !(sectionFirst && explicitRoute && SectionNavigation.IsRoute(tab))) return;
        if(dragging){CancelFileDragGesture();return;}
        if(sectionFirst&&tab!=CompactTab.Calendar&&CurrentWidget is AgendaPage{IsDialogOpen:true})return;
        if(tab==CompactTab.Tools&&compactTab==tab&&!PageOpen&&compactContent?.Child==tools)return;
        if(!AllowDictationNavigation(()=>ShowCompactTab(tab,animate,explicitRoute,remember)))return;
        if(Expanded||explicitRoute)EndFirstAppearance();
        bool focusFiles = tab == CompactTab.Files;
        if (tab == CompactTab.Clipboard) tab = CompactTab.Files;
        if(PageScroll.Content is Options{BlocksNavigation:true})return;
        if (inlineTool) ClosePage();
        if(retiringWorkspace||!compactMode||inlineTool)return;
        EnsureWorkspace();
        var host=compactContent;var header=compactHeader;
        if(host==null||!CurrentCompactHeader(header)||!VisibleTab(tab)&&!(sectionFirst&&explicitRoute&&SectionNavigation.IsRoute(tab)))return;
        if (tab == compactTab && host.Child != null)
        {
            if (tab == CompactTab.Files) { if(filesSelected!=focusFiles)InvalidateFileDropReceipt();filesSelected = focusFiles; transfer?.SelectFiles(focusFiles); }
            if(remember)RememberSection(tab);
            return;
        }
        ReleaseForKeyboardRoute(restorePrevious:remember||explicitRoute);
        if (playerHost != null) playerHost.Child = null;
        if (calendar?.Parent is Border calendarHost) calendarHost.Child = null;
        if(compactTab==CompactTab.Files){transfer?.Clipboard.RetireSearchSurface();transfer?.Files.ResetSelectionOnLeave();}
        if(compactTab==CompactTab.Tools)tools?.SuspendPinnedView();
        if(CurrentWidget is WeatherPage weatherLeaving)weatherLeaving.TryCloseParallelDetailOrEdit();
        if(!CurrentCompactHeader(header)||!ReferenceEquals(compactContent,host))return;
        if(CurrentWidget is SoundAndDisplay retiringSound)retiringSound.RetireMicrophone();
        host.Child = null;
        if(!CurrentCompactHeader(header)||!ReferenceEquals(compactContent,host))return;
        int direction = Math.Sign(Order(tab) - Order(compactTab));
        InvalidateFileDropReceipt();
        compactTab = tab;
        RefreshScopedPalette();
        filesSelected = focusFiles;
        RefreshCompactNavigation();

        if(!CurrentCompactHeader(header)||!ReferenceEquals(compactContent,host))return;
        host.Child = tab switch
        {
            CompactTab.Home => home ??= CreateHome(),
            CompactTab.Brightness => CreateBrightnessPage(),
            CompactTab.Player => playerHost = new Viewbox { Child = Player, StretchDirection = StretchDirection.DownOnly },
            CompactTab.Calendar => CreateAgendaPage(),
            CompactTab.System => new PerformancePage(data,sectionFirst,ImpulsePaletteActive,parallel:sectionFirst,
                openFlightRecorder:sectionFirst&&FlightRecorderViewFactory!=null?OpenFlightRecorderProof:null),
            CompactTab.Codex => usage ??= CreateUsagePage(),
            CompactTab.Devices => devicesView ??= Oled.Scroll(devices = new Batteries(Sony, OpenSony, () =>
            {
                // OS discovery finishes after the page opens. Refit this visible page
                // when the real card count or connection state arrives.
                if (Expanded && !PageOpen && compactTab == CompactTab.Devices) UpdateShape();
            },parallel:sectionFirst)),
            CompactTab.Weather => weather ??= CreateWeatherPage(),
            CompactTab.Tools => tools,
            CompactTab.Files => transfer ??= new TransferPage(new ClipBoardPage(clips, captureText, clipGroups,ImpulsePaletteActive,parallel:sectionFirst,templates:clipboardTemplateSession),
                shelf ??= new FileShelf(shelfStorage), VisibleTab(CompactTab.Clipboard),ImpulsePaletteActive,parallel:sectionFirst,openConnect:sectionFirst&&ConnectReceiveControllerFactory!=null?OpenConnectReceive:null,openQueueStatus:sectionFirst&&PhoneQueueStatusProof!=null?OpenPhoneQueueStatusProof:null),
            CompactTab.Mixer => CreateSoundPage(),
            _ => CreateInboxPage()
        };
        if(tab==CompactTab.Home && compactCustomize!=null) compactCustomize.ContextMenu=home?.WidgetMenu;
        if (tab == CompactTab.Files){transfer!.SelectFiles(focusFiles);transfer.SetConnectAvailable(connectCloseCompletion.IsCompletedSuccessfully);}
        if(remember)RememberSection(tab);
        if(!CurrentCompactHeader(header)||!ReferenceEquals(compactContent,host))return;
        if (animate && host.Child is FrameworkElement view) Transition(view, direction * 24);
        UpdateShape();
    }
    // Null in shipped mode; explicitly injected local candidate/fixture only.
    // Test-only Flight Recorder UI owner; ordinary startup never assigns it.
    internal Func<IFlightRecorderViewOwner>? FlightRecorderViewFactory {get;set;}
    void OpenFlightRecorderProof()
    {
        if(!Expanded||PageOpen||!sectionFirst||compactTab!=CompactTab.System||gameActive||sliding||FlightRecorderViewFactory is not {} factory)return;
        var page=new ParallelFlightRecorderPage(factory(),inlineHeader:true);OpenPage(Ui.Pick("Бортовой журнал","Flight Recorder"),page);
    }
    // Detached route fixture only; no ordinary runtime owner assigns it.
    internal PhoneQueueStatusFixture? PhoneQueueStatusProof {get;set;}
    void OpenPhoneQueueStatusProof()
    {
        if(!Expanded||PageOpen||!sectionFirst||compactTab!=CompactTab.Files||gameActive||sliding||dragging||FileDropExcluded||shelf?.DialogOpen==true||PhoneQueueStatusProof is not {} status)return;
        OpenPage(Ui.Pick("Передача на телефон","Phone transfers"),new ParallelConnectQueueStatusPage(status));
    }
    internal Func<IConnectReceiveController>? ConnectReceiveControllerFactory {get;set;}
    internal Func<ConnectFile,string?>? ConnectSavePathFixture {get;set;}
    Task connectCloseCompletion=Task.CompletedTask;
    void RetainConnectClose(Task completion)
    {
        connectCloseCompletion=completion;transfer?.SetConnectAvailable(completion.IsCompletedSuccessfully);
        if(!completion.IsCompletedSuccessfully)_=EnableConnectWhenClosedAsync(completion);
    }
    async Task EnableConnectWhenClosedAsync(Task completion)
    {
        try{await completion;}catch(Exception){return;}
        if(ReferenceEquals(connectCloseCompletion,completion))transfer?.SetConnectAvailable(true);
    }
    void OpenConnectReceive()
    {
        if(!Expanded||PageOpen||!sectionFirst||compactTab!=CompactTab.Files||gameActive||sliding||!connectCloseCompletion.IsCompletedSuccessfully||ConnectReceiveControllerFactory is not {} factory)return;
        var controller=factory();
        if(controller.Snapshot.State==ConnectReceiveState.Stopping)
        {RetainConnectClose(ParallelConnectReceivePage.WaitForTerminalAsync(controller));return;}
        var page=new ParallelConnectReceivePage(controller,ConnectSavePathFixture);
        OpenPage(Ui.Pick("Connect", "Connect"),page);
    }
    internal Func<bool,Task<List<MonitorBrightness.Entry>>>? ReadBrightness {get;set;}
    internal Func<MonitorLayoutController>? MonitorControllerFactory {get;set;}
    internal Func<MonitorProfileStore>? MonitorProfileStoreFactory {get;set;}
    ScrollViewer CreateBrightnessPage()
    {
        var page=new BrightnessPanel(ReadBrightness,sectionFirst,sectionFirst?OpenMonitorLayout:null);
        page.SectionHeightChanged+=()=>{if(Expanded&&!PageOpen&&compactTab==CompactTab.Brightness)UpdateShape();};
        return Oled.Scroll(page);
    }
    void OpenMonitorLayout()
    {
        if(!sectionFirst||compactTab!=CompactTab.Brightness||gameActive||sliding)return;
        var profiles=MonitorProfileStoreFactory?.Invoke()??(MonitorControllerFactory==null?MonitorProfileStore.ForUser():null);
        var page=new ParallelMonitorLayout(MonitorControllerFactory?.Invoke()??MonitorLayoutController.Shared,profiles);
        OpenPage(Ui.Pick("Яркость","Brightness"),page);
    }
    internal Audio.MicrophoneController? MicrophoneCandidate {get;set;}
    internal Func<bool>? MicrophoneRouteProof {get;set;}
    SoundAndDisplay CreateSoundPage()
    {
        SoundAndDisplay? page=null;
        page=new(parallel:sectionFirst,sony:sectionFirst?Sony:null,openSony:OpenSony,
            contentChanged:()=>{if(Expanded&&!PageOpen&&SelectedTab==CompactTab.Mixer)UpdateShape();},
            microphone:sectionFirst?MicrophoneCandidate:null,
            microphoneRouteSafe:()=>page!=null&&ReferenceEquals(CurrentWidget,page)&&
                (MicrophoneRouteProof?.Invoke()??(IsVisible&&Expanded&&!PageOpen&&!preview&&!gameActive&&!sliding&&!dragging&&!ClipboardSessionLocked&&SelectedTab==CompactTab.Mixer)));
        return page;
    }
    InboxPage CreateInboxPage()
    {
        var page=new InboxPage(inbox,sectionFirst);
        page.SectionHeightChanged+=()=>{if(Expanded&&!PageOpen&&SelectedTab==CompactTab.Notifications)UpdateShape();};
        return page;
    }
    AgendaPage CreateAgendaPage()
    {
        var page=new AgendaPage(agenda,OpenPage,ClosePage,sectionFirst){VerticalAlignment=VerticalAlignment.Center,Height=sectionFirst?282:248};
        page.SectionHeightChanged+=()=>{if(Expanded&&!PageOpen&&SelectedTab==CompactTab.Calendar)UpdateShape();};
        return page;
    }
    internal void ApplyForecastCity(string value)
    {
        city=value;sectionPreferences=sectionPreferences with{City=value};
        if(deferredDictationPreferences is {} queued)deferredDictationPreferences=queued with{City=value};
        data.SetCity(value);
    }
    WeatherPage CreateWeatherPage()
    {
        var page=new WeatherPage(data,EditCity,sectionFirst);
        if(sectionFirst)page.SaveCityRequested=async(expected,desired)=>{if(CommitForecastCity is not {} save)throw new InvalidOperationException("City persistence unavailable.");await save(expected,desired);};
        page.SectionHeightChanged+=()=>{if(Expanded&&!PageOpen&&SelectedTab==CompactTab.Weather)UpdateShape();QueueDeferredDictationTransitions();};
        page.AmbientGeometryChanged+=UpdateParallelAmbientInk;
        return page;
    }
    UsagePage CreateUsagePage()
    {
        var page=new UsagePage(data,sectionFirst);
        page.SectionHeightChanged+=()=>{if(Expanded&&!PageOpen&&SelectedTab==CompactTab.Codex)UpdateShape();};
        page.AmbientGeometryChanged+=UpdateParallelAmbientInk;
        return page;
    }
    Func<FrameworkElement?>? pinnedRecordingFactory;
    internal Func<FrameworkElement?>? PinnedRecordingFactory
    {
        get=>pinnedRecordingFactory;
        set{pinnedRecordingFactory=value;if(tools!=null)tools.PinnedRecordingFactory=value;}
    }
    bool toolsRefitQueued;
    void QueueToolsRefit()
    {
        if(toolsRefitQueued||!Expanded||PageOpen||!SectionFirstMode||SelectedTab!=CompactTab.Tools)return;
        toolsRefitQueued=true;Dispatcher.BeginInvoke(()=>{toolsRefitQueued=false;if(Expanded&&!PageOpen&&SectionFirstMode&&SelectedTab==CompactTab.Tools)UpdateShape();});
    }
    Func<PinnedUtility,Task<bool>>? persistUtilityPin;
    internal Func<PinnedUtility,Task<bool>>? PersistUtilityPin
    {
        get=>persistUtilityPin;
        set{persistUtilityPin=value;ConnectUtilityPin();}
    }
    void ConnectUtilityPin()
    {
        if(tools==null)return;tools.PinRequested-=CommitUtilityPin;
        if(persistUtilityPin!=null)tools.PinRequested+=CommitUtilityPin;
    }
    async Task<bool> CommitUtilityPin(PinnedUtility pin)
    {
        if(!ToolsPanel.IsPinnable(pin)||persistUtilityPin==null||!await persistUtilityPin(pin))return false;
        sectionPreferences=Preferences.PatchPinnedUtility(sectionPreferences,pin);return true;
    }
    void ConfigureToolsSection()
    {
        if(tools==null)return;
        tools.ConfigureSectionFirst(SectionFirstMode);
        tools.ConfigurePinnedUtility(sectionPreferences.PinnedUtility);ConnectUtilityPin();
        if(!SectionFirstMode)
        {
            tools.DevicesButton.Visibility=compactMode&&VisibleTab(CompactTab.Devices)?Visibility.Collapsed:Visibility.Visible;
            tools.DisplayButton.Visibility=compactMode&&VisibleTab(CompactTab.Brightness)?Visibility.Collapsed:Visibility.Visible;
        }
    }
}
