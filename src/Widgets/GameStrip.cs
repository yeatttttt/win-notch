using System.Windows.Documents;
using System.Collections.Generic;
using System.Windows.Controls;
using WinNotch.Settings;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class GameStrip : StackPanel, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer batteryTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly System.Windows.Controls.ToolTip batteryDetails = new();
    string lastBattery = "—";
    string lastBatteryDetails = Ui.Pick("Поиск устройств…", "Finding devices…");
    bool readingBattery;
    long lastBatteryRead;
    internal const double BatteryWidth = 126;
    internal double StripWidth => labels.Count * 90 + (metrics.HasFlag(GameMetrics.Battery) ? BatteryWidth : 0);
    internal string BatteryReading => lastBattery;
    readonly Dictionary<GameMetrics, TextBlock> labels = [];
    PerformanceSample? source;
    GameMetrics metrics;
    bool busy;

    internal GameStrip()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        timer.Tick += async (_,_) => await Update();
        batteryTimer.Tick += async (_,_) => await ReadBatteries();
    }

    internal void Run(GameMetrics requested)
    {
        if (metrics == requested) return;
        StopSampling();
        BuildCells(requested);
        if (requested == 0) return;
        if (labels.Count > 0)
        {
            source = new();
            timer.Start();
            _ = Update();
        }
        if (requested.HasFlag(GameMetrics.Battery))
        {
            batteryTimer.Start();
            _ = ReadBatteries();
        }
    }

    // Building the actual visuals is independent of native sampling. This also
    // permits detached screenshots with controlled sample data.
    void BuildCells(GameMetrics requested)
    {
        metrics = requested;
        Children.Clear();
        labels.Clear();
        if (requested == 0) return;
        Add(GameMetrics.Cpu, "CPU");
        Add(GameMetrics.Gpu, "GPU");
        Add(GameMetrics.Ram, "RAM");
        Add(GameMetrics.Clock, Ui.Pick("CPU · ГГц", "CPU · GHz"));
        if (requested.HasFlag(GameMetrics.Battery))
        {
            var value = new TextBlock { Text = lastBattery, FontSize = 17,
                FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            batteryDetails.Content = lastBatteryDetails;
            var cell = new StackPanel { Width = BatteryWidth - 5, Margin = new(5,0,0,0), ToolTip = batteryDetails,
                Background = Brushes.Transparent };
            cell.Children.Add(new TextBlock { Text = Ui.Pick("ЗАРЯД УСТРОЙСТВ", "BATTERIES"), FontSize = 10 });
            cell.Children.Add(value);
            batteryValue = value;
            Children.Add(cell);
        }
    }

    TextBlock? batteryValue;

    void StopSampling()
    {
        timer.Stop();
        batteryTimer.Stop();
        batteryValue = null;
        if (source is { } old) _ = Task.Run(old.Dispose);
        source = null;
    }

    async Task ReadBatteries()
    {
        if (readingBattery || lastBatteryRead != 0 && Stopwatch.GetElapsedTime(lastBatteryRead) < batteryTimer.Interval)
            return;
        readingBattery = true;
        lastBatteryRead = Stopwatch.GetTimestamp();
        try
        {
            var result = await Task.Run(PeripheralCharge.Read);
            lastBattery = result.Label;
            lastBatteryDetails = result.Details;
            if (batteryValue != null)
            {
                batteryValue.Text = result.Label;
                batteryDetails.Content = result.Details;
            }
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        finally { readingBattery = false; }
    }

    void Add(GameMetrics metric, string name)
    {
        if (!metrics.HasFlag(metric)) return;
        var value = new TextBlock { Text = "—", FontSize = 19, FontWeight = FontWeights.SemiBold };
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        value.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        labels[metric] = value;
        var cell = new StackPanel { Width = 85, Margin = new(5,0,0,0) };
        cell.Children.Add(new TextBlock { Text = name, FontSize = 10, Foreground = Brushes.White });
        cell.Children.Add(value);
        Children.Add(cell);
    }

    async Task Update()
    {
        if (busy || source is not { } active) return;
        busy = true;
        try
        {
            var flags = metrics;
            var data = await Task.Run(() => active.Read(flags));
            if (active != source || flags != metrics) return;
            Set(GameMetrics.Cpu, data.Cpu is { } cpu ? $"{cpu:0}%" : "—");
            Set(GameMetrics.Gpu, data.Gpu is { } gpu ? $"{gpu:0}%" : "—");
            Set(GameMetrics.Ram, data.Ram is { } ram ? $"{ram:0}%" : "—");
            Set(GameMetrics.Clock, data.Mhz is { } clock ? $"{clock / 1000.0:0.00}" : "—");
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        finally { busy = false; }
    }

    void Set(GameMetrics metric, string value)
    {
        if (labels.TryGetValue(metric, out var label)) label.Text = value;
    }

    public void Dispose() => Run(0);
}
