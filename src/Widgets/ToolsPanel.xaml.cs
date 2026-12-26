using Windows.System;

namespace WinNotch.Widgets;

public partial class ToolsPanel : System.Windows.Controls.UserControl, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Toolbox toolbox = new();
    readonly Windowing.ColorPicker picker = new();
    TimeSpan duration = TimeSpan.FromMinutes(25), remaining = TimeSpan.FromMinutes(25);
    long deadline;
    readonly Stopwatch stopwatch = new();
    bool countingUp;

    void SwitchClock(object sender, RoutedEventArgs e)
    {
        if (Active) return;
        countingUp = !countingUp;
        SwitchMode.Content = countingUp ? "Таймер" : "Секундомер";
        More.Visibility = Less.Visibility = countingUp ? Visibility.Collapsed : Visibility.Visible;
        ResetClick(sender, e);
    }
    internal bool Active { get; private set; }
    internal event Action? CountdownChanged;
    internal double Fraction => countingUp ? stopwatch.Elapsed.TotalSeconds % 60 / 60 : Math.Clamp(remaining.TotalSeconds / duration.TotalSeconds, 0, 1);
    internal bool Running => timer.IsEnabled;

    void BatteryClick(object sender, RoutedEventArgs e) => Opened?.Invoke("Заряд устройств", new Batteries());

    void Preset(object sender, RoutedEventArgs e)
    {
        if (Active) return;
        if (countingUp) SwitchClock(sender, e);
        var label = (string)((System.Windows.Controls.Button)sender).Content;
        remaining = duration = TimeSpan.FromMinutes(int.Parse(label.Split(' ')[0]));
        TimerClick(sender, e);
    }
    internal event Action? Media, Settings, Finished;
    internal event Action<string, FrameworkElement>? Opened;
    internal event Action<string>? Picked;

    public ToolsPanel()
    {
        InitializeComponent();
        toolbox.Opened += (title, content) => Opened?.Invoke(title, content);
        picker.Picked += value =>
        {
            try { System.Windows.Clipboard.SetText(value); }
            catch (Exception ex) { Trace.TraceWarning(ex.Message); }
            Picked?.Invoke(value);
        };
        picker.Cancelled += () => Picked?.Invoke("Пипетка отменена");
        timer.Tick += (_, _) =>
        {
            if (countingUp) { RefreshTimer(); return; }
            remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
            if (remaining <= TimeSpan.Zero)
            {
                Active = false;
                remaining = TimeSpan.Zero;
                timer.Stop();
                Status.Text = "Время вышло";
                System.Media.SystemSounds.Asterisk.Play();
                Finished?.Invoke();
            }
            RefreshTimer();
        };
    }

    void RefreshTimer()
    {
        SwitchMode.Visibility = Active ? Visibility.Collapsed : Visibility.Visible;
        int seconds = countingUp ? (int)stopwatch.Elapsed.TotalSeconds : (int)Math.Ceiling(remaining.TotalSeconds);
        TimeLabel.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        TimerButton.Content = Running ? "Пауза" : Active ? "Далее" : "Старт";
        TimerTitle.Text = countingUp ? "Секундомер" : Running ? "До " + DateTime.Now.Add(remaining).ToString("HH:mm") : Active ? "Пауза" : "Таймер";
        if (Running) timer.Interval = TimeSpan.FromMilliseconds(countingUp ? 1000 - stopwatch.ElapsedMilliseconds % 1000 : Math.Clamp(remaining.TotalMilliseconds - (seconds-1)*1000, 16, 1000));
        CountdownChanged?.Invoke();
    }

    void Adjust(int minutes)
    {
        if (Running) remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
        duration = TimeSpan.FromMinutes(Math.Clamp(duration.TotalMinutes + minutes, 1, 180));
        remaining = Active
            ? TimeSpan.FromSeconds(Math.Clamp(remaining.TotalSeconds + minutes * 60, 1, 10800))
            : duration;
        if (timer.IsEnabled) SetDeadline();
        RefreshTimer();
    }

    void SetDeadline() => deadline = Stopwatch.GetTimestamp() + (long)(remaining.TotalSeconds * Stopwatch.Frequency);
    void MediaClick(object sender, RoutedEventArgs e) => Media?.Invoke();
    void SettingsClick(object sender, RoutedEventArgs e) => Settings?.Invoke();
    void MoreClick(object sender, RoutedEventArgs e) => Adjust(1);
    void LessClick(object sender, RoutedEventArgs e) => Adjust(-1);

    void ResetClick(object sender, RoutedEventArgs e)
    {
        timer.Stop();
        Active = false;
        stopwatch.Reset();
        remaining = duration;
        Status.Text = "";
        RefreshTimer();
    }

    void TimerClick(object sender, RoutedEventArgs e)
    {
        Active = true;
        if (countingUp)
        {
            if (Running) { stopwatch.Stop(); timer.Stop(); }
            else { stopwatch.Start(); timer.Start(); }
            RefreshTimer();
            return;
        }
        if (Running)
        {
            remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            timer.Stop();
        }
        else
        {
            if (remaining <= TimeSpan.Zero) remaining = duration;
            SetDeadline();
            Status.Text = "";
            timer.Start();
        }
        RefreshTimer();
    }

    async Task Launch(string uri, string error)
    {
        try { Status.Text = await Launcher.LaunchUriAsync(new Uri(uri)) ? "" : error; }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); Status.Text = error; }
    }

    internal event Action? Snipping;

    async void SnipClick(object sender, RoutedEventArgs e)
    {
        Snipping?.Invoke();
        await Task.Delay(350);
        await Launch("ms-screenclip:", "Ножницы недоступны");
    }
    void NotesClick(object sender, RoutedEventArgs e) => toolbox.ShowNotes();
    void ShelfClick(object sender, RoutedEventArgs e) => toolbox.ShowShelf();
    void LinkClick(object sender, RoutedEventArgs e) => toolbox.ShowLink();
    void QrClick(object sender, RoutedEventArgs e) => toolbox.ShowQr();
    void OcrClick(object sender, RoutedEventArgs e) => toolbox.ShowImageTool();
    void ColorClick(object sender, RoutedEventArgs e)
    {
        Snipping?.Invoke();
        Picked?.Invoke(picker.Start() ? "Пипетка · щёлкните по цвету, Esc — отмена" : "Пипетка недоступна");
    }
    void VoiceClick(object sender, RoutedEventArgs e)
    {
        Opened?.Invoke("Диктовка", new Voice.VoiceNote());
    }

    public void Dispose()
    {
        timer.Stop();
        picker.Dispose();
        toolbox.Dispose();
    }

}
