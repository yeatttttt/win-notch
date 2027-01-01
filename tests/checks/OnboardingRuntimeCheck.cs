using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using T=WinNotch.Settings.OnboardingStateStore;
using Button=System.Windows.Controls.Button;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;

// The actual inline shell and actual Settings Help route with an owned temporary
// marker/profile and synthetic providers. Neither Program nor a native window
// is started, no operating-system preference or input service is invoked.
internal static class OnboardingRuntimeCheck
{
    static int checks;
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Check(bool value,string label){if(!value)throw new InvalidOperationException("Onboarding runtime: "+label);checks++;Console.WriteLine("OK onboarding runtime "+label);}
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void Until(Func<bool> done){var watch=System.Diagnostics.Stopwatch.StartNew();while(!done()&&watch.Elapsed<TimeSpan.FromSeconds(10)){Pump();Thread.Sleep(1);}if(!done())throw new TimeoutException("Onboarding runtime fixture");}
    static void Wait(Task task){Until(()=>task.IsCompleted);task.GetAwaiter().GetResult();}
    static U Wait<U>(Task<U> task){Wait((Task)task);return task.GetAwaiter().GetResult();}
    static void Body(Capsule shell)=>typeof(Capsule).GetMethod("ClickBody",Hidden)!.Invoke(shell,null);
    static void Click(ParallelOnboardingPage page,Button button){Check(button.IsEnabled&&button.Focusable&&!string.IsNullOrEmpty(AutomationProperties.GetName(button)),"real labeled guide action");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Until(()=>!page.Busy);Pump();}
    static bool Within(FrameworkElement view,FrameworkElement root)
    {if(view.Visibility!=Visibility.Visible||view.ActualWidth<=0||view.ActualHeight<=0)return false;var b=view.TransformToAncestor(root).TransformBounds(new Rect(new Point(),view.RenderSize));return b.Left>=-.5&&b.Top>=-.5&&b.Right<=root.ActualWidth+.5&&b.Bottom<=root.ActualHeight+.5;}
    static void Draw(Capsule shell,string name,bool portrait,double dpi)
    {
        void Capture()=>typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[shell,"onboarding-runtime-"+name,portrait,dpi,null]);
        Capture();Pump();Capture();Pump();
        Check(PresentationSource.FromVisual(shell)==null,"no native HWND "+name);
        if(shell.PageScroll.Content is ParallelOnboardingPage page)
            Check(Within(page.SkipButton,page)&&Within(page.NextButton,page)&&
                (page.ConfirmedCursor.Step==GuideStep.Capsule||Within(page.BackButton,page)),"visible pinned guide footer "+name);
    }
    static void Marker(T store,T.Outcome state,T.Step? step)
    {
        var i=Wait(store.InspectAsync());
        Check(i.Progress?.Outcome==state&&i.Progress.CurrentStep==step,"confirmed durable "+state+" / "+step);
    }
    static void Help(Capsule shell,OnboardingShellHost host,Preferences p,string folder)
    {
        var options=new Options(p,shell.Feeds,startupReader:()=>Task.FromResult(false),autoApply:true,
            checkedPersist:(_,_)=>throw new InvalidOperationException("unexpected preferences write"),
            startupPersist:(_,_)=>throw new InvalidOperationException("unexpected startup write"),checkedRead:()=>Task.FromResult(p),
            vaultReader:()=>Task.FromResult(WinNotch.Voice.ObsidianNotes.ReadVaultSetting(Path.Combine(folder,"fixture-vault.txt"))),
            vaultPersist:(_,_)=>throw new InvalidOperationException("unexpected vault write"),
            cityReader:()=>Task.FromResult(""),cityPersist:(_,_)=>throw new InvalidOperationException("unexpected city write"),canonicalUserMode:true);
        host.AttachHelp(options);shell.OpenPage("Settings",options,()=>false);options.SelectCategory(Options.Category.Help);

        // Unavailable progress remains disabled after the real async inspection;
        // enabled routes await their button explicitly in the caller.
    }
    static void Manual(Capsule shell,OnboardingShellHost host,Preferences p,string folder,string name,bool portrait,double dpi)
    {
        Help(shell,host,p,folder);var options=(Options)shell.PageScroll.Content;
        Until(()=>options.OnboardingHelpAction!.IsEnabled);Draw(shell,name,portrait,dpi);
        Check(Within(options.OnboardingHelpAction!,options),"visible Settings Help action "+name);
        Wait(options.OpenOnboardingHelpAsync());Until(()=>ReferenceEquals(shell.PageScroll.Content,host.ActivePage)&&host.ActivePage!=null);
    }
    static void Fresh(string folder,bool en,DockEdge edge,double dpi,bool finish)
    {
        string path=Path.Combine(folder,"settings.json");var store=new T(path);var admission=new OnboardingStartupAdmission(store);
        var p=new Preferences(SectionFirst:true,Compact:true,AutoClipboard:false,City:"",English:en,StartupSection:Capsule.CompactTab.System,HoverToOpen:true);
        bool portrait=edge!=DockEdge.Top;string key=$"{(en?"en":"ru")}-{edge.ToString().ToLowerInvariant()}-{dpi*100:0}";
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        try
        {
            shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",edge,true));
            bool blocked=true;using var host=new OnboardingShellHost(shell,store,admission,()=>new(edge,p.Density,p.HoverToOpen,ReplayAvailable:true),()=>blocked,()=>true);
            bool initialized=Wait(admission.PrepareAsync(async()=>{var i=await store.InspectAsync();Check(i.Progress?.Outcome==T.Outcome.Pending,"reserve precedes normal preference initialization");File.WriteAllText(path,"{}");return true;}));
            Check(initialized&&host.ActivePage==null,"startup never presents guide");
            shell.Toggle();Check(shell.Expanded&&host.ActivePage==null,"programmatic expansion does not offer");shell.Toggle();
            Body(shell);Check(host.ActivePage==null,"blocked explicit entry does not offer");shell.Toggle();blocked=false;
            shell.OpenCollapsedSection(Capsule.CompactTab.System);Check(host.ActivePage==null,"explicit widget retains own route");shell.Toggle();
            Body(shell);Until(()=>host.ActivePage!=null);var page=host.ActivePage!;
            Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,page)&&page.ConfirmedCursor.Step==GuideStep.Capsule,"actual explicit general click presents inline first-run guide");
            Draw(shell,key+"-first",portrait,dpi);
            Click(page,page.NextButton);Marker(store,T.Outcome.Pending,T.Step.Personalize);Draw(shell,key+"-personalize",portrait,dpi);
            shell.ClosePage();Until(()=>host.ActivePage==null&&!shell.PageOpen);Pump();
            Marker(store,T.Outcome.Pending,T.Step.Personalize);Check(shell.SelectedTab==Capsule.CompactTab.System,"close returns to actual section");
            shell.Toggle();Body(shell);Check(host.ActivePage==null,"closed guide requires manual Resume, not repeat auto offer");
            Manual(shell,host,p,folder,key+"-help-resume",portrait,dpi);page=host.ActivePage!;
            Check(page.ConfirmedCursor.Step==GuideStep.Personalize,"Help opens last confirmed step");
            Click(page,page.NextButton);Draw(shell,key+"-final",portrait,dpi);
            if(finish){Click(page,page.NextButton);Marker(store,T.Outcome.Completed,null);}
            else{Click(page,page.SkipButton);Marker(store,T.Outcome.Skipped,null);}
            Until(()=>host.ActivePage==null&&!shell.PageOpen);Check(shell.SelectedTab==Capsule.CompactTab.System,"terminal returns to actual prior section");
            Manual(shell,host,p,folder,key+"-help-replay",portrait,dpi);page=host.ActivePage!;
            Check(page.ConfirmedCursor.Step==GuideStep.Capsule,"explicit replay begins at first step");Click(page,page.SkipButton);
            Until(()=>host.ActivePage==null&&!shell.PageOpen);Marker(store,finish?T.Outcome.Completed:T.Outcome.Skipped,null);
            Check(File.ReadAllText(path)=="{}","guide never writes normal preferences");
        }
        finally{shell.Tools.Dispose();shell.StopFeeds();shell.Close();Wait(store.InspectAsync());}
    }
    static void Existing(string folder,bool corrupt)
    {
        string path=Path.Combine(folder,"settings.json"),original=corrupt?"!invalid preferences!":"{\"Accent\":4}";
        File.WriteAllText(path,original);var store=new T(path);var admission=new OnboardingStartupAdmission(store);
        if(corrupt)File.WriteAllText(store.MarkerFile,"!invalid marker!");
        var p=new Preferences(SectionFirst:true,Compact:true,AutoClipboard:false,English:true,City:"",StartupSection:Capsule.CompactTab.System);
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        try
        {
            shell.Configure(p);using var host=new OnboardingShellHost(shell,store,admission,()=>new(DockEdge.Top,CollapsedDensity.Standard,false),()=>false,()=>true);
            Check(Wait(admission.PrepareAsync(()=>Task.FromResult(true))),"existing/corrupt setup still initializes");
            Body(shell);Check(shell.Expanded&&host.ActivePage==null&&Wait(store.InspectAsync()).Marker==(corrupt?T.FileState.Corrupt:T.FileState.Absent),"existing/corrupt setup never auto offers");
            if(corrupt)
            {
                Help(shell,host,p,folder);var options=(Options)shell.PageScroll.Content;
                Wait(options.RefreshOnboardingHelpAsync());Draw(shell,"corrupt-help",true,1.5);
                Check(!options.OnboardingHelpAction!.IsEnabled&&host.ActivePage==null,"corrupt progress leaves Help honestly unavailable");
                Check(File.ReadAllText(store.MarkerFile)=="!invalid marker!","corrupt marker is not repaired automatically");
            }
            else
            {
                Manual(shell,host,p,folder,"existing-help",false,1);var page=host.ActivePage!;Click(page,page.SkipButton);Marker(store,T.Outcome.Skipped,null);
            }
            Check(File.ReadAllText(path)==original,"existing/corrupt preference bytes preserved");
        }
        finally{shell.Tools.Dispose();shell.StopFeeds();shell.Close();Wait(store.InspectAsync());}
    }
    internal static void Run()
    {
        checks=0;bool oldLanguage=Ui.English;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root=Directory.CreateTempSubdirectory("WinNotch-onboarding-runtime-");
        try
        {
            string Fixture(string label)=>Directory.CreateDirectory(Path.Combine(root.FullName,label)).FullName;
            Fresh(Fixture("en-top"),true,DockEdge.Top,1,true);
            Fresh(Fixture("ru-right"),false,DockEdge.Right,1.5,false);
            Fresh(Fixture("ru-left"),false,DockEdge.Left,1.25,true);
            Existing(Fixture("existing"),false);Existing(Fixture("corrupt"),true);
            Console.WriteLine("Onboarding runtime passed: "+checks+" (actual detached canonical shell, synthetic marker)");
        }
        finally{Ui.Apply(new ResourceDictionary(),oldLanguage);SynchronizationContext.SetSynchronizationContext(prior);root.Delete(true);}
    }
}