using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using CheckBox=System.Windows.Controls.CheckBox;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelRecordingCheck
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel recording: "+label);
        checks++;Console.WriteLine("OK Parallel recording "+label);
    }
    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));
        var dispatcher=Dispatcher.CurrentDispatcher;
        var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);
        bounded.GetAwaiter().GetResult();
    }
    static T Await<T>(Task<T> task){Await((Task)task);return task.GetAwaiter().GetResult();}
    static void Idle()=>Await(Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task);
    static T Field<T>(object instance,string name)=>(T)instance.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(instance)!;
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    internal static void Run()
    {
        checks=0;
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            foreach(bool english in new[]{false,true})
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                string display1=english?"Display 1":"Экран 1",display2=english?"Display 2":"Экран 2";
                string longWindow=english?"A very long synthetic editor window title with confidential placeholder document text":
                    "Очень длинное синтетическое название окна редактора для проверки адаптивной компоновки";
                CaptureSource[] displays=[
                    new((nint)11,null,display1,english?"1920 × 1080 · Primary":"1920 × 1080 · Основной","synthetic-display-one"),
                    new((nint)12,null,display2,"1080 × 1920","synthetic-display-two")];
                CaptureSource[] windows=[
                    new((nint)21,100,longWindow,"Synthetic editor","synthetic-editor"),
                    new((nint)22,101,english?"Browser window":"Окно браузера","Synthetic browser","synthetic-browser"),
                    new((nint)23,102,english?"Another window":"Другое окно","","synthetic-other")];
                int listed=0,opened=0,delivered=0,nativeStarts=0;
                CaptureSource? actualTarget=null;
                RecordingPlan? actualPlan=null;
                Func<bool,Task<IReadOnlyList<CaptureSource>>> list=monitor=>Task.FromResult<IReadOnlyList<CaptureSource>>(monitor?displays:windows);
                Func<CaptureSource,Task<ConfirmedRecordingSource>> open=source=>Task.FromResult(
                    new ConfirmedRecordingSource((plan,begin)=>{actualPlan=plan;delivered++;}));
                var operations=new RecordingSourceOperations(
                    monitor=>{listed++;return list(monitor);},
                    source=>{opened++;actualTarget=source;return open(source);},
                    RequireVisible:false);
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                var frame=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
                var prefs=new Preferences(VideoHeight:1080,VideoFps:60,VideoMbps:14,RecordSystem:true,RecordMic:false);
                var setup=new RecordingSetup(prefs,true,operations);
                setup.Start+=(_,_,_,_,_,_)=>nativeStarts++; // Must stay zero in this synthetic fixture.
                var picker=setup.SourcePicker!;
                var start=Field<Button>(setup,"startParallel");
                var refresh=Field<Button>(picker,"refreshParallel");
                var displayTab=Field<Button>(picker,"screens");
                var windowTab=Field<Button>(picker,"windows");
                var hint=Field<TextBlock>(picker,"hint");
                var slider=Field<Slider>(setup,"bitrateParallel");
                var system=Field<CheckBox>(setup,"systemParallel");
                var mic=Field<CheckBox>(setup,"micParallel");
                var options=Field<FrameworkElement>(setup,"optionControls");
                var optionPanel=Field<Border>(setup,"parallelOptions");
                root.Child=setup;
                double width=narrow?320:600,height=narrow?520:325;
                void Layout(string phase,bool capture=true,double? w=null,double? h=null)
                {
                    setup.ConfigureParallelWidth((w??width)-20);
                    VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                    frame.Measure(new Size(w??width,h??height));frame.Arrange(new Rect(0,0,w??width,h??height));frame.UpdateLayout();
                    frame.Measure(new Size(w??width,h??height));frame.Arrange(new Rect(0,0,w??width,h??height));frame.UpdateLayout();
                    if(capture&&Directory.Exists("artifacts"))
                    {
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling((w??width)*dpi),(int)Math.Ceiling((h??height)*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                        bitmap.Render(frame);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create($"artifacts/parallel-recording-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                    }
                }
                Button Named(string value)=>Find<Button>(setup).Single(b=>AutomationProperties.GetName(b)==value);
                Button Segment(string title,int value)=>Find<Button>(setup).Single(b=>b.Tag is int n&&n==value&&AutomationProperties.GetName(b).StartsWith(title,StringComparison.Ordinal));

                Layout("loading");
                Check(setup.ParallelPresentation&&picker.PresentationState==SourceChooser.SourceState.Loading&&listed==0&&opened==0&&!start.IsEnabled,
                    "detached loading implies no OS enumeration or auto opening");
                Check(setup.CurrentPlan==new RecordingPlan(true,false,1080,60,14)&&slider.Minimum==2&&slider.Maximum==60,
                    "same genuine persisted defaults and supported bitrate range");
                Check(setup.NarrowParallel==narrow&&picker.ActualWidth>=120&&optionPanel.ActualWidth>=120&&frame.HorizontalOffset==0,
                    "recording setup fits genuine responsive columns at real DPI");
                var p=picker.TranslatePoint(new Point(),setup);var q=optionPanel.TranslatePoint(new Point(),setup);
                Check(narrow?q.Y>=p.Y+picker.ActualHeight:q.X>=p.X+picker.ActualWidth,"source and recording options do not overlap");
                Check(Find<Button>(setup).Count(b=>b.Tag is int)==7&&
                    Find<TextBlock>(setup).Any(t=>t.Text.Contains(english?"System audio includes all apps":"Системный звук включает все приложения")),
                    "all four resolutions and three frame rates, audio scope warning preserved, no invented quality selector");

                var pendingList=new TaskCompletionSource<IReadOnlyList<CaptureSource>>(TaskCreationOptions.RunContinuationsAsynchronously);
                list=_=>pendingList.Task;
                var load=picker.LoadParallelAsync(true);
                Check(picker.PresentationState==SourceChooser.SourceState.Loading&&listed==1&&opened==0&&!start.IsEnabled,
                    "asynchronous list pending does not enable capture");
                pendingList.SetResult(displays);Await(load);Layout("displays");
                Check(picker.PresentationState==SourceChooser.SourceState.Ready&&picker.SelectedSource==null&&!start.IsEnabled&&
                    Named(display1).ToolTip as string==display1&&Named(display2).ToolTip as string==display2,
                    "real source metadata listed; no auto selected target");
                var firstTile=Named(display1);var secondTile=Named(display2);
                Check(firstTile.ActualWidth>80&&secondTile.ActualWidth>80&&firstTile.ActualHeight>=78&&
                    firstTile.TranslatePoint(new Point(),picker).X<secondTile.TranslatePoint(new Point(),picker).X,
                    "two honest equal source tiles remain reachable with no fake screenshots");
                var sourceScroll=Field<ScrollViewer>(picker,"scroll");
                Check(sourceScroll.ScrollableHeight<=1&&sourceScroll.ViewportHeight>=firstTile.ActualHeight&&
                    firstTile.Margin.Left==secondTile.Margin.Right,
                    "two-source setup has balanced tile insets and no phantom source scroll");
                Click(firstTile);Layout("display-selected");
                Check(start.IsEnabled&&picker.SelectedSource==displays[0]&&opened==0&&
                    firstTile.BorderBrush==Parallel.Cpu,"explicit source selection alone never opens item or starts recording");

                list=monitor=>Task.FromResult<IReadOnlyList<CaptureSource>>(monitor?displays:windows);
                Click(windowTab);Idle();Layout("windows");
                Check(picker.PresentationState==SourceChooser.SourceState.Ready&&picker.SelectedSource==null&&!start.IsEnabled,
                    "tab switch resets previous target and disables Start");
                Click(firstTile);
                Check(picker.SelectedSource==null&&!start.IsEnabled&&opened==0,"stale prior tab tile cannot select a source");
                var longTile=Named(longWindow);
                Click(longTile);Layout("window-selected");
                Check(longTile.ToolTip as string==longWindow&&longTile.BorderBrush==Parallel.Cpu&&
                    Find<TextBlock>(longTile).Any(t=>t.Text==longWindow&&t.TextTrimming==TextTrimming.CharacterEllipsis&&t.ActualWidth<=longTile.ActualWidth),
                    "actual long window title trimmed visually, full accessible context kept");
                Check(picker.SelectedSource==windows[0]&&start.IsEnabled&&opened==0,"genuine window selection retained; no capture before Start");

                Click(Segment(english?"Resolution":"Разрешение",2160));
                Click(Segment(english?"Frame rate":"Кадров/с",24));
                slider.Value=55;system.IsChecked=false;mic.IsChecked=true;
                var plan=new RecordingPlan(false,true,2160,24,55);
                Layout("options");
                Check(setup.CurrentPlan==plan&&prefs.VideoHeight==1080&&prefs.VideoFps==60&&prefs.VideoMbps==14&&prefs.RecordSystem&&!prefs.RecordMic,
                    "real controls change only local draft; no preferences or microphone changes before Start");
                Check(start.IsEnabled&&picker.SelectedSource==windows[0]&&Find<TextBlock>(setup).Any(t=>t.Text.StartsWith("55 ",StringComparison.Ordinal)),
                    "bitrate updates while adjusted and target does not jump");
                Layout("reflow",false,narrow?600:320,narrow?325:520);
                Check(setup.CurrentPlan==plan&&picker.SelectedSource==windows[0]&&ReferenceEquals(slider,Field<Slider>(setup,"bitrateParallel")),
                    "adaptive reflow preserves same settings, controls and source identity");
                Layout("options",false);

                var pending=new TaskCompletionSource<ConfirmedRecordingSource>(TaskCreationOptions.RunContinuationsAsynchronously);
                open=_=>pending.Task;
                var begin=setup.RequestParallelRecordingAsync();Layout("opening");
                Check(picker.PresentationState==SourceChooser.SourceState.Opening&&opened==1&&actualTarget==windows[0]&&
                    !start.IsEnabled&&!options.IsEnabled&&!refresh.IsEnabled&&!displayTab.IsEnabled&&delivered==0,
                    "explicit Start checks the exact selected source once, no capture confirmation before actual reply");
                Await(setup.RequestParallelRecordingAsync());
                Check(opened==1,"duplicate Start while checking is ignored");
                // Even a synthetic late change cannot modify the plan already captured on Start.
                slider.Value=2;mic.IsChecked=false;
                pending.SetResult(new ConfirmedRecordingSource((captured,callback)=>{actualPlan=captured;delivered++;}));
                Await(begin);
                Check(delivered==1&&actualPlan==plan&&opened==1&&nativeStarts==0&&options.IsEnabled,
                    "verified exact source delivers the immutable genuine plan exactly once; synthetic metadata creates no OS capture item");

                open=_=>Task.FromException<ConfirmedRecordingSource>(new InvalidOperationException("Synthetic source closed."));
                Await(setup.RequestParallelRecordingAsync());Layout("source-unavailable");
                Check(picker.PresentationState==SourceChooser.SourceState.Unavailable&&picker.SelectedSource==null&&hint.Foreground==Parallel.Danger&&
                    !start.IsEnabled&&delivered==1&&opened==2&&nativeStarts==0&&refresh.IsEnabled,
                    "source closed during confirmation reports no recording and allows real refresh, never dispatches capture");

                // A stale opening completing after route closure must not start.
                Await(picker.LoadParallelAsync(false));Layout("windows",false);
                Click(Named(longWindow));
                pending=new(TaskCreationOptions.RunContinuationsAsynchronously);open=_=>pending.Task;
                var stale=setup.RequestParallelRecordingAsync();
                picker.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                pending.SetResult(new ConfirmedRecordingSource((captured,callback)=>{actualPlan=captured;delivered++;}));
                Await(stale);
                Check(delivered==1&&opened==3&&nativeStarts==0&&!start.IsEnabled,
                    "source confirmation arriving after route unload is ignored completely");

                var oldLoad=new TaskCompletionSource<IReadOnlyList<CaptureSource>>(TaskCreationOptions.RunContinuationsAsynchronously);
                list=monitor=>monitor?oldLoad.Task:Task.FromResult<IReadOnlyList<CaptureSource>>(windows);
                var older=picker.LoadParallelAsync(true);
                Await(picker.LoadParallelAsync(false));
                oldLoad.SetResult(displays);Await(older);Layout("stale-list");
                Check(Find<Button>(picker).Any(b=>AutomationProperties.GetName(b)==longWindow)&&
                    !Find<Button>(picker).Any(b=>AutomationProperties.GetName(b)==display1)&&!start.IsEnabled,
                    "late source list cannot overwrite newer requested tab");

                list=_=>Task.FromResult<IReadOnlyList<CaptureSource>>([]);
                Click(refresh);Idle();Layout("empty");
                Check(picker.PresentationState==SourceChooser.SourceState.Empty&&picker.SelectedSource==null&&!start.IsEnabled&&refresh.IsEnabled,
                    "empty real source list has refresh guidance, no fake devices");
                list=_=>Task.FromException<IReadOnlyList<CaptureSource>>(new IOException("Synthetic enumeration failure."));
                Click(refresh);Idle();Layout("list-error");
                Check(picker.PresentationState==SourceChooser.SourceState.Failed&&hint.Foreground==Parallel.Danger&&!start.IsEnabled&&refresh.IsEnabled&&opened==3,
                    "real enumeration error is distinct from empty and still does not open or capture");
                list=monitor=>Task.FromResult<IReadOnlyList<CaptureSource>>(monitor?displays:windows);
                Click(displayTab);Idle();Layout("recovered");
                Check(picker.PresentationState==SourceChooser.SourceState.Ready&&picker.SelectedSource==null&&options.IsEnabled&&!start.IsEnabled&&
                    nativeStarts==0&&delivered==1,"explicit retry restores metadata and controls without starting capture");
                Check(start.ActualWidth>100&&start.ActualHeight>=26&&start.TranslatePoint(new Point(),setup).Y+start.ActualHeight<=setup.ActualHeight+1&&
                    frame.HorizontalOffset==0,"real Start remains wholly reachable at every scale");
                open=_=>Task.FromResult(new ConfirmedRecordingSource((captured,callback)=>{actualPlan=captured;delivered++;}));
                Click(Named(display1));
                var obsolete=Await(picker.ConfirmParallelAsync());
                Click(Named(display2));obsolete!.Deliver(plan,(_,_)=>nativeStarts++);
                Check(delivered==1&&nativeStarts==0,"source change invalidates an already verified item before delivery");
                var current=Await(picker.ConfirmParallelAsync());
                current!.Deliver(plan,(_,_)=>nativeStarts++);current.Deliver(plan,(_,_)=>nativeStarts++);
                Check(delivered==2&&nativeStarts==0,"current verified item is one-shot even if a callback is delivered twice");
            }
            var invalid=new RecordingSetup(new Preferences(VideoHeight:1,VideoFps:1,VideoMbps:100),true,
                new RecordingSourceOperations(_=>throw new InvalidOperationException("Fixture must not enumerate."),_=>throw new InvalidOperationException("Fixture must not open."),false));
            Check(invalid.CurrentPlan.Height==1080&&invalid.CurrentPlan.Fps==60&&invalid.CurrentPlan.Mbps==60,
                "same fallback and clamp as old setup for invalid saved choices");
            var legacy=new RecordingSetup(new Preferences());
            Check(!legacy.ParallelPresentation&&legacy.Children[legacy.Children.Count-1] is Button,
                "legacy two-step setup constructor remains available, no source enumeration in fixture");
            Console.WriteLine($"OK {checks} Parallel recording checks (synthetic metadata, no screen/window/microphone enumeration or capture)");
        }
        finally {SynchronizationContext.SetSynchronizationContext(prior);}
    }
}
