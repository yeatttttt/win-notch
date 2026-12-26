using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WinNotch.Voice;

internal sealed class Microphone : IDisposable
{
    internal const int MaxSeconds = 300;
    const int MaxBytes = MaxSeconds * 16000 * 2;
    readonly WasapiCapture capture = new();
    readonly MemoryStream audio = new();
    readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task Stopped => stopped.Task;

    internal Microphone()
    {
        capture.WaveFormat = new WaveFormat(16000, 16, 1);
        capture.DataAvailable += (_, e) =>
        {
            int length = (int)Math.Min(e.BytesRecorded, MaxBytes - audio.Length);
            if (length > 0) audio.Write(e.Buffer, 0, length);
        };
        capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception == null) stopped.TrySetResult();
            else stopped.TrySetException(e.Exception);
        };
    }

    internal void Start() => capture.StartRecording();

    internal async Task<byte[]> Finish()
    {
        capture.StopRecording();
        await Stopped;
        return audio.ToArray();
    }

    public void Dispose()
    {
        capture.Dispose();
        audio.Dispose();
    }
}
