using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace WinNotch.Widgets;

public partial class ToolsPanel
{
    readonly List<PinnedUtility> shortcutOrder=ToolOrder.ToList();
    FrameworkElement? pinnedView;
    Func<FrameworkElement?>? pinnedRecordingFactory;
    bool toolsDisposed,fittedTimerPin=true;
    double fittedToolsWidth=580;
    internal Func<PinnedUtility,FrameworkElement?>? PinnedViewFactory {get;set;} // isolated fixture injection
    internal event Action? PinnedViewChanged;
    internal FrameworkElement? ActivePinnedView=>pinnedView;
    internal bool PinnedBlocksImplicitClose=>pinnedView is Voice.VoiceNote{BlocksImplicitClose:true};
    internal double PreferredParallelWidth=>pinnedUtility switch
    {
        PinnedUtility.Timer=>620,
        PinnedUtility.Notes or PinnedUtility.Qr or PinnedUtility.Ocr=>760,
        PinnedUtility.Recording=>860,
        _=>700
    };
    internal Func<FrameworkElement?>? PinnedRecordingFactory
    {
        get=>pinnedRecordingFactory;
        set
        {
            if(pinnedRecordingFactory==value)return;
            pinnedRecordingFactory=value;
            RefreshPinnedRecording();
        }
    }

    internal static bool IsPinnable(PinnedUtility pin)=>Enum.IsDefined(pin)&&pin!=PinnedUtility.Screenshot;

    internal bool TryLeavePinnedForNavigation(Action resume,Action? abandon=null)
        =>pinnedView is not Voice.VoiceNote voice||voice.TryLeaveForNavigation(resume,abandon);

    void RebuildShortcutGrid()
    {
        if(parallelShortcuts==null)return;
        if(parallelShortcuts.Children.OfType<Button>().Select(b=>b.Tag).SequenceEqual(shortcutOrder.Cast<object>()))return;
        parallelShortcuts.Children.Clear();
        foreach(var route in shortcutOrder)parallelShortcuts.Children.Add(routeButtons[route]);
    }

    FrameworkElement? MakePinnedView()
    {
        if(PinnedViewFactory!=null)return PinnedViewFactory(pinnedUtility);
        switch(pinnedUtility)
        {
            case PinnedUtility.Notes: return new NoteBook(parallel:true);
            case PinnedUtility.Dictation:
                var voice=new Voice.VoiceNote(true);
                voice.OpenNotesRequested+=Toolbox.ShowNotes;return voice;
            case PinnedUtility.Recording: return pinnedRecordingFactory?.Invoke();
            case PinnedUtility.Qr: return new ParallelQrPage(ParallelQrOperations.Native(null));
            case PinnedUtility.Ocr: return new ParallelImageReader(ParallelOcrOperations.Native());
            case PinnedUtility.Color:
                // Pinning is not explicit consent to sample the desktop.
                var picker=new PickerPreview(true,autoBegin:false);
                picker.Finished+=value=>Picked?.Invoke(value);return picker;
            case PinnedUtility.CleanLink: return new ParallelCleanLinkPage();
            default:return null;
        }
    }

    void MountPinnedHeightEvents(FrameworkElement view,bool attach)
    {
        if(view is Voice.VoiceNote voice)
        {if(attach)voice.SectionHeightChanged+=PinnedContentHeight;else voice.SectionHeightChanged-=PinnedContentHeight;}
        else if(view is NoteBook notes)
        {if(attach)notes.SectionHeightChanged+=PinnedContentHeight;else notes.SectionHeightChanged-=PinnedContentHeight;}
        else if(view is RecordingSetup recording)
        {if(attach)recording.SectionHeightChanged+=PinnedContentHeight;else recording.SectionHeightChanged-=PinnedContentHeight;}
    }

    void PinnedContentHeight()
    {
        if(toolsDisposed)return;
        NotifyToolsHeight();
        PinnedViewChanged?.Invoke();
    }

