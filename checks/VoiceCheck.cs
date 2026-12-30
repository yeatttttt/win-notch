using System.IO;
using System.Text;
using NAudio.Wave;
using WinNotch.Voice;

internal static class VoiceCheck
{
    internal static void TestNotes()
    {
        VaultSettingCheck.Run();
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
        TestDraftSession();
        VoiceDestinationCheck.Run();
        VoiceStreamingCheck.TestProtocolAndLease();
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

    static void TestDraftSession()
    {
        var root = Directory.CreateTempSubdirectory("WinNotch-draft-test-");
        try
        {
            string local = Path.Combine(root.FullName,"notes.json");
            string legacy = Path.Combine(root.FullName,"note.txt");
            const string text = "Синтетический черновик";
            File.WriteAllText(local,"corrupt fixture");
            var session = new DictationSession();
            var token = session.Begin()!.Value;
            CheckLocal(session.Recording(token),"synthetic recording ready");
            var transcript = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = session.Finish(token,transcript.Task,default,local,legacy)!;
            CheckLocal(session.Current.State==DictationSession.Phase.Saving && session.Begin()==null &&
                session.Finish(token,Task.FromResult(text),default,local,legacy)==null,
                "prior Stop reserves the session until persistence finishes");
            // No Loaded event, real local settings, or microphone. Simulate
            // closing the old page while its stopped recording is finishing.
            using (var oldPage=new VoiceNote(session))
            {
                CheckLocal(!oldPage.Record.IsEnabled,"new view cannot record during previous save");
            }
            transcript.SetResult(text);
            var failed = first.GetAwaiter().GetResult();
            LocalNoteStore.Flush().GetAwaiter().GetResult();
            CheckLocal(failed.SaveError!=null && session.Current.Draft?.Text==text &&
                session.Current.State==DictationSession.Phase.Failed &&
                session.Begin()==null, "failed transcript survives navigation in RAM before queue flush returns");
            using (var reopened = new VoiceNote(session))
            {
                CheckLocal(reopened.Result.Text==text &&
                    reopened.Retry.Visibility==System.Windows.Visibility.Visible &&
                    reopened.Discard.Visibility==System.Windows.Visibility.Visible &&
                    !reopened.Record.IsEnabled,"reopened WPF view exposes exact unsaved draft and both actions");
                CheckLocal(reopened.Status.Text.StartsWith(WinNotch.Ui.Pick("Не сохранено.","Not saved."),StringComparison.Ordinal) &&
                    reopened.Status.Text.Contains(WinNotch.Ui.Pick("до выхода из WinNotch","until WinNotch exits"),StringComparison.Ordinal),
                    "WPF warning explicitly says failed draft is not durable beyond this process");
            }
            session.Cancel(token);
            CheckLocal(!session.Discard(token,false) && !session.Discard(Guid.NewGuid(),true) &&
                session.Current.Draft?.Text==text,"cancel and stale confirmation cannot discard pending draft");

            File.WriteAllText(local,"[]");
            var unblock = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hold = LocalNoteStore.QueueAsync(()=>unblock.Task);
            using var shutdownAdmission=session.BlockNewStarts();
            var retry = session.Retry(token,local,legacy)!;
            CheckLocal(session.Current.State==DictationSession.Phase.Retrying &&
                session.Retry(token,local,legacy)==null &&
                session.Begin()==null && !session.Discard(token,true),
                "in-flight retry rejects duplicate requests, recording and discard");
            unblock.SetResult(true); hold.GetAwaiter().GetResult();
            var saved = retry.GetAwaiter().GetResult();
            CheckLocal(saved.Saved is { InVault:false } && session.Current.State==DictationSession.Phase.Idle &&
                session.Retry(token,local,legacy)==null &&
                LocalNoteStore.Read(local,legacy).SequenceEqual([text]),"successful retry commits exactly once and releases session");
            using (var reopened=new VoiceNote(session))
                CheckLocal(reopened.Result.Text!=text && reopened.Retry.Visibility==System.Windows.Visibility.Collapsed,
                    "saved text is not retained as an unsaved draft");

            CheckLocal(session.Begin()==null,"saved failed-draft retry completes under shutdown gate without allowing new capture");
            shutdownAdmission.Dispose();
            var next=session.Begin()!.Value;
            session.Cancel(next);
            CheckLocal(session.Current.State==DictationSession.Phase.Idle,"cancel before Stop releases reservation");
            File.WriteAllText(local,"broken again");
            next=session.Begin()!.Value;
            CheckLocal(session.Recording(next),"synthetic second recording ready");
            session.Finish(next,Task.FromResult("explicit discard"),default,local,legacy)!.GetAwaiter().GetResult();
            CheckLocal(session.Discard(next,true) && session.Current.Draft==null &&
                session.Current.State==DictationSession.Phase.Idle &&
                File.ReadAllText(local)=="broken again","confirmed discard only clears RAM, not existing notes");
            var active=session.Begin();
            CheckLocal(active.HasValue,"new recording allowed following confirmed discard");
            session.Cancel(active!.Value);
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
