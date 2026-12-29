using System.Windows.Documents;
using System.Collections.Generic;
using System.Windows.Controls;
using WinNotch.Settings;
using WinNotch.Integration;

namespace WinNotch.Widgets;

// Presentation only: the existing LiveData dispatcher owns every collector.
// This intermediate backend preserves the old geometry until the approved
// compact view is integrated. It cannot start a second PDH/battery poll.
internal sealed class GameStrip : StackPanel, IDisposable
{
    readonly System.Windows.Controls.ToolTip batteryDetails = new();
    string lastBattery = "—";
    string lastBatteryDetails = "";
    internal const double BatteryWidth = 126;
    internal double StripWidth => labels.Count * 90 + (metrics.HasFlag(GameMetrics.Battery) ? BatteryWidth : 0);
    internal string BatteryReading => lastBattery;
    readonly Dictionary<GameMetrics, TextBlock> labels = [];
    GameMetrics metrics;
    TextBlock? batteryValue;

    internal GameStrip()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    internal void Run(GameMetrics requested)
    {
        requested&=GameMetrics.All;
        if(metrics==requested)return;
        BuildCells(requested);
    }

    void BuildCells(GameMetrics requested)
    {
        metrics = requested;
        Children.Clear();labels.Clear();batteryValue=null;
        lastBattery="—";lastBatteryDetails="";
        if(requested==0)return;
        Add(GameMetrics.Cpu,"CPU");Add(GameMetrics.Gpu,"GPU");Add(GameMetrics.Ram,"RAM");Add(GameMetrics.Vram,"VRAM");
        Add(GameMetrics.Clock,Ui.Pick("CPU · ГГц","CPU · GHz"));
        if(requested.HasFlag(GameMetrics.Battery))
        {
            var value=new TextBlock{Text=lastBattery,FontSize=17,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
            value.SetResourceReference(TextBlock.ForegroundProperty,"Accent");batteryDetails.Content=lastBatteryDetails;
            var cell=new StackPanel{Width=BatteryWidth-5,Margin=new(5,0,0,0),ToolTip=batteryDetails,Background=Brushes.Transparent};
            cell.Children.Add(new TextBlock{Text=Ui.Pick("НИЗКИЙ ЗАРЯД","LOW BATTERY"),FontSize=10});
            cell.Children.Add(value);batteryValue=value;Children.Add(cell);
        }
    }

    internal void Render(GameOverlaySnapshot snapshot)
    {
        // Demand-off or obsolete request clears values, not the current
        // geometry of an already fading overlay. No data-driven new collector.
        if(snapshot.Metrics!=metrics)snapshot=new(metrics,default,default,null,false);
        var data=snapshot.Load;
        Set(GameMetrics.Cpu,data.Cpu is double cpu?$"{cpu:0}%":"—");
        Set(GameMetrics.Gpu,data.Gpu is double gpu?$"{gpu:0}%":"—");
        Set(GameMetrics.Ram,data.Ram is double ram?$"{ram:0}%":"—");
        Set(GameMetrics.Clock,data.Mhz is uint mhz?$"{mhz/1000.0:0.00}":"—");
        var vram=snapshot.VerifiedVram;
        Set(GameMetrics.Vram,vram.Used is ulong used&&vram.Total is ulong total&&total>0&&used<=total?$"{100d*used/total:0}%":"—");
        lastBattery=snapshot.LowBattery is {} low?$"{low.Level}%":"—";
        lastBatteryDetails=snapshot.LowBattery is {} device?$"{device.Name} · {device.Level}%":"";
        if(batteryValue!=null){batteryValue.Text=lastBattery;batteryDetails.Content=lastBatteryDetails;}
    }

    void Add(GameMetrics metric,string name)
    {
        if(!metrics.HasFlag(metric))return;
        var value=new TextBlock{Text="—",FontSize=19,FontWeight=FontWeights.SemiBold};
        Typography.SetNumeralAlignment(value,FontNumeralAlignment.Tabular);
        value.SetResourceReference(TextBlock.ForegroundProperty,"Accent");labels[metric]=value;
        var cell=new StackPanel{Width=85,Margin=new(5,0,0,0)};
        cell.Children.Add(new TextBlock{Text=name,FontSize=10,Foreground=Brushes.White});cell.Children.Add(value);Children.Add(cell);
    }
    void Set(GameMetrics metric,string value){if(labels.TryGetValue(metric,out var label))label.Text=value;}
    public void Dispose()=>Run(GameMetrics.None);
}
