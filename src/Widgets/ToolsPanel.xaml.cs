using System.Runtime.InteropServices;
using Windows.System;

namespace WinNotch.Widgets;

public partial class ToolsPanel : System.Windows.Controls.UserControl, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Toolbox toolbox = new();
    Voice.VoiceNote? voice;
    TimeSpan duration = TimeSpan.FromMinutes(25), remaining = TimeSpan.FromMinutes(25);
    long deadline;
    bool coffee;
    internal event Action? Media, Settings, Finished;

    public ToolsPanel()
    {
        InitializeComponent();
        timer.Tick += (_, _) =>
        {
            remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
            if (remaining <= TimeSpan.Zero)
            {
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
        int seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        TimeLabel.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        TimerButton.Content = timer.IsEnabled ? "Пауза" : "Старт";
    }

    void Adjust(int minutes)
    {
        duration = TimeSpan.FromMinutes(Math.Clamp(duration.TotalMinutes + minutes, 1, 180));
        remaining = timer.IsEnabled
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
        remaining = duration;
        Status.Text = "";
        RefreshTimer();
    }

    void TimerClick(object sender, RoutedEventArgs e)
    {
        if (timer.IsEnabled) timer.Stop();
        else
        {
            if (remaining <= TimeSpan.Zero) remaining = duration;
            SetDeadline();
            Status.Text = "";
            timer.Start();
        }
        RefreshTimer();
    }

    void CoffeeClick(object sender, RoutedEventArgs e)
    {
        const uint continuous = 0x80000000, systemRequired = 1;
        if (SetThreadExecutionState(continuous | (coffee ? 0u : systemRequired)) == 0)
        {
            Status.Text = "Режим недоступен";
            return;
        }
        coffee = !coffee;
        Coffee.Content = coffee ? "Кофе · вкл." : "Кофе · выкл.";
        Status.Text = "";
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
    async void PhoneClick(object sender, RoutedEventArgs e) => await Launch(
        "ms-settings:mobile-devices-addphone-direct", "Телефон недоступен");
    void ClipboardClick(object sender, RoutedEventArgs e) => toolbox.ShowClipboard();
    void NotesClick(object sender, RoutedEventArgs e) => toolbox.ShowNotes();
    void ShelfClick(object sender, RoutedEventArgs e) => toolbox.ShowShelf();
    void LinkClick(object sender, RoutedEventArgs e) => toolbox.ShowLink();
    void QrClick(object sender, RoutedEventArgs e) => toolbox.ShowQr();
    void OcrClick(object sender, RoutedEventArgs e) => toolbox.ShowImageTool(false);
    void ColorClick(object sender, RoutedEventArgs e) => toolbox.ShowImageTool(true);
    void VoiceClick(object sender, RoutedEventArgs e)
    {
        if (voice != null) { voice.Activate(); return; }
        voice = new Voice.VoiceNote();
        voice.Closed += (_, _) => voice = null;
        voice.Show();
    }

    public void Dispose()
    {
        timer.Stop();
        if (coffee) SetThreadExecutionState(0x80000000);
        toolbox.Dispose();
        voice?.Close();
    }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
}
