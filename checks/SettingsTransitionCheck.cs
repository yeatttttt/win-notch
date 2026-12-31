using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using Border=System.Windows.Controls.Border;
using ComboBox=System.Windows.Controls.ComboBox;
using ComboBoxItem=System.Windows.Controls.ComboBoxItem;
using StackPanel=System.Windows.Controls.StackPanel;
using Point=System.Windows.Point;

internal static class SettingsTransitionCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Settings transition: "+label);checks++;Console.WriteLine("OK Settings transition "+label);}
    static T Field<T>(Options view,string name)=>(T)typeof(Options).GetField(name,Hidden)!.GetValue(view)!;
    static void Route(bool en,bool narrow,double dpi)
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-settings-transition-");
        var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
        try
        {
            var preferences=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
            shell.Configure(preferences);
            shell.SetDock(new DockPosition("Synthetic",narrow?DockEdge.Right:DockEdge.Top,true));
            shell.Toggle();
            var view=new Options(preferences,shell.Feeds,startupReader:()=>Task.FromResult(false),canonicalUserMode:true);
            bool motion=true;view.CategoryMotionAdmissionFixture=()=>motion;
            shell.OpenPage(Ui.Pick("Настройки","Settings"),view);
            var capture=typeof(SectionShellCheck).GetMethod("Capture",Hidden|BindingFlags.Static)!;
            var key=$"{(en?"en":"ru")}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
            void Paint(string phase)=>capture.Invoke(null,[shell,"settings-motion-"+key+"-"+phase,narrow,dpi,null]);
            Paint("initial");
            var initialDraft=view.CapturePreferences();
            var host=Field<Border>(view,"categoryContent");var scroller=Field<ScrollViewer>(view,"categoryScroll");
            var selector=Field<ComboBox>(view,"categorySelector");var buttons=Field<Dictionary<Options.Category,(Button Button,Border Rail)>>(view,"categoryButtons");
            var panels=Field<Dictionary<Options.Category,StackPanel>>(view,"categories");
            ClockGroup? Clock()=>Field<ClockGroup?>(view,"categoryMotionClock");
            bool Settled(Options.Category id)=>panels[id].Opacity==1&&!panels[id].HasAnimatedProperties&&panels[id].RenderTransform.Value.IsIdentity;
            bool Selected(Options.Category id)=>view.CurrentCategory==id&&ReferenceEquals(host.Child,panels[id])&&
                selector.SelectedItem is ComboBoxItem{Tag:Options.Category selected}&&selected==id&&buttons.All(pair=>
                pair.Value.Rail.Visibility==(pair.Key==id?Visibility.Visible:Visibility.Hidden));
            void Select(Options.Category category)
            {
                if(narrow)selector.SelectedItem=selector.Items.OfType<ComboBoxItem>().Single(i=>Equals(i.Tag,category));
                else buttons[category].Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void Seek(ClockGroup clock,double ms)=>clock.Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms),TimeSeekOrigin.BeginTime);
            Check(Clock()==null&&Selected(Options.Category.Appearance)&&Settled(Options.Category.Appearance),
                "initial actual Settings placement stays instant");
            var sidebar=Field<ScrollViewer>(view,"categorySidebar");
            Check(narrow?selector.Visibility==Visibility.Visible&&sidebar.Visibility==Visibility.Collapsed:selector.Visibility==Visibility.Collapsed&&sidebar.Visibility==Visibility.Visible,
                "actual responsive selector/sidebar route selected");
            var original=panels[Options.Category.Appearance];
            Select(Options.Category.Behavior);var clock=Clock();
            Check(clock!=null&&Selected(Options.Category.Behavior)&&original.Parent==null&&Settled(Options.Category.Appearance),
                "real category action synchronously swaps content and selected rail before motion");
            clock!.Controller!.Pause();Seek(clock,0);
            var incoming=panels[Options.Category.Behavior];var movement=(TranslateTransform)incoming.RenderTransform;
            Check(Math.Abs(incoming.Opacity-.72)<.001&&Math.Abs(movement.Y-4)<.001&&incoming.IsHitTestVisible&&
                !incoming.IsKeyboardFocusWithin,"incoming native panel remains immediately interactive with no focus claim");
            Paint("first");
            var panelSize=incoming.RenderSize;var windowWidth=shell.Body.Clip.Bounds.Width;var windowHeight=shell.Body.Clip.Bounds.Height;
            var offset=scroller.VerticalOffset;var rail=buttons[Options.Category.Behavior].Rail;
            Seek(clock,40);Paint("early");
            Check(incoming.Opacity>.86&&incoming.Opacity<1&&movement.Y<2&&movement.Y>0&&
                incoming.RenderSize==panelSize&&shell.Body.Clip.Bounds.Width==windowWidth&&shell.Body.Clip.Bounds.Height==windowHeight&&
                scroller.VerticalOffset==offset&&rail.Visibility==Visibility.Visible,
                "ease-out advances most motion early without layout, scroll or selection jump");
            Seek(clock,160);Paint("final");
            view.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(Clock()==null&&Settled(Options.Category.Behavior)&&incoming.RenderSize==panelSize&&scroller.VerticalOffset==offset,
                "complete transition detaches both clocks and restores exact content");
            // A same selection does not restart or discard the scroll/draft.
            scroller.ScrollToVerticalOffset(Math.Min(20,scroller.ScrollableHeight));scroller.UpdateLayout();
            double currentOffset=scroller.VerticalOffset;
            Select(Options.Category.Behavior);
            Check(Clock()==null&&scroller.VerticalOffset==currentOffset&&Selected(Options.Category.Behavior),
                "same category does not replay motion or reset scroll");
            view.SelectCategory(Options.Category.Language);
            Check(Clock()==null&&Selected(Options.Category.Language)&&Settled(Options.Category.Language),
                "programmatic restoration remains instant even with motion available");
            Select(Options.Category.Sections);var retiredClock=Clock()!;retiredClock.Controller!.Pause();Seek(retiredClock,10);
            Select(Options.Category.Game);var newest=Clock()!;newest.Controller!.Pause();Seek(newest,15);
            view.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(!ReferenceEquals(retiredClock,newest)&&ReferenceEquals(Clock(),newest)&&Selected(Options.Category.Game)&&
                panels[Options.Category.Sections].Parent==null&&Settled(Options.Category.Sections)&&!Settled(Options.Category.Game),
                "rapid category replacement retires old panel and stale clock cannot reset new entry");
            var input=new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,120)
                {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseWheelEvent};
            view.RaiseEvent(input);
            Check(!input.Handled&&Clock()==null&&Settled(Options.Category.Game)&&Selected(Options.Category.Game),
                "actual first preview input cancels transition without consuming input");
            Select(Options.Category.Sections);
            Check(Clock()!=null,"new route starts after input cancellation");
            view.IsEnabled=false;
            Check(Clock()==null&&Settled(Options.Category.Sections),"save or disabled view synchronously retires transition");
            view.IsEnabled=true;Select(Options.Category.Game);
            int cancels=0;view.Cancelled+=()=>cancels++;
            view.CancelChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(cancels==1&&Clock()==null&&Settled(Options.Category.Game),"actual cancel action retires motion before ordinary cancellation callback");
            motion=false;Select(Options.Category.Updates);
            Check(Clock()==null&&Selected(Options.Category.Updates)&&Settled(Options.Category.Updates),
                "reduced motion selection immediately shows final content");
            motion=true;Select(Options.Category.Behavior);
            Check(Clock()!=null&&Selected(Options.Category.Behavior),"later user action may start fresh transition");
            shell.ClosePage();
            Check(!shell.PageOpen&&Clock()==null&&Settled(Options.Category.Behavior),
                "actual settings close retires current transition before removing content");
            Check(view.CapturePreferences()==initialDraft&&PresentationSource.FromVisual(shell)==null&&!shell.IsVisible,
                "navigation changes no saved preferences and never creates native HWND");
        }
        finally{shell.Close();folder.Delete(true);}
    }

    static void NonzeroScroll()
    {
        // The real capsule can expand to fit the complete category, so its
        // nested scroller may legitimately have no offset. Constrain the same
        // native Settings control to a short portrait viewport, as on a small
        // display, to prove the same-selection branch with actual overflow.
        var view=new Options(new Preferences(SectionFirst:true,AutoClipboard:false,English:true),
            startupReader:()=>Task.FromResult(false),canonicalUserMode:true);
        view.CategoryMotionAdmissionFixture=()=>true;
        var root=new Border{Child=view};view.PrepareLayout(372);
        view.SelectCategory(Options.Category.Collapsed);
        void Layout(){root.Measure(new System.Windows.Size(372,210));root.Arrange(new Rect(0,0,372,210));root.UpdateLayout();}
        Layout();
        var scroll=Field<ScrollViewer>(view,"categoryScroll");
        scroll.ScrollToVerticalOffset(Math.Min(32,scroll.ScrollableHeight));Layout();
        var before=scroll.VerticalOffset;
        Check(before>0&&scroll.ScrollableHeight>0,"narrow native Settings with actual short viewport has nonzero scroll");
        view.SelectCategory(Options.Category.Collapsed,userInitiated:true);Layout();
        Check(Field<ClockGroup?>(view,"categoryMotionClock")==null&&scroll.VerticalOffset==before,
            "same narrow category preserves nonzero scroll and does not replay");
        root.Child=null;
    }

    internal static void Run()
    {
        checks=0;var timeline=Options.CategoryMotionTimeline(1);
        var channels=timeline.Children.Cast<DoubleAnimation>().ToArray();
        Check(timeline.Duration.TimeSpan==TimeSpan.FromMilliseconds(160)&&channels.Length==2&&
            channels[0].From==.72&&channels[0].To==1&&channels[1].From==4&&channels[1].To==0&&
            channels.All(a=>a.FillBehavior==FillBehavior.Stop&&a.EasingFunction is CubicEase{EasingMode:EasingMode.EaseOut}),
            "bounded 160ms native opacity and 4 DIP entry with cubic ease-out");
        Route(false,false,1);Route(true,true,1.5);Route(false,true,1.25);Route(true,false,1.25);NonzeroScroll();
        Console.WriteLine($"OK {checks} Settings transition assertions; detached actual WPF route only");
    }
}
