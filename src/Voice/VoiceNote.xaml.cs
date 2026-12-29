using System.IO;
using System.Windows.Media.Animation;
using System.Threading;
using System.Windows.Controls;

namespace WinNotch.Voice;

public partial class VoiceNote : UserControl, IDisposable
{
    readonly CancellationTokenSource lifetime = new();
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch time = new();
    (string Model, string Vad) models;
    Microphone? mic;
    ObsidianNotes.Destination destination;
    Task<string>? live;
    internal static readonly DictationSession Session = new();
    readonly DictationSession session;
    bool closed, finishing, ready, busy, awaitingOther;
    Guid? recordingToken;

    void GlowRecording(bool active)
    {
        Glow.BeginAnimation(OpacityProperty,null);
        Glow.Opacity = active ? 1 : 0;
        if (TryFindResource("Accent") is SolidColorBrush brush && !Tone.IsFrozen) Tone.Color = brush.Color;
        if (active && SystemParameters.ClientAreaAnimation)
            Glow.BeginAnimation(OpacityProperty,new DoubleAnimation(.38,1,TimeSpan.FromMilliseconds(850))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        Record.Content = active ? "\uE71A" : "\uE720";
        Record.ToolTip = active ? Ui.Pick("Остановить","Stop") : Ui.Pick("Начать запись","Start recording");
        Record.Background = active ? TryFindResource("Accent") as Brush ?? Brushes.MediumPurple : Brushes.Transparent;
        Record.Foreground = active ? Brushes.Black : Brushes.White;
    }

    public VoiceNote() : this(Session) { }

    internal VoiceNote(DictationSession shared)
    {
        session = shared;
        InitializeComponent();
        Discard.Content = Ui.Pick("Удалить черновик", "Discard draft");
        Mode.Text = Ui.Pick("Автоязык · RU / EN / UK","Auto language · RU / EN / UK");
        VaultCaption.TextWrapping = TextWrapping.Wrap;
        DescribeInput();
        VaultPath.TextChanged += (_,_) => { if (VaultPath.IsEnabled) DescribeInput(); };
        Loaded += async (_, _) =>
        {
            if (ready || closed) return;
            session.Changed -= SessionChanged;
            session.Changed += SessionChanged;
            RefreshSession();
            try
            {
                string configured = await Task.Run(ObsidianNotes.LoadVault);
                if (closed) return;
                VaultPath.Text = configured;
                destination = await Task.Run(() => ObsidianNotes.Plan(configured));
                if (closed) return;
                VaultCaption.Text = Describe(destination);
            }
            catch (Exception ex) when (ObsidianNotes.IsStorageFailure(ex))
            {
                if (closed) return;
                Status.Text = Ui.Pick("Не удалось прочитать путь. Можно записать в Заметки.", "Could not read the vault path. You can record into Notes.");
            }
            finally { if (!closed) { ready = true; RefreshSession(); } }
        };
        clock.Tick += async (_, _) =>
        {
            if (time.Elapsed.TotalSeconds >= Microphone.MaxSeconds) { await Finish(); return; }
            Status.Text = Ui.Pick($"Идёт запись · {time.Elapsed:mm\\:ss}", $"Recording · {time.Elapsed:mm\\:ss}");
        };
        RefreshSession();
    }

    void DescribeInput()
    {
        VaultCaption.Text = string.IsNullOrWhiteSpace(VaultPath.Text)
            ? Ui.Pick("Сохранение в Заметки · Obsidian необязателен","Save to Notes · Obsidian optional")
            : Ui.Pick("Obsidian, если доступен; иначе Заметки","Obsidian if available; otherwise Notes");
    }

    internal static string Describe(ObsidianNotes.Destination plan) =>
        plan.Available ? Ui.Pick("Сохранение в Obsidian · при ошибке в Заметки", "Save to Obsidian · fall back to Notes")
        : plan.Requested ? Ui.Pick("Сохранение в Заметки · Obsidian недоступен", "Save to Notes · Obsidian unavailable")
        : Ui.Pick("Сохранение в Заметки · Obsidian необязателен","Save to Notes · Obsidian optional");

    async Task<ObsidianNotes.Destination> PrepareDestination()
    {
        string target = VaultPath.Text.Trim().Trim('"');
        var plan = await Task.Run(() => ObsidianNotes.Plan(target));
        bool settingError = false;
        // A bad path or an inaccessible setting must never prevent recording.
        // Leave the previous setting untouched if the new path is malformed.
        if (plan.Path != null || !plan.Requested)
        {
            try { await Task.Run(() => ObsidianNotes.SetVault(plan.Path ?? "")); }
            catch (Exception ex) when (ObsidianNotes.IsStorageFailure(ex)) { settingError = true; }
        }
        if (!closed) VaultCaption.Text = Describe(plan) +
            (settingError ? Ui.Pick(" · путь не сохранён"," · preference not saved") : "");
        return plan;
    }

    void SessionChanged()
    {
        if (closed || Dispatcher.HasShutdownStarted) return;
        try { Dispatcher.BeginInvoke(() => { if (!closed) RefreshSession(); }); }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted) { }
    }

