using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Widgets;
using Parallel=WinNotch.Widgets.Parallel;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;

internal static class ParallelControlCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Parallel controls: "+label);checks++;Console.WriteLine("OK Parallel controls "+label);}
    static void Layout(FrameworkElement root,double width,double height,double dpi)
    {
        VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
    }
    static void Snap(FrameworkElement root,string label,double dpi)
    {
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create("artifacts/parallel-controls-"+label+".png");png.Save(output);
    }
    static readonly Style OldInput=(Style)System.Windows.Markup.XamlReader.Parse("""
      <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
       <Setter Property="Background" Value="#121214"/><Setter Property="Foreground" Value="White"/>
       <Setter Property="FontSize" Value="13"/><Setter Property="Padding" Value="8,4"/><Setter Property="BorderThickness" Value="1"/>
       <Setter Property="VerticalContentAlignment" Value="Center"/>
       <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
        <Border x:Name="Input" Background="{TemplateBinding Background}" BorderBrush="#252527" BorderThickness="{TemplateBinding BorderThickness}" Padding="{TemplateBinding Padding}" CornerRadius="6">
         <ScrollViewer x:Name="PART_ContentHost" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
        </Border>
       </ControlTemplate></Setter.Value></Setter>
       <Style.Triggers>
        <Trigger Property="AcceptsReturn" Value="False"><Setter Property="Height" Value="29"/></Trigger>
        <Trigger Property="AcceptsReturn" Value="True"><Setter Property="VerticalContentAlignment" Value="Stretch"/></Trigger>
       </Style.Triggers>
      </Style>
      """);
    static Rect InkBounds(FrameworkElement root,FrameworkElement node,double dpi)
    {
        int width=(int)Math.Ceiling(root.ActualWidth*dpi),height=(int)Math.Ceiling(root.ActualHeight*dpi);
        var bmp=new RenderTargetBitmap(width,height,dpi*96,dpi*96,PixelFormats.Pbgra32);
        bmp.Render(root);var pixels=new byte[width*height*4];bmp.CopyPixels(pixels,width*4,0);
        var origin=node.TranslatePoint(new Point(),root);int left=(int)Math.Round(origin.X*dpi),top=(int)Math.Round(origin.Y*dpi);
        int right=Math.Min(width,left+(int)Math.Round(node.ActualWidth*dpi)),bottom=Math.Min(height,top+(int)Math.Round(node.ActualHeight*dpi));
        int x0=width,y0=height,x1=-1,y1=-1;
        for(int y=top+2;y<bottom-2;y++)for(int x=left+2;x<right-2;x++)
        {int i=(y*width+x)*4;if(Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]))>=115){x0=Math.Min(x0,x);y0=Math.Min(y0,y);x1=Math.Max(x1,x);y1=Math.Max(y1,y);}}
        if(x1<0)return Rect.Empty;
        return new Rect(x0-left,y0-top,x1-x0+1,y1-y0+1);
    }
    static void SetPointerState(UIElement target,bool hover)
    {
        // Test the actual WPF DP/template, not the physical desktop pointer.
        var key=(DependencyPropertyKey?)typeof(UIElement).GetField("IsMouseOverPropertyKey",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null);
        if(key==null)throw new InvalidOperationException("WPF IsMouseOver fixture key unavailable");
        target.SetValue(key,hover);
    }
    sealed class StateButton:Button
    {internal void Press(bool pressed)=>IsPressed=pressed;}
    internal static void Run()
    {
        checks=0;Directory.CreateDirectory("artifacts");
        foreach(bool english in new[]{false,true})
        foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var stack=new StackPanel{Margin=new Thickness(10)};
            var root=new Border{Background=Brushes.Black,Child=stack,UseLayoutRounding=true};
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
            var city=new TextBox{Text=english?"Kazan, Russia":"Казань, Россия",FontFamily=Parallel.Font,FontSize=13,Margin=new(0,0,0,10)};
            var title=new TextBox{Text=english?"Event title":"Название события",Height=34,Padding=new(8,3,8,3),FontSize=13,FontFamily=Parallel.Font,VerticalContentAlignment=VerticalAlignment.Center,Margin=new(0,0,0,10)};
            var shortcut=new TextBox{Text="Alt+=",FontSize=13,FontFamily=Parallel.Font,Width=126,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,0,0,10)};
            var multi=new TextBox{Text=english?"First line\nSecond line":"Первая строка\nВторая строка",Height=74,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,FontSize=13,FontFamily=Parallel.Font,Padding=new(8,5,8,5)};
            var items=new[]{city,title,shortcut,multi};
            foreach(var item in items){item.Style=OldInput;stack.Children.Add(item);}
            Layout(root,320,240,dpi);
            Snap(root,(english?"en":"ru")+"-before-"+(int)(dpi*100),dpi);
            var oldHost=(ScrollViewer)city.Template.FindName("PART_ContentHost",city);
            var oldCaret=city.GetRectFromCharacterIndex(0);
            Check(oldHost.ViewportHeight<oldCaret.Height-.5&&oldHost.ScrollableHeight>0,
                $"reproduced old double-padding clipping: host {oldHost.ViewportHeight:F2}, line {oldCaret.Height:F2}");
            foreach(var item in items)item.ClearValue(FrameworkElement.StyleProperty);
            Layout(root,320,240,dpi);
            Snap(root,(english?"en":"ru")+"-after-"+(int)(dpi*100),dpi);
            foreach(var box in items)
            {
                var host=(ScrollViewer)box.Template.FindName("PART_ContentHost",box);
                var rect=box.GetRectFromCharacterIndex(0);
                Check(host.ViewportHeight>=rect.Height-.5&&host.ScrollableHeight<.5&&rect.Top>=0&&rect.Bottom<=box.ActualHeight+.5,
                    $"actual full text line and caret viewport {host.ViewportHeight:F2}/{rect.Height:F2} "+box.Text.Split('\n')[0]);
                Check(ReferenceEquals(box.FocusVisualStyle,root.FindResource("SectionNavFocus")),"input neutral keyboard-only focus visual");
                string value=box.Text;var typedInk=InkBounds(root,box,dpi);
                InputField.SetPlaceholder(box,value);box.Text="";
                Layout(root,320,240,dpi);
                var mark=(TextBlock)box.Template.FindName("Watermark",box);
                var hintInk=InkBounds(root,box,dpi);
                Check(mark.Visibility==Visibility.Visible&&mark.Text==value&&!typedInk.IsEmpty&&!hintInk.IsEmpty&&
                    Math.Abs(typedInk.Top-hintInk.Top)<=2&&Math.Abs(typedInk.Bottom-hintInk.Bottom)<=2&&Math.Abs(typedInk.Left-hintInk.Left)<=2,
                    $"placeholder and typed glyph pixel lanes match {typedInk} / {hintInk}");
                box.Text=value;Layout(root,320,240,dpi);
                Check(mark.Visibility==Visibility.Collapsed,"watermark disappears as real content is entered");
            }
            foreach(var box in items){InputField.SetPlaceholder(box,box.Text);box.Text="";}
            Layout(root,320,240,dpi);Snap(root,(english?"en":"ru")+"-placeholder-"+(int)(dpi*100),dpi);
            stack.Children.Clear();
            var primary=new StateButton{Content=english?"Primary":"Основная",Background=Parallel.Ink,Foreground=Brushes.Black,Height=32,Margin=new(0,0,0,8)};
            var neutral=new StateButton{Content=english?"Secondary":"Обычная",Background=Parallel.Fill,Foreground=Parallel.Ink,Height=32,Margin=new(0,0,0,8)};
            var accent=new StateButton{Content=english?"Accent":"Акцент",Background=Oled.Accent(6),Foreground=Brushes.Black,Height=32};
            foreach(var button in new[]{primary,neutral,accent}){button.Style=(Style)root.FindResource(typeof(Button));stack.Children.Add(button);}
            string label=(english?"en":"ru")+"-buttons-";Layout(root,240,136,dpi);
            Snap(root,label+"normal-"+(int)(dpi*100),dpi);
            foreach(var button in new[]{primary,neutral,accent})
            {
                var face=(Border)button.Template.FindName("Face",button);
                Check(Equals(((SolidColorBrush)face.Background).Color,((SolidColorBrush)button.Background).Color),"default semantic surface exact");
                Check(ReferenceEquals(button.FocusVisualStyle,root.FindResource("SectionNavFocus"))&&button.Template.FindName("KeyFocus",button)==null,
                    "actual button has neutral keyboard-only adorner, no pointer-focused colored ring");
                SetPointerState(button,true);
            }
            Layout(root,240,136,dpi);Snap(root,label+"hover-"+(int)(dpi*100),dpi);
            var pface=(Border)primary.Template.FindName("Face",primary);
            var hoverColor=((SolidColorBrush)pface.Background).Color;
            Check(hoverColor.R>200&&hoverColor!=((SolidColorBrush)primary.Background).Color,"actual white primary hover remains light, visible response");
            foreach(var button in new[]{primary,neutral,accent})button.Press(true);
            Layout(root,240,136,dpi);Snap(root,label+"pressed-"+(int)(dpi*100),dpi);
            var pressColor=((SolidColorBrush)pface.Background).Color;
            Check(pressColor.R>190&&pressColor.R<hoverColor.R,"actual pressed white action retains dark-text contrast");
            foreach(var button in new[]{primary,neutral,accent}){button.Press(false);SetPointerState(button,false);}
            Layout(root,240,136,dpi);
            Check(((SolidColorBrush)pface.Background).Color==((SolidColorBrush)primary.Background).Color,"actual pointer release restores exact semantic fill");
            stack.Children.Clear();var now=new DateTime(2026,12,29);var month=new MonthWidget(true,()=>now);stack.Children.Add(month);month.SelectDate(now.AddDays(-1));
            Oled.Apply(root.Resources,2);Layout(root,320,290,dpi);
            var today=(Button)typeof(MonthWidget).GetField("todayButton",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(month)!;
            Check(today.Visibility==Visibility.Visible&&ReferenceEquals(today.Foreground,root.FindResource("Accent"))&&ReferenceEquals(today.FocusVisualStyle,root.FindResource("SectionNavFocus")),"actual Calendar Today action follows selected non-blue accent and keyboard-only focus");
            Snap(root,label+"calendar-today-"+(int)(dpi*100),dpi);

        }
        Console.WriteLine($"OK {checks} Parallel controls checks");
        ParallelLocalFocusCheck.Run();
    }
}
