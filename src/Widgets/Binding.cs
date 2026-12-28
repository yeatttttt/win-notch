using System.Windows.Controls;
using System.Windows.Input;
using WinNotch.Media;

namespace WinNotch.Widgets;

public partial class Player
{
    Track track = new();
    readonly DispatcherTimer progress = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool scrubbing;
    LatestWriter<double>? seekWriter;

    internal void Bind(MediaService media)
    {
        Previous.Click += async (_,_) => await media.Send(Command.Previous, track.SessionId);
        Toggle.Click += async (_,_) => await media.Send(Command.Toggle, track.SessionId);
        Next.Click += async (_,_) => await media.Send(Command.Next, track.SessionId);
        progress.Tick += (_,_) => ShowTime();
        seekWriter = Drag(Seek, v => Elapsed.Text = Format(v * track.Length),
            async v => await media.Send(Command.Seek, track.SessionId, v), b => scrubbing = b,100);
        media.CommandFailed += () => SourceName.Text = Ui.Pick("Плеер отклонил команду", "Player rejected the command");
    }

    // Update immediately, pace writes, preserve the last drag value.
    internal static LatestWriter<double> Drag(Slider slider, Action<double> preview, Func<double,Task> apply, Action<bool> captured,int interval=40)
    {
        var writer=new LatestWriter<double>(apply,interval);
        writer.Settled+=()=>{if(!slider.IsMouseCaptured)captured(false);};
        double last=double.NaN;
        void Set(double value)
        {
            slider.Value=Math.Clamp(value,slider.Minimum,slider.Maximum);
            preview(slider.Value);
            if(last==slider.Value)return;
            last=slider.Value;
            writer.Submit(slider.Value);
        }
        void Update(MouseEventArgs e)
        {
            if(slider.ActualWidth<=0)return;
            Set(slider.Minimum+Math.Clamp(e.GetPosition(slider).X/slider.ActualWidth,0,1)*(slider.Maximum-slider.Minimum));
        }
        slider.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            e.Handled=true;
            if(!slider.IsEnabled||!slider.CaptureMouse())return;
            last=double.NaN;
            captured(true);
            Update(e);
        };
        slider.PreviewMouseMove+=(_,e)=>{if(slider.IsMouseCaptured)Update(e);};
        slider.LostMouseCapture+=(_,_)=>{if(!writer.Busy)captured(false);};
        slider.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if(!slider.IsMouseCaptured)return;
            Update(e);
            slider.ReleaseMouseCapture();
            e.Handled=true;
        };
        slider.PreviewKeyDown+=(_,e)=>
        {
            if(!slider.IsEnabled)return;
            double change=slider.SmallChange;
            double? next=e.Key switch { Key.Left or Key.Down=>slider.Value-change, Key.Right or Key.Up=>slider.Value+change,
                Key.Home=>slider.Minimum,Key.End=>slider.Maximum,Key.PageUp=>slider.Value+slider.LargeChange,
                Key.PageDown=>slider.Value-slider.LargeChange,_=>null };
            if(next==null)return;
            captured(true);last=double.NaN;Set(next.Value);
            if(!writer.Busy)captured(false);
            e.Handled=true;
        };
        slider.Unloaded+=(_,_)=>{if(slider.IsMouseCaptured)slider.ReleaseMouseCapture();};
        return writer;
    }

    internal void RefreshLanguage()
    {
        Display(track);
    }

    internal void Display(Track value)
    {
        if (track.SessionId != value.SessionId)
        {
            seekWriter?.CancelPending();
            if(Seek.IsMouseCaptured)Seek.ReleaseMouseCapture();
            scrubbing=false;
        }
        bool changed = track.SessionId != value.SessionId || track.Title != value.Title;
        track = value;
        if (changed && IsVisible) Capsule.Transition(NowPlaying, 16);
        Title.Text = value.Title.Length > 0 ? value.Title : value.SessionId == 0 ? Ui.Pick("Нет воспроизведения", "Nothing playing") : Ui.Pick("Без названия", "Untitled");
        Artist.Text = value.SessionId == 0 ? Ui.Pick("Включите музыку или видео", "Play music or a video") : value.Artist;
        SourceName.Text = value.Source;
        SourceName.Visibility = value.SessionId == 0 ? Visibility.Collapsed : Visibility.Visible;
        Record.Visibility = value.Art == null ? Visibility.Visible : Visibility.Collapsed;
        Cover.ImageSource = value.Art;
        Previous.IsEnabled = value.Previous;
        Next.IsEnabled = value.Next;
        Toggle.IsEnabled = value.Toggle;
        Toggle.Content = value.Playing ? "\uE769" : "\uE768";
        Toggle.ToolTip = value.Playing ? Ui.Pick("Пауза", "Pause") : Ui.Pick("Воспроизвести", "Play");
        Seek.IsEnabled = value.Seek;
        Duration.Text = value.Length > 0 ? Format(value.Length) : "–:––";
        ShowTime();
    }

    internal void RunProgress(bool visible)
    {
        progress.IsEnabled = visible && track.Playing && track.Length > 0;
        if (visible) ShowTime();
    }

    void ShowTime()
    {
        if (scrubbing) return;
        var current = track.Current;
        Seek.Value = track.Length > 0 ? current / track.Length : 0;
        Elapsed.Text = track.Length > 0 ? Format(current) : "–:––";
    }

    static string Format(double value) => value >= 3600
        ? $"{(int)(value/3600)}:{(int)(value/60)%60:00}:{(int)value%60:00}"
        : $"{(int)(value/60)}:{(int)value%60:00}";
}
