using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using MenuItem=System.Windows.Controls.MenuItem;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelToolsCheck
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel Tools: "+label);
        checks++;Console.WriteLine("OK Parallel Tools "+label);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T hit)yield return hit;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static bool Shown(DependencyObject node)
    {
        for(DependencyObject? n=node;n!=null;n=VisualTreeHelper.GetParent(n))
            if(n is UIElement element&&element.Visibility!=Visibility.Visible)return false;
        return true;
    }
    static void Click(Button b)
    {
        if(!b.IsEnabled||!Shown(b))throw new InvalidOperationException("Fixture tried disabled/hidden action: "+AutomationProperties.GetName(b));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    static void Snapshot(FrameworkElement root,string label,double dpi)
    {
        Directory.CreateDirectory("artifacts");
        var frame=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        frame.Render(root);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frame));
        using var output=File.Create(Path.Combine("artifacts","parallel-tools-"+label+".png"));encoder.Save(output);
    }
    static void Wait(Task task)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&watch.Elapsed<TimeSpan.FromSeconds(8))
        {
            var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(1);
        }
        if(!task.IsCompleted)throw new TimeoutException("Parallel Tools fixture timed out.");
        task.GetAwaiter().GetResult();
    }
    static bool Within(FrameworkElement item,FrameworkElement root)
    {
        var rect=item.TransformToAncestor(root).TransformBounds(new Rect(new Point(),item.RenderSize));
        return rect.Left>=-1&&rect.Top>=-1&&rect.Right<=root.ActualWidth+1&&rect.Bottom<=root.ActualHeight+1;
    }


    sealed class SamplePicker:IColorPickerSession
    {
        public event Action<BitmapSource,string>? Preview {add{} remove{}}
        public event Action<string>? Picked {add{} remove{}}
        public event Action? Cancelled {add{} remove{}}
        public Func<Point,bool>? Inside{set{}}
        internal int Starts;
        public bool Start(){Starts++;return false;}
        public void Stop(){}
        public void Dispose(){}
    }
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    internal static void Run()
    {
        checks=0;
        var saved=System.Threading.SynchronizationContext.Current;
        var folder=Directory.CreateTempSubdirectory("WinNotch-tools-pin-fixture-");
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            foreach(bool english in new[]{false,true})
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
                List<PinnedUtility> routes=[];List<PinnedUtility> writes=[];
                var mounts=new Dictionary<PinnedUtility,int>();
                int nativeCalls=0, soundCalls=0;
                bool saveResult=true;
                var picker=new SamplePicker();
                var session=new WinNotch.Voice.DictationSession();
                var notePath=Path.Combine(folder.FullName,Guid.NewGuid()+".json");
                NoteBook.Write(notePath,["Fixture note\nSecond line"]);
                FrameworkElement? Fixture(PinnedUtility pin)
                {
                    mounts[pin]=mounts.GetValueOrDefault(pin)+1;
                    switch(pin)
                    {
                        case PinnedUtility.Notes:
                            var book=new NoteBook(notePath,true);return book;
                        case PinnedUtility.Dictation:
                            var voice=new WinNotch.Voice.VoiceNote(session,true);
                            typeof(WinNotch.Voice.VoiceNote).GetField("ready",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(voice,true);
                            voice.VaultCaption.Text=WinNotch.Voice.VoiceNote.Describe(default);
                            voice.Status.Text=english?"First use may download the local model. Recognition then runs offline.":"При первом запуске может потребоваться загрузка локальной модели.";
                            voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Ready);voice.RefreshSession();return voice;
                        case PinnedUtility.Recording:
                            return new RecordingSetup(new WinNotch.Settings.Preferences(),true,new RecordingSourceOperations(
                                _=>Task.FromResult<IReadOnlyList<CaptureSource>>([]),_=>throw new InvalidOperationException("Never open a fixture source"),false));
                        case PinnedUtility.Qr:
                            return new ParallelQrPage(new ParallelQrOperations(
                                _=>{nativeCalls++;return Task.CompletedTask;},_=>{nativeCalls++;return Task.FromResult(false);},
                                ()=>{nativeCalls++;return Task.FromResult<BitmapSource?>(null);},()=>{nativeCalls++;return Task.FromResult<BitmapSource?>(null);},
                                _=>{nativeCalls++;return Task.CompletedTask;}));
                        case PinnedUtility.Ocr:
                            return new ParallelImageReader(new ParallelOcrOperations(
                                ()=>{nativeCalls++;return Task.FromResult<BitmapSource?>(null);},()=>{nativeCalls++;return Task.FromResult<BitmapSource?>(null);},
                                _=>{nativeCalls++;throw new InvalidOperationException("Never load fixture image");},_=>{nativeCalls++;return Task.FromResult("");},_=>{nativeCalls++;return Task.CompletedTask;}));
                        case PinnedUtility.Color:return new PickerPreview(true,picker,_=>{nativeCalls++;return Task.CompletedTask;},autoBegin:false);
                        case PinnedUtility.CleanLink:return new ParallelCleanLinkPage(new ParallelLinkOperations(()=>{nativeCalls++;return Task.FromResult<string?>(null);},_=>{nativeCalls++;return Task.CompletedTask;}));
                        default:throw new InvalidOperationException("Nonpinnable factory invoked");
                    }
                }
                string prefix=(english?"en":"ru")+"-"+(narrow?"portrait":"wide");
                double width=narrow?302:740;
                using(var page=new ToolsPanel(routes.Add,()=>soundCalls++))
                {
                    page.PinnedViewFactory=Fixture;
                    root.Child=page;page.ConfigureSectionFirst(true);
                    string suffix="-"+((int)Math.Round(dpi*100)).ToString();
                    void Layout(string? state=null)
                    {
                        double height=page.HeightAt(width);
                        if(height<=0||!double.IsFinite(height))throw new InvalidOperationException("Tools invalid desired height");
                        VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                        root.InvalidateMeasure();root.Measure(new Size(width+20,height+20));root.Arrange(new Rect(0,0,width+20,height+20));root.UpdateLayout();
                        if(state!=null)Snapshot(root,prefix+"-"+state+suffix,dpi);
                    }
                    Button[] Shorts()=>Find<Button>(root).Where(b=>Shown(b)&&b.Tag is PinnedUtility).ToArray();
                    Button Named(string en,string ru)=>Find<Button>(root).First(b=>Shown(b)&&AutomationProperties.GetName(b)==(english?en:ru));
                    Button Primary()=>Find<Button>(root).First(b=>Shown(b)&&(b.Content?.ToString()==(english?"Start":"Старт")||b.Content?.ToString()==(english?"Pause":"Пауза")||b.Content?.ToString()==(english?"Resume":"Продолжить")));
                    PinnedUtility[] GridOrder()=>Shorts().Select(b=>(PinnedUtility)b.Tag).ToArray();
                    Check(page.CurrentPin==PinnedUtility.Timer&&page.ActivePinnedView==null,prefix+" initial native Timer");Layout("timer");
                    Check(page.ParallelToolsSplit==!narrow&&Shorts().Length==8&&Shorts().All(b=>b.Focusable&&b.IsEnabled&&Within(b,root)&&b.ActualHeight>=45),prefix+" eight accessible real shortcuts and responsive layout");
                    var tiles=Shorts().Cast<ToolsPanel.ToolShortcutButton>().ToArray();
                    Check(tiles.Select(b=>((SolidColorBrush)b.SemanticBrush).Color).Distinct().Count()==8&&tiles.All(b=>
                        !ToolTipService.GetIsEnabled(b)&&AutomationProperties.GetName(b).Length>0&&b.FocusVisualStyle!=null),prefix+" each tile has distinct hover tone, keyboard focus and accessible name without pointer tooltip");
                    Layout();Layout();
                    foreach(var tile in tiles)
                    {
                        var stack=(StackPanel)tile.Content;var glyphLayer=(Grid)stack.Children[0];var icon=(System.Windows.Shapes.Path)glyphLayer.Children[0];var hoverIcon=(System.Windows.Shapes.Path)glyphLayer.Children[1];var label=(TextBlock)stack.Children[1];
                        var idle=label.Foreground;var idleStroke=icon.Stroke;var scale=(ScaleTransform)stack.RenderTransform;
                        root.UpdateLayout();var tileBounds=tiles.Select(b=>b.TransformToAncestor(root).TransformBounds(new Rect(new Point(),b.RenderSize))).ToArray();
                        tile.PresentFeedback(true,false,false);root.UpdateLayout();
                        Check(icon.Opacity==0&&hoverIcon.Opacity==1&&ReferenceEquals(hoverIcon.Stroke,tile.SemanticBrush)&&ReferenceEquals(label.Foreground,tile.SemanticBrush)&&scale.ScaleX==1.035&&scale.ScaleY==1.035&&!scale.HasAnimatedProperties&&
                            tiles.Select((b,i)=>(b.TransformToAncestor(root).TransformBounds(new Rect(new Point(),b.RenderSize)),tileBounds[i])).All(pair=>
                                Math.Abs(pair.Item1.X-pair.Item2.X)<.05&&Math.Abs(pair.Item1.Y-pair.Item2.Y)<.05&&Math.Abs(pair.Item1.Width-pair.Item2.Width)<.05&&Math.Abs(pair.Item1.Height-pair.Item2.Height)<.05),prefix+" static hover tint/scale stays inside unchanged measured hitboxes "+tile.Tag);
                        if((PinnedUtility)tile.Tag==PinnedUtility.Dictation)Snapshot(root,prefix+"-tile-hover"+suffix,dpi);
                        tile.PresentFeedback(true,true,false);
                        Check(scale.ScaleX==.98&&scale.ScaleY==.98&&scale.HasAnimatedProperties==false&&routes.Count==0,prefix+" press feedback doesn't call action "+tile.Tag);
                        if((PinnedUtility)tile.Tag==PinnedUtility.Dictation)Snapshot(root,prefix+"-tile-pressed"+suffix,dpi);
                        tile.PresentFeedback(true,false,true);
                        Check(scale.HasAnimatedProperties,prefix+" release hover uses short content-only transition "+tile.Tag);
                        tile.PresentFeedback(false,false,false);
                        Check(scale.ScaleX==1&&scale.ScaleY==1&&!scale.HasAnimatedProperties&&ReferenceEquals(label.Foreground,idle)&&ReferenceEquals(icon.Stroke,idleStroke)&&icon.Opacity==1&&hoverIcon.Opacity==0,prefix+" leave restores semantic idle without stale clocks "+tile.Tag);
                    }
                    Layout("tile-released");
                    Check(page.CreatePinMenu().Items.OfType<MenuItem>().All(i=>!i.IsEnabled),prefix+" no unauthorised pin write");
                    foreach(var b in Shorts())Click(b);
                    Check(routes.SequenceEqual(GridOrder())&&routes.Contains(PinnedUtility.Screenshot),prefix+" Screenshot remains direct route and all eight shortcuts dispatch only to synthetic callback");
                    routes.Clear();
                    Func<PinnedUtility,Task<bool>> save=pin=>{writes.Add(pin);return Task.FromResult(saveResult);};
                    page.PinRequested+=save;
                    Layout();
                    var pinMenu=page.CreatePinMenu();
                    var menuItems=pinMenu.Items.OfType<MenuItem>().ToArray();
                    Oled.Apply(root.Resources,1);
                    var accentMenu=page.CreatePinMenu();
                    var selectedMenuItem=accentMenu.Items.OfType<MenuItem>().Single(i=>i.IsChecked);
                    selectedMenuItem.ApplyTemplate();
                    var check=(TextBlock)selectedMenuItem.Template.FindName("Check",selectedMenuItem);
                    var focus=root.FindResource("SectionNavFocus");
                    Check(ReferenceEquals(Primary().FocusVisualStyle,focus)&&ReferenceEquals(selectedMenuItem.FocusVisualStyle,focus)&&
                        Primary().Template.Triggers.OfType<Trigger>().All(t=>t.Property!=UIElement.IsKeyboardFocusedProperty)&&selectedMenuItem.Template.Triggers.OfType<Trigger>().All(t=>t.Property!=UIElement.IsKeyboardFocusedProperty),prefix+" Timer and Pin actions use shared keyboard-only focus without pointer border");
                    Check(check.Visibility==Visibility.Visible&&check.Foreground is SolidColorBrush tick&&tick.Color==((SolidColorBrush)Oled.Accent(1)).Color,prefix+" Pin selection check uses chosen non-blue accent");
                    Oled.Apply(root.Resources,6);
                    Check(menuItems.Length==8&&menuItems.Count(i=>i.IsChecked)==1&&menuItems.All(i=>i.Tag is PinnedUtility p&&p!=PinnedUtility.Screenshot),prefix+" eight pinnable options, screenshot excluded");
                    var rejected=page.RequestPinAsync(PinnedUtility.Screenshot);Wait(rejected);
                    Check(!rejected.Result&&writes.Count==0&&page.CurrentPin==PinnedUtility.Timer,prefix+" Screenshot never persisted as pin");
                    Click(Primary());Click(Primary());Layout();
                    Check(page.Active&&!page.Running,prefix+" actual paused timer before change");
                    var pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    page.PinRequested-=save;Func<PinnedUtility,Task<bool>> delayed=pin=>{writes.Add(pin);return pending.Task;};page.PinRequested+=delayed;
                    var original=GridOrder();
                    var saveTask=page.RequestPinAsync(PinnedUtility.Dictation);Layout();
                    Check(!saveTask.IsCompleted&&page.CurrentPin==PinnedUtility.Timer&&page.ActivePinnedView==null&&GridOrder().SequenceEqual(original),prefix+" delayed persistence keeps original actual view");
                    var duplicate=page.RequestPinAsync(PinnedUtility.Notes);Wait(duplicate);Check(!duplicate.Result&&writes.Count==1,prefix+" no competing pin write");
                    pending.SetResult(true);Wait(saveTask);Layout("dictation");
                    original[Array.IndexOf(original,PinnedUtility.Dictation)]=PinnedUtility.Timer;
                    Check(saveTask.Result&&page.CurrentPin==PinnedUtility.Dictation&&page.ActivePinnedView is WinNotch.Voice.VoiceNote&&page.Active&&!page.Running&&routes.Count==0&&GridOrder().SequenceEqual(original),prefix+" native Dictation swaps exactly with prior Timer without restarting clock");
                    var timerTile=Shorts().OfType<ToolsPanel.ToolShortcutButton>().Single(b=>Equals(b.Tag,PinnedUtility.Timer));
                    var timerLabel=(TextBlock)((StackPanel)timerTile.Content).Children[1];
                    timerTile.PresentFeedback(true,false,false);timerLabel.Foreground=Parallel.Warning;
                    Check(ReferenceEquals(timerLabel.Foreground,timerTile.SemanticBrush),prefix+" timer refresh cannot overwrite hover tint while active");
                    timerTile.PresentFeedback(false,false,false);
                    Check(ReferenceEquals(timerLabel.Foreground,Parallel.Warning),prefix+" timer hover leave restores actual active timer color");
                    var held=(WinNotch.Voice.VoiceNote)page.ActivePinnedView!;
                    Check(Find<Button>(held).Any(b=>Shown(b)&&b==held.Record)&&held.Record.IsEnabled&&Within(held,root),prefix+" real Start control mounted, not Open shortcut");
                    page.PinRequested-=delayed;page.PinRequested+=save;saveResult=false;
                    var fail=page.RequestPinAsync(PinnedUtility.Notes);Wait(fail);Layout("pin-failure");
                    Check(!fail.Result&&page.CurrentPin==PinnedUtility.Dictation&&ReferenceEquals(page.ActivePinnedView,held)&&GridOrder().SequenceEqual(original),prefix+" failed persistence leaves same mounted view and grid");
                    saveResult=true;
                    var id=session.Begin()!.Value;session.Recording(id);
                    typeof(WinNotch.Voice.VoiceNote).GetField("recordingToken",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(held,(Guid?)id);
                    held.RefreshSession();Layout();
                    int before=writes.Count;
                    var blocked=page.RequestPinAsync(PinnedUtility.Notes);Wait(blocked);Layout("dictation-guard");
                    Check(!blocked.Result&&writes.Count==before&&held.CloseConfirmationOpen&&page.PinnedBlocksImplicitClose&&ReferenceEquals(page.ActivePinnedView,held),prefix+" active own recording blocks pin write and presents explicit confirmation");
                    page.SuspendPinnedView();Check(ReferenceEquals(page.ActivePinnedView,held),prefix+" implicit hide cannot dispose actual owned recording");
                    held.CancelCloseConfirmation();Check(!held.CloseConfirmationOpen&&session.Current.State==WinNotch.Voice.DictationSession.Phase.Recording,prefix+" Stay preserves exact recording token");
                    session.Cancel(id);held.RefreshSession();
                    foreach(var pin in new[]{PinnedUtility.Notes,PinnedUtility.Recording,PinnedUtility.Qr,PinnedUtility.Ocr,PinnedUtility.Color,PinnedUtility.CleanLink,PinnedUtility.Timer})
                    {
                        var old=page.CurrentPin;var ordered=GridOrder();
                        var result=page.RequestPinAsync(pin);Wait(result);Layout();
                        var expected=ordered.ToArray();expected[Array.IndexOf(expected,pin)]=old;
                        Check(result.Result&&page.CurrentPin==pin&&GridOrder().SequenceEqual(expected)&&!GridOrder().Contains(pin)&&GridOrder().Distinct().Count()==8,prefix+" exact swap "+old+" -> "+pin);
                        if(pin==PinnedUtility.Notes)
                        {
                            var book=(NoteBook)page.ActivePinnedView!;
                            book.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));Wait(WinNotch.Voice.LocalNoteStore.Flush());Pump();
                            Check(book.PresentationState!=NoteBook.NoteVisualState.Loading,prefix+" actual temp-only Notes loaded");
                        }
                        if(pin==PinnedUtility.Recording)
                        {
                            var recording=(RecordingSetup)page.ActivePinnedView!;
                            Wait(recording.SourcePicker!.LoadParallelAsync(true));
                            Layout();
                            Check(Find<TextBlock>(recording).Any(t=>Shown(t)&&t.Text.Contains("1080"))&&
                                  Find<TextBlock>(recording).Any(t=>Shown(t)&&t.Text=="60"),prefix+" real embedded resolution/FPS labels remain visible");
                        }
                        Layout(pin.ToString().ToLowerInvariant());
                        Check(pin==PinnedUtility.Timer?page.ActivePinnedView==null:page.ActivePinnedView!=null&&Within(page.ActivePinnedView,root)&&page.ActivePinnedView.IsEnabled,prefix+" actual mounted tool fits measured layout: "+pin);
                        Check(nativeCalls==0&&picker.Starts==0&&routes.Count==0&&soundCalls==0,prefix+" pin mount performs no real operation or shortcut");
                    }
                    Check(page.Active&&!page.Running,prefix+" same timer still paused after all swaps");
                    Click(Named("Reset","Сброс"));Layout();
                    Check(!page.Active&&!page.Running,prefix+" native Timer Reset preserved");
                    page.ConfigureSectionFirst(false);root.Measure(new Size(width+20,280));root.Arrange(new Rect(0,0,width+20,280));root.UpdateLayout();
                    Check(page.DevicesButton.Visibility==Visibility.Visible&&page.DisplayButton.Visibility==Visibility.Visible&&page.SettingsButton.Visibility==Visibility.Visible&&!Shorts().Any(),prefix+" legacy presentation preserved");
                    page.PinRequested-=save;
                }
                // Independent true Timer shortcut route: detail reuses same timer
                // control and deadline, rather than constructing a second timer.
                using(var timerPage=new ToolsPanel(()=>{}))
                {
                    timerPage.PinnedViewFactory=Fixture;timerPage.ConfigureSectionFirst(true);
                    root.Child=timerPage;
                    timerPage.ConfigurePinnedUtility(PinnedUtility.CleanLink);
                    double height=timerPage.HeightAt(width);
                    root.Measure(new Size(width+20,height+20));root.Arrange(new Rect(0,0,width+20,height+20));root.UpdateLayout();
                    FrameworkElement? detail=null;timerPage.Opened+=(_,view)=>detail=view;
                    var timerShortcut=Find<Button>(root).Single(b=>Shown(b)&&b.Tag is PinnedUtility.Timer);
                    Click(timerShortcut);
                    Check(detail is ToolsPanel.TimerDetail&&((StackPanel)detail).Children.Count==1,prefix+" real contextual TimerDetail opened from swapped shortcut");
                    ((IDisposable)detail!).Dispose();timerPage.ConfigurePinnedUtility(PinnedUtility.Timer);
                    Check(timerPage.ActivePinnedView==null,prefix+" TimerDetail returned shared clock to pinned native host");
                }
            }
        }
        finally
        {
            Wait(WinNotch.Voice.LocalNoteStore.Flush());
            foreach(var file in folder.GetFiles())file.Delete();
            folder.Delete();
            System.Threading.SynchronizationContext.SetSynchronizationContext(saved);
        }
        Console.WriteLine("Parallel Tools passed: "+checks);
    }
}
