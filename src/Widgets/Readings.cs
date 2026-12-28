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
    readonly PetView pet;
    readonly Gauge quota = new(17, "#BB9BFF", true), cpu = new(16, "#C6A0FF"), gpu = new(16, "#55DAFA"), ram = new(16, "#68E7AE");
    readonly TextBlock time = Label(), battery = Label(), weather = Label(), mouse = Label(), countdown = Label();
    bool vertical;
    readonly StackPanel column = new() { Width = 30, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock sideClock = Label(), sideWeather = Label(), sideCharge = Label(), sideMouse = Label(), sideReset = Label(), sideTimer = Label();
    readonly Gauge sideQuota = new(18, "#BB9BFF", true), sideCpu = new(18,"#C6A0FF"), sideGpu = new(18,"#55DAFA"), sideRam = new(18,"#68E7AE");
    ImageBrush? sourceArt;
    readonly ImageBrush uprightArt = new() { Stretch = Stretch.UniformToFill };
    static readonly Brush ArtPlaceholder = Oled.BrushFrom("#282635");
    readonly TextBlock sideCodec = Label();
    readonly Border sideArt = new() { Width = 22, Height = 22, CornerRadius = new(7) };
    StripWidgets selection;
    internal double SideLength { get; private set; }
    internal void ArrangeColumn(bool playing, bool timer, string timerValue, ImageBrush cover, string? codec = null)
    {
        if (!vertical) return;
        sourceArt = cover;
        UpdateArt();
        sideTimer.Text = timerValue;
        sideCodec.Text = codec ?? "";
        sideCodec.ToolTip = codec;
        sideWeather.ToolTip = weather.ToolTip;
        double length = 0;
        foreach (FrameworkElement cell in column.Children)
        {
            var flag = (StripWidgets)cell.DataContext;
            bool show = selection.HasFlag(flag) && (cell != sideArt || playing) && (cell != sideCodec || playing && codec != null) && (cell != sideTimer || timer)
                && (cell != sideMouse || pairVisible) && (cell != sideReset || countdownWidth > 0);
            cell.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) length += cell.Height + cell.Margin.Top + cell.Margin.Bottom;
        }
        SideLength = length;
    }
    void UpdateArt()
    {
        if (!vertical) return;
        uprightArt.ImageSource = sourceArt?.ImageSource;
        sideArt.Background = uprightArt.ImageSource != null ? uprightArt : ArtPlaceholder;
        sideArt.Child!.Opacity = uprightArt.ImageSource == null ? 1 : 0;
    }
    double countdownWidth;
    readonly TextBlock batteryIcon = Symbol(), mouseIcon = Symbol();
    static TextBlock Symbol() => new() { FontFamily = new FontFamily("Segoe Fluent Icons"), VerticalAlignment = VerticalAlignment.Center };
    bool pairVisible, devices;
    double leadingWidth;
    internal double LeadingWidth => leadingWidth + countdownWidth;
    internal double TrailingWidth { get; private set; }

    internal void Configure(StripWidgets widgets)
    {
        selection = widgets;
        Visibility Show(StripWidgets item) => widgets.HasFlag(item) ? Visibility.Visible : Visibility.Collapsed;
        pet.Visibility = quota.Visibility = Show(StripWidgets.Codex);
        UpdateCountdown();
        cpu.Visibility = Show(StripWidgets.Cpu);
        gpu.Visibility = Show(StripWidgets.Gpu);
        ram.Visibility = Show(StripWidgets.Ram);
        battery.Visibility = batteryIcon.Visibility = Show(StripWidgets.Devices);
        devices = widgets.HasFlag(StripWidgets.Devices);
        mouse.Visibility = mouseIcon.Visibility = devices && pairVisible ? Visibility.Visible : Visibility.Collapsed;
        time.Visibility = Show(StripWidgets.Clock);
        weather.Visibility = Show(StripWidgets.Weather);
        leadingWidth = widgets.HasFlag(StripWidgets.Codex) ? pet.Width + pet.Margin.Right + quota.Width : 0;
        bool first = true;
        foreach (var gauge in new[] { cpu, gpu, ram })
        {
            if (gauge.Visibility != Visibility.Visible) continue;
            double gap = first ? (leadingWidth > 0 ? 12 : 0) : 5;
            gauge.Margin = new(gap,0,0,0);
            leadingWidth += gauge.Width + gap;
            first = false;
        }
        UpdateGaps();
    }
    internal event Action? WidthChanged;
    readonly LiveData data;
    static TextBlock Label() => new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

    internal Readings(LiveData source)
    {
        data = source;
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        pet = new PetView(data.Pets,24) { Margin = new(0,0,6,0) };
        left.Children.Add(pet);
        left.Children.Add(quota);
        countdown.Foreground = Oled.BrushFrom("#E6E6E9");
        countdown.TextAlignment = TextAlignment.Center;
        countdown.Margin = new(6,0,0,0);
        countdown.FontSize = 13;
        countdown.Visibility = Visibility.Collapsed;
        left.Children.Add(countdown);
        foreach (var gauge in new[] { cpu, gpu, ram }) left.Children.Add(gauge);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.SizeChanged += (_, e) =>
        {
            if (vertical || !e.WidthChanged) return;
            TrailingWidth = e.NewSize.Width;
            WidthChanged?.Invoke();
        };
        right.Children.Add(batteryIcon);
        mouseIcon.Text = "\uE962";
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
        Link(pet, Capsule.CompactTab.Codex);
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
        void Cell(FrameworkElement cell, StripWidgets flag, Capsule.CompactTab tab, double height, double gap = 3)
        {
            cell.Height = height;
            cell.DataContext = flag;
            cell.Margin = new(0,gap,0,gap);
            if (cell is TextBlock label)
            {
                label.FontSize = 11;
                label.TextAlignment = TextAlignment.Center;
                label.Foreground = Brushes.White;
            }
            Link(cell, tab);
            column.Children.Add(cell);
        }
        sideArt.Child = new TextBlock { Text = "♫", FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Cell(new PetView(data.Pets,24), StripWidgets.Codex, Capsule.CompactTab.Codex, 24, 2);
        Cell(sideQuota, StripWidgets.Codex, Capsule.CompactTab.Codex, 18, 2);
        Cell(sideReset, StripWidgets.Codex, Capsule.CompactTab.Codex, 30, 1);
        sideReset.Foreground = countdown.Foreground;
        sideReset.VerticalAlignment = VerticalAlignment.Center;
        Cell(sideCpu, StripWidgets.Cpu, Capsule.CompactTab.System, 18);
        Cell(sideGpu, StripWidgets.Gpu, Capsule.CompactTab.System, 18);
        Cell(sideRam, StripWidgets.Ram, Capsule.CompactTab.System, 18);
        Cell(sideArt, StripWidgets.Player, Capsule.CompactTab.Player, 26, 6);
        Cell(sideCodec, StripWidgets.Player, Capsule.CompactTab.Player, 18, 1);
        sideCodec.FontSize = 9;
        Cell(sideTimer, StripWidgets.Timer, Capsule.CompactTab.Tools, 16);
        sideTimer.Foreground = Brushes.Orange;
        Cell(sideCharge, StripWidgets.Devices, Capsule.CompactTab.Devices, 33);
        Cell(sideMouse, StripWidgets.Devices, Capsule.CompactTab.Devices, 33);
        Cell(sideWeather, StripWidgets.Weather, Capsule.CompactTab.Weather, 34);
        Cell(sideClock, StripWidgets.Clock, Capsule.CompactTab.Home, 16);
        sideClock.Width = 32;
        column.Visibility = Visibility.Collapsed;
        Children.Add(column);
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
        bool changed = vertical != (angle != 0);
        vertical = angle != 0;
        column.LayoutTransform = new RotateTransform(angle);
        column.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        Children[0].Visibility = Children[1].Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        UpdateCountdown();
        foreach (var item in new FrameworkElement[] { pet, quota, countdown, cpu, gpu, ram, batteryIcon, mouseIcon, battery, mouse, time, weather })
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
        if (changed || previous != countdownWidth) WidthChanged?.Invoke();
    }

    void UpdateCountdown()
    {
        string text = quota.Visibility == Visibility.Visible
            ? CodexLimits.Countdown(data.DisplayLimit?.Reset, DateTimeOffset.Now) : "";
        bool show = text.Length > 0;
        countdown.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        sideReset.Text = text.Replace(' ', '\n');
        countdown.Text = text;
        if (show) countdown.Measure(new Size(double.PositiveInfinity,30));
        countdownWidth = !show ? 0 : vertical ? 33 : countdown.DesiredSize.Width;
    }

    void UpdateGaps()
    {
        bool clock = selection.HasFlag(StripWidgets.Clock);
        bool forecast = selection.HasFlag(StripWidgets.Weather);
        mouse.Margin = new(4,0,forecast || clock ? 12 : 0,0);
        battery.Margin = new(4,0,pairVisible || forecast || clock ? 12 : 0,0);
        weather.Margin = new(0,0,clock ? 12 : 0,0);
    }

    void Update()
    {
        UpdateArt();
        double previous = countdownWidth;
        UpdateCountdown();
        if (previous != countdownWidth) WidthChanged?.Invoke();
        sideQuota.Set(data.DisplayLimit?.Remaining);
        sideReset.ToolTip = sideQuota.ToolTip = data.QuotaHint;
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
        battery.Text = pair ? $"{data.Headset}%" : data.Charge.TrimStart('≈');
        mouse.Text = $"{data.Mouse}%";
        mouse.Visibility = mouseIcon.Visibility = devices && pair ? Visibility.Visible : Visibility.Collapsed;
        battery.ToolTip = mouse.ToolTip = batteryIcon.ToolTip = mouseIcon.ToolTip = data.Details;
        if (pair != pairVisible) { pairVisible = pair; UpdateGaps(); if (devices) WidthChanged?.Invoke(); }
        weather.Text = data.Weather is { } w ? $"{WeatherPage.Icon(w.Code)} {w.Temperature:0}°" : "☁ —";
        weather.ToolTip = data.Weather?.Place ?? Ui.Pick("Выберите город во вкладке «Погода»", "Set a city in Weather");
        sideCpu.Set(data.Load.Cpu); sideGpu.Set(data.Load.Gpu); sideRam.Set(data.Load.Ram);
        sideCpu.ToolTip = cpu.ToolTip; sideGpu.ToolTip = gpu.ToolTip; sideRam.ToolTip = ram.ToolTip;
        void Value(TextBlock label, string glyph, string value)
        {

            if (label.Uid == glyph + value) return;
            label.Uid = glyph + value;
            label.Inlines.Clear();
            label.Inlines.Add(new System.Windows.Documents.Run(glyph) { FontFamily = label == sideWeather ? new("Segoe UI Symbol, Segoe UI Emoji") : new("Segoe Fluent Icons"), FontSize = 16 });
            label.Inlines.Add(new System.Windows.Documents.LineBreak());
            label.Inlines.Add(value);
        }
        Value(sideCharge, batteryIcon.Text, pair ? $"{data.Headset}%" : data.Charge.TrimStart('≈').Length <= 4 ? data.Charge.TrimStart('≈') : "—");
        Value(sideMouse, mouseIcon.Text, mouse.Text);
        Value(sideWeather, data.Weather is { } forecast ? WeatherPage.Icon(forecast.Code) : "☁", data.Weather is { } temp ? $"{temp.Temperature:0}°" : "—");
        sideMouse.ToolTip = sideCharge.ToolTip = data.Details;
        sideWeather.ToolTip = weather.ToolTip;
        sideClock.Text = time.Text = DateTime.Now.ToString("HH:mm");
    }
}
