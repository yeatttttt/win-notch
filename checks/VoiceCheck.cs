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
        TestLocalNotes();
    }


    static void CheckLocal(bool ok,string label)
    {
        if (!ok) throw new Exception("Dictation storage: " + label);
        Console.WriteLine("OK dictation " + label);
    }

    static void TestLocalNotes()
    {
        var root = Directory.CreateTempSubdirectory("WinNotch-local-note-test-");
        try
        {
            string local = Path.Combine(root.FullName,"notes.json");
            string legacy = Path.Combine(root.FullName,"note.txt");
            const string text = "Заметка / fixture\n..\\CON:*.md";
            File.WriteAllText(legacy,"manual legacy");
            var stopped=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=VoiceNote.Complete(stopped.Task,ObsidianNotes.Plan(""),local,legacy);
            var open=LocalNoteStore.Queue(() => LocalNoteStore.Read(local,legacy));
            CheckLocal(!open.IsCompleted,"opening Notes waits for stopped dictation");
            stopped.SetResult(text);
            var saved=pending.GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:false,FellBack:false } && saved.Text==text &&
                open.GetAwaiter().GetResult().SequenceEqual(["manual legacy",text]) &&
                File.ReadAllText(legacy)=="manual legacy","no vault saves to same Notes store, preserving legacy");

            LocalNoteStore.Queue(() => { LocalNoteStore.Write(local,["edited manually",text]); return true; }).GetAwaiter().GetResult();
            var vault = root.CreateSubdirectory("vault");
            var available=ObsidianNotes.Plan(vault.FullName);
            saved=VoiceNote.Complete(Task.FromResult(text),available,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:true,FellBack:false,Path:not null } &&
                Path.GetDirectoryName(saved.Saved.Value.Path)==vault.FullName &&
                File.ReadAllText(saved.Saved.Value.Path!).EndsWith(text+"\n") &&
                LocalNoteStore.Read(local,legacy).SequenceEqual(["edited manually",text]),"vault preserved; safe filename from date/GUID, no local duplicate");

            var missing=ObsidianNotes.Plan(Path.Combine(root.FullName,"missing"));
            saved=VoiceNote.Complete(Task.FromResult("offline"),missing,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:false,FellBack:true } &&
                LocalNoteStore.Read(local,legacy).SequenceEqual(["edited manually",text,"offline"]),"unavailable vault at start");

            var removed=root.CreateSubdirectory("removed");
            var atStart=ObsidianNotes.Plan(removed.FullName);
            removed.Delete();
            saved=VoiceNote.Complete(Task.FromResult("after loss"),atStart,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:false,FellBack:true } &&
                LocalNoteStore.Read(local,legacy).SequenceEqual(["edited manually",text,"offline","after loss"]),"vault removed during recording");

            // Existing directory, but destination is now a file: I/O failure
            // also falls back once, with the original transcript intact.
            File.WriteAllText(removed.FullName,"not a vault");
            saved=VoiceNote.Complete(Task.FromResult("blocked"),atStart,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:false,FellBack:true } &&
                LocalNoteStore.Read(local,legacy).Last()=="blocked","unwritable/replaced destination");
            CheckLocal(ObsidianNotes.Plan("relative\\path").Requested &&
                !ObsidianNotes.Plan("relative\\path").Available,"invalid relative path remains local");

            var before=File.ReadAllText(local);
            saved=VoiceNote.Complete(Task.FromResult(" \n "),default,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.Saved==null && saved.Text=="" && File.ReadAllText(local)==before,"no speech writes nothing");

            File.WriteAllText(local,"malformed JSON");
            saved=VoiceNote.Complete(Task.FromResult("recover me"),default,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.SaveError!=null && saved.Text=="recover me" &&
                File.ReadAllText(local)=="malformed JSON","corrupt Notes preserved; transcript remains retryable");
            File.WriteAllText(local,before);
            saved=VoiceNote.Complete(Task.FromResult(saved.Text),default,local,legacy).GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:false } &&
                LocalNoteStore.Read(local,legacy).Count(s=>s=="recover me")==1,"explicit retry stores exactly once");
            CheckLocal(!root.GetFiles("*.tmp",SearchOption.AllDirectories).Any(),"no temporary note files left");
        }
        finally { root.Delete(true); }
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
