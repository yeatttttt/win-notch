using System.Diagnostics;
using System.Windows.Media;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Windowing;

internal static class MotionCheck
{
    internal static async Task Run(Capsule window)
    {
        var monitor = WinNotch.Windowing.Display.All().Last();
        var area = monitor.WorkArea;
        window.Configure(new(SectionFirst:false,Compact: true, AutoClipboard: false));
        window.SetDock(new(monitor.DeviceName));
        window.PlaceDock(monitor);
        window.EnsureWorkspace();
        if (Environment.GetEnvironmentVariable("WINNOTCH_TEST_DEFAULT_RENDER") == "1")
            ((System.Windows.Interop.HwndSource)System.Windows.PresentationSource.FromVisual(window)).CompositionTarget.RenderMode =
                System.Windows.Interop.RenderMode.Default;
        await Task.Delay(750);
        var times = new List<double>();
        var timer = new Stopwatch();
        TimeSpan previous = TimeSpan.MinValue;
        void Observe(object? sender, EventArgs args)
        {
            var stamp = ((RenderingEventArgs)args).RenderingTime;
            if (stamp == previous) return;
            previous = stamp;
            if (timer.IsRunning) times.Add(timer.Elapsed.TotalMilliseconds);
            timer.Restart();
        }
        for (int i = 0; i < 6; i++)
        {
            var destination = i % 2 == 0
                ? new System.Windows.Point(area.Right - 260, area.Top + area.Height / 2)
                : new System.Windows.Point(area.Left + area.Width / 2, area.Top + 210);
            if (!window.BeginDock(window.Body.PointToScreen(new(476, 23)))) throw new Exception("Drag unavailable");
            window.PreviewDock(destination);
            window.FinishDock(destination);
            timer.Reset();
            CompositionTarget.Rendering += Observe;
            var elapsed = Stopwatch.StartNew();
            try
            {
                while (window.DockAnimating && elapsed.ElapsedMilliseconds < 3000) await Task.Delay(8);
                Console.WriteLine($"Dock {i} {elapsed.ElapsedMilliseconds} ms");
                if (window.DockAnimating) throw new Exception("Animation stalled");
            }
            finally { CompositionTarget.Rendering -= Observe; }
            await Task.Delay(200);
        }
        window.SetDock(new(monitor.DeviceName));
        window.CapsuleMode = CapsuleStyle.Notch;
        await Task.Delay(900);
        var bounds = window.Body.Clip.Bounds;
        if (Math.Abs(bounds.Width - 212) > 1 || Math.Abs(bounds.Height - 32) > 1)
            throw new Exception($"Unexpected notch bounds {bounds}");
        Console.WriteLine("OK notch 200 x 32 + shoulders");
        if (times.Count == 0) return;
        times.Sort();
        Console.WriteLine($"Render intervals {times.Count}, median {times[times.Count/2]:F1}ms, p95 {times[times.Count*95/100]:F1}ms, max {times[^1]:F1}ms");
    }
}
