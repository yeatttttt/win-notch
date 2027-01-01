using WinNotch;
using WinNotch.Animation;
using WinNotch.Settings;
using WinNotch.Windowing;
using System.Windows.Interop;
using Codex = WinNotch.Integration.CodexLimits;

class Checks
{
    sealed class SnapshotSink(Action<Codex.Window[]> handler) : IProgress<Codex.Window[]>
    {
        public void Report(Codex.Window[] value) => handler(value);
    }

    static async Task CheckLimitsNotification()
    {
        using var output = new System.IO.StringReader("""
            {"id":1,"result":{}}
            {"id":2,"result":{"rateLimits":{"primary":{"usedPercent":35}}}}
            {"method":"account/rateLimits/updated","params":{"rateLimits":{}}}
            {"id":3,"result":{"rateLimits":{"primary":{"usedPercent":67}}}}
            """);
        using var input = new System.IO.StringWriter();
        using var stop = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
        var seen = new System.Collections.Generic.List<int>();
        var sink = new SnapshotSink(snapshot =>
        {
            seen.Add(snapshot[0].Remaining);
            if (seen.Count == 2) stop.Cancel();
        });
        try { await Codex.Exchange(output,input,stop.Token,sink); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check(seen is [65,33],"sparse notification refreshes limits before next poll");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(nint h, nint after, int x, int y, int width, int height, uint flags);
    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine("OK " + name);
    }

    static void Snapshot(System.Windows.FrameworkElement view, string path)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*2),
            (int)Math.Ceiling(view.ActualHeight*2),192,192,System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output = System.IO.File.Create(path);
        encoder.Save(output);
    }

    static int Profile(System.Windows.Application app, string[] args)
    {
        app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        using var core = new Core();
        app.Startup += async (_,_) =>
        {
            try
            {
                core.Start(new(Fullscreen: false, Compact: true, AutoClipboard: false));
                await Task.Delay(2500);
                Check(core.Icon.Registered(), "tray icon");
                var w = core.Window;
                Check(w.IsVisible, "core visible");
                Check(w.Player.Volume.IsEnabled, "volume enabled");
                Console.WriteLine($"Playing {w.Playing}, render tier {System.Windows.Media.RenderCapability.Tier >> 16}");
                if (args.Contains("--profile"))
                {
                    using var process = System.Diagnostics.Process.GetCurrentProcess();
                    var start = process.TotalProcessorTime;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for(int i=0;i<5;i++)
                    {
                        await Task.Delay(3000);
                        process.Refresh();
                        Console.WriteLine($"{watch.Elapsed.TotalSeconds:F2}s WS {process.WorkingSet64/1048576.0:F2} MiB Private {process.PrivateMemorySize64/1048576.0:F2} MiB CPU {(process.TotalProcessorTime-start).TotalMilliseconds:F2} ms handles {process.HandleCount}");
                    }
                }
                core.Icon.Toggle();
                Check(!w.IsVisible, "tray hide");
                core.Icon.Toggle();
                Check(w.IsVisible, "tray show");
                w.Toggle();
                await Task.Delay(650);
                Check(w.Expanded && w.Panel.Opacity == 1, "core toggle");
                Check(w.CurrentWidget is WinNotch.Widgets.Home home && home.Volume.IsEnabled, "master volume bound on home");
                if(args.Contains("--view")) Snapshot(w,"artifacts/core.png");
                app.Shutdown(0);
            }
            catch(Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        return app.Run();
    }

    [STAThread] static int Main(string[] args)
    {
        System.IO.Directory.CreateDirectory("artifacts");
        if(args.Contains("--connect-receive-ui")){ParallelConnectReceiveCheck.Run();return 0;}
        if(args.Contains("--connect-capsule-route")){ConnectCapsuleRouteCheck.Run();return 0;}
        if(args.Contains("--connect-queue-capsule")){ConnectQueueCapsuleCheck.Run();return 0;}
        if(args.Contains("--connect-local-cache-capsule")){FileDropCapsuleCheck.RunLocal();return 0;}
        if(args.Contains("--file-drop-capsule")){FileDropCapsuleCheck.Run();return 0;}
        if(args.Contains("--connect-send-view")){ConnectSendViewCheck.Run();return 0;}
        if(args.Contains("--flight-recorder-view")){FlightRecorderViewCheck.Run();return 0;}
        if(args.Contains("--flight-recorder-capsule")){FlightRecorderCapsuleCheck.Run();return 0;}
#if FLIGHT_RECORDER_CANDIDATE
        if(args.Contains("--flight-recorder-candidate-route")){FlightRecorderCandidateRouteCheck.Run();return 0;}
#endif
        if(args.Contains("--phone-receive-protocol")){PhoneReceiveProtocolCheck.Run();return 0;}
        if(args.Contains("--phone-receive-stage")){PhoneReceiveStageCheck.Run();return 0;}
        if(args.Length==2&&args[0]=="--phone-receive-stage-reparse"){PhoneReceiveStageCheck.RunReparse(args[1]);return 0;}
        if(args.Contains("--onboarding-state")){OnboardingStateCheck.Run();return 0;}
        if(args.Contains("--onboarding-ui")){ParallelOnboardingCheck.Run();return 0;}
        if(args.Contains("--onboarding-view-adapter")){OnboardingGuideAdapterCheck.Run();return 0;}
        if(args.Contains("--onboarding-runtime")){OnboardingRuntimeCheck.Run();return 0;}
        if (args.Contains("--parallel-game-overlay-ui")) { ParallelGameOverlayCheck.Run(); return 0; }
        if (args.Contains("--game-overlay-core")) { GameOverlayCoreCheck.Run(); return 0; }
        if (args.Contains("--lifecycle-retention-soak")) { LifecycleRetentionSoakCheck.Run(); return 0; }
        if (args.Contains("--lifecycle-retention-soak-long")) { LifecycleRetentionSoakCheck.Run(200); return 0; }
        if (args.Contains("--recording-feedback")) { SectionCoreCheck.Run(ParallelLivePolishCheck.RunRecordingFeedback); return 0; }
        if (args.Contains("--pinned-lifecycle")) { PinnedLifecycleCheck.Run(); return 0; }
        if (args.Contains("--keyboard-input-core")) { KeyboardInputCheck.Run(); return 0; }
        if (args.Contains("--color-sampler")) { ColorSamplerCheck.Run(); return 0; }
        if (args.Contains("--clipboard-search-ui")) { ClipboardSearchCheck.Run(); return 0; }
        if (args.Contains("--clipboard-template-ui")) { ClipboardTemplateCheck.Run(); return 0; }
        if (args.Contains("--codex-recovery-ui")) { CodexRecoveryCheck.Run(); return 0; }
        if (args.Contains("--clipboard-cloud-policy")) { ClipboardCloudPolicyCheck.Run(); return 0; }
        if (args.Contains("--keyboard-native-opt-in")) return KeyboardNativeOptInCheck.Run();
        if (args.Contains("--mixer-target")) { MixerTargetCheck.Run(); return 0; }
        if(args.Contains("--microphone-candidate")){SectionCoreCheck.Run(MicrophoneCheck.Run);return 0;}
        if(args.Contains("--settings-patch")){SettingsPatchCheck.Run();return 0;}
        if(args.Contains("--settings-behavior-hint")){SectionOptionsCheck.RunBehaviorHint();return 0;}
        if(args.Contains("--settings-transition-ui")){SettingsTransitionCheck.Run();return 0;}
        if(args.Contains("--settings-destinations-ui")){SectionShellCheck.RunSettingsDestinations();return 0;}
        if(args.Contains("--media-metadata")){MediaMetadataCheck.Run();return 0;}
        if(args.Contains("--startup-appearance-ui")){ParallelLivePolishCheck.FirstAppearance();return 0;}
        if(args.Contains("--precise-timer-ui")){PreciseTimerCheck.Run();return 0;}
        if(args.Contains("--parallel-tools-ui")){ParallelToolsCheck.Run();return 0;}
        if(args.Contains("--local-interaction-focus")){ParallelDictationCheck.Run();ParallelMonitorLayoutCheck.Run();return 0;}
        if(args.Contains("--canonical-mode")){SectionShellCheck.RunCanonicalMode();return 0;}
        if(args.Contains("--settings-auto-ui")){SectionShellCheck.RunSettingsAuto();return 0;}
        if(args.Contains("--settings-shell")){SectionShellCheck.RunSettings();return 0;}
        if(args.Contains("--controls-ui")){ParallelControlCheck.Run();return 0;}
        if(args.Contains("--collapsed-spacing-option")){SectionShellCheck.RunCollapsedSpacing(true);return 0;}
        if(args.Contains("--collapsed-spacing")){SectionShellCheck.RunCollapsedSpacing();return 0;}
        if(args.Contains("--collapsed-quota-alignment")){SectionShellCheck.RunCollapsedQuotaAlignment();return 0;}
        if(args.Contains("--capsule-style-motion")){CapsuleStyleMotionCheck.Run();return 0;}
        if(args.Contains("--tools-pin-shell")){SectionShellCheck.RunToolsPin();return 0;}
        if(args.Contains("--recording-shell")){SectionShellCheck.RunRecording();return 0;}
        if(args.Contains("--display-shell")){SectionShellCheck.RunDisplays();return 0;}
        if (args.Contains("--weather-detail")) { WeatherDetailCheck.Run(); return 0; }
        if (args.Contains("--parallel-weather-ui")) { ParallelWeatherDetailCheck.Run(); return 0; }
        if (args.Contains("--brightness-target")) { BrightnessTargetCheck.Run(); return 0; }
        if (args.Contains("--calendar-spans")) { CalendarSpansCheck.Run(); return 0; }
        if (args.Contains("--calendar-presentation")) { CalendarPresentationCheck.Run(); return 0; }
        if (args.Contains("--calendar-picker-shell")) { SectionShellCheck.RunCalendarPickers(); return 0; }
        if(args.Contains("--update-restart-safety")){try{UpdateRestartSafetyCheck.Run();return 0;}catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}}
        if(args.Contains("--update-staging-safety")){try{UpdateStagingSafetyCheck.Run();return 0;}catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}}
        if (args.Contains("--monitor-history-retention")) { MonitorHistoryRetentionCheck.Run(); return 0; }
        if(args.Contains("--antigravity-usage")){AntigravityUsageCheck.Run();return 0;}
        if (args.Contains("--navigation-mode-ui")) { NavigationModeCheck.Run(); return 0; }
        if (args.Contains("--ocr-input-boundary")) { ParallelOcrInputBoundaryCheck.Run(); return 0; }
        if (args.Contains("--section-core")) { SectionCoreCheck.Run(); return 0; }
        if (args.Contains("--section-ui")) { SectionCoreCheck.Run(SectionShellCheck.Run,SectionOptionsCheck.Run,SettingsTransitionCheck.Run,SectionPlayerCheck.Run,ClipboardGroupMetadataCheck.RunUi,ClipboardCloudPolicyCheck.Run,ClipboardSearchCheck.Run,ClipboardTemplateCheck.Run,CodexRecoveryCheck.Run,MicrophoneCheck.Run,ParallelInboxCheck.Run,CalendarPresentationCheck.Run,ParallelQrCheck.Run,ParallelOcrCheck.Run,ParallelColorCheck.Run,ParallelSonyCheck.Run,ParallelToolsCheck.Run,PinnedLifecycleCheck.Run,ParallelDictationCheck.Run,DictationNavigationCheck.Run,ParallelNotesCheck.Run,ParallelMonitorLayoutCheck.Run,ParallelRecordingCheck.Run,ParallelControlCheck.Run,ParallelLivePolishCheck.Run,PreciseTimerCheck.Run,ParallelWeatherDetailCheck.Run,SectionShellCheck.RunCollapsedQuotaAlignment,SectionShellCheck.RunCollapsedSpacing,SectionShellCheck.RunCanonicalMode,ParallelGameOverlayCheck.Run,NavigationModeCheck.Run,KeyboardInputCheck.Run,MediaMetadataCheck.Run,ColorSamplerCheck.Run,CapsuleStyleMotionCheck.Run,OnboardingStateCheck.Run,ParallelOnboardingCheck.Run,OnboardingGuideAdapterCheck.Run,OnboardingRuntimeCheck.Run); return 0; }
        if(args.Contains("--monitor-profiles-ui")){SectionCoreCheck.Run(ParallelMonitorLayoutCheck.RunNamedProfiles);return 0;}
        if(args.Contains("--monitor-layout")){MonitorLayoutCheck.Run();return 0;}
        if(args.Contains("--monitor-discover")){MonitorLayoutCheck.Discover();return 0;}
        if(args.Contains("--monitor-geometry")){foreach(var row in WindowsMonitorLayoutAdapter.GeometryDiagnostic())Console.WriteLine(row);return 0;}
        if(args.Length==3 && args[0]=="--voice-stream")return VoiceStreamingCheck.Paced(args[1],args[2]).GetAwaiter().GetResult();
        if (args.Contains("--note-shutdown")) { NoteShutdownCheck.Run(); return 0; }
        if (args.Contains("--notes-versioned")) { VersionedNotesCheck.Run(); return 0; }
        if (args.Contains("--audio-route")) { AudioRouteCheck.Run(); return 0; }
        if (args.Contains("--note-storage")) { VoiceCheck.TestNotes(); return 0; }
        if (args.Contains("--sony-watch")) return SonyCheck.Watch();
        if (args.Contains("--sony-probe")) return SonyCheck.Probe().GetAwaiter().GetResult();
        if (args.Contains("--sony-ui")) { SonyCheck.UiCheck(); return 0; }
        if (args.Contains("--pages-ui")) { PagesCheck.Run(); return 0; }
        if (args.Contains("--design-ui-synthetic")) { DesignSystemCheck.Run(liveSensor: false); return 0; }
        if (args.Contains("--design-ui")) { DesignSystemCheck.Run(); return 0; }
        if (args.Contains("--oled-ui")) { OledCheck.Run(); return 0; }
        if (args.Contains("--sony")) { SonyCheck.Run().GetAwaiter().GetResult(); return 0; }
        if (args.Length==0 || args.Contains("--headless")) SonyCheck.Run().GetAwaiter().GetResult();
        if (args.Contains("--brightness"))
        {
            var displays = WinNotch.Widgets.MonitorBrightness.Read();
            Check(displays.Count > 0, "active brightness displays enumerated");
            foreach (var display in displays)
                Console.WriteLine($"{display.Name}: {(display.Apply == null ? "unsupported" : $"{display.Level}%")}");
            return 0;
        }
        if (args.Contains("--idle")) return Profile(new System.Windows.Application(), args);
        var s = new Spring(0) { Target = 1 };
        for (int i=0; i<10; i++) s.Advance(1.0/120);
        var at = s.Value;
        s.Target = 0;
        s.Advance(.00001);
        Check(at > 0 && at < 1 && s.Value > at && s.Value-at < .001, "continuous reversal");
        Check(!s.Advance(1) && s.Value == 0, "settles");
        var spring60 = new Spring(0) { Target = 1 };
        var spring144 = new Spring(0) { Target = 1 };
        for(int i=0;i<5;i++) spring60.Advance(1.0/60);
        for(int i=0;i<12;i++) spring144.Advance(1.0/144);
        Check(Math.Abs(spring60.Value - spring144.Value) < 1e-10,"spring 60/144 Hz equivalence");
        var areaTest = new System.Drawing.Rectangle(-1920, -200, 1920, 1080);
        var flick = new ThrowVelocity();
        flick.Start(new(-960, -160), 100);
        flick.Add(new(-860, -160), 140);
        var fast = flick.Release(new(-800, -160), 164);
        Check(Capsule.ThrowTarget(areaTest, new(-800, -160), fast, 1) == DockEdge.Right, "quick lateral flick selects right");
        Check(Capsule.ThrowTarget(areaTest, new(-800, -160), new(340, 20), 1) == DockEdge.Top, "weak flick returns to top");
        Check(Capsule.ThrowTarget(areaTest, new(-960, -150), new(0, 3000), 1.5) == DockEdge.Bottom, "fast throw down at 150% DPI");
        Check(flick.Release(new(-800, -160), 300).Length == 0, "holding before drop cancels momentum");
        Check(WinNotch.Windowing.Desktop.LooksLikeGame(@"D:\SteamLibrary\steamapps\common\Title\game.exe", "SDL_app"), "Steam game");
        Check(WinNotch.Windowing.Desktop.LooksLikeGame(@"D:\Games\Demo.exe", "UnityWndClass"), "windowed Unity game");
        Check(WinNotch.Windowing.Desktop.LooksLikeGame(@"D:\Games\Demo-Win64-Shipping.exe", "UnrealWindow"), "Unreal game");
        Check(!WinNotch.Windowing.Desktop.LooksLikeGame(@"D:\Epic Games\Launcher\EpicGamesLauncher.exe", "UnrealWindow")
            && !WinNotch.Windowing.Desktop.LooksLikeGame(@"D:\Videos\vlc.exe", "QWindow")
            && !WinNotch.Windowing.Desktop.LooksLikeGame(@"C:\Apps\UnrealEditor.exe", "UnrealWindow"), "skip launcher, video player and editor");
        Check(string.Equals(WinNotch.Windowing.Desktop.ImagePath((uint)Environment.ProcessId), Environment.ProcessPath,
            StringComparison.OrdinalIgnoreCase), "active process path API");
        var oldPrefs = System.Text.Json.JsonSerializer.Deserialize<Preferences>("{}")!;
        Check(oldPrefs.Strip == StripWidgets.All, "existing settings retain all strip widgets");
        Check(oldPrefs.ShowCollapsedCodec,"existing settings preserve codec display by default");
        var spectrum = new WinNotch.Audio.Spectrum(48000);
        float[] bands = new float[5];
        for (int i=0; i<4800; i++) spectrum.Feed((float)Math.Sin(i*2*Math.PI*3200/48000)*.3f,bands);
        Check(bands[3] > bands[0] && bands[3] > .5f, "frequency response");
        for (int i=0; i<4800; i++) spectrum.Feed(0,bands);
        Check(bands.Max() < .0001f, "silence");
        UpdateCheck.Run();
        Check(ShortcutKeys.TryParse("Alt+=", out var binding) && binding == new ShortcutKeys(1, 0xBB), "Alt+= shortcut");
        Check(ShortcutKeys.TryParse("Ctrl+Shift+F10", out var function) && function == new ShortcutKeys(6, 0x79), "custom game shortcut");
        Check(!ShortcutKeys.TryParse("Alt+Ctrl", out _) && ShortcutKeys.TryParse("", out var disabled) && disabled.VirtualKey == 0, "invalid and disabled shortcuts");
        Check(WinNotch.Widgets.Toolbox.CleanLink("https://example.com/p?keep=a%2Bb&utm_source=x&fbclid=z#part")
            == "https://example.com/p?keep=a%2Bb#part", "link cleanup preserves query and fragment");
        const string qrText = "WinNotch · Тест QR";
        Check(WinNotch.Widgets.Toolbox.DecodeQr(WinNotch.Widgets.Toolbox.EncodeQr(qrText)) == qrText,
            "QR code round trip");
        VoiceCheck.TestNotes();
        RedesignCheck.Storage();
        Check(WinNotch.Integration.RadioBattery.ParseVoltage([0,2,7,0,6,0x85,0,0xf0,0x0f]) == 4080 &&
              WinNotch.Integration.RadioBattery.ParseVoltage([0,2,7,0,6,0x81,0,0xf0,0x0f]) == null, "G435 battery reply");
        BatteryCacheCheck.Run().GetAwaiter().GetResult();
        PetDemandCheck.Run().GetAwaiter().GetResult();
        MonitorHistoryRetentionCheck.Run();
        GameOverlayCoreCheck.Run();
        var clips = new List<WinNotch.Widgets.ClipBoardPage.Snippet>();
        clips.Add(new("star", 2, true));
        for (int i = 0; i < 53; i++) WinNotch.Widgets.ClipBoardPage.Remember(clips, $"item{i}");
        WinNotch.Widgets.ClipBoardPage.Remember(clips, "star");
        Check(clips.Count == 50 && clips[0].Favorite && clips[0].Group == 2 && clips[1].Text == "item52", "clipboard retention and grouping");
        Check(!WinNotch.Widgets.ClipBoardPage.Remember(clips, new string('a',32001)), "clipboard size limit");
        if (args.Contains("--radio"))
        {
            WinNotch.Integration.RadioBattery.Diagnostic = Console.WriteLine;
            var results = new Dictionary<string,(string Name, int? Level)>();
            WinNotch.Integration.RadioBattery.Collect(results).GetAwaiter().GetResult();
            foreach (var row in results.Values) Console.WriteLine($"{row.Name} {row.Level}%");
            return 0;
        }
        using (var snapshot = System.Text.Json.JsonDocument.Parse("""
            {"rateLimits":{"primary":null},"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":35,"windowDurationMins":300,"resetsAt":1700000000},"secondary":{"usedPercent":100,"windowDurationMins":10080}}}}
            """))
        {
            var limits = WinNotch.Integration.CodexLimits.Parse(snapshot.RootElement);
            Check(limits.Length == 2 && limits[0].Remaining == 65 && limits[0].Minutes == 300 &&
                limits[0].Reset?.ToUnixTimeSeconds() == 1700000000 && limits[1].Remaining == 0, "Codex windows");
        }
        using (var forecast = System.Text.Json.JsonDocument.Parse("""
            {"current":{"temperature_2m":3,"weather_code":1,"wind_speed_10m":10,"relative_humidity_2m":50},
            "daily":{"time":["2026-03-01","2026-03-02","2026-03-03","2026-03-04","2026-03-05"],"temperature_2m_min":[-2,0,1,3,4],"temperature_2m_max":[3,4,7,10,11],"weather_code":[1,2,3,4,5]}}
            """))
        {
            var result = WinNotch.Integration.Forecast.Parse("test", forecast.RootElement);
            Check(result.Days.Length == 5 && result.Days[0].Low == -2 && result.Days[4].High == 11, "weather response");
        }
        var instant = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        Check(Codex.Countdown(instant.AddMinutes(65), instant) == "1ч 05м" &&
            Codex.Countdown(instant.AddSeconds(1), instant) == "1 мин" &&
            Codex.Countdown(instant, instant) == "" && Codex.Countdown(null, instant) == "", "Codex reset countdown");
        var shortLimit = new Codex.Window(1, 300, instant.AddHours(2));
        var week = new Codex.Window(75, 10080, instant.AddDays(2));
        Check(Codex.DisplayWindow([shortLimit, week]) == shortLimit &&
            Codex.DisplayWindow([shortLimit with { Remaining = 0 }, week with { Remaining = 0 }])?.Reset == week.Reset &&
            Codex.DisplayWindow([]) == null, "Codex blocking limit");
        var calendarFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"winnotch-{Guid.NewGuid():N}.json");
        try
        {
            var agenda = new WinNotch.Integration.Agenda(calendarFile);
            var events = agenda.Add(DateTime.Today, "test").GetAwaiter().GetResult();
            Check(agenda.Read().GetAwaiter().GetResult().Single() == events[0], "calendar persistence");
            Check(agenda.Remove(events[0].Id).GetAwaiter().GetResult().Length == 0, "calendar deletion");
        }
        finally { System.IO.File.Delete(calendarFile); }
        if (args.Contains("--limits"))
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
            var windows = WinNotch.Integration.CodexLimits.Read(timeout.Token).GetAwaiter().GetResult();
            Check(windows.Length > 0, "live Codex windows");
            return 0;
        }
        if (args.Contains("--forecast"))
        {
            var result = WinNotch.Integration.Forecast.Read("Berlin", default).GetAwaiter().GetResult();
            Check(result.Days.Length == 5, "live Open-Meteo forecast");
            return 0;
        }
        if (args.Contains("--voice")) return VoiceCheck.Transcribe().GetAwaiter().GetResult();
        if (args.Contains("--mic")) return VoiceCheck.Capture().GetAwaiter().GetResult();
        if (args.Contains("--pet-assets"))
        {
            var pet = Task.Run(() => WinNotch.Integration.CodexPetAssets.Open("bsod")).GetAwaiter().GetResult();
            Check(pet is { Frames.Length:6, Wave.Length:4, Jump.Length:5 }, "installed BSOD idle, wave and jump");
            var library = new WinNotch.Integration.PetLibrary();
            library.Load().GetAwaiter().GetResult();
            Check(library.Current.Name == "BSOD" && library.Current.Frames.Length == 6,"selected BSOD loaded without fallback");
            return 0;
        }
        if (args.Contains("--headless")) return 0;
        var app = new System.Windows.Application();
        if (args.Contains("--recording") || args.Contains("--ocr-only") || args.Contains("--reveal-test"))
        {
            app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            app.Startup += async (_,_) =>
            {
                try
                {
                    if (args.Contains("--ocr-only")) await CheckOcr();
                    else if (args.Contains("--reveal-test")) await RecordingCheck.Reveal();
                    else await RecordingCheck.Run();
                    app.Shutdown(0);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
            };
            return app.Run();
        }
        if (args.Contains("--core")) return Profile(app, args);
        var focus = Host.GetForegroundWindow();
        string testShelf = System.IO.Path.Combine("artifacts", "shelf-test-" + Guid.NewGuid().ToString("N"));
        // Keep the multi-tab screenshot sequence open while the desktop is in use.
        // The regular --view scenario verifies outside-click dismissal separately.
        var w = new Capsule(testShelf, dismissOnOutsideClick: !args.Contains("--compact") && !args.Contains("--redesign") && !args.Contains("--codex-live"));
        w.ContentRendered += async (_,_) =>
        {
            try
            {
                await Task.Delay(350);
                if (args.Contains("--redesign"))
                {
                    await RedesignCheck.Run(w, testShelf, args.Contains("--english"));
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--motion"))
                {
                    await MotionCheck.Run(w);
                    app.Shutdown(0);
                    return;
                }
                var h = new WindowInteropHelper(w).Handle;
                var b = Screen.PrimaryScreen!.Bounds;
                // Keep the test window clear of the user's running capsule.
                int testTop = System.Windows.Forms.Cursor.Position.Y < b.Top + b.Height / 2
                    ? b.Bottom - (int)w.Height - 32 : b.Top + 80;
                SetWindowPos(h, -1, b.Left + b.Width / 2 - (int)w.Width / 2, testTop, 0, 0, 0x11);
                bool Hit(int x,int y)
                {
                    var p = w.PointToScreen(new System.Windows.Point(w.Width / 2 + x, y));
                    return Host.WindowFromPoint(new((int)p.X, (int)p.Y)) == h;
                }
                if (!args.Contains("--workspace") && !args.Contains("--compact")) Check(Hit(0,22) && !Hit(145,22), "alpha hit test");
                if (!args.Contains("--workspace")) Check(Host.GetForegroundWindow() == focus, "no activation");
                if (args.Contains("--codex-live"))
                {
                    await CheckLimitsNotification();
                    w.HoverToOpen = false;
                    w.Configure(new(SectionFirst:false,Compact:true,AutoClipboard:false));
                    w.StartFeeds();
                    try
                    {
                        async Task WaitForUpdate(DateTime? old)
                        {
                            for (int i = 0; i < 250 && w.Feeds.Updated == old && !w.Feeds.LimitsFailed; i++)
                                await Task.Delay(100);
                            Check(!w.Feeds.LimitsFailed && w.Feeds.Updated != old,"fresh limits");
                        }
                        await WaitForUpdate(null);
                        var previous = w.Feeds.Updated;
                        w.Toggle();
                        w.ShowCompactTab(Capsule.CompactTab.Codex,false);
                        await WaitForUpdate(previous);
                        previous = w.Feeds.Updated;
                        await WaitForUpdate(previous);
                        Console.WriteLine($"Visible tab refresh {(w.Feeds.Updated - previous)?.TotalSeconds:F2}s");
                        w.ShowCompactTab(Capsule.CompactTab.Home,false);
                        previous = w.Feeds.Updated;
                        await Task.Delay(12500);
                        Check(w.Feeds.Updated == previous,"leaving tab stops live polling");
                        w.ShowCompactTab(Capsule.CompactTab.Codex,false);
                        await WaitForUpdate(previous);
                        w.Toggle();
                        await Task.Delay(1100);
                    }
                    finally { w.StopFeeds(); }
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--codex-strip"))
                {
                    var prefs = new Preferences(SectionFirst:false,Compact: true, AutoClipboard: false, Strip: StripWidgets.Codex);
                    w.HoverToOpen = false;
                    w.Configure(prefs);
                    w.StartFeeds();
                    try
                    {
                        for (int i = 0; i < 170 && w.Feeds.Limits.Length == 0 && !w.Feeds.LimitsFailed; i++)
                            await Task.Delay(100);
                        Check(w.Feeds.CodexInstalled == true && w.Feeds.DisplayLimit?.Reset > DateTimeOffset.Now, "installed Codex reports a future reset");
                        await Task.Delay(1800);
                        var bar = w.Body.Children.OfType<WinNotch.Widgets.Readings>().Single();
                        Check(bar.LeadingWidth > 47 && !w.Expanded && w.Mask.Rect.Width >= bar.LeadingWidth + 29, "collapsed countdown fits");
                        bar.Orient(90);
                        Check(bar.LeadingWidth == 80, "vertical countdown fits");
                        bar.Orient(0);
                        w.EnsureWorkspace();
                        w.ShowCompactTab(Capsule.CompactTab.Codex, false);
                        Check(w.SelectedTab == Capsule.CompactTab.Codex, "Codex tab available");
                        w.Feeds.SetCodexInstalled(false);
                        w.ShowCompactTab(Capsule.CompactTab.Codex, false);
                        Check(w.SelectedTab == Capsule.CompactTab.Home && bar.LeadingWidth == 0, "missing Codex hides tab and strip");
                        var options = new Options(prefs, w.Feeds);
                        Check(options.CodexInstall.Visibility == System.Windows.Visibility.Visible &&
                            options.SelectedStrip == StripWidgets.Codex, "offer install without losing widget preference");
                        w.Feeds.SetCodexInstalled(true);
                        w.ShowCompactTab(Capsule.CompactTab.Codex, false);
                        Check(w.SelectedTab == Capsule.CompactTab.Codex && bar.LeadingWidth == 47, "installed but no limits keeps Codex visible");
                    }
                    finally { w.StopFeeds(); }
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--widgets"))
                {
                    var all = new Preferences(SectionFirst:false,Compact: true, AutoClipboard: false);
                    w.Configure(all);
                    w.StartFeeds();
                    w.Player.Display(new(Toggle: true, SessionId: 7, Playing: true));
                    w.Playing = true;
                    w.UpdateShape();
                    await Task.Delay(900);
                    w.CapsuleMode = CapsuleStyle.Notch;
                    w.Caption.Text = "I Had to take it";
                    await Task.Delay(900);
                    Check(w.Body.Clip.Bounds.Height == 32, "notch baseline height");
                    var center = w.MiniArt.TranslatePoint(new System.Windows.Point(11,11),w.Body);
                    Check(Math.Abs(center.Y - w.Body.Clip.Bounds.Top - w.Body.Clip.Bounds.Height / 2) <= 1, "cover centered on notch");
                    w.CapsuleMode = CapsuleStyle.Island;
                    Check(w.Mini.IsVisible && w.MiniArt.ActualWidth == 22, "player visible by default");
                    var options = new Options(all);
                    var player = options.StripChoices.Children.OfType<System.Windows.Controls.CheckBox>()
                        .Single(c => (StripWidgets)c.Tag == StripWidgets.Player);
                    player.IsChecked = false;
                    Check(options.SelectedStrip == (StripWidgets.All & ~StripWidgets.Player), "independent widget selection");
                    var next = all with { Strip = options.SelectedStrip };
                    w.Configure(System.Text.Json.JsonSerializer.Deserialize<Preferences>(System.Text.Json.JsonSerializer.Serialize(next))!);
                    await Task.Delay(900);
                    Check(!w.Mini.IsVisible && w.Mask.Rect.Width < 490, "hide player and reclaim space");
                    w.Configure(all with { Strip = StripWidgets.Clock });
                    await Task.Delay(850);
                    Check(w.Mask.Rect.Width < 135, "clock only");
                    w.Configure(all with { Strip = StripWidgets.None });
                    await Task.Delay(850);
                    Check(w.Body.IsVisible && w.Mask.Rect.Width >= 70, "empty capsule remains draggable");
                    w.Toggle();
                    w.ShowCompactTab(Capsule.CompactTab.Player);
                    await Task.Delay(800);
                    Check(w.PlayerVisible && w.Player.NowPlaying.IsVisible, "expanded player remains available");
                    w.OpenPage("Настройки", options);
                    await Task.Delay(800);
                    Snapshot(w.Body, "artifacts/strip-settings.png");
                    w.StopFeeds();
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--dock") || args.Contains("--dock-input"))
                {
                    w.Configure(new(SectionFirst:false,Compact: true, AutoClipboard: false));
                    using var desktop = new WinNotch.Windowing.Desktop(w);
                    w.DockChanged += p => desktop.Apply(p.Monitor, false, false);
                    desktop.Apply("", false, false);
                    w.StartFeeds();
                    await Task.Delay(750);
                    if (args.Contains("--dock-input"))
                    {
                        SetWindowPos(h, -1, b.Left + b.Width / 2 - (int)w.Width / 2, b.Top + 120, 0, 0, 0x11);
                        await DockInput.CheckHandles(w);
                        w.StopFeeds();
                        app.Shutdown(0);
                        return;
                    }
                    foreach (var screen in WinNotch.Windowing.Display.All())
                    {
                        var area = screen.WorkArea;
                        foreach (var edge in new[] { DockEdge.Right, DockEdge.Bottom, DockEdge.Left, DockEdge.Top })
                        {
                            int x = edge == DockEdge.Left ? area.Left + 2 : edge == DockEdge.Right ? area.Right - 2 : area.Left + area.Width / 2;
                            int y = edge == DockEdge.Top ? area.Top + 2 : edge == DockEdge.Bottom ? area.Bottom - 2 : area.Top + area.Height / 2;
                            var target = new System.Windows.Point(x, y);
                            Check(w.BeginDock(w.Body.PointToScreen(new(476,29))), "capture for drag");
                            bool wasOpen = w.Expanded;
                            w.PreviewDock(target);
                            Check(w.DockDragging && w.Expanded == wasOpen, "drag preserves expansion");
                            var before = w.Body.PointToScreen(new(476, w.Mask.Rect.Top + w.Mask.Rect.Height / 2));
                            w.FinishDock(target);
                            if (System.Windows.SystemParameters.ClientAreaAnimation)
                            {
                                var released = w.Body.PointToScreen(new(476, w.Mask.Rect.Top + w.Mask.Rect.Height / 2));
                                Check(w.DockAnimating && (released - before).Length < 4, "snap starts at release position");
                                int contracted = 0, frames = 0, tilted = 0;
                                void SampleTurn(object? sender, EventArgs args)
                                {
                                    if (!w.DockAnimating) return;
                                    frames++;
                                    var vector = w.Body.PointToScreen(new(576, 26)) - w.Body.PointToScreen(new(476, 26));
                                    if (Math.Abs(vector.X) > 1 && Math.Abs(vector.Y) > 1) tilted++;
                                    if (w.Body.Clip.Bounds.Width < 115) contracted++;
                                }
                                System.Windows.Media.CompositionTarget.Rendering += SampleTurn;
                                try
                                {
                                    for (int i = 0; i < 80 && w.DockAnimating; i++) await Task.Delay(25);
                                }
                                finally { System.Windows.Media.CompositionTarget.Rendering -= SampleTurn; }
                                if (!wasOpen) Check(contracted > 0 && tilted == 0, $"axis-aligned morph {contracted}/{frames}");
                            }
                            Check(!w.DockAnimating, "snap settled");
                            if (wasOpen)
                            {
                                Check(w.Expanded, "drop keeps workspace open");
                                w.Toggle();
                            }
                            await Task.Delay(750);
                            Check(w.Position.Edge == edge && w.Position.Monitor == screen.DeviceName, "selected " + edge);
                            var center = w.Body.PointToScreen(new(476, edge is DockEdge.Left or DockEdge.Right ? 27 : 29));
                            Check(Math.Abs(center.X - x) <= 55 && Math.Abs(center.Y - y) <= 55 &&
                                Host.WindowFromPoint(new((int)center.X, (int)center.Y)) == h, "edge hit " + edge + " " + area);
                            if (edge != DockEdge.Right) continue;
                            Snapshot(w, "artifacts/dock-side.png");
                            w.Toggle();
                            await Task.Delay(800);
                            Check(w.DockBar.IsVisible && w.Expanded && w.Body.PointToScreen(new(476,170)).X < area.Right, "upright workspace");
                            w.DockLock.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                            Check(w.Position.Locked, "locked");
                            w.Toggle();
                            await Task.Delay(800);
                            Check(w.BeginDock(center), "locked press");
                            w.FinishDock(new(area.Left+3, y));
                            Check(w.Position.Edge == edge && w.Position.Locked, "blocked movement");
                            if (!w.Expanded) w.Toggle();
                            w.DockLock.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                            Check(!w.Position.Locked, "unlocked");
                        }
                    }
                    var main = WinNotch.Windowing.Display.All().First(d => d.Primary);
                    var start = new System.Windows.Point(main.Bounds.Left + main.Bounds.Width / 2, main.Bounds.Top + 35);
                    Check(w.BeginDock(start), "start flick");
                    w.FinishDock(start + new System.Windows.Vector(115, 0), new System.Windows.Vector(4800, 0));
                    await Task.Delay(750);
                    Check(w.Position.Edge == DockEdge.Right && !w.DockAnimating, "early release crosses to right edge");
                    w.StopFeeds();
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--dashboard"))
                {
                    w.Configure(new(SectionFirst:false,Compact: true, AutoClipboard: false, City: "Berlin", Theme: 2));
                    w.StartFeeds();
                    w.Player.Display(new(Toggle: true, SessionId: 7, Playing: true));
                    w.Playing = true;
                    w.UpdateShape();
                    for (int i = 0; i < 35 && !w.LiveReady; i++) await Task.Delay(600);
                    await Task.Delay(1250);
                    Check(w.LiveReady && w.Mask.Rect.Width >= 180 + 30 && w.Mini.IsVisible, "automatic quota and forecast in strip");
                    Snapshot(w.Body, "artifacts/strip.png");
                    w.Toggle();
                    await Task.Delay(3600);
                    Check(w.CurrentWidget is WinNotch.Widgets.Home && w.Expanded, "live dashboard");
                    Snapshot(w.Body, "artifacts/dashboard.png");
                    w.ShowCompactTab(Capsule.CompactTab.Weather);
                    await Task.Delay(600);
                    Snapshot(w.Body, "artifacts/forecast.png");
                    w.ShowCompactTab(Capsule.CompactTab.Brightness);
                    Check(w.CurrentWidget is System.Windows.Controls.ScrollViewer, "dedicated brightness");
                    w.ShowCompactTab(Capsule.CompactTab.Mixer);
                    Check(w.CurrentWidget is WinNotch.Widgets.SoundAndDisplay, "audio mixer");
                    w.StopFeeds();
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--game-input"))
                {
                    var foreground = Host.GetForegroundWindow();
                    Check(Hit(0,22), "island receives hits on the desktop");
                    w.Configure(new(SectionFirst:false,GameOverlay: true));
                    w.SetGameActive(true);
                    await Task.Delay(750);
                    Check(w.GameVisible && !w.OutsideHookActive && !Hit(0,22), "native game click-through without mouse observer");
                    Check(Host.GetForegroundWindow() == foreground, "game widget preserves the foreground window");

                    w.SetDesktopVisibility(false);
                    if (System.Windows.SystemParameters.ClientAreaAnimation)
                        Check(w.Sliding && w.IsVisible, "hide starts with visible slide");
                    await Task.Delay(350);
                    Check(!w.IsVisible && !w.OutsideHookActive, "hidden game widget releases mouse observer");
                    w.SetDesktopVisibility(true);
                    await Task.Delay(350);
                    Check(w.GameVisible && !Hit(0,22), "restored game widget stays click-through");

                    w.SetDesktopVisibility(false);
                    await Task.Delay(65);
                    w.SetDesktopVisibility(true);
                    await Task.Delay(350);
                    Check(w.IsVisible && !w.Sliding, "reversing hide leaves the widget visible");
                    w.SetGameActive(false);
                    await Task.Delay(650);
                    Check(Hit(0,22), "desktop mouse input returns after leaving the game");
                    w.SetDesktopVisibility(false);
                    await Task.Delay(350);
                    Check(!w.IsVisible && Host.GetForegroundWindow() == foreground, "fullscreen hide keeps focus");
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--compact"))
                {
                    w.Configure(new(SectionFirst:false,Compact: true, GameOverlay: true));
                    w.Toggle();
                    await Task.Delay(850);
                    Check(w.Mask.Rect.Width == WinNotch.Capsule.CompactWidth && w.SelectedTab == Capsule.CompactTab.Home, "home first");
                    CompactShot("home");
                    w.ShowCompactTab(Capsule.CompactTab.Player);
                    await Task.Delay(400);
                    Check(w.PlayerVisible, "compact player");
                    CompactShot("compact-player");
                    w.Player.Display(new(Toggle: true, SessionId: 7, Playing: true));
                    await Task.Delay(350);
                    Check(w.Player.NowPlaying.IsVisible && w.Player.Toggle.IsEnabled, "player session");
                    w.Player.Display(new());
                    Check(w.Player.NowPlaying.IsVisible && !w.Player.Toggle.IsEnabled, "empty player");
                    w.ShowCompactTab(Capsule.CompactTab.Calendar);
                    await Task.Delay(650);
                    Check(w.Mask.Rect.Width == WinNotch.Capsule.CompactWidth && !w.PlayerVisible, "fixed navigation across tabs");
                    CompactShot("compact-calendar");
                    w.Configure(new(SectionFirst:false,Compact: true, Theme: 2, HiddenTabs: 1 << (int)Capsule.CompactTab.Files));
                    w.ShowCompactTab(Capsule.CompactTab.System);
                    await Task.Delay(6000);
                    CompactShot("system");
                    w.Configure(new(SectionFirst:false,Compact: true, HiddenTabs: 1 << (int)Capsule.CompactTab.System));
                    Check(w.SelectedTab == Capsule.CompactTab.Home, "hidden current tab falls back to home");
                    w.Configure(new(SectionFirst:false,Compact: true));
                    w.ShowCompactTab(Capsule.CompactTab.Clipboard);
                    await Task.Delay(450);
                    CompactShot("clipboard");
                    w.ShowCompactTab(Capsule.CompactTab.Codex);
                    await Task.Delay(450);
                    CompactShot("codex");
                    w.ShowCompactTab(Capsule.CompactTab.Weather);
                    await Task.Delay(450);
                    CompactShot("weather");
                    w.ShowCompactTab(Capsule.CompactTab.Devices);
                    await Task.Delay(350);
                    w.ShowCompactTab(Capsule.CompactTab.Notifications);
                    w.ShowCompactTab(Capsule.CompactTab.Devices);
                    Check(w.CurrentWidget is System.Windows.Controls.ScrollViewer, "devices can reopen");
                    w.ShowCompactTab(Capsule.CompactTab.Tools);
                    await Task.Delay(650);
                    CompactShot("compact-tools");
                    w.Configure(new(SectionFirst:false,Compact: true, English: true));
                    await Task.Delay(350);
                    Check(w.Tools.TimerButton.Content as string == "Start", "English timer");
                    CompactShot("english-tools");
                    var preset = (System.Windows.Controls.Button)w.Tools.Presets.Children[0];
                    preset.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Check(w.Tools.Running && w.LiveTime.Text == "05:00", "English timer preset");
                    w.Configure(new(SectionFirst:false,Compact: true));
                    Check(w.Tools.Running && w.Tools.TimerButton.Content as string == "Пауза", "language preserves countdown");
                    w.Tools.ResetButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    w.Configure(new(SectionFirst:false,Compact: true, GameOverlay: true));
                    Check(w.Tools.TimerButton.Content as string == "Старт", "Russian timer");
                    w.ShowCompactTab(Capsule.CompactTab.Files);
                    await Task.Delay(650);
                    Check(w.FilesSelected, "files tab");
                    CompactShot("compact-files");
                    w.ShowCompactTab(Capsule.CompactTab.Mixer);
                    await Task.Delay(3400);
                    CompactShot("compact-mixer");
                    w.Inbox.Add("Таймер завершён");
                    w.Inbox.Add("Запись сохранена");
                    w.Inbox.Add("Запись сохранена");
                    Check(w.Inbox.Entries.Count() == 2, "inbox suppresses duplicate events");
                    w.ShowCompactTab(Capsule.CompactTab.Notifications);
                    await Task.Delay(700);
                    CompactShot("compact-notifications");
                    w.OpenPage("Настройки", new WinNotch.Settings.Options(new(SectionFirst:false,Compact: true, GameOverlay: true)));
                    await Task.Delay(700);
                    CompactShot("compact-settings");
                    w.ClosePage();
                    w.Toggle();
                    w.SetGameActive(true);
                    await Task.Delay(2350);
                    Check(w.GameVisible && w.Mask.Rect.Height >= 60, "game indicator");
                    CompactShot("compact-game");
                    var charge = await WinNotch.Widgets.PeripheralCharge.Read();
                    Check(!string.IsNullOrWhiteSpace(charge.Details), $"peripheral charge: {charge.Label}");
                    w.SetGameActive(false);
                    w.Toggle();
                    w.Configure(new(SectionFirst:false));
                    await Task.Delay(650);
                    Check(w.Mask.Rect.Width > 900, "return to wide workspace");
                    w.Configure(new(SectionFirst:false,Compact: true));
                    w.ShowCompactTab(Capsule.CompactTab.Calendar);
                    Check(w.CompactMode && w.SelectedTab == Capsule.CompactTab.Calendar, "restore compact calendar");
                    app.Shutdown(0);
                    return;

                    void CompactShot(string name)
                    {
                        int cropWidth = (int)Math.Ceiling(w.Mask.Rect.Width) + 18;
                        int cropHeight = (int)Math.Ceiling(w.Mask.Rect.Height) + 23;
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.Body.Width * 2,
                            (int)w.Body.Height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(w.Body);
                        var visual = new System.Windows.Media.DrawingVisual();
                        using (var draw = visual.RenderOpen())
                            draw.DrawImage(bitmap, new System.Windows.Rect((cropWidth - w.Body.Width) / 2, 0, w.Body.Width, w.Body.Height));
                        var cropped = new System.Windows.Media.Imaging.RenderTargetBitmap(cropWidth * 2, cropHeight * 2,
                            192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                        cropped.Render(visual);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(cropped));
                        using var output = System.IO.File.Create($"artifacts/{name}.png");
                        encoder.Save(output);
                    }
                }
                if (args.Contains("--workspace"))
                {
                    w.Toggle();
                    await Task.Delay(900);
                    Check(w.Expanded && w.Mask.Rect.Width > 900, "wide workspace");
                    Snapshot(w.Body, "artifacts/workspace.png");
                    w.Toggle();
                    await Task.Delay(600);
                    w.ShowDropTarget();
                    await Task.Delay(900);
                    Check(w.DropZone.IsVisible && w.Expanded, "drop target visible");
                    Snapshot(w.Body, "artifacts/workspace-drop.png");
                    w.EndFileDrag(false);
                    Check(!w.Expanded, "cancelled drag restores compact island");
                    w.ShowDropTarget();
                    w.EndFileDrag(true);
                    var sourceFolder = System.IO.Path.Combine(testShelf, "test-sources");
                    System.IO.Directory.CreateDirectory(sourceFolder);
                    string[] names = ["План недели.txt", "Заметки к встрече.md", "Список задач.csv"];
                    var sources = names.Select(name => System.IO.Path.GetFullPath(System.IO.Path.Combine(sourceFolder, name))).ToArray();
                    foreach (var source in sources) System.IO.File.WriteAllText(source, "WinNotch test fixture");
                    await w.Shelf.SaveFiles(sources);
                    await Task.Delay(900);
                    Check(w.FilesSelected && System.IO.Directory.GetFiles(testShelf).Length == 3, "saved copies and selected files tab");
                    Snapshot(w.Body, "artifacts/workspace-files.png");
                    app.Shutdown(0);
                    return;
                }
                w.Player.Display(new(Toggle: true, SessionId: 1));
                w.Playing = true;
                w.UpdateShape();
                Check(w.Mini.IsVisible && !w.Expanded && w.FindName("QuickToggle") == null, "collapsed player is display only");
                w.Player.Display(new());
                w.Playing = false;
                w.UpdateShape();
                await Task.Delay(650);
                Check(!w.Mini.IsVisible, "no mini player without media");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                w.Toggle();
                w.UpdateLayout();
                Console.WriteLine($"First toggle + layout {clock.Elapsed.TotalMilliseconds:F1} ms");
                await Task.Delay(45);
                for (int i=0;i<6;i++) { w.Toggle(); await Task.Delay(45); }
                await Task.Delay(700);
                Check(w.Expanded && Hit(95,150) && w.Panel.Opacity==1, $"expanded (open={w.Expanded}, hit={Hit(95,150)}, opacity={w.Panel.Opacity})");
                if (args.Contains("--view")) Snapshot(w.Body,"artifacts/workspace.png");
                Check(w.Mask.Rect.Width > 900 && w.Mask.Rect.Height < 340, "wide, shallow workspace");
                var tools = w.Tools;
                void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Click(tools.TimerButton);
                w.Toggle();
                await Task.Delay(1300);
                Check(w.Live.IsVisible && w.LiveTime.Text == "24:59", "compact countdown");
                if (args.Contains("--view")) Snapshot(w,"artifacts/countdown.png");
                w.Toggle();
                await Task.Delay(650);
                Click(tools.TimerButton);
                var paused = w.LiveTime.Text;
                await Task.Delay(1100);
                Check(!tools.Running && tools.Active && paused == w.LiveTime.Text, "pause retains remaining time");
                Click(tools.TimerButton);
                Check(tools.Running, "resume");
                Click(tools.ResetButton);
                Check(!tools.Active && !w.Live.IsVisible, "reset removes live activity");
                Click(tools.SwitchMode);
                Click(tools.TimerButton);
                await Task.Delay(1300);
                Check(tools.Running && w.LiveTime.Text == "00:01", "stopwatch");
                Click(tools.ResetButton);
                Click(tools.SwitchMode);
                var battery = new WinNotch.Widgets.Batteries();
                w.OpenPage("Заряд устройств", battery);
                await Task.Delay(1200);
                for (int attempt=0; attempt<40 && !battery.Ready; attempt++) await Task.Delay(250);
                Check(w.PageOpen && battery.Ready, $"battery page, levels reported: {battery.Reported}");

                w.ClosePage();
                await Task.Delay(750);
                Check(!w.ShowingTools && w.PlayerVisible, "return from tools");
                w.Toggle();
                await Task.Delay(700);
                Check(!Hit(95,150) && !w.Expanded && w.Panel.Opacity==0, "collapsed");
                w.CapsuleMode = WinNotch.Settings.CapsuleStyle.Notch;
                await Task.Delay(700);
                Check(w.Body.Clip.FillContains(new System.Windows.Point(w.Width / 2, 1)) &&
                    !w.Body.Clip.FillContains(new System.Windows.Point(w.Width / 2 - 111, 1)), "notch touches screen edge");
                w.Toggle();
                await Task.Delay(700);
                Check(w.Expanded && w.Body.Clip.FillContains(new System.Windows.Point(w.Width / 2, 150)), "notch expands");
                Check(w.OutsideHookActive, "outside mouse hook registered");
                w.CloseFromOutside();
                await Task.Delay(700);
                Check(!w.Expanded && !w.OutsideHookActive, "outside click closes pinned panel and removes hook");
                w.CapsuleMode = WinNotch.Settings.CapsuleStyle.Island;
                await Task.Delay(700);
                Check(!w.Body.Clip.FillContains(new System.Windows.Point(w.Width / 2, 1)), "island remains inset");
                var optionsPage = new WinNotch.Settings.Options(new());
                w.OpenPage("Настройки", optionsPage);
                await Task.Delay(700);
                Check(w.PageOpen && w.PageScroll.Content == optionsPage && w.Expanded, "settings embedded");
                w.ClosePage();
                var brightness = await Task.Run(WinNotch.Widgets.MonitorBrightness.Read);
                Check(brightness.Count > 0, "active brightness displays enumerated");
                Console.WriteLine($"Brightness controls available: {brightness.Count(d => d.Apply != null)}/{brightness.Count}");
                Check(!w.PageOpen && w.PlayerVisible, "return to workspace from embedded page");
                var voicePage = new WinNotch.Voice.VoiceNote();
                w.OpenPage("Диктовка", voicePage);
                await Task.Delay(300);
                Check(w.PageScroll.Content == voicePage, "dictation embedded");
                w.ClosePage();
                w.Toggle();
                await Task.Delay(750);
                w.HoverToOpen = true;
                w.Body.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                    { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
                await Task.Delay(350);
                Check(w.Expanded && w.PlayerVisible, "hover opens workspace");
                w.Body.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                    { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
                await Task.Delay(850);
                Check(!w.Expanded, "hover preview closes");
                w.HoverToOpen = false;
                w.Notify("Проверка длинного имени устройства воспроизведения", "\uE767");
                await Task.Delay(820);
                Check(w.SystemNotice && w.Mini.Opacity == 1 && w.Mask.Rect.Width >= 268, "transient");
                await Task.Delay(2100);
                Check(!w.SystemNotice && w.Mini.Opacity == 0 && w.Mask.Rect.Width <= 116, "transient return");
                var desk = new WinNotch.Windowing.Desktop(w);
                desk.Apply("",false,true);
                Check(!w.IsVisible, "hide");
                desk.Apply("disconnected",false,false);
                Check(w.IsVisible, "fallback display");
                desk.Dispose();
                if (args.Contains("--view"))
                {
                    var opts = new WinNotch.Settings.Options(new());
                    w.OpenPage("Настройки", opts);
                    await Task.Delay(500);
                    Snapshot(w,"artifacts/settings.png");
                    w.ClosePage();
                }
                if (args.Contains("--media"))
                {
                    await MediaCheck.Run();
                    if (args.Contains("--repeat"))
                    {
                        await Task.Delay(750);
                        await MediaCheck.Run();
                    }
                }
                if (args.Contains("--ocr")) await CheckOcr();
                app.Shutdown(0);
            }
            catch(Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        return app.Run(w);
    }

    static async Task CheckOcr()
    {
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap(700, 110, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new System.Windows.Rect(0, 0, 700, 110));
            dc.DrawText(new System.Windows.Media.FormattedText("WinNotch 2026",
                System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface("Segoe UI"), 48, System.Windows.Media.Brushes.Black, 1),
                new System.Windows.Point(25, 16));
        }
        image.Render(visual);
        var pixels = new System.Windows.Media.Imaging.FormatConvertedBitmap(image,
            System.Windows.Media.PixelFormats.Bgra32, null, 0);
        pixels.Freeze();
        var result = await Task.Run(() => WinNotch.Widgets.Toolbox.Recognize(pixels));
        Check(result.Contains("2026", StringComparison.Ordinal), $"OCR output {result}");
    }
}
