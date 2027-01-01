using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;

// Actual production routed Paste command, whose default WPF gesture is Ctrl+V.
// No real clipboard, HWND, screenshot launcher, keyboard or screen sampling.
internal static class ParallelPinnedOcrCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Pinned OCR: "+label);checks++;Console.WriteLine("OK pinned OCR "+label);}
    static void Wait(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));var dispatcher=Dispatcher.CurrentDispatcher;
        var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);
        bounded.GetAwaiter().GetResult();
    }
    static void Idle()=>Wait(Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task);
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T hit)yield return hit;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static void Capture(Capsule shell,string phase,bool portrait,double dpi)
    {
        typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(
            null,[shell,"pinned-ocr-"+phase,portrait,dpi,null]);
        Idle();
    }
    internal static void Run()
    {
        checks=0;bool oldLanguage=Ui.English;var application=System.Windows.Application.Current;
        var oldShutdown=application?.ShutdownMode;if(application!=null)application.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder=Directory.CreateTempSubdirectory("WinNotch-pinned-ocr-fixture-");
        try
        {
            Check(ApplicationCommands.Paste.InputGestures.OfType<KeyGesture>().Any(g=>g.Key==Key.V&&g.Modifiers==ModifierKeys.Control),
                "native Paste command has actual Ctrl+V gesture");
            foreach(bool en in new[]{true,false})
            foreach(bool portrait in new[]{false,true})
            foreach(double dpi in new[]{1d,1.5})
            {
                string key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,0,255},4);image.Freeze();
                    int pastes=0,recognitions=0,chooses=0,copies=0,screenshots=0;
                    TaskCompletionSource<string>? held=null;
                    shell.CapsuleMode=CapsuleStyle.Notch;
                    shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,StartupSection:Capsule.CompactTab.Tools));
                    shell.Toggle();var tools=shell.Tools;shell.PersistUtilityPin=_=>Task.FromResult(true);
                    tools.PinnedViewFactory=pin=>pin==PinnedUtility.Ocr?new ParallelImageReader(new ParallelOcrOperations(
                        ()=>{chooses++;return Task.FromResult<BitmapSource?>(image);},()=>{pastes++;return Task.FromResult<BitmapSource?>(image);},
                        _=>Task.FromResult(image),_=>{recognitions++;return held?.Task??Task.FromResult("Synthetic "+recognitions);},
                        _=>{copies++;return Task.CompletedTask;})):throw new InvalidOperationException("Unexpected fixture pin");
                    Wait(tools.RequestPinAsync(PinnedUtility.Ocr));tools.EnsurePinnedView();Capture(shell,key+"-loaded",portrait,dpi);
                    var ocr=(ParallelImageReader)shell.ActiveUtilityView!;
                    var outsideOcr=Find<Button>(tools).Single(b=>b.Tag is PinnedUtility.Timer);
                    Check(pastes==0&&recognitions==0,"mounting OCR never reads a clipboard "+key);
                    // The focused element may be a tile/toolbar outside the
                    // OCR child; the actual WPF command must still route to it.
                    Check(ApplicationCommands.Paste.CanExecute(null,outsideOcr),"actual pinned Tools Paste command reachable from shortcut focus "+key);
                    ApplicationCommands.Paste.Execute(null,outsideOcr);Idle();
                    Check(pastes==1&&recognitions==1&&ocr.State==ParallelImageReader.Stage.Result&&ocr.Result.Text=="Synthetic 1",
                        $"one actual routed Paste recognizes first image exactly once {key}; paste={pastes}, recognize={recognitions}, state={ocr.State}, result={ocr.Result.Text}");
                    // The read-only result may hold focus after the prior OCR.
                    Check(ApplicationCommands.Paste.CanExecute(null,ocr.Result),"Paste remains available inside read-only result "+key);
                    ApplicationCommands.Paste.Execute(null,ocr.Result);Idle();
                    Check(pastes==2&&recognitions==2&&ocr.Result.Text=="Synthetic 2","repeated Ctrl+V route accepts next image without copying or choosing "+key);
                    held=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ApplicationCommands.Paste.Execute(null,outsideOcr);Idle();
                    Check(ocr.IsBusy&&pastes==3&&!ApplicationCommands.Paste.CanExecute(null,outsideOcr),"pending OCR prevents a duplicate Paste command "+key);
                    held.SetResult("Third synthetic");Idle();held=null;
                    Check(!ocr.IsBusy&&ocr.Result.Text=="Third synthetic","pending paste completes honestly "+key);
                    Capture(shell,key+"-result",portrait,dpi);
                    // Request snipping through the actual admission gate but
                    // inject the action; no operating-system capture launch.
                    tools.RequestSnipping(()=>{screenshots++;shell.Toggle();});
                    Check(screenshots==1&&!shell.Expanded&&tools.ActivePinnedView==null&&tools.CurrentPin==PinnedUtility.Ocr,
                        "explicit screenshot collapses native Tools but keeps OCR selected "+key);
                    shell.OpenCollapsedSection(Capsule.CompactTab.Tools);Capture(shell,key+"-reopen",portrait,dpi);
                    var reopened=(ParallelImageReader)shell.ActiveUtilityView!;
                    Check(!ReferenceEquals(ocr,reopened)&&reopened.State==ParallelImageReader.Stage.Idle,
                        "reopen same Tools routes fresh actual OCR after screenshot action "+key);
                    outsideOcr=Find<Button>(tools).Single(b=>b.Tag is PinnedUtility.Timer);
                    ApplicationCommands.Paste.Execute(null,outsideOcr);Idle();
                    Check(pastes==4&&recognitions==4&&reopened.Result.Text=="Synthetic 4"&&copies==0&&chooses==0,
                        "new image accepted from reopened OCR command, no unintended copy or choose "+key);
                    Wait(tools.RequestPinAsync(PinnedUtility.Timer));Capture(shell,key+"-timer",portrait,dpi);
                    var tile=Find<Button>(tools).Single(b=>b.Tag is PinnedUtility.Ocr);
                    Check(!ApplicationCommands.Paste.CanExecute(null,tile)&&pastes==4,"non-OCR pin cannot accidentally consume Paste "+key);
                    Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual HWND or input hook "+key);
                }
                finally{shell.Close();}
            }
        }
        finally
        {
            Ui.Apply(new ResourceDictionary(),oldLanguage);foreach(var file in folder.GetFiles())file.Delete();folder.Delete();
            SynchronizationContext.SetSynchronizationContext(prior);if(application!=null&&oldShutdown.HasValue)application.ShutdownMode=oldShutdown.Value;
        }
        Console.WriteLine($"OK {checks} pinned OCR routed gesture checks (synthetic only)");
    }
}
