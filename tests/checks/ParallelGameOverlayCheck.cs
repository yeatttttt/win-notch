using System.IO;
using System.Linq;
using System.Reflection;
using WinNotch.Integration;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Border=System.Windows.Controls.Border;
using PathShape=System.Windows.Shapes.Path;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Brushes=System.Windows.Media.Brushes;
using Brush=System.Windows.Media.Brush;
using DockPosition=WinNotch.Settings.DockPosition;

internal static class ParallelGameOverlayCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Compact overlay: "+label);checks++;Console.WriteLine("OK compact overlay "+label);}
    static void Layout(FrameworkElement root,double w,double h)
    {root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();}
    static void Snap(FrameworkElement root,string label,double dpi)
    {
        Directory.CreateDirectory("artifacts");var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        image.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create("artifacts/compact-game-overlay-"+label+".png");png.Save(output);
    }
    static Border Host(bool english,double dpi)
    {
        var root=new Border{Background=Brushes.Black,Padding=new(12),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));return root;
    }
    static void Geometry()
    {
        Check(GameOverlayLayout.WidthFor(340,false)==360&&GameOverlayLayout.Height==30&&GameOverlayLayout.Radius==10,"approved 360x30 DIP four-metric shape");
        Check(GameOverlayLayout.WidthFor(0,false)==0&&GameOverlayLayout.WidthFor(0,true)==20,"no empty pill; real REC has outer padding");
        const double host=952,strip=360;
        foreach(double dpi in new[]{1d,1.25,1.5})foreach(int physicalWidth in new[]{1920,1080,330})
        foreach(var anchor in Enum.GetValues<GameOverlayAnchor>())
        {
            var screen=new System.Drawing.Rectangle(-1920,-36,physicalWidth,1080);
            var origin=GameOverlayLayout.Origin(screen,host,dpi,anchor);
            var matrix=GameOverlayLayout.Placement(host,strip,screen.Width/dpi,anchor);
            var local=new Rect(host/2-strip/2,GameOverlayLayout.Inset,strip,GameOverlayLayout.Height);
            var placed=new MatrixTransform(matrix).TransformBounds(local);
            double left=origin.X+placed.Left*dpi,right=origin.X+placed.Right*dpi;
            Check(placed.Width>0&&placed.Height>0&&matrix.M12==0&&matrix.M21==0&&Math.Abs(origin.Y+placed.Top*dpi-(screen.Top+GameOverlayLayout.Inset*dpi))<1&&
                left>=screen.Left-1&&right<=screen.Right+1,$"{dpi:P0}/{physicalWidth}/{anchor} upright complete strip on negative-origin screen");
            double expected=anchor switch{GameOverlayAnchor.TopLeft=>screen.Left+GameOverlayLayout.Inset*dpi,GameOverlayAnchor.TopRight=>screen.Right-GameOverlayLayout.Inset*dpi,_=>screen.Left+screen.Width/2d};
            double actual=anchor switch{GameOverlayAnchor.TopLeft=>left,GameOverlayAnchor.TopRight=>right,_=>(left+right)/2};
            Check(Math.Abs(expected-actual)<1,$"{dpi:P0}/{physicalWidth}/{anchor} independent pixel anchor");
        }
    }
    static void Settings()
    {
        foreach(bool english in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=Host(english,dpi);int writes=0;
            var original=new Preferences(English:english,SectionFirst:true,GameOverlay:false,Metrics:GameMetrics.Performance,GameAnchor:GameOverlayAnchor.TopCenter,
                Position:new DockPosition("synthetic-monitor",DockEdge.Left,true));
            var options=new Options(original,startupReader:()=>Task.FromResult(false),autoApply:true,
                checkedPersist:(desired,baseline)=>{writes++;return Task.FromResult(desired);});
            root.Child=options;options.SelectCategory(Options.Category.Game);double w=narrow?326:620,h=narrow?418:360;
            options.PrepareLayout(w-24);Layout(root,w,h);Layout(root,w,h);
            var label=$"{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
            var boxes=new[]{options.Cpu,options.Gpu,options.Ram,options.Vram,options.Clock,options.Battery};
            foreach(var box in boxes)
            {
                box.ApplyTemplate();var square=(Border)box.Template.FindName("Box",box);var check=(PathShape)box.Template.FindName("Tick",box);
                var hit=new Rect(box.TranslatePoint(new Point(),root),new Size(box.ActualWidth,box.ActualHeight));
                Check(Math.Abs(square.ActualWidth-12)<.5&&Math.Abs(square.ActualHeight-12)<.5&&box.ActualHeight>=23&&box.FocusVisualStyle!=null&&
                    hit.Left>=0&&hit.Right<=root.ActualWidth+.5&&hit.Top>=0&&hit.Bottom<=root.ActualHeight+.5&&AutomationProperties.GetName(box).Length>0,label+" native configured metric target is complete and accessible");
                Check(check.StrokeThickness==1.5&&check.StrokeStartLineCap==PenLineCap.Round&&check.StrokeEndLineCap==PenLineCap.Round&&
                    check.Visibility==(box.IsChecked==true?Visibility.Visible:Visibility.Hidden),label+" exactly centered vector check/unchecked geometry");
            }
            var draft=options.CapturePreferences();Check(!draft.GameOverlay&&draft.Metrics==GameMetrics.Performance&&draft.GameAnchor==GameOverlayAnchor.TopCenter&&draft.Position==original.Position&&writes==0,label+" opening Settings does not enable game or touch dock");
            Snap(root,"settings-"+label,dpi);
            options.GameOverlay.IsChecked=true;options.GameAnchorChoice.SelectedIndex=2;options.Gpu.IsChecked=false;options.Clock.IsChecked=true;
            draft=options.CapturePreferences();Check(draft.GameOverlay&&draft.GameAnchor==GameOverlayAnchor.TopRight&&draft.Metrics==(GameMetrics.Cpu|GameMetrics.Ram|GameMetrics.Vram|GameMetrics.Clock)&&
                options.HasExplicitChanges&&!options.HasOrdinaryChanges&&draft.Position==original.Position&&writes==0,label+" all game changes are explicit drafts; unrelated dock untouched");
            Layout(root,w,h);Check(options.Save.Visibility==Visibility.Visible&&options.Save.IsEnabled,label+" explicit Apply is visible and enabled");
            Snap(root,"settings-draft-"+label,dpi);
            var reopen=options.CaptureReopenState();bool fail=true;Preferences? persisted=null;int applied=0;
            var next=new Options(original,autoApply:true,startupReader:()=>Task.FromResult(false),checkedPersist:(desired,baseline)=>
            {writes++;if(fail)return Task.FromException<Preferences>(new IOException("fixture persistence failure"));persisted=desired;return Task.FromResult(desired);});
            next.Applied+=(_,_)=>applied++;
            next.RestoreReopenState(reopen);Check(next.CapturePreferences().GameAnchor==draft.GameAnchor&&next.CapturePreferences().Metrics==draft.Metrics&&next.CapturePreferences().GameOverlay&&writes==0,label+" unsaved anchor/metrics/opt-in survive editor rebuild without commit");
            root.Child=next;next.PrepareLayout(w-24);Layout(root,w,h);
            Check(!next.SaveDraftAsync().GetAwaiter().GetResult()&&writes==1&&applied==0&&persisted==null&&next.HasExplicitChanges&&next.Error.Text.Length>0,label+" unsuccessful explicit persistence retains draft, never applies game settings");
            if(narrow&&dpi==1.5){Layout(root,w,h);Snap(root,"settings-failed-"+label,dpi);}
            fail=false;Check(next.SaveDraftAsync().GetAwaiter().GetResult()&&writes==2&&applied==1&&persisted is {GameOverlay:true,GameAnchor:GameOverlayAnchor.TopRight}&&
                persisted.Metrics==draft.Metrics&&persisted.Position==original.Position&&!next.HasExplicitChanges,label+" explicit Retry commits anchor/metrics/opt-in once, normal dock untouched");
            Check(!next.SaveDraftAsync().GetAwaiter().GetResult()&&writes==2&&applied==1,label+" no duplicate Apply after persistence");
            root.Child=null;
        }
    }
    static void NativeStrip()
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        const ulong gib=1024ul*1024*1024;
        foreach(bool english in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            // Detached native capsule only. No Show(), native collector, game
            // process, shortcut registration, device or live display access.
            var shell=new Capsule(Path.Combine("artifacts","compact-overlay-fixture-storage"),dismissOnOutsideClick:false);
            try
            {
                var originalDock=new DockPosition("synthetic-screen",DockEdge.Left,true);
                shell.Configure(new Preferences(English:english,SectionFirst:true,GameOverlay:true,Metrics:GameMetrics.Performance,GameAnchor:GameOverlayAnchor.TopRight,AutoClipboard:false,Position:originalDock));
                shell.SetDock(originalDock);shell.CapsuleMode=CapsuleStyle.Notch;
                var strip=(GameStrip)typeof(Capsule).GetField("gameStrip",hidden)!.GetValue(shell)!;
                TextBlock Value(GameMetrics metric)=>((Grid)strip.Children.OfType<FrameworkElement>().Single(e=>Equals(e.Tag,metric))).Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().Last();
                var fixture=new GameOverlaySnapshot(GameMetrics.Performance,new(42,96,70,null),new(19*gib/2,16*gib),null,false);
                strip.Run(GameMetrics.Performance);strip.Render(fixture);
                Check(strip.StripWidth==340&&Value(GameMetrics.Cpu).Text=="42%"&&Value(GameMetrics.Gpu).Text=="96%"&&Value(GameMetrics.Ram).Text=="70%"&&
                    Value(GameMetrics.Vram).Text.Contains(english?"9.5/16":"9,5/16"),"verified four-metric synthetic data matches approved compact format");
                strip.Render(fixture with {VerifiedVram=new(0,32ul*1024*1024)});
                Check(Value(GameMetrics.Vram).Text.StartsWith("0/32 "),"small verified shared-adapter total retains precise native units instead of 0/0 GiB");
                strip.Render(fixture with {VerifiedVram=new(1ul,16*gib)});
                Check(Value(GameMetrics.Vram).Text.StartsWith(english?"<0.1/16":"<0,1/16"),"nonzero sub-resolution verified usage is reported as less than 0.1, never falsely zero");
                strip.Render(new(GameMetrics.Performance,default,default,null,false));
                Check(strip.StripWidth==340&&new[]{GameMetrics.Cpu,GameMetrics.Gpu,GameMetrics.Ram,GameMetrics.Vram}.All(m=>Value(m).Text=="—"),"missing actual values stay unknown with stable width");
                strip.Render(fixture);typeof(Capsule).GetField("gameActive",hidden)!.SetValue(shell,true);
                foreach(var element in shell.Body.Children.OfType<FrameworkElement>())element.Visibility=Visibility.Collapsed;
                shell.GameHost.Visibility=Visibility.Visible;
                shell.Body.Background=(Brush)typeof(Capsule).GetField("GameBackground",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
                void SetSpring(string field,double target){var spring=(WinNotch.Animation.Spring)typeof(Capsule).GetField(field,hidden)!.GetValue(shell)!;spring.Target=target;spring.Advance(2);}
                SetSpring("width",GameOverlayLayout.WidthFor(strip.StripWidth,false));SetSpring("height",GameOverlayLayout.Height);SetSpring("radius",GameOverlayLayout.Radius);SetSpring("attachment",0);
                typeof(Capsule).GetMethod("DrawMask",hidden)!.Invoke(shell,null);
                var body=shell.Body;body.RenderTransform=Transform.Identity;VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(dpi,dpi));
                Layout(body,952,376);var bounds=body.Clip.Bounds;
                Check(!shell.IsVisible&&shell.Position==originalDock&&Math.Abs(bounds.Width-360)<.1&&Math.Abs(bounds.Height-30)<.1&&shell.GameFrame.Visibility==Visibility.Visible&&
                    !shell.GameHost.IsHitTestVisible&&!strip.IsHitTestVisible,"native game shell is real compact 360x30 and passive; ordinary side dock unchanged");
                foreach(var cell in strip.Children.OfType<FrameworkElement>())
                {
                    var at=cell.TranslatePoint(new Point(),body);
                    Check(at.X>=bounds.Left&&at.X+cell.ActualWidth<=bounds.Right+.5&&at.Y>=bounds.Top&&at.Y+cell.ActualHeight<=bounds.Bottom+.5,"actual data cell fully within the compact clip");
                }
                var image=new RenderTargetBitmap((int)Math.Ceiling(952*dpi),(int)Math.Ceiling(376*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);image.Render(body);
                var crop=new CroppedBitmap(image,new Int32Rect((int)Math.Round(bounds.Left*dpi),(int)Math.Round(bounds.Top*dpi),(int)Math.Round(bounds.Width*dpi),(int)Math.Round(bounds.Height*dpi)));
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(crop));using(var output=File.Create($"artifacts/compact-game-overlay-native-{(english?"en":"ru")}-{dpi*100:0}.png"))png.Save(output);
                var low=new PeripheralCharge.Reading("fixture","Fixture mouse",9,0);
                strip.Run(GameMetrics.Battery);strip.Render(new(GameMetrics.Battery,default,default,null,true));
                Check(strip.StripWidth==0&&strip.Children.Count==0,"healthy device battery never produces a misleading badge");
                strip.Render(new(GameMetrics.Battery,default,default,low,true));
                Check(strip.StripWidth>0&&Value(GameMetrics.Battery).Text=="9%"&&AutomationProperties.GetName((FrameworkElement)strip.Children[0]).Contains("Fixture mouse"),"only actual low battery creates a compact identified badge");
                strip.Render(new(GameMetrics.Battery,default,default,null,false));Check(strip.StripWidth==0&&strip.Children.Count==0,"unknown/removed low battery clears the badge instead of retaining old state");
                typeof(Capsule).GetField("gameActive",hidden)!.SetValue(shell,false);
            }
            finally{shell.Close();}
        }
    }
    internal static void Run()
    {
        checks=0;Geometry();Settings();NativeStrip();Console.WriteLine($"PASS compact overlay {checks}");
    }
}
