using System.Windows.Controls;
using System.Windows.Automation;
using WinNotch.Widgets;

namespace WinNotch.Settings;

public partial class Options : System.Windows.Controls.UserControl
{
    internal event Action<Preferences>? Saved;
    internal event Action? Cancelled, Saving;

    static readonly string[] EnglishColors = ["Purple", "Lime", "Blue", "Green", "Pink", "White", "Parallel blue"];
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
    VisualPalette visualPalette;

    async void OpenCodex(object sender, RoutedEventArgs args)
    {
        try
        {
            await Task.Run(() => Process.Start(new ProcessStartInfo("https://developers.openai.com/codex/cli/")
                { UseShellExecute = true })?.Dispose());
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    internal void ShowCodexOptions(bool? installed) => RefreshCodexChoices(installed);

    internal Options(Preferences current, Integration.LiveData? feeds = null)
    {
        InitializeComponent();
        previous = current;
        Locale.SelectedIndex = current.English ? 1 : 0;
        city = current.City;
        position = current.Position;
        LockPosition.Content = Ui.Pick("Закрепить положение капсулы", "Lock capsule position");
        LockPosition.IsChecked = position?.Locked == true;
        AutoClipboard.Content = Ui.Pick("Хранить текст и картинки буфера до выхода", "Keep copied text and images until exit");
        AutoClipboard.IsChecked = current.AutoClipboard;
        ThemeTitle.Text = Ui.Pick("Тема панели", "Panel theme");
        ChooseTheme(current.Theme);
        VisualPaletteTitle.Text=Ui.Pick("Палитра системы и буфера","System and clipboard palette");
        ChooseVisualPalette(current.Palette);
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
            StripChoices.Children.Add(new CheckBox { Content = label, Tag = flag, Width = 164, IsChecked = current.Strip.HasFlag(flag) });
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
        InitializeSectionOptions();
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
        string[] labels = [Ui.Pick("OLED", "OLED"), Ui.Pick("Сумерки", "Dusk"), Ui.Pick("Океан", "Ocean")];
        for (int i = 0; i < labels.Length; i++)
        {
            int choice = i;
            var button = new Button { Content = (theme == i ? "✓  " : "") + labels[i], Margin = new(0,0,5,0) };
            button.Click += (_,_) => ChooseTheme(choice);
            Themes.Children.Add(button);
        }
    }

    void ChooseVisualPalette(VisualPalette value)
    {
        visualPalette=Enum.IsDefined(value)?value:VisualPalette.Classic;
        VisualPaletteChoices.Children.Clear();
        foreach(var choice in Enum.GetValues<VisualPalette>())
        {
            string label=choice==VisualPalette.Impulse?Ui.Pick("Импульс","Impulse"):Ui.Pick("Текущая","Classic");
            bool selected=choice==visualPalette;
            var button=new Button{Content=label,Tag=choice,Margin=new(0,0,5,0),Padding=new(8,3,8,3),MinHeight=25};
            if(selected)button.SetResourceReference(Control.BackgroundProperty,"LinearPressed");
            AutomationProperties.SetName(button,label);AutomationProperties.SetItemStatus(button,selected?Ui.Pick("Выбрано","Selected"):"");
            button.ToolTip=choice==VisualPalette.Impulse?Ui.Pick("Тестовая палитра только для системы и буфера. Акцент и данные не изменяются.","Pilot palette for System and Clipboard only. Accent and data are unchanged."):Ui.Pick("Вернуть прежние цвета","Restore previous colors");
            button.Click+=(_,_)=>ChooseVisualPalette(choice);VisualPaletteChoices.Children.Add(button);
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
        var next=CapturePreferences();
        bool auto = Startup.IsChecked == true;
        Save.IsEnabled = false;
        try
        {
            Saving?.Invoke();
            await next.SaveOptionsAsync(previous,auto);
            Saved?.Invoke(next);
        }
        catch (Exception ex) { Error.Text = ex.Message; Save.IsEnabled = true; }
    }

    // Pure snapshot for the editor and synthetic tests: applying a layout choice
    // must not erase the old Home/pin/navigation preferences used for rollback.
    internal Preferences CapturePreferences()
    {
        GameMetrics metrics = 0;
        if (Cpu.IsChecked == true) metrics |= GameMetrics.Cpu;
        if (Gpu.IsChecked == true) metrics |= GameMetrics.Gpu;
        if (Ram.IsChecked == true) metrics |= GameMetrics.Ram;
        if (Battery.IsChecked == true) metrics |= GameMetrics.Battery;
        if (Clock.IsChecked == true) metrics |= GameMetrics.Clock;
        return previous with
        {
            Fullscreen=Fullscreen.IsChecked==true,Visualizer=Visualizer.IsChecked==true,Alerts=Alerts.IsChecked==true,HoverToOpen=Hover.IsChecked==true,
            Style=Notch.IsChecked==true?CapsuleStyle.Notch:CapsuleStyle.Island,Compact=Compact.IsChecked==true,Accent=accent,
            GameOverlay=GameOverlay.IsChecked==true,Metrics=metrics,Games=legacyGames,GameShortcut=Shortcut.Text.Trim(),
            English=Locale.SelectedIndex==1,Theme=theme,Palette=visualPalette,City=city,HiddenTabs=legacyHiddenDraft,AutoClipboard=AutoClipboard.IsChecked==true,
            Position=(position??new()) with { Locked=LockPosition.IsChecked==true },Strip=SelectedStrip,ShowCollapsedCodec=CollapsedCodec.IsChecked==true,
            LowBatteryThreshold=(int)BatteryThreshold.Value,ShowPlayerTab=legacyPlayerDraft,ShowCodexTab=legacyCodexDraft,
            SectionFirst=SectionFirstMode.IsChecked==true,SectionHiddenTabs=sectionHiddenDraft,StartupSection=startupDraft,Density=DraftDensity,
            CollapsedMediaTitle=detailMedia.IsChecked==true,CollapsedQuotaReset=detailReset.IsChecked==true,
            CollapsedWeatherTemperature=detailWeather.IsChecked==true,CollapsedBatteryPercent=detailBattery.IsChecked==true
        };
    }
}
