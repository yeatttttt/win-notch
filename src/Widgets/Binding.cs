using System.Windows.Controls;
using System.Windows.Input;
using WinNotch.Media;

namespace WinNotch.Widgets;

public partial class Player
{
    Track track = new();
    internal bool NoSession => track.SessionId == 0;
    readonly DispatcherTimer progress = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Slider? scrubInput;
    LatestWriter<(int SessionId,long ContentRevision,double Value)>? seekWriter;

    internal void Bind(MediaService media)
    {
        Previous.Click += async (_,_) => await media.Send(Command.Previous, track.SessionId);
        Toggle.Click += async (_,_) => await media.Send(Command.Toggle, track.SessionId);
        Next.Click += async (_,_) => await media.Send(Command.Next, track.SessionId);
        progress.Tick += (_,_) => ShowTime();
        seekWriter = new(async request =>
        {
            if (track.MatchesPresentation(request.SessionId,request.ContentRevision))
                await media.Send(Command.Seek, request.SessionId, request.Value,request.ContentRevision);
        }, 100);
        seekWriter.Settled += EndSeek;
        AttachSeek(Seek);
        media.CommandFailed += () => { SourceName.Text = Ui.Pick("Плеер отклонил команду", "Player rejected the command"); SectionMetadataChanged?.Invoke(); };
    }

    // Home and the detailed player share the same session-specific seek queue.
    internal void AttachSeek(Slider slider)
    {
        var gesture = TrackDrag.Attach(slider);
        gesture.Started += () => scrubInput = slider;
        gesture.Input += SubmitSeek;
        gesture.Finished += EndSeek;
        slider.PreviewKeyDown += (_, e) =>
        {
            if (!KeyboardValue(slider, e, out double value)) return;
            scrubInput = slider;
            SubmitSeek(value);
            EndSeek();
        };
    }

    void SubmitSeek(double value)
    {
        if (track.SessionId == 0 || !track.Seek) return;
        Seek.SetCurrentValue(Slider.ValueProperty, value);
        Elapsed.Text = Format(value * track.Length);
        seekWriter?.Submit((track.SessionId,track.ContentRevision,value));
    }

    void EndSeek()
    {
        if (scrubInput != null && !TrackDrag.Attach(scrubInput).Active && seekWriter?.Busy != true)
            scrubInput = null;
    }

    static bool KeyboardValue(Slider slider, KeyEventArgs e, out double value)
    {
        value = slider.Value;
        if (!slider.IsEnabled) return false;
        double? next = e.Key switch
        {
            Key.Left or Key.Down => value - slider.SmallChange,
            Key.Right or Key.Up => value + slider.SmallChange,
            Key.Home => slider.Minimum, Key.End => slider.Maximum,
            Key.PageUp => value + slider.LargeChange, Key.PageDown => value - slider.LargeChange,
            _ => null
        };
        if (next == null) return false;
        value = Math.Clamp(next.Value, slider.Minimum, slider.Maximum);
        slider.SetCurrentValue(Slider.ValueProperty, value);
        e.Handled = true;
        return true;
    }

    // Update immediately, pace writes, preserve the last drag value.
    internal static LatestWriter<double> Drag(Slider slider, Action<double> preview, Func<double,Task> apply, Action<bool> captured,int interval=40)=>
        DragBound(slider,preview,value=>value,apply,captured,interval);

    // Bind identity at submission, before LatestWriter delays/coalesces the
    // payload. Existing unrelated controls still use the scalar Drag wrapper.
    internal static LatestWriter<T> DragBound<T>(Slider slider,Action<double> preview,Func<double,T> bind,Func<T,Task> apply,Action<bool> captured,int interval=40)
    {
        var writer=new LatestWriter<T>(apply,interval);
        var gesture=TrackDrag.Attach(slider);
        writer.Settled+=()=>{if(!gesture.Active)captured(false);};
        double last=double.NaN;
        void Submit(double value)
        {
            preview(value);
            if(last==value)return;
            last=value;writer.Submit(bind(value));
        }
        gesture.Started+=()=>{last=double.NaN;captured(true);};
        gesture.Input+=Submit;
        gesture.Finished+=()=>{if(!writer.Busy)captured(false);};
        slider.PreviewKeyDown+=(_,e)=>
        {
            if (!KeyboardValue(slider, e, out double value)) return;
            captured(true);last=double.NaN;Submit(value);
            if(!writer.Busy)captured(false);
        };
        return writer;
    }

