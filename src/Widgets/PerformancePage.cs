using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Shapes;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class PerformancePage : Grid
{
    // Match historical metric indexes (0 CPU, 1 GPU, 2 RAM), regardless of display order.
    static readonly string[] Names = ["CPU","GPU","RAM"];
    static readonly string[] Keys = ["LinearCpu","LinearGpu","LinearRam"];
    static readonly string[] Colors = ["#75BCFF","#E9B878","#C7A4FF"];
    readonly Button[] selectors = new Button[3];
    readonly TextBlock[] totals = new TextBlock[3], stats = new TextBlock[3];
    readonly Grid[] plots = new Grid[3];
    readonly Polyline[] traces = new Polyline[3];
    readonly Polygon[] fills = new Polygon[3];
    readonly LiveData data;
    bool subscribed;
    int selected;

    internal string CpuLabel => totals[0].Text;
    internal int CpuPointCount => Consecutive(data.PerformanceHistory, 0);
    internal int SelectedMetric => selected;
    internal string SelectedValue => totals[selected].Text;
    internal int VisiblePointCount => traces[selected].Points.Count;
    internal int GraphCount => traces.Length;

    internal PerformancePage(LiveData source)
    {
        data = source;
        Margin = new(0,2,0,2);
        RowDefinitions.Add(new() { Height = new GridLength(29) });
        RowDefinitions.Add(new());
        RowDefinitions.Add(new() { Height = new GridLength(22) });
        var header = new DockPanel();
        var context = Oled.Text(Ui.Pick("Последняя минута","Last minute"),11);
        context.VerticalAlignment = VerticalAlignment.Center;
        context.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        DockPanel.SetDock(context,Dock.Right);
        header.Children.Add(context);
        var title = Oled.Text(Ui.Pick("Система","System"),15);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.FontWeight = FontWeights.SemiBold;
        header.Children.Add(title);
        Children.Add(header);

        var metrics = new Grid();
        for (int i = 0; i < 3; i++) metrics.ColumnDefinitions.Add(new());
        SetRow(metrics,1);
        Children.Add(metrics);
        foreach (var (metric, column) in new[] { (0,0), (2,1), (1,2) })
        {
            var card = new Grid { Margin = new(column == 0 ? 0 : 10,0,column == 2 ? 0 : 10,0) };
            card.RowDefinitions.Add(new() { Height = new GridLength(26) });
            card.RowDefinitions.Add(new() { Height = new GridLength(34) });
            card.RowDefinitions.Add(new());
            card.RowDefinitions.Add(new() { Height = new GridLength(19) });
            var selector = new Button { Content = Names[metric], FontSize = 11, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Left, Padding = new(7,0,7,0), Height = 23 };
            selector.Click += (_,_) => SelectMetric(metric);
            card.Children.Add(selectors[metric] = selector);
            var total = totals[metric] = Oled.Text("—", 24);
            total.FontWeight = FontWeights.SemiBold;
            SetRow(total,1);
            card.Children.Add(total);

            var plot = plots[metric] = new Grid { ClipToBounds = true, Margin = new(0,1,0,4) };
            for (int i = 0; i < 4; i++) plot.RowDefinitions.Add(new());
            for (int i = 0; i < 4; i++)
            {
                var rule = new Border { BorderThickness = new(0,i == 0 ? 1 : 0,0,1), IsHitTestVisible = false };
                rule.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");
                SetRow(rule,i);
                plot.Children.Add(rule);
            }
            var fill = fills[metric] = new Polygon { Opacity = .12, IsHitTestVisible = false };
            var trace = traces[metric] = new Polyline { StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
            SetRowSpan(fill,4);
            SetRowSpan(trace,4);
            plot.Children.Add(fill);
            plot.Children.Add(trace);
            plot.SizeChanged += (_,_) => Render();
            SetRow(plot,2);
            card.Children.Add(plot);
            var stat = stats[metric] = Oled.Text("", 10);
            stat.TextTrimming = TextTrimming.CharacterEllipsis;
            stat.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            SetRow(stat,3);
            card.Children.Add(stat);
            SetColumn(card,column);
            metrics.Children.Add(card);
            if (column > 0)
            {
                var rule = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
                rule.SetResourceReference(Border.BackgroundProperty,"LinearBorder");
                SetColumn(rule,column);
                metrics.Children.Add(rule);
            }
        }

        var footer = Oled.Text(Ui.Pick("Данные Windows • обновляются раз в секунду","Windows readings • sampled once a second"),10);
        footer.VerticalAlignment = VerticalAlignment.Bottom;
        footer.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        SetRow(footer,2);
        Children.Add(footer);

        ApplyColors();
        SelectMetric(0);
        void Subscribe()
        {
            bool show = IsLoaded && IsVisible;
            if (show && !subscribed) { data.MetricsChanged += Render; subscribed = true; }
            else if (!show && subscribed) { data.MetricsChanged -= Render; subscribed = false; }
            if (show) Render();
        }
        Loaded += (_,_) => { ApplyColors(); Subscribe(); };
        Unloaded += (_,_) => { if (subscribed) { data.MetricsChanged -= Render; subscribed = false; } };
        IsVisibleChanged += (_,_) => Subscribe();
    }

    void ApplyColors()
    {
        for (int i = 0; i < 3; i++)
        {
            var fallback = Oled.BrushFrom(Colors[i]);
            if (TryFindResource(Keys[i]) is Brush)
            {
                totals[i].SetResourceReference(TextBlock.ForegroundProperty,Keys[i]);
                traces[i].SetResourceReference(Shape.StrokeProperty,Keys[i]);
                fills[i].SetResourceReference(Shape.FillProperty,Keys[i]);
            }
            else
            {
                totals[i].Foreground = fallback;
                traces[i].Stroke = fallback;
                fills[i].Fill = fallback;
            }
        }
        Highlight();
    }

    internal void SelectMetric(int metric)
    {
        selected = Math.Clamp(metric, 0, Names.Length - 1);
        Highlight();
        Render();
    }

    void Highlight()
    {
        for (int i = 0; i < selectors.Length; i++)
        {
            if (i == selected)
            {
                if (TryFindResource(Keys[i]) is Brush) selectors[i].SetResourceReference(Control.ForegroundProperty,Keys[i]);
                else selectors[i].Foreground = Oled.BrushFrom(Colors[i]);
            }
            else selectors[i].SetResourceReference(Control.ForegroundProperty,"LinearMuted");
            selectors[i].SetResourceReference(Control.BackgroundProperty,i == selected ? "LinearPressed" : "LinearSurface");
            System.Windows.Automation.AutomationProperties.SetItemStatus(selectors[i],i == selected ? Ui.Pick("Выбрано","Selected") : "");
        }
    }

    static double? Value(PerformanceSample.Values values, int metric) =>
        metric switch { 0 => values.Cpu, 1 => values.Gpu, _ => values.Ram };

    internal void Render()
    {
        var history = data.PerformanceHistory;
        var current = history.Count == 0 ? default : history[history.Count - 1];
        for (int metric = 0; metric < 3; metric++)
        {
            totals[metric].Text = Value(current,metric) is double value ? $"{value:0}%" : "—";
            int count = Consecutive(history,metric);
            double width = plots[metric].ActualWidth, height = plots[metric].ActualHeight;
            var points = new PointCollection(count);
            double sum = 0, peak = 0;
            for (int i = history.Count - count; i < history.Count; i++)
            {
                var n = Math.Clamp(Value(history[i],metric)!.Value,0,100);
                sum += n;
                peak = Math.Max(peak,n);
                points.Add(new((60 - history.Count + i) * width / 59, Math.Max(0,height - 2) * (1 - n / 100) + 1));
            }
            var area = new PointCollection(count + 2);
            if (count > 1)
            {
                area.Add(new(points[0].X,height));
                foreach (var point in points) area.Add(point);
                area.Add(new(points[count - 1].X,height));
            }
            points.Freeze();
            area.Freeze();
            traces[metric].Points = points;
            fills[metric].Points = area;
            stats[metric].Text = count == 0 ? Ui.Pick("Нет данных","No readings")
                : $"{Ui.Pick("Ср.","Avg")} {sum / count:0}%  ·  {Ui.Pick("Пик","Peak")} {peak:0}%";
        }
    }

    static int Consecutive(IReadOnlyList<PerformanceSample.Values> history, int metric)
    {
        int count = 0;
        for (int i = history.Count - 1; i >= 0 && Value(history[i], metric) != null; i--) count++;
        return count;
    }
}