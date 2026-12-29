using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Image=System.Windows.Controls.Image;

// Actual detached Capsule route, with injected disposable bitmap owner and
// fake subscription. No Show, native HWND, collectors, clipboard or user data.
internal static class PinnedLifecycleCheck
{
    static int checks;
    static void Check(bool state,string label)
    {if(!state)throw new InvalidOperationException("Pinned lifecycle: "+label);checks++;Console.WriteLine("OK pinned lifecycle "+label);}
    sealed class Tracker
    {
        internal int Created,Disposed,Subscribers,Deliveries;
        internal event Action? Feed;
        internal void Attach(Action action){Subscribers++;Feed+=action;}
        internal void Detach(Action action){Subscribers--;Feed-=action;}
        internal void Send()=>Feed?.Invoke();
    }
    sealed class Probe:Border,IDisposable
    {
        readonly Tracker tracker;
        readonly Image payload;
        bool closed;
        internal Probe(Tracker tracker)
        {
            this.tracker=tracker;tracker.Created++;
            var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{32,64,96,255},4);image.Freeze();
            Child=payload=new Image{Source=image,Width=20,Height=20};tracker.Attach(Changed);
        }
        void Changed()=>tracker.Deliveries++;
        public void Dispose()
        {
            if(closed)throw new InvalidOperationException("double disposal");closed=true;
            tracker.Detach(Changed);tracker.Disposed++;payload.Source=null;Child=null;
        }
    }
    internal static void Run()
    {
        checks=0;var folder=Directory.CreateTempSubdirectory("WinNotch-pinned-lifecycle-");bool prior=Ui.English;
        try
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);var tracker=new Tracker();
            try
            {
                shell.CapsuleMode=CapsuleStyle.Notch;
                shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:true,Accent:6,StartupSection:Capsule.CompactTab.Tools));
                shell.Toggle();var tools=shell.Tools;
                tools.PinnedViewFactory=_=>new Probe(tracker);shell.PersistUtilityPin=_=>Task.FromResult(true);
                var requested=tools.RequestPinAsync(PinnedUtility.Qr);
                Check(requested.IsCompletedSuccessfully&&requested.Result,"injected pin request");
                tools.EnsurePinnedView();var old=tools.ActivePinnedView as Probe;
                Check(old!=null&&tracker.Created==1&&tracker.Disposed==0&&tracker.Subscribers==1&&shell.Expanded,"actual visible Tools owns exactly one mounted view");
                tracker.Send();Check(tracker.Deliveries==1,"one active fake subscriber");
                shell.Toggle();
                Check(!shell.Expanded&&tools.ActivePinnedView==null&&old!.Parent==null&&old.Child==null&&tracker.Created==1&&tracker.Disposed==1&&tracker.Subscribers==0,
                    $"collapsed host retires owner instead of remounting (created={tracker.Created}, disposed={tracker.Disposed}, active={tools.ActivePinnedView!=null})");
                // A real panel hidden transition can dismiss after the
                // collapse animation. Verify repeat Suspend and later shape
                // updates cannot resurrect its owner.
                tools.SuspendPinnedView();shell.UpdateShape();shell.FitCompact();shell.UpdateShape();tracker.Send();
                Check(!shell.Expanded&&tools.ActivePinnedView==null&&tracker.Created==tracker.Disposed&&tracker.Subscribers==0&&tracker.Deliveries==1,
                    "post-hide resize/refit and late feed never recreate hidden pin");
                shell.OpenCollapsedSection(Capsule.CompactTab.Tools);var next=tools.ActivePinnedView;
                Check(shell.Expanded&&next!=null&&!ReferenceEquals(old,next)&&tracker.Created==2&&tracker.Disposed==1&&tracker.Subscribers==1,"actual re-expand creates fresh owner once");
                shell.UpdateShape();shell.FitCompact();tools.EnsurePinnedView();tracker.Send();
                Check(ReferenceEquals(next,tools.ActivePinnedView)&&tracker.Created==2&&tracker.Disposed==1&&tracker.Subscribers==1&&tracker.Deliveries==2,
                    "visible re-fit reuses same pinned owner, one subscription");
                shell.Toggle();shell.UpdateShape();
                Check(!shell.Expanded&&tools.ActivePinnedView==null&&tracker.Created==2&&tracker.Disposed==2&&tracker.Subscribers==0,
                    "second collapse retains zero owner/subscriber roots");
                Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"fixture never initializes HWND or outside mouse hook");
            }
            finally {shell.Close();}
            Check(tracker.Created==tracker.Disposed&&tracker.Subscribers==0,"closed test shell holds no disposable pin ownership");
        }
        finally {Ui.Apply(new ResourceDictionary(),prior);folder.Delete(true);}
        Console.WriteLine($"OK {checks} pinned lifecycle checks (synthetic detached capsule; no HWND)");
    }
}
