using System.Windows.Automation;
using System.Windows.Controls;
using ParallelStyle=WinNotch.Widgets.Parallel;

namespace WinNotch.Voice;

public partial class VoiceNote
{
    StackPanel? closePrompt;
    TextBlock? closePromptText;
    Button? stayRecording,discardRecording;
    Guid? closeConfirmationId;
    Action? resumeAfterClose,abandonAfterClose;
    bool closeCancelling;

    internal bool CloseConfirmationOpen=>closeConfirmationId.HasValue;
    internal bool BlocksImplicitClose=>parallel&&!closed&&(closeCancelling||OwnUnfinishedRecording(out _));
    internal Button? StayRecordingButton=>stayRecording;
    internal Button? DiscardRecordingButton=>discardRecording;

    // Presentation may be one UI dispatcher tick behind the session.
    // Ownership is the actual reservation token, not localized status,
    // a synthetic Recording visual, or another view's in-flight session.
    bool OwnUnfinishedRecording(out Guid id)
    {
        var current=session.Current;
        if(!closed&&!finishing&&recordingToken is Guid token&&current.Id==token&&
            current.State is DictationSession.Phase.Preparing or DictationSession.Phase.Recording)
        {id=token;return true;}
        id=Guid.Empty;return false;
    }

    void BuildCloseConfirmation(StackPanel body)
    {
        closePrompt=new StackPanel{Margin=new(0,8,0,0),Visibility=Visibility.Collapsed};
        closePromptText=VoiceLabel("",11.5,ParallelStyle.Ink,true);
        AutomationProperties.SetLiveSetting(closePromptText,AutomationLiveSetting.Polite);
        closePrompt.Children.Add(closePromptText);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,6,0,0)};
        stayRecording=new Button();VoiceAction(stayRecording,Ui.Pick("Остаться","Stay"));
        stayRecording.MinWidth=50;stayRecording.Margin=new(0,0,6,0);
        AutomationProperties.SetName(stayRecording,Ui.Pick("Остаться в диктовке","Keep dictation open"));
        discardRecording=new Button();VoiceAction(discardRecording,Ui.Pick("Прервать запись","Discard recording"),danger:true);
        actions.Children.Add(stayRecording);actions.Children.Add(discardRecording);closePrompt.Children.Add(actions);
        body.Children.Add(closePrompt);
        stayRecording.Click+=(_,_)=>CancelCloseConfirmation();
        discardRecording.Click+=async (_,_)=>await ConfirmCloseCancellationAsync();
    }

    // Shell executes a safe action immediately when true. Otherwise the first
    // requested navigation is stored and resumed only after explicit discard
    // and authoritative native cleanup. Abandon disposes a view constructed
    // for a route that will not be opened; it must never be invoked on resume.
    internal bool TryLeaveForNavigation(Action resumeNavigation,Action? abandonNavigation=null)
    {
        if(!parallel||closed)return true;
        if(closeCancelling){SafeAbandon(abandonNavigation);return false;}
        if(!OwnUnfinishedRecording(out var id))
        {
            if(CloseConfirmationOpen)CancelCloseConfirmation();
            return true;
        }
        if(closeConfirmationId.HasValue)
        {
            // Do not let a second tab click replace the action already shown.
            SafeAbandon(abandonNavigation);return false;
        }
        closeConfirmationId=id;resumeAfterClose=resumeNavigation;abandonAfterClose=abandonNavigation;
        ApplyParallelPresentation();SectionHeightChanged?.Invoke();
        stayRecording?.Focus();
        return false;
    }

    internal void CancelCloseConfirmation()
    {
        if(!CloseConfirmationOpen)return;
        AbandonCloseConfirmation();
        ApplyParallelPresentation();SectionHeightChanged?.Invoke();
        if(Record.IsEnabled&&Record.Visibility==Visibility.Visible)Record.Focus();
        else Focus();
    }

    static void SafeAbandon(Action? abandon)
    {
        if(abandon==null)return;
        try{abandon();}catch(Exception ex){Trace.TraceWarning(ex.Message);}
    }

    void AbandonCloseConfirmation()
    {
        var abandon=abandonAfterClose;
        closeConfirmationId=null;resumeAfterClose=null;abandonAfterClose=null;
        SafeAbandon(abandon);
    }

    void RefreshCloseConfirmation()
    {
        if(closePrompt==null||closePromptText==null||discardRecording==null)return;
        bool shown=closeConfirmationId is Guid requested&&OwnUnfinishedRecording(out Guid actual)&&requested==actual&&!closeCancelling;
        if(!shown&&closeConfirmationId.HasValue){AbandonCloseConfirmation();SectionHeightChanged?.Invoke();}
        closePrompt.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        if(!shown)return;
        bool preparing=session.Current.State==DictationSession.Phase.Preparing;
        closePromptText.Text=preparing?Ui.Pick("Отменить подготовку диктовки и выйти?","Cancel preparation and leave dictation?"):
            Ui.Pick("Прервать диктовку? Текущий текст не будет сохранён.","Discard this recording? The current transcript will not be saved.");
        discardRecording.Content=preparing?Ui.Pick("Отменить подготовку","Cancel preparation"):Ui.Pick("Прервать запись","Discard recording");
        AutomationProperties.SetName(discardRecording,preparing?Ui.Pick("Подтвердить отмену подготовки диктовки","Confirm cancel dictation preparation"):
            Ui.Pick("Подтвердить отмену записи и выйти","Confirm discard recording and leave"));
    }

    internal async Task ConfirmCloseCancellationAsync()
    {
        if(closeCancelling)return;
        if(closeConfirmationId is not Guid requested||!OwnUnfinishedRecording(out Guid actual)||actual!=requested)
        {CancelCloseConfirmation();return;}
        var resume=resumeAfterClose;var abandon=abandonAfterClose;
        closeConfirmationId=null;resumeAfterClose=null;abandonAfterClose=null;
        closeCancelling=true;
        Status.Text=Ui.Pick("Останавливаем запись и освобождаем ресурсы…","Stopping capture and releasing resources…");
        PresentStage(DictationVisualStage.Cancelling);
        bool cleanupFailed=false;
        try
        {
            // Use the existing cancellation/cleanup path. In particular,
            // lifetime cancellation precedes waiting for preparation, so a
            // late destination/model continuation cannot start a new mic.
            await CancelRecordingAsync();
        }
        catch(Exception ex)
        {
            cleanupFailed=true;
            if(!closed)Status.Text=Ui.Pick("Не удалось завершить отмену диктовки. ","Could not finish cancelling dictation. ")+ex.Message;
        }
        finally {closeCancelling=false;}
        if(closed){SafeAbandon(abandon);return;}
        var current=session.Current;
        if(cleanupFailed||(current.Id==requested&&current.State is DictationSession.Phase.Preparing or DictationSession.Phase.Recording or DictationSession.Phase.Cancelling))
        {
            // Never resume the requested navigation on an unconfirmed abort.
            // Retain the current preview instead of silently disposing the view.
            SafeAbandon(abandon);
            PresentStage(current.State==DictationSession.Phase.Recording?DictationVisualStage.Recording:
                current.State==DictationSession.Phase.Preparing?DictationVisualStage.Preparing:DictationVisualStage.Error);
            if(!cleanupFailed)Status.Text=Ui.Pick("Ожидаем завершения отмены диктовки.","Waiting for dictation cancellation.");
            RefreshSession();
            return;
        }
        if(current.Id==requested&&current.State is DictationSession.Phase.Saving or DictationSession.Phase.Retrying)
        {
            // A final result already entered the shared FIFO. It is not the
            // provisional recording that the user agreed to discard.
            SafeAbandon(abandon);
            Status.Text=Ui.Pick("Завершение и сохранение…","Finishing and saving…");
            PresentStage(DictationVisualStage.Finishing);return;
        }
        // Confirmed discard permits clearing the provisional preview, but
        // never discard a final failed-save draft that arose independently.
        if(current.State==DictationSession.Phase.Failed)
        {
            SafeAbandon(abandon);Busy(false);RefreshSession();return;
        }
        Result.Clear();
        Status.Text=Ui.Pick("Теперь можно закрыть эту страницу.","You can leave this page now.");
        PresentStage(DictationVisualStage.Cancelled);
        // Keep the terminal honest state if the requested route is no longer
        // available; the shell can subsequently close this now-safe view.
        resume?.Invoke();
    }
}
