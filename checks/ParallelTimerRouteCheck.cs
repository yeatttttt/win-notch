using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Animation;
using WinNotch.Settings;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;

// Native Timer route regression. No real HWND/keyboard, and any started
// 30-second timer is reset synchronously before a dispatcher tick.
internal static class ParallelTimerRouteCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static T Field<T>(object instance,string name)=>(T)instance.GetType().GetField(name,Hidden)!.GetValue(instance)!;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Timer route: "+label);checks++;Console.WriteLine("OK timer route "+label);}
    static void Idle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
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
    static void Capture(Capsule shell,string phase,bool portrait,double dpi)
    {
        typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(
            null,[shell,"timer-route-"+phase,portrait,dpi,null]);
        Idle();
    }
    static void SettleExistingShape(Capsule shell)
    {
        // Let normal SectionHeightChanged/dispatcher shape requests run,
        // but do not forcibly invoke UpdateShape (that hides the regression).
        var root=(FrameworkElement)shell.Content;
        for(int i=0;i<3;i++)
        {
            Idle();
            foreach(string field in new[]{"width","height","radius","reveal","compact","attachment"})Field<Spring>(shell,field).Advance(2);
            foreach(string method in new[]{"UpdateReveal","DrawMask","AlignDock"})typeof(Capsule).GetMethod(method,Hidden)!.Invoke(shell,null);
            double depth=Field<Spring>(shell,"height").Target;
            var size=new Size(shell.Width,Math.Max(shell.Height,depth+4));
            root.Measure(size);root.Arrange(new Rect(new Point(),size));root.UpdateLayout();
            shell.Body.Measure(new Size(952,Math.Max(376,depth+4)));shell.Body.Arrange(new Rect(0,0,952,Math.Max(376,depth+4)));shell.Body.UpdateLayout();
        }
    }
    internal static void Run()
    {
        checks=0;bool oldLanguage=Ui.English;var application=System.Windows.Application.Current;
        var oldShutdown=application?.ShutdownMode;if(application!=null)application.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var folder=Directory.CreateTempSubdirectory("WinNotch-timer-route-fixture-");
        try
        {
            foreach(bool en in new[]{true,false})
            foreach(bool portrait in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                string key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    shell.CapsuleMode=CapsuleStyle.Notch;
                    shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,StartupSection:Capsule.CompactTab.Tools));
                    shell.Toggle();var tools=shell.Tools;Capture(shell,key+"-timer",portrait,dpi);
                    var input=Field<TextBox>(tools,"durationInput");var pane=Field<StackPanel>(tools,"parallelTimer");
                    var stopwatch=Field<Button>(tools,"parallelStopwatchMode");var timer=Field<Button>(tools,"parallelTimerMode");
                    var scroll=Field<ScrollViewer>(tools,"parallelScroll");
                    input.Text="00:30";Check(tools.CommitDurationInput()&&!tools.Active,"actual route accepts 30 seconds without launch "+key);
                    Click(stopwatch);SettleExistingShape(shell);
                    shell.Toggle();shell.OpenCollapsedSection(Capsule.CompactTab.Tools);
                    Capture(shell,key+"-stopwatch-reopened",portrait,dpi);
                    Click(timer);SettleExistingShape(shell);
                    Check(scroll.ScrollableHeight<=.5,$"stopwatch-collapse-reopen-Timer fits without forced refit {key}; extent={scroll.ExtentHeight}, viewport={scroll.ViewportHeight}");
                    Check(input.Text=="00:30"&&input.IsEnabled&&!input.IsReadOnly,"single native editable 30s duration returns after mode change "+key);
                    Check(Find<TextBox>(pane).Count(Shown)==1&&!Find<TextBlock>(pane).Any(t=>Shown(t)&&t.Text=="00:30"),
                        "one visible time field, no duplicated clock and mm:ss label "+key);
                    Capture(shell,key+"-returned",portrait,dpi);
                    Click(Field<Button>(tools,"parallelToggle"));Check(tools.Active&&tools.Running,"actual 30-second timer starts "+key);
                    Click(Field<Button>(tools,"parallelReset"));Check(!tools.Active&&!tools.Running,"timer reset synchronously before native cue "+key);
                    Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual desktop HWND or input hook "+key);
                }
                finally{shell.Close();}
            }
        }
        finally
        {
            Ui.Apply(new ResourceDictionary(),oldLanguage);foreach(var file in folder.GetFiles())file.Delete();folder.Delete();
            if(application!=null&&oldShutdown.HasValue)application.ShutdownMode=oldShutdown.Value;
        }
        Console.WriteLine($"OK {checks} actual timer route checks (synthetic only)");
    }
}
