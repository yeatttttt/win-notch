using System.IO;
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
    string vault = "", language = "ru";
    bool closed;

    public VoiceNote()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            try { vault = await Task.Run(ObsidianNotes.LoadVault); ShowVault(); }
            catch (Exception ex) { Status.Text = ex.Message; }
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
        VaultPath.IsEnabled = SpeechLanguage.IsEnabled = !busy;
        Record.IsEnabled = !busy;
        Retry.IsEnabled = !busy;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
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
        language = (string)((ComboBoxItem)SpeechLanguage.SelectedItem).Tag;
        try
        {
            string target = VaultPath.Text.Trim().Trim('"');
            await Task.Run(() => ObsidianNotes.SetVault(target));
            vault = target;
            Status.Text = Ui.Pick("Проверка модели TinyASR…", "Checking TinyASR model…");
            models = await Task.Run(async () =>
            {
                if (!Directory.Exists(target)) throw new DirectoryNotFoundException(Ui.Pick("Папка хранилища недоступна.", "Vault folder unavailable."));
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                limit.CancelAfter(TimeSpan.FromMinutes(8));
                return await TinyAsr.Prepare(limit.Token);
            });
            var recording = await Task.Run(() =>
            {
                lifetime.Token.ThrowIfCancellationRequested();
                var capture = new Microphone();
                try { capture.Start(); return capture; }
                catch { capture.Dispose(); throw; }
            });
            if (closed) { await Task.Run(recording.Dispose); return; }
            mic = recording;
            time.Restart();
            clock.Start();
            Record.Content = Ui.Pick("Остановить и создать", "Stop and save");
            Record.IsEnabled = true;
            Status.Text = Ui.Pick("Идёт запись · 00:00", "Recording · 00:00");
            _ = Observe(recording);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { Status.Text = Ui.Pick("Не удалось начать запись. ", "Could not start recording. ") + ex.Message; Busy(false); }
    }

    async Task Observe(Microphone recording)
    {
        try { await recording.Stopped; }
        catch (Exception ex)
        {
            if (mic != recording) return;
            mic = null;
            clock.Stop();
            Record.Content = Ui.Pick("Начать запись", "Record");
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
        Record.Content = Ui.Pick("Начать запись", "Record");
        try
        {
            Status.Text = Ui.Pick("TinyASR распознаёт запись…", "Transcribing with TinyASR…");
            var text = await Task.Run(async () =>
            {
                byte[] audio;
                using (recording) audio = await recording.Finish();
                if (audio.Length < 3200) return "";
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                limit.CancelAfter(TimeSpan.FromMinutes(10));
                return await TinyAsr.Transcribe(audio, models, language, limit.Token);
            });
            if (closed) return;
            Result.Text = text;
            if (text.Length == 0) { Status.Text = Ui.Pick("Речь не распознана.", "No speech detected."); return; }
            await Save();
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
