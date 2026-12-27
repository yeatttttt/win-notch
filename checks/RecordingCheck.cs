using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Windows.Graphics.Capture;
using Windows.Storage;
using System.Runtime.InteropServices.WindowsRuntime;
using WinNotch.Integration;

internal static class RecordingCheck
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateForWindow(nint self, nint hwnd, in Guid iid, out nint item);

    static GraphicsCaptureItem TestWindow(System.Windows.Window window)
    {
        using var factory = WinRT.ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem",
            new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"));
        var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory.ThisPtr), 3 * IntPtr.Size);
        var create = Marshal.GetDelegateForFunctionPointer<CreateForWindow>(method);
        var iid = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        Marshal.ThrowExceptionForHR(create(factory.ThisPtr, new WindowInteropHelper(window).Handle, in iid, out var item));
        try { return GraphicsCaptureItem.FromAbi(item); }
        finally { Marshal.Release(item); }
    }

    internal static async Task Run()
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
        window.Show();
        var audio = new RecordingAudio();
        audio.Add(0, new short[] { 20000, -20000 });
        audio.Add(0, new short[] { 20000, -20000 });
        var samples = audio.Take().Buffer.ToArray();
        if (BitConverter.ToInt16(samples) != short.MaxValue || BitConverter.ToInt16(samples, 2) != short.MinValue)
            throw new Exception("Audio mix overflow");
        audio.Add(960, new short[] { 2000, -2000 });
        var recorder = new ScreenRecorder(testAudio: audio);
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
            if (profile.Audio == null || rate.Numerator < 55 * rate.Denominator) throw new Exception("Missing audio or low frame rate");
            Console.WriteLine($"MP4 {video.Width}x{video.Height}, {video.Duration}, {new FileInfo(path).Length} bytes");
            if (video.Duration.TotalSeconds < 3.5 || video.Width == 0 || video.Height == 0) throw new Exception("Invalid video");
        }
        finally { recorder.Stop(); window.Close(); }
    }
}
