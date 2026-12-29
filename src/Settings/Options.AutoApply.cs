using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinNotch.Settings;

public partial class Options
{
    readonly bool autoApply;
    readonly Func<Preferences,Preferences,Task<Preferences>> checkedPersist;
    readonly Func<bool,bool,Task<bool>> startupPersist;
    readonly Func<Task<Preferences>> checkedRead;
    Preferences durableBaseline;
    DispatcherTimer? autoTimer;
    Task<bool>? activeSave;
    bool ordinaryFailed,explicitFailed,discarding,restoring,applyingCommitted,shutdownEditingBlocked;
    bool? restoreStartup;
    (Preferences Before,Preferences Desired)? runtimePending;
    bool runtimeConflict;
    internal bool AutoApplyEnabled=>autoApply&&ParallelPresentation;
    internal bool HasOrdinaryChanges=>AutoApplyEnabled&&initialDraft!=null&&Preferences.OrdinaryOptionsDraft(initialDraft,CapturePreferences())!=initialDraft;
    internal bool HasExplicitChanges=>initialDraft!=null&&(CapturePreferences()!=Preferences.OrdinaryOptionsDraft(initialDraft,CapturePreferences())||
        startupBaseline is bool prior&&Startup.IsChecked!=prior);
    internal bool BlocksNavigation=>shutdownEditingBlocked||IsSaving||AutoApplyEnabled&&!discarding&&!applyingCommitted&&(HasOrdinaryChanges||ordinaryFailed||explicitFailed||runtimePending!=null||HasExplicitChanges||HasDestinationDraft);
    internal bool ReadyForShutdown=>!IsSaving&&!HasChanges&&!ordinaryFailed&&!explicitFailed&&!HasDestinationDraft;
    internal bool CanSettleForShutdown=>AutoApplyEnabled&&!HasExplicitChanges&&!HasDestinationDraft&&!ordinaryFailed&&!explicitFailed&&(!IsSaving||activeSave is {IsCompleted:false});
    internal IDisposable? BlockEditingForShutdown()
    {
        if(!ReadyForShutdown||shutdownEditingBlocked)return null;
        shutdownEditingBlocked=true;autoTimer?.Stop();bool enabled=IsEnabled;IsEnabled=false;RefreshDirty();
        return new SettingsEditLease(()=>{shutdownEditingBlocked=false;if(!IsSaving)IsEnabled=enabled;RefreshDirty();});
    }
    internal event Action<Preferences,Preferences>? Applied;
    internal event Action<ReopenState>? ReloadRequested;

