using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Image=System.Windows.Controls.Image;
using ListBox=System.Windows.Controls.ListBox;
using Size=System.Windows.Size;
using Brushes=System.Windows.Media.Brushes;

// Standalone workload. Real route and detached WPF state transitions; never
// Show or initialize a window, activate a feed, read system clipboard or start
// an actual pinned tool's native operation. Counters/roots are assertions;
// process RAM, weak references and natural GC are informational only.
internal static class LifecycleRetentionSoakCheck
{
    const int Warmup=10;
    static int checks;
    static void Check(bool state,string label)
    {if(!state)throw new InvalidOperationException("Lifecycle soak: "+label);checks++;}
    static T Field<T>(object target,string name)=>(T)target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(target)!;
    static void Lifecycle(FrameworkElement element,RoutedEvent route)=>element.RaiseEvent(new RoutedEventArgs(route,element));
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Idle()
    {
        var dispatcher=Dispatcher.CurrentDispatcher;var frame=new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);
    }
    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));var dispatcher=Dispatcher.CurrentDispatcher;var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);bounded.GetAwaiter().GetResult();
    }
    static BitmapSource Bitmap(int seed)
    {
        const int width=128,height=128,stride=width*4;
        var pixels=new byte[stride*height];for(int i=0;i<pixels.Length;i+=4){pixels[i]=(byte)seed;pixels[i+1]=(byte)(seed>>8);pixels[i+3]=255;}
        var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,stride);bitmap.Freeze();return bitmap;
    }
    static IEnumerable<Image> Images(DependencyObject root)
    {
        if(root is Image image)yield return image;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var item in Images(child))yield return item;
    }
    sealed class ClipHistory
    {
        internal readonly List<ClipBoardPage.Snippet> Clips;
        readonly ClipBoardPage.Snippet favorite=new("fixture favorite",5,true),grouped=new("fixture grouped",5,false);
        readonly ClipboardGroupCatalog catalog;
        readonly List<WeakReference> evictedImages;
        readonly string name;
        int groupCount;
        internal long MaxPayload;
        internal ClipHistory(List<ClipBoardPage.Snippet> clips,ClipboardGroupCatalog catalog,List<WeakReference> evictedImages,string name)
        {
            Clips=clips;this.catalog=catalog;this.evictedImages=evictedImages;this.name=name;
            Clips.Add(favorite);Clips.Add(grouped);
            for(int i=0;i<48;i++)Clips.Add(i%12==11?new($"fixture image {i}",0,false,Bitmap(i)):new($"fixture text {i}",0,false));
            groupCount=catalog.FilterIds.Count();
        }
        internal void Cycle(ClipBoardPage page,int index)
        {
            string tag=$"{name} cycle {index}";
            var rows=Field<StackPanel>(page,"rows");var tabs=Field<Dictionary<int,Button>>(page,"groupTabs");
            Check(rows.Children.Count==0||index<0,tag+" cached page enters without old detached rows");
            Lifecycle(page,FrameworkElement.LoadedEvent);
            int selected=index%3==0?5:4;
            Click(tabs[selected]);page.Measure(new Size(330,260));page.Arrange(new Rect(0,0,330,260));page.UpdateLayout();
            var expected=Clips.Where(c=>ClipBoardPage.MatchesFilter(c,selected)).ToArray();
            var actual=Images(rows).Select(image=>image.Source).OfType<BitmapSource>().ToArray();
            Check(Field<int>(page,"group")==selected&&rows.Children.Count==expected.Length,tag+" exact selected row count");
            Check(actual.Length==expected.Count(c=>c.Image!=null)&&actual.All(source=>expected.Any(c=>ReferenceEquals(source,c.Image))),tag+" only current history bitmap payloads visible");
            if(index%3==1)
            {
                var clear=Field<Button>(page,"clearCategory");Click(clear);
                Check(Field<object?>(page,"pendingClear")!=null,tag+" clear prompt captures synthetic candidates only");
            }
            else if(index%3==2)
            {
                var create=FindButton(page,"new-group");Click(create);
                Check(Field<object?>(page,"inlineEditor")!=null,tag+" synthetic group editor mounted, no commit");
            }
            var row=rows.Children.OfType<FrameworkElement>().First();var menu=row.ContextMenu;
            if(menu!=null)menu.PlacementTarget=row; // do not open native popup
            int count=Clips.Count;Lifecycle(page,FrameworkElement.UnloadedEvent);
            Check(rows.Children.Count==0&&!Images(rows).Any()&&Field<object?>(page,"pendingClear")==null&&Field<object?>(page,"inlineEditor")==null&&
                Field<object?>(page,"groupInputOwner")==null&&Field<int>(page,"openGroupMenus")==0&&tabs.Count==groupCount&&Clips.Count==count,
                tag+" unload releases payload rows, pending clear/editor/owner while keeping history and filters");
            Check(menu==null||menu.PlacementTarget==null,tag+" retired row menu cannot retain placement root");
            var evicted=Clips.Last(c=>!c.Favorite&&c.Group==0);
            if(evicted.Image!=null)evictedImages.Add(new WeakReference(evicted.Image));
            Check(ClipBoardPage.Remember(Clips,new ClipBoardPage.Snippet($"{name}-capture-{index}",0,false,Bitmap(index+1000)))&&Clips.Count==50&&!Clips.Contains(evicted),
                tag+" normal bounded capture evicts exactly oldest unprotected history");
            page.Render();Check(rows.Children.Count==0&&!Images(rows).Any(),tag+" late detached Render cannot recreate evicted payload rows");
            long payload=Clips.Sum(c=>(long)c.Bytes);MaxPayload=Math.Max(MaxPayload,payload);
            Check(payload<=64L*1024*1024&&Clips.Contains(favorite)&&favorite.Favorite&&favorite.Group==5&&Clips.Contains(grouped)&&grouped.Group==5&&catalog.Label(5)=="Project",
                tag+" history count/64MiB bound and protected favorite/group unchanged");
        }
        static Button FindButton(DependencyObject node,string tag)
        {
            var button=Walk(node).OfType<Button>().Single(b=>Equals(b.Tag,tag));return button;
        }
        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        {yield return node;foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())foreach(var item in Walk(child))yield return item;}
    }
    sealed class PinTracker
    {
        internal int Created,Disposed,Subscribers,Deliveries,OcrCreated,OcrRecognized;
        internal event Action? Feed;
        internal void Attach(Action action){Subscribers++;Feed+=action;}
        internal void Detach(Action action){Subscribers--;Feed-=action;}
        internal void Send()=>Feed?.Invoke();
    }
    sealed class Probe:Border,IDisposable
    {
        readonly PinTracker tracker;readonly Image payload;bool closed;
        internal Probe(PinTracker tracker)
        {this.tracker=tracker;tracker.Created++;Child=payload=new Image{Source=Bitmap(tracker.Created),Width=40,Height=40};tracker.Attach(Changed);}
        void Changed()=>tracker.Deliveries++;
        public void Dispose(){Check(!closed,"disposable pin released only once");closed=true;tracker.Detach(Changed);tracker.Disposed++;payload.Source=null;Child=null;}
    }
    static void Sample(int cycle,long allocBase,IReadOnlyCollection<WeakReference> retired,IReadOnlyCollection<WeakReference> evicted)
    {
        using var self=System.Diagnostics.Process.GetCurrentProcess();self.Refresh();
        Console.WriteLine($"INFO soak cycle={cycle} privateBytes={self.PrivateMemorySize64} workingSetBytes={self.WorkingSet64} managedAllocatedSinceWarmup={GC.GetTotalAllocatedBytes(false)-allocBase} managedHeapEstimate={GC.GetTotalMemory(false)} naturalGC={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} retiredWeakAlive={retired.Count(x=>x.IsAlive)}/{retired.Count} evictedBitmapWeakAlive={evicted.Count(x=>x.IsAlive)}/{evicted.Count}");
    }
    internal static void Run(int cycles=100)
    {
        if(cycles is not (100 or 200))throw new ArgumentOutOfRangeException(nameof(cycles));
        checks=0;var folder=Directory.CreateTempSubdirectory("WinNotch-lifecycle-soak-");bool prior=Ui.English;
        var priorContext=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            string shelfPath=Directory.CreateDirectory(Path.Combine(folder.FullName,"shelf")).FullName;
            File.WriteAllText(Path.Combine(shelfPath,"fixture-a.txt"),"test A");File.WriteAllText(Path.Combine(shelfPath,"fixture-b.txt"),"test B");
            string groupFile=Path.Combine(folder.FullName,"groups.json");File.WriteAllText(groupFile,"[\"Project\"]");byte[] groupBefore=File.ReadAllBytes(groupFile);
            var catalog=ClipboardGroupCatalog.Load(groupFile);var evicted=new List<WeakReference>();var retired=new List<WeakReference>();
            var shell=new Capsule(shelfPath,dismissOnOutsideClick:false);var tracker=new PinTracker();
            var legacyCatalog=ClipboardGroupCatalog.Memory(["Project"]);var legacyHistory=new ClipHistory([],legacyCatalog,evicted,"legacy");
            var legacy=new ClipBoardPage(legacyHistory.Clips,false,legacyCatalog,parallel:false);
            var legacyRoot=new Border{Child=legacy,Background=Brushes.Black,UseLayoutRounding=true};legacyRoot.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});Ui.Apply(legacyRoot.Resources,true);Oled.Apply(legacyRoot.Resources,6);
            // Initial construction creates rows eagerly; model a hidden cached
            // page before the first open. No real Loaded window is needed.
            Lifecycle(legacy,FrameworkElement.UnloadedEvent);
            try
            {
                var pref=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:true,Accent:6,StartupSection:Capsule.CompactTab.Files);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.LoadClipGroups(catalog);shell.Configure(pref);
                var history=new ClipHistory(Field<List<ClipBoardPage.Snippet>>(shell,"clips"),catalog,evicted,"parallel");
                shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,remember:false);
                var tools=shell.Tools;bool allowPin=true;TaskCompletionSource<string>? recognition=null;
                shell.PersistUtilityPin=_=>Task.FromResult(allowPin);
                tools.PinnedViewFactory=pin=>
                {
                    if(pin!=PinnedUtility.Ocr)return new Probe(tracker);
                    tracker.OcrCreated++;recognition=new(TaskCreationOptions.RunContinuationsAsynchronously);var signal=recognition;
                    return new ParallelImageReader(new ParallelOcrOperations(
                        ()=>Task.FromException<BitmapSource?>(new InvalidOperationException("fixture forbids native choose")),
                        ()=>Task.FromException<BitmapSource?>(new InvalidOperationException("fixture forbids clipboard")),
                        _=>Task.FromException<BitmapSource>(new InvalidOperationException("fixture forbids real file read")),
                        _=>{tracker.OcrRecognized++;return signal.Task;},_=>Task.CompletedTask));
                };
                TransferPage? cached=null;FileShelf? sharedShelf=null;int rebuilds=0,legacyCycles=0,measuredLegacy=0;long allocBase=0;
                for(int index=-Warmup;index<cycles;index++)
                {
                    int n=index+Warmup;string tag=$"route cycle {index}";
                    if(!shell.Expanded)shell.OpenCollapsedSection(Capsule.CompactTab.Clipboard);
                    else shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,remember:false);
                    var transfer=shell.CurrentWidget as TransferPage??throw new InvalidOperationException(tag+" Files route missing transfer");
                    if(!ReferenceEquals(cached,transfer))
                    {
                        if(cached!=null){retired.Add(new WeakReference(cached));Check(sharedShelf!=null&&ReferenceEquals(sharedShelf,transfer.Files),tag+" rebuild reparents same shelf owner");rebuilds++;}
                        cached=transfer;sharedShelf=transfer.Files;Lifecycle(transfer.Clipboard,FrameworkElement.UnloadedEvent);
                        Await((Task)typeof(FileShelf).GetMethod("Refresh",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(transfer.Files,null)!);
                    }
                    history.Cycle(transfer.Clipboard,index);
                    var list=Field<ListBox>(transfer.Files,"list");Check(list.Items.Count==2,tag+" shelf contains only fixture files");list.SelectedIndex=0;
                    shell.ShowCompactTab(Capsule.CompactTab.Tools,false,remember:false);
                    Check(list.SelectedItems.Count==0&&!transfer.Files.DialogOpen,tag+" actual Files→Tools clears shelf selection only");
                    if(n%9==4)
                    {
                        var before=tools.ActivePinnedView;var priorPin=tools.CurrentPin;var other=priorPin==PinnedUtility.Qr?PinnedUtility.Color:PinnedUtility.Qr;
                        allowPin=false;var denied=tools.RequestPinAsync(other);Await(denied);allowPin=true;
                        Check(!denied.Result&&tools.CurrentPin==priorPin&&ReferenceEquals(before,tools.ActivePinnedView),tag+" rejected pin leaves previous exact owner");
                    }
                    var pin=n%10==0?PinnedUtility.Ocr:n%2==0?PinnedUtility.Qr:PinnedUtility.Color;
                    var request=tools.RequestPinAsync(pin);Await(request);Check(request.Result,tag+" explicit fake persistence pin succeeds");
                    tools.EnsurePinnedView();var mounted=tools.ActivePinnedView??throw new InvalidOperationException(tag+" missing mounted pin");var host=Field<StackPanel>(tools,"otherPinned");
                    Check(host.Children.Count==1&&ReferenceEquals(host.Children[0],mounted)&&tools.CurrentPin==pin&&tracker.Created-tracker.Disposed<=1&&tracker.Subscribers==tracker.Created-tracker.Disposed,
                        tag+" exact one mounted owner; no duplicate disposable subscription");
                    int created=tracker.Created;tools.EnsurePinnedView();shell.UpdateShape();Check(ReferenceEquals(mounted,tools.ActivePinnedView)&&tracker.Created==created,tag+" same visible re-fit keeps one owner");
                    Task? read=null;TaskCompletionSource<string>? ownSignal=null;
                    if(mounted is ParallelImageReader ocr)
                    {
                        ownSignal=recognition!;read=ocr.ReadAsync(()=>Task.FromResult<BitmapSource?>(Bitmap(n+5000)));
                        Check(ocr.IsBusy&&ocr.Preview.Source!=null,tag+" actual synthetic OCR pending with bitmap");
                        shell.CloseFromOutside();Check(shell.Expanded&&ReferenceEquals(mounted,tools.ActivePinnedView),tag+" busy OCR protects implicit close");
                        Lifecycle(ocr,FrameworkElement.UnloadedEvent);
                    }
                    retired.Add(new WeakReference(mounted));
                    if(n%3==0){shell.Toggle();shell.UpdateShape();Check(!shell.Expanded,tag+" actual collapse");}
                    else shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,remember:false);
                    Check(tools.ActivePinnedView==null&&host.Children.Count==0&&mounted.Parent==null&&tracker.Created==tracker.Disposed&&tracker.Subscribers==0,
                        tag+" route departure releases all pinned host and fake subscription roots");
                    if(read!=null)
                    {
                        ownSignal!.SetResult("fixture late result");Await(read);var old=mounted as ParallelImageReader??throw new InvalidOperationException(tag+" OCR owner changed");
                        Check(old.Preview.Source==null&&old.Result.Text==""&&tools.ActivePinnedView==null,tag+" unloaded OCR rejects late synthetic completion with no resurrection");
                    }
                    int deliveries=tracker.Deliveries;tracker.Send();Check(tracker.Deliveries==deliveries,tag+" retired probe cannot receive fake event");
                    if(n%2==0){legacyHistory.Cycle(legacy,index);legacyCycles++;if(index>=0)measuredLegacy++;}
                    if(index>=0&&index%20==19&&index<cycles-1)
                    {
                        if(shell.Expanded)shell.Toggle();
                        pref=pref with{Palette=pref.Palette==VisualPalette.Classic?VisualPalette.Impulse:VisualPalette.Classic,PinnedUtility=tools.CurrentPin};
                        shell.Configure(pref);Check(!shell.Expanded&&tools.ActivePinnedView==null&&Field<StackPanel>(tools,"otherPinned").Children.Count==0,tag+" collapsed palette rebuild must not mount a pin");
                    }
                    Idle();Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,tag+" no actual HWND, telemetry or mouse observer");
                    if(index==-1){allocBase=GC.GetTotalAllocatedBytes(false);Sample(0,allocBase,retired,evicted);}
                    if(index>=0&&index%20==19)Sample(index+1,allocBase,retired,evicted);
                }
                Check(rebuilds==cycles/20-1&&measuredLegacy==cycles/2&&legacyCycles==(cycles+Warmup)/2,"exact bounded mixed schedule including 10 warmup, alternate legacy and periodic rebuilds");
                Console.WriteLine("OK soak exact bounded mixed schedule including 10 warmup, alternate legacy and periodic rebuilds");
                Check(File.ReadAllBytes(groupFile).SequenceEqual(groupBefore)&&Directory.GetFiles(shelfPath).Length==2,"temp group metadata and shelf source files preserved");
                Console.WriteLine("OK soak temp group metadata and shelf source files preserved");
                Check(history.Clips.Count==50&&legacyHistory.Clips.Count==50&&tracker.Created==tracker.Disposed&&tracker.Subscribers==0,"final bounded history and zero retained pinned owners");
                Console.WriteLine("OK soak final bounded history and zero retained pinned owners");
                Console.WriteLine($"OK soak measured={cycles} warmup={Warmup} legacyMeasured={measuredLegacy} rebuilds={rebuilds} probeCreated={tracker.Created} probeDisposed={tracker.Disposed} subscriptions={tracker.Subscribers} ocrCreated={tracker.OcrCreated} ocrFakeRuns={tracker.OcrRecognized} maxParallelRawBytes={history.MaxPayload} maxLegacyRawBytes={legacyHistory.MaxPayload} assertions={checks}");
            }
            finally {shell.Close();legacyRoot.Child=null;}
        }
        finally {Ui.Apply(new ResourceDictionary(),prior);SynchronizationContext.SetSynchronizationContext(priorContext);folder.Delete(true);}
    }
}
