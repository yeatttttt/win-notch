using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Animation;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Rect=System.Windows.Rect;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using DockPosition=WinNotch.Settings.DockPosition;

// Real Calendar tab and native modal. Rendering and actual routed clicks,
// never a desktop window, live keyboard, or user calendar file.
internal static class CalendarEditorLayoutCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Calendar editor layout: "+label);checks++;Console.WriteLine("OK calendar editor layout "+label);}
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static T Field<T>(AgendaPage page,string name)=>(T)typeof(AgendaPage).GetField(name,Hidden)!.GetValue(page)!;
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    static void Capture(Capsule shell,string phase,bool portrait,double dpi)
    {
        typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(
            null,[shell,"calendar-editor-layout-"+phase,portrait,dpi,null]);
        Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    }
    static Rect Bounds(FrameworkElement element,FrameworkElement host)=>
        element.TransformToAncestor(host).TransformBounds(new Rect(new Point(),element.RenderSize));
    static void SettleShortWorkArea(Capsule shell)
    {
        var native=VisualTreeHelper.GetDpi(shell);
        typeof(Capsule).GetField("dockScreen",Hidden)!.SetValue(shell,new Display("Synthetic",new System.Drawing.Rectangle(
            0,0,(int)Math.Round(340*native.DpiScaleX),(int)Math.Round(300*native.DpiScaleY)),true));
        var root=(FrameworkElement)shell.Content;
        shell.UpdateShape();
        for(int i=0;i<3;i++)
        {
            double depth=0;
            foreach(string field in new[]{"width","height","radius","reveal","compact","attachment"})
            {
                var spring=(Spring)typeof(Capsule).GetField(field,Hidden)!.GetValue(shell)!;spring.Advance(2);
                if(field=="height")depth=spring.Target;
            }
            foreach(string method in new[]{"UpdateReveal","DrawMask","AlignDock"})typeof(Capsule).GetMethod(method,Hidden)!.Invoke(shell,null);
            var size=new Size(shell.Width,Math.Max(shell.Height,depth+4));
            root.Measure(size);root.Arrange(new Rect(new Point(),size));root.UpdateLayout();
            shell.Body.Measure(new Size(952,Math.Max(376,depth+4)));shell.Body.Arrange(new Rect(0,0,952,Math.Max(376,depth+4)));shell.Body.UpdateLayout();
        }
    }
    internal static void Run()
    {
        checks=0;bool oldLanguage=Ui.English;var application=System.Windows.Application.Current;
        var oldShutdown=application?.ShutdownMode;if(application!=null)application.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var folder=Directory.CreateTempSubdirectory("WinNotch-calendar-editor-layout-");
        try
        {
            foreach(bool en in new[]{true,false})
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                bool portrait=edge!=DockEdge.Top;string key=$"{(en?"en":"ru")}-{edge.ToString().ToLowerInvariant()}-{dpi*100:0}";
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    shell.CapsuleMode=CapsuleStyle.Notch;
                    shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,StartupSection:Capsule.CompactTab.Calendar));
                    shell.Toggle();shell.SetDock(new DockPosition("Synthetic",edge,true));
                    var calendar=(AgendaPage)shell.CurrentWidget!;calendar.RenderEntries([]);calendar.Edit();
                    Capture(shell,key+"-initial",portrait,dpi);var card=Field<Border>(calendar,"overlayCard");
                    var scroll=(ScrollViewer)card.Child;
                    var swatches=Find<Button>(card).Where(b=>b.Tag is Agenda.EventColor).ToArray();
                    Check(swatches.Length==6&&swatches.All(b=>b.IsEnabled&&b.Focusable&&b.ToolTip!=null),"six accessible actual color choices "+key);
                    var before=swatches.Select(b=>Bounds(b,card)).ToArray();
                    var purple=swatches.Single(b=>Equals(b.Tag,Agenda.EventColor.Purple));
                    Click(purple);Capture(shell,key+"-selected",portrait,dpi);
                    Check(swatches.Select((button,i)=>{var rect=Bounds(button,card);return Math.Abs(rect.X-before[i].X)<=.5&&Math.Abs(rect.Width-before[i].Width)<=.5&&Math.Abs(rect.Y-before[i].Y)<=.5;}).All(v=>v),
                        "selecting a different localized color never moves or resizes palette targets "+key);
                    Check(Find<TextBlock>(card).Any(t=>t.Text==Ui.Pick("Цвет","Color"))&&
                          !Find<TextBlock>(card).Any(t=>t.Text==AgendaPalette.Name(Agenda.EventColor.Purple))&&
                          AutomationProperties.GetItemStatus(purple)==Ui.Pick("Выбрано","Selected"),
                        "static color caption; exact selected color remains available via swatch accessibility "+key);
                    var title=Find<TextBox>(card).First();title.Text="Synthetic event";
                    var custom=Find<Button>(card).Single(b=>AutomationProperties.GetName(b)==Ui.Pick("Произвольная длительность","Custom duration"));
                    Click(custom);Capture(shell,key+"-custom",portrait,dpi);
                    var customInput=Find<TextBox>(card).Single(b=>AutomationProperties.GetName(b)==Ui.Pick("Длительность в минутах","Duration in minutes"));
                    customInput.Text="95";Capture(shell,key+"-duration",portrait,dpi);
                    var fields=Find<AgendaPickerField>(card).ToArray();
                    Check(fields.Length==2&&fields[1].Value-fields[0].Value==TimeSpan.FromMinutes(95),"custom time range still uses actual duration semantics "+key);
                    var save=Find<Button>(card).First(b=>b.IsDefault);
                    var cancel=Find<Button>(card).First(b=>Equals(b.Content,Ui.Pick("Отмена","Cancel")));
                    Check(save.IsEnabled&&scroll.ScrollableHeight<=.5&&Bounds(save,card).Bottom<=card.ActualHeight+.5,
                        $"normal work area fully fits custom editor without phantom scroll {key}; extent={scroll.ExtentHeight}, viewport={scroll.ViewportHeight}");
                    Check(save.Focusable&&cancel.Focusable&&fields.All(f=>f.DateAction.Focusable&&f.TimeAction.Focusable&&
                          f.DateAction.IsEnabled&&f.TimeAction.IsEnabled)&&KeyboardNavigation.GetTabNavigation(Field<Grid>(calendar,"overlay"))==KeyboardNavigationMode.Cycle,
                        "native modal tab cycle retains Save/Cancel and both timed date/time controls "+key);
                    customInput.Text="0";Capture(shell,key+"-invalid",portrait,dpi);
                    Check(!save.IsEnabled&&scroll.ScrollableHeight<=.5&&Bounds(save,card).Bottom<=card.ActualHeight+.5,
                        "invalid duration has readable status and reachable stable disabled Save "+key);
                    customInput.Text="95";
                    var allDay=Find<Button>(card).Single(b=>AutomationProperties.GetName(b)==Ui.Pick("Событие на весь день","All-day event"));
                    Click(allDay);Capture(shell,key+"-allday",portrait,dpi);
                    Check(fields.All(f=>f.TimeAction.Visibility==Visibility.Collapsed&&f.DateAction.IsEnabled&&f.DateAction.Focusable)&&
                          save.Focusable&&cancel.Focusable&&save.IsEnabled&&scroll.ScrollableHeight<=.5&&Bounds(save,card).Bottom<=card.ActualHeight+.5,
                        "all-day date controls and Save/Cancel stay reachable without phantom scroll "+key);
                    if(edge==DockEdge.Right&&dpi==1.5)
                    {
                        Click(allDay);Capture(shell,key+"-small-pre",portrait,dpi);SettleShortWorkArea(shell);
                        Check(scroll.ScrollableHeight>1&&scroll.ViewportHeight>0,
                            "genuinely short monitor retains intentional editor scroll "+key);
                        scroll.ScrollToEnd();scroll.UpdateLayout();shell.Body.UpdateLayout();
                        var action=Bounds(save,scroll);
                        Check(save.Focusable&&action.Top>=-.5&&action.Bottom<=scroll.ActualHeight+.5,
                            "short monitor scroll reaches actual Save control rather than clipping it "+key);
                    }
                    Check(calendar.TryCloseDialog()&&!calendar.IsDialogOpen,"cancel closes editor without saving synthetic draft "+key);
                    Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual HWND or input hook "+key);
                }
                finally{shell.Close();}
            }
        }
        finally
        {
            Ui.Apply(new ResourceDictionary(),oldLanguage);foreach(var file in folder.GetFiles())file.Delete();folder.Delete();
            if(application!=null&&oldShutdown.HasValue)application.ShutdownMode=oldShutdown.Value;
        }
        Console.WriteLine($"OK {checks} calendar editor layout checks (synthetic only)");
    }
}
