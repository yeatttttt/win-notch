using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Settings;
using WinNotch.Integration;

namespace WinNotch.Widgets;

// Presentation only. LiveData owns native collection and the admitted demand.
// A stable, single row consumes only the selected real metric fields.
internal sealed class GameStrip : StackPanel, IDisposable
{
    const double BasicWidth=76,VramWidth=112,ClockWidth=90,BatteryWidth=76;
    static readonly Brush LabelInk=Oled.BrushFrom("#B1B2B7"),DividerInk=Oled.BrushFrom("#35353A"),VramInk=Oled.BrushFrom("#B9A2F0");
    sealed record Cell(Grid View,TextBlock Label,TextBlock Value,Border Divider);
    readonly Dictionary<GameMetrics,Cell> cells=[];
    GameMetrics metrics;
    double stripWidth;
    string lastBattery="—";
    internal double StripWidth=>stripWidth;
    internal string BatteryReading=>lastBattery;
    internal event Action? LayoutChanged;

    internal GameStrip()
    {
        Orientation=Orientation.Horizontal;HorizontalAlignment=HorizontalAlignment.Center;VerticalAlignment=VerticalAlignment.Center;
        Height=30;Width=0;IsHitTestVisible=false;Focusable=false;
        UseLayoutRounding=true;
    }

    internal void Run(GameMetrics requested)
    {
        requested&=GameMetrics.All;if(metrics==requested)return;
        metrics=requested;Children.Clear();cells.Clear();lastBattery="—";
        Add(GameMetrics.Cpu,"CPU",Parallel.Cpu,BasicWidth);
        Add(GameMetrics.Gpu,"GPU",Parallel.Gpu,BasicWidth);
        Add(GameMetrics.Ram,"RAM",Parallel.Ram,BasicWidth);
        Add(GameMetrics.Vram,"VRAM",VramInk,VramWidth);
        Add(GameMetrics.Clock,Ui.Pick("CPU ГГц","CPU GHz"),Parallel.Muted,ClockWidth);
        // Battery is a genuine low-charge badge, never a healthy/unknown cell.
        FinishLayout();
    }

    void Add(GameMetrics metric,string name,Brush signal,double width)
    {
        if(!metrics.HasFlag(metric)||cells.ContainsKey(metric))return;
        var rail=new Border{Width=2,Height=11,CornerRadius=new CornerRadius(1),Background=signal,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,4,0)};
        var label=Parallel.Text(name,10.5,LabelInk);label.VerticalAlignment=VerticalAlignment.Center;label.Margin=new(0,0,4,0);
        var value=Parallel.Text("—",metric==GameMetrics.Vram?11.5:12,Parallel.Muted,true);value.VerticalAlignment=VerticalAlignment.Center;
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(2,0,2,0)};
        row.Children.Add(rail);row.Children.Add(label);row.Children.Add(value);
        var divider=new Border{Width=1,Height=16,Background=DividerInk,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        var cell=new Grid{Width=width,Height=30,Tag=metric,ClipToBounds=true,IsHitTestVisible=false,Focusable=false};cell.Children.Add(row);cell.Children.Add(divider);
        AutomationProperties.SetName(cell,name+" —");cells.Add(metric,new(cell,label,value,divider));Children.Add(cell);
    }

    void FinishLayout()
    {
        var last=Children.Count>0?Children[Children.Count-1]:null;
        foreach(var cell in cells.Values)cell.Divider.Visibility=ReferenceEquals(cell.View,last)?Visibility.Collapsed:Visibility.Visible;
        double next=cells.Values.Sum(x=>x.View.Width);Width=next;
        if(next==stripWidth)return;stripWidth=next;LayoutChanged?.Invoke();
    }

    static string Percent(double? value)=>value is double n&&double.IsFinite(n)&&n>=0&&n<=100?$"{n:0}%":"—";
    static CultureInfo Culture=>CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
    static string Vram(VideoMemory.Usage value)
    {
        if(value.Used is not ulong used||value.Total is not ulong total||total==0||used>total)return "—";
        const double gib=1024d*1024*1024,mib=1024d*1024,kib=1024d;
        double scale=total>=gib?gib:total>=mib?mib:total>=kib?kib:1;
        string unit=scale==gib?Ui.Pick(" ГиБ"," GiB"):scale==mib?Ui.Pick(" МиБ"," MiB"):scale==kib?Ui.Pick(" КиБ"," KiB"):Ui.Pick(" Б"," B");
        string Format(ulong amount)=>amount>0&&amount/scale<.05?"<"+.1.ToString("0.#",Culture):(amount/scale).ToString("0.#",Culture);
        return Format(used)+"/"+Format(total)+unit;
    }

    internal void Render(GameOverlaySnapshot snapshot)
    {
        // Obsolete or demand-off input immediately clears values. Unavailable
        // numeric values are never presented as zero or an inferred average.
        if(snapshot.Metrics!=metrics)snapshot=new(metrics,default,default,null,false);
        var load=snapshot.Load;
        Set(GameMetrics.Cpu,Percent(load.Cpu));Set(GameMetrics.Gpu,Percent(load.Gpu));Set(GameMetrics.Ram,Percent(load.Ram));
        Set(GameMetrics.Vram,Vram(snapshot.VerifiedVram));
        Set(GameMetrics.Clock,load.Mhz is uint mhz&&mhz>0?(mhz/1000d).ToString("0.00",Culture):"—");
        if(metrics.HasFlag(GameMetrics.Battery)&&snapshot.BatteryKnown&&snapshot.LowBattery is {} low&&low.Level is >=0 and <100)
        {
            Add(GameMetrics.Battery,Ui.Pick("АКБ","BAT"),Parallel.Danger,BatteryWidth);
            lastBattery=$"{low.Level}%";
            Set(GameMetrics.Battery,lastBattery,Parallel.Danger,Ui.Pick("Низкий заряд","Low battery")+" · "+low.Name+" · "+lastBattery);
        }
        else
        {
            lastBattery="—";
            if(cells.Remove(GameMetrics.Battery,out var old))Children.Remove(old.View);
        }
        FinishLayout();
    }
    void Set(GameMetrics metric,string value,Brush? signal=null,string? accessible=null)
    {
        if(!cells.TryGetValue(metric,out var cell))return;
        if(cell.Value.Text!=value)cell.Value.Text=value;
        cell.Value.Foreground=value=="—"?Parallel.Muted:signal??Parallel.Ink;
        string name=accessible??cell.Label.Text+" "+value;
        if(AutomationProperties.GetName(cell.View)!=name)AutomationProperties.SetName(cell.View,name);
    }
    public void Dispose()=>Run(GameMetrics.None);
}
