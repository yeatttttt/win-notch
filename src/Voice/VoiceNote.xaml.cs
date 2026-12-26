using System.IO;
using System.Threading;
using System.Windows.Controls;

namespace WinNotch.Voice;

public partial class VoiceNote : Window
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
            finally { Browse.IsEnabled = true; }
        };
        clock.Tick += async (_, _) =>
        {
            if (time.Elapsed.TotalSeconds >= Microphone.MaxSeconds) { await Finish(); return; }
            Status.Text = $"Идёт запись · {time.Elapsed:mm\\:ss}";
        };
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            clock.Stop();
            if (mic is { } recording) _ = Task.Run(recording.Dispose);
            mic = null;
        };
    }

    void ShowVault()
    {
        VaultLabel.Text = vault.Length == 0 ? "Папка не выбрана" : vault;
        VaultLabel.ToolTip = VaultLabel.Text;
        Record.IsEnabled = vault.Length != 0;
    }

    void Busy(bool busy)
    {
        Browse.IsEnabled = SpeechLanguage.IsEnabled = !busy;
        Record.IsEnabled = !busy && vault.Length != 0;
        Retry.IsEnabled = !busy;
    }

    private async void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Выберите папку хранилища Obsidian" };
        if (Directory.Exists(vault)) dialog.InitialDirectory = vault;
        if (dialog.ShowDialog(this) != true) return;
        Busy(true);
        try
        {
            await Task.Run(() => ObsidianNotes.SetVault(dialog.FolderName));
            vault = dialog.FolderName;
            ShowVault();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Busy(false); }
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
            string target = vault;
            Status.Text = "Проверка модели TinyASR…";
            models = await Task.Run(async () =>
            {
                if (!Directory.Exists(target)) throw new DirectoryNotFoundException("Папка хранилища недоступна.");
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
            Record.Content = "Остановить и создать";
            Record.IsEnabled = true;
            Status.Text = "Идёт запись · 00:00";
            _ = Observe(recording);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { Status.Text = "Не удалось начать запись. " + ex.Message; Busy(false); }
    }

    async Task Observe(Microphone recording)
    {
        try { await recording.Stopped; }
        catch (Exception ex)
        {
            if (mic != recording) return;
            mic = null;
            clock.Stop();
            Record.Content = "Начать запись";
            Busy(false);
            Status.Text = "Запись прервалась. " + ex.Message;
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
        Record.Content = "Начать запись";
        try
        {
            Status.Text = "TinyASR распознаёт запись…";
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
            if (text.Length == 0) { Status.Text = "Речь не распознана."; return; }
            await Save();
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { Status.Text = "Не удалось распознать запись. " + ex.Message; }
        finally { if (!closed) Busy(false); }
    }

    async Task Save()
    {
        string target = vault, text = Result.Text;
        try
        {
            var path = await Task.Run(() => ObsidianNotes.Save(target, text));
            Status.Text = "Сохранено в Obsidian. " + Path.GetFileName(path);
            Retry.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Status.Text = "Расшифровка готова. Не удалось сохранить заметку. " + ex.Message;
            Retry.Visibility = Visibility.Visible;
        }
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        Busy(true);
        try { await Save(); }
        finally { Busy(false); }
    }
}
