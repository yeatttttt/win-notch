using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using System.Threading;
using System.Threading.Channels;
using System.Runtime.InteropServices;

namespace WinNotch.Audio;

internal readonly record struct VolumeState(float Level, bool Muted, bool Available);

internal sealed class AudioService : IMMNotificationClient, IDisposable
{
    readonly Dispatcher dispatcher;
    readonly Channel<Action> queue = Channel.CreateUnbounded<Action>(new() { SingleReader = true });
    MMDeviceEnumerator? devices;
    MMDevice? output;
    WasapiLoopbackCapture? capture;
    bool wanted;
    readonly float[] levels = new float[5];
    long timestamp;
    internal event Action<VolumeState>? Changed;
    internal event Action<string>? OutputChanged;
    internal event Action<string>? OutputRouteChanged;
    internal bool Receiving => Stopwatch.GetElapsedTime(Interlocked.Read(ref timestamp)).TotalMilliseconds < 250;
    internal float Band(int i) => Volatile.Read(ref levels[i]);

    internal AudioService(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        _ = Task.Run(async () =>
        {
            await foreach (var action in queue.Reader.ReadAllAsync())
                try { action(); } catch(Exception e) { Trace.TraceWarning(e.Message); }
        });
    }

    internal void Start() => Post(() => Connect(false));
    internal void Listen(bool enabled) => Post(() =>
    {
        wanted = enabled;
        if (enabled) BeginCapture(); else StopCapture();
    });
    internal void SetLevel(float value) => Post(() =>
    {
        if (output != null) output.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(value, 0, 1);
    });
    internal void ToggleMute() => Post(() =>
    {
        if (output != null) output.AudioEndpointVolume.Mute = !output.AudioEndpointVolume.Mute;
    });

    void Post(Action action) => queue.Writer.TryWrite(action);

    void Connect(bool announce)
    {
        Disconnect();
        if (devices == null)
        {
            devices = new();
            devices.RegisterEndpointNotificationCallback(this);
        }
        try
        {
            output = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var volume = output.AudioEndpointVolume;
            volume.OnVolumeNotification += Volume;
            Publish(new(volume.MasterVolumeLevelScalar, volume.Mute, true));
            string route = output.FriendlyName;
            dispatcher.InvokeAsync(() => OutputRouteChanged?.Invoke(route));
            if (announce)
            {
                var name = output.FriendlyName;
                dispatcher.InvokeAsync(() => OutputChanged?.Invoke(name));
            }
        }
        catch (Exception e)
        {
            Trace.TraceWarning(e.Message);
            Publish(default);
            dispatcher.InvokeAsync(() => OutputRouteChanged?.Invoke(""));
            return;
        }
        if (wanted) BeginCapture();
    }

    void Publish(VolumeState state) => dispatcher.InvokeAsync(() => Changed?.Invoke(state));
    void Volume(AudioVolumeNotificationData data) => Publish(new(data.MasterVolume, data.Muted, true));

    void BeginCapture()
    {
        if (capture != null || output == null) return;
        var source = new WasapiLoopbackCapture(output);
        capture = source;
        try
        {
            var format = source.WaveFormat;
            var spectrum = new Spectrum(format.SampleRate);
            source.DataAvailable += (_,e) =>
            {
                if (format.BitsPerSample == 32 && format.Encoding == WaveFormatEncoding.IeeeFloat)
                {
                    var samples = MemoryMarshal.Cast<byte,float>(e.Buffer.AsSpan(0,e.BytesRecorded));
                    for (int i=0; i<samples.Length; i+=format.Channels)
                    {
                        float sum = 0;
                        for (int j=0; j<format.Channels; j++) sum += samples[i+j];
                        spectrum.Feed(sum/format.Channels,levels);
                    }
                }
                else if (format.BitsPerSample == 16)
                {
                    var samples = MemoryMarshal.Cast<byte,short>(e.Buffer.AsSpan(0,e.BytesRecorded));
                    for (int i=0; i<samples.Length; i+=format.Channels)
                    {
                        float sum = 0;
                        for (int j=0; j<format.Channels; j++) sum += samples[i+j];
                        spectrum.Feed(sum/(32768f*format.Channels),levels);
                    }
                }
                else return;
                Interlocked.Exchange(ref timestamp, Stopwatch.GetTimestamp());
            };
            source.RecordingStopped += (_,_) => Post(() => { if (capture == source) StopCapture(); });
            source.StartRecording();
        }
        catch { StopCapture(); throw; }
    }

    void StopCapture()
    {
        var old = capture;
        capture = null;
        old?.Dispose();
        Interlocked.Exchange(ref timestamp,0);
        Array.Clear(levels);
    }

    void Disconnect()
    {
        StopCapture();
        if (output == null) return;
        output.AudioEndpointVolume.OnVolumeNotification -= Volume;
        output.Dispose();
        output = null;
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia) Post(() => Connect(true));
    }
    public void OnDeviceStateChanged(string id, DeviceState state) { }
    public void OnDeviceAdded(string id) { }
    public void OnDeviceRemoved(string id) { }
    public void OnPropertyValueChanged(string id, PropertyKey key) { }

    public void Dispose()
    {
        Post(() =>
        {
            Disconnect();
            devices?.UnregisterEndpointNotificationCallback(this);
            devices?.Dispose();
        });
        queue.Writer.TryComplete();
    }
}
