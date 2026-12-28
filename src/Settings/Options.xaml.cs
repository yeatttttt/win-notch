using System.Windows.Controls;
using System.Windows.Automation;
using WinNotch.Widgets;

namespace WinNotch.Settings;

public sealed class OptionsColumns : Panel
{
    const double Gap=16, MinWide=610;
    static bool Wide(double width)=>double.IsFinite(width)&&width>=MinWide;
    protected override Size MeasureOverride(Size available)
    {
        bool wide=Wide(available.Width);
        double width=wide?(available.Width-Gap)/2:available.Width;
        double height=0,desiredWidth=0;
        foreach(UIElement child in Children)
        {
            child.Measure(new Size(width,double.PositiveInfinity));
            height=wide?Math.Max(height,child.DesiredSize.Height):height+child.DesiredSize.Height;
            desiredWidth=Math.Max(desiredWidth,child.DesiredSize.Width);
        }
        return new Size(double.IsFinite(available.Width)?available.Width:desiredWidth,height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        bool wide=Wide(final.Width);double width=wide?(final.Width-Gap)/2:final.Width;
        double y=0;int index=0;
        foreach(UIElement child in Children)
        {
            child.Arrange(new Rect(wide?index*(width+Gap):0,wide?0:y,width,child.DesiredSize.Height));
            y+=child.DesiredSize.Height;index++;
        }
        return final;
    }
}

public partial class Options : System.Windows.Controls.UserControl
{
    internal event Action<Preferences>? Saved;
    internal event Action? Cancelled;

    static readonly string[] EnglishColors = ["Purple", "Lime", "Blue", "Green", "Pink", "White"];
    readonly string city, legacyGames;
    internal StripWidgets SelectedStrip
    {
        get
        {
            StripWidgets selected = StripWidgets.None;
            foreach (CheckBox option in StripChoices.Children)
                if (option.IsChecked == true) selected |= (StripWidgets)option.Tag;
            return selected;
        }
    }
    readonly DockPosition? position;
    readonly Preferences previous;
    int accent, theme;

