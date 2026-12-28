using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class PerformancePage : Grid
{
    static readonly string[] Names = ["CPU", "GPU", "RAM"];
    readonly Button[] selectors = new Button[3];
    readonly TextBlock[] totals = new TextBlock[3];
    readonly TextBlock number = Oled.Text("—", 32);
    readonly TextBlock statistics = Oled.Text("", 11);
    readonly Polyline graph = new() { StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
    readonly LiveData data;
    readonly Grid plot = new() { ClipToBounds = true };
    bool subscribed;
    int selected;

    internal string CpuLabel { get; private set; } = "—";
    internal int CpuPointCount { get; private set; }
    internal int SelectedMetric => selected;
    internal string SelectedValue => number.Text;
    internal int VisiblePointCount => graph.Points.Count;

    internal PerformancePage(LiveData source)
    {
        data = source;
        Margin = new(8,4,8,2);
        RowDefinitions.Add(new() { Height = new GridLength(35) });
        RowDefinitions.Add(new() { Height = new GridLength(54) });
        RowDefinitions.Add(new());
        RowDefinitions.Add(new() { Height = new GridLength(36) });

        var header = new DockPanel();
        var segments = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(segments, Dock.Right);
        header.Children.Add(segments);
        for (int i = 0; i < Names.Length; i++)
        {
            int metric = i;
            var button = new Button { Content = Names[i], FontWeight = FontWeights.SemiBold, FontSize = 11,
                MinWidth = 39, Padding = new(8,3,8,3), Margin = new(3,0,0,0) };
            button.Click += (_, _) => SelectMetric(metric);
            segments.Children.Add(selectors[i] = button);
        }
        var title = Oled.Text(Ui.Pick("Система", "System"), 17);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.FontWeight = FontWeights.SemiBold;
        header.Children.Add(title);
        Children.Add(header);

        var summary = new DockPanel { LastChildFill = false };
        number.VerticalAlignment = statistics.VerticalAlignment = VerticalAlignment.Center;
        number.FontWeight = FontWeights.SemiBold;
        number.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        statistics.SetResourceReference(TextBlock.ForegroundProperty, "LinearMuted");
        DockPanel.SetDock(statistics, Dock.Right);
        summary.Children.Add(number);
        summary.Children.Add(statistics);
        SetRow(summary, 1);
        Children.Add(summary);

        var chart = new DockPanel { Margin = new(0,0,0,8) };
        var axis = new Grid { Margin = new(8,0,0,0), Width = 35 };
        DockPanel.SetDock(axis, Dock.Right);
        chart.Children.Add(axis);
        foreach (var (caption, position) in new[] { ("100%", VerticalAlignment.Top), ("50%", VerticalAlignment.Center), ("0%", VerticalAlignment.Bottom) })
        {
            var label = Oled.Text(caption, 10);
            label.VerticalAlignment = position;
            label.HorizontalAlignment = HorizontalAlignment.Right;
            label.SetResourceReference(TextBlock.ForegroundProperty, "LinearMuted");
            axis.Children.Add(label);
        }
        var rules = new UniformGrid { Rows = 4, Columns = 1 };
        for (int i = 0; i < 4; i++)
        {
            var rule = new Border { BorderThickness = new(0, i == 0 ? 1 : 0, 0, 1) };
            rule.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            rules.Children.Add(rule);
        }
        plot.Children.Add(rules);
        graph.SetResourceReference(Shape.StrokeProperty, "Accent");
        plot.Children.Add(graph);
        chart.Children.Add(plot);
        SetRow(chart, 2);
        Children.Add(chart);

        var footer = new Border { BorderThickness = new(0,1,0,0) };
        footer.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        var cells = new UniformGrid { Rows = 1 };
        footer.Child = cells;
        for (int i = 0; i < Names.Length; i++)
        {
            var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var label = Oled.Text(Names[i], 11);
            label.SetResourceReference(TextBlock.ForegroundProperty, "LinearMuted");
            cell.Children.Add(label);
            var total = totals[i] = Oled.Text("—", 12);
            total.Margin = new(7,0,0,0);
            total.FontWeight = FontWeights.SemiBold;
            cell.Children.Add(total);
            cells.Children.Add(cell);
        }
        SetRow(footer, 3);
        Children.Add(footer);

        SelectMetric(0);
        void Subscribe()
        {
            bool show = IsLoaded && IsVisible;
            if (show && !subscribed) { data.MetricsChanged += Render; subscribed = true; }
            else if (!show && subscribed) { data.MetricsChanged -= Render; subscribed = false; }
            if (show) Render();
        }
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => { if (subscribed) { data.MetricsChanged -= Render; subscribed = false; } };
        IsVisibleChanged += (_, _) => Subscribe();
        plot.SizeChanged += (_, _) => Render();
    }

    internal void SelectMetric(int metric)
    {
        selected = Math.Clamp(metric, 0, Names.Length - 1);
        for (int i = 0; i < selectors.Length; i++)
        {
            selectors[i].SetResourceReference(Control.ForegroundProperty, i == selected ? "Accent" : "LinearMuted");
            selectors[i].SetResourceReference(Control.BackgroundProperty, i == selected ? "LinearPressed" : "LinearSurface");
            System.Windows.Automation.AutomationProperties.SetItemStatus(selectors[i], i == selected ? Ui.Pick("Выбрано", "Selected") : "");
        }
        Render();
    }

    static double? Value(PerformanceSample.Values values, int metric) =>
        metric switch { 0 => values.Cpu, 1 => values.Gpu, _ => values.Ram };
    static string Percent(double? value) => value is double n ? $"{n:0}%" : "—";

    internal void Render()
    {
        var history = data.PerformanceHistory;
        var current = history.Count == 0 ? default : history[history.Count - 1];
        for (int i = 0; i < totals.Length; i++) totals[i].Text = Percent(Value(current, i));
        CpuLabel = totals[0].Text;
        CpuPointCount = Consecutive(history, 0);
        number.Text = Percent(Value(current, selected));
        int count = Consecutive(history, selected);
        double width = plot.ActualWidth, height = plot.ActualHeight;
        var points = new PointCollection(count);
        double sum = 0, max = 0;
        for (int i = history.Count - count; i < history.Count; i++)
        {
            var n = Math.Clamp(Value(history[i], selected)!.Value, 0, 100);
            sum += n;
            max = Math.Max(max, n);
            points.Add(new Point((60 - history.Count + i) * width / 59, Math.Max(0, height - 2) * (1 - n / 100) + 1));
        }
        points.Freeze();
        graph.Points = points;
        statistics.Text = count == 0 ? Ui.Pick("Нет данных", "No readings")
            : $"{Ui.Pick("Средняя", "Avg")} {sum / count:0}%   ·   {Ui.Pick("Пик", "Peak")} {max:0}%";
    }

    static int Consecutive(IReadOnlyList<PerformanceSample.Values> history, int metric)
    {
        int count = 0;
        for (int i = history.Count - 1; i >= 0 && Value(history[i], metric) != null; i--) count++;
        return count;
    }
}
