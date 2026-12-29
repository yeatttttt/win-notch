using System.IO;
using System.Windows.Documents;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;

internal static class DesignSystemCheck
{
    // Test only: render real WPF controls on a synthetic black viewport. No visible
    // window, accounts, clipboard, network, notification permissions or input hooks.
    internal static void Run(bool liveSensor = true)
    {
        VideoMemoryCheck.Run();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/WinNotch;component/Widgets/Oled.xaml", UriKind.Relative) });
        Ui.Apply(app.Resources, false);
        Oled.Apply(app.Resources, 1);
        // The manual smoke optionally reads real system measurements. Release
        // gates use only synthetic data and exercise the same WPF fixtures.
        if (liveSensor)
        {
            var sampler = new MonitorDetails();
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            var startCpu = current.TotalProcessorTime;
            var start = System.Diagnostics.Stopwatch.StartNew();
            var first = sampler.Read();
            System.Threading.Thread.Sleep(1200);
            var second = sampler.Read();
            current.Refresh();
            if(second.TotalRam is not > 0 || second.UsedRam > second.TotalRam)
                throw new Exception("Invalid physical RAM total");
            if(second.Apps.Length==0 || !second.Apps.Any(p=>p.Cpu.HasValue)) throw new Exception("No sampled processes");
            if(second.Cores.Any(v=>v is < 0 or > 100)) throw new Exception("Core utilization out of range");
            var cheapCpu=current.TotalProcessorTime;long privateBefore=current.PrivateMemorySize64;
            var cheapWatch=System.Diagnostics.Stopwatch.StartNew();
            for(int i=0;i<8;i++){var cheap=sampler.Read(false);if(!ReferenceEquals(cheap.Apps,second.Apps)||cheap.Vram!=second.Vram||cheap.VramTotal!=second.VramTotal)throw new Exception("Hidden sampling enumerated heavy details");System.Threading.Thread.Sleep(125);}
            current.Refresh();
            Console.WriteLine($"OK 8 background samples: CPU {(current.TotalProcessorTime-cheapCpu).TotalMilliseconds:F0} ms over {cheapWatch.ElapsedMilliseconds} ms; private delta {(current.PrivateMemorySize64-privateBefore)/1024} KiB");
            Console.WriteLine($"OK live detail sample: {second.Apps.Length} executable groups, {second.Cores.Count(v=>v.HasValue)} measured logical processors, VRAM sensor {(second.Vram.HasValue?"available":"unavailable")}, CPU {(current.TotalProcessorTime-startCpu).TotalMilliseconds:F0} ms over {start.ElapsedMilliseconds} ms; private working set not isolated");
        }
        var folder = Path.Combine("artifacts", "design-review");
        Directory.CreateDirectory(folder);
        foreach (var scale in new[] { 1.0, 1.25, 1.5 })
        {
            using var source = new LiveData();
            var monitor = new PerformancePage(source);
            Capture("monitor-empty", monitor, 680, 292);
            for(int i=0;i<60;i++) source.RecordMetrics(new(24+((i*11)%23),32+((i*7)%27),46+(i%5),4400));
            for(int j=0;j<16;j++)monitor.RenderDetails(new MonitorDetails.Snapshot(8UL<<30,16UL<<30,(1+j%7*.5)*1048576,100000+j%4*130000,210L<<30,480L<<30,Enumerable.Range(0,20).Select(i=>(double?)((i+1)*17%100)).ToArray(),Enumerable.Range(0,9).Select(i=>new MonitorDetails.App($"Example app {i+1}",9.5-i,610000000-i*42000000)).ToArray(), 3UL<<30, ProcessesAt:DateTimeOffset.Now,VramTotal:16UL<<30));
            monitor.Render();
            Capture("monitor", monitor, 680, 292);
            if(!Find<TextBlock>(monitor).Any(t=>t.Text==PerformancePage.FormatVram(3UL<<30,16UL<<30)))throw new Exception("Known VRAM capacity missing from WPF meter");
            var latest=source.MonitorSnapshot! with { Download=1234567, Cores=[4,12,25,67] };
            source.RecordMonitor(latest);
            var resumed=new PerformancePage(source);
            Capture("monitor-return", resumed, 680, 292);
            if(resumed.NetworkPointCount!=16||resumed.CoreCount!=4||resumed.PointCount(0)!=60)throw new Exception("Monitor reopened with stale or empty history");
            var usage = new UsagePage(source);
            usage.RenderLimits([new(82,300,new DateTimeOffset(2026,12,29,14,30,0,TimeSpan.Zero)),new(54,10080,new DateTimeOffset(2026,12,31,14,30,0,TimeSpan.Zero))],DateTime.Now,false);
            Capture("usage", usage, 508, 208);
            using var tools = new ToolsPanel();
            Capture("tools", tools, 508, 204);
            var cfg = new WinNotch.Settings.Options(new WinNotch.Settings.Preferences());
            Capture("settings", cfg, 508, 340);
            var weather = new WeatherPage(source, () => { });
            weather.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Capture("weather-empty", weather, 508, 120);
            weather.Render(new Forecast("Нижний Новгород", -7, 3, 12, 72,
                Enumerable.Range(0, 5).Select(i => new Forecast.Day(new DateTime(2026,12,29).AddDays(i), new[]{3,0,45,71,3}[i], -11+i, -6+i)).ToArray()));
            Capture("weather", weather, 508, 290);
            weather.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            var month = new MonthWidget(); month.Mark([DateTime.Today.AddDays(1), DateTime.Today.AddDays(3)]);
            Capture("month", month, 226, 238);
            using var inbox = new NotificationInbox();
            inbox.Add("Низкий заряд клавиатуры · 18%"); inbox.Add("Передача файла завершена");
            var feed = new InboxPage(inbox);
            feed.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Capture("inbox", feed, 508, 284);
            feed.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));

            void Capture(string name, FrameworkElement content, int width, int height)
            {
                var root = new Border { Background = Brushes.Black, Padding = new Thickness(4), Child = content,
                    UseLayoutRounding = true, SnapsToDevicePixels = true };
                TextElement.SetForeground(root, Brushes.White);
                VisualTreeHelper.SetRootDpi(root, new DpiScale(scale,scale));
                root.Measure(new Size(width,height)); root.Arrange(new Rect(0,0,width,height)); root.UpdateLayout();
                if (name == "weather" && Find<TextBlock>(root).Where(t => t.Text.Contains("°  /  ")).Count(t => t.ActualHeight > 8 && t.TranslatePoint(new System.Windows.Point(), root).Y + t.ActualHeight <= height - 12) != 4)
                    throw new Exception("A forecast day is missing its temperature range");
                if (name=="weather-empty" && !Find<Button>(root).Any(b => b.Visibility==Visibility.Visible && b.ActualHeight is > 19 and < 40 && b.ActualWidth < width / 2))
                    throw new Exception("City action is absent or fills its empty state");
                if (name=="weather" && !Find<TextBlock>(root).Any(t => t.Text.Contains("Нижний Новгород") && t.ActualWidth > 80))
                    throw new Exception("Forecast place is clipped");
                if (name=="inbox" && !Find<ScrollViewer>(root).Any()) throw new Exception("Feed cannot scroll");
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                bmp.Render(root);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var output = File.Create(Path.Combine(folder,$"{name}-{scale*100:0}.png"));
                encoder.Save(output);
                root.Child=null;
                Console.WriteLine($"OK {name} WPF {width}x{height} DIP @ {scale*100:0}%");
            }
        }
        app.Shutdown();
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if (root is T match) yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
}
