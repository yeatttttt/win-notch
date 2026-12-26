using System.Windows.Controls;
using System.Windows.Input;
using WinNotch.Media;

namespace WinNotch.Widgets;

public partial class Player
{
    Track track = new();
    readonly DispatcherTimer progress = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool scrubbing;

    internal void Bind(MediaService media)
    {
        Previous.Click += async (_,_) => await media.Send(Command.Previous, track.SessionId);
        Toggle.Click += async (_,_) => await media.Send(Command.Toggle, track.SessionId);
        Next.Click += async (_,_) => await media.Send(Command.Next, track.SessionId);
        progress.Tick += (_,_) => ShowTime();
        Drag(Seek, v => Elapsed.Text = Format(v * track.Length),
            async v => await media.Send(Command.Seek, track.SessionId, v), b => scrubbing = b);
        media.CommandFailed += () => SourceName.Text = "Плеер отклонил команду";
    }

    // Own the full rail so dragging can start at any point, without keyboard focus.
    internal static void Drag(Slider slider, Action<double> preview, Action<double> commit, Action<bool> captured)
    {
        void Update(MouseEventArgs e)
        {
            slider.Value = Math.Clamp(e.GetPosition(slider).X / slider.ActualWidth, 0, 1);
            preview(slider.Value);
        }
        slider.PreviewMouseLeftButtonDown += (_,e) =>
        {
            e.Handled = true;
            if (!slider.CaptureMouse()) return;
            captured(true);
            Update(e);
        };
        slider.PreviewMouseMove += (_,e) => { if (slider.IsMouseCaptured) Update(e); };
        slider.LostMouseCapture += (_,_) => captured(false);
        slider.PreviewMouseLeftButtonUp += (_,e) =>
        {
            if (!slider.IsMouseCaptured) return;
            Update(e);
            slider.ReleaseMouseCapture();
            commit(slider.Value);
            e.Handled = true;
        };
    }

    internal void Display(Track value)
    {
        if (track.SessionId != value.SessionId && Seek.IsMouseCaptured) Seek.ReleaseMouseCapture();
        track = value;
        Title.Text = value.Title.Length > 0 ? value.Title : value.SessionId == 0 ? "Нет воспроизведения" : "Без названия";
        Artist.Text = value.SessionId == 0 ? "Откройте плеер или браузер" : value.Artist;
        SourceName.Text = value.Source.Length > 0 ? value.Source : "WinNotch";
        Cover.ImageSource = value.Art;
        Previous.IsEnabled = value.Previous;
        Next.IsEnabled = value.Next;
        Toggle.IsEnabled = value.Toggle;
        Toggle.Content = value.Playing ? "\uE769" : "\uE768";
        Toggle.ToolTip = value.Playing ? "Пауза" : "Воспроизвести";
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
