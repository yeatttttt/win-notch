using System.Windows.Controls;
using System.Windows.Automation;
using WinNotch.Widgets;

namespace WinNotch.Settings;

public partial class Options : System.Windows.Controls.UserControl
{
    internal event Action<Preferences>? Saved;
    internal event Action? Cancelled;

    static readonly string[] EnglishColors = ["Purple", "Lime", "Blue", "Green", "Pink", "White"];
    readonly string city;
    int accent, theme;

    internal Options(Preferences current)
    {
        InitializeComponent();
        Locale.SelectedIndex = current.English ? 1 : 0;
        city = current.City;
        AutoClipboard.Content = Ui.Pick("Запоминать скопированный текст до выхода", "Keep copied text until exit");
        AutoClipboard.IsChecked = current.AutoClipboard;
        ThemeTitle.Text = Ui.Pick("Тема панели", "Panel theme");
        ChooseTheme(current.Theme);
        TabsTitle.Text = Ui.Pick("Боковые вкладки", "Sidebar tabs");
        foreach (var tab in Enum.GetValues<Capsule.CompactTab>())
        {
            if (!Capsule.Optional(tab)) continue;
            int bit = 1 << (int)tab;
            TabChoices.Children.Add(new CheckBox { Content = Capsule.TabName(tab), Tag = bit, Width = 164,
                IsChecked = (current.HiddenTabs & bit) == 0 });
        }
        Fullscreen.IsChecked = current.Fullscreen;
        Notch.IsChecked = current.Style == CapsuleStyle.Notch;
        Compact.IsChecked = current.Compact;
        GameOverlay.IsChecked = current.GameOverlay;
        Games.Text = current.Games;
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
            GameOverlay.IsChecked == true, metrics, Games.Text.Trim(), shortcut, Locale.SelectedIndex == 1, theme, city, hidden, AutoClipboard.IsChecked == true);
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
