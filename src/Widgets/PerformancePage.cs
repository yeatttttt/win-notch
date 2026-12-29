using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class PerformancePage : Grid
{
    static readonly string[] Names=["CPU","GPU","RAM"];
    static readonly string[] Colors=["#75BCFF","#E9B878","#C7A4FF"];
    readonly Button[] selectors=new Button[3];
    readonly Border[] underlines=new Border[3];
    readonly Queue<double?> rx=new(), tx=new();
    readonly UniformGrid netRx=new(){Rows=1},netTx=new(){Rows=1};
    readonly TextBlock[] totals=new TextBlock[3];
    readonly LiveData data;
    readonly MonitorDetails detailReader=new();
    readonly StackPanel cores=new(), apps=new();
    readonly TextBlock vram=Oled.Label(Ui.Pick("Видеопамять · занято —   ·   Температура —", "VRAM · used —   ·   Temperature —"),"LinearCaption");
    readonly TextBlock memory=Oled.Label("—","LinearBody"), disk=Oled.Label("—","LinearBody"), network=Oled.Label("↓ —     ↑ —","LinearBody");
    readonly Grid memoryBar=new(), diskBar=new();
    readonly Polyline trace=new(){StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round};
    readonly Polygon fill=new(){Opacity=.13};
    readonly Grid chart=new(){Height=40,ClipToBounds=true};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(4)};
    MonitorDetails.Snapshot? detail;
    bool subscribed,busy,sortMemory;
    int selected;
    internal string CpuLabel=>totals[0].Text;
    internal int CpuPointCount=>Consecutive(data.PerformanceHistory,0);
    internal int SelectedMetric=>selected;
    internal string SelectedValue=>totals[selected].Text;
    internal int VisiblePointCount=>trace.Points.Count;
    internal int GraphCount=>selectors.Length;

    internal PerformancePage(LiveData source)
    {
        data=source;
        Margin=new(4,4,4,4);
        ColumnDefinitions.Add(new(){Width=new(3,GridUnitType.Star)});
        ColumnDefinitions.Add(new(){Width=new(2,GridUnitType.Star)});
        var left=new StackPanel{Margin=new(0,0,10,0)};
        Children.Add(Oled.Scroll(left));
        var metrics=new UniformGrid{Columns=3,Margin=new(0,0,0,5)};
        foreach(var i in new[]{0,2,1})
        {
            var group=new StackPanel();
            group.Children.Add(Oled.Label(Names[i],"LinearCaption"));
            var value=totals[i]=Oled.Label("—","LinearValue");
            value.Foreground=Oled.BrushFrom(Colors[i]);
            group.Children.Add(value);
            var rule=underlines[i]=new Border { Height=2, Margin=new(0,3,0,0), CornerRadius=new(1) };
            group.Children.Add(rule);
            var button=selectors[i]=new Button{Content=group,Margin=new(0,0,4,0),Padding=new(4,0,4,0),BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Center,Background=Brushes.Transparent};
            button.Click+=(_,_)=>SelectMetric(i);
            metrics.Children.Add(button);
        }
        left.Children.Add(metrics);
        var plotHead=new DockPanel{Margin=new(0,0,0,2)};
        var caption=Oled.Label(Ui.Pick("Последние 60 измерений","Last 60 samples"),"LinearCaption");
        DockPanel.SetDock(caption,Dock.Right);plotHead.Children.Add(caption);
        var chartLabel=Oled.Label("CPU","LinearCaption");plotHead.Children.Add(chartLabel);
        left.Children.Add(plotHead);
        for(int i=0;i<3;i++)chart.RowDefinitions.Add(new());
        for(int i=0;i<3;i++){var line=new Border{BorderThickness=new(0,0,0,1)};line.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");SetRow(line,i);chart.Children.Add(line);}
        SetRowSpan(fill,3);SetRowSpan(trace,3);chart.Children.Add(fill);chart.Children.Add(trace);
        chart.SizeChanged+=(_,_)=>Render();left.Children.Add(chart);
        var coreTitle=Oled.Label(Ui.Pick("Логические процессоры · 0–100%","Logical processors · 0–100%"),"LinearCaption");coreTitle.Margin=new(0,5,0,3);left.Children.Add(coreTitle);
        left.Children.Add(cores);
        AddMeter(left,"RAM",memory,memoryBar);
        AddMeter(left,Ui.Pick("Системный диск · ёмкость","System drive · capacity"),disk,diskBar);
        vram.Margin=new(0,4,0,0);left.Children.Add(vram);
        var netHead=Oled.Label(Ui.Pick("Сеть","Network"),"LinearCaption");netHead.VerticalAlignment=VerticalAlignment.Center;
        var netLine=new DockPanel{Margin=new(0,3,0,0)};DockPanel.SetDock(netHead,Dock.Left);netHead.Margin=new(0,0,8,0);netLine.Children.Add(netHead);network.HorizontalAlignment=HorizontalAlignment.Right;netLine.Children.Add(network);left.Children.Add(netLine);
        var traffic=new UniformGrid{Columns=2,Margin=new(0,2,0,0)};
        netRx.Height=11;netTx.Height=11;netRx.ToolTip=Ui.Pick("Приём · последние 16 измерений","Download · last 16 samples");netTx.ToolTip=Ui.Pick("Передача · последние 16 измерений","Upload · last 16 samples");netRx.Margin=new(0,0,6,0);traffic.Children.Add(netRx);traffic.Children.Add(netTx);left.Children.Add(traffic);
        var right=new DockPanel{Margin=new(8,0,0,0)};
        var divider=new Border{Child=right,BorderThickness=new(1,0,0,0)};divider.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");SetColumn(divider,1);Children.Add(divider);
        var top=new DockPanel{Margin=new(0,0,0,6)};
        var sort=new Button{Content="CPU ▾",Padding=new(5,2,5,2),ToolTip=Ui.Pick("Сортировать по CPU или памяти","Sort by CPU or memory")};
        sort.Click+=(_,_)=>{sortMemory=!sortMemory;sort.Content=sortMemory?"RAM ▾":"CPU ▾";RenderApps();};
        DockPanel.SetDock(sort,Dock.Right);top.Children.Add(sort);
        var appTitle=Oled.Label(Ui.Pick("Приложения","Apps"),"LinearTitle");appTitle.VerticalAlignment=VerticalAlignment.Center;top.Children.Add(appTitle);
        DockPanel.SetDock(top,Dock.Top);right.Children.Add(top);
        var labels=Oled.Label(Ui.Pick("Процесс · CPU / рабочий набор","Process · CPU / working set"),"LinearCaption");DockPanel.SetDock(labels,Dock.Top);right.Children.Add(labels);
        right.Children.Add(Oled.Scroll(apps));
        timer.Tick+=async (_,_)=>await RefreshDetails();
        Loaded+=(_,_)=>Subscribe();
        Unloaded+=(_,_)=>Stop();
        IsVisibleChanged+=(_,_)=>Subscribe();
        SelectMetric(0);
        void Subscribe()
        {
            if(!IsLoaded||!IsVisible){Stop();return;}
            if(subscribed)return;
            subscribed=true;data.MetricsChanged+=Render;
            timer.Start();Render();_ = RefreshDetails();
        }
        void Stop(){if(subscribed){subscribed=false;data.MetricsChanged-=Render;}timer.Stop();}
        void AddMeter(StackPanel parent,string title,TextBlock value,Grid bar)
        {
            var line=new DockPanel{Margin=new(0,5,0,2)};
            DockPanel.SetDock(value,Dock.Right);line.Children.Add(value);
            var titleLabel=Oled.Label(title,"LinearCaption");titleLabel.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(titleLabel);
            parent.Children.Add(line);bar.Height=5;parent.Children.Add(bar);
        }
        // Keep the metric header in sync without relayout of the other controls.
        foreach(var i in new[]{0,1,2})selectors[i].Click+=(_,_)=>chartLabel.Text=Names[i];
    }

    async Task RefreshDetails()
    {
        if(busy||!subscribed)return;
        busy=true;
        try { var snapshot=await Task.Run(detailReader.Read); if(subscribed)RenderDetails(snapshot); }
        catch(Exception ex){Trace.TraceWarning(ex.Message);}
        finally{busy=false;}
    }

    internal void RenderDetails(MonitorDetails.Snapshot snapshot)
    {
        detail=snapshot;
        memory.Text=snapshot.UsedRam is ulong u && snapshot.TotalRam is ulong t?$"{Bytes(u)} / {Bytes(t)}":"—";
        disk.Text=snapshot.DiskUsed is long d && snapshot.DiskTotal is long total?$"{Bytes(d)} / {Bytes(total)}":"—";
        network.Text=$"↓ {Rate(snapshot.Download)}    ↑ {Rate(snapshot.Upload)}";
        vram.Text=Ui.Pick("Видеопамять · занято ", "VRAM · used ")+(snapshot.Vram is ulong video?Bytes(video):"—")+"   ·   "+Ui.Pick("Температура —","Temperature —");
        Append(rx,snapshot.Download);Append(tx,snapshot.Upload);
        double max=Math.Max(rx.Concat(tx).Max(v=>v??0),1024);
        Traffic(netRx,rx,max,"#75BCFF");Traffic(netTx,tx,max,"#72D9A9");
        Bar(memoryBar,snapshot.TotalRam>0?(double?)snapshot.UsedRam/snapshot.TotalRam:null,Colors[2]);
        Bar(diskBar,snapshot.DiskTotal>0?(double?)snapshot.DiskUsed/snapshot.DiskTotal:null,"#A6B4BF");
        cores.Children.Clear();
        var values=snapshot.Cores;
        if(values.Length==0){cores.Children.Add(Oled.Label(Ui.Pick("Нет данных","Unavailable"),"LinearCaption"));}
        else
        {
            var grid=new UniformGrid{Rows=values.Length>24?2:1,Height=values.Length>24?42:25};
            for(int i=0;i<values.Length;i++)
            {
                double? v=values[i];
                var slot=new Grid{Margin=new(1,0,1,0),ToolTip=v is double pct?$"CPU {i+1}: {pct:0}%":$"CPU {i+1}: —"};
                slot.Children.Add(new Border{Background=Oled.BrushFrom("#34343A"),CornerRadius=new(2)});
                if(v is > 0)slot.Children.Add(new Border{Background=Oled.BrushFrom(Colors[0]),CornerRadius=new(2),VerticalAlignment=VerticalAlignment.Bottom,Height=Math.Max(1,Math.Clamp(v.Value,0,100)*(values.Length>24?21:25)/100)});
                grid.Children.Add(slot);
            }
            cores.Children.Add(grid);
        }
        RenderApps();
    }

    static void Append(Queue<double?> samples,double? rate)
    {
        if(samples.Count==16)samples.Dequeue();samples.Enqueue(rate);
    }
    static void Traffic(UniformGrid grid,Queue<double?> samples,double scale,string color)
    {
        grid.Children.Clear();
        for(int i=samples.Count;i<16;i++)grid.Children.Add(new Border());
        foreach(var sample in samples)
        {
            var column=new Grid{Margin=new(0,0,1,0)};
            if(sample.HasValue)
            {
                column.Children.Add(new Border{Background=Oled.BrushFrom("#34343A"),VerticalAlignment=VerticalAlignment.Bottom,Height=1});
                if(sample>0)column.Children.Add(new Border{Background=Oled.BrushFrom(color),Height=Math.Max(1,11*sample.Value/scale),VerticalAlignment=VerticalAlignment.Bottom});
            }
            grid.Children.Add(column);
        }
    }
    static string Bytes(double v)=>v>=1073741824?$"{v/1073741824:0.0} GB":$"{v/1048576:0} MB";
    static string Rate(double? v)=>v is double n?n>=1048576?$"{n/1048576:0.0} MB/s":$"{n/1024:0} KB/s":"—";
    static void Bar(Grid grid,double? fraction,string hex)
    {
        grid.Children.Clear();grid.ColumnDefinitions.Clear();
        var bg=new Border{Background=Oled.BrushFrom("#34343A"),CornerRadius=new(2.5)};SetColumnSpan(bg,2);grid.Children.Add(bg);
        if(fraction is not double f)return;
        f=Math.Clamp(f,0,1);
        grid.ColumnDefinitions.Add(new(){Width=new(f,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=new(1-f,GridUnitType.Star)});
        if(f>0)grid.Children.Add(new Border{Background=Oled.BrushFrom(hex),CornerRadius=new(2.5)});
    }
    void RenderApps()
    {
        apps.Children.Clear();
        if(detail is null || detail.Apps.Length==0){apps.Children.Add(Oled.Label(Ui.Pick("Сбор показателей…","Waiting for readings…"),"LinearCaption"));return;}
        var rows=sortMemory?detail.Apps.OrderByDescending(a=>a.Memory):detail.Apps.OrderByDescending(a=>a.Cpu??-1);
        foreach(var entry in rows.Take(7))
        {
            var row=new DockPanel{Margin=new(0,5,0,3)};
            var amount=Oled.Label($"{(entry.Cpu is double cpu?$"{cpu:0.0}%":"—")}   {Bytes(entry.Memory)}","LinearCaption");
            DockPanel.SetDock(amount,Dock.Right);row.Children.Add(amount);
            var name=Oled.Label(entry.Name,"LinearBody");name.TextTrimming=TextTrimming.CharacterEllipsis;name.ToolTip=entry.Name;row.Children.Add(name);
            apps.Children.Add(row);
        }
    }

    internal void SelectMetric(int metric){selected=Math.Clamp(metric,0,2);for(int i=0;i<3;i++){underlines[i].Background=i==selected?Oled.BrushFrom(Colors[i]):Brushes.Transparent;System.Windows.Automation.AutomationProperties.SetItemStatus(selectors[i],i==selected?Ui.Pick("Выбрано","Selected"):"");} trace.Stroke=fill.Fill=Oled.BrushFrom(Colors[selected]);Render();}
    static double? Value(PerformanceSample.Values value,int metric)=>metric switch{0=>value.Cpu,1=>value.Gpu,_=>value.Ram};
    internal void Render()
    {
        var history=data.PerformanceHistory;var last=history.Count==0?default:history[^1];
        for(int i=0;i<3;i++)totals[i].Text=Value(last,i) is double value?$"{value:0}%":"—";
        int count=Consecutive(history,selected);double w=chart.ActualWidth,h=chart.ActualHeight;
        var points=new PointCollection(count);
        for(int i=history.Count-count;i<history.Count;i++){double v=Math.Clamp(Value(history[i],selected)!.Value,0,100);points.Add(new((60-history.Count+i)*w/59,Math.Max(0,h-2)*(1-v/100)+1));}
        var area=new PointCollection();if(points.Count>1){area.Add(new(points[0].X,h));foreach(var p in points)area.Add(p);area.Add(new(points[^1].X,h));}
        points.Freeze();area.Freeze();trace.Points=points;fill.Points=area;
        if(detail==null && apps.Children.Count==0){RenderApps();cores.Children.Add(Oled.Label(Ui.Pick("Сбор показателей…","Waiting for readings…"),"LinearCaption"));}
    }
    static int Consecutive(IReadOnlyList<PerformanceSample.Values> history,int metric){int count=0;for(int i=history.Count-1;i>=0&&Value(history[i],metric)!=null;i--)count++;return count;}
}
