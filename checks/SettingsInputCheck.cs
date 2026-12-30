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

    static void CheckLocalePaint(Capsule shell,ComboBox locale,string language)
    {
        foreach(double zoom in new[]{1d,1.25,1.5})
        {
            VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(zoom,zoom));
            shell.Body.Measure(new Size(952,376));shell.Body.Arrange(new Rect(0,0,952,376));shell.Body.UpdateLayout();
            int w=(int)Math.Ceiling(shell.Body.ActualWidth*zoom),h=(int)Math.Ceiling(shell.Body.ActualHeight*zoom);
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(w,h,96*zoom,96*zoom,PixelFormats.Pbgra32);
            image.Render(shell.Body);var pixels=new byte[w*h*4];image.CopyPixels(pixels,w*4,0);
            var origin=locale.TranslatePoint(new Point(),shell.Body);
            int bright=0;
            for(int y=(int)((origin.Y+4)*zoom);y<(int)((origin.Y+locale.ActualHeight-4)*zoom);y++)
            for(int x=(int)((origin.X+8)*zoom);x<(int)((origin.X+locale.ActualWidth-24)*zoom);x++)
            {
                if(x<0||x>=w||y<0||y>=h)continue;
                int i=(y*w+x)*4;
                if(pixels[i+3]>220 && Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]))>150)bright++;
            }
            Check(bright>15,$"selected locale {language} paints readable light label at {zoom:P0}: {bright} pixels");
        }
        VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(1,1));
    }

    static void CheckPopupRows(ComboBox selector)
    {
        // Use the selector's actual item template in a detached popup-content
        // root. No HWND is shown, so no mouse capture or foreground activation.
        foreach(double zoom in new[]{1d,1.25,1.5})
        {
            var root=new Grid { Width=140,Height=60 };
            root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative) });
            root.Background=(System.Windows.Media.Brush)root.FindResource("LinearSurface");
            root.RowDefinitions.Add(new RowDefinition());root.RowDefinitions.Add(new RowDefinition());
            var selected=new ComboBoxItem { Content="Русский",Style=selector.ItemContainerStyle,IsSelected=true };
            var hovered=new ComboBoxItem { Content="English",Style=selector.ItemContainerStyle };
            root.Children.Add(selected);Grid.SetRow(hovered,1);root.Children.Add(hovered);
            var setHighlighted=typeof(ComboBoxItem).GetProperty("IsHighlighted")!.GetSetMethod(true)!;
            setHighlighted.Invoke(hovered,[true]);
            VisualTreeHelper.SetRootDpi(root,new DpiScale(zoom,zoom));
            root.Measure(new Size(140,60));root.Arrange(new Rect(0,0,140,60));root.UpdateLayout();
            selected.ApplyTemplate();hovered.ApplyTemplate();
            var selectedMark=(TextBlock)selected.Template.FindName("SelectedMark",selected);
            var hoveredMark=(TextBlock)hovered.Template.FindName("SelectedMark",hovered);
            var selectedRow=(Border)selected.Template.FindName("Row",selected);
            var hoveredRow=(Border)hovered.Template.FindName("Row",hovered);
            Check(selectedMark.Visibility==Visibility.Visible && hoveredMark.Visibility==Visibility.Hidden &&
                selectedRow.Background is SolidColorBrush selectedBg && selectedBg.Color!=Colors.Transparent &&
                hoveredRow.Background is SolidColorBrush hoveredBg && hoveredBg.Color!=Colors.Transparent && selectedBg.Color!=hoveredBg.Color &&
                selectedRow.BorderThickness==new Thickness(0)&&hoveredRow.BorderThickness==new Thickness(0),
                "selected locale has distinct subtle fill and check, hovered unselected has fill only; neither has focus outline");
            int w=(int)Math.Ceiling(140*zoom),h=(int)Math.Ceiling(60*zoom);
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(w,h,96*zoom,96*zoom,PixelFormats.Pbgra32);
            bitmap.Render(root);var pixels=new byte[w*h*4];bitmap.CopyPixels(pixels,w*4,0);
            int selectedBright=0,hoveredBright=0;
            for(int y=3;y<h-3;y++)for(int x=5;x<(int)(100*zoom);x++)
            {
                int i=(y*w+x)*4;if(Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]))<150)continue;
                if(y<30*zoom)selectedBright++;else hoveredBright++;
            }
            Check(selectedBright>10 && hoveredBright>10,$"selected and hovered dropdown rows retain readable text at {zoom:P0}");
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream=System.IO.File.Create($"artifacts/locale-popup-{zoom*100:0}.png");png.Save(stream);
        }
    }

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

            var settings=new Options(new Preferences(English:false,SectionFirst:shell.SectionFirstMode),shell.Feeds);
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
            Check(locale.FocusVisualStyle!=null && toggle.FocusVisualStyle==null && locale.Template.FindName("KeyboardFocus",locale)==null && toggle.Template.Triggers.OfType<Trigger>().Where(t=>t.Property==ToggleButton.IsCheckedProperty).SelectMany(t=>t.Setters.OfType<Setter>()).All(t=>t.Property==Border.BackgroundProperty)&&
                toggle.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==ToggleButton.IsCheckedProperty),"language selector has one keyboard-only focus cue and checked background feedback only, no duplicate outline");
            CheckPopupRows(locale);
            // A never-shown Window has IsVisible=false, so InputHitTest returns
            // null by design. Traverse actual rendered visual geometry with the
            // same visibility/hit-test filtering WPF uses for interactive input.
            var point=new Point(locale.ActualWidth/2,locale.ActualHeight/2);
            DependencyObject? hit=null;
            VisualTreeHelper.HitTest(locale,
                obj=>obj is UIElement e && (!e.IsHitTestVisible || e.Visibility!=Visibility.Visible)
                    ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                result=>{hit=result.VisualHit;return HitTestResultBehavior.Stop;},new PointHitTestParameters(point));
            bool routed=false;
            for(var current=hit;current!=null;current=VisualTreeHelper.GetParent(current))if(ReferenceEquals(current,toggle)){routed=true;break;}
            Check(routed && toggle.IsEnabled,"actual language field center hits its interactive toggle");            var peer=new ToggleButtonAutomationPeer(toggle);
            var automation=(IToggleProvider)peer.GetPattern(PatternInterface.Toggle);
            automation.Toggle();
            var binding=toggle.GetBindingExpression(ToggleButton.IsCheckedProperty);
            bool requested=locale.IsLoaded?locale.IsDropDownOpen:
                locale.ReadLocalValue(ComboBox.IsDropDownOpenProperty) is true &&
                DependencyPropertyHelper.GetValueSource(locale,ComboBox.IsDropDownOpenProperty).IsCoerced;
            Check(requested && binding?.Status==System.Windows.Data.BindingStatus.Active,
                "actual UI Automation toggle sends open request through active binding (WPF coerces native popup until loaded)");            // A detached WPF root defers opening the Popup until native loading;
            // do not show or capture a mouse just to force it. Selection still
            // exercises the real item automation route and selector state.
            var english=(ComboBoxItem)locale.Items[1];
            var selectorPeer=new SelectorPeer(locale);
            var selection=selectorPeer.Item(english);
            selection.Select();
            Check(locale.SelectedIndex==1 && Equals(english.Content,"English"),"actual ComboBox item selects English");
            CheckLocalePaint(shell,locale,"en");
            var russian=(ComboBoxItem)locale.Items[0];
            selectorPeer.Item(russian).Select();
            Check(locale.SelectedIndex==0,"actual ComboBox item selects Russian");
            CheckLocalePaint(shell,locale,"ru");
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