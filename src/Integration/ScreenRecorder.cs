using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using WinRT;

namespace WinNotch.Integration;

// Runs on a worker. Frames stay on the GPU and are returned to the capture pool
// only after Media Foundation has finished reading the sample.
internal sealed class ScreenRecorder(bool system = false, bool microphone = false, RecordingAudio? testAudio = null,
    int height = 1080, int fps = 60, int mbps = 14)
{
    readonly Channel<Direct3D11CaptureFrame> frames = Channel.CreateBounded<Direct3D11CaptureFrame>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest }, frame => frame.Dispose());
    readonly TimeSpan Interval = TimeSpan.FromSeconds(1d / fps);
    TimeSpan? first;
    TimeSpan next;
    readonly RecordingAudio? audio = testAudio ?? (system || microphone ? new() : null);
    Exception? failure;
    internal bool Resized { get; private set; }

    internal RecordingProgress Progress { get; }=new();
    internal void Stop() { Progress.Stop(); audio?.End(); frames.Writer.TryComplete(); }

    internal async Task<string> Record(GraphicsCaptureItem item, string folder)
    {
        Directory.CreateDirectory(folder);
        string name = $"WinNotch {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}";
        string path = Path.Combine(folder, name + ".mp4");
        string temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.part");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var stream = file.AsRandomAccessStream())
            {
                await Encode(item, stream);
                await stream.FlushAsync();
            }
            if (failure != null) throw failure;
            if (first == null) throw new IOException("No video frames");
            File.Move(temporary, path);
            return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    async Task Encode(GraphicsCaptureItem item, Windows.Storage.Streams.IRandomAccessStream stream)
    {
        var size = item.Size;
        if (size.Width < 2 || size.Height < 2) throw new InvalidOperationException("Empty capture target");
        using var device = CreateDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 6, size);
        using var session = pool.CreateCaptureSession(item);
        var raw = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)size.Width, (uint)size.Height);
        raw.FrameRate.Numerator = (uint)fps;
        raw.FrameRate.Denominator = 1;
        var source = new MediaStreamSource(new VideoStreamDescriptor(raw)) { BufferTime = TimeSpan.Zero };
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        if (audio == null) profile.Audio = null;
        else
        {
            source.AddStreamDescriptor(new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(RecordingAudio.Rate, 2, 16)));
            profile.Audio = AudioEncodingProperties.CreateAac(RecordingAudio.Rate, 2, 192000);
        }
        double scale = Math.Min(1, Math.Min(height * 16d / 9 / size.Width, (double)height / size.Height));
        profile.Video.Width = (uint)Math.Max(2, (int)(size.Width * scale) & ~1);
        profile.Video.Height = (uint)Math.Max(2, (int)(size.Height * scale) & ~1);
        profile.Video.FrameRate.Numerator = (uint)fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.Bitrate = checked((uint)mbps * 1_000_000);
        var encoder = new MediaTranscoder { HardwareAccelerationEnabled = true };

        void Closed(GraphicsCaptureItem sender, object args) => Stop();
        void Arrived(Direct3D11CaptureFramePool sender, object args)
        {
            try
            {
                var frame = sender.TryGetNextFrame();
                if (frame == null) return;
                if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                {
                    frame.Dispose();
                    Resized = true;
                    Stop();
                }
                else if (!frames.Writer.TryWrite(frame)) frame.Dispose();
                else Progress.FirstFrame();
            }
            catch (Exception ex) { failure = ex; Stop(); }
        }

        pool.FrameArrived += Arrived;
        item.Closed += Closed;
        source.Starting += Starting;
        source.SampleRequested += SampleRequested;
        try
        {
            audio?.Start(system, microphone, Stop);
            session.StartCapture();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (!await frames.Reader.WaitToReadAsync(timeout.Token)) return;
            var setup = await encoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, profile);
            if (!setup.CanTranscode) throw new InvalidOperationException(setup.FailureReason.ToString());
            await setup.TranscodeAsync();
            if (audio?.Error is { } error) throw error;
        }
        finally
        {
            Stop();
            audio?.Dispose();
            source.SampleRequested -= SampleRequested;
            source.Starting -= Starting;
            item.Closed -= Closed;
            pool.FrameArrived -= Arrived;
            while (frames.Reader.TryRead(out var pending)) pending.Dispose();
        }
    }

    static void Starting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args) =>
        args.Request.SetActualStartPosition(TimeSpan.Zero);

    async void SampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var request = args.Request;
        var deferral = request.GetDeferral();
        try
        {
            if (request.StreamDescriptor is AudioStreamDescriptor)
            {
                request.Sample = await audio!.Read();
                return;
            }
            while (await frames.Reader.WaitToReadAsync())
            {
                if (!frames.Reader.TryRead(out var frame)) continue;
                var timestamp = frame.SystemRelativeTime;
                if (timestamp < next - TimeSpan.FromMilliseconds(1))
                {
                    frame.Dispose();
                    continue;
                }
                first ??= timestamp;
                next = (timestamp - next >= Interval ? timestamp : next) + Interval;
                var sample = MediaStreamSample.CreateFromDirect3D11Surface(frame.Surface, timestamp - first.Value);
                sample.Duration = Interval;
                sample.Processed += (_, _) => frame.Dispose();
                request.Sample = sample;
                return;
            }
            request.Sample = null;
        }
        catch (Exception ex) { failure = ex; Stop(); }
        finally
        {
            try { deferral.Complete(); }
            catch (Exception ex) { failure = ex; Stop(); }
        }
    }

    static IDirect3DDevice CreateDevice()
    {
        const int hardware = 1, bgra = 0x20, sdk = 7;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, hardware, 0, bgra, 0, 0, sdk, out var device, 0, 0));
        nint dxgi = 0, wrapper = 0;
        try
        {
            var id = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in id, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out wrapper));
            return MarshalInterface<IDirect3DDevice>.FromAbi(wrapper);
        }
        finally
        {
            if (wrapper != 0) Marshal.Release(wrapper);
            if (dxgi != 0) Marshal.Release(dxgi);
            Marshal.Release(device);
        }
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(nint adapter, int type, nint software, int flags, nint levels,
        int count, int sdk, out nint device, nint level, nint context);
    [DllImport("d3d11.dll")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint result);
}
