using System.Linq;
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
#if FLIGHT_RECORDER_CANDIDATE
    FlightRecorderCandidatePrivacy? flightRecorderPrivacy;
#endif
    OnboardingShellHost? onboarding;
    internal void AttachOnboarding(OnboardingStateStore store,OnboardingStartupAdmission admission)
    {
        onboarding=new(window,store,admission,()=>new GuideContext(window.Position.Edge,preferences.Density,preferences.HoverToOpen,
            PlayerAvailable:window.Playing,AiAvailable:window.Feeds.AiUsage.Any(p=>p.Status==AiUsageStatus.Ready),
            GameShortcut:preferences.GameOverlay&&preferences.Metrics!=0?preferences.GameShortcut:null,GameOverlayEnabled:preferences.GameOverlay&&preferences.Metrics!=0,ReplayAvailable:true),
            ()=>quitting||System.Threading.Volatile.Read(ref settingsShutdownAdmission)!=0||picking||recorder!=null);
    }

    internal void Settings()
    {
        if (quitting||System.Threading.Volatile.Read(ref settingsShutdownAdmission)!=0||desktop.GameActive||window.PageScroll.Content is Options) return;
        if (tray.Hidden) tray.Toggle();
        window.SetDesktopVisibility(true, false);
        OpenSettings();
    }

    void OpenSettings(Options.ReopenState? reopen=null,Exception? reloadWarning=null,Func<bool>? keyboardAdmission=null)
    {
        if(quitting||window.PageScroll.Content is Options)return;
        var baseline=preferences;
        long lockRevisionAtSave=dockLockRevision;
        var options=new Options(baseline,window.Feeds,autoApply:true,cityReader:ReloadForecastCityAsync,cityPersist:CommitForecastCityAsync,canonicalUserMode:true);
        onboarding?.AttachHelp(options);
        options.Saving+=()=>lockRevisionAtSave=dockLockRevision;
        options.Cancelled+=window.ClosePage;
        options.Saved+=value=>{preferences=Preferences.MergeOptions(preferences,baseline,value,dockLockRevision==lockRevisionAtSave);window.ClosePage();Apply();};
        options.Applied+=(before,edited)=>
        {
            var state=options.CaptureReopenState();
            // Durable field patch already succeeded. Preserve newer runtime
            // position/recording/pin/last-section fields during application.
            preferences=Preferences.MergeOptions(preferences,before,edited,dockLockRevision==lockRevisionAtSave);
            var keyboard=window.BeginSettingsKeyboardReopen(options);using var keyboardScope=keyboard.Scope;
            Apply();
            // Locale and some layout changes rebuild the workspace. Reopen the
            // same category with only uncommitted explicit drafts, never old
            // persisted ordinary values or a stale full snapshot.
            if(!ReferenceEquals(window.PageScroll.Content,options)&&window.Expanded&&!quitting)OpenSettings(state,keyboardAdmission:keyboard.Admission);
        };
        options.ReloadRequested+=async state=>
        {
            options.BeginReload();Exception? warning=null;
            try
            {
                var latest=await Preferences.ReadCurrentStrictAsync();
                // Discard means accepting the current durable ordinary/explicit
                // settings, not restoring stale values over a newer writer.
                preferences=Preferences.MergeOptions(preferences,preferences,latest);
            }
            catch(Exception ex){warning=ex;Trace.TraceWarning(ex.Message);}
            finally{options.EndReload();}
            if(!ReferenceEquals(window.PageScroll.Content,options))return;
            var keyboard=window.BeginSettingsKeyboardReopen(options);using var keyboardScope=keyboard.Scope;
            window.ClosePage();try{Apply();}catch(Exception ex){warning=ex;Trace.TraceWarning(ex.Message);}
            if(!quitting&&window.Expanded)OpenSettings(state,warning,keyboard.Admission);
        };
        if(reopen!=null)options.RestoreReopenState(reopen);
        if(reloadWarning!=null)options.ShowReloadWarning(reloadWarning);
        window.OpenPage(Ui.Pick("Настройки","Settings"),options,reopen==null?null:keyboardAdmission??(()=>false));
    }

    void Apply()
    {
        onboarding?.InvalidateConfiguration();
        preferences=preferences.RuntimeProjection();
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
        preferences = initial.RuntimeProjection();
#if MICROPHONE_CANDIDATE
        window.MicrophoneCandidate=audio.Microphone;
#endif
#if FLIGHT_RECORDER_CANDIDATE
        if(window.Feeds.AttachFlightRecorderCandidate() is {} recorderFeed)
        {
            var privacy=new FlightRecorderCandidatePrivacy(recorderFeed,FlightRecorderSessionEvidence.IsLocalUnlocked);
            flightRecorderPrivacy=privacy;
            window.FlightRecorderViewFactory=()=>new FlightRecorderCandidateViewOwner(recorderFeed,privacy);
        }
        desktop=new(window,flightRecorderPrivacy);
        // Only after both existing session/power subscriptions succeeded.
        flightRecorderPrivacy?.InitializeAfterHooks();
#else
        desktop = new(window);
#endif
        tray = new(Settings, Apply, checkUpdates, ToggleRecording, PrepareForShutdownAsync);
        window.RecordRequested += ToggleRecording;
        recordHotkey.Pressed += StopRecording;
        desktop.Resumed += () => { connected = false; audio.Start(); media.Start(); };
        window.SetMaster += audio.SetLevel;
        window.DockChanged += OnDockChanged;
        window.CommitForecastCity=CommitForecastCityAsync;
        window.SettingsRequested += Settings;
        window.SectionChanged += tab =>
        {
            preferences=preferences with { LastSection=tab };
            ObserveSave(Preferences.SaveLastSectionAsync(tab));
        };
        window.PinnedRecordingFactory=CreatePinnedRecording;
        window.PersistUtilityPin=async pin=>
        {
            if(!Widgets.ToolsPanel.IsPinnable(pin))return false;
            try{await Preferences.SavePinnedUtilityAsync(pin);preferences=Preferences.PatchPinnedUtility(preferences,pin);return true;}
            catch(Exception ex){Trace.TraceWarning(ex.Message);return false;}
        };
        window.HomePinsChanged += pins =>
        {
            preferences = preferences with { PinnedHome = pins };
            ObserveSave(Preferences.SaveHomePinsAsync(pins));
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

    long dockLockRevision;
    readonly System.Threading.SemaphoreSlim cityCommitGate=new(1,1);
    async Task<string> CommitForecastCityAsync(string expected,string desired)
    {
        await cityCommitGate.WaitAsync();
        try
        {
            var merged=await Preferences.SaveCityIfUnchangedAsync(expected,desired);
            preferences=preferences with{City=merged.City};window.ApplyForecastCity(merged.City);return merged.City;
        }
        finally{cityCommitGate.Release();}
    }
    async Task<string> ReloadForecastCityAsync()
    {
        await cityCommitGate.WaitAsync();
        try{var latest=await Preferences.ReadCurrentStrictAsync();preferences=preferences with{City=latest.City};window.ApplyForecastCity(latest.City);return latest.City;}
        finally{cityCommitGate.Release();}
    }
    static async void ObserveSave(Task task)
    {
        try { await task; } catch(Exception ex){Trace.TraceWarning(ex.Message);}
    }
    void OnDockChanged(DockPosition position)
    {
        var previous=preferences.Position??new();
        bool moved=preferences.Position==null||previous.Monitor!=position.Monitor||previous.Edge!=position.Edge;
        bool locked=previous.Locked!=position.Locked;
        if(locked)dockLockRevision++;
        preferences=Preferences.PatchPosition(preferences,position,moved,locked);
        desktop.Apply(position.Monitor, preferences.Fullscreen, tray.Hidden);
        if(moved||locked)ObserveSave(Preferences.SavePositionAsync(position,moved,locked));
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
#if FLIGHT_RECORDER_CANDIDATE
        flightRecorderPrivacy?.Dispose();window.FlightRecorderViewFactory=null;
#endif
        onboarding?.Dispose();
        trackGrace.Stop();
        // Only shutdown waits briefly for the ordered preference writes; never block render or input.
        try { if(!Preferences.FlushWrites().Wait(TimeSpan.FromMilliseconds(500))) Trace.TraceWarning("Preference save still pending during shutdown"); } catch (Exception ex) { Trace.TraceWarning(ex.Message); }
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