    internal sealed record ReopenState(Category Category,Preferences Before,Preferences Draft,bool? Startup,string? FocusName,DestinationReopen Destinations);
    internal ReopenState CaptureReopenState(bool preserve=true)
    {
        var before=initialDraft??CapturePreferences();
        var draft=preserve?CapturePreferences():before;
        var focused=Keyboard.FocusedElement as FrameworkElement;
        string? name=focused!=null&&IsAncestorOf(focused)?focused.Name:null;
        return new(CurrentCategory,before,draft,preserve&&startupBaseline is bool old&&Startup.IsChecked!=old?Startup.IsChecked:null,name,CaptureDestinations(preserve));
    }
    internal void RestoreReopenState(ReopenState state)
    {
        restoring=true;
        try
        {
            // Carry only edits not yet committed. Current persisted state is
            // the new editor baseline; a runtime-owned field is never cloned.
            var b=state.Before;var d=state.Draft;
            if(b.AutoClipboard!=d.AutoClipboard)AutoClipboard.IsChecked=d.AutoClipboard;
            if(b.GameOverlay!=d.GameOverlay)GameOverlay.IsChecked=d.GameOverlay;
            if(b.GameShortcut!=d.GameShortcut)Shortcut.Text=d.GameShortcut;
            if(b.GameAnchor!=d.GameAnchor)SelectGameAnchor(d.GameAnchor);
            if(b.Metrics!=d.Metrics)
            {
                Cpu.IsChecked=d.Metrics.HasFlag(GameMetrics.Cpu);Gpu.IsChecked=d.Metrics.HasFlag(GameMetrics.Gpu);
                Ram.IsChecked=d.Metrics.HasFlag(GameMetrics.Ram);Clock.IsChecked=d.Metrics.HasFlag(GameMetrics.Clock);Battery.IsChecked=d.Metrics.HasFlag(GameMetrics.Battery);Vram.IsChecked=d.Metrics.HasFlag(GameMetrics.Vram);
            }
            if((b.Position?.Locked??false)!=(d.Position?.Locked??false))LockPosition.IsChecked=d.Position?.Locked==true;
            if(b.SectionFirst!=d.SectionFirst)SectionFirstMode.IsChecked=d.SectionFirst;
            if(b.Compact!=d.Compact)Compact.IsChecked=d.Compact;
            if(b.HiddenTabs!=d.HiddenTabs)legacyHiddenDraft=d.HiddenTabs;
            if(b.ShowPlayerTab!=d.ShowPlayerTab)legacyPlayerDraft=d.ShowPlayerTab;
            if(b.ShowCodexTab!=d.ShowCodexTab)legacyCodexDraft=d.ShowCodexTab;
            RefreshSectionOptions();restoreStartup=state.Startup;
            if(startupBaseline.HasValue&&restoreStartup.HasValue)Startup.IsChecked=restoreStartup;
            RestoreDestinations(state.Destinations);SelectCategory(state.Category);
        }
        finally{restoring=false;RefreshDirty();}
        if(!string.IsNullOrEmpty(state.FocusName))Dispatcher.BeginInvoke(()=>
        {if(IsLoaded&&FindName(state.FocusName) is FrameworkElement{IsVisible:true,IsEnabled:true} target)target.Focus();},DispatcherPriority.Input);
    }
    void InitializeAutoApply()
    {
        if(!AutoApplyEnabled)return;
        autoTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(240)};
        autoTimer.Tick+=async (_,_)=>{autoTimer.Stop();await FlushAutosaveAsync();};
        // An ordinary pending edit blocks shell navigation. Unloaded may also
        // happen during a completed layout rebuild; never replay a stale timer.
        Unloaded+=(_,_)=>autoTimer.Stop();
    }
    string LiveFooterText=>IsSaving?Ui.Pick("Сохранение…","Saving…"):
        runtimePending!=null?Ui.Pick("Сохранено, применение не завершено","Saved; application incomplete"):
        ordinaryFailed||explicitFailed?Ui.Pick("Не сохранено","Not saved"):
        HasOrdinaryChanges?Ui.Pick("Применяем изменения…","Applying changes…"):
        HasExplicitChanges?Ui.Pick("Подтвердите изменения","Confirm changes"):
        HasDestinationDraft?Ui.Pick("Путь или город не применены","Path or city not applied"):
        CurrentCategory==Category.Game?Ui.Pick("Нет изменений","No changes"):Ui.Pick("Сохраняется автоматически","Saved automatically");
    void UpdateAutoApplyState()
    {
        if(!AutoApplyEnabled)return;
        if(ordinaryFailed&&!HasOrdinaryChanges){ordinaryFailed=false;if(!explicitFailed)Error.Text="";}
        if(explicitFailed&&!HasExplicitChanges){explicitFailed=false;if(!ordinaryFailed)Error.Text="";}
        if(!restoring&&!discarding&&!shutdownEditingBlocked&&!IsSaving&&!ordinaryFailed&&runtimePending==null&&HasOrdinaryChanges)
        {autoTimer?.Stop();autoTimer?.Start();}
        else autoTimer?.Stop();
        bool explicitActions=HasExplicitChanges||ordinaryFailed||explicitFailed||runtimePending!=null;
        Save.Visibility=CancelChanges.Visibility=explicitActions?Visibility.Visible:Visibility.Collapsed;
        Save.Content=runtimePending!=null?Ui.Pick("Повторить применение","Retry apply"):ordinaryFailed||explicitFailed?Ui.Pick("Повторить","Retry"):Ui.Pick("Применить","Apply");
        CancelChanges.Content=runtimeConflict?Ui.Pick("Перечитать","Reload"):runtimePending!=null&&!HasChanges&&!HasDestinationDraft?Ui.Pick("Закрыть","Close"):Ui.Pick("Отменить","Discard");
        Save.IsEnabled=!shutdownEditingBlocked&&!IsSaving&&(runtimePending!=null||ordinaryFailed||explicitFailed||HasExplicitChanges&&!HasOrdinaryChanges);
        CancelChanges.IsEnabled=!shutdownEditingBlocked&&!IsSaving;
    }
    internal Task<bool> FlushAutosaveAsync()
    {
        autoTimer?.Stop();
        if(!AutoApplyEnabled)return Task.FromResult(!IsSaving);
        if(shutdownEditingBlocked)return Task.FromResult(ReadyForShutdown);
        if(activeSave is {IsCompleted:false})return activeSave;
        if(runtimePending!=null)return Task.FromResult(false);
        if(!HasOrdinaryChanges)return Task.FromResult(!IsSaving&&!ordinaryFailed);
        if(IsSaving)return Task.FromResult(false);
        return activeSave=SaveOrdinaryAsync();
    }
    async Task<bool> SaveOrdinaryAsync()
    {
        if(initialDraft==null)return false;
        var editorBefore=initialDraft;
        var editorAfter=Preferences.OrdinaryOptionsDraft(editorBefore,CapturePreferences());
        if(editorAfter==editorBefore)return true;
        var before=durableBaseline;
        var desired=Preferences.MergeOptions(before,editorBefore,editorAfter,applyLock:false);
        Error.Text="";ordinaryFailed=false;IsSaving=true;IsEnabled=false;RefreshDirty();
        try
        {
            Saving?.Invoke();
            await checkedPersist(desired,before);
            // Do not advance an UNSEEN field to the merged disk value. Only
            // this edited projection became visible/committed in this editor;
            // otherwise the next stale click could overwrite an external edit.
            durableBaseline=desired;
            initialDraft=editorAfter;
        }
        catch(Exception ex)
        {
            ordinaryFailed=true;ShowApplyError(ex);
            IsSaving=false;IsEnabled=true;RefreshDirty();return false;
        }
        IsSaving=false;IsEnabled=true;RefreshDirty();
        return NotifyApplied(before,desired);
    }
    bool NotifyApplied(Preferences before,Preferences desired)
    {
        applyingCommitted=true;
        try{runtimePending=null;runtimeConflict=false;Error.Text="";Applied?.Invoke(before,desired);return true;}
        catch(Exception ex)
        {
            runtimePending=(before,desired);Trace.TraceWarning(ex.Message);Error.Text=Ui.Pick("Настройки сохранены. Повторите применение без повторной записи.","Settings saved. Retry application without writing again.");Error.ToolTip=ex.Message;RefreshDirty();return false;
        }
        finally{applyingCommitted=false;}
    }
    void ShowApplyError(Exception ex)
    {
        Error.Text=ex is Preferences.SettingsConflictException?
            Ui.Pick("Настройка изменилась в другом месте. Отмените черновик, чтобы перечитать.","Settings changed elsewhere. Discard the draft to reload."):
            Ui.Pick("Не сохранено. Повторите или отмените изменения.","Not saved. Retry or discard changes.");
        Error.ToolTip=ex.Message;
    }
    async Task<bool> ApplyLiveExplicitAsync()
    {
        if(IsSaving||shutdownEditingBlocked)return false;
        if(runtimePending is {} saved)
        {
            // No write on runtime retry. Check the last durable edited fields
            // again, particularly revoked history capture or global hotkeys.
            IsSaving=true;IsEnabled=false;RefreshDirty();
            try{Preferences.VerifyCommittedOptionsStillCurrent(await checkedRead(),saved.Before,saved.Desired);}
            catch(Exception ex)
            {
                runtimeConflict=ex is Preferences.SettingsConflictException;Error.Text=runtimeConflict?
                    Ui.Pick("Сохранённые настройки изменились. Перечитайте перед применением.","Saved settings changed. Reload before applying."):
                    Ui.Pick("Не удалось проверить сохранённые настройки. Повторите.","Could not verify saved settings. Retry.");
                Error.ToolTip=ex.Message;IsSaving=false;IsEnabled=true;RefreshDirty();return false;
            }
            IsSaving=false;IsEnabled=true;bool ok=NotifyApplied(saved.Before,saved.Desired);RefreshDirty();return ok;
        }
        if(HasOrdinaryChanges)return await FlushAutosaveAsync();
        if(initialDraft==null||!HasExplicitChanges)return false;
        var editorBefore=initialDraft;var editorAfter=CapturePreferences();
        if(editorBefore!=editorAfter)
        {
            if(editorAfter.GameShortcut!=editorBefore.GameShortcut&&!Windowing.ShortcutKeys.TryParse(editorAfter.GameShortcut,out _))
            {Error.Text=Ui.Pick("Введите Alt или Ctrl с клавишей.","Use Alt or Ctrl with a key.");SelectCategory(Category.Game);Shortcut.Focus();RefreshDirty();return false;}
            var before=durableBaseline;var desired=Preferences.MergeOptions(before,editorBefore,editorAfter);
            Error.Text="";explicitFailed=false;IsSaving=true;IsEnabled=false;RefreshDirty();
            try{Saving?.Invoke();await checkedPersist(desired,before);durableBaseline=desired;initialDraft=editorAfter;}
            catch(Exception ex){explicitFailed=true;ShowApplyError(ex);IsSaving=false;IsEnabled=true;RefreshDirty();return false;}
            IsSaving=false;IsEnabled=true;RefreshDirty();
            // The independently staged Run-key edit, if any, remains visible
            // for its own Apply. Never promise atomic JSON+registry writes.
            return NotifyApplied(before,desired);
        }
        if(startupBaseline is bool expected&&Startup.IsChecked is bool desiredStartup&&expected!=desiredStartup)
        {
            Error.Text="";explicitFailed=false;IsSaving=true;IsEnabled=false;RefreshDirty();
            try{startupBaseline=await startupPersist(expected,desiredStartup);}
            catch(Exception ex){explicitFailed=true;ShowApplyError(ex);IsSaving=false;IsEnabled=true;RefreshDirty();return false;}
            IsSaving=false;IsEnabled=true;RefreshDirty();return true;
        }
        return false;
    }
    internal void BeginReload(){IsSaving=true;IsEnabled=false;RefreshDirty();}
    internal void EndReload(){IsSaving=false;IsEnabled=true;RefreshDirty();}
    internal void ShowReloadWarning(Exception error){Error.Text=Ui.Pick("Не удалось перечитать файл настроек. Сохранённые данные не изменены.","Could not reload settings. Saved data was not changed.");Error.ToolTip=error.Message;DraftChanged?.Invoke();}
    void DiscardLiveDraft()
    {
        if(IsSaving||shutdownEditingBlocked)return;
        discarding=true;autoTimer?.Stop();
        if(runtimePending!=null&&!runtimeConflict&&!HasChanges&&!HasDestinationDraft){Cancelled?.Invoke();return;}
        var state=CaptureReopenState(false);
        if(ReloadRequested!=null)ReloadRequested(state);else Cancelled?.Invoke();
    }
}
