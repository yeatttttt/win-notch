using System.Runtime.InteropServices;
using System.IO;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHParseDisplayName(string name, nint context, out nint item, uint attributes, nint result);

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHOpenFolderAndSelectItems(nint item, uint count, nint children, uint flags);

    internal static Task LaunchRecordingFolder(string path) => Widgets.ClipBoardPage.OnSta(() =>
    {
        if (!File.Exists(path)) throw new FileNotFoundException(Ui.Pick("Запись не найдена.","Recording not found."),path);
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path,0,out var item,0,0));
        try
        {
            // With zero children the absolute PIDL identifies the file to select in its parent.
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item,0,0,0));
            ConfirmSelection(path);
            return true;
        }
        finally { Marshal.FreeCoTaskMem(item); }
    });

    // Explorer can clear the initial shell selection while populating a new video folder.
    // Retry only in the matching folder on this short-lived STA worker.
    static void ConfirmSelection(string path)
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return;
        dynamic shell = Activator.CreateInstance(type)!;
        string? folder = Path.GetDirectoryName(path);
        string name = Path.GetFileName(path);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            System.Threading.Thread.Sleep(200);
            dynamic windows = shell.Windows();
            for (int i = 0; i < windows.Count; i++)
            {
                try
                {
                    dynamic window = windows.Item(i);
                    if (window is null) continue;
                    if (window.Busy) continue;
                    dynamic view = window.Document;
                    if (!string.Equals((string)view.Folder.Self.Path,folder,StringComparison.OrdinalIgnoreCase)) continue;
                    dynamic file = view.Folder.ParseName(name);
                    if (file is null) continue;
                    // SVSI_SELECT | DESELECTOTHERS | ENSUREVISIBLE | FOCUSED
                    view.SelectItem(file,29);
                    return;
                }
                catch (COMException) { } // The window may still be navigating.
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            }
        }
    }

    static async Task RevealRecording(string path)
    {
        try { await LaunchRecordingFolder(path); }
        catch (Exception ex) { MessageBox.Show(ex.Message,"WinNotch"); }
    }

    void StopRecording() => recorder?.Stop();

    internal Task StopRecordingAsync()
    {
        quitting = true;
        StopRecording();
        return Task.WhenAll(recordingTask, Widgets.NoteBook.Flush(window.PageScroll.Content as FrameworkElement));
    }

    void ToggleRecording()
    {
        if (picking || quitting) return;
        if (recorder != null) { StopRecording(); return; }
        if (tray.Hidden) tray.Toggle();
        window.SetDesktopVisibility(true, false);
        window.EnsureWorkspace();
        var setup = new Widgets.RecordingSetup(preferences);
        setup.Start += ChooseSource;
        window.OpenTool(Ui.Pick("Запись экрана", "Screen recording"),setup);
    }

    void ChooseSource(GraphicsCaptureItem target, bool system, bool microphone, int height, int fps, int mbps)
    {
        if (picking || quitting || recorder != null) return;
        picking = true;
        try
        {
            if (window.Expanded) window.Toggle();
            window.EnsureWorkspace();
            var next = preferences with { RecordSystem = system, RecordMic = microphone, VideoHeight = height, VideoFps = fps, VideoMbps = mbps };
            preferences = next;
            _ = Task.Run(() => { try { next.SaveOnly(); } catch (Exception ex) { Trace.TraceWarning(ex.Message); } });
            recorder = new ScreenRecorder(system, microphone, height: height, fps: fps, mbps: mbps);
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
            if (!quitting) window.RecordingSaved(() => _ = RevealRecording(path));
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
