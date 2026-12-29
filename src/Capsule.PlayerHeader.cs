using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Widgets;
using Parallel = WinNotch.Widgets.Parallel;

namespace WinNotch;

public partial class Capsule
{
    Button? compactOverflow;
    CompactTab[] playerOverflowTabs=[];

    void BuildPlayerOverflow()
    {
        if(compactOverflow?.ContextMenu is { } old)old.IsOpen=false;
        compactOverflow=null;playerOverflowTabs=[];
        var header=compactHeader;
        if(!sectionFirst||compactTabs==null||header==null)return;
        var more=CompactNavButton("\uE76C",Ui.Pick("Другие разделы","More sections"));
        more.Style=(Style)FindResource("SectionNav");more.FontSize=13;more.Visibility=Visibility.Collapsed;
        var styles=new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/ClipboardMenu.xaml",UriKind.Relative)};
        var menu=new ContextMenu{Style=(Style)styles["ClipboardMenu"],FontFamily=Parallel.Font,Placement=PlacementMode.Bottom};
        menu.Resources["ClipMenuSurface"]=Parallel.Fill;menu.Resources["ClipMenuInk"]=Parallel.Ink;
        menu.Resources["ClipMenuBorder"]=Parallel.Hairline;menu.Resources["ClipMenuHighlight"]=Parallel.Selected;
        menu.Resources["ClipMenuMuted"]=Parallel.Muted;
        more.ContextMenu=menu;
        more.Click+=(_,_)=>{if(!CurrentCompactHeader(header))return;if(Expanded&&preview){preview=false;leave.Stop();SyncInput();}menu.PlacementTarget=more;menu.IsOpen=true;};
        menu.Opened+=(_,_)=>{if(CurrentCompactHeader(header))menu.Items.OfType<MenuItem>().FirstOrDefault()?.Focus();};
        menu.Closed+=(_,_)=>{if(CurrentCompactHeader(header)&&more.IsVisible)more.Focus();};
        compactOverflow=more;compactTabs.Children.Add(more);
    }

    // The approved smaller Player has a single-row header and a bounded
    // overflow. Never shrink a hit target or silently hide a configured route.
    // The active visible tab is retained in the last primary slot if needed.
    int FitPlayerOverflow(double contentWidth)
    {
        var eligible=NavigationOrder.Where(HeaderTab).ToArray();
        int slots=Math.Max(2,(int)Math.Floor(Math.Max(0,contentWidth-36)/2/(TabSize+TabGap)));
        var primary=eligible.Take(eligible.Length<=slots?slots:slots-1).ToList();
        if(HeaderTab(compactTab)&&!primary.Contains(compactTab)&&primary.Count>0)
            primary[primary.Count-1]=compactTab;
        var overflow=eligible.Where(t=>!primary.Contains(t)).ToArray();
        foreach(var tab in NavigationOrder)
            if(compactButtons[(int)tab] is {} button)
                button.Visibility=primary.Contains(tab)?Visibility.Visible:Visibility.Collapsed;
        if(compactOverflow!=null)
        {
            compactOverflow.Visibility=overflow.Length>0?Visibility.Visible:Visibility.Collapsed;
            if(!playerOverflowTabs.SequenceEqual(overflow)&&compactOverflow.ContextMenu is {} menu)
            {
                menu.IsOpen=false;menu.Items.Clear();
                var styles=new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/ClipboardMenu.xaml",UriKind.Relative)};
                var header=compactHeader;
                foreach(var route in overflow)
                {
                    var tab=route;
                    string label=tab==CompactTab.Files&&VisibleTab(CompactTab.Clipboard)?Ui.Pick("Буфер и файлы","Clipboard & files"):SectionTabName(tab);
                    var item=new MenuItem{Header=label,Tag=tab,Style=(Style)styles["ClipboardMenuItem"]};
                    AutomationProperties.SetName(item,label);
                    item.Click+=(_,_)=>{if(CurrentCompactHeader(header))ShowCompactTab(DefaultRoute(tab));};
                    menu.Items.Add(item);
                }
                playerOverflowTabs=overflow;
                AutomationProperties.SetName(compactOverflow,Ui.Pick("Другие разделы: ","More sections: ")+overflow.Length);
            }
        }
        return primary.Count+(overflow.Length>0?1:0);
    }
    void RestorePlayerOverflow()
    {
        if(compactOverflow!=null){if(compactOverflow.ContextMenu is {} menu)menu.IsOpen=false;compactOverflow.Visibility=Visibility.Collapsed;}
        if(playerOverflowTabs.Length==0)return;
        foreach(var tab in NavigationOrder)
            if(compactButtons[(int)tab] is {} button)button.Visibility=HeaderTab(tab)?Visibility.Visible:Visibility.Collapsed;
        playerOverflowTabs=[];
    }

    void UpdateCompactContext()
    {
        if(compactContextLabel==null)return;
        if(InlineSettings&&PageOpen){compactContextLabel.Visibility=Visibility.Collapsed;return;}
        string source=sectionFirst&&compactTab==CompactTab.Player?Player.HeaderSource:"";
        bool realSource=source.Length>0;
        compactContextLabel.Text=realSource?source:sectionFirst?SectionTabName(compactTab):TabName(compactTab);
        compactContextLabel.ToolTip=compactContextLabel.Text;
        compactContextLabel.IsHitTestVisible=realSource;
        AutomationProperties.SetName(compactContextLabel,compactContextLabel.Text);
        compactContextLabel.Visibility=sectionFirst&&(realSource||!HeaderTab(compactTab))?Visibility.Visible:Visibility.Collapsed;
    }
}
