using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Headphones;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Control=System.Windows.Controls.Control;
using Slider=System.Windows.Controls.Slider;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Brushes=System.Windows.Media.Brushes;
using Path=System.IO.Path;

// Native detached WPF fixture; no real keyboard/mouse/focus acquisition or hardware.
internal static class ParallelLocalFocusCheck
{
    static int checks;
    static readonly List<string> failures=[];
    static void Check(bool success,string label)
    {
        if(!success){failures.Add(label);Console.WriteLine("FAIL Parallel local focus "+label);return;}
        checks++;Console.WriteLine("OK Parallel local focus "+label);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static void SetFocus(UIElement target,bool value)
    {
        var key=(DependencyPropertyKey?)typeof(UIElement).GetField("IsKeyboardFocusedPropertyKey",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null);
        if(key==null)throw new InvalidOperationException("WPF fixture focus DP unavailable");
        target.SetValue(key,value);
        if((bool)target.GetValue(UIElement.IsKeyboardFocusedProperty)!=value)throw new InvalidOperationException("WPF fixture focus DP failed");
    }
    static void SetHover(UIElement target,bool value)
    {
        var key=(DependencyPropertyKey?)typeof(UIElement).GetField("IsMouseOverPropertyKey",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null);
        if(key==null)throw new InvalidOperationException("WPF fixture hover DP unavailable");
        target.SetValue(key,value);
    }
    static void Layout(FrameworkElement root,double width,double height,double dpi)
    {
        VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
    }
    static byte[] Snap(FrameworkElement root,Control target,string filename,double dpi)
    {
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var output=File.Create("artifacts/parallel-local-focus-"+filename+".png"))png.Save(output);
        Rect bounds=target.TransformToAncestor(root).TransformBounds(new Rect(0,0,target.ActualWidth,target.ActualHeight));
        int x=Math.Max(0,(int)Math.Floor(bounds.X*dpi)),y=Math.Max(0,(int)Math.Floor(bounds.Y*dpi));
        int w=Math.Min(bmp.PixelWidth-x,(int)Math.Ceiling(bounds.Width*dpi)),h=Math.Min(bmp.PixelHeight-y,(int)Math.Ceiling(bounds.Height*dpi));
        if(w<=0||h<=0)throw new InvalidOperationException("Fixture target not in rendered bounds");
        byte[] pixels=new byte[w*h*4];bmp.CopyPixels(new Int32Rect(x,y,w,h),pixels,w*4,0);return pixels;
    }
    static Adorner CreateKeyboardAdorner(Control target,Style style)
    {
        // Construct the actual framework focus visual adorner directly. This tests the
        // keyboard presentation in a detached tree without sending input or acquiring focus.
        var focusType=typeof(KeyboardNavigation).Assembly.GetTypes().Single(t=>t.Name=="FocusVisualAdorner");
        var ctor=focusType.GetConstructors(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)
            .Single(c=>c.GetParameters().Length==2&&c.GetParameters()[1].ParameterType==typeof(Style));
        return (Adorner)ctor.Invoke([target,style]);
    }
    static void Exercise(Border root,AdornerDecorator layerRoot,Control target,string label,double width,double height,double dpi)
    {
        Layout(root,width,height,dpi);target.ApplyTemplate();
        var bounds=target.TransformToAncestor(root).TransformBounds(new Rect(0,0,target.ActualWidth,target.ActualHeight));
        Check(target.Focusable&&target.IsEnabled&&target.ActualWidth>0&&target.ActualHeight>0,label+" usable keyboard target");
        var baseline=Snap(root,target,label+"-rest",dpi);
        SetHover(target,true);Layout(root,width,height,dpi);Snap(root,target,label+"-hover",dpi);
        SetHover(target,false);SetFocus(target,true);Layout(root,width,height,dpi);
        var pointer=Snap(root,target,label+"-pointer-focus",dpi);
        Check(baseline.SequenceEqual(pointer),label+" pointer focus after release preserves exact resting pixels");
        Check(bounds==target.TransformToAncestor(root).TransformBounds(new Rect(0,0,target.ActualWidth,target.ActualHeight)),label+" focus never remeasures target");
        var style=(Style)root.FindResource("SectionNavFocus");
        Check(ReferenceEquals(target.FocusVisualStyle,style),label+" actual shared keyboard-only focus style");
        Check(!target.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsKeyboardFocusedProperty||t.Property==UIElement.IsKeyboardFocusWithinProperty),label+" no unconditional local focus trigger");
        var adorner=CreateKeyboardAdorner(target,style);
        layerRoot.AdornerLayer.Add(adorner);Layout(root,width,height,dpi);
        var keyboard=Snap(root,target,label+"-keyboard-adorner",dpi);
        Check(!pointer.SequenceEqual(keyboard),label+" actual keyboard focus adorner adds visible pixels");
        layerRoot.AdornerLayer.Remove(adorner);SetFocus(target,false);Layout(root,width,height,dpi);
        Check(baseline.SequenceEqual(Snap(root,target,label+"-released",dpi)),label+" focus release returns exact resting pixels");
    }
    internal static void Run()
    {
        checks=0;failures.Clear();
        foreach(bool english in new[]{false,true})
        foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var layer=new AdornerDecorator();var root=new Border{Child=layer,Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,2);
            string prefix=(english?"en":"ru")+"-"+(int)(dpi*100)+"-";
            var clip=new ClipBoardPage([new("synthetic text",0,false)],true,ClipboardGroupCatalog.Memory(["Project"]),parallel:true);
            layer.Child=clip;Layout(root,420,220,dpi);
            var tab=Find<Button>(clip).Single(b=>Equals(b.Tag,ClipboardGroupCatalog.All));
            Exercise(root,layer,tab,prefix+"clipboard",420,220,dpi);
            int physicalCalls=0;
            using var provider=new SonyHeadphoneProvider(Dispatcher.CurrentDispatcher,(_,_)=>{physicalCalls++;return Task.FromException<IHeadphoneTransport>(new InvalidOperationException("No hardware in fixture"));},Path.Combine("artifacts","parallel-local-focus-fixture-seen"));
            var field=typeof(SonyHeadphoneProvider).GetField("current",BindingFlags.NonPublic|BindingFlags.Instance)!;
            field.SetValue(provider,new SonyState(Seen:true,Connected:true,Ready:true,Noise:new(NoiseMode.Ambient,12,false,0x17),
                Eq:new(0xa0,4,new int[]{3,2,1,0,-1,-2,-3,1,0,-1}),Dsee:true,Speak:true,Sensitivity:0,Timeout:1,Power:0x10,
                Wearing:true,BackgroundMusic:true,Room:1,Cinema:false,Model:"WH-1000XM6",Firmware:"3.1.5",Codec:"AAC"));
            using var sony=new SonyPage(provider,true,(_,_)=>Task.FromResult(true),Path.Combine("artifacts","parallel-local-focus-fixture-presets.json"));
            layer.Child=sony;Layout(root,736,440,dpi);
            Exercise(root,layer,sony.AmbientLevel,prefix+"audio-slider",736,440,dpi);
            var mode=Find<Button>(sony).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==(english?"Background Music":"Фоновая музыка"));
            Exercise(root,layer,mode,prefix+"sony-mode",736,440,dpi);
            var retry=Find<Button>(sony).First(b=>Equals(b.ToolTip,english?"Refresh state":"Обновить состояние"));
            Exercise(root,layer,retry,prefix+"sony-refresh",736,440,dpi);
            Check(physicalCalls==0,prefix+" no hardware transport opened");
            layer.Child=null;
        }
        Console.WriteLine($"Parallel local focus {checks} PASS / {failures.Count} FAIL");
        if(failures.Count>0)throw new InvalidOperationException(string.Join("\n",failures));
    }
}
