using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration.Connect;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using ScrollViewer=System.Windows.Controls.ScrollViewer;
using Window=System.Windows.Window;

internal static class ConnectCapsuleRouteCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static readonly ConnectNicOption Nic=new("fixture","192.0.2.10","Fixture private");
    static readonly ConnectFile First=new("first","fixture-one.txt",146,null);
    static readonly ConnectFile Second=new("second","fixture-second-long-name-with-real-visible-metadata.txt",2048,new string('A',64));
    static readonly ConnectFile[] Ready=[First,Second];

    sealed class FakeFocus:IKeyboardActivationHost
    {
        public nint Handle=>101;
        public nint Foreground{get;set;}=201;
        internal int Calls;
        public bool SetActivatable(bool enabled)=>true;
        public bool Activate(nint target){Calls++;Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>new(target,(uint)target,42);
    }
    sealed class Fake:IConnectReceiveController
    {
        public ConnectSnapshot Snapshot{get;private set;}=new(ConnectReceiveState.Off,null,[],null,[]);
        public event Action<ConnectSnapshot>? Changed;
        internal int Starts,Stops,Saves,Decisions;
        internal string? SavedId,SavedPath;
        internal bool FailStop;
        internal void Publish(ConnectSnapshot next){Snapshot=next;Changed?.Invoke(next);}
        public Task RefreshInterfacesAsync(CancellationToken cancel=default)
        {Publish(Snapshot with{Interfaces=[Nic]});return Task.CompletedTask;}
        public Task StartAsync(ConnectNicOption selected,CancellationToken cancel=default)
        {
            if(selected!=Nic)throw new InvalidOperationException("Unexpected synthetic NIC");
            Starts++;Publish(Snapshot with{State=ConnectReceiveState.Receiving,LeaseExpiresAt=DateTimeOffset.UtcNow.AddMinutes(2),
                ReceiveEndpoint="https://192.0.2.10:12345/",ReceiverFingerprint=new string('B',64),ExportFolder=@"C:\fixture-only"});
            return Task.CompletedTask;
        }
        public Task StopAsync(CancellationToken cancel=default)
        {
            Stops++;
            if(FailStop)throw new IOException("Synthetic Stop failed before terminal");
            Publish(Snapshot with{State=Snapshot.Ready.Count==0?ConnectReceiveState.Off:ConnectReceiveState.StoppedWithFiles,
                Offer=null,LeaseExpiresAt=null,ReceiveEndpoint=null,ReceiverFingerprint=null});
            return Task.CompletedTask;
        }
        public Task DecideAsync(string offerId,IReadOnlyList<string> selectedIds,CancellationToken cancel=default)
        {Decisions++;return Task.CompletedTask;}
        public Task SaveAsync(string fileId,string chosenPath,CancellationToken cancel=default)
        {
            Saves++;SavedId=fileId;SavedPath=chosenPath;
            Publish(Snapshot with{Ready=Snapshot.Ready.Where(f=>f.Id!=fileId).ToArray()});
            return Task.CompletedTask;
        }
        public Task DiscardAsync(CancellationToken cancel=default)
        {Publish(Snapshot with{Ready=[]});return Task.CompletedTask;}
    }
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Connect capsule: "+label);checks++;Console.WriteLine("OK connect capsule "+label);}
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void Await(Func<bool> done,string name)
    {
        var time=System.Diagnostics.Stopwatch.StartNew();
        while(!done()&&time.Elapsed<TimeSpan.FromSeconds(4)){Pump();Thread.Sleep(1);}
        Check(done(),name);
    }
    static void Click(Button b)
    {Check(b.IsEnabled,"explicit enabled "+AutomationProperties.GetName(b));b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();}
    static T Field<T>(object source,string name)=>(T)source.GetType().GetField(name,Hidden|BindingFlags.Public)!.GetValue(source)!;
    static ParallelConnectReceivePage Page(Capsule shell)=>(ParallelConnectReceivePage)shell.ActiveUtilityView!;
    static Button Route(Capsule shell)=>((TransferPage)shell.CurrentWidget!).Children.OfType<Button>().Single(b=>Equals(b.Tag,"connect-receive-route"));
    static void Deactivate(Capsule shell,FakeFocus focus)
    {
        focus.Foreground=202;typeof(Window).GetMethod("OnDeactivated",Hidden)!.Invoke(shell,[EventArgs.Empty]);Pump();
    }
    static void ConstrainHeight(Capsule shell,bool portrait,double dpi)
    {
        var root=(FrameworkElement)shell.Content;
        var native=VisualTreeHelper.GetDpi(shell);
        int width=(int)Math.Round((portrait?510:1024)/dpi*native.DpiScaleX);
        int height=(int)Math.Round(760/dpi*native.DpiScaleY);
        typeof(Capsule).GetField("dockScreen",Hidden)!.SetValue(shell,new Display("Synthetic",new System.Drawing.Rectangle(0,0,width,height),true));
        for(int i=0;i<3;i++)
        {
            shell.UpdateShape();
            foreach(string field in new[]{"width","height","radius","reveal","compact","attachment"})Field<WinNotch.Animation.Spring>(shell,field).Advance(2);
            foreach(string method in new[]{"UpdateReveal","DrawMask","AlignDock"})typeof(Capsule).GetMethod(method,Hidden)!.Invoke(shell,null);
            double depth=Field<WinNotch.Animation.Spring>(shell,"height").Target;
            var size=new System.Windows.Size(shell.Width,Math.Max(shell.Height,depth+4));
            root.Measure(size);root.Arrange(new System.Windows.Rect(new System.Windows.Point(),size));root.UpdateLayout();
            shell.Body.Measure(new System.Windows.Size(952,Math.Max(376,depth+4)));
            shell.Body.Arrange(new System.Windows.Rect(0,0,952,Math.Max(376,depth+4)));shell.Body.UpdateLayout();
        }
        Pump();root.UpdateLayout();shell.Body.UpdateLayout();
    }
    static void RunRoute(string folder,bool en,bool portrait,double dpi)
    {
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        var controller=new Fake();var focus=new FakeFocus();var lease=new KeyboardInputLease(focus);
        shell.KeyboardInputFixture=lease;shell.ConnectReceiveControllerFactory=()=>controller;
        int picks=0;bool stalePicker=true;
        const string chosen=@"C:\fixture-only\connect-save.txt";
        shell.ConnectSavePathFixture=file=>
        {
            picks++;var page=Page(shell);
            Check(page.IsChoosingPath&&page.Pending,"nested local picker protects exact active page");
            shell.Toggle();shell.ClosePage();
            shell.ShowCompactTab(Capsule.CompactTab.System,false,remember:false);
            shell.OpenPage("fixture not allowed",new StackPanel());
            Check(shell.Expanded&&shell.PageOpen&&ReferenceEquals(page,shell.ActiveUtilityView)&&shell.SelectedTab==Capsule.CompactTab.Files,
                "modal picker blocks collapse, explicit back, tab switch and foreign page");
            if(stalePicker)
            {
                // In one nested dispatcher cycle the old batch retires and a
                // new batch repeats identical sender IDs/metadata. Coalesced
                // final display looks identical but old Save must be rejected.
                controller.Publish(controller.Snapshot with{Ready=[]});
                controller.Publish(controller.Snapshot with{Ready=Ready});
                Deactivate(shell,focus);
            }
            Pump();return chosen;
        };
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
            shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);
            string key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
            var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
            void Layout(string phase)=>capture.Invoke(null,[shell,"connect-capsule-"+key+"-"+phase,portrait,dpi,portrait?510:1024]);
            Layout("entry");
            var route=Route(shell);Check(!shell.PageOpen&&controller.Starts==0&&focus.Calls==0&&route.IsEnabled,key+" passive actual Files route; no listener or focus");
            Click(route);var page=Page(shell);Layout("off");
            Check(shell.PageOpen&&lease.Owns(page)&&controller.Starts==0&&page.Networks.SelectedItem==null,key+" explicit actual inline route acquires synthetic keyboard owner but no listener");
            Click(page.RefreshButton);page.Networks.SelectedIndex=0;Click(page.StartButton);Layout("receiving");
            Check(controller.Starts==1&&page.StopButton.IsEnabled&&lease.Owns(page),key+" active receiver on exact current page");
            route.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,route));Pump();
            Check(ReferenceEquals(page,shell.ActiveUtilityView)&&controller.Stops==0&&controller.Starts==1,key+" stale hidden entry cannot replace active session");
            Deactivate(shell,focus);int activations=focus.Calls;long revision=lease.Revision;
            controller.Publish(controller.Snapshot with{Offer=new("offer","Unverified fixture","192.0.2.11",new string('F',64),Ready)});
            Pump();Layout("offer");
            Check(focus.Foreground==202&&focus.Calls==activations&&lease.Owner==null&&lease.Revision==revision&&controller.Decisions==0,key+" incoming offer cannot reactivate or implicitly accept");
            var pointer=shell.PlanKeyboardPointer(page.Selections["first"]);
            Check(pointer?.Owner==page&&shell.PlanKeyboardPointer(page.StatusText)==null,key+" actual routed checkbox admits explicit keyboard owner, blank/status does not");
            Check(shell.RequestKeyboardInput(pointer!.Value.Owner)&&lease.Owns(page)&&focus.Calls==activations+1,key+" explicit control route may reacquire owner");
            controller.Publish(controller.Snapshot with{Offer=null,Ready=Ready});Pump();Layout("ready");
            var staleSaveAs=page.SaveAsButtons["first"];Click(staleSaveAs);Check(picks==1&&controller.Saves==0&&page.SaveButtons.Count==2&&shell.PageOpen,key+" repeated ID after nested picker retirement cannot authorize stale save");
            Check(focus.Foreground==202&&lease.Owner==null,key+" nested picker return does not reactivate foreign foreground");
            staleSaveAs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,staleSaveAs));Pump();Check(picks==1&&controller.Saves==0,key+" retired optional Save As event cannot target a replacement row");
            Check(shell.PlanKeyboardPointer(page.SaveNames["second"])?.Owner==page,key+" inline filename editor uses actual capsule keyboard route");
            stalePicker=false;Click(page.SaveAsButtons["first"]);
            Check(picks==2&&controller.Saves==1&&controller.SavedId=="first"&&controller.SavedPath==chosen&&page.SaveButtons.Keys.SequenceEqual(new[]{"second"}),
                key+" fresh explicit Save uses exact current file and synthetic path");

            controller.FailStop=true;int beforeStopCalls=controller.Stops;int beforeFocus=focus.Calls;
            shell.ClosePage();Pump();route=Route(shell);Layout("stop-failed");
            Check(controller.Stops==beforeStopCalls+1&&!page.CloseCompletion.IsCompleted&&!route.IsEnabled&&!shell.PageOpen&&lease.Owner==null,
                key+" thrown Stop before terminal keeps actual route closed and disabled");
            route.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,route));Pump();
            Check(!shell.PageOpen&&focus.Calls==beforeFocus,key+" stale route activation cannot bypass close barrier");
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.Stopping});Pump();
            Check(!route.IsEnabled&&!page.CloseCompletion.IsCompleted,key+" external Stopping keeps close barrier pending");
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.StoppedWithFiles,LeaseExpiresAt=null,ReceiveEndpoint=null,ReceiverFingerprint=null});
            Await(()=>route.IsEnabled&&page.CloseCompletion.IsCompletedSuccessfully,key+" terminal observation re-enables route");
            Check(!shell.PageOpen&&focus.Calls==beforeFocus,key+" terminal event never auto reopens or activates");
            Click(route);var reopened=Page(shell);Layout("reopened-ready");
            Check(!ReferenceEquals(reopened,page)&&reopened.SaveButtons.Keys.SequenceEqual(new[]{"second"})&&controller.Saves==1,key+" staged unsaved data survives stop and actual page reopen");
            var third=new ConnectFile("third","fixture-third.txt",321,null);
            controller.Publish(controller.Snapshot with{Ready=[Second,third]});Pump();Layout("inline-save");
            reopened.SaveNames["third"].Text="chosen-inline.txt";int pickerCount=picks;
            Click(reopened.SaveButtons["third"]);
            Check(picks==pickerCount&&controller.Saves==2&&controller.SavedId=="third"&&controller.SavedPath==@"C:\fixture-only\chosen-inline.txt"&&reopened.SaveButtons.Keys.SequenceEqual(new[]{"second"}),
                key+" actual capsule primary Save confirms inline name without opening picker or replacing other staged data");

            // Existing externally initiated stop is not duplicated on leaving.
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.Stopping});Pump();int stoppingCalls=controller.Stops;
            shell.ClosePage();Pump();route=Route(shell);
            Check(!route.IsEnabled&&!reopened.CloseCompletion.IsCompleted&&controller.Stops==stoppingCalls,key+" no duplicate Stop on external Stopping");
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.Error,Error="recovery-blocked"});
            Await(()=>route.IsEnabled,key+" authoritative fail-closed terminal permits inspection only");
            Click(route);var error=Page(shell);Layout("recovery-blocked");
            Check(!error.StartButton.IsEnabled&&!error.RefreshButton.IsEnabled&&error.SaveButtons.ContainsKey("second"),key+" recovery-blocked cannot start/refresh and staged metadata remains");
            shell.ClosePage();Pump();route=Route(shell);Check(route.IsEnabled,key+" terminal error page closes without extra network action");

            // Stop occurring before explicit click should not open/activate.
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.Stopping});Pump();
            int externalFocus=focus.Calls;Click(route);
            Check(!shell.PageOpen&&!route.IsEnabled&&focus.Calls==externalFocus,key+" external Stopping before entry does not open or steal focus");
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.StoppedWithFiles,Error=null});
            Await(()=>route.IsEnabled,key+" external terminal re-admits only explicit route");
            Check(!shell.PageOpen&&focus.Calls==externalFocus,key+" no passive reopen after external terminal");
            Click(route);var final=Page(shell);
            // Expanded offer count with exact visibility and scroll in a real
            // constrained capsule root, not a detached view alone.
            var many=Enumerable.Range(0,16).Select(i=>new ConnectFile("f"+i,"long-fixture-name-"+i+"-with-metadata.txt",4096,new string('A',64))).ToArray();
            controller.Publish(controller.Snapshot with{State=ConnectReceiveState.Receiving,Offer=new("many","Fixture","192.0.2.11",new string('D',64),many)});
            Pump();Layout("scroll-offer");ConstrainHeight(shell,portrait,dpi);
            var scroll=Field<ScrollViewer>(shell,"PageScroll");
            Check(scroll.ScrollableHeight>0&&scroll.ExtentWidth<=scroll.ViewportWidth+1&&final.Selections.Count==16,key+" real capsule constrains long offer to vertical scroll, no horizontal overflow");
            scroll.ScrollToEnd();Pump();shell.Body.UpdateLayout();Check(scroll.VerticalOffset>0,key+" last action reachable through real ScrollViewer");
            controller.FailStop=false;shell.ClosePage();Pump();
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,key+" no desktop HWND, native input hook or manual cursor capture");
        }
        finally{shell.StopFeeds();shell.Close();}
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder=Directory.CreateTempSubdirectory("WinNotch-connect-capsule-fixture-");
        try
        {
            RunRoute(folder.FullName,true,false,1);
            RunRoute(folder.FullName,false,true,1.25);
            RunRoute(folder.FullName,true,true,1.5);
            Console.WriteLine($"Connect capsule route: {checks} checks passed");
        }
        finally
        {
            // Only remove the empty synthetic directory created above; never
            // recursively delete a computed/user path.
            if(!folder.EnumerateFileSystemInfos().Any())folder.Delete();
            SynchronizationContext.SetSynchronizationContext(prior);
        }
    }
}
