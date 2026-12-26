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
        if (tray.Hidden) tray.Toggle();
        if (!window.IsVisible) window.Show();
        var options = new Options(preferences);
        options.Cancelled += window.ClosePage;
        options.Saved += value => { preferences = value; Apply(); window.ClosePage(); };
        window.OpenPage("Настройки", options);
    }

    void Apply()
    {
        window.HoverToOpen = preferences.HoverToOpen;
        window.CapsuleMode = preferences.Style;
        desktop.Apply(preferences.Monitor, preferences.Fullscreen, tray.Hidden);
        Update();
    }

    internal void Start(Preferences initial, Func<Task>? checkUpdates = null)
    {
        preferences = initial;
        desktop = new(window);
        tray = new(Settings, Apply, checkUpdates);
        desktop.Resumed += () => { connected = false; audio.Start(); media.Start(); };
        window.Player.Settings += Settings;
        window.SettingsRequested += Settings;
        window.Player.Bind(media);
        window.Player.BindAudio(audio);
        window.Player.Meter.Content = full = new Meter(audio);
        window.MouseRightButtonUp += (_,_) => Settings();
        window.MiniMeter.Content = mini = new Meter(audio);
        audio.Changed += state =>
        {
            window.Player.ShowVolume(state);
            if (preferences.Alerts && connected && state.Available)
                window.Notify(state.Muted ? "Звук выключен" : $"Громкость  {state.Level:P0}",
                    state.Muted ? "\uE74F" : "\uE767");
            connected = state.Available;
        };
        audio.OutputChanged += name => { if (preferences.Alerts) window.Notify(name, "\uE7F6"); };
        audio.Start();
        window.ModeChanged += Update;
        window.IsVisibleChanged += (_,_) => Update();
        media.Changed += OnTrack;
        Apply();
        media.Start();
    }

    void OnTrack(Track value)
    {
        bool changed = value.Title != track.Title && value.Title.Length > 0 && value.Playing;
        track = value;
        window.Playing = value.Playing;
        window.Player.Display(value);
        if (changed && !window.Expanded && window.IsVisible) window.Notify(value.Title, "\uE8D6");
        else window.UpdateShape();
    }

    void Update()
    {
        bool enabled = preferences.Visualizer && window.IsVisible && track.Playing &&
            !window.SystemNotice && !(window.Expanded && window.ShowingTools);
        if (enabled != listening) audio.Listen(listening = enabled);
        mini.Run(enabled && !window.Expanded);
        full.Run(enabled && window.Expanded);
        window.Player.RunProgress(window.Expanded && !window.ShowingTools && window.IsVisible);
        if (!window.SystemNotice)
        {
            window.MiniIcon.Text = "\uE8D6";
            window.Caption.Text = track.Title.Length > 0 ? track.Title : track.Source;
            window.MiniCover.ImageSource = track.Art;
        }
    }

    public void Dispose()
    {
        tray.Dispose();
        desktop.Dispose();
        audio.Dispose();
        media.Dispose();
    }
}
