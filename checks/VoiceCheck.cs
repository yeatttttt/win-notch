using System.IO;
using System.Text;
using NAudio.Wave;
using WinNotch.Voice;

internal static class VoiceCheck
{
    internal static void TestNotes()
    {
        var vault = Directory.CreateTempSubdirectory("WinNotch-vault-");
        try
        {
            const string text = "Тест голосовой заметки";
            string path = ObsidianNotes.Save(vault.FullName, text);
            string duplicate = ObsidianNotes.Save(vault.FullName, text);
            if (path == duplicate || Path.GetExtension(path) != ".md" ||
                !File.ReadAllText(path, Encoding.UTF8).EndsWith(text + "\n") ||
                vault.GetFiles().Length != 2)
                throw new Exception("Invalid Obsidian notes");
            Console.WriteLine("OK Obsidian Markdown saves without overwriting");
        }
        finally { vault.Delete(true); }
    }

    internal static async Task<int> Transcribe()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var input = new WaveFileReader("artifacts/voice-fixture.wav");
        if (input.WaveFormat.SampleRate != 16000 || input.WaveFormat.Channels != 1 || input.WaveFormat.BitsPerSample != 16)
            throw new Exception("Expected PCM16LE 16 kHz mono");
        using var samples = new MemoryStream();
        await input.CopyToAsync(samples, limit.Token);
        string cache = Path.GetFullPath("artifacts/voice-test-cache");
        var models = await TinyAsr.Prepare(limit.Token, cache);
        var updates = new Preview();
        string transcript = await TinyAsr.Transcribe(samples.ToArray(), models, "auto", limit.Token, cache, preview:updates);
        if (updates.Count < 2) throw new Exception("No interim transcript");
        Console.WriteLine($"OK automatic language, {updates.Count} transcript updates");
        if (!transcript.Contains("note", StringComparison.OrdinalIgnoreCase) ||
            !transcript.Contains("tomorrow", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Unexpected transcription: " + transcript);
        string path = ObsidianNotes.Save(cache, transcript);
        if (!File.ReadAllText(path).Contains(transcript, StringComparison.Ordinal))
            throw new Exception("Transcription was not saved to vault");
        Console.WriteLine("OK TinyASR / Obsidian: " + transcript);
        return 0;
    }

    sealed class Preview : IProgress<string>
    {
        internal int Count;
        public void Report(string text) { if (text.Length != 0) Count++; }
    }
    internal static async Task<int> Capture()
    {
        using var recording = new Microphone();
        recording.Start();
        await Task.Delay(350);
        var pcm = await recording.Finish().WaitAsync(TimeSpan.FromSeconds(5));
        if (pcm.Length == 0 || pcm.Length % 2 != 0) throw new Exception("No PCM frames received");
        Console.WriteLine($"OK microphone PCM16LE 16 kHz mono ({pcm.Length} bytes, discarded)");
        return 0;
    }
}
