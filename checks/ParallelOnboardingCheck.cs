using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Rect=System.Windows.Rect;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

// Only injected guide transitions and synthetic view data. No production
// admission, profile/preferences, application, native HWND or utility effects.
internal static class ParallelOnboardingCheck
{
    static int checks;
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException("Onboarding: "+label);checks++;Console.WriteLine("OK onboarding UI "+label);}
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {if(root is T hit)yield return hit;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;}
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void Wait(Task task){var watch=System.Diagnostics.Stopwatch.StartNew();while(!task.IsCompleted&&watch.Elapsed<TimeSpan.FromSeconds(5)){Pump();Thread.Sleep(1);}if(!task.IsCompleted)throw new TimeoutException("Detached onboarding callback");task.GetAwaiter().GetResult();}
    static void Click(Button b){Check(b.IsEnabled,"admitted visible control "+AutomationProperties.GetName(b));b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();}
    static bool Shown(DependencyObject node)
    {for(DependencyObject? i=node;i!=null;i=VisualTreeHelper.GetParent(i))if(i is UIElement element&&element.Visibility!=Visibility.Visible)return false;return true;}
    static bool Within(FrameworkElement e,FrameworkElement root)
    {if(!Shown(e)||e.ActualWidth<=0||e.ActualHeight<=0)return false;var b=e.TransformToAncestor(root).TransformBounds(new Rect(new Point(),e.RenderSize));return b.Left>=-.5&&b.Top>=-.5&&b.Right<=root.ActualWidth+.5&&b.Bottom<=root.ActualHeight+.5;}
    static Border Host(bool en,double dpi,double inset)
    {
        var root=new Border{Background=Brushes.Black,Padding=new Thickness(inset,16,inset,16),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,3);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));return root;
    }
    static void Layout(Border root,ParallelOnboardingPage page,double w,double dpi,string? snap=null,double? limited=null)
    {
        double contentWidth=w-root.Padding.Left-root.Padding.Right;
        double h=limited??Math.Max(300,page.HeightAt(contentWidth)+root.Padding.Top+root.Padding.Bottom);
        root.InvalidateMeasure();root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();Pump();root.UpdateLayout();
        if(snap!=null)
        {
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(w*dpi),(int)Math.Ceiling(h*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using var output=File.Create("artifacts/parallel-onboarding-"+snap+".png");png.Save(output);
        }
    }
    static GuideReply Advance(GuideCursor before,GuideAction action)=>action switch
    {
        GuideAction.Next=>new(before with{Step=(GuideStep)((int)before.Step+1),Sequence=before.Sequence+1},true),
        GuideAction.Back=>new(before with{Step=(GuideStep)((int)before.Step-1),Sequence=before.Sequence+1},true),
        _=>new(before,true,true)
    };
    static void Matrix()
    {
        foreach(bool en in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            string label=$"{(en?"en":"ru")}-{(narrow?"portrait":"wide")}-{edge.ToString().ToLowerInvariant()}-{dpi*100:0}";
            double w=narrow?346:540;var root=Host(en,dpi,narrow?12:24);var requests=new List<(GuideCursor,GuideAction)>();
            var start=new GuideCursor(Guid.NewGuid(),0,GuideStep.Capsule);
            var sample=new GuideContext(edge,CollapsedDensity.Standard,HoverToOpen:en,PlayerAvailable:en,AiAvailable:en,
                GameShortcut:en?"Ctrl+Shift+F12":null,GameOverlayEnabled:en,ReplayAvailable:true);
            using var page=new ParallelOnboardingPage(start,sample,(s,a)=>{requests.Add((s,a));return Task.FromResult(Advance(s,a));});root.Child=page;int dismiss=0;page.Dismissed+=()=>dismiss++;
            bool capture=dpi==1.5&&narrow||dpi==1&&!narrow&&edge==DockEdge.Top;
            void Draw(string name)=>Layout(root,page,w,dpi,capture?label+"-"+name:null);
            void Footer(string stage)
            {
                Check(Within(page.SkipButton,root)&&Within(page.NextButton,root)&&page.SkipButton.FocusVisualStyle!=null&&page.NextButton.FocusVisualStyle!=null&&
                    (page.ConfirmedCursor.Step==GuideStep.Capsule||Within(page.BackButton,root)),label+" "+stage+" actual footer pinned and keyboard-focusable");
                Check(page.ContentScroll.ScrollableHeight<=1,label+" "+stage+" all natural content fits preferred size");
            }
            Draw("step1");Footer("first");
            Check(requests.Count==0&&page.ConfirmedCursor==start&&!Shown(page.BackButton)&&Find<TextBlock>(page).Any(t=>t.Text.Contains(en?"Hover to open is enabled":"Наведение включается")),label+" true hover copy and fresh explicit entry only");
            Click(page.NextButton);Draw("step2");Footer("personalize");
            Check(page.ConfirmedCursor.Step==GuideStep.Personalize&&requests.Count==1&&requests[0]==(start,GuideAction.Next),label+" next sends exact captured cursor");
            Button B(object tag)=>Find<Button>(page).Single(b=>Equals(b.Tag,tag));
            Click(B(DockEdge.Right));Click(B(CollapsedDensity.Detailed));Click(B("timer"));Draw("step2-preview");
            Check(requests.Count==1&&page.SampleEdge==DockEdge.Right&&page.SampleDensity==CollapsedDensity.Detailed&&!page.SampleWidgets.Contains("timer")&&sample.Edge==edge&&sample.Density==CollapsedDensity.Standard,
                label+" pure preview changes no preferences or gate actions");
            Check(Find<Border>(B(DockEdge.Right)).Count(x=>Equals(x.Tag,"selection")&&x.Visibility==Visibility.Visible)==1&&
                Find<Border>(B(DockEdge.Top)).Count(x=>Equals(x.Tag,"selection")&&x.Visibility==Visibility.Visible)==0,
                label+" one semantic selected dock indicator");
            Check(ReferenceEquals(Find<Border>(B(DockEdge.Top)).Single(x=>Equals(x.Tag,"demo-edge")).Background,Parallel.Muted)&&
                !ReferenceEquals(Find<Border>(B(DockEdge.Right)).Single(x=>Equals(x.Tag,"demo-edge")).Background,Parallel.Muted),label+" inactive dock diagram is neutral; selected edge follows accent");
            Check(Find<TextBlock>(page).Any(t=>t.Text.Contains(en?"configured separately":"настраиваются отдельно"))&&
                Find<Button>(page).Where(b=>b.Tag is DockEdge||b.Tag is CollapsedDensity||b.Tag is string).All(b=>Within(b,root)&&AutomationProperties.GetName(b).Length>0),label+" real preview controls visible with independent widget/section copy");
            Click(page.NextButton);Draw("step3");Footer("quick access");
            Check(page.ConfirmedCursor.Step==GuideStep.QuickAccess&&requests.Count==2&&Find<TextBlock>(page).Any(t=>t.Text.Contains(en?"Ctrl+Shift+F12":"Утилиты → Таймер"))&&
                !Find<TextBlock>(page).Any(t=>t.Text.Contains("Alt+=")),label+" exact configured game shortcut or honest safe alternative, never a fake general hotkey");
            var privacy=Find<TextBlock>(page).Single(t=>Equals(t.Tag,"clipboard-privacy-disclosure"));
            Check(Within(privacy,root)&&privacy.TextWrapping==TextWrapping.Wrap&&privacy.TextTrimming==TextTrimming.None&&
                privacy.Text.Contains(en?"Clipboard auto-capture is on by default":"Автосбор буфера обмена включён по умолчанию")&&privacy.Text.Contains(en?"exclusion flag":"метки исключения")&&
                privacy.Text.Contains(en?"memory until you quit WinNotch":"в памяти до выхода из WinNotch")&&
                privacy.Text.Contains(en?"Language & data":"Язык и данные"),label+" visible truthful clipboard disclosure and opt-out path");
            Click(page.BackButton);Draw("back");Footer("back");
            Check(page.ConfirmedCursor.Step==GuideStep.Personalize&&page.SampleDensity==CollapsedDensity.Detailed&&requests.Count==3,label+" back uses same confirmed session and remembers local preview only");
            Click(page.NextButton);Draw("step3-final");Click(page.NextButton);
            Check(page.Closed&&dismiss==1&&requests.Count==5&&requests[^1].Item2==GuideAction.Done,label+" Done closes only confirmed final guide state");
            Wait(page.ActAsync(GuideAction.Skip));Wait(page.DismissAsync());Check(requests.Count==5&&dismiss==1,label+" retired page cannot submit another action");
            root.Child=null;
        }
    }
    static void AsyncTransitions()
    {
        var root=Host(false,1.5,12);var id=Guid.NewGuid();var state=new GuideCursor(id,4,GuideStep.Personalize);
        var commands=new List<(GuideCursor,GuideAction)>();TaskCompletionSource<GuideReply>? pending=null;
        using var page=new ParallelOnboardingPage(state,new(DockEdge.Right,CollapsedDensity.Standard,false,GameShortcut:"Alt+=",GameOverlayEnabled:false,ReplayAvailable:true),
            (s,a)=>{commands.Add((s,a));return pending?.Task??Task.FromResult(Advance(s,a));});root.Child=page;
        Layout(root,page,346,1.5,"ru-portrait-right-resume-150");
        pending=new(TaskCreationOptions.RunContinuationsAsynchronously);var first=page.ActAsync(GuideAction.Next);Layout(root,page,346,1.5,"ru-portrait-right-pending-150");
        Check(page.Busy&&!page.NextButton.IsEnabled&&!page.SkipButton.IsEnabled&&!page.BackButton.IsEnabled&&page.ConfirmedCursor==state,"in-flight transition freezes visible step and competing actions");
        Wait(page.ActAsync(GuideAction.Skip));Check(commands.Count==1,"duplicate/competing action never reaches gate");
        pending.SetResult(new(new(Guid.NewGuid(),99,GuideStep.QuickAccess),true));Wait(first);Layout(root,page,346,1.5,"ru-portrait-right-error-150");
        Check(page.ConfirmedCursor==state&&!page.Busy&&!page.Closed&&page.StatusText.Visibility==Visibility.Visible&&page.NextButton.IsEnabled&&Within(page.SkipButton,root),"unrelated returned session rejected and error preserves actionable last confirmed step");
        pending=null;Wait(page.ActAsync(GuideAction.Next));Layout(root,page,346,1.5,"ru-portrait-right-overlay-off-150");
        Check(page.ConfirmedCursor.Step==GuideStep.QuickAccess&&Find<TextBlock>(page).Any(t=>t.Text.Contains("Игровой виджет выключен"))&&Find<TextBlock>(page).Any(t=>t.Text=="Alt+="),"explicit off state with provided configured binding only");
        Layout(root,page,346,1.5,"ru-portrait-right-short-150",limited:195);
        Check(Within(page.SkipButton,root)&&Within(page.NextButton,root)&&Within(page.BackButton,root)&&page.ContentScroll.ScrollableHeight>0,"short work area scrolls body while every exit action remains visible");
        pending=new(TaskCreationOptions.RunContinuationsAsynchronously);var back=page.ActAsync(GuideAction.Back);GuideCursor before=page.ConfirmedCursor;int count=commands.Count;
        Wait(page.DismissAsync());Check(page.Closed&&page.Busy&&commands.Count==count,"Escape-style dismissal is immediate and does not send stale Close during own write");
        var latest=Advance(before,GuideAction.Back).Cursor;var held=pending;pending=null;held.SetResult(new(latest,true));Wait(back);
        Check(commands.Count==count+1&&commands[^1]==(latest,GuideAction.Close)&&page.Closed&&!page.Busy,"late accepted change retires latest confirmed cursor, never reopens view");
        root.Child=null;
        // Explicit Skip is terminal only after the gate confirms it; a wrong
        // identity may not close or overwrite this view.
        int skips=0;using var replay=new ParallelOnboardingPage(state with{Step=GuideStep.Capsule},new(DockEdge.Top,CollapsedDensity.Compact,false),
            (s,a)=>Task.FromResult(a==GuideAction.Skip&&++skips==1?new GuideReply(s with{Id=Guid.NewGuid()},true,true):Advance(s,a)));
        root.Child=replay;Wait(replay.ActAsync(GuideAction.Skip));Check(!replay.Closed&&replay.StatusText.Visibility==Visibility.Visible,"wrong terminal session does not close or claim skip");
        Wait(replay.ActAsync(GuideAction.Skip));Check(replay.Closed&&skips==2,"explicit confirmed skip closes only its own view");root.Child=null;
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try{Matrix();AsyncTransitions();Console.WriteLine("Parallel onboarding passed: "+checks+" (detached, synthetic only)");}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }
}