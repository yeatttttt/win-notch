namespace WinNotch.Settings;

public partial class Options : Window
{
    internal event Action<Preferences>? Saved;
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
        Hover.IsChecked = current.HoverToOpen;
        Visualizer.IsChecked = current.Visualizer;
        Alerts.IsChecked = current.Alerts;
        Loaded += async (_,_) =>
        {
            try { Startup.IsChecked = await Task.Run(Preferences.Startup); Save.IsEnabled = true; Startup.IsEnabled = true; }
            catch (Exception ex) { Error.Text = ex.Message; Startup.IsEnabled = false; }
        };
    }

    private void Cancel(object sender, RoutedEventArgs e) => Close();

    private async void Apply(object sender, RoutedEventArgs e)
    {
        var next = new Preferences((string)Screens.SelectedValue, Fullscreen.IsChecked == true,
            Visualizer.IsChecked == true, Alerts.IsChecked == true, Hover.IsChecked == true);
        bool auto = Startup.IsChecked == true;
        Save.IsEnabled = false;
        try
        {
            await Task.Run(() => next.Save(auto));
            Saved?.Invoke(next);
            Close();
        }
        catch (Exception ex) { Error.Text = ex.Message; Save.IsEnabled = true; }
    }
}
