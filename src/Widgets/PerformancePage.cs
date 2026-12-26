using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using WinNotch.Integration;
using WinNotch.Settings;

namespace WinNotch.Widgets;

internal sealed class PerformancePage : Grid
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Gauge cpu = new("CPU", "#A78BFA"), gpu = new("GPU", "#60D8EE"), ram = new("RAM", "#70E2A3");
    readonly TextBlock clock = Oled.Text("—", 16);
    PerformanceSample? source;
    bool busy;

    internal PerformancePage()
    {
        Margin = new(6,14,6,14);
        var title = Oled.Text(Ui.Pick("Система", "System"), 21);
        title.VerticalAlignment = VerticalAlignment.Top;
        title.FontWeight = FontWeights.SemiBold;
        Children.Add(title);
        clock.HorizontalAlignment = HorizontalAlignment.Right;
        clock.VerticalAlignment = VerticalAlignment.Top;
        clock.Margin = new(0,6,0,0);
        Children.Add(clock);
        var gauges = new UniformGrid { Rows = 1, Margin = new(-4,49,-4,30) };
        foreach (var gauge in new[] { cpu, gpu, ram }) gauges.Children.Add(gauge);
        Children.Add(gauges);
        var hint = Oled.Text(Ui.Pick("Загрузка · до 60 последних измерений", "Utilization · up to 60 recent samples"), 12);
        hint.Foreground = Brushes.DarkGray;
        hint.VerticalAlignment = VerticalAlignment.Bottom;
        Children.Add(hint);
        timer.Tick += async (_,_) => await Sample();
        IsVisibleChanged += async (_,_) =>
        {
            if (IsVisible)
            {
                source = new();
                timer.Start();
                await Sample();
            }
            else
            {
                timer.Stop();
                var old = source;
                source = null;
                if (old != null) await Task.Run(old.Dispose);
            }
        };
    }

    async Task Sample()
    {
        if (busy || source is not { } current) return;
        busy = true;
        try
        {
            var values = await Task.Run(() => current.Read(GameMetrics.All));
            if (current != source) return;
            cpu.Draw(values.Cpu);
            gpu.Draw(values.Gpu);
            ram.Draw(values.Ram);
            clock.Text = values.Mhz is uint mhz ? $"CPU   {mhz / 1000d:F2} GHz" : "";
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        finally { busy = false; }
    }

    sealed class Gauge : Grid
    {
        readonly TextBlock number = Oled.Text("—", 30);
        readonly Polyline graph = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        readonly Polygon fill = new();
        readonly double?[] samples = new double?[60];
        public Gauge(string name, string color)
        {
            Margin = new(4,0,4,0);
            var tint = Oled.BrushFrom(color);
            Children.Add(new Border { Background = tint, Opacity = .09, CornerRadius = new(18) });
            var label = Oled.Text(name, 14);
            label.Foreground = tint;
            label.Margin = new(14,15,0,0);
            Children.Add(label);
            number.Margin = new(13,38,0,0);
            number.FontWeight = FontWeights.SemiBold;
            Children.Add(number);
            graph.Stroke = tint;
            graph.Margin = new(12,82,12,16);
            var gradient = new LinearGradientBrush(tint.Color, Colors.Transparent, 90);
            fill.Fill = gradient;
            fill.Opacity = .35;
            fill.Margin = graph.Margin;
            var grid = new UniformGrid { Rows = 4, Columns = 1, Margin = graph.Margin };
            for (int i = 0; i < 4; i++)
                grid.Children.Add(new Border { BorderBrush = tint, Opacity = .15, BorderThickness = new(0,0,0,1) });
            Children.Add(grid);
            Children.Add(fill);
            Children.Add(graph);
        }

        public void Draw(double? value)
        {
            number.Text = value.HasValue ? $"{value:0}%" : "—";
            Array.Copy(samples, 1, samples, 0, 59);
            samples[59] = value;
            var points = new PointCollection();
            int first = Array.FindLastIndex(samples, sample => sample == null) + 1;
            double width = Math.Max(0, ActualWidth - 24), height = Math.Max(0, ActualHeight - 98);
            for (int i = first; i < samples.Length; i++)
                points.Add(new Point((i - first) * width / Math.Max(1, 59 - first), height * (1 - samples[i]!.Value / 100)));
            graph.Points = points;
            var area = points.Clone();
            area.Add(new Point(width, height));
            area.Add(new Point(0, height));
            fill.Points = area;
        }
    }
}
