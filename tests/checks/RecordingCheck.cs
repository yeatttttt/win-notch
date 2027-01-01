using System.IO;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using Windows.Graphics.Capture;
using Windows.Storage;
using System.Runtime.InteropServices.WindowsRuntime;
using WinNotch.Integration;

internal static class RecordingCheck
{
    static GraphicsCaptureItem TestWindow(System.Windows.Window window) =>
        CaptureSource.CreateItem(new WindowInteropHelper(window).Handle,false);

    internal static async Task Reveal()
    {
        var dir = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","reveal-" + Guid.NewGuid().ToString("N"))));
        var target = Path.Combine(dir.FullName,"Запись WinNotch, 01.mp4");
        var sample = Directory.GetFiles("artifacts/recording-test","WinNotch *.mp4").Order().Last();
        File.Copy(sample,target);
        File.Copy(sample,Path.Combine(dir.FullName,"02.mp4"));
        await WinNotch.Core.LaunchRecordingFolder(target);
        Console.WriteLine("TARGET " + target);
    }

    internal static async Task Run()
    {
        await Record(60,1080,14);
        await Record(30,720,5);
    }
    static async Task Record(int fps, int height, int mbps)
    {
        var label = new System.Windows.Controls.TextBlock { FontSize = 32, Foreground = System.Windows.Media.Brushes.White };
        var window = new System.Windows.Window
        {
            Width = 480, Height = 270, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = System.Windows.WindowStyle.None, ResizeMode = System.Windows.ResizeMode.NoResize,
            Content = label, Background = System.Windows.Media.Brushes.MidnightBlue
        };
        var area = Screen.AllScreens.Last().WorkingArea;
        window.Left = area.Left + 80;
        window.Top = area.Top + 100;
        // Keep the source moving throughout the test, including the final seconds.
        var motion = new System.Windows.Media.TranslateTransform();
        label.RenderTransform = motion;
        window.Show();
        motion.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(0, 170, TimeSpan.FromSeconds(1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        var audio = new RecordingAudio();
        audio.Add(0, new short[] { 20000, -20000 });
        audio.Add(0, new short[] { 20000, -20000 });
        var samples = audio.Take().Buffer.ToArray();
        if (BitConverter.ToInt16(samples) != short.MaxValue || BitConverter.ToInt16(samples, 2) != short.MinValue)
            throw new Exception("Audio mix overflow");
        audio.Add(960, new short[] { 2000, -2000 });
        var recorder = new ScreenRecorder(testAudio: audio, height: height, fps: fps, mbps: mbps);
        try
        {
            var target = TestWindow(window);
            var job = Task.Run(() => recorder.Record(target, Path.GetFullPath("artifacts/recording-test")));
            for (int i = 0; i < 80 && !job.IsCompleted; i++)
            {
                label.Text = $"WinNotch   {i:00}";
                await Task.Delay(40);
            }
            await Task.Delay(1500);
            recorder.Stop();
            string path = await job.WaitAsync(TimeSpan.FromSeconds(15));
            var file = await StorageFile.GetFileFromPathAsync(path);
            var video = await file.Properties.GetVideoPropertiesAsync();
            var profile = await Windows.Media.MediaProperties.MediaEncodingProfile.CreateFromFileAsync(file);
            var rate = profile.Video.FrameRate;
            Console.WriteLine($"Audio {profile.Audio?.Subtype}, FPS {rate.Numerator}/{rate.Denominator}");
            if (profile.Audio == null || Math.Abs((double)rate.Numerator/rate.Denominator - fps) > 5) throw new Exception("Missing audio or low frame rate");
            Console.WriteLine($"MP4 {video.Width}x{video.Height}, {video.Duration}, {new FileInfo(path).Length} bytes");
            if (video.Duration.TotalSeconds < 3.5 || video.Width == 0 || video.Height == 0) throw new Exception("Invalid video");
        }
        finally
        {
            motion.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            recorder.Stop();
            window.Close();
        }
    }
}
