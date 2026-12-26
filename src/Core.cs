using WinNotch.Media;
using WinNotch.Integration;
using WinNotch.Windowing;
using WinNotch.Settings;
using WinNotch.Audio;
using WinNotch.Widgets;

namespace WinNotch;

internal sealed class Core : IDisposable
{
    readonly Capsule window = new();
    readonly MediaService media = new(Dispatcher.CurrentDispatcher);
    Track track = new();
    readonly AudioService audio = new(Dispatcher.CurrentDispatcher);
    Meter mini = null!, full = null!;
    bool connected, listening;
    Preferences preferences = new();
    Tray tray = null!;
    internal Tray Icon => tray;
    internal Capsule Window => window;
    Desktop desktop = null!;

    internal void Settings()
    {
        if (desktop.GameActive) return;
        if (tray.Hidden) tray.Toggle();
        window.SetDesktopVisibility(true, false);
        var options = new Options(preferences);
        options.Cancelled += window.ClosePage;
        options.Saved += value => { preferences = value; Apply(); window.ClosePage(); };
        window.OpenPage(Ui.Pick("Настройки", "Settings"), options);
    }

    void Apply()
    {
        window.Configure(preferences);
        window.HoverToOpen = preferences.HoverToOpen;
        window.CapsuleMode = preferences.Style;
        desktop.ConfigureGame(preferences.GameOverlay && preferences.Metrics != 0, preferences.Games, preferences.GameShortcut);
        desktop.Apply("", preferences.Fullscreen, tray.Hidden);
        Update();
    }

    internal void Start(Preferences initial, Func<Task>? checkUpdates = null)
    {
        preferences = initial;
        desktop = new(window);
        tray = new(Settings, Apply, checkUpdates);
        desktop.Resumed += () => { connected = false; audio.Start(); media.Start(); };
        window.SetMaster += level => audio.SetLevel(level);
        window.CitySelected += async city =>
        {
            var next = preferences with { City = city };
            await Task.Run(next.SaveOnly);
            preferences = next;
        };
        window.SettingsRequested += Settings;
        window.Player.Bind(media);
        window.Player.BindAudio(audio);
        window.Player.Meter.Content = full = new Meter(audio);
        window.MouseRightButtonUp += (_,_) => Settings();
        window.MiniMeter.Content = mini = new Meter(audio);
        audio.Changed += state =>
        {
            window.Player.ShowVolume(state);
            window.UpdateVolume(state);
            if (preferences.Alerts && connected && state.Available)
                window.Notify(state.Muted ? Ui.Pick("Звук выключен", "Muted") : Ui.Pick($"Громкость  {state.Level:P0}", $"Volume  {state.Level:P0}"),
                    state.Muted ? "\uE74F" : "\uE767", true);
            connected = state.Available;
        };
        audio.OutputChanged += name => { if (preferences.Alerts) window.Notify(name, "\uE7F6", true); };
        audio.Start();
        window.ModeChanged += Update;
        window.IsVisibleChanged += (_,_) => Update();
        media.Changed += OnTrack;
        Apply();
        window.StartFeeds();
        media.Start();
        window.Dispatcher.BeginInvoke(() =>
        {
            if (window.IsVisible) window.EnsureWorkspace();
        }, DispatcherPriority.ApplicationIdle);
        _ = window.Inbox.Start(false);
    }

    void OnTrack(Track value)
    {
        bool changed = value.Title != track.Title && value.Title.Length > 0 && value.Playing;
        track = value;
        window.Playing = value.Playing || value.SessionId != 0 && value.Toggle;
        window.Player.Display(value);
        if (changed && !window.Expanded && window.IsVisible) window.Notify(value.Title, "\uE8D6");
        else window.UpdateShape();
    }

    void Update()
    {
        bool enabled = preferences.Visualizer && window.IsVisible && track.Playing &&
            !window.SystemNotice && !window.GameVisible && (!window.Expanded || window.PlayerVisible);
        if (enabled != listening) audio.Listen(listening = enabled);
        mini.Run(enabled && !window.Expanded);
        full.Run(enabled && window.Expanded);
        window.Player.RunProgress(window.Expanded && window.PlayerVisible && window.IsVisible);
        if (!window.SystemNotice)
        {
            window.MiniIcon.Text = "\uE8D6";
            window.Caption.Text = track.Title.Length > 0 ? track.Title : track.Source;
            window.MiniCover.ImageSource = track.Art;
        }
    }

    public void Dispose()
    {
        window.StopFeeds();
        tray.Dispose();
        desktop.Dispose();
        audio.Dispose();
        media.Dispose();
    }
}
