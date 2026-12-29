using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Integration;
using WinNotch.Settings;

namespace WinNotch.Widgets;

// Two real Codex quota horizons share a compact glyph. Missing and zero have
// different markings; only known values participate in the displayed minimum.
internal sealed class QuotaPair : StackPanel
{
    readonly bool side;
    readonly TextBlock name=Parallel.Text("Codex",10.5,Parallel.Muted);
    readonly TextBlock value=Parallel.Text("",11.5,Parallel.Ink,true);
    readonly Border[] fill=new Border[2];
    readonly TextBlock[] missing=new TextBlock[2];
    CollapsedDensity density;
    int? minimum;
    internal CollapsedDensity Density
    {
        get=>density;
        set{density=value;RenderLabels();}
    }
    internal QuotaPair(bool side)
    {
        this.side=side;Orientation=side?Orientation.Vertical:Orientation.Horizontal;
        VerticalAlignment=VerticalAlignment.Center;HorizontalAlignment=HorizontalAlignment.Center;
        var bars=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Background=Brushes.Transparent};
        for(int i=0;i<2;i++)
        {
            var cell=new Grid{Width=4,Height=12,Margin=new(i==0?0:3,0,0,0)};
            cell.Children.Add(new Border{CornerRadius=new(2),Background=Parallel.Track});
            fill[i]=new Border{CornerRadius=new(2),VerticalAlignment=VerticalAlignment.Bottom,Height=0,Background=Parallel.Codex};cell.Children.Add(fill[i]);
            missing[i]=Parallel.Text("·",9,Parallel.Subtle);missing[i].VerticalAlignment=VerticalAlignment.Center;missing[i].HorizontalAlignment=HorizontalAlignment.Center;
            cell.Children.Add(missing[i]);bars.Children.Add(cell);
        }
        Children.Add(bars);Children.Add(name);Children.Add(value);
        foreach(var label in new[]{name,value})
        {
            label.HorizontalAlignment=HorizontalAlignment.Center;label.VerticalAlignment=VerticalAlignment.Center;
            label.Margin=side?new(0):new(3,0,0,0);
        }
        RenderLabels();
    }
    void RenderLabels()
    {
        name.Visibility=density==CollapsedDensity.Detailed?Visibility.Visible:Visibility.Collapsed;
        value.Visibility=density!=CollapsedDensity.Compact?Visibility.Visible:Visibility.Collapsed;
        value.Text=minimum is int actual?$"{actual}%":"–";
        value.Foreground=minimum<=15?Parallel.Warning:Parallel.Ink;
    }
    internal void Update(CodexLimits.Window[] windows,bool stale)
    {
        var horizons=new[]{windows.FirstOrDefault(w=>w.Minutes==300),windows.FirstOrDefault(w=>w.Minutes==10080)};
        minimum=horizons.OfType<CodexLimits.Window>().Select(w=>(int?)w.Remaining).Min();
        var hints=new string[2];
        for(int i=0;i<2;i++)
        {
            var window=horizons[i]; string label=i==0?Ui.Pick("5 ч","5-hour"):Ui.Pick("Неделя","Weekly");
            int? remaining=window?.Remaining;
            fill[i].Height=remaining is int n ? 12*Math.Clamp(n,0,100)/100d : 0;
            fill[i].Background=remaining<=15?Parallel.Warning:Parallel.Codex;
            missing[i].Visibility=window==null?Visibility.Visible:Visibility.Collapsed;
            hints[i]=label+" · "+(remaining is int actual?$"{actual}%":Ui.Pick("нет данных","no data"))+
                (window?.Reset is {} at?" · "+at.ToLocalTime().ToString("dd.MM HH:mm"):"");
        }
        string hint="Codex · "+string.Join(" / ",hints)+(stale?Ui.Pick(" · устарело"," · stale"):"");
        ToolTip=hint;AutomationProperties.SetName(this,hint);RenderLabels();
    }
}
