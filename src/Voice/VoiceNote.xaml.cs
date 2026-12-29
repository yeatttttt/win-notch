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
    VoiceCaptureRun? active;
    VoicePreview? preview;
    ObsidianNotes.Destination destination;
    Task<ObsidianNotes.Destination>? preparingDestination;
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
        bool otherActive = snapshot.State is DictationSession.Phase.Preparing or DictationSession.Phase.Recording or DictationSession.Phase.Cancelling;
        if (pending && !busy && snapshot.Draft is { } draft) { awaitingOther = false; ShowResult(draft); }
        else if ((saving || otherActive) && !busy)
        {
            awaitingOther = true;
            Status.Text = saving ? Ui.Pick("Предыдущая запись ещё сохраняется…", "Finishing the previous recording…")
                : Ui.Pick("Завершается предыдущая диктовка…", "Waiting for the previous dictation…");
        }
        else if (!busy && awaitingOther && snapshot.State == DictationSession.Phase.Idle)
        {
            awaitingOther = false;
            Status.Text = snapshot.LastSaved is { } saved ? SavedStatus(saved) : Ui.Pick("Можно начать новую запись", "Ready for a new recording");
        }
        Retry.Visibility = Discard.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        Retry.IsEnabled = Discard.IsEnabled = ready && !busy && pending;
        VaultPath.IsEnabled = ready && !busy && !saving && !otherActive;
        Record.IsEnabled = (ready && !busy && snapshot.State == DictationSession.Phase.Idle) ||
            active != null && snapshot.State==DictationSession.Phase.Recording;
    }

    void Busy(bool value)
    {
        busy = value;
        RefreshSession();
    }

    public void Dispose()
    {
        if (closed) return;
        closed=true;
        session.Changed-=SessionChanged;
        GlowRecording(false);
        clock.Stop();
        preview?.Close();
        if(!finishing) _=CancelRecordingAsync();
    }

    internal Task CancelRecordingAsync()
    {
        lifetime.Cancel();
        preview?.Close();
        clock.Stop();
        GlowRecording(false);
        var run=active;
        active=null;
        if(!finishing && recordingToken is Guid token)
            return session.CancelAfter(token,run?.CancelAsync()??(Task?)preparingDestination??Task.CompletedTask);
        return Task.CompletedTask;
    }

    private async void RecordClick(object sender,RoutedEventArgs e)
    {
        if(active!=null && session.Current.State==DictationSession.Phase.Recording) {await Finish();return;}
        if(!ready || busy || closed || lifetime.IsCancellationRequested)return;
        recordingToken=session.Begin();
        if(recordingToken is not Guid token) {RefreshSession();return;}
        Busy(true);
        Retry.Visibility=Visibility.Collapsed;
        Result.Clear();
        VoiceCaptureRun? run=null;
        try
        {
            Status.Text=Ui.Pick("Подготовка TinyASR…","Preparing TinyASR…");
            preparingDestination=PrepareDestination();
            destination=await preparingDestination;
            preparingDestination=null;
            if(closed || lifetime.IsCancellationRequested)return;
            // Each update is a true recognizer snapshot, and only the latest
            // pending revision may be posted to the UI (no typing simulation).
            preview=new VoicePreview(action=>Dispatcher.BeginInvoke(action,DispatcherPriority.Background),update=>
            {
                if(closed || active!=run)return;
                double offset=Result.VerticalOffset;
                bool atEnd=offset>=Result.ExtentHeight-Result.ViewportHeight-2;
                Result.Text=update.Text;
                if(atEnd)Result.ScrollToEnd();
                else Result.ScrollToVerticalOffset(offset);
            });
            run=active=new VoiceCaptureRun(preview);
            await run.Started; // native Ready plus successful capture.Start
            if(closed || lifetime.IsCancellationRequested)return;
            if(!session.Recording(token))throw new InvalidOperationException("Dictation session unavailable.");
            time.Restart();
            clock.Start();
            GlowRecording(true);
            Record.IsEnabled=true;
            Status.Text=Ui.Pick("Идёт запись · 00:00","Recording · 00:00");
            _=ObserveRun(run);
        }
        catch(Exception ex)
        {
            // Do not release the session before the process, microphone and
            // pipe tasks have all stopped.
            if(active==run)active=null;
            preview?.Close();
            await session.CancelAfter(token,run?.CancelAsync()??Task.CompletedTask);
            if(!closed && !lifetime.IsCancellationRequested)
            {
                Status.Text=Ui.Pick("Не удалось начать запись. ","Could not start recording. ")+ex.Message;
                Busy(false);
            }
        }
    }

    async Task ObserveRun(VoiceCaptureRun run)
    {
        try
        {
            await run.Completion;
            if(!closed && active==run)await Finish();
        }
        catch(Exception ex)
        {
            if(closed || active!=run)return;
            active=null;
            preview?.Close();
            clock.Stop();
            GlowRecording(false);
            if(recordingToken is Guid token)await session.CancelAfter(token,run.CancelAsync());
            if(closed)return;
            Status.Text=Ui.Pick("Распознавание прервано. Предварительный текст не сохранён. ",
                "Recognition interrupted. Preview not saved. ")+ex.Message;
            Busy(false);
        }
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
        if(active is not { } run)return;
        active=null;
        finishing=true;
        preview?.Close();
        clock.Stop();
        Busy(true);
        GlowRecording(false);
        try
        {
            Status.Text=Ui.Pick("Завершение распознавания…","Finishing recognition…");
            // Queue immediately. The explicit final snapshot, not the last
            // preview, is the sole source of this save.
            run.Stop();
            var task=recordingToken is Guid token?session.Finish(token,run.Completion,destination):null;
            if(task==null)throw new InvalidOperationException("Dictation session unavailable.");
            var completed=await task;
            if(!closed)ShowResult(completed);
        }
        catch(Exception ex)
        {
            if(recordingToken is Guid token)await session.CancelAfter(token,run.CancelAsync());
            if(!closed)Status.Text=Ui.Pick("Не удалось распознать запись. Предварительный текст не сохранён. ",
                "Transcription failed. Preview not saved. ")+ex.Message;
        }
        finally
        {
            finishing=false;
            if(closed)lifetime.Cancel();else Busy(false);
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
