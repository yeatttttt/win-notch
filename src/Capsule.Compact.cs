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

    internal static bool Optional(CompactTab tab) => tab is not (CompactTab.Home or CompactTab.Player or CompactTab.Tools or CompactTab.Files);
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
    const double rowHeight = 38;
    Grid? moreTabs;
    Button? moreButton;
    static readonly CompactTab[] Primary = [CompactTab.Home, CompactTab.System, CompactTab.Files,
        CompactTab.Clipboard, CompactTab.Devices, CompactTab.Calendar];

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
    internal const double CompactWidth = 820, CompactHeight = 332, NotchRadius = 50;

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
        workspace.Margin = new(0,6,0,0);
        var host = new DockPanel();
        var header = new Grid { Width = 58, Margin = new(0,0,16,0) };
        var rail = new Border { Child = header, BorderThickness = new(0,0,1,0), Margin = new(18,0,13,0) };
        rail.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        DockPanel.SetDock(rail, Dock.Left);
        var tabs = Enum.GetValues<CompactTab>().OrderBy(Order).ToArray();
        moreTabs = new Grid { Background = Brushes.Black, Visibility = Visibility.Collapsed };
        var choices = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new(18) };
        moreTabs.Children.Add(choices);
        string[] icons = ["\uE943","\uE8D6","\uE9D9","\uE77F","\uE83F","\uEA8F","\uE787","\uE706","\uE90F","\uE8B7","\uE767","\uE80F","\uE706"];
        var navigation = new StackPanel();
        indicator = new TranslateTransform();
        var marker = new Border { Width = 3, Height = 27, CornerRadius = new(2), RenderTransform = indicator,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        marker.SetResourceReference(Border.BackgroundProperty, "Accent");
        foreach (var tab in tabs)
        {
            int index = (int)tab;
            var label = TabName(tab);
            var button = new Button { Content = icons[index], Height = rowHeight, Width = 54,
                Style = (Style)FindResource("LinearNav"), Focusable = false,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 22,
                HorizontalAlignment = HorizontalAlignment.Center, ToolTip = label,
                Visibility = VisibleTab(tab) ? Visibility.Visible : Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_,_) => { ShowCompactTab(tab); if (tab == CompactTab.Files) shelf?.Activate(); };
            compactButtons[index] = button;
            if (Primary.Contains(tab))
            {
                string? path = tab switch
                {
                    CompactTab.System => "M4,4 H20 V20 H4 Z M9,9 H15 V15 H9 Z M7,1 V4 M12,1 V4 M17,1 V4 M7,20 V23 M12,20 V23 M17,20 V23 M1,7 H4 M1,12 H4 M1,17 H4 M20,7 H23 M20,12 H23 M20,17 H23",
                    CompactTab.Devices => "M14,16 H2 V3 H21 V7 M8,16 V20 M5,20 H11 M16,10 H23 V22 H16 Z",
                    _ => null
                };
                if (path != null)
                {
                    var glyph = new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Width = 22, Height = 22,
                        Stretch = Stretch.Uniform, StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round };
                    glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = button });
                    button.Content = glyph;
                }
                navigation.Children.Add(button);
            }
            else
            {
                button.Content = label;
                button.FontFamily = FontFamily;
                button.FontSize = 17;
                button.Width = 235;
                choices.Children.Add(button);
            }
        }
        Button ActionButton(string icon, string label, Action click)
        {
            var button = new Button { Content = icon, ToolTip = label, Height = rowHeight, Width = 54,
                Style = (Style)FindResource("LinearNav"), FontSize = 22, Focusable = false,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_,_) => click();
            navigation.Children.Add(button);
            return button;
        }
        moreButton = ActionButton("\uE712", Ui.Pick("Другие вкладки", "More tabs"), () =>
            moreTabs.Visibility = moreTabs.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
        ActionButton("\uE713", Ui.Pick("Настройки","Settings"), () =>
        {
            moreTabs.Visibility = Visibility.Collapsed;
            SettingsRequested?.Invoke();
        });
        header.Children.Add(navigation);
        header.Children.Add(marker);
        host.Children.Add(rail);
        compactContent = new Border { ClipToBounds = true, Padding = new(3,0,6,0) };
        var pages = new Grid();
        pages.Children.Add(compactContent);
        pages.Children.Add(moreTabs);
        host.Children.Add(pages);
        workspace.Children.Add(host);
        Panel.Children.Add(workspace);
        ShowCompactTab(filesSelected ? CompactTab.Files : VisibleTab(compactTab) ? compactTab : CompactTab.Home, false);
    }

    static int Order(CompactTab tab)
    {
        int index = Array.IndexOf(Primary, tab);
        return index >= 0 ? index : Primary.Length + (int)tab;
    }
    bool VisibleTab(CompactTab tab) => (tab != CompactTab.Codex || data.CodexInstalled == true)
        && (!Optional(tab) || (hiddenTabs & (1 << (int)tab)) == 0);

    double MarkerPosition(CompactTab tab) =>
        (Primary.Count(t => VisibleTab(t) && Order(t) < Order(tab)) + .5) * rowHeight - 13.5;

    internal void ShowCompactTab(CompactTab tab, bool animate = true)
    {
        if (!compactMode || !VisibleTab(tab)) return;
        if (inlineTool) ClosePage();
        EnsureWorkspace();
        moreTabs!.Visibility = Visibility.Collapsed;
        if (tab == compactTab && compactContent!.Child != null) return;
        if (playerHost != null) playerHost.Child = null;
        if (calendar?.Parent is Border calendarHost) calendarHost.Child = null;
        compactContent!.Child = null;
        int direction = Math.Sign(Order(tab) - Order(compactTab));
        compactTab = tab;
        filesSelected = tab == CompactTab.Files;
        workspace!.Width = CompactWidth - 22;
        foreach (var button in compactButtons)
        {
            button.ClearValue(Control.ForegroundProperty);
        }
        moreButton!.ClearValue(Control.ForegroundProperty);
        if (!Primary.Contains(tab)) moreButton.SetResourceReference(Control.ForegroundProperty, "Accent");
        compactButtons[(int)tab].SetResourceReference(Control.ForegroundProperty, "Accent");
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
            _ => Oled.Scroll(new InboxPage(inbox))
        };
        if (animate && compactContent.Child is FrameworkElement view) Transition(view, direction * 24);
        UpdateShape();
    }
}
