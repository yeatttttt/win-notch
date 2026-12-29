using WinNotch.Windowing;

namespace WinNotch;

internal sealed partial class Core
{
    readonly ShutdownCoordinator shutdown=new(MonitorLayoutController.Shared,Voice.VoiceNote.Session.BlockNewStarts,Widgets.NoteBook.BlockEditingForShutdown);
    bool quitting=>shutdown.InProgress;

    internal Task<ShutdownPermit?> PrepareForShutdownAsync()=>
        shutdown.PrepareAsync(SettleRecordingForShutdownAsync,ConfirmDisplayExit);

    static bool ConfirmDisplayExit(MonitorShutdownAttempt attempt)
    {
        if(attempt.Lease==null)
        {
            if(attempt.Result.Pending || attempt.HadPending)
                MessageBox.Show(Ui.Pick("Не удалось безопасно вернуть расположение мониторов. WinNotch продолжает работу. Откройте настройки мониторов и повторите возврат.",
                    "Could not safely restore the monitor layout. WinNotch will stay open. Open monitor settings and retry revert."),
                    "WinNotch",MessageBoxButton.OK,MessageBoxImage.Warning);
            return false;
        }
        string? warning=attempt.Result.PersistenceUncertain
            ? Ui.Pick("Не удалось подтвердить сохранённую конфигурацию мониторов Windows. После перезапуска расположение может отличаться. Всё равно выйти?",
                "The saved Windows display configuration could not be verified. The layout may differ after restart. Exit anyway?")
            : attempt.HadPending && attempt.Result.Status==MonitorApplyStatus.ExternalChange
                ? Ui.Pick("Подключённые дисплеи или их расположение изменились. Прежняя конфигурация не восстановлена, чтобы не менять чужую настройку. Всё равно выйти?",
                    "The display topology or layout changed. The previous configuration was not restored to avoid overwriting an external change. Exit anyway?")
                : null;
        return warning==null || MessageBox.Show(warning,"WinNotch",MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
}
