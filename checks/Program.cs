using WinNotch;
using WinNotch.Animation;
using WinNotch.Windowing;
using System.Windows.Interop;

class Checks
{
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
        Check(WinNotch.Integration.RadioBattery.ParseVoltage([0,2,7,0,6,0x85,0,0xf0,0x0f]) == 4080 &&
              WinNotch.Integration.RadioBattery.ParseVoltage([0,2,7,0,6,0x81,0,0xf0,0x0f]) == null, "G435 battery reply");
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
            "daily":{"time":["2026-03-01","2026-03-02","2026-03-03","2026-03-04"],"temperature_2m_min":[-2,0,1,3],"temperature_2m_max":[3,4,7,10],"weather_code":[1,2,3,4]}}
            """))
        {
            var result = WinNotch.Integration.Forecast.Parse("test", forecast.RootElement);
            Check(result.Days.Length == 4 && result.Days[0].Low == -2 && result.Days[3].High == 10, "weather response");
        }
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
            Check(result.Days.Length == 4, "live Open-Meteo forecast");
            return 0;
        }
        if (args.Contains("--voice")) return VoiceCheck.Transcribe().GetAwaiter().GetResult();
        if (args.Contains("--mic")) return VoiceCheck.Capture().GetAwaiter().GetResult();
        if (args.Contains("--headless")) return 0;
        var app = new System.Windows.Application();
        if (args.Contains("--core")) return Profile(app, args);
        var focus = Host.GetForegroundWindow();
        string testShelf = System.IO.Path.Combine("artifacts", "shelf-test-" + Guid.NewGuid().ToString("N"));
        var w = new Capsule(testShelf);
        w.ContentRendered += async (_,_) =>
        {
            try
            {
                await Task.Delay(350);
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
                if (args.Contains("--dashboard"))
                {
                    w.Configure(new(Compact: true, AutoClipboard: false, City: "Berlin", Theme: 2));
                    w.StartFeeds();
                    w.Player.Display(new(Toggle: true, SessionId: 7, Playing: true));
                    w.Playing = true;
                    w.UpdateShape();
                    for (int i = 0; i < 35 && !w.LiveReady; i++) await Task.Delay(600);
                    await Task.Delay(1250);
                    Check(w.LiveReady && w.Mask.Rect.Width > 500, "automatic quota and forecast in strip");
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
                    w.Configure(new(GameOverlay: true));
                    w.SetGameActive(true);
                    await Task.Delay(750);
                    Check(w.GameVisible && w.OutsideHookActive && !Hit(0,22), "native game click-through");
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
                    w.Configure(new(Compact: true, GameOverlay: true));
                    w.Toggle();
                    await Task.Delay(850);
                    Check(w.Mask.Rect.Width == 644 && w.SelectedTab == Capsule.CompactTab.Home, "home first");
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
                    Check(w.Mask.Rect.Width == 644 && !w.PlayerVisible, "fixed navigation across tabs");
                    CompactShot("compact-calendar");
                    w.Configure(new(Compact: true, Theme: 2, HiddenTabs: 1 << (int)Capsule.CompactTab.Files));
                    w.ShowCompactTab(Capsule.CompactTab.System);
                    await Task.Delay(6000);
                    CompactShot("system");
                    w.Configure(new(Compact: true, HiddenTabs: 1 << (int)Capsule.CompactTab.System));
                    Check(w.SelectedTab == Capsule.CompactTab.Home, "hidden current tab falls back to home");
                    w.Configure(new(Compact: true));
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
                    w.Configure(new(Compact: true, English: true));
                    await Task.Delay(350);
                    Check(w.Tools.TimerButton.Content as string == "Start", "English timer");
                    CompactShot("english-tools");
                    var preset = (System.Windows.Controls.Button)w.Tools.Presets.Children[0];
                    preset.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Check(w.Tools.Running && w.LiveTime.Text == "05:00", "English timer preset");
                    w.Configure(new(Compact: true));
                    Check(w.Tools.Running && w.Tools.TimerButton.Content as string == "Пауза", "language preserves countdown");
                    w.Tools.ResetButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    w.Configure(new(Compact: true, GameOverlay: true));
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
                    w.OpenPage("Настройки", new WinNotch.Settings.Options(new(Compact: true, GameOverlay: true)));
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
                    w.Configure(new());
                    await Task.Delay(650);
                    Check(w.Mask.Rect.Width > 900, "return to wide workspace");
                    w.Configure(new(Compact: true));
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
                int toggles = 0;
                w.Player.Toggle.Click += (_,_) => toggles++;
                Click(w.QuickToggle);
                Check(w.QuickToggle.IsVisible && toggles == 1 && !w.Expanded, "quick resume without expanding");
                w.Player.Display(new());
                w.Playing = false;
                w.UpdateShape();
                Check(!w.QuickToggle.IsVisible, "no transport without media");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                w.Toggle();
                w.UpdateLayout();
                Console.WriteLine($"First toggle + layout {clock.Elapsed.TotalMilliseconds:F1} ms");
                await Task.Delay(45);
                for (int i=0;i<6;i++) { w.Toggle(); await Task.Delay(45); }
                await Task.Delay(700);
                Check(w.Expanded && Hit(95,150) && w.Panel.Opacity==1, "expanded");
                if (args.Contains("--view")) Snapshot(w.Body,"artifacts/workspace.png");
                Check(w.Mask.Rect.Width > 900 && w.Mask.Rect.Height < 315, "wide, shallow workspace");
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
