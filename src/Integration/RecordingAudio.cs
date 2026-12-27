using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;

namespace WinNotch.Integration;

// Inputs share a one-second stereo ring. Silence (including an idle
// loopback device) is represented by empty slots on the same timeline.
internal sealed class RecordingAudio : IDisposable
{
    internal const int Rate = 48000;
    const int Packet = Rate / 50;
    readonly Stopwatch clock = new();
    readonly List<WasapiCapture> devices = new();
    readonly int[] mix = new int[Rate * 2];
    long cursor;
    volatile bool ended;
    internal Exception? Error { get; private set; }

    internal void Start(bool system, bool microphone, Action stop)
    {
        clock.Start();
        if (system) Connect(new WasapiLoopbackCapture());
        if (microphone) Connect(new WasapiCapture());

        void Connect(WasapiCapture capture)
        {
            devices.Add(capture);
            capture.WaveFormat = new WaveFormat(Rate, 16, 2);
            long next = 0;
            capture.DataAvailable += (_, e) =>
            {
                var samples = MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded));
                long start = Now - samples.Length / 2;
                if (Math.Abs(start - next) > Rate / 25) next = Math.Max(next, start);
                Add(next, samples);
                next += samples.Length / 2;
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (ended || e.Exception == null) return;
                Error = e.Exception;
                stop();
            };
            capture.StartRecording();
        }
    }

    long Now => (long)(clock.Elapsed.TotalSeconds * Rate);
    internal void End() { clock.Stop(); ended = true; }

    internal void Add(long start, ReadOnlySpan<short> samples)
    {
        lock (mix)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                long index = start * 2 + i;
                if (index >= cursor * 2 && index < (cursor + Rate) * 2)
                    mix[index % mix.Length] += samples[i];
            }
        }
    }

    internal async Task<MediaStreamSample?> Read()
    {
        while (!ended && Now < cursor + Packet + Rate / 8)
            await Task.Delay(10);
        if (ended && cursor >= Now) return null;
        return Take();
    }

    internal MediaStreamSample Take()
    {
        byte[] bytes = new byte[Packet * 4];
        var output = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
        long start;
        lock (mix)
        {
            start = cursor;
            for (int i = 0; i < output.Length; i++)
            {
                long index = (cursor * 2 + i) % mix.Length;
                output[i] = (short)Math.Clamp(mix[index], short.MinValue, short.MaxValue);
                mix[index] = 0;
            }
            cursor += Packet;
        }
        var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), TimeSpan.FromSeconds((double)start / Rate));
        sample.Duration = TimeSpan.FromMilliseconds(20);
        return sample;
    }

    public void Dispose()
    {
        End();
        foreach (var device in devices) device.Dispose();
    }
}
