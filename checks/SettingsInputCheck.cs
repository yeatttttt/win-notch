using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WinNotch;
using WinNotch.Settings;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

internal static class SettingsInputCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("OK "+label);
    }

    sealed class SelectorPeer(ComboBox owner):ComboBoxAutomationPeer(owner)
    { internal ISelectionItemProvider Item(object item)=>(ISelectionItemProvider)CreateItemAutomationPeer(item).GetPattern(PatternInterface.SelectionItem); }

    internal static void Run(Capsule shell)
    {
        var oldExpanded=shell.Expanded;
        var oldTab=shell.SelectedTab;

        int requests=0;
        void Requested()=>requests++;
        shell.SettingsRequested+=Requested;
        try
        {
            shell.ShowCompactTab(Capsule.CompactTab.Home,false);
            var right=new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Right)
            { RoutedEvent=UIElement.MouseRightButtonUpEvent, Source=shell.Body };
            shell.Body.RaiseEvent(right);
            Check(requests==0,"right click no longer triggers Settings");
            var header=(Grid)typeof(Capsule).GetField("compactHeader",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(shell)!;
            var gear=header.Children.OfType<System.Windows.Controls.Button>().Single(b=>Equals(b.ToolTip,Ui.Pick("Настройки","Settings")));
            gear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(requests==1,"header Settings button retains single explicit route");

            var settings=new Options(new Preferences(English:false),shell.Feeds);
            shell.OpenPage(Ui.Pick("Настройки","Settings"),settings);
            shell.Page.RenderTransform=Transform.Identity;
            shell.Page.BeginAnimation(UIElement.OpacityProperty,null);
            shell.Page.Opacity=1;
            shell.Body.Clip=new RectangleGeometry(new Rect(246,0,460,350));
            shell.Body.Measure(new Size(952,376));shell.Body.Arrange(new Rect(0,0,952,376));shell.Body.UpdateLayout();
            Check(shell.PageScroll.Content==settings && shell.Page.RowDefinitions[0].Height.Value==44 &&
                shell.PageScroll.Margin.Bottom==7 && settings.Footer.ActualHeight<=36,
                "Settings entry uses compact header footer and real page viewport");
            var locale=settings.Locale;
            locale.ApplyTemplate(); locale.UpdateLayout();
            var toggle=(ToggleButton)locale.Template.FindName("LocaleToggle",locale);
            var hit=locale.InputHitTest(new Point(locale.ActualWidth/2,locale.ActualHeight/2)) as DependencyObject;
            bool routed=false;
            for(var current=hit;current!=null;current=VisualTreeHelper.GetParent(current))if(ReferenceEquals(current,toggle)){routed=true;break;}
            Check(routed && toggle.IsEnabled,"actual language field center hits its interactive toggle");
            var peer=new ToggleButtonAutomationPeer(toggle);
            var automation=(IToggleProvider)peer.GetPattern(PatternInterface.Toggle);
            int checkedEvents=0;
            toggle.Checked+=(_,_)=>checkedEvents++;
            automation.Toggle();
            Check(checkedEvents==1 && toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)!=null,
                "actual UI Automation toggle requests language dropdown through bound control");
            // A detached WPF root defers opening the Popup until native loading;
            // do not show or capture a mouse just to force it. Selection still
            // exercises the real item automation route and selector state.
            var english=(ComboBoxItem)locale.Items[1];
            var selectorPeer=new SelectorPeer(locale);
            var selection=selectorPeer.Item(english);
            selection.Select();
            Check(locale.SelectedIndex==1 && Equals(english.Content,"English"),"actual ComboBox item selects English");
            var russian=(ComboBoxItem)locale.Items[0];
            selectorPeer.Item(russian).Select();
            Check(locale.SelectedIndex==0,"actual ComboBox item selects Russian");
            Check(shell.PageScroll.Content==settings,"selector action doesn't re-open Settings");
            if(locale.IsDropDownOpen)locale.IsDropDownOpen=false;
            shell.ClosePage();
        }
        finally
        {
            shell.SettingsRequested-=Requested;
            if(shell.PageOpen)shell.ClosePage();
            shell.ShowCompactTab(oldTab,false);
            if(shell.Expanded!=oldExpanded)shell.Toggle();
        }
    }
}