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
                core.Start(new(Fullscreen: false));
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
        Check(WinNotch.Widgets.Toolbox.CleanLink("https://example.com/p?keep=a%2Bb&utm_source=x&fbclid=z#part")
            == "https://example.com/p?keep=a%2Bb#part", "link cleanup preserves query and fragment");
        const string qrText = "WinNotch · Тест QR";
        Check(WinNotch.Widgets.Toolbox.DecodeQr(WinNotch.Widgets.Toolbox.EncodeQr(qrText)) == qrText,
            "QR code round trip");
        VoiceCheck.TestNotes();
        if (args.Contains("--voice")) return VoiceCheck.Transcribe().GetAwaiter().GetResult();
        if (args.Contains("--mic")) return VoiceCheck.Capture().GetAwaiter().GetResult();
        if (args.Contains("--headless")) return 0;
        var app = new System.Windows.Application();
        if (args.Contains("--core")) return Profile(app, args);
        var focus = Host.GetForegroundWindow();
        var w = new Capsule();
        w.ContentRendered += async (_,_) =>
        {
            try
            {
                await Task.Delay(350);
                var h = new WindowInteropHelper(w).Handle;
                var b = Screen.PrimaryScreen!.Bounds;
                // Keep the test window clear of the user's running capsule.
                SetWindowPos(h, -1, b.Left + b.Width / 2 - 211, b.Top + 100, 0, 0, 0x11);
                bool Hit(int x,int y)
                {
                    var p = w.PointToScreen(new System.Windows.Point(211 + x, y));
                    return Host.WindowFromPoint(new((int)p.X, (int)p.Y)) == h;
                }
                Check(Hit(0,22) && !Hit(145,22), "alpha hit test");
                Check(Host.GetForegroundWindow() == focus, "no activation");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                w.Toggle();
                w.UpdateLayout();
                Console.WriteLine($"First toggle + layout {clock.Elapsed.TotalMilliseconds:F1} ms");
                await Task.Delay(45);
                for (int i=0;i<6;i++) { w.Toggle(); await Task.Delay(45); }
                await Task.Delay(700);
                Check(w.Expanded && Hit(95,150) && w.Panel.Opacity==1, "expanded");
                if (args.Contains("--view")) Snapshot(w,"artifacts/panel.png");
                w.SelectTools(true);
                await Task.Delay(750);
                Check(w.ShowingTools && Hit(0,291), "tools panel");
                if (args.Contains("--view")) Snapshot(w,"artifacts/tools.png");
                var tools = w.Panel.Children.OfType<WinNotch.Widgets.ToolsPanel>().Single();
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
                w.SelectTools(false);
                await Task.Delay(750);
                Check(!w.ShowingTools && !Hit(0,291), "return from tools");
                w.Toggle();
                await Task.Delay(700);
                Check(!Hit(95,150) && !w.Expanded && w.Panel.Opacity==0, "collapsed");
                w.CapsuleMode = WinNotch.Settings.CapsuleStyle.Notch;
                await Task.Delay(700);
                Check(w.Body.Clip.FillContains(new System.Windows.Point(211, 1)) &&
                    !w.Body.Clip.FillContains(new System.Windows.Point(100, 1)), "notch touches screen edge");
                w.Toggle();
                await Task.Delay(700);
                Check(w.Expanded && w.Body.Clip.FillContains(new System.Windows.Point(211, 150)), "notch expands");
                Check(w.OutsideHookActive, "outside mouse hook registered");
                w.CloseFromOutside();
                await Task.Delay(700);
                Check(!w.Expanded && !w.OutsideHookActive, "outside click closes pinned panel and removes hook");
                w.CapsuleMode = WinNotch.Settings.CapsuleStyle.Island;
                await Task.Delay(700);
                Check(!w.Body.Clip.FillContains(new System.Windows.Point(211, 1)), "island remains inset");
                var optionsPage = new WinNotch.Settings.Options(new());
                w.OpenPage("Настройки", optionsPage);
                await Task.Delay(700);
                Check(w.PageOpen && w.PageScroll.Content == optionsPage && w.Expanded, "settings embedded");
                w.ClosePage();
                Check(!w.PageOpen && w.ShowingTools, "return to tools from embedded page");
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
                Check(w.Expanded, "hover preview opens");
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
