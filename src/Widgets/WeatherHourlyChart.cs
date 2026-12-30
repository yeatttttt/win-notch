using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

// A read-only native plot: every vertex is an actual forecast sample. The
// axis uses elapsed UTC time (even at DST changes). On a narrow panel we omit
// some labels, never invent readings or connect across a missing interval.
internal sealed class WeatherHourlyChart:Panel
{
    internal sealed record Entry(ForecastHour Sample,DateTimeOffset Display,string Degrees,string Day,string Time,string Offset,string Help);
    readonly Entry[] entries;
    int[] visible=[];
    (int Index,string Hour,string Lower)[] labels=[];
    readonly Dictionary<(string,double),double> labelWidths=[];
    readonly double minLabelSpacing,plotInset;
    double fittedWidth;
    const double PlotTop=23,PlotHeight=40,ChartHeight=96;
    static readonly Brush trendInk=Oled.BrushFrom("#78A8FF");
    internal IReadOnlyList<Entry> Entries=>entries;
    internal IReadOnlyList<int> VisibleIndices=>visible;
    internal int SegmentCount=>Enumerable.Range(1,Math.Max(0,entries.Length-1)).Count(i=>Connect(i));
    internal WeatherHourlyChart(IEnumerable<Entry> values,double width)
    {
        entries=values.ToArray();ClipToBounds=true;HorizontalAlignment=HorizontalAlignment.Stretch;Tag="weather-hour-chart";
        minLabelSpacing=Math.Max(22,entries.Select(e=>Math.Max(WidthOf(e.Degrees,11),WidthOf(ShortHour(e),9.5))).DefaultIfEmpty(0).Max()+1.5);
        plotInset=Math.Max(14,Math.Max(minLabelSpacing,entries.Select(e=>WidthOf(e.Offset,9)).DefaultIfEmpty(0).Max())/2+1);
        AutomationProperties.SetName(this,Ui.Pick("График температуры на следующие 24 ч","Temperature chart for the next 24 hours"));
        AutomationProperties.SetHelpText(this,string.Join("\n",entries.Select(e=>e.Help)));
        Fit(width);SizeChanged+=(_,e)=>{if(e.WidthChanged&&Math.Abs(e.NewSize.Width-fittedWidth)>.5)Fit(e.NewSize.Width);};
    }
    double X(int i,double width)
    {
        double pad=Math.Min(plotInset,width/2),range=Math.Max(0,width-2*pad);
        if(entries.Length<=1)return width/2;
        double seconds=(entries[^1].Sample.ValidAtUtc-entries[0].Sample.ValidAtUtc).TotalSeconds;
        return seconds<=0?width/2:pad+range*(entries[i].Sample.ValidAtUtc-entries[0].Sample.ValidAtUtc).TotalSeconds/seconds;
    }
    static bool Known(Entry entry)=>entry.Sample.Temperature is double value&&double.IsFinite(value);
    bool Connect(int i)=>Known(entries[i-1])&&Known(entries[i])&&(entries[i].Sample.ValidAtUtc-entries[i-1].Sample.ValidAtUtc).TotalMinutes is >0 and <=75;
    internal double PlotX(int i)=>X(i,ActualWidth);
    string ShortHour(Entry entry)=>entry.Display.Minute==0?entry.Display.ToString("HH")+Ui.Pick("ч","h"):entry.Time;
    double WidthOf(string text,double font)
    {
        if(labelWidths.TryGetValue((text,font),out double measured))return measured;
        var probe=Parallel.Text(text,font,Parallel.Ink,font==11);probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        return labelWidths[(text,font)]=probe.DesiredSize.Width;
    }
    internal void Fit(double width)
    {
        if(!double.IsFinite(width)||width<=0||Math.Abs(width-fittedWidth)<.25&&labels.Length>0)return;
        fittedWidth=width;
        // 24 text lanes need genuine room; the portrait view shows up to 12
        // actual evenly selected labels. Extremely small work areas adapt
        // rather than forcing a horizontal scroller or truncating a value.
        int capacity=Math.Min(width>=680?24:12,Math.Max(1,(int)((width-2*plotInset)/minLabelSpacing)+1));
        int count=Math.Min(entries.Length,capacity);
        int[] wanted=count==0?[]:count==1?[0]:Enumerable.Range(0,count).Select(i=>(int)Math.Round(i*(entries.Length-1d)/(count-1))).Distinct().ToArray();
        var selected=new List<int>();
        foreach(int i in wanted)
            if(selected.Count==0||X(i,width)-X(selected[^1],width)>=minLabelSpacing)selected.Add(i);
        int[] indices=selected.ToArray();
        var plans=new List<(int Index,string Hour,string Lower)>();string? priorDay=null;
        for(int slot=0;slot<indices.Length;slot++)
        {
            int i=indices[slot];var entry=entries[i];double lane=LaneWidth(indices,slot,width);
            string hour=WidthOf(entry.Time,9.5)<=lane?entry.Time:ShortHour(entry);
            string lower=entry.Offset.Length>0?entry.Offset:entry.Day!=priorDay?entry.Day:"";
            if(WidthOf(lower,9)>lane)lower=entry.Offset.Length>0?entry.Offset.EndsWith(":00",StringComparison.Ordinal)?entry.Offset[..3]:entry.Offset:
                entry.Display.ToString("dd.MM");
            if(entry.Offset.Length==0&&WidthOf(lower,9)>lane)lower=entry.Display.ToString("dd");
            priorDay=entry.Day;plans.Add((i,hour,lower));
        }
        if(labels.SequenceEqual(plans))return;
        visible=indices;labels=plans.ToArray();Children.Clear();
        foreach(var plan in labels)
        {
            var entry=entries[plan.Index];var cell=new StackPanel{Tag="weather-hour",ToolTip=entry.Help,IsHitTestVisible=true};
            AutomationProperties.SetName(cell,entry.Help);
            TextBlock Line(string value,double font,Brush color,bool strong=false)
            {
                var t=Parallel.Text(value,font,color,strong);t.TextAlignment=TextAlignment.Center;t.TextTrimming=TextTrimming.CharacterEllipsis;t.ToolTip=entry.Help;return t;
            }
            cell.Children.Add(Line(entry.Degrees,11,Parallel.Ink,true));
            cell.Children.Add(new Border{Height=48,IsHitTestVisible=false});
            cell.Children.Add(Line(plan.Hour,9.5,Parallel.Muted));
            cell.Children.Add(Line(plan.Lower,9,Parallel.Subtle));
            Children.Add(cell);
        }
        InvalidateMeasure();InvalidateVisual();
    }
    double LaneWidth(int[] indices,int slot,double width)
    {
        int i=indices[slot];double x=X(i,width);
        double left=slot==0?x:x-X(indices[slot-1],width),right=slot==indices.Length-1?width-x:X(indices[slot+1],width)-x;
        if(slot==0)left*=2;if(slot==indices.Length-1)right*=2;
        return Math.Max(1,Math.Min(74,Math.Min(left,right)-1));
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        double width=double.IsFinite(availableSize.Width)?Math.Max(1,availableSize.Width):Math.Max(1,fittedWidth);
        for(int i=0;i<Children.Count;i++)Children[i].Measure(new Size(LaneWidth(visible,i,width),ChartHeight));
        return new Size(width,ChartHeight);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        for(int i=0;i<Children.Count;i++)
        {
            double w=LaneWidth(visible,i,finalSize.Width),x=X(visible[i],finalSize.Width);
            Children[i].Arrange(new Rect(Math.Max(0,x-w/2),0,w,ChartHeight));
        }
        return finalSize;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);if(ActualWidth<=0||entries.Length==0)return;
        var temperatures=entries.Where(Known).Select(e=>e.Sample.Temperature!.Value).ToArray();
        Pen guide=new(Parallel.Hairline,1),trend=new(trendInk,1.35);
        double left=Math.Min(plotInset,ActualWidth/2),right=Math.Max(left,ActualWidth-plotInset);
        dc.DrawLine(guide,new(left,PlotTop),new(right,PlotTop));
        dc.DrawLine(guide,new(left,PlotTop+PlotHeight),new(right,PlotTop+PlotHeight));
        if(temperatures.Length==0)return;
        double min=temperatures.Min(),max=temperatures.Max();
        if(max-min<1){min-=.5;max+=.5;} // visual scale only; no fabricated data point
        Point At(int i)=>new(X(i,ActualWidth),PlotTop+3+(max-entries[i].Sample.Temperature!.Value)/(max-min)*(PlotHeight-6));
        for(int i=1;i<entries.Length;i++)if(Connect(i))dc.DrawLine(trend,At(i-1),At(i));
        for(int i=0;i<entries.Length;i++)if(Known(entries[i]))dc.DrawEllipse(trendInk,null,At(i),1.8,1.8);
    }
}
