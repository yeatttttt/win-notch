using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using R=WinNotch.Integration.FlightRecorderTimeline;
using Button=System.Windows.Controls.Button;
using Window=System.Windows.Window;

internal static class FlightRecorderCapsuleCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool success,string detail){if(!success)throw new InvalidOperationException("Flight Recorder capsule: "+detail);checks++;Console.WriteLine("OK "+detail);}
    sealed class Focus:IKeyboardActivationHost
    {
        public nint Handle=>101;public nint Foreground{get;set;}=201;internal int Calls;
        public bool SetActivatable(bool enabled)=>true;public bool Activate(nint target){Calls++;Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>new(target,(uint)target,42);
    }
    sealed class Owner:IFlightRecorderExportViewOwner,IDisposable
    {
        readonly FlightRecorderFeed feed;readonly LiveData data;readonly ManualResetEventSlim release=new(true);
        readonly FlightRecorderExportGate exportGate;FlightRecorderExportGate.Session? exportSession;FlightRecorderExportGate.Display? exportGrant;
        R.Snapshot? displayedHistory;bool viewOpen;TaskCompletionSource? exportPause,exportEncoded;
        internal int ExportRequests,ExportReceipts,PreparedBytes;
        internal bool ExportEncoded=>exportEncoded?.Task.IsCompleted==true;
        internal void PauseExport(){exportPause=new(TaskCreationOptions.RunContinuationsAsynchronously);exportEncoded=new(TaskCreationOptions.RunContinuationsAsynchronously);}
        internal void ReleaseExport()=>exportPause?.TrySetResult();
        long now,revision;bool blocked=true;int calls,unexpected;
        internal int Calls=>Volatile.Read(ref calls);internal int Unexpected=>Volatile.Read(ref unexpected);
        internal int Actions;internal int Factories;
        public event Action<FlightRecorderViewState>? Changed;
        public FlightRecorderViewState State=>new(revision,displayedHistory??feed.Inspect(),blocked,exportGrant);
        internal Owner()
        {
            feed=new(()=>now);
            exportGate=new(async(boundary,_)=>{if(boundary==FlightRecorderExportGate.ProofBoundary.AfterEncode&&exportPause is {} pause){exportEncoded?.TrySetResult();await pause.Task.ConfigureAwait(false);}});
            data=new LiveData(readForecast:(_,_)=>{Interlocked.Increment(ref unexpected);throw new InvalidOperationException("unused synthetic forecast");},
                readMetrics:_=>{Interlocked.Increment(ref calls);if(!release.Wait(TimeSpan.FromSeconds(8)))throw new TimeoutException();return new(96,44,55,0);},
                readMonitor:_=>{Interlocked.Increment(ref unexpected);return new(null,null,null,null,null,null,[],[]);},
                readVideoMemory:()=>{Interlocked.Increment(ref unexpected);return default;},readCharge:()=>{Interlocked.Increment(ref unexpected);throw new InvalidOperationException("unused synthetic charge");},flightRecorderProof:feed);
            data.NeedMetrics=()=>false;data.NeedCharge=()=>false;
        }
        internal IFlightRecorderViewOwner Factory(){Factories++;viewOpen=true;OpenExportSession();return this;}
        void OpenExportSession(){if(!viewOpen||blocked)return;exportSession=exportGate.OpenSession();PresentExport();}
        void PresentExport(){displayedHistory=feed.Inspect();exportGrant=exportSession is {} session?exportGate.Present(session,revision,displayedHistory):null;}
        public void CloseExportView(){viewOpen=false;if(exportSession is {} session)exportGate.CloseSession(session);exportSession=null;exportGrant=null;}
        public async Task<FlightRecorderExportViewReceipt?> RequestFrozenExportAsync(long expectedRevision,object exactPermission,CancellationToken cancel)
        {
            if(blocked||!viewOpen||expectedRevision!=revision||exportGrant is not {} grant||!ReferenceEquals(grant,exactPermission))return null;
            ExportRequests++;var ready=await exportGate.PrepareAsync(grant,cancel);
            if(ready==null||blocked||!viewOpen||cancel.IsCancellationRequested||revision!=expectedRevision||!ReferenceEquals(exportGrant,grant))return null;
            var bytes=exportGate.Take(grant,ready);if(bytes==null)return null;
            try{PreparedBytes=bytes.Length;ExportReceipts++;return new(expectedRevision,grant,bytes.Length);}finally{Array.Clear(bytes);}
        }
        public Task RequestAsync(long expectedRevision,FlightRecorderViewAction action)
        {
            if(expectedRevision!=revision||blocked)throw new InvalidOperationException("stale synthetic command");
            bool applied=action switch{FlightRecorderViewAction.Arm=>feed.Arm(),FlightRecorderViewAction.MarkIncident=>feed.MarkIncident(),FlightRecorderViewAction.Freeze=>feed.Freeze(),FlightRecorderViewAction.Clear=>Clear(),_=>false};
            if(!applied)throw new InvalidOperationException("synthetic command rejected");Actions++;Notify();return Task.CompletedTask;
        }
        bool Clear(){feed.Clear();return true;}
        internal void Notify(){revision++;PresentExport();Changed?.Invoke(State);}
        internal void Privacy(bool value){blocked=value;feed.SetPrivacyBlocked(value);exportGate.SetPrivacyBlocked(value);if(value){exportSession=null;exportGrant=null;}else OpenExportSession();Notify();}
        internal bool Idle=>!(bool)typeof(LiveData).GetField("sampling",Hidden)!.GetValue(data)!;
        internal void Admit(long time,bool pause=false)
        {
            now=time;if(pause)release.Reset();else release.Set();data.TickLocalFeeds(long.MaxValue);
        }
        internal void Complete(long time){now=time;release.Set();Await(()=>Idle,"synthetic callback retired");Notify();Pump();}
        internal void Sample(long time){int before=Calls;Admit(time);Await(()=>Calls==before+1&&Idle,"exact actual shared-fixture sample completed");Notify();Pump();}
        public void Dispose(){release.Set();ReleaseExport();exportGate.Dispose();data.Dispose();feed.Dispose();release.Dispose();}
    }
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void Await(Func<bool> done,string detail)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));async Task Poll(){while(!done())await Task.Delay(5,timeout.Token);}
        var task=Poll();var frame=new DispatcherFrame();var dispatcher=Dispatcher.CurrentDispatcher;
        _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);if(!task.IsCompleted)Dispatcher.PushFrame(frame);task.GetAwaiter().GetResult();Check(done(),detail);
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
        var shell=new Capsule(folder,dismissOnOutsideClick:false);using var owner=new Owner();var focus=new Focus();var lease=new KeyboardInputLease(focus);shell.KeyboardInputFixture=lease;
        string key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
        var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
        void Layout(string phase){Pump();capture.Invoke(null,[shell,"flight-recorder-capsule-"+key+"-"+phase,portrait,dpi,portrait?510:1024]);}
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.System,false,explicitRoute:true);Layout("default");
            Check(Route(shell.CurrentWidget)==null&&owner.Calls==0&&owner.Actions==0,key+" ordinary route has no recorder action or owner");
            shell.FlightRecorderViewFactory=owner.Factory;shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);shell.ShowCompactTab(Capsule.CompactTab.System,false,explicitRoute:true);Layout("proof-entry");
            var route=Route(shell.CurrentWidget)!;Check(route!=null&&!shell.PageOpen&&owner.Factories==0&&owner.Calls==0,key+" injected route visible but never passively instantiates/arms");
            Click(route!);var page=Page(shell);Layout("locked");Check(shell.PageOpen&&lease.Owns(page)&&owner.Factories==1&&!page.Arm.IsEnabled&&page.HistoryCard.Visibility==Visibility.Collapsed&&page.ExportFrozen.Visibility==Visibility.Collapsed,key+" inline explicit keyboard owner, privacy starts blocked");
            owner.Privacy(false);Pump();Check(page.Arm.IsEnabled&&owner.Calls==0&&owner.Actions==0,key+" unlock never auto-arms or samples");
            Click(page.Arm);owner.Sample(1000);owner.Sample(2000);Click(page.Mark);owner.Sample(3000);Layout("armed");
            Check(owner.State.History.Points.Count==3&&page.ExportFrozen.Visibility==Visibility.Collapsed&&page.Chart.IncidentVisible&&page.Chart.Segments==6&&page.IncidentReadings.Text.Contains("CPU 96%"),key+$" actual LiveData fake producer renders three sample lanes and incident ({owner.State.History.Points.Count}/{page.Chart.Segments}/{page.Chart.IncidentVisible}/{owner.State.History.Events.Count})");
            if(portrait)
            {
                typeof(ConnectCapsuleRouteCheck).GetMethod("ConstrainHeight",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[shell,portrait,dpi]);
                var scroll=(System.Windows.Controls.ScrollViewer)typeof(Capsule).GetField("PageScroll",Hidden)!.GetValue(shell)!;
                Check(scroll.ScrollableHeight>0&&scroll.ExtentWidth<=scroll.ViewportWidth+1,key+" actual constrained portrait scrolls vertically without horizontal overflow");
                scroll.ScrollToEnd();Pump();shell.Body.UpdateLayout();Check(scroll.VerticalOffset>0,key+" final relative event reachable through capsule ScrollViewer");scroll.ScrollToTop();Pump();
            }
            focus.Foreground=202;typeof(Window).GetMethod("OnDeactivated",Hidden)!.Invoke(shell,[EventArgs.Empty]);Pump();int activates=focus.Calls;long ticket=lease.Revision;
            owner.Sample(4000);Layout("passive-sample");Check(lease.Owner==null&&focus.Calls==activates&&lease.Revision==ticket,key+" passive sample cannot reactivate keyboard owner");
            Check(shell.PlanKeyboardPointer(page.Mark)?.Owner==page&&shell.PlanKeyboardPointer(page.Chart)==null,key+" actual explicit controls can reacquire keyboard, blank plot cannot");
            int before=owner.Calls;owner.Admit(5000,true);Await(()=>owner.Calls==before+1,key+" old request admitted before lock");
            owner.Privacy(true);Check(!page.Arm.IsEnabled&&page.Chart.SampleDots==0&&page.Chart.EventTicks==0&&!page.Chart.IncidentVisible&&!page.IncidentReadings.Text.Contains("96%")&&page.HistoryCard.Visibility==Visibility.Collapsed&&page.EventRows.Children.Count==1,key+" privacy event clears plot synchronously on UI dispatcher");
            owner.Privacy(false);Pump();Click(page.Arm);owner.Complete(6000);Layout("rearmed");
            Check(owner.State.History.Points.Count==0&&page.Chart.SampleDots==0&&!page.Chart.IncidentVisible,key+" old pre-lock callback cannot repopulate rearmed route");
            owner.Sample(7000);Click(page.Freeze);Layout("frozen");Check(owner.State.History.State==R.Mode.Frozen&&page.Chart.SampleDots==3,key+" explicitly frozen exact post-lock history");
            Check(page.ExportFrozen.IsEnabled&&page.ExportFrozen.Visibility==Visibility.Visible&&shell.PlanKeyboardPointer(page.ExportFrozen)?.Owner==page,key+" frozen only export action has exact inline keyboard route");
            owner.Notify();Check(!page.RequestFrozenExportAsync().GetAwaiter().GetResult()&&owner.ExportRequests==0,key+" stale displayed export revision cannot request preparation");Pump();
            Click(page.ExportFrozen);Await(()=>owner.ExportReceipts==1&&page.ExportNotice.Text.Contains(en?"No file was saved":"Файл не сохранён"),key+" exact prepared synthetic export reports no file saved");Layout("export-prepared");
            Check(owner.PreparedBytes>0&&!page.ExportFrozen.IsEnabled&&!page.RequestFrozenExportAsync().GetAwaiter().GetResult()&&owner.ExportRequests==1,key+" single-use exact owner grant and no duplicate request");
            owner.Notify();Pump();owner.PauseExport();var retiredExport=page.RequestFrozenExportAsync();Await(()=>owner.ExportEncoded,key+" synthetic export encoding held before final Take");
            shell.ClosePage();Pump();Check(page.IsRetired&&page.Chart.SampleDots==0&&!shell.PageOpen&&lease.Owner==null,key+" back retires old view snapshot and keyboard owner");
            owner.ReleaseExport();Await(()=>retiredExport.IsCompleted,key+" navigation cancellation drains old export");Check(!retiredExport.GetAwaiter().GetResult()&&owner.ExportReceipts==1&&page.ExportNotice.Text.Length==0,key+" navigation revokes session; late result cannot report success or release bytes");
            Check(!page.RequestAsync(FlightRecorderViewAction.Arm).GetAwaiter().GetResult(),key+" retired view cannot submit stale action");
            Click(Route(shell.CurrentWidget)!);var next=Page(shell);Layout("reopen");Check(!ReferenceEquals(page,next)&&next.Chart.SampleDots==3&&owner.State.History.State==R.Mode.Frozen,key+" explicit reopen reads current frozen owner proof, not old view");
            Check(next.ExportFrozen.IsEnabled,key+" explicit reopened view obtains new opaque permission, not stale grant");
            owner.PauseExport();var lockedExport=next.RequestFrozenExportAsync();Await(()=>owner.ExportEncoded,key+" export held after encode before lock");
            Click(next.Clear);owner.Privacy(true);Check(!next.Confirm.IsEnabled&&next.HistoryCard.Visibility==Visibility.Collapsed&&next.Chart.SampleDots==0&&next.ExportFrozen.Visibility==Visibility.Collapsed&&next.ExportNotice.Text.Length==0,key+" suspend instantly invalidates clear/export and erases frozen snapshot");
            owner.ReleaseExport();Await(()=>lockedExport.IsCompleted,key+" lock cancellation drains export");Check(!lockedExport.GetAwaiter().GetResult()&&owner.ExportReceipts==1,key+" lock-revoked export cannot release bytes or claim success");
            owner.Privacy(false);Pump();Check(next.Arm.IsEnabled&&owner.State.History.Points.Count==0,key+" resume remains disabled until new explicit arm");
            Click(next.Arm);owner.Sample(8000);Click(next.Freeze);owner.PauseExport();var clearedExport=next.RequestFrozenExportAsync();Await(()=>owner.ExportEncoded,key+" export held after encode before clear");
            Click(next.Clear);Click(next.Confirm);Check(owner.State.History.State==R.Mode.Disabled&&next.Chart.SampleDots==0&&next.ExportNotice.Text.Length==0,key+" explicit clear disables proof and removes snapshot/export feedback");
            owner.ReleaseExport();Await(()=>clearedExport.IsCompleted,key+" clear cancellation drains export");Check(!clearedExport.GetAwaiter().GetResult()&&owner.ExportReceipts==1,key+" clear revokes late export before final Take");
            shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);Pump();Check(next.IsRetired&&!shell.PageOpen,key+" tab switch retires actual recorder page");
            shell.ShowCompactTab(Capsule.CompactTab.System,false,explicitRoute:true);Check(!shell.PageOpen,key+" no passive reopen after navigation");
            Check(owner.Unexpected==0&&PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,key+" fake-only requested basic metrics, no native window or input hook");
        }
        finally{shell.StopFeeds();shell.Close();}
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder=Directory.CreateTempSubdirectory("WinNotch-flight-recorder-capsule-fixture-");
        try{RunRoute(folder.FullName,true,false,1);RunRoute(folder.FullName,false,true,1.25);RunRoute(folder.FullName,true,true,1.5);Console.WriteLine($"Flight Recorder capsule: {checks} checks passed");}
        finally{if(!folder.EnumerateFileSystemInfos().Any())folder.Delete();SynchronizationContext.SetSynchronizationContext(prior);}
    }
}
