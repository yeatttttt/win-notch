using System.Windows.Controls;
using System.Windows.Shapes;
using WinNotch.Integration;
using WinNotch.Settings;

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
    readonly TextBlock time = Label(), battery = Label(), weather = Label(), mouse = Label(), countdown = Label();
    bool vertical;
    double countdownWidth;
    readonly TextBlock batteryIcon = Symbol(), mouseIcon = Symbol();
    static TextBlock Symbol() => new() { FontFamily = new FontFamily("Segoe Fluent Icons"), VerticalAlignment = VerticalAlignment.Center };
    bool pairVisible, devices;
    double leadingWidth;
    internal double LeadingWidth => leadingWidth + countdownWidth;
    double trailingWidth;
    internal double TrailingWidth => trailingWidth + (pairVisible && devices ? 66 : 0);

    internal void Configure(StripWidgets widgets)
    {
        Visibility Show(StripWidgets item) => widgets.HasFlag(item) ? Visibility.Visible : Visibility.Collapsed;
        quota.Visibility = Show(StripWidgets.Codex);
        UpdateCountdown();
        cpu.Visibility = Show(StripWidgets.Cpu);
        gpu.Visibility = Show(StripWidgets.Gpu);
        ram.Visibility = Show(StripWidgets.Ram);
        battery.Visibility = batteryIcon.Visibility = Show(StripWidgets.Devices);
        devices = widgets.HasFlag(StripWidgets.Devices);
        mouse.Visibility = mouseIcon.Visibility = devices && pairVisible ? Visibility.Visible : Visibility.Collapsed;
        time.Visibility = Show(StripWidgets.Clock);
        weather.Visibility = Show(StripWidgets.Weather);
        leadingWidth = (widgets.HasFlag(StripWidgets.Codex) ? 29 : 0)
            + (widgets.HasFlag(StripWidgets.Cpu) ? 20 : 0)
            + (widgets.HasFlag(StripWidgets.Gpu) ? 20 : 0)
            + (widgets.HasFlag(StripWidgets.Ram) ? 20 : 0);
        trailingWidth = (devices ? 72 : 0) + (widgets.HasFlag(StripWidgets.Clock) ? 38 : 0)
            + (widgets.HasFlag(StripWidgets.Weather) ? 60 : 0);
    }
    internal event Action? WidthChanged;
    readonly LiveData data;
    static TextBlock Label() => new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

    internal Readings(LiveData source)
    {
        data = source;
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        quota.Margin = new(0,0,9,0);
        left.Children.Add(quota);
        countdown.Foreground = Oled.BrushFrom("#D2B9FF");
        countdown.TextAlignment = TextAlignment.Center;
        countdown.Margin = new(0,0,9,0);
        countdown.Visibility = Visibility.Collapsed;
        left.Children.Add(countdown);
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
            element.Tag = tab;
            ToolTipService.SetInitialShowDelay(element, 90);
        }
        Link(quota, Capsule.CompactTab.Codex);
        Link(countdown, Capsule.CompactTab.Codex);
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

    readonly RotateTransform counterRotation = new();
    internal void Rotate(double angle) => counterRotation.Angle = angle;

    internal void Orient(int angle)
    {
        Rotate(angle);
        double previous = countdownWidth;
        vertical = angle != 0;
        UpdateCountdown();
        foreach (var item in new FrameworkElement[] { quota, countdown, cpu, gpu, ram, batteryIcon, mouseIcon, battery, mouse, time, weather })
        {
            item.RenderTransformOrigin = new(.5, .5);
            item.RenderTransform = counterRotation;
        }
        foreach (var label in new[] { battery, mouse, time, weather })
        {
            label.Width = angle == 0 ? double.NaN : 36;
            label.FontSize = angle == 0 ? 12 : 9.5;
            label.TextAlignment = TextAlignment.Center;
        }
        if (previous != countdownWidth) WidthChanged?.Invoke();
    }

    void UpdateCountdown()
    {
        string text = quota.Visibility == Visibility.Visible
            ? CodexLimits.Countdown(data.DisplayLimit?.Reset, DateTimeOffset.Now) : "";
        bool show = text.Length > 0;
        countdown.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        countdown.Text = vertical ? text.Replace(' ', '\n') : text;
        countdown.FontSize = vertical ? 10 : 12;
        countdown.Width = vertical ? 29 : 51;
        quota.Margin = new(0,0,show ? 4 : 9,0);
        countdownWidth = show ? countdown.Width + 4 : 0;
    }

    void Update()
    {
        double previous = countdownWidth;
        UpdateCountdown();
        if (previous != countdownWidth) WidthChanged?.Invoke();
        quota.Set(data.DisplayLimit?.Remaining);
        quota.ToolTip = countdown.ToolTip = data.QuotaHint;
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
        mouse.Visibility = mouseIcon.Visibility = devices && pair ? Visibility.Visible : Visibility.Collapsed;
        battery.ToolTip = mouse.ToolTip = batteryIcon.ToolTip = mouseIcon.ToolTip = data.Details;
        if (pair != pairVisible) { pairVisible = pair; if (devices) WidthChanged?.Invoke(); }
        weather.Text = data.Weather is { } w ? $"{WeatherPage.Icon(w.Code)} {w.Temperature:0}°" : "☁ —";
        weather.ToolTip = data.Weather?.Place ?? Ui.Pick("Выберите город во вкладке «Погода»", "Set a city in Weather");
        time.Text = DateTime.Now.ToString("HH:mm");
    }
}