    async void OpenCodex(object sender, RoutedEventArgs args)
    {
        try
        {
            await Task.Run(() => Process.Start(new ProcessStartInfo("https://developers.openai.com/codex/cli/")
                { UseShellExecute = true })?.Dispose());
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    internal void ShowCodexOptions(bool? installed)
    {
        CodexInstall.Visibility = installed == false ? Visibility.Visible : Visibility.Collapsed;
        var state = installed == true ? Visibility.Visible : Visibility.Collapsed;
        foreach (CheckBox item in StripChoices.Children)
            if ((StripWidgets)item.Tag == StripWidgets.Codex) item.Visibility = state;
        foreach (CheckBox item in TabChoices.Children)
            if ((int)item.Tag == (1 << (int)Capsule.CompactTab.Codex)) item.Visibility = state;
    }

    internal Options(Preferences current, Integration.LiveData? feeds = null)
    {
        InitializeComponent();
        previous = current;
        Locale.SelectedIndex = current.English ? 1 : 0;
        city = current.City;
        position = current.Position;
        AutoClipboard.Content = Ui.Pick("Хранить текст и картинки буфера до выхода", "Keep copied text and images until exit");
        AutoClipboard.IsChecked = current.AutoClipboard;
        ThemeTitle.Text = Ui.Pick("Тема панели", "Panel theme");
        ChooseTheme(current.Theme);
        TabsTitle.Text = Ui.Pick("Боковые вкладки", "Sidebar tabs");
        foreach (var tab in Enum.GetValues<Capsule.CompactTab>())
        {
            if (!Capsule.Optional(tab)) continue;
            int bit = 1 << (int)tab;
            TabChoices.Children.Add(new CheckBox { Content = Capsule.TabName(tab), Tag = bit, Width = 145,
                IsChecked = (current.HiddenTabs & bit) == 0 });
        }
        Fullscreen.IsChecked = current.Fullscreen;
        Notch.IsChecked = current.Style == CapsuleStyle.Notch;
        Compact.IsChecked = current.Compact;
        GameOverlay.IsChecked = current.GameOverlay;
        legacyGames = current.Games;
        StripTitle.Text = Ui.Pick("Свёрнутая капсула", "Collapsed capsule");
        CollapsedCodec.IsChecked=current.ShowCollapsedCodec;
        BatteryThresholdTitle.Text=Ui.Pick("Порог низкого заряда","Low battery threshold");
        BatteryThresholdHint.Text=Ui.Pick("В свёрнутой капсуле отображаются только устройства с зарядом ниже порога. 0% отключает индикаторы.","Only devices below this level appear in the collapsed capsule. 0% disables indicators.");
        BatteryThreshold.Value=Math.Clamp(current.LowBatteryThreshold,0,100);
        AutomationProperties.SetName(BatteryThreshold,BatteryThresholdTitle.Text);
        void ShowThreshold()=>BatteryThresholdValue.Text=BatteryThreshold.Value==0?Ui.Pick("Выкл.","Off"):$"{BatteryThreshold.Value:0}%";
        BatteryThreshold.ValueChanged+=(_,_)=>ShowThreshold();
        ShowThreshold();
        void AddWidget(StripWidgets flag, string label) =>
            StripChoices.Children.Add(new CheckBox { Content = label, Tag = flag, Width = 145, IsChecked = current.Strip.HasFlag(flag) });
        AddWidget(StripWidgets.Player, Ui.Pick("Плеер", "Player"));
        AddWidget(StripWidgets.Codex, "Codex");
        AddWidget(StripWidgets.Timer, Ui.Pick("Таймер", "Timer"));
        AddWidget(StripWidgets.Clock, Ui.Pick("Часы", "Clock"));
        AddWidget(StripWidgets.Devices, Ui.Pick("Заряд устройств", "Device batteries"));
        AddWidget(StripWidgets.Weather, Ui.Pick("Погода", "Weather"));
        AddWidget(StripWidgets.Cpu, "CPU");
        AddWidget(StripWidgets.Gpu, "GPU");
        AddWidget(StripWidgets.Ram, "RAM");
        MissingCodex.Text = Ui.Pick("Codex не найден", "Codex not found");
        DownloadCodex.Content = Ui.Pick("Скачать Codex ↗", "Get Codex ↗");
        DownloadCodex.ToolTip = Ui.Pick("Открыть инструкции OpenAI по установке Codex CLI", "Open OpenAI’s Codex CLI installation guide");
        if (feeds != null)
        {
            void Refresh() => ShowCodexOptions(feeds.CodexInstalled);
            Refresh();
            Loaded += (_,_) => { feeds.CodexInstallationChanged += Refresh; Refresh(); };
            Unloaded += (_,_) => feeds.CodexInstallationChanged -= Refresh;
        }
        Shortcut.Text = current.GameShortcut;
        Cpu.IsChecked = current.Metrics.HasFlag(GameMetrics.Cpu);
        Gpu.IsChecked = current.Metrics.HasFlag(GameMetrics.Gpu);
        Ram.IsChecked = current.Metrics.HasFlag(GameMetrics.Ram);
        Battery.IsChecked = current.Metrics.HasFlag(GameMetrics.Battery);
        Clock.IsChecked = current.Metrics.HasFlag(GameMetrics.Clock);
        ChooseAccent(current.Accent);
        Hover.IsChecked = current.HoverToOpen;
        Visualizer.IsChecked = current.Visualizer;
        Alerts.IsChecked = current.Alerts;
        Loaded += async (_,_) =>
        {
            try { Startup.IsChecked = await Task.Run(Preferences.Startup); Save.IsEnabled = true; Startup.IsEnabled = true; }
            catch (Exception ex) { Error.Text = ex.Message; Startup.IsEnabled = false; }
        };
    }

    void ChooseTheme(int value)
    {
        theme = Math.Clamp(value, 0, 2);
        Themes.Children.Clear();
        string[] labels = [Ui.Pick("Чёрная", "Black"), Ui.Pick("Сумерки", "Dusk"), Ui.Pick("Океан", "Ocean")];
        for (int i = 0; i < labels.Length; i++)
        {
            int choice = i;
            var button = new Button { Content = (theme == i ? "✓  " : "") + labels[i], Margin = new(0,0,5,0) };
            button.Click += (_,_) => ChooseTheme(choice);
            Themes.Children.Add(button);
        }
    }

    void ChooseAccent(int value)
    {
        accent = Math.Clamp(value, 0, Oled.Accents.Length - 1);
        Palette.Children.Clear();
        for (int index = 0; index < Oled.Accents.Length; index++)
        {
            int choice = index;
            string name = Ui.English ? EnglishColors[index] : Oled.Accents[index].Name;
            var circle = new Border
            {
                Background = Oled.Accent(index), Width = 17, Height = 17, CornerRadius = new CornerRadius(9),
                Child = index == accent ? new TextBlock
                {
                    Text = "✓", Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center
                } : null
            };
            var button = new Button { Content = circle, ToolTip = name, Margin = new(0,0,4,0), Padding = new(4) };
            AutomationProperties.SetName(button, index == accent ? Ui.Pick($"{name}, выбран", $"{name}, selected") : name);
            button.Click += (_,_) => ChooseAccent(choice);
            Palette.Children.Add(button);
        }
    }

    private void Cancel(object sender, RoutedEventArgs e) => Cancelled?.Invoke();

    private async void Apply(object sender, RoutedEventArgs e)
    {
        string shortcut = Shortcut.Text.Trim();
        if (!Windowing.ShortcutKeys.TryParse(shortcut, out _))
        {
            Error.Text = Ui.Pick("Укажите сочетание с Alt или Ctrl и клавишей, например Alt+=.", "Use Alt or Ctrl with a key, for example Alt+=.");
            Shortcut.Focus();
            return;
        }
        Error.Text = "";
        GameMetrics metrics = 0;
        if (Cpu.IsChecked == true) metrics |= GameMetrics.Cpu;
        if (Gpu.IsChecked == true) metrics |= GameMetrics.Gpu;
        if (Ram.IsChecked == true) metrics |= GameMetrics.Ram;
        if (Battery.IsChecked == true) metrics |= GameMetrics.Battery;
        if (Clock.IsChecked == true) metrics |= GameMetrics.Clock;
        int hidden = 0;
        foreach (CheckBox choice in TabChoices.Children)
            if (choice.IsChecked != true) hidden |= (int)choice.Tag;
        var next = new Preferences(Fullscreen.IsChecked == true,
            Visualizer.IsChecked == true, Alerts.IsChecked == true, Hover.IsChecked == true,
            Notch.IsChecked == true ? CapsuleStyle.Notch : CapsuleStyle.Island, Compact.IsChecked == true, accent,
            GameOverlay.IsChecked == true, metrics, legacyGames, shortcut, Locale.SelectedIndex == 1, theme, city, hidden, AutoClipboard.IsChecked == true, position, SelectedStrip, previous.RecordSystem, previous.RecordMic, previous.VideoHeight, previous.VideoFps, previous.VideoMbps, CollapsedCodec.IsChecked == true,(int)BatteryThreshold.Value);
        bool auto = Startup.IsChecked == true;
        Save.IsEnabled = false;
        try
        {
            await Task.Run(() => next.Save(auto));
            Saved?.Invoke(next);
        }
        catch (Exception ex) { Error.Text = ex.Message; Save.IsEnabled = true; }
    }
}
