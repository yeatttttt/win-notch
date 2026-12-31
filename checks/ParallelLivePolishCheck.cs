using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border; using ListBox=System.Windows.Controls.ListBox; using Button=System.Windows.Controls.Button;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;

internal static class ParallelLivePolishCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Parallel live polish: "+label);checks++;Console.WriteLine("OK Parallel live polish "+label);}
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static Border Host(FrameworkElement child,bool english,double dpi)
    {
        var root=new Border{Child=child,Background=Brushes.Black,Padding=new(10),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,1);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));return root;
    }
    static void Layout(Border root,double width,double height)
    {root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}
    static void Snap(Border root,string name,double dpi)
    {
        Directory.CreateDirectory("artifacts");
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create("artifacts/live-polish-"+name+".png");png.Save(output);
    }
    static string Hex(Brush? brush)=>brush is SolidColorBrush value?value.Color.ToString():"none";
    static void ClipboardFiles()
    {
        // Detached visual fixture: injected snippet records, local dummy metadata,
        // never Clipboard.GetData, file opening, shell association or icon handlers.
        foreach(bool english in new[]{false,true})foreach(bool narrow in new[]{false,true})
        foreach(bool impulse in new[]{false,true})foreach(double dpi in new[]{1d,1.5})
        {
            var root=Host(new Border(),english,dpi);var clips=new List<ClipBoardPage.Snippet>{new("const value=42;",0,false),new("https://example.test",0,false),new("Release notes",0,true)};
            var catalog=ClipboardGroupCatalog.Memory();
            var clip=new ClipBoardPage(clips,true,catalog,impulse,parallel:true);
            var files=new FileShelf(Path.Combine("artifacts","not-a-live-shelf"));
            var view=new TransferPage(clip,files,true,impulse,parallel:true);
            var list=(ListBox)typeof(FileShelf).GetField("list",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(files)!;
            FileShelf.Tile[] tiles=[
                new("synthetic.pdf","Synthetic.pdf","\uEA90","#FF7979","PDF"){Size="12 KB"},
                new("synthetic.xlsx","Synthetic.xlsx","\uE80A","#53DA98","XLSX"){Size="28 KB"},
                new("synthetic.docx","Synthetic.docx","\uE8A5","#76AEFF","DOCX"){Size="84 KB"},
                new("synthetic.png","Synthetic.png","\uEB9F","#BF98FF","PNG"){Size="100 KB"}];
            list.ItemsSource=tiles;
            root.Child=view;double width=narrow?346:744;Layout(root,width,224);Layout(root,width,224);
            string label=$"{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{(impulse?"impulse":"classic")}-{dpi*100:0}";
            var marks=Find<FrameworkElement>(clip).Where(x=>Equals(x.Tag,"category-marker")).ToArray();
            Check(marks.Length==clips.Count&&marks.All(mark=>mark.Parent is DockPanel row&&DockPanel.GetDock(mark)==Dock.Left&&
                mark.TranslatePoint(new Point(mark.ActualWidth,0),row).X<=row.Children.OfType<Button>().Single(b=>Equals(b.Tag,"clip-row")).TranslatePoint(new Point(),row).X+.5&&
                AutomationProperties.GetName(mark).Length>0),label+" each semantic category mark precedes its snippet");
            Check(marks.All(mark=>mark is Border{Width:3,Height:15}),label+" both saved palettes use the same compact row rail");
            var groupDots=Find<System.Windows.Shapes.Ellipse>(clip).Where(x=>Equals(x.Tag,"filter-category-marker")).ToArray();
            Check(groupDots.Length>0&&groupDots.All(dot=>dot.Width==6&&dot.Height==6)&&marks.Cast<Border>().All(rail=>groupDots.Any(dot=>Hex(dot.Fill)==Hex(rail.Background))),
                label+" group tabs keep independent circular dots and matching category ink");
            Snap(root,"clipboard-"+label,dpi);
            if(narrow){view.SelectFiles(true);Layout(root,width,224);}
            var glyphs=Find<TextBlock>(files).Where(t=>tiles.Any(tile=>tile.Glyph==t.Text)).ToArray();
            Check(tiles.All(tile=>glyphs.Any(g=>g.Text==tile.Glyph&&Hex(g.Foreground)==(impulse?"#FF"+tile.ImpulseColor[1..]:"#FF"+tile.Color[1..]))),label+" actual distinct type colors and glyphs");
            list.SelectedItem=tiles[1];Layout(root,width,224);
            var container=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(tiles[1]);
            var rowBorder=(Border)container.Template.FindName("Row",container);
            Check(ReferenceEquals(container.Content,tiles[1])&&Hex(rowBorder.Background)=="#FF323232"&&
                list.SelectedItems.Count==1,label+" visibly selected row with no file side effect");
            Check(container.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsMouseOverProperty&&
                t.Setters.OfType<Setter>().Any(s=>s.Property==Border.BackgroundProperty&&Hex(s.Value as Brush)=="#FF242424")),label+" meaningful hover is distinct from selection");
            Snap(root,"files-"+label,dpi);root.Child=null;
        }
    }
    static void Devices()
    {
        foreach(bool english in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.5})
        {
            var root=Host(new Border(),english,dpi);int open=0,hardware=0;
            using var provider=new WinNotch.Headphones.SonyHeadphoneProvider(System.Windows.Threading.Dispatcher.CurrentDispatcher,
                (_,_)=>{hardware++;throw new InvalidOperationException("Hardware forbidden in synthetic fixture");},seenMarker:"unused-synthetic-marker");
            using var devices=new Batteries(provider,()=>open++,parallel:true);
            var readings=new Batteries.DeviceReading[]{
                new("mouse","Fixture mouse",84),new("older","WH-1000XM5",42),
                new("sony","WH-1000XM6",null,Connected:false),new("keyboard","Fixture keyboard",70),new("speaker","Fixture speaker",null,Powered:true)};
            devices.RenderSnapshot(readings,[]);
            root.Child=devices;double width=narrow?346:744;Layout(root,width,devices.HeightAt(width-20)+20);
            var cards=Find<DeviceCard>(devices).ToArray();
            var actions=Find<Button>(devices).Where(x=>Equals(x.Tag,"device-open-sony")).ToArray();
            string label=$"{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
            Check(cards.Length==readings.Length&&actions.Length==1&&actions[0].IsEnabled&&actions[0].Focusable&&
                AutomationProperties.GetName(actions[0]).Contains("WH-1000XM6")&&
                AutomationProperties.GetHelpText(actions[0]).Contains(english?"Right-click":"ПКМ"),
                label+" single recognized Sony direct action and type override hint");
            Check(cards.All(c=>Find<Grid>(c).Any(g=>Equals(g.Tag,"device-ring")&&Math.Abs(g.ActualWidth-68)<.5))&&
                !Find<Button>(devices).Any(x=>Equals(x.Tag,"device-detail-action"))&&hardware==0&&open==0,
                label+" unchanged real ring geometry, no legacy gear or physical request");
            var action=actions.Single();action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(open==1&&hardware==0&&cards.All(c=>AutomationProperties.GetHelpText(c).Contains(english?"Right-click":"ПКМ")),
                label+" direct offline Sony callback exactly once, ordinary cards only override hint");
            Snap(root,"devices-"+label,dpi);root.Child=null;
        }
    }

    static void Quotas()
    {
        foreach(bool english in new[]{false,true})foreach(bool side in new[]{false,true})foreach(double dpi in new[]{1d,1.5})
        {
            var root=Host(new Border(),english,dpi);
            var pair=new QuotaPair(side){Density=WinNotch.Settings.CollapsedDensity.Detailed};
            pair.Update([new WinNotch.Integration.CodexLimits.Window(69,300,null),new WinNotch.Integration.CodexLimits.Window(84,10080,null)],false);
            root.Child=pair;Layout(root,side?64:200,side?74:50);
            var name=(TextBlock)pair.Children[1];var value=(TextBlock)pair.Children[2];
            string label=$"{(english?"en":"ru")}-{(side?"side":"top")}-{dpi*100:0}";
            double Baseline(TextBlock t)=>t.TranslatePoint(new Point(0,t.BaselineOffset),root).Y;
            double Center(TextBlock t)=>t.TranslatePoint(new Point(t.ActualWidth/2,0),root).X;
            Check(name.Text=="Codex"&&value.Text=="69%"&&name.FontSize==value.FontSize&&
                (side?Math.Abs(Center(name)-Center(value))<=.7:Math.Abs(Baseline(name)-Baseline(value))<=.7),
                label+" detailed Codex and actual minimum align on shared baseline/center");
            Snap(root,"quota-"+label,dpi);
            pair.Density=WinNotch.Settings.CollapsedDensity.Standard;Check(name.Visibility==Visibility.Collapsed&&value.Visibility==Visibility.Visible,label+" M keeps actual percentage");
            pair.Density=WinNotch.Settings.CollapsedDensity.Compact;Check(name.Visibility==Visibility.Collapsed&&value.Visibility==Visibility.Collapsed,label+" S keeps indicators only");
            root.Child=null;
        }
    }

    static void GameOverlay()
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        foreach(bool english in new[]{false,true})
        {
            // Actual native capsule and GameStrip: no HWND shown, no SetGameActive,
            // no Run(metrics), no game process, no sensor or battery collector.
            var shell=new Capsule(Path.Combine("artifacts","game-overlay-fixture-storage"),dismissOnOutsideClick:false);
            try
            {
                shell.CapsuleMode=WinNotch.Settings.CapsuleStyle.Notch;
                shell.Configure(new WinNotch.Settings.Preferences(SectionFirst:true,AutoClipboard:false,English:english,Accent:6,GameOverlay:true,Metrics:WinNotch.Settings.GameMetrics.All));
                var strip=(GameStrip)typeof(Capsule).GetField("gameStrip",hidden)!.GetValue(shell)!;
                strip.Run(WinNotch.Settings.GameMetrics.All);
                strip.Render(new WinNotch.Integration.GameOverlaySnapshot(WinNotch.Settings.GameMetrics.All,new(36,89,64,4100),new(9ul*1024*1024*1024,16ul*1024*1024*1024),new("fixture","Fixture device",15,0),true));
                Check(!shell.IsVisible&&strip.BatteryReading=="15%"&&!typeof(GameStrip).GetFields(hidden).Any(f=>f.FieldType==typeof(System.Windows.Threading.DispatcherTimer)||f.FieldType==typeof(WinNotch.Integration.PerformanceSample)),
                    "game overlay evidence uses only actual WPF presentation; no native sampler or timer in GameStrip");
                foreach(var element in shell.Body.Children.OfType<FrameworkElement>())element.Visibility=Visibility.Collapsed;
                shell.GameHost.Visibility=Visibility.Visible;
                typeof(Capsule).GetField("gameActive",hidden)!.SetValue(shell,true);
                shell.Body.Background=(Brush)typeof(Capsule).GetField("GameBackground",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
                void SetSpring(string field,double target){var spring=(WinNotch.Animation.Spring)typeof(Capsule).GetField(field,hidden)!.GetValue(shell)!;spring.Target=target;spring.Advance(2);}
                SetSpring("width",WinNotch.Windowing.GameOverlayLayout.WidthFor(strip.StripWidth,false));SetSpring("height",WinNotch.Windowing.GameOverlayLayout.Height);SetSpring("radius",10);SetSpring("attachment",0);
                typeof(Capsule).GetMethod("DrawMask",hidden)!.Invoke(shell,null);
                var body=shell.Body;body.RenderTransform=Transform.Identity;
                double dpi=english?1.5:1;VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(dpi,dpi));
                body.Measure(new Size(952,376));body.Arrange(new Rect(0,0,952,376));body.UpdateLayout();
                var bounds=body.Clip.Bounds;Check(Math.Abs(bounds.Width-(WinNotch.Windowing.GameOverlayLayout.WidthFor(strip.StripWidth,false)))<.1&&Math.Abs(bounds.Height-WinNotch.Windowing.GameOverlayLayout.Height)<.1,
                    "game preview uses exact current capsule geometry");
                var image=new RenderTargetBitmap((int)Math.Ceiling(952*dpi),(int)Math.Ceiling(376*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
                image.Render(body);
                var cropped=new CroppedBitmap(image,new Int32Rect((int)Math.Floor((bounds.Left-5)*dpi),
                    (int)Math.Max(0,Math.Floor((bounds.Top-3)*dpi)),(int)Math.Ceiling((bounds.Width+10)*dpi),(int)Math.Ceiling((bounds.Height+6)*dpi)));
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(cropped));
                using var output=File.Create($"artifacts/live-polish-game-overlay-{(english?"en":"ru")}-{dpi*100:0}.png");png.Save(output);
                typeof(Capsule).GetField("gameActive",hidden)!.SetValue(shell,false);
            }
            finally{shell.Close();}
        }
    }

    internal sealed class RecordingClockFixture:TimeProvider
    {
        long ticks;public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>ticks;
        internal void Advance(TimeSpan span)=>ticks+=span.Ticks;
    }
    static void RecordingChrome()
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
        foreach(bool english in new[]{false,true})
        {
            var clock=new RecordingClockFixture();bool visible=true;
            var shell=new Capsule(Path.Combine("artifacts","recording-chrome-fixture-storage"),dismissOnOutsideClick:false,
                recordingTimeProvider:clock,recordingVisibility:()=>visible);
            try
            {
                shell.CapsuleMode=WinNotch.Settings.CapsuleStyle.Notch;
                var prefs=new WinNotch.Settings.Preferences(SectionFirst:true,AutoClipboard:false,English:english,Accent:6,
                    Density:WinNotch.Settings.CollapsedDensity.Standard,GameOverlay:false,Strip:WinNotch.Settings.StripWidgets.Clock|WinNotch.Settings.StripWidgets.Codex);
                var readings=new Readings(shell.Feeds){Height=30,VerticalAlignment=VerticalAlignment.Top};
                typeof(Capsule).GetField("readings",hidden)!.SetValue(shell,readings); shell.Body.Children.Insert(0,readings);
                shell.Feeds.GetType().GetProperty("CodexInstalled",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(shell.Feeds,true);
                shell.Feeds.GetType().GetProperty("Limits",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(shell.Feeds,new WinNotch.Integration.CodexLimits.Window[]{new(69,300,null),new(84,10080,null)});
                shell.Configure(prefs);
                foreach(var edge in new[]{WinNotch.Settings.DockEdge.Top,WinNotch.Settings.DockEdge.Bottom,WinNotch.Settings.DockEdge.Left,WinNotch.Settings.DockEdge.Right})
                foreach(var density in new[]{WinNotch.Settings.CollapsedDensity.Compact,WinNotch.Settings.CollapsedDensity.Standard,WinNotch.Settings.CollapsedDensity.Detailed})
                {
                    bool side=edge is WinNotch.Settings.DockEdge.Left or WinNotch.Settings.DockEdge.Right;shell.Configure(prefs with{Density=density});
                    shell.SetDock(new WinNotch.Settings.DockPosition("Fixture",edge,true));
                    double dpi=side?1.5:edge==WinNotch.Settings.DockEdge.Bottom?1.25:1;
                    string label=$"{(english?"en":"ru")}-{edge.ToString().ToLowerInvariant()}-{density.ToString().ToLowerInvariant()}-{dpi*100:0}";
                    var progress=new WinNotch.Integration.RecordingProgress(clock);
                    shell.ShowRecording(true,false,progress);
                    clock.Advance(TimeSpan.FromSeconds(4));shell.RefreshRecordingElapsed();
                    Check(shell.RecordingElapsedLabel.Text=="—:—",label+" no invented recording duration before first accepted frame");
                    progress.FirstFrame();clock.Advance(TimeSpan.FromSeconds(77));shell.RefreshRecordingElapsed();
                    capture.Invoke(null,[shell,"live-polish-recording-active-"+label,side,dpi,null]);
                    var stop=shell.RecordingStop;var bounds=stop.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),stop.RenderSize));
                    var clip=shell.Body.Clip.Bounds;double nominalRight=(shell.Body.Width+((WinNotch.Animation.Spring)typeof(Capsule).GetField("width",hidden)!.GetValue(shell)!).Target)/2;
                    Check(stop.Visibility==Visibility.Visible&&stop.IsHitTestVisible&&Math.Abs(stop.ActualWidth-26)<.5&&
                        Math.Abs(stop.ActualHeight-26)<.5&&Hex(stop.Background)=="#00FFFFFF"&&
                        shell.RecordingStopGlyph.ActualWidth>=13.5&&Math.Abs(nominalRight-bounds.Right-3)<=.6&&clip.Contains(new Point(bounds.Left+13,bounds.Top+13)),
                        label+$" visible red Stop with full existing hit target and balanced edge inset {stop.ActualWidth}/{stop.ActualHeight} {Hex(stop.Background)} {shell.RecordingStopGlyph.ActualWidth} gap {nominalRight-bounds.Right}");
                    var elapsed=shell.RecordingElapsedLabel;
                    var elapsedBounds=elapsed.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),elapsed.RenderSize));
                    Check(elapsed.Text=="01:17"&&elapsed.Visibility==Visibility.Visible&&!elapsed.IsHitTestVisible&&
                        bounds.Left-elapsedBounds.Right is >=-.5 and <=9&&clip.Contains(new Point(elapsedBounds.Left+elapsedBounds.Width/2,elapsedBounds.Top+elapsedBounds.Height/2))&&
                        (!side||Math.Abs(shell.RecordingElapsedRotation.Angle)==90),label+" measured elapsed alongside Stop, upright on side");
                    shell.SetGameActive(true);
                    Check(shell.RecordingIndicatorLabel.Text.Contains("01:17")&&!shell.RecordingIndicator.IsHitTestVisible&&
                        shell.RecordingStop.Visibility==Visibility.Collapsed,label+" passive game REC carries actual elapsed and does not offer a fake click");
                    shell.SetGameActive(false);shell.UpdateShape();
                    progress.Stop();clock.Advance(TimeSpan.FromSeconds(5));shell.RefreshRecordingElapsed();
                    Check(elapsed.Text=="01:17",label+" Stop freezes elapsed during file finalization");
                    int revealed=0;shell.RecordingSaved(()=>revealed++);
                    Check(shell.SavedClip.Visibility==Visibility.Collapsed,label+" no saved action while recording active");
                    shell.ShowRecording(false,false);
                    shell.RecordingSaved(()=>revealed++);
                    shell.UpdateShape();capture.Invoke(null,[shell,"live-polish-recording-saved-"+label,side,dpi,null]);
                    Check(shell.SavedClip.Visibility==Visibility.Visible&&Hex(shell.SavedClip.Background)=="#00FFFFFF"&&
                        (!side||Math.Abs(shell.SavedClipRotation.Angle)==90)&&
                        shell.SavedClipLabel.Visibility==(side&&density==WinNotch.Settings.CollapsedDensity.Compact?Visibility.Collapsed:Visibility.Visible)&&
                        shell.SavedClipLabel.Text==(side?Ui.Pick("Готово","Saved"):Ui.Pick("Запись завершена","Recording complete")),
                        label+" black Complete surface, upright side confirmation");
                    Check(revealed==0&&shell.SavedClip.ToolTip as string==Ui.Pick("Показать видео в Проводнике","Show video in File Explorer")&&AutomationProperties.GetName(shell.SavedClip).Contains(Ui.Pick("Запись завершена","Recording complete")),label+" full reveal tooltip and accessible completion even for side short label");
                    clock.Advance(TimeSpan.FromMilliseconds(4999));
                    Check(!shell.ExpireSavedClip()&&shell.SavedClip.Visibility==Visibility.Visible,label+" actual public completion remains actionable before five seconds");
                    shell.SavedClip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    shell.SavedClip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(revealed==1&&shell.SavedClip.Visibility==Visibility.Collapsed,label+" explicit completion click delivers the synthetic callback exactly once");
                    shell.RecordingSaved(()=>revealed++);clock.Advance(TimeSpan.FromSeconds(5));
                    Check(shell.ExpireSavedClip()&&shell.SavedClip.Visibility==Visibility.Collapsed,label+" actual public completion expires at five seconds");
                    shell.SavedClip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(revealed==1,label+" expiry prevents stale reveal");
                    visible=false;shell.RecordingSaved(()=>revealed++);visible=true;
                    Check(shell.SavedClip.Visibility==Visibility.Collapsed,label+" hidden completion does not install stale action");
                }
            }
            finally{shell.Close();}
        }
    }

    internal static void FirstAppearance()
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var animation=Capsule.FirstAppearanceTimeline();
        var channels=animation.Children.Cast<System.Windows.Media.Animation.DoubleAnimation>().ToArray();
        Check(animation.Duration.TimeSpan==TimeSpan.FromMilliseconds(260)&&
            channels.Select(c=>c.From).SequenceEqual(new double?[]{.45,.92,.82})&&channels.All(c=>c.To==1&&
            c.Duration.TimeSpan==animation.Duration.TimeSpan&&c.FillBehavior==System.Windows.Media.Animation.FillBehavior.Stop&&
            c.EasingFunction is System.Windows.Media.Animation.CubicEase{EasingMode:System.Windows.Media.Animation.EasingMode.EaseOut}),
            "first appearance has coordinated 260ms native eased opacity and anchored micro-scale");
        var easing=channels[0].EasingFunction;
        Check(easing.Ease(.25)>.55&&easing.Ease(.25)-easing.Ease(0)>easing.Ease(1)-easing.Ease(.75)&&
            Enumerable.Range(0,100).All(i=>easing.Ease(i/100d)<=easing.Ease((i+1)/100d)&&easing.Ease(i/100d)<=1),
            "first appearance accelerates visibly early then settles monotonically, no linear or overshoot");
        foreach(var (en,edge,dpi,motion,style) in new[]{
            (false,WinNotch.Settings.DockEdge.Top,1d,true,WinNotch.Settings.CapsuleStyle.Notch),
            (true,WinNotch.Settings.DockEdge.Left,1.25,true,WinNotch.Settings.CapsuleStyle.Notch),
            (false,WinNotch.Settings.DockEdge.Right,1.5,true,WinNotch.Settings.CapsuleStyle.Notch),
            (true,WinNotch.Settings.DockEdge.Bottom,1.25,true,WinNotch.Settings.CapsuleStyle.Island),
            (true,WinNotch.Settings.DockEdge.Top,1.5,false,WinNotch.Settings.CapsuleStyle.Island)})
        {
            var shell=new Capsule(Path.Combine("artifacts","appearance-fixture-storage"),dismissOnOutsideClick:false);
            try
            {
                var readings=new Readings(shell.Feeds){Height=30,VerticalAlignment=VerticalAlignment.Top};
                typeof(Capsule).GetField("readings",hidden)!.SetValue(shell,readings);shell.Body.Children.Insert(0,readings);
                shell.Configure(new WinNotch.Settings.Preferences(SectionFirst:true,AutoClipboard:false,GameOverlay:false,English:en,Strip:WinNotch.Settings.StripWidgets.Clock));
                shell.CapsuleMode=style;
                shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",edge,true));
                string key=$"{(en?"en":"ru")}-{edge}-{dpi*100:0}";
                typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(
                    null,[shell,"startup-settled-"+key,edge is WinNotch.Settings.DockEdge.Left or WinNotch.Settings.DockEdge.Right,dpi,null]);
                var body=shell.Body;var root=(FrameworkElement)shell.Content;var transform=(TransformGroup)body.RenderTransform;
                var scale=(ScaleTransform)transform.Children[0];var placement=(MatrixTransform)transform.Children[2];
                var settledPlacement=placement.Matrix;var clip=body.Clip;var clipBounds=clip.Bounds;bool interactive=body.IsHitTestVisible;
                var settled=body.TransformToAncestor(root).TransformBounds(clipBounds);
                bool side=edge is WinNotch.Settings.DockEdge.Left or WinNotch.Settings.DockEdge.Right;
                double facing(Rect r)=>edge switch{WinNotch.Settings.DockEdge.Left=>r.Left,WinNotch.Settings.DockEdge.Right=>r.Right,
                    WinNotch.Settings.DockEdge.Bottom=>r.Bottom,_=>r.Top};
                bool geometrySame()=>ReferenceEquals(body.RenderTransform,transform)&&ReferenceEquals(body.Clip,clip)&&clip.Bounds==clipBounds&&
                    placement.Matrix==settledPlacement&&body.IsHitTestVisible==interactive&&!shell.Sliding&&!shell.IsVisible;
                bool reset()=>!body.HasAnimatedProperties&&!scale.HasAnimatedProperties&&body.Opacity==1&&scale.Value.IsIdentity&&
                    shell.StartFirstAppearanceFrame()==null;
                int left=Math.Max(0,(int)Math.Floor((settled.Left-3)*dpi)),top=Math.Max(0,(int)Math.Floor((settled.Top-3)*dpi));
                int right=Math.Min((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling((settled.Right+3)*dpi)),
                    bottom=Math.Min((int)Math.Ceiling(root.ActualHeight*dpi),(int)Math.Ceiling((settled.Bottom+3)*dpi));
                (int Alpha,Rect Bounds) Render(string phase)
                {
                    var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    // Fixed settled crop for every frame; no recropping to hide movement.
                    var frame=new CroppedBitmap(bmp,new Int32Rect(left,top,right-left,bottom-top));
                    var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
                    using var output=File.Create("artifacts/live-polish-startup-"+key+"-"+phase+".png");png.Save(output);
                    return(Enumerable.Range(0,pixels.Length/4).Max(i=>(int)pixels[4*i+3]),body.TransformToAncestor(root).TransformBounds(clipBounds));
                }
                bool started=shell.BeginFirstAppearance(motion);
                Check(!motion||!body.HasAnimatedProperties&&body.Opacity==.45&&scale.ScaleX==.92&&scale.ScaleY==.82,
                    "first appearance waits visibly at its initial opacity until the first rendering frame");
                var first=Render("first");
                Check(started==motion&&geometrySame(),"first appearance leaves canonical mask, placement and hit-test state unchanged");
                Check(!shell.BeginFirstAppearance(true),"first appearance is consumed; repeated show and fold cannot restart motion");
                var clock=shell.StartFirstAppearanceFrame();
                if(motion)
                {
                    Check(clock!=null&&first.Alpha is >=110 and <=120&&body.HasAnimatedProperties&&scale.HasAnimatedProperties,
                        "pending actual initial pixels and both native motion channels are visible");
                    Check(Math.Abs(facing(first.Bounds)-facing(settled))<.1&&
                        Math.Abs((side?first.Bounds.Height/settled.Height:first.Bounds.Width/settled.Width)-.92)<.001&&
                        Math.Abs((side?first.Bounds.Width/settled.Width:first.Bounds.Height/settled.Height)-.82)<.001,
                        "edge-facing anchor stays fixed while capsule grows inward at actual DPI");
                    var localCenter=new Point(clipBounds.Left+clipBounds.Width/2,clipBounds.Top+clipBounds.Height/2);
                    var visualCenter=body.TransformToAncestor(root).Transform(localCenter);
                    Check(body.Clip.FillContains(root.TransformToDescendant(body).Transform(visualCenter))&&interactive,
                        "transformed visible center remains a real capsule hit target");
                    clock!.Controller!.Pause();
                    void Seek(double ms)=>clock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms),System.Windows.Media.Animation.TimeSeekOrigin.BeginTime);
                    Seek(65);var early=Render("early");
                    Seek(130);var mid=Render("middle");
                    Seek(260);var final=Render("final");
                    Check(early.Alpha>first.Alpha+50&&mid.Alpha>early.Alpha&&final.Alpha>=250&&
                        Math.Abs(facing(early.Bounds)-facing(settled))<.1&&Math.Abs(facing(mid.Bounds)-facing(settled))<.1&&
                        Math.Abs(final.Bounds.Width-settled.Width)<.1&&Math.Abs(final.Bounds.Height-settled.Height)<.1&&geometrySame(),
                        "actual first-frame fade has distinct initial, intermediate and fully visible pixels");
                    shell.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Check(reset(),"completed native timeline detaches all clocks and restores exact scale and opacity");
                }
                else Check(clock==null&&first.Alpha>=250&&first.Bounds==settled&&reset(),
                    "reduced motion paints fully opaque immediately and never starts clock");
                shell.Toggle();Check(shell.Expanded&&reset()&&!shell.BeginFirstAppearance(true),
                    "ordinary expand remains responsive and cannot restart first appearance");
            }
            finally{shell.Close();}
        }
        foreach(bool pending in new[]{true,false})
        {
            var shell=new Capsule(Path.Combine("artifacts","appearance-fixture-storage"),dismissOnOutsideClick:false);
            try
            {
                shell.BeginFirstAppearance(true);
                if(!pending)shell.StartFirstAppearanceFrame();
                var input=new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,120)
                    {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseWheelEvent};
                shell.RaiseEvent(input);
                var scale=(ScaleTransform)((TransformGroup)shell.Body.RenderTransform).Children[0];
                Check(!input.Handled&&shell.Body.Opacity==1&&!shell.Body.HasAnimatedProperties&&scale.Value.IsIdentity&&!scale.HasAnimatedProperties&&
                    shell.StartFirstAppearanceFrame()==null&&!shell.BeginFirstAppearance(true),
                    "first real preview input cancels pending or active motion without consuming input or rearming");
            }
            finally{shell.Close();}
        }
        var warmup=new Capsule(Path.Combine("artifacts","appearance-fixture-storage"),dismissOnOutsideClick:false);
        try
        {
            warmup.Configure(new WinNotch.Settings.Preferences(SectionFirst:true,AutoClipboard:false,GameOverlay:false));
            warmup.BeginFirstAppearance(true);
            // Core's ApplicationIdle warm-up builds a hidden initial section.
            // That is not user input or a route change on the visible capsule.
            warmup.EnsureWorkspace();
            Check(warmup.Body.Opacity==.45&&warmup.StartFirstAppearanceFrame()!=null,
                "ordinary hidden workspace warmup does not cancel the one startup animation");
            typeof(Capsule).GetField("wantsVisible",hidden)!.SetValue(warmup,true);
            warmup.SetDesktopVisibility(false,false);
            var hiddenScale=(ScaleTransform)((TransformGroup)warmup.Body.RenderTransform).Children[0];
            Check(!warmup.Body.HasAnimatedProperties&&warmup.Body.Opacity==1&&hiddenScale.Value.IsIdentity&&!hiddenScale.HasAnimatedProperties&&
                warmup.StartFirstAppearanceFrame()==null&&!warmup.BeginFirstAppearance(true),
                "hide cancels fade to full opacity without rearming first appearance");
        }
        finally{warmup.Close();}
        var closing=new Capsule(Path.Combine("artifacts","appearance-fixture-storage"),dismissOnOutsideClick:false);
        closing.BeginFirstAppearance(true);closing.StartFirstAppearanceFrame();closing.Close();
        var closingScale=(ScaleTransform)((TransformGroup)closing.Body.RenderTransform).Children[0];
        Check(!closing.Body.HasAnimatedProperties&&closing.Body.Opacity==1&&closingScale.Value.IsIdentity&&!closingScale.HasAnimatedProperties&&
            closing.StartFirstAppearanceFrame()==null&&!closing.BeginFirstAppearance(true),
            "window close detaches startup animation clocks and cannot rearm");
    }
    static void RecordingProgressChecks()
    {
        var clock=new RecordingClockFixture();var progress=new WinNotch.Integration.RecordingProgress(clock);
        clock.Advance(TimeSpan.FromSeconds(12));progress.Stop();progress.FirstFrame();
        Check(progress.Elapsed==null,"Stop before first frame has no fabricated elapsed");
        progress=new WinNotch.Integration.RecordingProgress(clock);progress.FirstFrame();clock.Advance(TimeSpan.FromSeconds(3601));
        progress.FirstFrame();Check(progress.Text=="1:00:01","late repeated frame does not reset elapsed; hours remain accurate");
        progress.Stop();clock.Advance(TimeSpan.FromHours(2));Check(progress.Text=="1:00:01","stopped elapsed does not grow during processing");
        var pinned=(Core.PinnedRecordingView)Core.BuildPinnedRecording(true,()=>throw new InvalidOperationException("No setup while active"),()=>{},progress);
        var label=Find<TextBlock>(pinned).Single(x=>Equals(x.Tag,"pinned-recording-elapsed"));
        Check(label.Text=="1:00:01","actual pinned recording view reads the same elapsed");
        pinned.Refresh("1:00:02");Check(label.Text=="1:00:02","mounted pinned view updates without replacing the editor");
    }

    internal static void RunRecordingFeedback()
    {
        checks=0;RecordingProgressChecks();RecordingChrome();
        Console.WriteLine("Recording feedback passed: "+checks+" (synthetic only)");
    }

    internal static void Run()
    {
        checks=0;ClipboardFiles();Devices();Quotas();GameOverlay();RecordingProgressChecks();RecordingChrome();FirstAppearance();Console.WriteLine("Parallel live polish passed: "+checks+" (synthetic only)");
    }
}