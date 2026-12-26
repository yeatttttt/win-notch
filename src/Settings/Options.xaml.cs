using System.Linq;

namespace WinNotch.Settings;

public partial class Options : System.Windows.Controls.UserControl
{
    internal event Action<Preferences>? Saved;
    internal event Action? Cancelled;
    record Monitor(string Id, string Label);

    internal Options(Preferences current)
    {
        InitializeComponent();
        Screens.Items.Add(new Monitor("", "Основной экран Windows"));
        int n = 0;
        foreach (var s in Windowing.Display.All())
            Screens.Items.Add(new Monitor(s.DeviceName, $"Экран {++n}   ·   {s.Bounds.Width} × {s.Bounds.Height}" + (s.Primary ? "   ·   основной" : "")));
        Screens.SelectedValue = current.Monitor;
        if (Screens.SelectedIndex < 0)
        {
            Screens.Items.Add(new Monitor(current.Monitor, "Отключённый экран"));
            Screens.SelectedIndex = Screens.Items.Count-1;
        }
        Fullscreen.IsChecked = current.Fullscreen;
        StyleChoice.SelectedIndex = current.Style == CapsuleStyle.Notch ? 1 : 0;
        Hover.IsChecked = current.HoverToOpen;
        Visualizer.IsChecked = current.Visualizer;
        Alerts.IsChecked = current.Alerts;
        Loaded += async (_,_) =>
        {
            try { Startup.IsChecked = await Task.Run(Preferences.Startup); Save.IsEnabled = true; Startup.IsEnabled = true; }
            catch (Exception ex) { Error.Text = ex.Message; Startup.IsEnabled = false; }
        };
    }

    private void Cancel(object sender, RoutedEventArgs e) => Cancelled?.Invoke();

    private async void Apply(object sender, RoutedEventArgs e)
    {
        var screen = Screens.SelectedItem as Monitor ??
            Screens.Items.Cast<Monitor>().FirstOrDefault(s => string.Equals(s.Id, Screens.Text.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.Label, Screens.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (screen == null) { Error.Text = "Выберите экран из списка или вставьте его идентификатор."; return; }
        var next = new Preferences(screen.Id, Fullscreen.IsChecked == true,
            Visualizer.IsChecked == true, Alerts.IsChecked == true, Hover.IsChecked == true,
            StyleChoice.SelectedIndex == 1 ? CapsuleStyle.Notch : CapsuleStyle.Island);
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