    internal void RefreshSession()
    {
        var snapshot = session.Current;
        bool pending = snapshot.State == DictationSession.Phase.Failed;
        bool saving = snapshot.State is DictationSession.Phase.Saving or DictationSession.Phase.Retrying;
        if (pending && !busy && snapshot.Draft is { } draft) { awaitingOther = false; ShowResult(draft); }
        else if (saving && !busy)
        {
            awaitingOther = true;
            Status.Text = Ui.Pick("Предыдущая запись ещё сохраняется…", "Finishing the previous recording…");
        }
        else if (!busy && awaitingOther && snapshot.State == DictationSession.Phase.Idle)
        {
            awaitingOther = false;
            Status.Text = snapshot.LastSaved is { } saved ? SavedStatus(saved) : Ui.Pick("Можно начать новую запись", "Ready for a new recording");
        }
        Retry.Visibility = Discard.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        Retry.IsEnabled = Discard.IsEnabled = ready && !busy && pending;
        VaultPath.IsEnabled = ready && !busy && !saving && snapshot.State != DictationSession.Phase.Recording;
        Record.IsEnabled = (ready && !busy && snapshot.State == DictationSession.Phase.Idle) || mic != null;
    }

    void Busy(bool value)
    {
        busy = value;
        RefreshSession();
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        session.Changed -= SessionChanged;
        if (!finishing && recordingToken is Guid token) session.Cancel(token);
        GlowRecording(false);
        // A deliberate Stop has queued final recognition + persistence. Let
        // that transaction finish even if the user switches to Notes meanwhile.
        if (!finishing) lifetime.Cancel();
        clock.Stop();
        if (mic is { } recording) _ = Task.Run(recording.Dispose);
        mic = null;
    }

