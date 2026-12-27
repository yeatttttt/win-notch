using System.IO;
using System.Windows.Interop;
using Windows.Graphics.Capture;
using WinNotch.Integration;
using WinNotch.Windowing;

namespace WinNotch;

internal sealed partial class Core
{
    readonly GameShortcut recordHotkey = new();
    ScreenRecorder? recorder;
    Task recordingTask = Task.CompletedTask;
    bool picking, quitting;

    static string RecordingsFolder()
    {
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(videos))
            videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
        return Path.Combine(videos, "WinNotch");
    }

    internal static async Task OpenRecordings()
    {
        try
        {
            await Task.Run(() =>
            {
                string folder = Directory.CreateDirectory(RecordingsFolder()).FullName;
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "WinNotch"); }
    }

    void StopRecording() => recorder?.Stop();

    internal Task StopRecordingAsync()
    {
        quitting = true;
        StopRecording();
        return recordingTask;
    }

    async void ToggleRecording()
    {
        if (picking || quitting) return;
        if (recorder != null) { StopRecording(); return; }
        picking = true;
        try
        {
            if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException();
            if (window.Expanded) window.Toggle();
            var picker = new GraphicsCapturePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, new WindowInteropHelper(window).EnsureHandle());
            var target = await picker.PickSingleItemAsync();
            if (target == null || quitting) return;
            window.EnsureWorkspace();
            recorder = new ScreenRecorder(preferences.RecordSystem, preferences.RecordMic);
            recordingTask = Record(target, recorder);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { RecordingError(ex); }
        finally { picking = false; }
    }

    async Task Record(GraphicsCaptureItem target, ScreenRecorder session)
    {
        try
        {
            ShortcutKeys.TryParse("Ctrl+Shift+F9", out var keys);
            bool registered = recordHotkey.Set(keys);
            tray.Recording = true;
            window.ShowRecording(true, registered);
            window.Inbox.Add(registered
                ? Ui.Pick("Запись экрана · стоп Ctrl+Shift+F9", "Screen recording · stop with Ctrl+Shift+F9")
                : Ui.Pick("Запись экрана · остановите через трей", "Screen recording · stop from the tray"));
            string path = await Task.Run(() => session.Record(target, RecordingsFolder()));
            var message = session.Resized
                ? Ui.Pick("Размер окна изменился. Запись сохранена", "Window resized. Recording saved")
                : Ui.Pick("Запись сохранена", "Recording saved");
            window.Notify(message, "\uE714");
            window.Inbox.Add($"{message} · {Path.GetFileName(path)}");
        }
        catch (Exception ex) { RecordingError(ex); }
        finally
        {
            recordHotkey.Set(default);
            recorder = null;
            tray.Recording = false;
            window.ShowRecording(false, false);
        }
    }

    void RecordingError(Exception error)
    {
        Trace.TraceWarning(error.Message);
        window.Notify(Ui.Pick("Ошибка записи экрана", "Screen recording failed"), "\uE7BA");
        window.Inbox.Add(Ui.Pick("Запись экрана", "Screen recording") + " · " + error.Message);
    }
}
