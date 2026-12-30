using System.Runtime.InteropServices;
using System.IO;
using Windows.Graphics.Capture;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Windowing;

namespace WinNotch;

internal sealed partial class Core
{
    readonly GameShortcut recordHotkey = new();
    ScreenRecorder? recorder;
    Task recordingTask = Task.CompletedTask;
    bool picking;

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

    async Task<bool> SettleRecordingForShutdownAsync()
    {
        StopRecording();
        var notes=Widgets.NoteBook.Flush(window.ActiveUtilityView);
        await Task.WhenAll(recordingTask,notes);
        if(!await notes)return WarnNotesNotSaved();
        var draft = Voice.VoiceNote.Session.Current;
        if (draft.State == Voice.DictationSession.Phase.Failed)
        {
            bool confirmed = MessageBox.Show(Ui.Pick("Несохранённая диктовка исчезнет при выходе. Выйти и удалить черновик?", "An unsaved dictation will be lost on exit. Exit and discard the draft?"),
                "WinNotch",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
            return Voice.VoiceNote.Session.Discard(draft.Id,confirmed);
        }
        if (draft.State is Voice.DictationSession.Phase.Preparing or Voice.DictationSession.Phase.Recording)
        {
            bool confirmed = MessageBox.Show(Ui.Pick("Идёт диктовка. Выйти и отменить запись?", "Dictation is in progress. Exit and cancel the recording?"),
                "WinNotch",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
            var current = Voice.VoiceNote.Session.Current;
            if(!confirmed)return false;
            if(current.State==Voice.DictationSession.Phase.Idle)return true;
            if(current.Id!=draft.Id || current.State is not (Voice.DictationSession.Phase.Preparing or Voice.DictationSession.Phase.Recording)
                || window.ActiveDictationView is not {} voice)return false;
            await voice.CancelRecordingAsync();
            return Voice.VoiceNote.Session.Current.State==Voice.DictationSession.Phase.Idle;
        }
        if (draft.State != Voice.DictationSession.Phase.Idle)
        {
            MessageBox.Show(Ui.Pick("Дождитесь сохранения диктовки и повторите выход.", "Wait for dictation to finish saving, then try exiting again."),
                "WinNotch",MessageBoxButton.OK,MessageBoxImage.Information);
            return false;
        }
        return true;
    }

    FrameworkElement CreatePinnedRecording()=>BuildPinnedRecording(recorder!=null,CreateRecordingSetup,StopRecording,recorder?.Progress);

    internal sealed class PinnedRecordingView : System.Windows.Controls.StackPanel
    {
        readonly System.Windows.Controls.TextBlock elapsed=Widgets.Parallel.Text("—:—",13,Widgets.Parallel.Ink,true);
        internal PinnedRecordingView(Action stopAction,RecordingProgress? progress)
        {
            Margin=new Thickness(0,8,0,0);
            Children.Add(Widgets.Parallel.Text(Ui.Pick("Запись экрана выполняется","Screen recording in progress"),13,Widgets.Parallel.Ink));
            elapsed.Margin=new(0,5,0,0);elapsed.Tag="pinned-recording-elapsed";Children.Add(elapsed);
            var stop=new System.Windows.Controls.Button { Content=Ui.Pick("Стоп","Stop"), Height=32, Margin=new Thickness(0,12,0,0) };
            stop.Tag="pinned-recording-stop";stop.Click+=(_,_)=>stopAction();Children.Add(stop);
            Refresh(progress?.Text??"—:—");
        }
        internal void Refresh(string value){if(elapsed.Text!=value)elapsed.Text=value;}
    }
    internal static FrameworkElement BuildPinnedRecording(bool active,Func<FrameworkElement> setup,Action stopAction,RecordingProgress? progress=null)
        =>active?new PinnedRecordingView(stopAction,progress):setup();

    Widgets.RecordingSetup CreateRecordingSetup()
    {
        var setup=new Widgets.RecordingSetup(preferences,parallel:window.SectionFirstMode);setup.Start+=ChooseSource;return setup;
    }

    void ToggleRecording()
    {
        if (picking || quitting) return;
        if (recorder != null) { StopRecording(); return; }
        if (tray.Hidden) tray.Toggle();
        window.SetDesktopVisibility(true, false);
        window.EnsureWorkspace();
        var setup=CreateRecordingSetup();
        window.OpenRecordingSetup(setup);
    }

    void ChooseSource(GraphicsCaptureItem target, bool system, bool microphone, int height, int fps, int mbps)
    {
        if (picking || quitting || recorder != null) return;
        picking = true;
        try
        {
            if (window.Expanded) window.Toggle();
            window.EnsureWorkspace();
            preferences=Preferences.PatchRecording(preferences,system,microphone,height,fps,mbps);
            ObserveSave(Preferences.SaveRecordingAsync(system,microphone,height,fps,mbps));
            recorder = new ScreenRecorder(system, microphone, height: height, fps: fps, mbps: mbps);
            recordingTask = Record(target, recorder);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { RecordingError(ex); }
        finally { picking = false; }
    }

    async Task Record(GraphicsCaptureItem target, ScreenRecorder session)
    {
        string? savedPath=null;
        try
        {
            ShortcutKeys.TryParse("Ctrl+Shift+F9", out var keys);
            bool registered = recordHotkey.Set(keys);
            tray.Recording = true;
            window.ShowRecording(true, registered, session.Progress);
            window.Inbox.Add(registered
                ? Ui.Pick("Запись экрана · стоп Ctrl+Shift+F9", "Screen recording · stop with Ctrl+Shift+F9")
                : Ui.Pick("Запись экрана · остановите через трей", "Screen recording · stop from the tray"));
            string path = await Task.Run(() => session.Record(target, RecordingsFolder()));
            var message = session.Resized
                ? Ui.Pick("Размер окна изменился. Запись сохранена", "Window resized. Recording saved")
                : Ui.Pick("Запись сохранена", "Recording saved");
            savedPath=path;
            window.Inbox.Add($"{message} · {Path.GetFileName(path)}");
        }
        catch (Exception ex) { RecordingError(ex); }
        finally
        {
            recordHotkey.Set(default);
            recorder = null;
            tray.Recording = false;
            window.ShowRecording(false, false);
            if(!quitting&&savedPath is { } path)window.RecordingSaved(()=>_=RevealRecording(path));
        }
    }

    void RecordingError(Exception error)
    {
        Trace.TraceWarning(error.Message);
        window.Notify(Ui.Pick("Ошибка записи экрана", "Screen recording failed"), "\uE7BA");
        window.Inbox.Add(Ui.Pick("Запись экрана", "Screen recording") + " · " + error.Message);
    }
}