    private async void RecordClick(object sender, RoutedEventArgs e)
    {
        if (mic != null) { await Finish(); return; }
        if (!ready || busy) return;
        recordingToken = session.Begin();
        if (!recordingToken.HasValue) { RefreshSession(); return; }
        Busy(true);
        Retry.Visibility = Visibility.Collapsed;
        Result.Clear();
        try
        {
            destination = await PrepareDestination();
            if (closed) return;
            Status.Text = Ui.Pick("Проверка модели TinyASR:", "Checking TinyASR model:");
            models = await Task.Run(async () =>
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                limit.CancelAfter(TimeSpan.FromMinutes(8));
                var prepared = await TinyAsr.Prepare(limit.Token);
                await TinyAsr.PrepareLanguage(limit.Token);
                return prepared;
            });
            var recording = await Task.Run(() =>
            {
                lifetime.Token.ThrowIfCancellationRequested();
                var capture = new Microphone(streaming: true);
                try { capture.Start(); return capture; }
                catch { capture.Dispose(); throw; }
            });
            if (closed) { await Task.Run(recording.Dispose); return; }
            mic = recording;
            var progress = new Progress<string>(text =>
            {
                if (closed || mic != recording) return;
                Result.Text = text; Result.ScrollToEnd();
            });
            live = Task.Run(() => TinyAsr.Transcribe([],models,"auto",lifetime.Token,capture: recording,preview: progress));

            time.Restart();
            clock.Start();
            GlowRecording(true);
            Record.IsEnabled = true;
            Status.Text = Ui.Pick("Идёт запись · 00:00", "Recording · 00:00");
            _ = Observe(recording);
            _ = WatchWorker(recording,live);
        }
        catch (OperationCanceledException) when (closed) { if (recordingToken is Guid token) session.Cancel(token); }
        catch (Exception ex)
        {
            if (recordingToken is Guid token) session.Cancel(token);
            if (!closed) { Status.Text = Ui.Pick("Не удалось начать запись. ", "Could not start recording. ") + ex.Message; Busy(false); }
        }
    }

    async Task WatchWorker(Microphone recording, Task<string> worker)
    {
        try { await worker; }
        catch { if (!closed && mic == recording) await Finish(); }
    }

    async Task Observe(Microphone recording)
    {
        try { await recording.Stopped; }
        catch (Exception ex)
        {
            if (mic != recording) return;
            mic = null;
            if (recordingToken is Guid token) session.Cancel(token);
            clock.Stop();
            GlowRecording(false);
            Busy(false);
            Status.Text = Ui.Pick("Запись прервана. ", "Recording interrupted. ") + ex.Message;
            await Task.Run(recording.Dispose);
            return;
        }
        if (mic == recording) await Finish();
    }

    internal record FinishedNote(string Text, ObsidianNotes.SavedNote? Saved, Exception? SaveError);
    // The real Stop path and synthetic transcript checks both use this FIFO
    // entry. Queue immediately: a subsequent Notes page reads after this job.
    internal static Task<FinishedNote> Complete(Task<string> transcript, ObsidianNotes.Destination target,
        string? local = null, string? legacy = null) =>
        LocalNoteStore.QueueAsync(() => SaveResult(transcript,target,local,legacy));

    internal static async Task<FinishedNote> SaveResult(Task<string> transcript, ObsidianNotes.Destination target,
        string? local, string? legacy)
    {
        var text = await transcript;
        if (string.IsNullOrWhiteSpace(text)) return new FinishedNote("",null,null);
        try { return new FinishedNote(text,ObsidianNotes.SaveResolved(target,text,local,legacy),null); }
        catch (Exception ex) { return new FinishedNote(text,null,ex); }
    }

    async Task Finish()
    {
        if (mic is not { } recording) return;
        mic = null;
        finishing = true;
        clock.Stop();
        Busy(true);
        GlowRecording(false);
        try
        {
            Status.Text = Ui.Pick("TinyASR распознаёт запись:", "Transcribing with TinyASR:");
            var worker = live!;
            var transcript = Task.Run(async () => { using (recording) await recording.Finish(); return await worker; });
            var task = recordingToken is Guid token ? session.Finish(token,transcript,destination) : null;
            if (task == null) throw new InvalidOperationException("Dictation session unavailable.");
            var completed = await task;
            if (!closed) ShowResult(completed);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { if (!closed) Status.Text = Ui.Pick("Не удалось распознать запись. ", "Transcription failed. ") + ex.Message; }
        finally
        {
            finishing = false;
            if (closed) lifetime.Cancel(); else Busy(false);
        }
    }

    void ShowResult(FinishedNote note)
    {
        Result.Text = note.Text;
        if (note.Text.Length == 0) { Status.Text = Ui.Pick("Речь не распознана.", "No speech detected."); return; }
        if (note.Saved is { } saved)
        {
            Status.Text = SavedStatus(saved);
            Retry.Visibility = Discard.Visibility = Visibility.Collapsed;
        }
        else
        {
            Status.Text = Ui.Pick("Не сохранено. Текст останется до выхода из WinNotch. ", "Not saved. Text is kept until WinNotch exits. ") + note.SaveError?.Message;
            Retry.Visibility = Discard.Visibility = Visibility.Visible;
        }
    }

    static string SavedStatus(ObsidianNotes.SavedNote saved) => saved.InVault
        ? Ui.Pick("Сохранено в Obsidian. ", "Saved to Obsidian. ") + Path.GetFileName(saved.Path)
        : saved.FellBack
            ? Ui.Pick("Сохранено в Заметки · Obsidian недоступен", "Saved to Notes · Obsidian unavailable")
            : Ui.Pick("Сохранено в Заметки", "Saved to Notes");

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        var snapshot = session.Current;
        if (busy || snapshot.State != DictationSession.Phase.Failed) return;
        Busy(true);
        try
        {
            destination = await PrepareDestination();
            if (closed) return;
            var task = session.Retry(snapshot.Id,destination);
            if (task != null)
            {
                var completed = await task;
                if (!closed) ShowResult(completed);
            }
        }
        catch (Exception ex) { if (!closed) Status.Text = ex.Message; }
        finally { if (!closed) Busy(false); }
    }

    private void DiscardClick(object sender, RoutedEventArgs e)
    {
        var snapshot = session.Current;
        if (busy || snapshot.State != DictationSession.Phase.Failed) return;
        bool confirmed = MessageBox.Show(Ui.Pick("Удалить несохранённый текст? Отменить это действие нельзя.", "Discard the unsaved transcript? This cannot be undone."),
            "WinNotch",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        if (!session.Discard(snapshot.Id,confirmed)) return;
        Result.Clear();
        Status.Text = Ui.Pick("Черновик удалён", "Draft discarded");
        RefreshSession();
    }
}
