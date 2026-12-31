using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Shapes;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed partial class PerformancePage : Grid
{
    static readonly string[] Names=["CPU","GPU","RAM"];
    static readonly string[] ColorKeys=["LinearCpu","LinearGpu","LinearRam"];
    readonly bool impulse,parallel;
    readonly Gauge?[] metricGauge=new Gauge?[3];
    internal bool IsParallel=>parallel;
    static readonly ControlTemplate ProcessRowTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RadioButton">
          <Border x:Name="Row" Background="{TemplateBinding Background}" CornerRadius="5"
             BorderThickness="1" BorderBrush="Transparent">
            <ContentPresenter HorizontalAlignment="Stretch" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Row" Property="Background" Value="{DynamicResource LinearHover}"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Row" Property="Background" Value="{DynamicResource LinearPressed}"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Row" Property="BorderBrush" Value="{DynamicResource LinearFocus}"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    readonly Grid[] charts=new Grid[3];
    readonly Polyline[] traces=new Polyline[3];
    readonly Polygon[] fills=new Polygon[3];
    readonly UniformGrid netRx=new(){Rows=1},netTx=new(){Rows=1};
    readonly TextBlock[] totals=new TextBlock[3];
    readonly LiveData data;
    readonly StackPanel cores=new(), apps=new();
    readonly TextBlock vram=Oled.Label("—","LinearBody");
    readonly TextBlock memory=Oled.Label("—","LinearBody"), disk=Oled.Label("—","LinearBody"), network=Oled.Label("↓ —     ↑ —","LinearBody");
    readonly Grid memoryBar=new(), diskBar=new(), vramBar=new();
    readonly Grid panes;
    readonly StackPanel left;
    readonly DockPanel right,chartStatus;
    readonly Border divider;
    readonly ScrollViewer leftPane,appsPane;
    readonly ScrollViewer? outerPane;
    readonly TextBlock chartHint,coreTitle,diskTitle;
    internal bool Stacked { get; private set; }
    internal ScrollViewer? ResponsiveScroll=>outerPane;
    internal static bool NeedsStack(double width)=>double.IsFinite(width)&&width<480;

    MonitorDetails.Snapshot? detail;
    bool subscribed,sortMemory;
    readonly TextBlock freshness=Oled.Label("—","LinearCaption"),
        processFreshness=Oled.Label("—","LinearCaption"), selection=Oled.Label("—","LinearCaption");
    readonly Button cpuSort=new(){Content="CPU",Tag="cpu-sort",MinWidth=42,Padding=new(4,2,4,2)},
        ramSort=new(){Content="RAM",Tag="ram-sort",MinWidth=42,Padding=new(4,2,4,2)};
    string? selectedApp;
    sealed record AppRow(RadioButton Button,TextBlock Cpu,TextBlock Ram);
    readonly Dictionary<string,AppRow> appRows=new(StringComparer.OrdinalIgnoreCase);
    bool reorderQueued, synchronizingSelection;
    void QueueAppReorder()
    {
        if(reorderQueued)return;
        reorderQueued=true;
        Dispatcher.BeginInvoke(()=>
        {
            reorderQueued=false;
            RenderApps();
        },System.Windows.Threading.DispatcherPriority.Background);
    }
    internal bool SortMemory=>sortMemory;
    internal string? SelectedApp=>selectedApp;
    internal string FreshnessText=>freshness.Text;
    internal string ProcessFreshnessText=>processFreshness.Text;
    internal string SelectionText=>selection.Text;
    internal static string DescribeFreshness(DateTimeOffset? received,DateTimeOffset now,int staleAfter,bool collecting)
    {
        if(received==null)return collecting?Ui.Pick("Ожидание…","Waiting…"):Ui.Pick("Нет данных","No data");
        var age=Math.Max(0,(int)(now-received.Value).TotalSeconds);
        if(age>staleAfter)return Ui.Pick($"Устарело · {age} с",$"Stale · {age}s");
        var time=received.Value.ToLocalTime().ToString("HH:mm:ss");
        return Ui.Pick($"Обновлено · {time}",$"Updated · {time}");
    }
    void RefreshFreshness()
    {
        var now=DateTimeOffset.Now;
        freshness.Text=DescribeFreshness(data.MetricsUpdatedAt,now,4,subscribed);
        freshness.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        freshness.ToolTip=Ui.Pick("CPU/GPU/RAM: ","CPU/GPU/RAM: ")+freshness.Text+Environment.NewLine+Ui.Pick("Ядра, сеть и память: ","Cores, network and memory: ")+DescribeFreshness(data.MonitorUpdatedAt,now,6,subscribed);
        if(data.MetricsUpdatedAt is {} metric && (now-metric).TotalSeconds<=4 &&
            (data.Load.Cpu.HasValue||data.Load.Gpu.HasValue||data.Load.Ram.HasValue))
            freshness.SetResourceReference(TextBlock.ForegroundProperty,"LinearPositive");
        if(data.MetricsUpdatedAt!=null && !data.Load.Cpu.HasValue&&!data.Load.Gpu.HasValue&&!data.Load.Ram.HasValue)
            freshness.Text=Ui.Pick("Нет данных датчиков","Sensors unavailable");
        processFreshness.Text=DescribeFreshness(detail?.ProcessesAt,now,6,subscribed);
        if(detail?.ProcessesAt!=null && detail.Apps.Length>0 && detail.Apps.All(a=>a.Cpu==null))
            processFreshness.Text+=Ui.Pick(" · CPU: замер"," · CPU: sampling");
    }
    internal string CpuLabel=>totals[0].Text;
    internal int CpuPointCount=>Consecutive(data.PerformanceHistory,0);
    internal int GraphCount=>traces.Length;
    internal int PointCount(int metric)=>traces[metric].Points.Count;
    internal string MetricValue(int metric)=>totals[metric].Text;
    internal int NetworkPointCount=>data.MonitorHistory.Count;
    internal int CoreCount=>detail?.Cores.Length??0;

    internal PerformancePage(LiveData source,bool responsive=false,bool impulse=false,bool parallel=false,Action? openFlightRecorder=null)
    {
        data=source;
        this.impulse=impulse;this.parallel=parallel;
        if(parallel){Parallel.ApplySystem(Resources);TextElement.SetFontFamily(this,Parallel.Font);}
        Margin=parallel?new(0):new(4,4,4,4);
        // Keep the accepted side-by-side layout, including its legacy scrolls.
        // Section-first alone may use one outer viewport on a narrow display.
        panes=responsive?new Grid():this;
        panes.ColumnDefinitions.Add(new(){Width=new(3,GridUnitType.Star)});
        panes.ColumnDefinitions.Add(new(){Width=new(2,GridUnitType.Star)});
        if(responsive)
        {
            panes.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
            panes.RowDefinitions.Add(new(){Height=new(0)});
            outerPane=Oled.Scroll(panes);
            outerPane.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
            Children.Add(outerPane);
        }
        left=new StackPanel{Margin=new(0,0,10,0)};
        leftPane=Oled.Scroll(left);panes.Children.Add(leftPane);
        if(parallel)
        {
            (chartStatus,chartHint,coreTitle,diskTitle)=BuildParallelMetrics();
            // No default production entry; only a detached proof may inject this action.
            if(openFlightRecorder!=null)
            {
                var entry=new Button{Content=Ui.Pick("Бортовой журнал","Flight Recorder"),Tag="flight-recorder-proof-route",MinHeight=28,Margin=new(0,4,0,2)};
                System.Windows.Automation.AutomationProperties.SetName(entry,(string)entry.Content);entry.Click+=(_,_)=>openFlightRecorder();left.Children.Insert(0,entry);
            }
        }
        else
        {
            var metrics=new UniformGrid{Columns=3,Margin=new(0,0,0,5)};
            foreach(var i in new[]{0,2,1})
            {
                var group=new StackPanel{Margin=new(i==0?0:4,0,i==1?0:4,0)};
                var line=new DockPanel();
                var value=totals[i]=Oled.Label("—","LinearValue");
                value.SetResourceReference(TextBlock.ForegroundProperty,ColorKeys[i]);
                DockPanel.SetDock(value,Dock.Right);line.Children.Add(value);
                var label=Oled.Label(Names[i],"LinearCaption");label.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(label);
                group.Children.Add(line);
                var chart=charts[i]=new Grid{Height=34,ClipToBounds=true,Margin=new(0,2,0,0)};
                chart.SetResourceReference(Panel.BackgroundProperty,"LinearMetricSurface");
                for(int j=0;j<2;j++)chart.RowDefinitions.Add(new());
                for(int j=0;j<2;j++){var rule=new Border{BorderThickness=new(0,0,0,1)};rule.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");SetRow(rule,j);chart.Children.Add(rule);}
                var fill=fills[i]=new Polygon{Opacity=.12};fill.SetResourceReference(Shape.FillProperty,ColorKeys[i]);
                var trace=traces[i]=new Polyline{StrokeThickness=1.35,StrokeLineJoin=PenLineJoin.Round};trace.SetResourceReference(Shape.StrokeProperty,ColorKeys[i]);
                SetRowSpan(fill,2);SetRowSpan(trace,2);chart.Children.Add(fill);chart.Children.Add(trace);
                chart.SizeChanged+=(_,_)=>Render();group.Children.Add(chart);
                metrics.Children.Add(group);
            }
            left.Children.Add(metrics);
            chartStatus=new DockPanel{Margin=new(0,0,0,1)};
            freshness.ToolTip=Ui.Pick("Возраст последнего показателя CPU/GPU/RAM","Age of the latest CPU/GPU/RAM sample");
            DockPanel.SetDock(freshness,Dock.Left);chartStatus.Children.Add(freshness);
            chartHint=Oled.Label(Ui.Pick("Последние 60 измерений · %","Last 60 samples · %"),"LinearCaption");
            chartHint.HorizontalAlignment=HorizontalAlignment.Right;chartStatus.Children.Add(chartHint);left.Children.Add(chartStatus);
            coreTitle=Oled.Label(Ui.Pick("Логические процессоры · 0–100%","Logical processors · 0–100%"),"LinearCaption");coreTitle.Margin=new(0,5,0,3);left.Children.Add(coreTitle);
            left.Children.Add(cores);
            AddMeter(left,"RAM",memory,memoryBar);
            diskTitle=AddMeter(left,Ui.Pick("Системный диск · ёмкость","System drive · capacity"),disk,diskBar);
            diskTitle.ToolTip=diskTitle.Text;
            AddMeter(left,"VRAM",vram,vramBar);
            vramBar.Visibility=Visibility.Collapsed;
            vram.ToolTip=Ui.Pick("Выделенная видеопамять адаптеров по данным драйвера","Dedicated adapter video memory as reported by the driver");
            var netHead=Oled.Label(Ui.Pick("Сеть","Network"),"LinearCaption");netHead.VerticalAlignment=VerticalAlignment.Center;
            var netLine=new DockPanel{Margin=new(0,3,0,0)};DockPanel.SetDock(netHead,Dock.Left);netHead.Margin=new(0,0,8,0);netLine.Children.Add(netHead);network.HorizontalAlignment=HorizontalAlignment.Right;netLine.Children.Add(network);left.Children.Add(netLine);
            var traffic=new UniformGrid{Columns=2,Margin=new(0,2,0,0)};
            netRx.Height=11;netTx.Height=11;netRx.ToolTip=Ui.Pick("Приём · последние 16 измерений","Download · last 16 samples");netTx.ToolTip=Ui.Pick("Передача · последние 16 измерений","Upload · last 16 samples");netRx.Margin=new(0,0,6,0);traffic.Children.Add(netRx);traffic.Children.Add(netTx);left.Children.Add(traffic);
        }
        right=new DockPanel{Margin=new(8,0,0,0)};
        divider=new Border{Child=right,BorderThickness=new(1,0,0,0)};divider.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");SetColumn(divider,1);panes.Children.Add(divider);
        var top=new DockPanel{Margin=parallel?new(0,0,0,2):new(0,0,0,6)};
        if(parallel){top.Height=24;foreach(var b in new[]{cpuSort,ramSort}){b.MinWidth=36;b.Height=22;b.BorderThickness=new(0);b.FontSize=10.5;}}
        var sort=new StackPanel{Orientation=Orientation.Horizontal};
        cpuSort.ToolTip=Ui.Pick("Сортировать по загрузке CPU","Sort by CPU usage");
        ramSort.ToolTip=Ui.Pick("Сортировать по рабочей памяти","Sort by summed working set");
        cpuSort.Margin=new(0,0,3,0);
        cpuSort.Click+=(_,_)=>SelectSort(false);
        ramSort.Click+=(_,_)=>SelectSort(true);
        sort.Children.Add(cpuSort);sort.Children.Add(ramSort);
        DockPanel.SetDock(sort,Dock.Right);top.Children.Add(sort);
        SelectSort(false);
        var appTitle=Oled.Label(parallel?Ui.Pick("Процессы","Top processes"):Ui.Pick("Приложения","Apps"),parallel?"LinearCaption":"LinearTitle");appTitle.VerticalAlignment=VerticalAlignment.Center;top.Children.Add(appTitle);
        DockPanel.SetDock(top,Dock.Top);right.Children.Add(top);
        if(parallel)
        {
            // One compact footer retains collection age and selected-process
            // details (full text accessible via tooltip), without spending two
            // lines above/below a seven-row list.
            var statusFooter=new DockPanel{Height=16,Margin=new(0,2,0,0)};
            processFreshness.ToolTip=Ui.Pick("Возраст списка процессов","Age of the process list");
            processFreshness.TextTrimming=TextTrimming.CharacterEllipsis;processFreshness.Margin=new(0,0,8,0);
            DockPanel.SetDock(processFreshness,Dock.Left);statusFooter.Children.Add(processFreshness);
            selection.TextTrimming=TextTrimming.CharacterEllipsis;selection.TextWrapping=TextWrapping.NoWrap;statusFooter.Children.Add(selection);
            DockPanel.SetDock(statusFooter,Dock.Bottom);right.Children.Add(statusFooter);
            apps.MouseLeave+=(_,_)=>QueueAppReorder();
        }
        else
        {
            var labels=Oled.Label(Ui.Pick("Процесс · CPU / рабочий набор","Process · CPU / working set"),"LinearCaption");DockPanel.SetDock(labels,Dock.Top);right.Children.Add(labels);
            processFreshness.Margin=new(0,3,0,2);processFreshness.ToolTip=Ui.Pick("Возраст списка процессов","Age of the process list");
            DockPanel.SetDock(processFreshness,Dock.Top);right.Children.Add(processFreshness);
            selection.Margin=new(0,5,0,2);selection.TextWrapping=TextWrapping.Wrap;selection.Height=30;
            selection.TextTrimming=TextTrimming.CharacterEllipsis;
            apps.MouseLeave+=(_,_)=>QueueAppReorder();
            selection.ToolTip=Ui.Pick("Информация без изменения процессов","Read-only process information");
            DockPanel.SetDock(selection,Dock.Bottom);right.Children.Add(selection);
        }
        appsPane=Oled.Scroll(apps);right.Children.Add(appsPane);
        Loaded+=(_,_)=>Subscribe();
        Unloaded+=(_,_)=>Stop();
        IsVisibleChanged+=(_,_)=>Subscribe();
        Render();
        RestoreDetails();
        void Subscribe()
        {
            if(!IsLoaded||!IsVisible){Stop();return;}
            if(subscribed)return;
            subscribed=true;data.MetricsChanged+=Render;data.MonitorChanged+=RestoreDetails;data.Changed+=RefreshFreshness;
            data.SetMonitorVisible(true);Render();RestoreDetails();
        }
        void Stop(){if(subscribed){subscribed=false;data.MetricsChanged-=Render;data.MonitorChanged-=RestoreDetails;data.Changed-=RefreshFreshness;data.SetMonitorVisible(false);}}
        TextBlock AddMeter(StackPanel parent,string title,TextBlock value,Grid bar)
        {
            var line=new DockPanel{Margin=new(0,5,0,2)};
            DockPanel.SetDock(value,Dock.Right);line.Children.Add(value);
            var titleLabel=Oled.Label(title,"LinearCaption");titleLabel.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(titleLabel);
            parent.Children.Add(line);bar.Height=5;parent.Children.Add(bar);
            return titleLabel;
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if(outerPane!=null)
        {
            bool narrow=NeedsStack(constraint.Width);
            if(narrow!=Stacked)
            {
                Stacked=narrow;
                // In the stacked layout one real scroll surface owns both
                // sections, so process selection/sorting stays reachable.
                panes.ColumnDefinitions[0].Width=new(narrow?1:3,GridUnitType.Star);
                panes.ColumnDefinitions[1].Width=narrow?new(0):new(2,GridUnitType.Star);
                panes.RowDefinitions[0].Height=narrow?GridLength.Auto:new(1,GridUnitType.Star);
                panes.RowDefinitions[1].Height=narrow?GridLength.Auto:new(0);
                SetColumn(divider,narrow?0:1);SetRow(divider,narrow?1:0);
                divider.BorderThickness=narrow?new(0,1,0,0):new(1,0,0,0);
                divider.Margin=narrow?new(0,8,0,0):new(0);
                left.Margin=narrow?new(0):new(0,0,10,0);
                right.Margin=narrow?new(0,8,0,0):new(8,0,0,0);
                outerPane.VerticalScrollBarVisibility=narrow?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
                appsPane.VerticalScrollBarVisibility=leftPane.VerticalScrollBarVisibility=narrow?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
                coreTitle.TextWrapping=narrow?TextWrapping.Wrap:TextWrapping.NoWrap;
                if(!parallel)diskTitle.Text=narrow?Ui.Pick("Системный диск","System drive"):Ui.Pick("Системный диск · ёмкость","System drive · capacity");
                if(!narrow)outerPane.ScrollToTop();
            }
            bool tight=narrow&&constraint.Width<330;
            DockPanel.SetDock(freshness,tight?Dock.Top:Dock.Left);
            chartHint.HorizontalAlignment=tight?HorizontalAlignment.Left:HorizontalAlignment.Right;
            if(parallel)coreTitle.HorizontalAlignment=tight?HorizontalAlignment.Left:HorizontalAlignment.Right;
            chartHint.Text=tight?Ui.Pick("60 измерений · %","60 samples · %"):Ui.Pick("Последние 60 измерений · %","Last 60 samples · %");
        }
        return base.MeasureOverride(constraint);
    }

    void RestoreDetails(){if(data.MonitorSnapshot is {} snapshot)ApplyDetails(snapshot);}
    internal void RenderDetails(MonitorDetails.Snapshot snapshot)
    {
        data.RecordMonitor(snapshot);
        if(!subscribed)ApplyDetails(snapshot);
    }
    void ApplyDetails(MonitorDetails.Snapshot snapshot)
    {
        detail=snapshot; RefreshFreshness();
        memory.Text=snapshot.UsedRam is ulong u && snapshot.TotalRam is ulong t?$"{Bytes(u)} / {Bytes(t)}":"—";
        disk.Text=snapshot.DiskUsed is long d && snapshot.DiskTotal is long total?$"{Bytes(d)} / {Bytes(total)}":"—";
        network.Text=$"↓ {Rate(snapshot.Download)}    ↑ {Rate(snapshot.Upload)}";
        vram.Text=FormatVram(snapshot.Vram,snapshot.VramTotal);
        bool knownVram=snapshot.Vram is ulong usedVideo && snapshot.VramTotal is ulong totalVideo && totalVideo>0 && usedVideo<=totalVideo;
        vramBar.Visibility=knownVram?Visibility.Visible:Visibility.Collapsed;
        Bar(vramBar,knownVram?(double?)snapshot.Vram/snapshot.VramTotal:null,ColorKeys[1]);
        if(parallel)UpdateParallelDetails(snapshot,knownVram);
        var rx=data.MonitorHistory.Select(v=>v.Download).ToArray();
        var tx=data.MonitorHistory.Select(v=>v.Upload).ToArray();
        double max=Math.Max(rx.Concat(tx).DefaultIfEmpty().Max(v=>v??0),1024);
        if(parallel){PaintNetwork(netRx,rx,max,Parallel.Cpu);PaintNetwork(netTx,tx,max,Parallel.Ram);}
        else{Traffic(netRx,rx,max,"LinearCpu");Traffic(netTx,tx,max,"LinearPositive");}
        Bar(memoryBar,snapshot.TotalRam>0?(double?)snapshot.UsedRam/snapshot.TotalRam:null,ColorKeys[2]);
        Bar(diskBar,snapshot.DiskTotal>0?(double?)snapshot.DiskUsed/snapshot.DiskTotal:null,"LinearStorage");
        cores.Children.Clear();
        var values=snapshot.Cores;
        if(values.Length==0){cores.Children.Add(Oled.Label(Ui.Pick("Нет данных","Unavailable"),"LinearCaption"));}
        else
        {
            var grid=new UniformGrid{Rows=values.Length>24?2:1,Height=values.Length>24?42:parallel?28:25};
            for(int i=0;i<values.Length;i++)
            {
                double? v=values[i];
                var slot=new Grid{Margin=new(1,0,1,0),ToolTip=v is double pct?$"CPU {i+1}: {pct:0}%":$"CPU {i+1}: —"};
                if(v is > 0)
                {
                    var core=new Border{CornerRadius=new(2),VerticalAlignment=VerticalAlignment.Bottom,Height=Math.Max(1,Math.Clamp(v.Value,0,100)*(values.Length>24?21:parallel?28:25)/100)};
                    core.SetResourceReference(Border.BackgroundProperty,ColorKeys[0]);slot.Children.Add(core);
                }
                grid.Children.Add(slot);
            }
            cores.Children.Add(grid);
        }
        RenderApps();
    }

    internal static string FormatVram(ulong? used,ulong? total) => used is ulong value
        ? total is ulong capacity && capacity>0 && value<=capacity ? $"{Bytes(value)} / {Bytes(capacity)}" : Ui.Pick($"занято {Bytes(value)}",$"used {Bytes(value)}")
        : "—";

    static void Traffic(UniformGrid grid,double?[] samples,double scale,string color)
    {
        grid.Children.Clear();
        for(int i=samples.Length;i<16;i++)grid.Children.Add(new Border());
        foreach(var sample in samples)
        {
            var column=new Grid{Margin=new(0,0,1,0)};
            if(sample.HasValue)
            {
                var rail=new Border{VerticalAlignment=VerticalAlignment.Bottom,Height=1};rail.SetResourceReference(Border.BackgroundProperty,"LinearRail");column.Children.Add(rail);
                if(sample>0){var bar=new Border{Height=Math.Max(1,11*sample.Value/scale),VerticalAlignment=VerticalAlignment.Bottom};bar.SetResourceReference(Border.BackgroundProperty,color);column.Children.Add(bar);}
            }
            grid.Children.Add(column);
        }
    }
    string ProcessNumber(double value,string format)=>value.ToString(format,parallel?System.Globalization.CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"):System.Globalization.CultureInfo.CurrentCulture);
    string ProcessBytes(double value)=>value>=1073741824?ProcessNumber(value/1073741824,"0.0")+" GB":ProcessNumber(value/1048576,"0")+" MB";
    static string Bytes(double v)=>v>=1073741824?$"{v/1073741824:0.0} GB":$"{v/1048576:0} MB";
    static string Rate(double? v)=>v is double n?n>=1048576?$"{n/1048576:0.0} MB/s":$"{n/1024:0} KB/s":"—";
    static void Bar(Grid grid,double? fraction,string hex)
    {
        grid.Children.Clear();grid.ColumnDefinitions.Clear();
        var bg=new Border{CornerRadius=new(2.5)};bg.SetResourceReference(Border.BackgroundProperty,"LinearRail");SetColumnSpan(bg,2);grid.Children.Add(bg);
        if(fraction is not double f)return;
        f=Math.Clamp(f,0,1);
        grid.ColumnDefinitions.Add(new(){Width=new(f,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=new(1-f,GridUnitType.Star)});
        if(f>0){var bar=new Border{CornerRadius=new(2.5)};bar.SetResourceReference(Border.BackgroundProperty,hex);grid.Children.Add(bar);}
    }
    internal void SelectSort(bool memory)
    {
        sortMemory=memory;
        foreach(var button in new[]{cpuSort,ramSort})
        {
            bool active=(button==ramSort)==sortMemory;
            button.SetResourceReference(Control.ForegroundProperty,active?(parallel||impulse?"LinearText":"Accent"):"LinearMuted");
            button.SetResourceReference(Control.BackgroundProperty,active?"LinearPressed":"LinearSurface");
            System.Windows.Automation.AutomationProperties.SetItemStatus(button,active?Ui.Pick("Выбрано","Selected"):"");
        }
        RenderApps();
    }

    internal void SelectApp(string? name)
    {
        selectedApp=name!=null&&detail?.Apps.Any(a=>StringComparer.OrdinalIgnoreCase.Equals(a.Name,name))==true?name:null;
        UpdateSelection();
    }

    AppRow CreateAppRow(string appName)
    {
        // Numeric samples have independent, fixed lanes. The name is the only
        // flexible column: long process names cannot overlap either measurement.
        var row=new Grid{Margin=parallel?new(4,0,4,0):new(4,3,4,3),ClipToBounds=true};
        row.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
        row.ColumnDefinitions.Add(new(){Width=new(50)});
        row.ColumnDefinitions.Add(new(){Width=new(70)});
        var name=Oled.Label(appName,"LinearBody");name.Tag="process-name";
        name.TextTrimming=TextTrimming.CharacterEllipsis;name.TextWrapping=TextWrapping.NoWrap;
        name.VerticalAlignment=VerticalAlignment.Center;name.Margin=parallel?new(16,0,6,0):new(0,0,6,0);name.ToolTip=appName;row.Children.Add(name);
        if(parallel){name.FontSize=11.5;var glyph=Parallel.Text("\uE7C3",10.5,Parallel.Muted);glyph.FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets");glyph.HorizontalAlignment=HorizontalAlignment.Left;glyph.VerticalAlignment=VerticalAlignment.Center;glyph.IsHitTestVisible=false;row.Children.Add(glyph);}
        TextBlock Reading(string key,int column)
        {
            var value=Oled.Label("—","LinearCaption");value.Tag=key;value.TextWrapping=TextWrapping.NoWrap;
            value.TextAlignment=TextAlignment.Center;value.VerticalAlignment=VerticalAlignment.Center;
            Typography.SetNumeralAlignment(value,FontNumeralAlignment.Tabular);
            SetColumn(value,column);row.Children.Add(value);return value;
        }
        var cpu=Reading("process-cpu",1);var ram=Reading("process-ram",2);
        // The global Capsule handler animates all Button clicks; a semantic
        // RadioButton keeps this read-only selection immediate and exclusive.
        var button=new RadioButton{Content=row,Tag=appName,Height=parallel?22:29,Margin=parallel?new(0):new(0,1,1,1),
            ToolTip=Ui.Pick($"Показать данные: {appName}",$"Show details: {appName}"),
            Padding=new(0),Template=ProcessRowTemplate,Cursor=System.Windows.Input.Cursors.Hand,FocusVisualStyle=null};
        System.Windows.Automation.AutomationProperties.SetName(button,appName);
        // Native clicks/Space and UIA SelectionItem.Select all change IsChecked.
        // Click alone is not fired by assistive selection.
        button.Checked+=(_,_)=>{if(!synchronizingSelection)SelectApp(appName);};
        // Wait until WPF has completed release/click/focus dispatch before applying
        // a pending reorder; never remove a captured or keyboard-active control.
        button.LostMouseCapture+=(_,_)=>QueueAppReorder();
        button.PreviewMouseLeftButtonUp+=(_,_)=>QueueAppReorder();
        button.LostKeyboardFocus+=(_,_)=>QueueAppReorder();
        button.PreviewKeyUp+=(_,_)=>QueueAppReorder();
        return new(button,cpu,ram);
    }

    void UpdateSelection()
    {
        var match=detail?.Apps.FirstOrDefault(a=>StringComparer.OrdinalIgnoreCase.Equals(a.Name,selectedApp));
        selection.Text=match==null?(parallel||impulse?Ui.Pick("Выберите процесс","Select a process"):Ui.Pick("Выберите процесс · только просмотр","Select a process · read only")):
            $"{match.Name} · {match.Instances}× · "+(match.Cpu is double pct?$"CPU {ProcessNumber(pct,"0.0")}%":"CPU —")+
            Ui.Pick(" · Раб. набор "," · Working set ")+ProcessBytes(match.Memory);
        selection.ToolTip=selection.Text+Environment.NewLine+Ui.Pick("Сумма рабочих наборов одноимённых процессов; общие страницы могут учитываться несколько раз.",
            "Sum of working sets for matching processes; shared pages may be counted more than once.");
        synchronizingSelection=true;
        try
        {
            foreach(var (key,row) in appRows)
            {
                bool active=match!=null&&StringComparer.OrdinalIgnoreCase.Equals(match.Name,key);
                row.Button.SetCurrentValue(ToggleButton.IsCheckedProperty,active);
                if(parallel&&!active)row.Button.Background=Brushes.Transparent;else row.Button.SetResourceReference(Control.BackgroundProperty,active?"LinearPressed":"LinearSurface");
                System.Windows.Automation.AutomationProperties.SetItemStatus(row.Button,active?Ui.Pick("Выбрано","Selected"):"");
            }
        }
        finally { synchronizingSelection=false; }
    }

    void RenderApps()
    {
        var entries=detail?.Apps??[];
        var rows=sortMemory?entries.OrderByDescending(a=>a.Memory):entries.OrderByDescending(a=>a.Cpu??-1);
        // Protect actual row targets rather than freezing all seven whenever the
        // panel is hovered or one row retains keyboard focus after a click.
        var existing=apps.Children.OfType<RadioButton>().ToArray();
        var ranked=rows.Select(a=>a.Name).ToArray();
        var present=ranked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var anchors=existing.Select((b,i)=>(b,i)).Where(x=>x.b.IsPressed||x.b.IsMouseCaptureWithin||
            (x.b.IsMouseOver||x.b.IsKeyboardFocusWithin)&&present.Contains((string)x.b.Tag))
            .Select(x=>(x.i,(string)x.b.Tag)).ToArray();
        var anchored=anchors.Select(x=>x.Item2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets=RankWithAnchors(ranked,anchors);
        if(targets.Length==0)
        {
            appRows.Clear();apps.Children.Clear();
            apps.Children.Add(Oled.Label(detail?.ProcessesAt!=null?
                Ui.Pick("Нет процессов","No processes available"):Ui.Pick("Ожидание показаний…","Waiting for readings…"),"LinearCaption"));
            UpdateSelection();
            return;
        }
        foreach(var old in appRows.Keys.Where(k=>!targets.Contains(k,StringComparer.OrdinalIgnoreCase)).ToArray())
        {
            apps.Children.Remove(appRows[old].Button);
            appRows.Remove(old);
        }
        if(apps.Children.Count>0 && apps.Children[0] is not RadioButton)apps.Children.Clear();
        for(int i=0;i<targets.Length;i++)
        {
            var key=targets[i];
            if(!appRows.TryGetValue(key,out var row))appRows[key]=row=CreateAppRow(key);
            var position=apps.Children.IndexOf(row.Button);
            if(position!=i)
            {
                if(anchored.Contains(key) && position>=0)
                {
                    // Anchors retain their relative order; move intervening
                    // unprotected siblings, never detach the focused/captured one.
                    while(apps.Children[i]!=row.Button)
                    {
                        var displaced=apps.Children[i];
                        apps.Children.RemoveAt(i);
                        apps.Children.Add(displaced);
                    }
                }
                else
                {
                    if(position>=0)apps.Children.RemoveAt(position);
                    apps.Children.Insert(i,row.Button);
                }
            }
            var entry=entries.FirstOrDefault(a=>StringComparer.OrdinalIgnoreCase.Equals(a.Name,key));
            row.Cpu.Text=entry?.Cpu is double cpu?ProcessNumber(cpu,"0.0")+"%":"—";
            row.Ram.Text=entry==null?"—":ProcessBytes(entry.Memory);
        }
        UpdateSelection();
    }

    // Anchors are supplied in their existing visual order. Keep their slots
    // when possible, compacting only if the actual list has become shorter.
    internal static string[] RankWithAnchors(string[] ranked,(int Slot,string Name)[] anchors)
    {
        if(anchors.Length==0)return ranked.Take(7).ToArray();
        var pinned=anchors.Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rest=ranked.Where(x=>!pinned.Contains(x)).Take(7-anchors.Length).ToArray();
        var result=new string[anchors.Length+rest.Length];
        int boundary=result.Length;
        for(int i=anchors.Length-1;i>=0;i--)
        {
            boundary=Math.Min(anchors[i].Slot,boundary-1);
            result[boundary]=anchors[i].Name;
        }
        int j=0;
        for(int i=0;i<result.Length;i++)result[i]??=rest[j++];
        return result;
    }

    static double? Value(PerformanceSample.Values value,int metric)=>metric switch{0=>value.Cpu,1=>value.Gpu,_=>value.Ram};
    internal void Render()
    {
        RefreshFreshness();
        var history=data.PerformanceHistory;var last=history.Count==0?default:history[^1];
        for(int metric=0;metric<3;metric++)
        {
            totals[metric].Text=Value(last,metric) is double value?$"{value:0}%":"—";
            metricGauge[metric]?.Set(Value(last,metric));
            int count=Consecutive(history,metric);double w=charts[metric].ActualWidth,h=charts[metric].ActualHeight;
            var points=new PointCollection(count);
            for(int i=history.Count-count;i<history.Count;i++){double v=Math.Clamp(Value(history[i],metric)!.Value,0,100);points.Add(new((60-history.Count+i)*w/59,Math.Max(0,h-2)*(1-v/100)+1));}
            var area=new PointCollection();if(points.Count>1){area.Add(new(points[0].X,h));foreach(var point in points)area.Add(point);area.Add(new(points[^1].X,h));}
            points.Freeze();area.Freeze();traces[metric].Points=points;fills[metric].Points=area;
        }
        if(detail==null && cores.Children.Count==0){if(apps.Children.Count==0)RenderApps();cores.Children.Add(Oled.Label(Ui.Pick("Сбор показателей…","Waiting for readings…"),"LinearCaption"));}
    }
    static int Consecutive(IReadOnlyList<PerformanceSample.Values> history,int metric){int count=0;for(int i=history.Count-1;i>=0&&Value(history[i],metric)!=null;i--)count++;return count;}
}
