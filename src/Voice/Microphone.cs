using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WinNotch.Voice;

internal sealed class Microphone : IDisposable
{
    internal const int MaxSeconds = 300;
    const int MaxBytes = MaxSeconds * 16000 * 2;
    readonly WasapiCapture capture = new();
    readonly MemoryStream? audio;
    int received;
    readonly System.Threading.Channels.Channel<byte[]> chunks = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
    internal async Task StreamTo(Stream destination, System.Threading.CancellationToken token)
    {
        await foreach (var chunk in chunks.Reader.ReadAllAsync(token))
            await destination.WriteAsync(chunk,token);
    }
    readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task Stopped => stopped.Task;

    internal Microphone(bool streaming = false)
    {
        if (!streaming) audio = new();
        capture.WaveFormat = new WaveFormat(16000, 16, 1);
        capture.DataAvailable += (_, e) =>
        {
            int length = Math.Min(e.BytesRecorded, MaxBytes - received);
            if (length > 0)
            {
                received += length;
                if (audio != null) audio.Write(e.Buffer,0,length);
                else chunks.Writer.TryWrite(e.Buffer.AsSpan(0,length).ToArray());
            }
        };
        capture.RecordingStopped += (_, e) =>
        {
            chunks.Writer.TryComplete();
            if (e.Exception == null) stopped.TrySetResult();
            else stopped.TrySetException(e.Exception);
        };
    }

    internal void Start() => capture.StartRecording();

    internal async Task<byte[]> Finish()
    {
        capture.StopRecording();
        await Stopped;
        return audio?.ToArray() ?? [];
    }

    public void Dispose()
    {
        chunks.Writer.TryComplete();
        capture.Dispose();
        audio?.Dispose();
    }
}
