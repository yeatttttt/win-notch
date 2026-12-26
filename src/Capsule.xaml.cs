using System.Windows.Input;
using System.Windows.Controls.Primitives;
using WinNotch.Animation;
using WinNotch.Windowing;

namespace WinNotch;

public partial class Capsule : Window
{
    readonly Spring width = new(104), height = new(30), radius = new(15), reveal = new(0), compact = new(0);
    readonly Stopwatch time = new();
    readonly DispatcherTimer toast = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer dwell = new() { Interval = TimeSpan.FromMilliseconds(240) };
    readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool hovering, animating;
    bool preview;
    Widgets.ToolsPanel? tools;
    internal bool HoverToOpen { get; set; }
    internal bool ShowingTools { get; private set; }
    internal event Action? SettingsRequested;
    internal bool Playing { get; set; }
    internal bool SystemNotice => toast.IsEnabled && MiniIcon.Text != "\uE8D6";
    internal bool Expanded { get; private set; }
    internal event Action? ModeChanged;
    internal Widgets.Player Player { get; } = new();

    public Capsule()
    {
        InitializeComponent();
        Player.Collapse += Toggle;
        Player.Tools += () => SelectTools(true);
        Panel.Children.Add(Player);
        SourceInitialized += (_,_) => Host.Configure(this);
        toast.Tick += (_,_) => { toast.Stop(); UpdateShape(); };
        dwell.Tick += (_,_) =>
        {
            dwell.Stop();
            if (!HoverToOpen || !hovering || Expanded) return;
            preview = Expanded = true;
            UpdateShape();
        };
        leave.Tick += (_,_) =>
        {
            leave.Stop();
            if (!hovering && preview) Toggle();
        };
        IsVisibleChanged += (_,_) =>
        {
            if (IsVisible) { UpdateShape(); return; }
            dwell.Stop();
            leave.Stop();
            toast.Stop();
            hovering = false;
            if (preview) preview = Expanded = false;
            EndFrames();
        };
        Closed += (_,_) => tools?.Dispose();
    }

    private void Enter(object sender, MouseEventArgs e)
    {
        hovering = true;
        leave.Stop();
        if (HoverToOpen && !Expanded) dwell.Start();
        UpdateShape();
    }

    private void Leave(object sender, MouseEventArgs e)
    {
        hovering = false;
        dwell.Stop();
        if (preview) leave.Start();
        UpdateShape();
    }

    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null && node != Body; node = VisualTreeHelper.GetParent(node))
            if (node is ButtonBase or RangeBase) return;
        if (preview) { preview = false; leave.Stop(); }
        else Toggle();
    }

    internal void Toggle()
    {
        toast.Stop();
        dwell.Stop();
        leave.Stop();
        preview = false;
        Expanded = !Expanded;
        UpdateShape();
    }

    internal void SelectTools(bool active)
    {
        if (active && tools == null)
        {
            tools = new();
            tools.Media += () => SelectTools(false);
            tools.Settings += () => SettingsRequested?.Invoke();
            tools.Snipping += Toggle;
            tools.Finished += () => Notify("Таймер завершён", "\uE823");
            Panel.Children.Add(tools);
        }
        ShowingTools = active;
        if (tools != null) tools.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        Player.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        UpdateShape();
    }

    internal void Notify(string caption, string icon)
    {
        if (Expanded || !IsVisible) return;
        toast.Stop();
        Caption.Text = caption;
        MiniIcon.Text = icon;
        MiniCover.ImageSource = null;
        toast.Start();
        UpdateShape();
    }

    internal void UpdateShape()
    {
        bool details = Playing || toast.IsEnabled;
        var extra = hovering && !Expanded;
        width.Target = Expanded ? 392 : (toast.IsEnabled ? 268 : details ? 246 : 104) + (extra ? 12 : 0);
        height.Target = Expanded ? (ShowingTools ? 334 : 218) : (toast.IsEnabled ? 48 : details ? 42 : 30) + (extra ? 4 : 0);
        if (details) Mini.Visibility = Visibility.Visible;
        radius.Target = Expanded ? 32 : height.Target / 2;
        reveal.Target = Expanded ? 1 : 0;
        compact.Target = details ? 1 : 0;
        ModeChanged?.Invoke();
        if (animating || !IsVisible) return;
        if (width.Value == width.Target && height.Value == height.Target && reveal.Value == reveal.Target
            && radius.Value == radius.Target && compact.Value == compact.Target) return;
        animating = true;
        time.Restart();
        CompositionTarget.Rendering += Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        var dt = SystemParameters.ClientAreaAnimation ? time.Elapsed.TotalSeconds : 2;
        time.Restart();
        bool moving = width.Advance(dt) | height.Advance(dt) | radius.Advance(dt) |
                      reveal.Advance(dt) | compact.Advance(dt);
        Mask.Rect = new((422 - width.Value) / 2, 8, width.Value, height.Value);
        Mask.RadiusX = Mask.RadiusY = radius.Value;
        ((TranslateTransform)Mini.RenderTransform).Y = (Math.Min(height.Value, 52) - 42) / 2;
        var phase = reveal.Value;
        Mini.Opacity = Math.Clamp((compact.Value - .5) * 2, 0, 1) * Math.Max(0, 1 - phase * 3);
        Panel.Opacity = Math.Clamp((phase - .45) / .55, 0, 1);
        Panel.IsHitTestVisible = Expanded && phase > .72;
        ((TranslateTransform)Panel.RenderTransform).Y = (phase - 1) * 16;
        if (!moving)
        {
            if (compact.Target == 0) Mini.Visibility = Visibility.Collapsed;
            EndFrames();
        }
    }

    private void EndFrames()
    {
        animating = false;
        CompositionTarget.Rendering -= Frame;
    }
}