    // Only the visible Tools workspace (or a real measurement for its selected
    // route) owns a mounted tool. Do not retain a hidden Notes editor competing
    // with dictation's shared FIFO, or an active color picker behind another tab.
    internal void EnsurePinnedView(bool notify=true)
    {
        if(toolsDisposed||!parallelPresentation||otherPinned==null||pinnedUtility==PinnedUtility.Timer||pinnedView!=null)return;
        otherPinned.Children.Clear();
        try
        {
            var view=MakePinnedView();
            if(view==null)
            {
                var error=Parallel.Text(Ui.Pick("Утилита пока недоступна.","This utility is unavailable."),11.5,Parallel.Danger);
                error.TextWrapping=TextWrapping.Wrap;error.TextTrimming=TextTrimming.None;otherPinned.Children.Add(error);return;
            }
            pinnedView=view;view.HorizontalAlignment=HorizontalAlignment.Stretch;view.VerticalAlignment=VerticalAlignment.Top;
            MountPinnedHeightEvents(view,true);
            otherPinned.Children.Add(view);PreparePinnedWidth();
            PinnedViewChanged?.Invoke();
            if(notify)NotifyToolsHeight();
        }
        catch(Exception ex)
        {
            Trace.TraceWarning(ex.Message);
            ReleasePinnedView(true);
            var error=Parallel.Text(Ui.Pick("Не удалось открыть утилиту.","Could not open this utility."),11.5,Parallel.Danger);
            error.TextWrapping=TextWrapping.Wrap;error.TextTrimming=TextTrimming.None;otherPinned.Children.Add(error);
        }
    }

    void PreparePinnedWidth()
    {
        if(pinnedView==null)return;
        double width=splitTools==true?Math.Max(1,fittedToolsWidth*.68-13):Math.Max(1,fittedToolsWidth);
        if(pinnedView is NoteBook notes)notes.ConfigureParallelWidth(width);
        else if(pinnedView is RecordingSetup recording)recording.ConfigureParallelWidth(width);
    }

    void ReleasePinnedView(bool force=false)
    {
        if(pinnedView is Voice.VoiceNote{BlocksImplicitClose:true}&&!force)return;
        var view=pinnedView;pinnedView=null;
        if(view!=null)MountPinnedHeightEvents(view,false);
        otherPinned?.Children.Clear();
        if(view is IDisposable disposable)disposable.Dispose();
        if(view!=null)PinnedViewChanged?.Invoke();
    }

    internal void SuspendPinnedView()
    {
        if(PinnedBlocksImplicitClose)return;
        ReleasePinnedView();
    }

    internal void RefreshPinnedRecording()
    {
        if(!parallelPresentation||pinnedUtility!=PinnedUtility.Recording||toolsDisposed)return;
        ReleasePinnedView();
        if(IsLoaded&&IsVisible)EnsurePinnedView();
    }

    internal sealed class TimerDetail : StackPanel,IDisposable
    {
        Action? returnClock;
        internal TimerDetail(FrameworkElement clock,Action returnClock)
        {
            this.returnClock=returnClock;clock.Visibility=Visibility.Visible;Children.Add(clock);
        }
        public void Dispose()
        {
            var restore=returnClock;returnClock=null;
            Children.Clear();restore?.Invoke();
        }
    }

    void OpenTimerDetail()
    {
        if(pinnedUtility==PinnedUtility.Timer||parallelTimer==null||Opened==null||toolsDisposed)return;
        if(parallelTimer.Parent is TimerDetail)return;
        if(parallelTimer.Parent is Panel old)old.Children.Remove(parallelTimer);
        var detail=new TimerDetail(parallelTimer,()=>{
            if(toolsDisposed||parallelTimer==null||pinnedContent==null)return;
            if(parallelTimer.Parent is Panel parent)parent.Children.Remove(parallelTimer);
            pinnedContent.Children.Insert(0,parallelTimer);
            RefreshPinnedView();NotifyToolsHeight();
        });
        Opened?.Invoke(countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer),detail);
    }
}
