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
    Task? preparingDestination;
    readonly VoiceDestinationSelection destinationSelection;
    readonly Func<IProgress<VoiceSnapshot>,VoiceCaptureRun> createCapture;
    VoiceDestinationSelection.Editor vaultEditor=new(null,"");
    bool loadingDestination,updatingVaultPresentation,showingRetryDestination;
    internal static readonly DictationSession Session = new();
    readonly DictationSession session;
    bool closed, finishing, ready, busy, awaitingOther;
    Guid? recordingToken;

    void GlowRecording(bool active)
    {
        if(parallel){if(active){PresentStage(DictationVisualStage.Recording);PresentElapsed(time.Elapsed);}else ApplyParallelGlow(false);return;}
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

    public VoiceNote() : this(Session,false) { }
    internal VoiceNote(bool parallel) : this(Session,parallel) { }

    internal VoiceNote(DictationSession shared,bool parallel=false,VoiceDestinationSelection? destinationSelection=null,
        Func<IProgress<VoiceSnapshot>,VoiceCaptureRun>? createCapture=null)
    {
        session = shared;this.parallel=parallel;this.destinationSelection=destinationSelection??new();
        this.createCapture=createCapture??(progress=>new VoiceCaptureRun(progress));
        InitializeComponent();
        if(parallel)BuildParallel();
        Discard.Content = Ui.Pick("Удалить черновик", "Discard draft");
        Mode.Text = Ui.Pick("Автоязык · RU / EN / UK","Auto language · RU / EN / UK");
        VaultCaption.TextWrapping = TextWrapping.Wrap;
        DescribeInput();
        if(parallel){Status.Text=Ui.Pick("Чтение настроек…","Reading settings…");PresentStage(DictationVisualStage.Loading);}
        VaultPath.TextChanged += (_,_) => { if (!updatingVaultPresentation&&VaultPath.IsEnabled) DescribeInput(); };
        Loaded += async (_, _) => await LoadDestinationAsync();
        clock.Tick += async (_, _) =>
        {
            if (time.Elapsed.TotalSeconds >= Microphone.MaxSeconds) { await Finish(); return; }
            PresentElapsed(time.Elapsed);
            Status.Text = Ui.Pick($"Идёт запись · {time.Elapsed:mm\\:ss}", $"Recording · {time.Elapsed:mm\\:ss}");
        };
        RefreshSession();
    }

    internal async Task LoadDestinationAsync()
    {
        if(ready||closed||loadingDestination)return;
        loadingDestination=true;
        session.Changed-=SessionChanged;
        session.Changed+=SessionChanged;
        RefreshSession();
        try
        {
            var loaded=await Task.Run(destinationSelection.Load);
            if(closed)return;
            ShowDestination(loaded);
            if(loaded.Reason!=VoiceDestinationSelection.Review.None)Status.Text=ReviewStatus(loaded.Reason);
            else if(parallel&&PresentationStage==DictationVisualStage.Loading&&session.Current.State==DictationSession.Phase.Idle)
                Status.Text=Ui.Pick("При первом запуске может понадобиться загрузка локальной модели. Дальше распознавание работает офлайн.","First use may download the local model. Recognition then runs offline.");
        }
        finally
        {
            loadingDestination=false;
            if(!closed)
            {
                ready=true;
                if(parallel&&PresentationStage==DictationVisualStage.Loading&&session.Current.State==DictationSession.Phase.Idle)PresentStage(DictationVisualStage.Ready);
                RefreshSession();
            }
        }
    }

    static string ReviewStatus(VoiceDestinationSelection.Review review)=>review switch
    {
        VoiceDestinationSelection.Review.Changed=>Ui.Pick("Путь Obsidian обновился. Проверьте место сохранения и нажмите «Начать» снова.","The Obsidian path changed. Review the destination and press Start again."),
        VoiceDestinationSelection.Review.Conflict=>Ui.Pick("Путь изменён в настройках. Ваше изменение не сохранено. Проверьте обновлённый путь и нажмите «Начать» снова.","The path changed in Settings. Your edit was not saved. Review the refreshed path and press Start again."),
        VoiceDestinationSelection.Review.InitialUnavailable=>Ui.Pick("Путь Obsidian не прочитан. При начале записи проверим снова.","Could not read the Obsidian path. Start will check again."),
        VoiceDestinationSelection.Review.SaveUnavailable=>Ui.Pick("Путь Obsidian не сохранён. Нажмите «Начать» снова, чтобы записать в Заметки без изменения настроек.","The Obsidian path was not saved. Press Start again to record into Notes without changing Settings."),
        _=>Ui.Pick("Путь Obsidian не прочитан. Нажмите «Начать» снова, чтобы записать в Заметки без изменения настроек.","Could not read the Obsidian path. Press Start again to record into Notes without changing Settings.")
    };

    void ShowVaultText(string text,string caption,string? actualPath=null)
    {
        updatingVaultPresentation=true;
        try{VaultPath.Text=text;VaultCaption.Text=caption;VaultCaption.ToolTip=actualPath;}
        finally{updatingVaultPresentation=false;}
    }

    void ShowDestination(VoiceDestinationSelection.Result selection)
    {
        vaultEditor=selection.Editor;showingRetryDestination=false;
        string caption=vaultEditor.LocalOffered?Ui.Pick("Следующая запись — в Заметки · настройки не изменятся","Next recording: Notes · Settings unchanged"):
            selection.Reason==VoiceDestinationSelection.Review.InitialUnavailable?Ui.Pick("Место сохранения ещё не проверено","Destination not verified yet"):Describe(selection.Target);
        if(selection.Reason is VoiceDestinationSelection.Review.Changed or VoiceDestinationSelection.Review.Conflict) vaultExpanded=true;
        ShowVaultText(vaultEditor.Text,caption,selection.Target.Path);
    }

    void ShowRetryDestination(ObsidianNotes.Destination target)
    {
        showingRetryDestination=true;
        if(target.Available&&target.Path!=null)vaultExpanded=true;
        // Retry belongs to the failed transcript, not the current path editor.
        // The global setting may already point at a different vault.
        ShowVaultText(target.Path??"",target.Available
            ? Ui.Pick("Повтор: исходный Obsidian · иначе Заметки","Retry: original Obsidian · otherwise Notes")
            : Ui.Pick("Повтор: локально в Заметки","Retry: locally in Notes"),target.Path);
    }

    void DescribeInput()
    {
        VaultCaption.ToolTip=null;
        if(vaultEditor.LocalOffered&&string.Equals(vaultEditor.Text,VaultPath.Text,StringComparison.Ordinal))
        {VaultCaption.Text=Ui.Pick("Следующая запись — в Заметки · настройки не изменятся","Next recording: Notes · Settings unchanged");return;}
        VaultCaption.Text = string.IsNullOrWhiteSpace(VaultPath.Text)
            ? Ui.Pick("Сохранение локально в Заметки · Obsidian необязателен","Save locally to Notes · Obsidian optional")
            : Ui.Pick("Obsidian, если доступен; иначе Заметки","Obsidian if available; otherwise Notes");
    }

    internal static string Describe(ObsidianNotes.Destination plan) =>
        plan.Available ? Ui.Pick("Сохранение в Obsidian · при ошибке в Заметки", "Save to Obsidian · fall back to Notes")
        : plan.Requested ? Ui.Pick("Сохранение локально в Заметки · Obsidian недоступен", "Save locally to Notes · Obsidian unavailable")
        : Ui.Pick("Сохранение локально в Заметки · Obsidian необязателен","Save locally to Notes · Obsidian optional");

    async Task<VoiceDestinationSelection.Result> PrepareDestination()
    {
        var editor=vaultEditor;
        string input=VaultPath.Text;
        var selected=await Task.Run(()=>destinationSelection.Prepare(editor,input));
        if(!closed)ShowDestination(selected);
        return selected;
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
            PresentStage(DictationVisualStage.WaitingOther);
        }
        else if (!busy && awaitingOther && snapshot.State == DictationSession.Phase.Idle)
        {
            awaitingOther = false;
            Status.Text = snapshot.LastSaved is { } saved ? SavedStatus(saved) : Ui.Pick("Можно начать новую запись", "Ready for a new recording");
        }
        if(parallel&&!busy&&!awaitingOther&&snapshot.State==DictationSession.Phase.Idle&&PresentationStage==DictationVisualStage.WaitingOther)
            PresentStage(snapshot.LastSaved.HasValue?DictationVisualStage.Saved:DictationVisualStage.Ready,snapshot.LastSaved);
        Retry.Visibility = Discard.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        Retry.IsEnabled = Discard.IsEnabled = ready && !busy && pending;
        if(!pending&&!saving&&!otherActive&&showingRetryDestination)
        {
            showingRetryDestination=false;
            ShowVaultText(vaultEditor.Text,"",vaultEditor.Snapshot?.Value);
            DescribeInput();
        }
        VaultPath.IsEnabled = ready && !busy && !saving && !otherActive && !pending;
        Record.IsEnabled = (ready && !busy && snapshot.State == DictationSession.Phase.Idle) ||
            active != null && snapshot.State==DictationSession.Phase.Recording;
        if(parallel){if(discardId is Guid id&&(!pending||snapshot.Id!=id))discardId=null;ApplyParallelPresentation();}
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
        AbandonCloseConfirmation();
        session.Changed-=SessionChanged;
        StopParallelVisualMotion();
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
            PresentStage(DictationVisualStage.Preparing);
            var selecting=PrepareDestination();
            preparingDestination=selecting;
            VoiceDestinationSelection.Result selected;
            try{selected=await selecting;}
            finally{preparingDestination=null;}
            if(closed || lifetime.IsCancellationRequested)return;
            if(!selected.CanStart)
            {
                // Require a new deliberate Start after a changed/unknown
                // destination; no capture/model worker has been constructed.
                await session.CancelAfter(token,Task.CompletedTask);
                recordingToken=null;
                if(!closed&&!lifetime.IsCancellationRequested)
                {
                    Status.Text=ReviewStatus(selected.Reason);
                    PresentStage(DictationVisualStage.Ready);Busy(false);
                }
                return;
            }
            destination=selected.Target;
            Status.Text=Ui.Pick("Подготовка TinyASR… · ","Preparing TinyASR… · ")+Describe(destination);
            // Each update is a true recognizer snapshot, and only the latest
            // pending revision may be posted to the UI (no typing simulation).
            preview=new VoicePreview(action=>Dispatcher.BeginInvoke(action,DispatcherPriority.Background),update=>
            {
                if(closed || active!=run)return;
                PresentTranscript(update.Text);
            });
            run=active=createCapture(preview);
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
                PresentStage(DictationVisualStage.Error);Busy(false);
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
            PresentStage(DictationVisualStage.Error);Busy(false);
        }
    }

    internal record FinishedNote(string Text, ObsidianNotes.SavedNote? Saved, Exception? SaveError, ObsidianNotes.Destination Target=default);
    // The real Stop path and synthetic transcript checks both use this FIFO
    // entry. Queue immediately: a subsequent Notes page reads after this job.
    internal static Task<FinishedNote> Complete(Task<string> transcript, ObsidianNotes.Destination target,
        string? local = null, string? legacy = null) =>
        LocalNoteStore.QueueAsync(() => SaveResult(transcript,target,local,legacy));

    internal static async Task<FinishedNote> SaveResult(Task<string> transcript, ObsidianNotes.Destination target,
        string? local, string? legacy)
    {
        var text = await transcript;
        if (string.IsNullOrWhiteSpace(text)) return new FinishedNote("",null,null,target);
        try { return new FinishedNote(text,ObsidianNotes.SaveResolved(target,text,local,legacy),null,target); }
        catch (Exception ex) { return new FinishedNote(text,null,ex,target); }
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
            PresentStage(DictationVisualStage.Finishing);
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
            if(parallel&&!closed&&PresentationStage==DictationVisualStage.Finishing)PresentStage(DictationVisualStage.Error);
            finishing=false;
            if(closed)lifetime.Cancel();else Busy(false);
        }
    }

    internal void ShowResult(FinishedNote note)
    {
        Result.Text = note.Text;
        if (note.Text.Length == 0) { Status.Text = Ui.Pick("Речь не распознана.", "No speech detected.");PresentStage(DictationVisualStage.NoSpeech); return; }
        if (note.Saved is { } saved)
        {
            Status.Text = SavedStatus(saved);
            Retry.Visibility = Discard.Visibility = Visibility.Collapsed;PresentStage(DictationVisualStage.Saved,saved);
        }
        else
        {
            Status.Text = Ui.Pick("Не сохранено. Текст останется до выхода из WinNotch. ", "Not saved. Text is kept until WinNotch exits. ") + note.SaveError?.Message;
            ShowRetryDestination(note.Target);
            Retry.Visibility = Discard.Visibility = Visibility.Visible;PresentStage(DictationVisualStage.FailedSave);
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
        Busy(true);if(parallel){Status.Text=Ui.Pick("Сохранение…","Saving…");PresentStage(DictationVisualStage.Finishing);}
        try
        {
            // The original final transcript owns its frozen destination even
            // when reopened from a different page or after Settings changed.
            var task = session.Retry(snapshot.Id);
            if (task != null)
            {
                var completed = await task;
                if (!closed) ShowResult(completed);
            }
        }
        catch (Exception ex) { if (!closed) Status.Text = ex.Message; }
        finally
        {
            if(!closed)
            {
                if(parallel&&PresentationStage==DictationVisualStage.Finishing&&session.Current.State==DictationSession.Phase.Idle)
                {
                    if(session.Current.LastSaved is {} saved){Status.Text=SavedStatus(saved);PresentStage(DictationVisualStage.Saved,saved);}
                    else {Status.Text=Ui.Pick("Черновик больше недоступен.","Draft no longer available.");PresentStage(DictationVisualStage.Ready);}
                }
                Busy(false);
            }
        }
    }

    private void DiscardClick(object sender, RoutedEventArgs e)
    {
        var snapshot = session.Current;
        if (busy || snapshot.State != DictationSession.Phase.Failed) return;
        if(parallel){BeginParallelDiscard(snapshot.Id);return;}
        bool confirmed = MessageBox.Show(Ui.Pick("Удалить несохранённый текст? Отменить это действие нельзя.", "Discard the unsaved transcript? This cannot be undone."),
            "WinNotch",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        if (!session.Discard(snapshot.Id,confirmed)) return;
        Result.Clear();
        Status.Text = Ui.Pick("Черновик удалён", "Draft discarded");
        RefreshSession();
    }
}
