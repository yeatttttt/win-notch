using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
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

    internal static void Run()
    {
        checks=0;
        var saved=System.Threading.SynchronizationContext.Current;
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
                bool saveResult=true;
                var page=new ToolsPanel(routes.Add);
                using(page)
                {
                    root.Child=page;page.ConfigureSectionFirst(true);
                    string prefix=(english?"en":"ru")+"-"+(narrow?"portrait":"wide");
                    double width=narrow?302:572;
                    string suffix="-"+((int)Math.Round(dpi*100)).ToString();
                    void Layout(string? state=null)
                    {
                        double height=page.HeightAt(width);
                        if(height<=0||!double.IsFinite(height))throw new InvalidOperationException("Tools invalid desired height");
                        root.InvalidateMeasure();root.Measure(new Size(width+20,height+20));root.Arrange(new Rect(0,0,width+20,height+20));root.UpdateLayout();
                        if(state!=null){ var viewer=Find<ScrollViewer>(root).First(Shown); Check(viewer.ScrollableHeight<=.5,prefix+" "+state+" content fits with no redundant scroll "+viewer.ExtentHeight+"/"+viewer.ViewportHeight); Snapshot(root,prefix+"-"+state+suffix,dpi); }
                    }
                    Layout();
                    Button Named(string en,string ru)=>Find<Button>(root).First(b=>Shown(b)&&AutomationProperties.GetName(b)==(english?en:ru));
                    Button[] Shorts()=>Find<Button>(root).Where(b=>Shown(b)&&b.Tag is PinnedUtility).ToArray();
                    Button Primary()=>Find<Button>(root).First(b=>Shown(b)&&(b.Content?.ToString()==(english?"Start":"Старт")||b.Content?.ToString()==(english?"Pause":"Пауза")||b.Content?.ToString()==(english?"Resume":"Продолжить")));
                    Check(page.CurrentPin==PinnedUtility.Timer&&page.ParallelToolsSplit==!narrow,prefix+" default Timer and responsive columns");
                    Check(Shorts().Length==8&&Shorts().All(b=>b.Focusable&&b.IsEnabled&&Within(b,root)&&b.ActualHeight>=45),prefix+" eight real shortcut targets accessible");
                    root.InvalidateMeasure();root.Measure(new Size(width+20,110));root.Arrange(new Rect(0,0,width+20,110));root.UpdateLayout();Check(Find<ScrollViewer>(root).First(Shown).ScrollableHeight>1,prefix+" truly short work area still scrolls instead of clipping actions");Layout();
                    Check(!Find<Button>(root).Any(b=>Shown(b)&&AutomationProperties.GetName(b)==(english?"Change pinned utility":"Выбрать закреплённую утилиту"))&&page.CreatePinMenu().Items.OfType<MenuItem>().All(item=>!item.IsEnabled),prefix+" no unauthorised pin action");
                    foreach(var b in Shorts())Click(b);
                    Check(routes.SequenceEqual(new[]{PinnedUtility.Notes,PinnedUtility.Dictation,PinnedUtility.Recording,PinnedUtility.Qr,PinnedUtility.Ocr,PinnedUtility.Color,PinnedUtility.CleanLink,PinnedUtility.Screenshot}),prefix+" all shortcut clicks route through fixture only");
                    routes.Clear();
                    Func<PinnedUtility,Task<bool>> save=pin=>{writes.Add(pin);return Task.FromResult(saveResult);};
                    page.PinRequested+=save;Layout("timer-ready");
                    Check(Named("Change pinned utility","Выбрать закреплённую утилиту").IsEnabled,prefix+" pin change reachable with real persistence hook");
                    var menuItems=page.CreatePinMenu().Items.OfType<MenuItem>().ToArray(); Check(menuItems.Length==9&&menuItems.Count(i=>i.IsChecked)==1&&menuItems.Single(i=>i.IsChecked).Tag is PinnedUtility.Timer&&menuItems.All(i=>i.Focusable&&i.IsEnabled&&AutomationProperties.GetName(i).Length>0),prefix+" pin menu is keyboard-addressable, one real selected option");
                    var before=page.HeightAt(width);
                    Click(Primary());Layout("timer-running");
                    Check(page.Active&&page.Running&&Within(Primary(),root),prefix+" genuine timer start, action within panel");
                    Check(Math.Abs(page.HeightAt(width)-before)<1.1,prefix+" timer layout stable on start");
                    Click(Primary());Layout("timer-paused");
                    Check(page.Active&&!page.Running&&Within(Primary(),root),prefix+" pause leaves Resume accessible");
                    var mode=Named("Stopwatch","Секундомер");Check(!mode.IsEnabled,prefix+" active mode cannot change");
                    var oldWrites=writes.Count;var pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    page.PinRequested-=save;Func<PinnedUtility,Task<bool>> delayed=pin=>{writes.Add(pin);return pending.Task;};page.PinRequested+=delayed;
                    var saveTask=page.RequestPinAsync(PinnedUtility.Dictation);
                    Layout();
                    Check(!saveTask.IsCompleted&&page.CurrentPin==PinnedUtility.Timer&&!Named("Change pinned utility","Выбрать закреплённую утилиту").IsEnabled,prefix+" pending persistence does not optimistically change UI");
                    var duplicate=page.RequestPinAsync(PinnedUtility.Notes);Wait(duplicate);
                    Check(!duplicate.Result&&writes.Count==oldWrites+1,prefix+" no competing pin write");
                    pending.SetResult(true);Wait(saveTask);
                    Check(saveTask.Result&&page.CurrentPin==PinnedUtility.Dictation&&page.Active&&!page.Running&&routes.Count==0,prefix+" persisted pin preserves paused timer and launches nothing");
                    Layout("dictation-pinned-timer-paused");
                    var open=Named("Open · Dictation","Открыть · Диктовка");Click(open);
                    Check(routes.SequenceEqual(new[]{PinnedUtility.Dictation}),prefix+" pinned primary is explicit actual route action");
                    routes.Clear();
                    Check(Shown(Named("Resume","Продолжить"))&&Within(Named("Reset","Сброс"),root),prefix+" active timer controls remain accessible with alternative pin");
                    Click(Named("Reset","Сброс"));Layout("dictation-pinned");
                    Check(!page.Active&&!page.Running,prefix+" mini Reset actually ends timer");
                    page.PinRequested-=delayed;page.PinRequested+=save;saveResult=false;
                    var fail=page.RequestPinAsync(PinnedUtility.Notes);Wait(fail);Layout("pin-failure");
                    Check(!fail.Result&&page.CurrentPin==PinnedUtility.Dictation&&routes.Count==0&&Find<TextBlock>(root).Any(t=>Shown(t)&&t.ActualHeight>0&&Within(t,root)&&t.Text.Contains(english?"Could not save":"Не удалось сохранить")),prefix+" rejected pin keeps prior choice and explicit error");
                    saveResult=true;
                    foreach(var route in new[]{PinnedUtility.Notes,PinnedUtility.Recording,PinnedUtility.Qr,PinnedUtility.Ocr,PinnedUtility.Color,PinnedUtility.CleanLink,PinnedUtility.Screenshot})
                    {
                        var pin=page.RequestPinAsync(route);Wait(pin);Layout();
                        Check(pin.Result&&page.CurrentPin==route&&routes.Count==0,prefix+" persisted "+route+" launches nothing");
                        // The pinned primary is the only shown non-shortcut action
                        // besides the change button when the timer is inactive.
                        var primary=Find<Button>(root).First(b=>Shown(b)&&b.Tag is not PinnedUtility&&b.Background==Parallel.Ink);
                        Check(primary.Focusable&&Within(primary,root),prefix+" pinned "+route+" action accessible");
                        if(route==PinnedUtility.Recording){page.ScreenRecord.Tag="\uE71A";page.ScreenRecord.Content=english?"Stop":"Стоп";Layout();Check(primary.Content?.ToString()==(english?"Stop":"Стоп")&&Find<TextBlock>(Shorts().Single(b=>b.Tag is PinnedUtility.Recording)).Any(t=>t.Text==(english?"Stop":"Стоп")),prefix+" real recording-state marker updates both actions");}
                        Click(primary);Check(routes.SequenceEqual(new[]{route}),prefix+" pinned "+route+" actual route mapping");
                        if(route==PinnedUtility.Recording){page.ScreenRecord.Tag="\uE714";page.ScreenRecord.SetResourceReference(ContentControl.ContentProperty,"Ui.VideoCapture");}
                        routes.Clear();
                    }
                    var restoreItem=page.CreatePinMenu().Items.OfType<MenuItem>().Single(i=>i.Tag is PinnedUtility.Timer);restoreItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,restoreItem));Layout();Check(page.CurrentPin==PinnedUtility.Timer&&routes.Count==0,prefix+" actual menu click persists and restores Timer without launching");
                    Click(Named("5 min","5 мин"));Layout("preset-start");
                    Check(page.Running&&page.Active&&Find<TextBlock>(root).Any(t=>Shown(t)&&t.Text=="05:00"),prefix+" existing preset quick-start preserved");
                    Click(Named("Reset","Сброс"));
                    Click(Named("Stopwatch","Секундомер"));Layout("stopwatch-ready");Click(Primary());Layout("stopwatch-running");
                    Check(page.Active&&page.Running&&Find<TextBlock>(root).Any(t=>Shown(t)&&t.Text=="00:00"),prefix+" genuine stopwatch starts");
                    Click(Primary());Click(Named("Reset","Сброс"));Click(Named("Timer","Таймер"));Layout();
                    page.ConfigureSectionFirst(false);root.Measure(new Size(width+20,280));root.Arrange(new Rect(0,0,width+20,280));root.UpdateLayout();
                    Check(page.DevicesButton.Visibility==Visibility.Visible&&page.DisplayButton.Visibility==Visibility.Visible&&page.SettingsButton.Visibility==Visibility.Visible&&!Shorts().Any(),prefix+" legacy presentation and shortcuts preserved");
                    page.PinRequested-=save;
                }
            }
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(saved);}
        Console.WriteLine("Parallel Tools passed: "+checks);
    }
}
