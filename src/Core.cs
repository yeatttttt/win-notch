using WinNotch.Media;
using WinNotch.Integration;
using WinNotch.Windowing;
using WinNotch.Settings;
using WinNotch.Audio;
using WinNotch.Widgets;

namespace WinNotch;

internal sealed partial class Core : IDisposable
{
    readonly Capsule window = new();
    readonly MediaService media = new(Dispatcher.CurrentDispatcher);
    Track track = new();
    Track? transientMissing;
    readonly DispatcherTimer trackGrace = new() { Interval=TimeSpan.FromMilliseconds(650) };
    VolumeState lastVolume;
    readonly AudioService audio = new(Dispatcher.CurrentDispatcher);
    Meter mini = null!, full = null!;
    System.Windows.Controls.ContentControl? fullMeterHost;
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
        var options = new Options(preferences, window.Feeds);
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
        window.SetDock(preferences.Position ?? new());
        desktop.Apply(window.Position.Monitor, preferences.Fullscreen, tray.Hidden);
        Update();
    }

    internal void Start(Preferences initial, Func<Task>? checkUpdates = null)
    {
        preferences = initial;
        desktop = new(window);
        tray = new(Settings, Apply, checkUpdates, ToggleRecording, StopRecordingAsync);
        window.RecordRequested += ToggleRecording;
        recordHotkey.Pressed += StopRecording;
        desktop.Resumed += () => { connected = false; audio.Start(); media.Start(); };
        window.SetMaster += level => audio.SetLevel(level);
        window.DockChanged += OnDockChanged;
        window.CitySelected += async city =>
        {
            var next = preferences with { City = city };
            await Task.Run(next.SaveOnly);
            preferences = next;
        };
        window.SettingsRequested += Settings;
        window.SectionChanged += tab =>
        {
            preferences=preferences with { LastSection=tab };
            pinWrite=pinWrite.ContinueWith(_=>{try { Preferences.SaveLastSection(tab); }catch(Exception ex){Trace.TraceWarning(ex.Message);}},TaskScheduler.Default);
        };
        window.HomePinsChanged += pins =>
        {
            preferences = preferences with { PinnedHome = pins };
            pinWrite=pinWrite.ContinueWith(_=>{ try { Preferences.SaveHomePins(pins); } catch (Exception ex) { Trace.TraceWarning(ex.Message); } }, TaskScheduler.Default);
        };
        window.Player.Bind(media);
        window.Player.BindAudio(audio);
        fullMeterHost = window.Player.Meter;
        fullMeterHost.Content = full = new Meter(audio);

        window.MiniMeter.Content = mini = new Meter(audio) { Margin = new(8,0,0,0) };
        audio.Changed += state =>
        {
            window.Player.ShowVolume(state);
            window.UpdateVolume(state);
            bool changed = state.Available && (Math.Abs(lastVolume.Level-state.Level)>.004f || lastVolume.Muted!=state.Muted);
            if (preferences.Alerts && connected && changed && !window.Expanded)
                AudioNotice(state.Muted ? Ui.Pick("Звук выключен", "Muted") : Ui.Pick($"Громкость  {state.Level:P0}", $"Volume  {state.Level:P0}"),
                    state.Muted ? "\uE74F" : "\uE767");
            lastVolume=state;
            connected = state.Available;
        };
        audio.OutputRouteChanged += window.Sony.SetOutput;
        audio.OutputChanged += name => { if (preferences.Alerts) AudioNotice(name, "\uE7F6"); };
        audio.Start();
        window.ModeChanged += Update;
        window.IsVisibleChanged += (_,_) => Update();
        media.Changed += OnTrack;
        trackGrace.Tick += (_,_)=>{trackGrace.Stop();if(transientMissing is { } missing){transientMissing=null;ApplyTrack(missing);}};
        Apply();
        window.StartFeeds();
        _ = MonitorBrightness.Get();
        media.Start();
        window.Dispatcher.BeginInvoke(() =>
        {
            if (window.IsVisible) window.EnsureWorkspace();
        }, DispatcherPriority.ApplicationIdle);
        _ = window.Inbox.Start(false);
    }

    void AudioNotice(string text,string icon)
    {
        // The visible player already occupies a fixed slot. Audio changes should not
        // replace it with a wider transient toast; retain the notification in the feed.
        if(window.StripPlayer&&window.Playing)window.Inbox.Add(text);
        else window.Notify(text,icon,true);
    }
    void OnTrack(Track value)
    {
        // GSMTC can briefly have no session while a track/output is changing.
        if(value.SessionId==0&&window.Playing)
        {
            transientMissing=value;
            if(!trackGrace.IsEnabled)trackGrace.Start();
            return;
        }
        trackGrace.Stop();transientMissing=null;ApplyTrack(value);
    }
    void ApplyTrack(Track value)
    {
        track=value;
        window.Playing=value.Playing||value.SessionId!=0&&value.Toggle;
        window.Player.Display(value);
        window.RefreshHomeMedia();
        // Measure the actual current track before recomputing the adaptive strip.
        Update();
        window.UpdateShape();
    }

    Task dockWrite = Task.CompletedTask, pinWrite=Task.CompletedTask;
    void OnDockChanged(DockPosition position)
    {
        preferences = preferences with { Position = position };
        desktop.Apply(position.Monitor, preferences.Fullscreen, tray.Hidden);
        dockWrite = SavePosition(dockWrite, position);
    }

    async Task SavePosition(Task previous, DockPosition position)
    {
        await previous;
        try { await Task.Run(() => Preferences.SavePosition(position)); }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
    }

    void Update()
    {
        bool enabled = preferences.Visualizer && window.IsVisible && track.Playing &&
            !window.SystemNotice && !window.GameVisible && (window.Expanded ? window.PlayerVisible || window.HomeVisible : window.StripPlayer);
        if (enabled != listening) audio.Listen(listening = enabled);
        mini.Run(enabled && !window.Expanded);
        var meterHost = window.HomeVisible && window.HomeSignal is { } homeSignal ? homeSignal : window.Player.Meter;
        if (meterHost != fullMeterHost)
        {
            if (fullMeterHost != null) fullMeterHost.Content = null;
            fullMeterHost = meterHost;
            full.SetHomeLayout(meterHost == window.HomeSignal);
            fullMeterHost.Content = full;
        }
        full.Run(enabled && window.Expanded);
        window.Player.RunProgress(window.Expanded && (window.PlayerVisible || window.HomeVisible) && window.IsVisible);
        if (!window.SystemNotice)
        {
            window.MiniIcon.Text = "\uE8D6";
            window.Caption.Text = track.Title.Length > 0 ? track.Title : track.Source;
            window.MiniCover.ImageSource = track.Art;
        }
    }

    public void Dispose()
    {
        trackGrace.Stop();
        // Only shutdown waits briefly for the last explicit pin choice; never block render or input.
        try { if(!pinWrite.Wait(TimeSpan.FromMilliseconds(500))) Trace.TraceWarning("Navigation preference save still pending during shutdown"); } catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        window.RecordRequested -= ToggleRecording;
        recordHotkey.Pressed -= StopRecording;
        recordHotkey.Dispose();
        recorder?.Stop();
        window.DockChanged -= OnDockChanged;
        window.StopFeeds();
        tray.Dispose();
        desktop.Dispose();
        audio.Dispose();
        media.Dispose();
    }
}
