
using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed partial class PerformancePage
{
    readonly TextBlock downloadReading=Parallel.Text("—",11,Parallel.Ink,true);
    readonly TextBlock uploadReading=Parallel.Text("—",11,Parallel.Ink,true);

    // Flat Parallel C monitor: all three real history traces remain present,
    // alongside the actual capacity/IO readings. No new sensors or counters.
    (DockPanel Status,TextBlock Hint,TextBlock Core,TextBlock Disk) BuildParallelMetrics()
    {
        foreach(int i in new[]{0,1,2})CreateParallelMetric(i);
        var metricRow=new Grid{Height=30,Margin=new(0,0,0,3)};
        metricRow.ColumnDefinitions.Add(new ColumnDefinition());metricRow.ColumnDefinitions.Add(new ColumnDefinition());
        var cpu=ParallelMetricLine(0);metricRow.Children.Add(cpu);
        var gpu=ParallelMetricLine(1);gpu.Margin=new(8,0,0,0);SetColumn(gpu,1);metricRow.Children.Add(gpu);
        left.Children.Add(metricRow);

        var coreRow=new Grid{Height=50,Margin=new(0,0,0,3)};
        coreRow.ColumnDefinitions.Add(new ColumnDefinition());coreRow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(110)});
        cores.VerticalAlignment=VerticalAlignment.Center;cores.ToolTip=Ui.Pick("Логические процессоры · 0–100%","Logical processors · 0–100%");
        coreRow.Children.Add(cores);
        var video=new StackPanel{Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        var vidLabel=new DockPanel();
        var vidTitle=Parallel.Text("VRAM",10.5,Parallel.Muted);vidTitle.VerticalAlignment=VerticalAlignment.Center;vidTitle.Margin=new(0,0,4,0);
        DockPanel.SetDock(vidTitle,Dock.Left);vidLabel.Children.Add(vidTitle);
        vram.FontSize=10.5;vram.Text="—";vram.TextTrimming=TextTrimming.CharacterEllipsis;vram.VerticalAlignment=VerticalAlignment.Center;
        vidLabel.Children.Add(vram);video.Children.Add(vidLabel);
        vramBar.Height=4;vramBar.Margin=new(0,7,0,0);Bar(vramBar,null,"LinearGpu");video.Children.Add(vramBar);
        SetColumn(video,1);coreRow.Children.Add(video);left.Children.Add(coreRow);

        var ramLine=new Grid{Height=30,Margin=new(0,0,0,3)};
        ramLine.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        ramLine.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        ramLine.ColumnDefinitions.Add(new ColumnDefinition());
        ramLine.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(70)});
        var ramBadge=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        ramBadge.Children.Add(metricGauge[2]!);totals[2].FontSize=12;totals[2].Margin=new(4,0,3,0);totals[2].VerticalAlignment=VerticalAlignment.Center;
        ramBadge.Children.Add(totals[2]);ramLine.Children.Add(ramBadge);
        memory.FontSize=10.5;memory.Text="—";memory.Foreground=Parallel.Muted;memory.VerticalAlignment=VerticalAlignment.Center;
        memory.TextTrimming=TextTrimming.CharacterEllipsis;memory.Margin=new(0,0,8,0);SetColumn(memory,1);ramLine.Children.Add(memory);
        memoryBar.Height=4;memoryBar.VerticalAlignment=VerticalAlignment.Center;Bar(memoryBar,null,"LinearRam");SetColumn(memoryBar,2);ramLine.Children.Add(memoryBar);
        charts[2].Margin=new(8,0,0,0);SetColumn(charts[2],3);ramLine.Children.Add(charts[2]);left.Children.Add(ramLine);

        var traffic=new UniformGrid{Columns=2,Height=27,Margin=new(0,0,0,1)};
        traffic.Children.Add(NetworkLane("↓",downloadReading,netRx,Parallel.Cpu,Ui.Pick("Загрузка","Download")));
        traffic.Children.Add(NetworkLane("↑",uploadReading,netTx,Parallel.Ram,Ui.Pick("Отдача","Upload")));
        left.Children.Add(traffic);

        var drive=new Grid{Height=26,Margin=new(0,0,0,1)};
        drive.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        drive.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        drive.ColumnDefinitions.Add(new ColumnDefinition());
        var diskName=Parallel.Text(Ui.Pick("Диск","Disk"),11,Parallel.Muted);
        diskName.Margin=new(0,0,8,0);diskName.VerticalAlignment=VerticalAlignment.Center;
        diskName.ToolTip=Ui.Pick("Системный диск · ёмкость","System drive · capacity");
        drive.Children.Add(diskName);
        disk.FontSize=11;disk.Text="—";disk.FontWeight=FontWeights.SemiBold;disk.VerticalAlignment=VerticalAlignment.Center;
        disk.TextTrimming=TextTrimming.CharacterEllipsis;disk.Margin=new(0,0,8,0);SetColumn(disk,1);drive.Children.Add(disk);
        diskBar.Height=4;diskBar.VerticalAlignment=VerticalAlignment.Center;Bar(diskBar,null,"LinearStorage");
        SetColumn(diskBar,2);drive.Children.Add(diskBar);left.Children.Add(drive);

        var footer=new DockPanel{Margin=new(0,0,0,2)};
        freshness.FontSize=10.5;freshness.TextTrimming=TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(freshness,Dock.Left);footer.Children.Add(freshness);
        var core=Parallel.Text(Ui.Pick("Логические процессоры","Logical processors"),10.5,Parallel.Muted);
        core.HorizontalAlignment=HorizontalAlignment.Right;core.TextWrapping=TextWrapping.NoWrap;
        core.ToolTip=Ui.Pick("Логические процессоры · 0–100%","Logical processors · 0–100%");
        footer.Children.Add(core);left.Children.Add(footer);
        // Existing footer fields retain their functions. The tiny traces now
        // carry the history legend themselves to avoid repeated filler.
        var hint=Parallel.Text(Ui.Pick("60 последних измерений · %","Last 60 samples · %"),10.5,Parallel.Muted);
        return (footer,hint,core,diskName);
    }

    void CreateParallelMetric(int i)
    {
        var ink=i==0?Parallel.Cpu:i==1?Parallel.Gpu:Parallel.Ram;
        var dial=metricGauge[i]=new Gauge(19,i==0?"#0A84FF":i==1?"#FF8FB6":"#5BE0E2");
        var letter=Parallel.Text(i==0?"C":i==1?"G":"M",9,Parallel.Ink,true);
        letter.HorizontalAlignment=HorizontalAlignment.Center;letter.VerticalAlignment=VerticalAlignment.Center;
        dial.Children.Add(letter);
        dial.ToolTip=Names[i];
        var total=totals[i]=Parallel.Text("—",18,Parallel.Ink,true);
        total.Margin=new(4,0,4,0);total.VerticalAlignment=VerticalAlignment.Center;
        var chart=charts[i]=new Grid{Height=15,ClipToBounds=true,VerticalAlignment=VerticalAlignment.Center,
            ToolTip=Names[i]+" · "+Ui.Pick("Последние 60 измерений · %","Last 60 samples · %")};
        var fill=fills[i]=new Polygon{Opacity=.10,Fill=ink};
        var trace=traces[i]=new Polyline{StrokeThickness=1.1,StrokeLineJoin=PenLineJoin.Round,Stroke=ink};
        chart.Children.Add(fill);chart.Children.Add(trace);chart.SizeChanged+=(_,_)=>Render();
    }
    Grid ParallelMetricLine(int i)
    {
        var lane=new Grid();
        lane.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});lane.ColumnDefinitions.Add(new ColumnDefinition());
        var badge=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        badge.Children.Add(metricGauge[i]!);badge.Children.Add(totals[i]);
        var label=Parallel.Text(Names[i],10.5,Parallel.Muted);label.Margin=new(0,0,6,0);label.VerticalAlignment=VerticalAlignment.Center;badge.Children.Add(label);
        lane.Children.Add(badge);SetColumn(charts[i],1);lane.Children.Add(charts[i]);return lane;
    }

    static FrameworkElement NetworkLane(string arrow,TextBlock reading,UniformGrid graph,Brush ink,string label)
    {
        var lane=new Grid{Margin=new(0,0,8,0)};
        lane.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        lane.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        lane.ColumnDefinitions.Add(new ColumnDefinition());
        var glyph=Parallel.Text(arrow,13,ink,true);glyph.VerticalAlignment=VerticalAlignment.Center;glyph.Margin=new(0,0,5,0);
        lane.Children.Add(glyph);
        reading.VerticalAlignment=VerticalAlignment.Center;reading.Margin=new(0,0,6,0);SetColumn(reading,1);lane.Children.Add(reading);
        graph.Height=14;graph.VerticalAlignment=VerticalAlignment.Center;
        graph.ToolTip=label+" · "+Ui.Pick("Последние 16 измерений","Last 16 samples");
        SetColumn(graph,2);lane.Children.Add(graph);return lane;
    }

    void UpdateParallelDetails(MonitorDetails.Snapshot snapshot,bool knownVram)
    {
        memory.Text=CompactPair(snapshot.UsedRam,snapshot.TotalRam);memory.ToolTip=Ui.Pick("Физическая память: ","Physical memory: ")+memory.Text;
        vram.Text=snapshot.Vram is null?"—":knownVram?CompactPair(snapshot.Vram,snapshot.VramTotal):Ui.Pick("занято ","used ")+ProcessBytes(snapshot.Vram.Value);
        vram.ToolTip=Ui.Pick("Выделенная видеопамять по данным драйвера: ","Dedicated adapter video memory as reported by the driver: ")+vram.Text;
        // An empty track with a dash means unknown, while genuine 0 retains
        // its reported numeric capacity and zero fill.
        vramBar.Visibility=Visibility.Visible;
        var diskPair=CompactPair(snapshot.DiskUsed,snapshot.DiskTotal);
        disk.Text=snapshot.DiskUsed is long used&&snapshot.DiskTotal is long total&&total>0&&used>=0&&used<=total
            ?$"{Math.Round(100d*used/total):0}% · {diskPair}":diskPair;
        disk.ToolTip=Ui.Pick("Системный диск: ","System drive: ")+diskPair;
        downloadReading.Text=ParallelRate(snapshot.Download);uploadReading.Text=ParallelRate(snapshot.Upload);
        AutomationProperties.SetName(downloadReading,Ui.Pick("Загрузка: ","Download: ")+downloadReading.Text);
        AutomationProperties.SetName(uploadReading,Ui.Pick("Отдача: ","Upload: ")+uploadReading.Text);
        coreTitle.Text=snapshot.Cores.Length>0?Ui.Pick($"{snapshot.Cores.Length} лог. процессоров",$"{snapshot.Cores.Length} logical processors"):
            Ui.Pick("Логические процессоры","Logical processors");
    }

    static string CompactPair(double? used,double? total)
    {
        if(used==null&&total==null)return "—";
        double scale=Math.Max(used??0,total??0)>=1073741824?1073741824:1048576;
        string unit=scale==1073741824?"GB":"MB";
        var culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
        string Number(double? x)=>x is double n&&double.IsFinite(n)&&n>=0?(n/scale).ToString("0.#",culture):"—";
        return Number(used)+" / "+Number(total)+" "+unit;
    }
    static string ParallelRate(double? value)
    {
        if(value is not double n||!double.IsFinite(n)||n<0)return "—";
        var culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
        return n>=1048576?(n/1048576).ToString("0.#",culture)+" MB/s":(n/1024).ToString("0",culture)+" KB/s";
    }
    static void PaintNetwork(UniformGrid host,double?[] samples,double scale,Brush ink)
    {
        if(host.Children.Count!=1||host.Children[0] is not NetworkSpark trace)
        {host.Children.Clear();trace=new NetworkSpark();host.Children.Add(trace);}
        trace.Update(samples,scale,ink);
    }

    // Render the actual shared 16-sample IO history in the measured viewport.
    // Unknown points break the trace instead of drawing false zero samples.
    sealed class NetworkSpark : FrameworkElement
    {
        double?[] values=[];double scale=1;Brush ink=Brushes.White;
        internal void Update(double?[] samples,double maximum,Brush color)
        {values=samples;scale=Math.Max(1,maximum);ink=color;InvalidateVisual();}
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if(ActualWidth<=0||ActualHeight<=1)return;
            var pen=new Pen(ink,.9){LineJoin=PenLineJoin.Round};pen.Freeze();
            Point? previous=null;
            for(int i=0;i<values.Length;i++)
            {
                if(values[i] is not double v||!double.IsFinite(v)||v<0){previous=null;continue;}
                var point=new Point((16-values.Length+i)*ActualWidth/15,ActualHeight-1-Math.Clamp(v/scale,0,1)*(ActualHeight-2));
                if(previous is {} prior)dc.DrawLine(pen,prior,point);
                else dc.DrawEllipse(ink,null,point,.6,.6);
                previous=point;
            }
        }
    }
}
