using Point = System.Windows.Point;
using Size = System.Windows.Size;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;

internal static class OledCheck
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("OK " + description);
    }

    // Render the actual WPF view tree without opening a native window,
    // hooking input, starting feeds, changing brightness, or adjusting volume.
    internal static void Run()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var local = Directory.CreateTempSubdirectory("WinNotch-Oled-");
        var shell = new Capsule(local.FullName, dismissOnOutsideClick: false);
        try
        {
            shell.Configure(new(Compact: true, Accent: 1, AutoClipboard: false));
            shell.CapsuleMode = CapsuleStyle.Notch;
            shell.EnsureWorkspace();
            shell.Player.Display(new(Source: "Test", Title: "Afterglow", Artist: "Mira",
                Previous: true, Toggle: true, Next: true, Seek: true, Position: 84, End: 236, SessionId: 7));
            var home = (Home)shell.CurrentWidget!;
            home.Render();
            home.Quota.Visibility = Visibility.Visible;
            home.Remaining.Text = "56%";
            home.Reset.Text = "· 02:14";
            home.Temperature.Text = "4°";
            Draw(shell, "home");
            Check(home.Seek.IsEnabled && Math.Abs(home.Seek.Value - 84d / 236) < .001 && home.Elapsed.Text == "1:24",
                "Home displays live Player position from the same media state");
            Check(home.Seek.Cursor == System.Windows.Input.Cursors.Hand && home.Seek.ForceCursor, "Home seek uses the shared live-slider control");
            Check(home.Volume.ActualWidth > 100 && home.Brightness.ActualWidth > 100 &&
                home.HomeGrid.RowDefinitions[5].ActualHeight >= 23, "system controls fit below the media strip");

            for (int i = 0; i < 60; i++) shell.Feeds.RecordMetrics(new(10 + i * .5, 20 + i * .6, 48, null));
            shell.ShowCompactTab(Capsule.CompactTab.System, false);
            var system = (PerformancePage)shell.CurrentWidget!;
            system.SelectMetric(1);
            Draw(shell, "system");
            Check(system.SelectedMetric == 1 && system.SelectedValue == "55%" && system.VisiblePointCount == 60,
                "selected GPU graph renders all retained samples");
            system.SelectMetric(2);
            Check(system.SelectedValue == "48%" && system.VisiblePointCount == 60, "RAM selection updates the same graph");
        }
        finally
        {
            shell.Tools.Dispose();
            shell.StopFeeds();
            shell.Close();
            app.Shutdown();
            local.Delete(true);
        }
    }

    static void Draw(Capsule shell, string page)
    {
        const int width = 952, height = 376;
        shell.Panel.Visibility = Visibility.Visible;
        shell.Panel.Opacity = 1;
        ((TranslateTransform)shell.Panel.RenderTransform).Y = 0;
        shell.Body.Clip = Capsule.AttachedNotch(66, Capsule.CompactWidth, Capsule.CompactHeight + 8, Capsule.NotchRadius, 1);
        Check(shell.Body.Clip.FillContains(new Point(476, .1)) && shell.Body.Clip.FillContains(new Point(48, .1)) &&
            !shell.Body.Clip.FillContains(new Point(48, 120)) && !shell.Body.Clip.FillContains(new Point(66.5, 339.5)),
            "notch touches the top edge, with shaped shoulders and rounded lower corners");
        shell.Body.Measure(new Size(width, height));
        shell.Body.Arrange(new Rect(0, 0, width, height));
        shell.Body.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(shell.Body);
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(476, 0, 1, 1), pixel, 4, 0);
        Check(pixel is [0, 0, 0, 255], "top center is pure black OLED, not a floating layer");
        bitmap.CopyPixels(new Int32Rect(20, 45, 1, 1), pixel, 4, 0);
        Check(pixel[3] == 0, "backdrop outside the notch stays transparent");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap, new Int32Rect(0,0,width,height))));
        using var output = File.Create($"artifacts/oled-{page}.png");
        png.Save(output);
    }
}