    internal void RefreshLanguage()
    {
        Display(track);
    }

    internal void Display(Track value)
    {
        if (track.SessionId != value.SessionId||track.ContentRevision!=value.ContentRevision)
        {
            seekWriter?.CancelPending();
            if (scrubInput?.IsMouseCaptured == true) scrubInput.ReleaseMouseCapture();
            scrubInput = null;
        }
        bool changed = track.SessionId != value.SessionId || track.ContentRevision!=value.ContentRevision || track.Title != value.Title;
        bool sourceChanged=track.SessionId!=value.SessionId||!string.Equals(SourceName.Text,value.Source,StringComparison.Ordinal);
        track = value;
        if (changed && IsVisible && !sectionFirst) Capsule.Transition(NowPlaying, 16);
        Title.Text = value.Title.Length > 0 ? value.Title : value.SessionId == 0 ? Ui.Pick("Нет воспроизведения", "Nothing playing") : Ui.Pick("Без названия", "Untitled");
        Artist.Text = value.SessionId == 0 ? Ui.Pick("Включите музыку или видео", "Play music or a video") : value.Artist;
        SourceName.Text = value.Source;
        Title.ToolTip=Title.Text;Artist.ToolTip=Artist.Text;SourceName.ToolTip=SourceName.Text;
        SourceName.Visibility = value.SessionId == 0 ? Visibility.Collapsed : Visibility.Visible;
        Record.Visibility = value.Art == null ? Visibility.Visible : Visibility.Collapsed;
        Cover.ImageSource = value.Art;
        Previous.IsEnabled = value.SessionId!=0&&value.Previous;
        Next.IsEnabled = value.SessionId!=0&&value.Next;
        Toggle.IsEnabled = value.SessionId!=0&&value.Toggle;
        if(!sectionFirst)Toggle.Content = value.Playing ? "\uE769" : "\uE768";
        System.Windows.Automation.AutomationProperties.SetName(Previous,Ui.Pick("Предыдущий трек","Previous track"));
        System.Windows.Automation.AutomationProperties.SetName(Next,Ui.Pick("Следующий трек","Next track"));
        System.Windows.Automation.AutomationProperties.SetName(Seek,Ui.Pick("Перемотка","Seek playback"));
        Toggle.ToolTip = value.Playing ? Ui.Pick("Пауза", "Pause") : Ui.Pick("Воспроизвести", "Play");
        System.Windows.Automation.AutomationProperties.SetName(Toggle,Toggle.ToolTip.ToString());
        Seek.IsEnabled = value.SessionId!=0&&value.Seek;
        Duration.Text = value.Length > 0 ? Format(value.Length) : "–:––";
        ShowTime();
        if(sectionFirst)RefreshDetailLayout();
        if(sourceChanged)SectionMetadataChanged?.Invoke();
    }

    internal void RunProgress(bool visible)
    {
        progress.IsEnabled = visible && track.Playing && track.Length > 0;
        if (visible) ShowTime();
    }

    void ShowTime()
    {
        if (scrubInput != null) return;
        var current = track.Current;
        Seek.Value = track.Length > 0 ? current / track.Length : 0;
        Elapsed.Text = track.Length > 0 ? Format(current) : "–:––";
    }

    static string Format(double value) => value >= 3600
        ? $"{(int)(value/3600)}:{(int)(value/60)%60:00}:{(int)value%60:00}"
        : $"{(int)(value/60)}:{(int)value%60:00}";
}
