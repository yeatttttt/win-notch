using System.Linq;
using System.Windows.Controls;
using System.Windows.Shapes;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class Gauge : Grid
{
    readonly Ellipse arc;
    readonly double length;
    int? last = -1;
    internal Gauge(double size, string color, bool clock = false)
    {
        Width = Height = size;
        Background = Brushes.Transparent;
        double stroke = size > 19 ? 3 : 2;
        length = Math.PI * (size - stroke) / stroke;
        Children.Add(new Ellipse { Stroke = Oled.BrushFrom("#37373C"), StrokeThickness = stroke });
        arc = new Ellipse { Stroke = Oled.BrushFrom(color), StrokeThickness = stroke,
            RenderTransformOrigin = new Point(.5,.5), RenderTransform = new RotateTransform(-90) };
        Children.Add(arc);
        if (clock)
        {
            var hands = new Polyline { Stroke = Brushes.White, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round,
                Points = new PointCollection { new(size * .5, size * .29), new(size * .5, size * .5), new(size * .65, size * .60) } };
            Children.Add(hands);
        }
        Set(null);
    }
    internal void Set(double? value)
    {
        int? next = value is double d ? (int)Math.Round(d) : null;
        if (last == next) return;
        last = next;
        arc.Visibility = next == null ? Visibility.Hidden : Visibility.Visible;
        if (next != null) arc.StrokeDashArray = new DoubleCollection { length * Math.Clamp(next.Value, 0, 100) / 100, length + 1 };
    }
}

internal sealed class Readings : Grid
{
    readonly Gauge quota = new(20, "#BB9BFF", true), cpu = new(16, "#C6A0FF"), gpu = new(16, "#55DAFA"), ram = new(16, "#68E7AE");
    readonly TextBlock time = Label(), battery = Label(), weather = Label(), mouse = Label();
    readonly TextBlock batteryIcon = Symbol(), mouseIcon = Symbol();
    static TextBlock Symbol() => new() { FontFamily = new FontFamily("Segoe Fluent Icons"), VerticalAlignment = VerticalAlignment.Center };
    internal bool PairVisible { get; private set; }
    internal event Action? WidthChanged;
    readonly LiveData data;
    static TextBlock Label() => new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

    internal Readings(LiveData source, Action<Capsule.CompactTab> open)
    {
        data = source;
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        quota.Margin = new(0,0,9,0);
        left.Children.Add(quota);
        foreach (var gauge in new[] { cpu, gpu, ram }) { gauge.Margin = new(4,0,0,0); left.Children.Add(gauge); }
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(batteryIcon);
        mouseIcon.Text = "\uE962";
        mouse.Margin = new(4,0,10,0);
        battery.Margin = new(4,0,11,0);
        weather.Margin = new(0,0,11,0);
        right.Children.Add(battery);
        right.Children.Add(mouseIcon);
        right.Children.Add(mouse);
        right.Children.Add(weather);
        right.Children.Add(time);
        Children.Add(left);
        Children.Add(right);
        void Link(FrameworkElement element, Capsule.CompactTab tab)
        {
            element.Cursor = System.Windows.Input.Cursors.Hand;
            element.MouseLeftButtonDown += (_, e) => { e.Handled = true; open(tab); };
            ToolTipService.SetInitialShowDelay(element, 90);
        }
        Link(quota, Capsule.CompactTab.Codex);
        Link(cpu, Capsule.CompactTab.System);
        Link(gpu, Capsule.CompactTab.System);
        Link(ram, Capsule.CompactTab.System);
        Link(battery, Capsule.CompactTab.Devices);
        Link(batteryIcon, Capsule.CompactTab.Devices);
        Link(mouseIcon, Capsule.CompactTab.Devices);
        Link(mouse, Capsule.CompactTab.Devices);
        Link(weather, Capsule.CompactTab.Weather);
        Link(time, Capsule.CompactTab.Home);
        IsVisibleChanged += (_,_) =>
        {
            data.Changed -= Update;
            if (IsVisible) { data.Changed += Update; Update(); }
        };
    }

    void Update()
    {
        quota.Set(data.Limits.FirstOrDefault()?.Remaining);
        quota.ToolTip = data.QuotaHint;
        void Paint(Gauge gauge, string title, double? value)
        {
            gauge.Set(value);
            gauge.ToolTip = title + (value.HasValue ? $" · {value:0}%" : " —");
        }
        Paint(cpu, "CPU", data.Load.Cpu);
        Paint(gpu, "GPU", data.Load.Gpu);
        Paint(ram, "RAM", data.Load.Ram);
        bool pair = data.Headset.HasValue && data.Mouse.HasValue;
        batteryIcon.Text = pair ? "\uE7F6" : "\uE83F";
        battery.Text = pair ? $"≈{data.Headset}%" : data.Charge;
        mouse.Text = $"{data.Mouse}%";
        mouse.Visibility = mouseIcon.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
        battery.ToolTip = mouse.ToolTip = batteryIcon.ToolTip = mouseIcon.ToolTip = data.Details;
        if (pair != PairVisible) { PairVisible = pair; WidthChanged?.Invoke(); }
        weather.Text = data.Weather is { } w ? $"{WeatherPage.Icon(w.Code)} {w.Temperature:0}°" : "☁ —";
        weather.ToolTip = data.Weather?.Place ?? Ui.Pick("Выберите город во вкладке «Погода»", "Set a city in Weather");
        time.Text = DateTime.Now.ToString("HH:mm");
    }
}
