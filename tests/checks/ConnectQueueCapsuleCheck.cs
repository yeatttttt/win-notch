using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using Window=System.Windows.Window;

internal static class ConnectQueueCapsuleCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Connect queue capsule: "+label);checks++;Console.WriteLine("OK connect queue capsule "+label);}
    sealed class FakeFocus:IKeyboardActivationHost
    {
        public nint Handle=>101;
        public nint Foreground{get;set;}=201;
        internal int Calls;
        public bool SetActivatable(bool enabled)=>true;
        public bool Activate(nint target){Calls++;Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>new(target,(uint)target,42);
    }
    sealed class DetachedKeySource:PresentationSource
    {
        public override Visual RootVisual{get;set;}=new DrawingVisual();
        public override bool IsDisposed=>false;
        protected override CompositionTarget GetCompositionTargetCore()=>null!;
    }
    static bool Escape(Capsule shell)
    {
        var e=new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice,new DetachedKeySource(),Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
        shell.RaiseEvent(e);return e.Handled;
    }
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static T Field<T>(object source,string name)=>(T)source.GetType().GetField(name,Hidden|BindingFlags.Public)!.GetValue(source)!;
    static Button? Route(TransferPage page)=>page.Children.OfType<Button>().SingleOrDefault(b=>Equals(b.Tag,"connect-queue-status-route"));
    static Button? Receive(TransferPage page)=>page.Children.OfType<Button>().SingleOrDefault(b=>Equals(b.Tag,"connect-receive-route"));
    static void Click(Button b){b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();}
    static void Setup(Capsule shell,bool en,bool portrait)
    {
        shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
        shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
        shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);
    }
    static void RunRoute(string folder,bool en,bool portrait,double dpi)
    {
        var plain=new Capsule(folder,dismissOnOutsideClick:false);
        try
        {
            Setup(plain,en,portrait);
            var p=(TransferPage)plain.CurrentWidget!;
            Check(Route(p)==null&&Receive(p)==null&&!plain.PageOpen,"ordinary Files has no synthetic status or receiver button");
        }
        finally{plain.StopFeeds();plain.Close();}
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        var focus=new FakeFocus();var lease=new KeyboardInputLease(focus);
        shell.KeyboardInputFixture=lease;shell.PhoneQueueStatusProof=PhoneQueueStatusFixture.Unavailable;
        int receivers=0;shell.ConnectReceiveControllerFactory=()=>{receivers++;throw new InvalidOperationException("unrelated receiver route");};
        string tag=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
        var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
        void Layout(string phase)=>capture.Invoke(null,[shell,"connect-queue-"+tag+"-"+phase,portrait,dpi,portrait?510:1024]);
        try
        {
            Setup(shell,en,portrait);Layout("entry");
            var transfer=(TransferPage)shell.CurrentWidget!;
            var shelf=transfer.Files;var clipboard=transfer.Clipboard;
            var route=Route(transfer)!;var receive=Receive(transfer)!;
            shelf.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent,shelf));
            var list=Field<System.Windows.Controls.ListBox>(shelf,"list");var timeout=System.Diagnostics.Stopwatch.StartNew();
            while(list.Items.Count!=1&&timeout.Elapsed<TimeSpan.FromSeconds(4)){Pump();Thread.Sleep(1);}
            int copies=list.Items.Count;
            Check(route.IsEnabled&&route.Focusable&&receive.IsEnabled&&receivers==0&&focus.Calls==0&&copies==1,tag+$" fixture entry passive and existing shelf/receive intact: {route.IsEnabled}/{route.Focusable}/{receive.IsEnabled}/{receivers}/{focus.Calls}/{copies}");
            Click(route);var page=(ParallelConnectQueueStatusPage)shell.ActiveUtilityView!;Layout("unavailable");
            string unavailable=en?"Queue status unavailable":"Состояние очереди недоступно";
            Check(shell.PageOpen&&Field<bool>(shell,"inlineTool")&&lease.Owns(page)&&receivers==0&&page.StatusText.Text==unavailable,tag+" explicit inline route with unknown queue state and keyboard lease");
            Check(!page.StatusText.Text.Contains('0')&&shell.PlanKeyboardPointer(page.StatusText)==null,tag+" no fabricated zero or pointer activation");
            var grid=Field<Grid>(shell,"Page");
            var header=grid.Children.OfType<DockPanel>().Single();
            var back=header.Children.OfType<Button>().Single();
            Check(back.Focusable&&back.IsEnabled&&page.ActualWidth>0&&page.ActualHeight>0&&page.StatusText.ActualWidth>0,tag+" back and status laid out in actual capsule");
            int calls=focus.Calls;Click(route);
            Check(ReferenceEquals(shell.ActiveUtilityView,page)&&focus.Calls==calls&&receivers==0,tag+" stale hidden route event cannot reopen another page");
            focus.Foreground=202;typeof(Window).GetMethod("OnDeactivated",Hidden)!.Invoke(shell,[EventArgs.Empty]);Pump();
            Check(lease.Owner==null&&focus.Foreground==202&&shell.PageOpen,tag+" losing focus preserves read-only route with no steal");
            Click(back);
            Check(!shell.PageOpen&&ReferenceEquals(shell.CurrentWidget,transfer)&&ReferenceEquals(transfer.Files,shelf)&&ReferenceEquals(transfer.Clipboard,clipboard)
                &&Field<System.Windows.Controls.ListBox>(shelf,"list").Items.Count==copies&&ReferenceEquals(Receive(transfer),receive)&&receivers==0,tag+" explicit Back restores exact original Files/Clipboard/Shelf and receiver entry");
            shell.PhoneQueueStatusProof=PhoneQueueStatusFixture.KnownEmpty;Click(route);
            var reopened=(ParallelConnectQueueStatusPage)shell.ActiveUtilityView!;Layout("empty");
            Check(!ReferenceEquals(reopened,page)&&reopened.StatusText.Text==(en?"No jobs in test snapshot":"Нет заданий в тестовом снимке"),tag+" only explicit finite test snapshot may show empty");
            Check(Escape(shell)&&!shell.PageOpen&&ReferenceEquals(shell.CurrentWidget,transfer)&&lease.Owner==null,tag+" actual keyboard Escape returns inline and releases lease");
            shell.PhoneQueueStatusProof=null;calls=focus.Calls;Click(route);
            Check(!shell.PageOpen&&focus.Calls==calls&&receivers==0,tag+" retired fixture cannot reopen route");
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,tag+" no HWND/native hooks or visible window");
        }
        finally{shell.StopFeeds();shell.Close();}
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var fixture=Directory.CreateTempSubdirectory("WinNotch-queue-status-fixture-");
        string file=Path.Combine(fixture.FullName,"owned-fixture.txt");File.WriteAllText(file,"synthetic");
        try
        {
            RunRoute(fixture.FullName,true,false,1);
            RunRoute(fixture.FullName,false,true,1.25);
            RunRoute(fixture.FullName,true,true,1.5);
            Check(File.ReadAllText(file)=="synthetic","no mutation of owned synthetic shelf file");
            Console.WriteLine($"Connect queue capsule: {checks} checks passed");
        }
        finally
        {
            File.Delete(file);if(!fixture.EnumerateFileSystemInfos().Any())fixture.Delete();
            SynchronizationContext.SetSynchronizationContext(prior);
        }
    }
}
