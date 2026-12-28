using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Animation;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;

namespace WinNotch;

public partial class Capsule
{
    internal enum CompactTab { Codex, Player, System, Clipboard, Devices, Notifications, Calendar, Weather, Tools, Files, Mixer, Home, Brightness, Settings }

    internal static string TabName(CompactTab tab) => tab switch
    {
        CompactTab.Home => Ui.Pick("Главная", "Home"),
        CompactTab.Settings => Ui.Pick("Настройки", "Settings"),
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

    internal static bool Optional(CompactTab tab) => tab is not (CompactTab.Home or CompactTab.Player or CompactTab.Tools or CompactTab.Files or CompactTab.Settings);
    readonly List<string> clipGroups = [];
    internal void LoadClipGroups(string[] names) => clipGroups.AddRange(names);
    readonly List<ClipBoardPage.Snippet> clips = [];
    readonly Agenda agenda;
    int hiddenTabs;
    string city = "";
    Brush surface = Brushes.Black;
    UsagePage? usage;
    WeatherPage? weather;
    Batteries? devices;
    ScrollViewer? devicesView;
    double rowHeight;

    readonly NotificationInbox inbox = new();
    readonly GameStrip gameStrip = new();
    readonly Button[] compactButtons = new Button[Enum.GetValues<CompactTab>().Length];
    Viewbox? playerHost;
    Border? compactContent;
    TranslateTransform? indicator;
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
    const double CompactWidth = 644;
    internal Func<FrameworkElement>? SettingsFactory;
    internal bool SettingsTabExpanded => compactMode && compactTab==CompactTab.Settings && workspace!=null && Expanded && !PageOpen;
    internal Size SettingsTabSize => workspace==null?new(CompactWidth,332):new(workspace.Width+22,workspace.Height+28);
    internal bool SidebarSettingsVisible => compactButtons[(int)CompactTab.Settings]?.Visibility==Visibility.Visible;
    internal void OpenSettingsTab()
    {
        if(PageOpen)ClosePage();
        if(!Expanded)Toggle();
        ShowCompactTab(CompactTab.Settings);
    }
    internal void RefreshSettingsTab()
    {
        if(!compactMode || compactTab!=CompactTab.Settings || compactContent==null)return;
        compactContent.Child=null;
        ShowCompactTab(CompactTab.Settings,false);
    }
    void SizeSettingsTab()
    {
        if(workspace==null || compactContent?.Child is not FrameworkElement view)return;
        var dpi=VisualTreeHelper.GetDpi(this);
        double availableWidth=dockScreen is { } display?display.WorkArea.Width/dpi.DpiScaleX:1920;
        double availableHeight=dockScreen is { } screen?screen.WorkArea.Height/dpi.DpiScaleY:1080;
        double targetWidth=Math.Min(850,Math.Max(360,availableWidth-64));
        workspace.Width=targetWidth-22;
        view.Measure(new Size(Math.Max(160,workspace.Width-171),double.PositiveInfinity));
        workspace.Height=Math.Min(Math.Max(304,view.DesiredSize.Height+8),Math.Max(220,availableHeight-92));
        Body.Height=Math.Max(376,workspace.Height+64);
        ResizePageHost();
    }

    internal void Configure(Preferences preferences)
    {
        Oled.Apply(Resources, preferences.Accent);
        strip = preferences.Strip & StripWidgets.All;
        showCollapsedCodec=preferences.ShowCollapsedCodec;
        data.SetBatteryThreshold(preferences.LowBatteryThreshold);
        readings?.Configure(AvailableStrip);
        if (!StripPlayer && !SystemNotice) toast.Stop();
        gameMetrics = preferences.Metrics & GameMetrics.All;
        surface = preferences.Theme switch
        {
            1 => new LinearGradientBrush(Color.FromRgb(35,25,55), Color.FromRgb(10,9,17), 40),
            2 => new LinearGradientBrush(Color.FromRgb(11,39,51), Color.FromRgb(6,13,22), 65),
            _ => Brushes.Black
        };
        bool rebuild = captureText != preferences.AutoClipboard || hiddenTabs != preferences.HiddenTabs || city != preferences.City;
        hiddenTabs = preferences.HiddenTabs;
        city = preferences.City ?? "";
        data.SetCity(city);
        captureText = preferences.AutoClipboard;
        ConfigureClipboard();
        bool translate = Ui.English != preferences.English;
        if (translate)
        {
            Ui.Apply(Resources, preferences.English);
            Player.RefreshLanguage();
            tools?.RefreshLanguage();
        }
        if (compactMode != preferences.Compact || translate || rebuild)
        {
            compactMode = preferences.Compact;
            if (translate || rebuild)
            {
                home = null;
                usage = null;
                weather = null;
                devices?.Dispose();
                devices = null;
                devicesView = null;
            }
            if (inlineTool) ClosePage();
            if (workspace != null)
            {
                if (playerHost != null) playerHost.Child = null;
                if (calendar?.Parent is Border calendarHost) calendarHost.Child = null;
                if (workspaceContent != null) workspaceContent.Content = null;
                if (compactContent != null) compactContent.Child = null;
                Panel.Children.Remove(workspace);
                workspace = null;
                if (translate) calendar = null;
                workspaceContent = null;
                compactContent = null;
                playerHost = null;
                if (Expanded) EnsureWorkspace();
            }
        }
        UpdateShape();
    }

    internal void SetGameActive(bool active)
    {
        if (gameActive == active) return;
        gameActive = active;
        if (active)
        {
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
        Body.Background = show ? GameBackground : Expanded && !PageOpen ? surface : Brushes.Black;
    }

    static readonly Brush GameBackground = Oled.BrushFrom("#D0090911");

    void BuildCompact()
    {
        workspace!.Height = 304;
        workspace.Width = CompactWidth - 22;
        workspace.Margin = new(0,12,0,0);
        var host = new DockPanel();
        var header = new Grid { Width = 150, Margin = new(0,0,12,0) };
        DockPanel.SetDock(header, Dock.Left);
        var tabs = Enum.GetValues<CompactTab>().OrderBy(Order).ToArray();
        rowHeight = Math.Min(38, workspace.Height / tabs.Count(VisibleTab));
        string[] icons = ["\uE943","\uE8D6","\uE9D9","\uE77F","\uE83F","\uEA8F","\uE787","\uE706","\uE90F","\uE8B7","\uE767","\uE80F","\uE706","\uE713"];
        var navigation = new StackPanel();
        indicator = new TranslateTransform();
        var marker = new Border { Width = 3, Height = 15, CornerRadius = new(2), RenderTransform = indicator,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        marker.SetResourceReference(Border.BackgroundProperty, "Accent");
        foreach (var tab in tabs)
        {
            int index = (int)tab;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Width = 124 };
            content.Children.Add(new TextBlock { Text = icons[index], FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 15, Width = 27, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = TabName(tab), FontSize = 13 });
            var button = new Button { Content = content, Height = rowHeight, Focusable = false, BorderThickness = new(0),
                Padding = new(0), Visibility = VisibleTab(tab) ? Visibility.Visible : Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetName(button, TabName(tab));
            button.Click += (_,_) => { ShowCompactTab(tab); if (tab == CompactTab.Files) shelf?.Activate(); };
            compactButtons[index] = button;
            navigation.Children.Add(button);
        }
        header.Children.Add(navigation);
        header.Children.Add(marker);
        host.Children.Add(header);
        compactContent = new Border { ClipToBounds = true, Padding = new(3,0,6,0) };
        host.Children.Add(compactContent);
        workspace.Children.Add(host);
        Panel.Children.Add(workspace);
        ShowCompactTab(filesSelected ? CompactTab.Files : VisibleTab(compactTab) ? compactTab : CompactTab.Home, false);
    }

    static int Order(CompactTab tab) => tab == CompactTab.Home ? -1 : (int)tab;
    bool VisibleTab(CompactTab tab) => (tab != CompactTab.Codex || data.CodexInstalled == true)
        && (!Optional(tab) || (hiddenTabs & (1 << (int)tab)) == 0);

    double MarkerPosition(CompactTab tab) =>
        (Enum.GetValues<CompactTab>().Count(t => VisibleTab(t) && Order(t) < Order(tab)) + .5) * rowHeight - 7.5;

    internal void ShowCompactTab(CompactTab tab, bool animate = true)
    {
        if (!compactMode || !VisibleTab(tab)) return;
        if (inlineTool) ClosePage();
        EnsureWorkspace();
        if (tab == compactTab && compactContent!.Child != null) return;
        if (playerHost != null) playerHost.Child = null;
        if (calendar?.Parent is Border calendarHost) calendarHost.Child = null;
        compactContent!.Child = null;
        int direction = Math.Sign(Order(tab) - Order(compactTab));
        compactTab = tab;
        filesSelected = tab == CompactTab.Files;
        workspace!.Width = CompactWidth - 22;workspace.Height=304;
        foreach (var button in compactButtons)
        {
            button.Background = Brushes.Transparent;
            button.Foreground = Brushes.DarkGray;
        }
        compactButtons[(int)tab].Foreground = Brushes.White;
        compactButtons[(int)tab].Background = Oled.BrushFrom("#27FFFFFF");
        double from = indicator!.Y;
        indicator.BeginAnimation(TranslateTransform.YProperty, null);
        indicator.Y = MarkerPosition(tab);
        if (animate && SystemParameters.ClientAreaAnimation)
            indicator.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, indicator.Y, TimeSpan.FromMilliseconds(240))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        compactContent.Child = tab switch
        {
            CompactTab.Home => home ??= CreateHome(),
            CompactTab.Brightness => Oled.Scroll(new BrightnessPanel()),
            CompactTab.Player => playerHost = new Viewbox { Child = Player, StretchDirection = StretchDirection.DownOnly },
            CompactTab.Calendar => new AgendaPage(agenda, OpenPage, ClosePage) { VerticalAlignment = VerticalAlignment.Center, Height = 248 },
            CompactTab.System => new PerformancePage(data),
            CompactTab.Codex => usage ??= new UsagePage(data),
            CompactTab.Clipboard => new ClipBoardPage(clips, captureText, clipGroups),
            CompactTab.Devices => devicesView ??= Oled.Scroll(devices = new Batteries(Sony, OpenSony)),
            CompactTab.Weather => weather ??= new WeatherPage(data, EditCity),
            CompactTab.Tools => tools,
            CompactTab.Files => shelf ??= new FileShelf(shelfStorage),
            CompactTab.Mixer => new SoundAndDisplay(),
            CompactTab.Settings => SettingsFactory?.Invoke() ?? new Options(new Preferences(),data),
            _ => Oled.Scroll(new InboxPage(inbox))
        };
        if(tab==CompactTab.Settings)SizeSettingsTab();
        else if(!IsVisible)RestorePageHost();
        if (animate && compactContent.Child is FrameworkElement view) Transition(view, direction * 24);
        UpdateShape();
    }
}
