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
    string vault = "";
    Task<string>? live;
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
    bool closed;

    public VoiceNote()
    {
        InitializeComponent();
        Mode.Text = Ui.Pick("Автоопределение · RU / EN / UK","Auto language · RU / EN / UK");
        VaultCaption.Text = Ui.Pick("Папка Obsidian · необязательно","Obsidian vault · optional");
        Loaded += async (_, _) =>
        {
            try { vault = await Task.Run(ObsidianNotes.LoadVault); ShowVault(); }
            catch (Exception ex) { Status.Text = ex.Message; Record.IsEnabled = true; }
        };
        clock.Tick += async (_, _) =>
        {
            if (time.Elapsed.TotalSeconds >= Microphone.MaxSeconds) { await Finish(); return; }
            Status.Text = Ui.Pick($"Идёт запись · {time.Elapsed:mm\\:ss}", $"Recording · {time.Elapsed:mm\\:ss}");
        };
    }

    void ShowVault()
    {
        VaultPath.Text = vault;
        Record.IsEnabled = true;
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
        lifetime.Cancel();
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
            string target = VaultPath.Text.Trim().Trim('"');
            await Task.Run(() => ObsidianNotes.SetVault(target));
            vault = target;
            Status.Text = Ui.Pick("Проверка модели TinyASR…", "Checking TinyASR model…");
            models = await Task.Run(async () =>
            {
                if (target.Length > 0 && !Directory.Exists(target)) throw new DirectoryNotFoundException(Ui.Pick("Папка хранилища недоступна.", "Vault folder unavailable."));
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
        catch (Exception ex) { Status.Text = Ui.Pick("Не удалось начать запись. ", "Could not start recording. ") + ex.Message; Busy(false); }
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
            Status.Text = Ui.Pick("Запись прервалась. ", "Recording interrupted. ") + ex.Message;
            await Task.Run(recording.Dispose);
            return;
        }
        if (mic == recording) await Finish();
    }

    async Task Finish()
    {
        if (mic is not { } recording) return;
        mic = null;
        clock.Stop();
        Busy(true);
        GlowRecording(false);
        try
        {
            Status.Text = Ui.Pick("TinyASR распознаёт запись…", "Transcribing with TinyASR…");
            await Task.Run(async () => { using (recording) await recording.Finish(); });
            var text = await live!;
            if (closed) return;
            Result.Text = text;
            if (text.Length == 0) { Status.Text = Ui.Pick("Речь не распознана.", "No speech detected."); return; }
            if (vault.Length == 0) Status.Text = Ui.Pick("Готово · выделите текст для копирования","Ready · select text to copy");
            else await Save();
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { Status.Text = Ui.Pick("Не удалось распознать запись. ", "Transcription failed. ") + ex.Message; }
        finally { if (!closed) Busy(false); }
    }

    async Task Save()
    {
        string target = vault, text = Result.Text;
        try
        {
            var path = await Task.Run(() => ObsidianNotes.Save(target, text));
            Status.Text = Ui.Pick("Сохранено в Obsidian. ", "Saved to Obsidian. ") + Path.GetFileName(path);
            Retry.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Status.Text = Ui.Pick("Расшифровка готова. Не удалось сохранить заметку. ", "Transcribed, but could not save the note. ") + ex.Message;
            Retry.Visibility = Visibility.Visible;
        }
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        Busy(true);
        try
        {
            string target = VaultPath.Text.Trim().Trim('"');
            await Task.Run(() => ObsidianNotes.SetVault(target));
            vault = target;
            await Save();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Busy(false); }
    }
}
