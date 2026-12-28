using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using WinNotch.Integration;
using System.Collections.Generic;

namespace WinNotch.Widgets;

internal sealed class PerformancePage : Grid
{
    readonly LiveData data;
    readonly Gauge cpu = new("CPU", "#A78BFA"), gpu = new("GPU", "#60D8EE"), ram = new("RAM", "#70E2A3");
    bool subscribed;
    internal string CpuLabel => cpu.Label;
    internal int CpuPointCount => cpu.PointCount;

    internal PerformancePage(LiveData source)
    {
        data=source;
        Margin = new(6,14,6,14);
        var title = Oled.Text(Ui.Pick("Система", "System"), 21);
        title.VerticalAlignment = VerticalAlignment.Top;
        title.FontWeight = FontWeights.SemiBold;
        Children.Add(title);
        var gauges = new UniformGrid { Rows = 1, Margin = new(-4,49,-4,30) };
        foreach (var gauge in new[] { cpu, gpu, ram }) gauges.Children.Add(gauge);
        Children.Add(gauges);
        var hint = Oled.Text(Ui.Pick("Загрузка · до 60 последних измерений", "Utilization · up to 60 recent samples"), 12);
        hint.Foreground = Brushes.DarkGray;
        hint.VerticalAlignment = VerticalAlignment.Bottom;
        Children.Add(hint);
        void Subscribe()
        {
            bool show=IsLoaded&&IsVisible;
            if(show&&!subscribed){data.MetricsChanged+=Render;subscribed=true;}
            else if(!show&&subscribed){data.MetricsChanged-=Render;subscribed=false;}
            if(show)Render();
        }
        Loaded+=(_,_)=>Subscribe();
        Unloaded+=(_,_)=>{if(subscribed){data.MetricsChanged-=Render;subscribed=false;}};
        IsVisibleChanged+=(_,_)=>Subscribe();
        SizeChanged+=(_,_)=>Render();
        Render();
    }

    internal void Render()
    {
        var history=data.PerformanceHistory;
        cpu.Draw(history,v=>v.Cpu);
        gpu.Draw(history,v=>v.Gpu);
        ram.Draw(history,v=>v.Ram);
    }

    sealed class Gauge : Grid
    {
        readonly TextBlock number = Oled.Text("—", 30);
        readonly Polyline graph = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        readonly Polygon fill = new();
        internal string Label => number.Text;
        internal int PointCount => graph.Points.Count;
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

        public void Draw(IReadOnlyList<PerformanceSample.Values> samples,Func<PerformanceSample.Values,double?> select)
        {
            var value=samples.Count==0?null:select(samples[samples.Count-1]);
            number.Text=value.HasValue?$"{value:0}%":"-";
            var points=new PointCollection();
            int first=0;
            for(int i=samples.Count-1;i>=0;i--)
                if(select(samples[i])==null){first=i+1;break;}
            double width=Math.Max(0,ActualWidth-24),height=Math.Max(0,ActualHeight-98);
            for(int i=first;i<samples.Count;i++)
                if(select(samples[i]) is double n)
                    points.Add(new Point((60-samples.Count+i)*width/59,height*(1-Math.Clamp(n,0,100)/100)));
            graph.Points = points;
            var area = points.Clone();
            if(points.Count>0)
            {
                area.Add(new Point(points[points.Count-1].X,height));
                area.Add(new Point(points[0].X,height));
            }
            fill.Points = area;
        }
    }
}
