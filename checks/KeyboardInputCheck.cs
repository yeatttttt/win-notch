using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using MenuItem=System.Windows.Controls.MenuItem;

// Native admission fake plus actual detached route callbacks. No Show, no
// physical keyboard, no HWND, no system clipboard, no user notes/calendar.
internal static class KeyboardInputCheck
{
    static int checks;
    static void Check(bool state,string label)
    {if(!state)throw new InvalidOperationException("Keyboard input: "+label);checks++;Console.WriteLine("OK keyboard input "+label);}
    sealed class Fake:IKeyboardActivationHost
    {
        public nint Handle{get;set;}=101;
        public nint Foreground{get;set;}=201;
        internal bool Activatable,Denied,StyleDenied,DestroyedPrevious,ReusedPrevious;
        internal readonly List<nint> Activations=[];
        public bool SetActivatable(bool enabled)
        {if(enabled&&StyleDenied)return false;Activatable=enabled;return true;}
        public bool Activate(nint target)
        {Activations.Add(target);if(Denied&&target==Handle)return false;Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>target==0||(DestroyedPrevious&&target!=Handle)?null:
            new(target,(uint)target+(ReusedPrevious&&target!=Handle?1u:0u),42);
    }
    static void Pure()
    {
        var fake=new Fake();var lease=new KeyboardInputLease(fake);object a=new(),b=new();
        Check(lease.Owner==null&&!fake.Activatable&&fake.Foreground==201,"idle passive host, no activation on construction");
        Check(lease.Acquire(a)&&fake.Activatable&&fake.Foreground==101&&lease.Owns(a),"explicit editor grants actual foreground through verified adapter");long old=lease.Revision;
        Check(lease.Acquire(b)&&lease.Owns(b)&&!lease.Owns(a,old)&&fake.Activations.SequenceEqual(new nint[]{101}),"editor-to-editor transfer preserves original foreground and invalidates queued focus ticket");
        Check(!lease.Release(a,true)&&lease.Owns(b)&&fake.Foreground==101,"stale caller close cannot revoke replacement editor");
        Check(lease.Release(b,true)&&lease.Owner==null&&!fake.Activatable&&fake.Foreground==201&&fake.Activations.SequenceEqual(new nint[]{101,201}),"intentional close restores original only while self owns foreground");
        lease.Acquire(a);fake.Foreground=202;int calls=fake.Activations.Count;
        Check(lease.Release(a,true)&&!fake.Activatable&&fake.Foreground==202&&fake.Activations.Count==calls,"outside app now owns foreground; close cannot steal it");
        lease.Acquire(a);calls=fake.Activations.Count;
        Check(lease.Release(restorePrevious:false)&&fake.Foreground==101&&!fake.Activatable&&fake.Activations.Count==calls,"automatic release no foreground restoration");
        fake.Foreground=201;lease.Acquire(a);fake.DestroyedPrevious=true;calls=fake.Activations.Count;
        Check(lease.Release(a,true)&&fake.Activations.Count==calls&&fake.Foreground==101,"never restore destroyed prior window");
        fake.Foreground=201;fake.DestroyedPrevious=false;lease.Acquire(a);fake.ReusedPrevious=true;calls=fake.Activations.Count;
        Check(lease.Release(a,true)&&fake.Activations.Count==calls&&fake.Foreground==101,"recycled HWND identity cannot redirect restoration");
        fake.Foreground=201;fake.ReusedPrevious=false;fake.Denied=true;
        Check(!lease.Acquire(a)&&lease.Owner==null&&!fake.Activatable&&fake.Foreground==201,"foreground refusal restores passive style and never grants logical ownership");
        fake.Denied=false;fake.StyleDenied=true;calls=fake.Activations.Count;
        Check(!lease.Acquire(a)&&!fake.Activatable&&fake.Activations.Count==calls,"style refusal does not attempt native activation");
        fake.StyleDenied=false;fake.Handle=0;calls=fake.Activations.Count;
        Check(!lease.Acquire(a)&&fake.Activations.Count==calls,"uninitialized native host cannot activate");
    }
    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));var dispatcher=Dispatcher.CurrentDispatcher;var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);bounded.GetAwaiter().GetResult();
    }
    static void Until(Func<bool> done)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task Poll(){while(!done())await Task.Delay(10,timeout.Token);}
        Await(Poll());
    }
    static IEnumerable<T> Find<T>(DependencyObject source)where T:DependencyObject
    {
        if(source is T item)yield return item;
        foreach(var child in LogicalTreeHelper.GetChildren(source).OfType<DependencyObject>())foreach(var result in Find<T>(child))yield return result;
    }
    static Task InvokeTask(object target,string method,params object?[] args)=>(Task)target.GetType().GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,args)!;
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void PickPin(ToolsPanel tools,PinnedUtility pin)
    {
        var item=tools.CreatePinMenu().Items.OfType<MenuItem>().Single(m=>Equals(m.Tag,pin));
        // Raise actual menu command without creating/opening a popup HWND.
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
    static void Routes(string folder)
    {
        var agenda=new Agenda(Path.Combine(folder,"calendar.json"));
        var first=DateTime.Today.AddHours(10);var seed=agenda.AddTimed(first,first.AddHours(1),"Synthetic calendar event");Await(seed);var entry=seed.Result.Single();
        string notes=Path.Combine(folder,"notes.json");NoteBook.Write(notes,["first fixture note","second fixture note"]);
        var fake=new Fake();var lease=new KeyboardInputLease(fake);
        var shell=new Capsule(folder,dismissOnOutsideClick:false){KeyboardInputFixture=lease};
        try
        {
            shell.CapsuleMode=CapsuleStyle.Notch;
            var prefs=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:true,Accent:6,StartupSection:Capsule.CompactTab.Calendar);
            shell.Configure(prefs);shell.Toggle();var calendar=(AgendaPage)shell.CurrentWidget!;
            Await(InvokeTask(calendar,"Refresh"));
            Check(lease.Owner==null&&fake.Foreground==201&&!fake.Activatable,"ordinary Calendar mount/refresh is passive");
            calendar.Edit();
            var title=Find<TextBox>(calendar).Single(t=>AutomationProperties.GetName(t)=="Event title");
            Check(calendar.IsDialogOpen&&lease.Owns(calendar)&&fake.Foreground==101&&shell.PlanKeyboardPointer(title)?.Owner==calendar,
                "actual Calendar Add editor command acquires scoped host before textbox focus (fake native adapter)");
            Check(calendar.TryCloseDialog()&&lease.Owner==null&&fake.Foreground==201&&!fake.Activatable,"actual Calendar dialog close releases and restores original fake app");
            var eventButton=Find<Button>(calendar).Single(b=>Equals(b.Tag,entry.Id)&&b.Content is Grid);
            Click(eventButton);Check(lease.Owns(calendar),"actual event details opens controlled keyboard owner");
            Click(Find<Button>(calendar).Single(b=>AutomationProperties.GetName(b)=="Edit event"));
            title=Find<TextBox>(calendar).Single(t=>AutomationProperties.GetName(t)=="Event title");
            Check(title.Text==entry.Title&&lease.Owns(calendar)&&shell.PlanKeyboardPointer(title)?.Owner==calendar,"existing event Edit uses same active scoped owner and real title field");
            Check(calendar.TryCloseDialog()&&fake.Foreground==201&&lease.Owner==null,"edit close restores previous fake foreground without changing calendar data");
            shell.ShowCompactTab(Capsule.CompactTab.Tools,false,remember:false);
            var tools=shell.Tools;shell.PersistUtilityPin=_=>Task.FromResult(true);
            int pasteCalls=0;
            tools.PinnedViewFactory=pin=>pin==PinnedUtility.Notes?new NoteBook(notes,true):new ParallelImageReader(new ParallelOcrOperations(
                ()=>Task.FromException<System.Windows.Media.Imaging.BitmapSource?>(new InvalidOperationException("fixture forbids chooser")),
                ()=>{pasteCalls++;return Task.FromResult<System.Windows.Media.Imaging.BitmapSource?>(null);},
                _=>Task.FromException<System.Windows.Media.Imaging.BitmapSource>(new InvalidOperationException("fixture forbids real file")),
                _=>Task.FromException<string>(new InvalidOperationException("fixture forbids OCR")),_=>Task.CompletedTask));
            var pin=tools.RequestPinAsync(PinnedUtility.Notes);Await(pin);tools.EnsurePinnedView();var note=(NoteBook)tools.ActivePinnedView!;
            Await(InvokeTask(note,"LoadBookAsync",false));
            var editor=Find<TextBox>(note).Single();var list=Find<System.Windows.Controls.ListBox>(note).Single();
            Check(pin.Result&&lease.Owner==null&&fake.Foreground==201&&!fake.Activatable,"actual pinned Notes mount/load does not take native keyboard");
            Check(shell.PlanKeyboardPointer(editor)?.Owner==note&&shell.PlanKeyboardPointer(list)?.Owner==note&&shell.RequestKeyboardInput(note),
                "actual mounted pinned Notes row/editor click route admits same owner before WPF selection");
            Check(lease.Owns(note)&&fake.Foreground==101,"pinned Notes keyboard target now owns fake native foreground");
            int calls=fake.Activations.Count;
            tools.Toolbox.ShowNotes(notes);var standalone=(NoteBook)shell.PageScroll.Content;
            Check(lease.Owns(standalone)&&fake.Foreground==101&&fake.Activations.Count==calls,"actual standalone Notes transfer retains original focus lease without foreground flicker");
            shell.ClosePage();Check(fake.Foreground==201&&lease.Owner==null,"standalone close restores initial fake foreground");
            // Actual pin menu user callback, with delayed save followed by
            // external focus before completion. It must not re-activate.
            shell.ShowCompactTab(Capsule.CompactTab.Tools,false,remember:false);var barrier=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            shell.PersistUtilityPin=_=>barrier.Task;PickPin(tools,PinnedUtility.Ocr);
            Check(lease.Owns(tools)&&fake.Foreground==101,"explicit pin menu begins focus on Tools while async selection saves");
            fake.Foreground=202;lease.Release(restorePrevious:false);int before=fake.Activations.Count;
            barrier.SetResult(true);Until(()=>tools.CurrentPin==PinnedUtility.Ocr&&tools.ActivePinnedView is ParallelImageReader);
            // Allow the post-await explicit pin callback to run.
            var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);
            Check(lease.Owner==null&&fake.Foreground==202&&fake.Activations.Count==before,"late pin selection after external app switch cannot steal keyboard");
            // Same Tools owner could deliberately reacquire while the older
            // pin save was in flight. Its exact old ticket is still invalid.
            var secondBarrier=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            shell.PersistUtilityPin=_=>secondBarrier.Task;PickPin(tools,PinnedUtility.Notes);
            long stale=lease.Revision;fake.Foreground=203;lease.Release(restorePrevious:false);
            Check(shell.RequestKeyboardInput(tools)&&lease.Revision!=stale,"new explicit same Tools owner has different input revision");
            secondBarrier.SetResult(true);Until(()=>tools.CurrentPin==PinnedUtility.Notes&&tools.ActivePinnedView is NoteBook);
            var secondFrame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>secondFrame.Continue=false));Dispatcher.PushFrame(secondFrame);
            Check(lease.Owns(tools)&&fake.Foreground==101,"old menu completion cannot transfer a newer same-owner keyboard lease");
            shell.ReleaseKeyboardInput(tools);fake.Foreground=202;shell.PersistUtilityPin=_=>Task.FromResult(true);
            var returnOcr=tools.RequestPinAsync(PinnedUtility.Ocr);Await(returnOcr);tools.EnsurePinnedView();
            var ocr=(ParallelImageReader)tools.ActivePinnedView!;var plan=shell.PlanKeyboardPointer(ocr);
            Check(plan?.Owner==ocr&&plan.Value.Focus==ocr&&shell.RequestKeyboardInput(ocr,plan.Value.Focus)&&lease.Owns(ocr)&&pasteCalls==0,
                "actual pinned OCR prompt click gives root keyboard ownership without reading clipboard");
            shell.ShowCompactTab(Capsule.CompactTab.Calendar,false,remember:false);
            Check(lease.Owner==null&&fake.Foreground==101&&!fake.Activatable&&shell.PlanKeyboardPointer(ocr)==null&&!shell.RequestKeyboardInput(ocr),
                "implicit route leave sets passive, retired view cannot reactivate detached host");
            // Explicit new interaction captures whichever foreign app owns
            // foreground next. Ordinary hover/mount does not claim it.
            fake.Foreground=202;shell.ShowCompactTab(Capsule.CompactTab.Tools,false,remember:false);ocr=(ParallelImageReader)tools.ActivePinnedView!;
            Check(lease.Owner==null&&shell.RequestKeyboardInput(ocr,ocr),"explicit new mounted OCR click acquires fresh lease");shell.Toggle();
            Check(!shell.Expanded&&lease.Owner==null&&fake.Foreground==202&&!fake.Activatable&&!shell.RequestKeyboardInput(ocr),"intentional collapse restores current original fake app; no stale hidden input");
            shell.OpenCollapsedSection(Capsule.CompactTab.Tools);ocr=(ParallelImageReader)tools.ActivePinnedView!;
            Check(lease.Owner==null&&!fake.Activatable&&fake.Foreground==202,"programmatic collapsed Tools expansion remains passive");shell.Toggle();
            shell.ClickCollapsedTab(Capsule.CompactTab.Tools);ocr=(ParallelImageReader)tools.ActivePinnedView!;
            Check(lease.Owns(ocr)&&fake.Activatable&&fake.Foreground==101,"actual collapsed Tools dock click grants pinned editor lease without second click");shell.SetGameActive(true);
            Check(lease.Owner==null&&!fake.Activatable&&shell.PlanKeyboardPointer(ocr)==null&&!shell.RequestKeyboardInput(ocr),"game/pass-through transition clears, never activates editor");
            shell.SetGameActive(false);if(!shell.Expanded)shell.OpenCollapsedSection(Capsule.CompactTab.Calendar);
            fake.Foreground=202;var options=new Options(prefs);shell.OpenPage("fixture Settings",options);
            Check(lease.Owns(options)&&fake.Foreground==101,"explicit Settings open owns foreground");
            int transitions=fake.Activations.Count;var permit=shell.BeginSettingsKeyboardReopen(options);
            using(permit.Scope)
            {
                var changed=prefs with{English=!prefs.English};shell.Configure(changed);
                Check(permit.Admission()&&fake.Foreground==101,"actual Settings rebuild retains exact still-current lease");
                options=new Options(changed);shell.OpenPage("fixture rebuilt Settings",options,permit.Admission);
                Check(lease.Owns(options)&&fake.Activations.Count==transitions,"replacement Settings receives transfer without foreground flicker");
            }
            shell.ClosePage();Check(fake.Foreground==202&&lease.Owner==null,"rebuilt Settings close restores original foreground");
            options=new Options(prefs);shell.OpenPage("fixture Settings",options);fake.Foreground=203;lease.Release();
            permit=shell.BeginSettingsKeyboardReopen(options);transitions=fake.Activations.Count;
            using(permit.Scope){shell.ClosePage();shell.Configure(prefs);options=new Options(prefs);shell.OpenPage("fixture reopened Settings",options,permit.Admission);}
            Check(lease.Owner==null&&fake.Foreground==203&&fake.Activations.Count==transitions,"async Settings save/reload after external focus change reopens passively");shell.ClosePage();
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive&&pasteCalls==0,"detached fixture never opens HWND, intercepts input or touches clipboard");
            Check(agenda.Read().GetAwaiter().GetResult().Single()==entry,"calendar title data remains exactly fixture original");
        }
        finally{shell.Close();}
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;bool language=Ui.English;
        var folder=Directory.CreateTempSubdirectory("WinNotch-keyboard-input-fixture-");SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try{Pure();Routes(folder.FullName);Console.WriteLine($"OK {checks} keyboard input checks (fake native host + actual detached routes; NOT HWND/physical keyboard proof)");}
        finally{Ui.Apply(new ResourceDictionary(),language);SynchronizationContext.SetSynchronizationContext(prior);folder.Delete(true);}
    }
}
