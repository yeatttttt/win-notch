#if FLIGHT_RECORDER_CANDIDATE
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using R=WinNotch.Integration.FlightRecorderTimeline;
using Button=System.Windows.Controls.Button;
using Window=System.Windows.Window;

internal static class FlightRecorderCandidateRouteCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException("Candidate recorder route: "+label);checks++;Console.WriteLine("OK "+label);}
    sealed class Focus:IKeyboardActivationHost
    {
        public nint Handle=>101;public nint Foreground{get;set;}=201;internal int Calls;
        public bool SetActivatable(bool enabled)=>true;public bool Activate(nint target){Calls++;Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>new(target,(uint)target,42);
    }
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void WaitFor(Func<bool> done,string label)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));async Task Poll(){while(!done())await Task.Delay(5,timeout.Token);}
        var task=Poll();var frame=new DispatcherFrame();var dispatcher=Dispatcher.CurrentDispatcher;_=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!task.IsCompleted)Dispatcher.PushFrame(frame);task.GetAwaiter().GetResult();Pump();Check(done(),label);
    }
    static Button? Route(DependencyObject? root)
    {
        if(root is Button b&&Equals(b.Tag,"flight-recorder-proof-route"))return b;if(root==null)return null;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(Route(VisualTreeHelper.GetChild(root,i)) is {} result)return result;return null;
    }
    static void Click(Button b){Check(b.IsEnabled&&b.Focusable,"explicit reachable control");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();}
    static ParallelFlightRecorderPage Page(Capsule shell)=>(ParallelFlightRecorderPage)shell.ActiveUtilityView!;
    static void RunRoute(string folder,bool en,bool portrait,double dpi)
    {
        var shell=new Capsule(folder,dismissOnOutsideClick:false);long now=0;bool evidence=false;int metrics=0,unexpected=0;bool pauseEvidence=false;
        using var release=new ManualResetEventSlim(true);using var queryEntered=new ManualResetEventSlim();using var releaseQuery=new ManualResetEventSlim(true);
        using var data=new LiveData(readForecast:(_,_)=>{Interlocked.Increment(ref unexpected);throw new InvalidOperationException("synthetic unused forecast");},
            readMetrics:_=>{Interlocked.Increment(ref metrics);if(!release.Wait(TimeSpan.FromSeconds(8)))throw new TimeoutException();return new(55,78,42,0);},
            readMonitor:_=>{Interlocked.Increment(ref unexpected);return new(null,null,null,null,null,null,[],[]);},
            readVideoMemory:()=>{Interlocked.Increment(ref unexpected);return default;},readCharge:()=>{Interlocked.Increment(ref unexpected);throw new InvalidOperationException("synthetic unused charge");});
        data.NeedMetrics=()=>false;data.NeedCharge=()=>false;
        var feed=data.AttachFlightRecorderCandidate(()=>now)??throw new InvalidOperationException("candidate attach failed");
        using var privacy=new FlightRecorderCandidatePrivacy(feed,()=>{if(pauseEvidence){queryEntered.Set();if(!releaseQuery.Wait(TimeSpan.FromSeconds(8)))return false;}return evidence;});privacy.InitializeAfterHooks();WaitFor(()=>!privacy.ProofPending&&feed.ReadState().PrivacyBlocked,"initial denied synthetic proof drained");
        var focus=new Focus();var lease=new KeyboardInputLease(focus);shell.KeyboardInputFixture=lease;FlightRecorderCandidateViewOwner? active=null;int factories=0;
        string key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
        var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
        void Layout(string phase){Pump();capture.Invoke(null,[shell,"recorder-candidate-"+key+"-"+phase,portrait,dpi,portrait?510:1024]);}
        bool Idle()=>!(bool)typeof(LiveData).GetField("sampling",Hidden)!.GetValue(data)!;
        void Sample(long time){now=time;int count=metrics;data.TickLocalFeeds(long.MaxValue);WaitFor(()=>Volatile.Read(ref metrics)==count+1&&Idle(),key+" real candidate shared synthetic sample complete");}
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.System,false,explicitRoute:true);Layout("default");
            Check(Route(shell.CurrentWidget)==null&&metrics==0,key+" compile gate alone has no route or sampling without explicit candidate owner");
            shell.FlightRecorderViewFactory=()=>{factories++;return active=new FlightRecorderCandidateViewOwner(feed,privacy);};
            shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);shell.ShowCompactTab(Capsule.CompactTab.System,false,explicitRoute:true);Layout("entry");
            var route=Route(shell.CurrentWidget)??throw new InvalidOperationException("missing injected route");Check(factories==0&&feed.ReadState().History.State==R.Mode.Disabled&&metrics==0,key+" passive route entry never creates owner or arms");
            Click(route);var view=Page(shell);var first=active!;Layout("blocked");Check(lease.Owns(view)&&!view.Arm.IsEnabled&&view.ExportFrozen.Visibility==Visibility.Collapsed&&metrics==0,key+" actual candidate inline owner starts privacy blocked with no export capability");
            evidence=true;privacy.SessionChanged(SessionSwitchReason.SessionUnlock);WaitFor(()=>!privacy.ProofPending&&!feed.ReadState().PrivacyBlocked&&view.Arm.IsEnabled,key+" authoritative unlock proof drained and rendered");Check(view.Arm.IsEnabled&&feed.ReadState().History.State==R.Mode.Disabled&&metrics==0,key+" authoritative evidence unlocks controls but does not arm");
            pauseEvidence=true;releaseQuery.Reset();var retiredArm=view.RequestAsync(FlightRecorderViewAction.Arm);WaitFor(()=>queryEntered.IsSet,key+" explicit candidate query runs away from UI dispatcher");
            shell.ClosePage();Pump();releaseQuery.Set();pauseEvidence=false;WaitFor(()=>retiredArm.IsCompleted,key+" retired authoritative query drains");
            Check(!retiredArm.GetAwaiter().GetResult()&&feed.ReadState().History.State==R.Mode.Disabled&&view.IsRetired,key+" stale query after route close cannot silently arm");
            Click(Route(shell.CurrentWidget)!);view=Page(shell);first=active!;Click(view.Arm);WaitFor(()=>feed.ReadState().History.State==R.Mode.Armed,key+" explicit candidate arm completes");Sample(1000);Sample(2000);Click(view.Mark);Sample(3000);Layout("armed");
            Check(feed.ReadState().History.Points.Count==3&&view.Chart.IncidentVisible&&view.IncidentReadings.Text.Contains("CPU 55%")&&view.Chart.Segments==6,key+" actual candidate owner records exact observed synthetic aggregate values");
            focus.Foreground=202;typeof(Window).GetMethod("OnDeactivated",Hidden)!.Invoke(shell,[EventArgs.Empty]);Pump();int activates=focus.Calls;Sample(4000);
            Check(lease.Owner==null&&focus.Calls==activates&&shell.PlanKeyboardPointer(view.Mark)?.Owner==view&&shell.PlanKeyboardPointer(view.Chart)==null,key+" passive updates cannot focus; only actual controls plan keyboard admission");
            now=5000;release.Reset();int before=metrics;data.TickLocalFeeds(long.MaxValue);WaitFor(()=>Volatile.Read(ref metrics)==before+1,key+" admitted old candidate sample");
            evidence=false;privacy.SessionChanged(SessionSwitchReason.SessionLock);Check(!view.Arm.IsEnabled&&view.HistoryCard.Visibility==Visibility.Collapsed&&view.Chart.EventTicks==0,key+" actual candidate lock boundary instantly retires rendered history");
            evidence=true;privacy.SessionChanged(SessionSwitchReason.SessionUnlock);WaitFor(()=>!privacy.ProofPending&&!feed.ReadState().PrivacyBlocked&&view.Arm.IsEnabled,key+" rearm unlock proof drained and rendered");Click(view.Arm);WaitFor(()=>feed.ReadState().History.State==R.Mode.Armed,key+" explicit rearm completed");now=6000;release.Set();WaitFor(Idle,key+" late pre-lock sample drained");
            Check(feed.ReadState().History.Points.Count==0&&view.Chart.SampleDots==0,key+" generation retires late result after explicit rearm");Sample(7000);Click(view.Freeze);Layout("frozen");
            Check(feed.ReadState().History.State==R.Mode.Frozen&&view.ExportFrozen.Visibility==Visibility.Collapsed&&view.Chart.SampleDots==3,key+" frozen actual candidate remains no export until separately approved");
            shell.ClosePage();Pump();Check(view.IsRetired&&first.State.PrivacyBlocked&&first.State.History.Points.Count==0&&!shell.PageOpen&&lease.Owner==null,key+" back drops exact per-view subscription and cached history, not shared frozen ring");
            try{first.RequestAsync(feed.ReadState().Revision,FlightRecorderViewAction.Arm).GetAwaiter().GetResult();throw new Exception("retired owner accepted");}catch(InvalidOperationException){checks++;}
            Click(Route(shell.CurrentWidget)!);var next=Page(shell);Layout("reopened");Check(!ReferenceEquals(active,first)&&next.Chart.SampleDots==3,key+" explicit reopen creates new actual owner and reads authoritative frozen state");
            privacy.Suspend();Check(next.HistoryCard.Visibility==Visibility.Collapsed&&!next.Arm.IsEnabled&&feed.ReadState().History.Points.Count==0,key+" suspend clears frozen state while view visible");
            evidence=true;privacy.Resume();WaitFor(()=>!privacy.ProofPending&&!feed.ReadState().PrivacyBlocked&&next.Arm.IsEnabled,key+" resume proof drained and rendered");Check(next.Arm.IsEnabled&&feed.ReadState().History.State==R.Mode.Disabled&&next.ExportFrozen.Visibility==Visibility.Collapsed,key+" resume never auto-arms or enables export");
            Click(next.Arm);WaitFor(()=>feed.ReadState().History.State==R.Mode.Armed,key+" explicit candidate arm after resume completed");Sample(8000);Click(next.Clear);Click(next.Confirm);Check(feed.ReadState().History.State==R.Mode.Disabled&&next.Chart.SampleDots==0,key+" explicit candidate clear retires sampled history");
            shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);Pump();Check(next.IsRetired&&!shell.PageOpen,key+" actual tab switch retires candidate subscription");
            Check(unexpected==0&&PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,key+" fake-only aggregate producer, no native window, input or other feed");
        }
        finally{release.Set();releaseQuery.Set();shell.StopFeeds();shell.Close();}
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());var folder=Directory.CreateTempSubdirectory("WinNotch-recorder-candidate-route-");
        try{RunRoute(folder.FullName,true,false,1);RunRoute(folder.FullName,false,true,1.25);RunRoute(folder.FullName,true,true,1.5);Console.WriteLine($"Flight Recorder candidate route: {checks} checks passed");}
        finally{if(!folder.EnumerateFileSystemInfos().Any())folder.Delete();SynchronizationContext.SetSynchronizationContext(prior);}
    }
}
#endif
