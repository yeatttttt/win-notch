using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using T=WinNotch.Settings.OnboardingStateStore;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Rect=System.Windows.Rect;
using Brushes=System.Windows.Media.Brushes;

// Native detached WPF + the actual dormant persisted store and lifetime on
// unique app-owned synthetic temp files. Never create an HWND, load real
// preferences, acquire an input lease or activate Program/Core/Settings.
internal static class OnboardingGuideAdapterCheck
{
    static int checks;
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException("Onboarding adapter: "+label);checks++;Console.WriteLine("OK onboarding adapter "+label);}
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void Until(Func<bool> done){var watch=System.Diagnostics.Stopwatch.StartNew();while(!done()&&watch.Elapsed<TimeSpan.FromSeconds(8)){Pump();Thread.Sleep(1);}if(!done())throw new TimeoutException("Detached adapter fixture");}
    static void Wait(Task task){Until(()=>task.IsCompleted);task.GetAwaiter().GetResult();}
    static V Wait<V>(Task<V> task){Wait((Task)task);return task.GetAwaiter().GetResult();}
    static IEnumerable<U> Find<U>(DependencyObject root) where U:DependencyObject
    {if(root is U hit)yield return hit;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<U>(VisualTreeHelper.GetChild(root,i)))yield return child;}
    static void Click(ParallelOnboardingPage page,Button b)
    {Check(b.IsEnabled,"admitted native control "+AutomationProperties.GetName(b));b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Until(()=>!page.Busy);Pump();}
    static bool Within(FrameworkElement e,FrameworkElement root)
    {if(e.ActualWidth<=0||e.ActualHeight<=0||e.Visibility!=Visibility.Visible)return false;var b=e.TransformToAncestor(root).TransformBounds(new Rect(new Point(),e.RenderSize));return b.Left>=-.5&&b.Top>=-.5&&b.Right<=root.ActualWidth+.5&&b.Bottom<=root.ActualHeight+.5;}
    static Border Host(bool en,double dpi,double inset)
    {
        var root=new Border{Background=Brushes.Black,Padding=new Thickness(inset,16,inset,16),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,3);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));return root;
    }
    static void Layout(Border root,ParallelOnboardingPage page,double w,double dpi,string? snap=null,double? limited=null)
    {
        double h=limited??Math.Max(300,page.HeightAt(w-root.Padding.Left-root.Padding.Right)+root.Padding.Top+root.Padding.Bottom);
        root.InvalidateMeasure();root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();Pump();root.UpdateLayout();
        if(snap!=null)
        {
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(w*dpi),(int)Math.Ceiling(h*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using var output=File.Create("artifacts/onboarding-adapter-"+snap+".png");png.Save(output);
        }
    }
    static string Profile(string root,bool existing)
    {
        var path=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);string settings=Path.Combine(path,"settings.json");
        if(existing)File.WriteAllBytes(settings,Encoding.UTF8.GetBytes("{\"Accent\":3,\"HoverToOpen\":false,\"City\":\"Synthetic city\"}"));return settings;
    }
    static GuideContext Sample(DockEdge edge,bool en)=>new(edge,CollapsedDensity.Standard,en,PlayerAvailable:en,AiAvailable:en,
        GameShortcut:en?"Ctrl+Shift+F12":null,GameOverlayEnabled:en,ReplayAvailable:true);
    static T.Session Manual(T store)
    {var r=Wait(store.BeginManualAsync());Check(r is{Status:T.Status.Started,Session:not null},"actual explicit manual admission");return r.Session!;}
    static void AssertStep(T store,GuideStep step,T.Outcome outcome=T.Outcome.Pending)
    {
        var inspection=Wait(store.InspectAsync());
        Check(inspection.Marker==T.FileState.Readable&&inspection.Progress?.Outcome==outcome&&
            inspection.Progress.CurrentStep==(outcome==T.Outcome.Pending?(T.Step?)(int)step:null),"actual acknowledged durable "+outcome+" / "+step);
    }
    static void Matrix(string folder)
    {
        foreach(bool en in new[]{false,true})foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            bool narrow=edge!=DockEdge.Top||dpi==1.5;double w=narrow?346:540;string label=$"{(en?"en":"ru")}-{edge.ToString().ToLowerInvariant()}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
            string settings=Profile(folder,true);byte[] original=File.ReadAllBytes(settings);var store=new T(settings);var calls=new List<T.Action>();long epoch=1;
            Task<T.Result> Apply(T.Session s,T.Action a){calls.Add(a);return store.ApplyAsync(s,a);}
            var root=Host(en,dpi,narrow?12:24);var started=Wait(store.BeginManualAsync());
            var adapter=OnboardingGuideAdapter.FromManual(started,Sample(edge,en),epoch,()=>epoch,Apply)??throw new InvalidOperationException("valid manual start rejected");
            var page=adapter.Page;root.Child=page;int focus=0,dismiss=0;page.Dismissed+=()=>dismiss++;
            bool capture=dpi==1.5||dpi==1&&edge==DockEdge.Top;
            void Draw(string stage)=>Layout(root,page,w,dpi,capture?label+"-"+stage:null);
            void Footer(string stage)
            {
                Check(Within(page.SkipButton,root)&&Within(page.NextButton,root)&&(page.ConfirmedCursor.Step==GuideStep.Capsule||Within(page.BackButton,root))&&
                    page.ContentScroll.ScrollableHeight<=1,label+" "+stage+" native footer and natural scroll bounds");
                var peer=new ButtonAutomationPeer(page.NextButton);
                Check(peer.GetName()==(string)page.NextButton.Content&&page.NextButton.FocusVisualStyle!=null,label+" "+stage+" keyboard/UIA label and focus style");
            }
            Draw("step1");Footer("first");AssertStep(store,GuideStep.Capsule);
            Check(Find<TextBlock>(page).Any(t=>Equals(t.Tag,"guide-heading")&&t.Text==(en?"WinNotch is right there":"WinNotch рядом")),label+" actual localized first step");
            Check(calls.Count==0&&focus==0&&!adapter.TryRequestKeyboardEntry(false,_=>{focus++;return true;}),label+" no passive focus or additional mutation on create");
            Check(adapter.TryRequestKeyboardEntry(true,target=>{focus++;return ReferenceEquals(target,page.SkipButton);})&&focus==1,label+" only explicit authorized fake focus boundary, no actual focus request");
            Click(page,page.NextButton);Draw("step2");Footer("personalize");AssertStep(store,GuideStep.Personalize);
            byte[] marker=File.ReadAllBytes(store.MarkerFile);var right=Find<Button>(page).Single(b=>Equals(b.Tag,DockEdge.Right));Click(page,right);
            Check(page.SampleEdge==DockEdge.Right&&File.ReadAllBytes(store.MarkerFile).SequenceEqual(marker)&&File.ReadAllBytes(settings).SequenceEqual(original)&&calls.SequenceEqual(new[]{T.Action.Next}),label+" preview selection changes neither marker nor Preferences");
            // Resize with a real persisted step, without writing or creating a
            // second session; no extra layout-state transition.
            Layout(root,page,narrow?540:346,dpi);Check(File.ReadAllBytes(store.MarkerFile).SequenceEqual(marker)&&page.ConfirmedCursor.Step==GuideStep.Personalize,label+" resize preserves exact acknowledged session/marker");
            Draw("step2-restored");Click(page,page.NextButton);Draw("step3");Footer("quick access");AssertStep(store,GuideStep.QuickAccess);
            Check(adapter.Current?.CurrentStep==T.Step.Overlay&&page.ConfirmedCursor.Step==GuideStep.QuickAccess,label+" QuickAccess maps to persisted Overlay, no schema change");
            Click(page,page.NextButton);Wait(adapter.RetireAsync());AssertStep(store,GuideStep.QuickAccess,T.Outcome.Completed);
            Check(page.Closed&&dismiss==1&&!adapter.PresentationValid&&calls.SequenceEqual(new[]{T.Action.Next,T.Action.Next,T.Action.Done})&&File.ReadAllBytes(settings).SequenceEqual(original),label+" actual Done persists Completed and no duplicate Close/write");
            Check(!adapter.TryRequestKeyboardEntry(true,_=>{focus++;return true;})&&focus==1,label+" retired route cannot reacquire focus");root.Child=null;
        }
    }
    static void FirstRunAndReplay(string folder)
    {
        string settings=Profile(folder,false);var store=new T(settings);var admission=new OnboardingStartupAdmission(store);byte[] original=Encoding.UTF8.GetBytes("{\"Accent\":3}");
        var normal=Wait(admission.PrepareAsync(async()=>{AssertStep(store,GuideStep.Capsule);await File.WriteAllBytesAsync(settings,original);return 17;}));
        Check(normal==17&&admission.TakeReserved(false,true)==null&&admission.TakeReserved(true,false)==null,"durable Pending before synthetic normal initialization, no passive/unsafe offer");
        var reserved=admission.TakeReserved(true,true);Check(reserved!=null&&admission.TakeReserved(true,true)==null,"explicit eligible reservation taken exactly once");
        long epoch=7;var context=Sample(DockEdge.Top,false);var root=Host(false,1.5,12);var adapter=OnboardingGuideAdapter.FromReserved(reserved,context,epoch,()=>epoch,store.ApplyAsync)??throw new InvalidOperationException();
        root.Child=adapter.Page;Layout(root,adapter.Page,346,1.5,"ru-top-first-run-synthetic");
        var busy=Wait(store.BeginManualAsync());Check(busy.Status==T.Status.AlreadyOpen&&OnboardingGuideAdapter.FromManual(busy,context,epoch,()=>epoch,store.ApplyAsync)==null,"AlreadyOpen does not create second view");
        Click(adapter.Page,adapter.Page.SkipButton);Wait(adapter.RetireAsync());AssertStep(store,GuideStep.Capsule,T.Outcome.Skipped);
        byte[] skipped=File.ReadAllBytes(store.MarkerFile);root.Child=null;epoch++;
        var replay=Wait(store.BeginManualAsync());Check(replay.Session?.Kind==T.SessionKind.Replay,"explicit replay of skipped guide");
        var again=OnboardingGuideAdapter.FromManual(replay,context,epoch,()=>epoch,store.ApplyAsync)!;root.Child=again.Page;Layout(root,again.Page,346,1.5,"ru-top-replay-synthetic");
        Click(again.Page,again.Page.NextButton);Check(again.Page.ConfirmedCursor.Step==GuideStep.Personalize&&File.ReadAllBytes(store.MarkerFile).SequenceEqual(skipped),"replay Next is memory-only");
        Click(again.Page,again.Page.SkipButton);Wait(again.RetireAsync());Check(File.ReadAllBytes(store.MarkerFile).SequenceEqual(skipped),"replay Skip closes while preserving prior exact terminal marker");root.Child=null;epoch++;
        var complete=OnboardingGuideAdapter.FromManual(Wait(store.BeginManualAsync()),context,epoch,()=>epoch,store.ApplyAsync)!;root.Child=complete.Page;Layout(root,complete.Page,346,1.5);
        Click(complete.Page,complete.Page.NextButton);Click(complete.Page,complete.Page.NextButton);Click(complete.Page,complete.Page.NextButton);Wait(complete.RetireAsync());AssertStep(store,GuideStep.QuickAccess,T.Outcome.Completed);
        byte[] done=File.ReadAllBytes(store.MarkerFile);Check(!done.SequenceEqual(skipped)&&File.ReadAllBytes(settings).SequenceEqual(original),"only explicit Done upgrades skipped marker, synthetic Preferences unchanged");root.Child=null;epoch++;
        var doneReplay=OnboardingGuideAdapter.FromManual(Wait(store.BeginManualAsync()),context,epoch,()=>epoch,store.ApplyAsync)!;root.Child=doneReplay.Page;Layout(root,doneReplay.Page,346,1.5);
        Click(doneReplay.Page,doneReplay.Page.NextButton);Click(doneReplay.Page,doneReplay.Page.NextButton);Click(doneReplay.Page,doneReplay.Page.NextButton);Wait(doneReplay.RetireAsync());
        Check(File.ReadAllBytes(store.MarkerFile).SequenceEqual(done),"completed replay Done is no extra marker write");root.Child=null;
    }
    static void HeldClose(string folder,bool explicitlyRetire)
    {
        string settings=Profile(folder,true);byte[] original=File.ReadAllBytes(settings);var store=new T(settings);var started=Wait(store.BeginManualAsync());long epoch=10;
        var writes=new List<(Guid Id,long Sequence,T.Action Action)>();
        var committed=new TaskCompletionSource<T.Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<T.Result> Apply(T.Session expected,T.Action action)
        {
            writes.Add((expected.Id,expected.Sequence,action));var result=await store.ApplyAsync(expected,action);
            if(action==T.Action.Next){committed.TrySetResult(result);await release.Task;}return result;
        }
        var root=Host(true,1.5,12);var adapter=OnboardingGuideAdapter.FromManual(started,Sample(DockEdge.Right,true),epoch,()=>epoch,Apply)!;var page=adapter.Page;root.Child=page;int dismiss=0;page.Dismissed+=()=>dismiss++;
        Layout(root,page,346,1.5);var next=page.ActAsync(GuideAction.Next);var acknowledged=Wait(committed.Task);
        Check(acknowledged is{Status:T.Status.Changed,Session:{CurrentStep:T.Step.Personalize}}&&page.Busy&&page.ConfirmedCursor.Step==GuideStep.Capsule&&writes.Count==1,"actual durable Next held before UI publication");
        Wait(page.ActAsync(GuideAction.Skip));Check(writes.Count==1&&!page.SkipButton.IsEnabled&&!page.NextButton.IsEnabled,"held action rejects duplicate/competing route writes");
        epoch++;Check(!adapter.PresentationValid&&!adapter.TryRequestKeyboardEntry(true,_=>throw new InvalidOperationException("stale focus")),"epoch invalidation immediately prevents fake focus");
        Task? retirement=explicitlyRetire?adapter.RetireAsync():null;
        if(explicitlyRetire)Check(page.Closed&&dismiss==1&&!retirement!.IsCompleted,"explicit close retires view immediately while actual Next completion held");
        release.TrySetResult();Wait(next);if(retirement!=null)Wait(retirement);Wait(adapter.RetireAsync());
        Check(page.Closed&&dismiss==1&&Find<TextBlock>(page).Any(t=>Equals(t.Tag,"guide-heading")&&t.Text=="WinNotch is right there"),"late result cannot republish page after route epoch change");
        Check(writes.Count==2&&writes[0].Action==T.Action.Next&&writes[1]==(acknowledged.Session!.Id,acknowledged.Session.Sequence,T.Action.Close),"latest actual same-owner durable session closed exactly once");
        AssertStep(store,GuideStep.Personalize);var resumed=Wait(store.BeginManualAsync());Check(resumed.Session is{Kind:T.SessionKind.Resume,CurrentStep:T.Step.Personalize}&&resumed.Session.Id!=started.Session!.Id,"manual Resume uses durable step after close, new owned session");
        Wait(page.ActAsync(GuideAction.Skip));Wait(adapter.RetireAsync());Check(writes.Count==2&&File.ReadAllBytes(settings).SequenceEqual(original),"retired old view cannot touch newer session or Preferences");
        Wait(store.ApplyAsync(resumed.Session!,T.Action.Close));root.Child=null;
    }
    static void LatePublication(string folder)
    {
        string settings=Profile(folder,true);byte[] original=File.ReadAllBytes(settings);var store=new T(settings);var root=Host(true,1.5,12);var started=Wait(store.BeginManualAsync());
        long epoch=30;bool armed=false;int reads=0;var calls=new List<(T.Session,T.Action)>();
        // Deterministic host epoch changes only after the adapter's own
        // pre-action and post-result checks. The last read occurs in Page's
        // Dispatcher continuation immediately before render.
        long Generation()=>!armed||++reads<=3?epoch:epoch+1;
        Task<T.Result> Apply(T.Session s,T.Action a){calls.Add((s,a));return store.ApplyAsync(s,a);}
        var adapter=OnboardingGuideAdapter.FromManual(started,Sample(DockEdge.Right,true),epoch,Generation,Apply)!;var page=adapter.Page;root.Child=page;Layout(root,page,346,1.5);
        armed=true;Wait(page.ActAsync(GuideAction.Next));Wait(adapter.RetireAsync());
        Check(reads>=4&&page.Closed&&Find<TextBlock>(page).Any(t=>Equals(t.Tag,"guide-heading")&&t.Text=="WinNotch is right there"),
            "final native publication guard handles epoch change after adapter result validation");
        Check(calls.Count==2&&calls[1].Item2==T.Action.Close&&calls[1].Item1.CurrentStep==T.Step.Personalize&&
            calls[1].Item1.Id==started.Session!.Id,"late publication closes actual advanced same-ID session, not an old displayed sequence");
        AssertStep(store,GuideStep.Personalize);Check(File.ReadAllBytes(settings).SequenceEqual(original),"late publication preserves synthetic Preferences");root.Child=null;
    }
    static void FailureAndShort(string folder)
    {
        string settings=Profile(folder,true);byte[] original=File.ReadAllBytes(settings);var store=new T(settings);long epoch=2;
        var root=Host(false,1.5,12);var started=Wait(store.BeginManualAsync());var adapter=OnboardingGuideAdapter.FromManual(started,Sample(DockEdge.Left,false),epoch,()=>epoch,store.ApplyAsync)!;var page=adapter.Page;root.Child=page;
        // Locked real synthetic marker prevents an actual transition. The UI
        // must retain the confirmed view, not infer successful advancement.
        byte[] marker=File.ReadAllBytes(store.MarkerFile);
        using(var locked=new FileStream(store.MarkerFile,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            Layout(root,page,346,1.5);Click(page,page.NextButton);Layout(root,page,346,1.5,"ru-left-storage-error");
            Check(page.ConfirmedCursor.Step==GuideStep.Capsule&&!page.Closed&&page.StatusText.Visibility==Visibility.Visible&&page.NextButton.IsEnabled,"actual marker read failure leaves exact prior UI with honest Retry/Close");
        }
        Check(File.ReadAllBytes(store.MarkerFile).SequenceEqual(marker),"failed write preserves exact synthetic marker bytes");
        Click(page,page.NextButton);Layout(root,page,346,1.5,"ru-left-retry-short",limited:195);
        Check(page.ConfirmedCursor.Step==GuideStep.Personalize&&page.ContentScroll.ScrollableHeight>0&&Within(page.SkipButton,root)&&Within(page.BackButton,root)&&Within(page.NextButton,root),"real successful retry and short work area preserve exit controls");
        Wait(adapter.RetireAsync());AssertStep(store,GuideStep.Personalize);Check(File.ReadAllBytes(settings).SequenceEqual(original),"failure and close do not mutate synthetic Preferences");root.Child=null;
    }
    internal static void Run()
    {
        checks=0;
        if(System.Windows.Application.Current==null)_=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var owned=Directory.CreateTempSubdirectory("WinNotch-onboarding-view-adapter-");
        try{Matrix(owned.FullName);FirstRunAndReplay(owned.FullName);HeldClose(owned.FullName,true);HeldClose(owned.FullName,false);LatePublication(owned.FullName);FailureAndShort(owned.FullName);Console.WriteLine("Onboarding view adapter passed: "+checks+" (native detached, actual synthetic marker store)");}
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prior);
            string actual=Path.GetFullPath(owned.FullName),temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(actual.StartsWith(temp,StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(actual).StartsWith("WinNotch-onboarding-view-adapter-",StringComparison.Ordinal))Directory.Delete(actual,true);
        }
    }
}