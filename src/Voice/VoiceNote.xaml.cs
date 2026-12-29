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
    bool closed, finishing;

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

    public VoiceNote()
    {
        InitializeComponent();
        Mode.Text = Ui.Pick("Автоязык · RU / EN / UK","Auto language · RU / EN / UK");
        VaultCaption.TextWrapping = TextWrapping.Wrap;
        DescribeInput();
        VaultPath.TextChanged += (_,_) => { if (VaultPath.IsEnabled) DescribeInput(); };
        Loaded += async (_, _) =>
        {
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
            finally { if (!closed) Record.IsEnabled = true; }
        };
        clock.Tick += async (_, _) =>
        {
            if (time.Elapsed.TotalSeconds >= Microphone.MaxSeconds) { await Finish(); return; }
            Status.Text = Ui.Pick($"Идёт запись · {time.Elapsed:mm\\:ss}", $"Recording · {time.Elapsed:mm\\:ss}");
        };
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

    void Busy(bool busy)
    {
        VaultPath.IsEnabled = !busy;
        Record.IsEnabled = !busy;
        Retry.IsEnabled = !busy;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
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
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { if (!closed) { Status.Text = Ui.Pick("Не удалось начать запись. ", "Could not start recording. ") + ex.Message; Busy(false); } }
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
        LocalNoteStore.QueueAsync(async () =>
        {
            var text = await transcript;
            if (string.IsNullOrWhiteSpace(text)) return new FinishedNote("",null,null);
            try { return new FinishedNote(text,ObsidianNotes.SaveResolved(target,text,local,legacy),null); }
            catch (Exception ex) { return new FinishedNote(text,null,ex); }
        });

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
            var completed = await Complete(transcript,destination);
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
            Status.Text = saved.InVault
                ? Ui.Pick("Сохранено в Obsidian. ", "Saved to Obsidian. ") + Path.GetFileName(saved.Path)
                : saved.FellBack
                    ? Ui.Pick("Сохранено в Заметки · Obsidian недоступен", "Saved to Notes · Obsidian unavailable")
                    : Ui.Pick("Сохранено в Заметки", "Saved to Notes");
            Retry.Visibility = Visibility.Collapsed;
        }
        else
        {
            Status.Text = Ui.Pick("Распознано, но не удалось сохранить. ", "Transcribed, but could not save. ") + note.SaveError?.Message;
            Retry.Visibility = Visibility.Visible;
        }
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        if (Retry.Visibility != Visibility.Visible) return;
        Busy(true);
        try
        {
            destination = await PrepareDestination();
            if (closed) return;
            var completed = await Complete(Task.FromResult(Result.Text),destination);
            if (!closed) ShowResult(completed);
        }
        catch (Exception ex) { if (!closed) Status.Text = ex.Message; }
        finally { if (!closed) Busy(false); }
    }
}
