using WinNotch.Windowing;

namespace WinNotch;

internal sealed partial class Core
{
    readonly ShutdownCoordinator shutdown=new(MonitorLayoutController.Shared,Voice.VoiceNote.Session.BlockNewStarts,Widgets.NoteBook.BlockEditingForShutdown);
    bool quitting=>shutdown.InProgress;

    int settingsShutdownAdmission;
    internal async Task<ShutdownPermit?> PrepareForShutdownAsync()
    {
        if(window.WeatherCitySaving){WarnSettingsNotSaved();return null;}
        if(shutdown.InProgress||System.Threading.Interlocked.CompareExchange(ref settingsShutdownAdmission,1,0)!=0)return null;
        IDisposable? settingsLease=null;
        try
        {
            // Commit any ordinary-only pending edit while quitting is still
            // false, so a locale/layout rebuild can restore its Settings view.
            // Explicit and failed drafts must refuse BEFORE shutdown admission.
            settingsLease=await WinNotch.Settings.SettingsShutdownGuard.AcquireAsync(()=>window.PageScroll.Content as Settings.Options);
            if(settingsLease==null){WarnSettingsNotSaved();return null;}
            var permit=await shutdown.PrepareAsync(SettleRecordingForShutdownAsync,ConfirmDisplayExit,FlushFinalNotesForShutdownAsync,ConfirmNotesReadyToHandoff);
            if(permit==null)return null;
            var owned=settingsLease;settingsLease=null;
            return new ShutdownPermit(()=>{try{permit.Dispose();}finally{owned.Dispose();}},permit.ReadyToHandoff,permit.Commit);
        }
        finally{settingsLease?.Dispose();System.Threading.Volatile.Write(ref settingsShutdownAdmission,0);}
    }

    async Task<bool> FlushFinalNotesForShutdownAsync()
    {
        if(window.PageScroll.Content is Settings.Options{AutoApplyEnabled:true,ReadyForShutdown:false})return WarnSettingsNotSaved();
        return await Widgets.NoteBook.Flush(window.ActiveUtilityView)||WarnNotesNotSaved();
    }

    bool ConfirmNotesReadyToHandoff()
    {
        if(window.PageScroll.Content is Settings.Options{AutoApplyEnabled:true,ReadyForShutdown:false})return WarnSettingsNotSaved();
        return !Voice.ManualNoteDrafts.HasPendingDirty||WarnNotesNotSaved();
    }
    static bool WarnSettingsNotSaved()
    {
        MessageBox.Show(Ui.Pick("Настройки не сохранены. Повторите сохранение или отмените черновик, затем повторите выход.","Settings have unsaved changes. Retry saving or discard the draft, then try exiting again."),"WinNotch",MessageBoxButton.OK,MessageBoxImage.Warning);
        return false;
    }

    static bool WarnNotesNotSaved()
    {
        MessageBox.Show(Ui.Pick("Заметки не сохранены. WinNotch продолжает работу, черновик остаётся в памяти. Откройте Заметки и повторите сохранение (Ctrl+S), затем повторите выход.",
            "Notes were not saved. WinNotch will stay open with the draft in memory. Open Notes and retry saving (Ctrl+S), then try exiting again."),
            "WinNotch",MessageBoxButton.OK,MessageBoxImage.Warning);
        return false;
    }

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
