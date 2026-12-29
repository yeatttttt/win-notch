using System.IO;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch.Integration;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;
using RadioButton=System.Windows.Controls.RadioButton;
using ButtonBase=System.Windows.Controls.Primitives.ButtonBase;
using Size=System.Windows.Size;

internal static class MonitorFeedbackCheck
{
    internal static void Run(WinNotch.Capsule shell, PerformancePage actual)
    {
        VerifyRanking();
        using var source=new LiveData();
        var now=DateTimeOffset.Now;
        Check(PerformancePage.DescribeFreshness(null,now,4,true).Contains("…"),"waiting for first sample");
        Check(PerformancePage.DescribeFreshness(now.AddSeconds(-8),now,4,true).Contains("8"),"stale age derived from actual receipt");
        foreach(var scale in new[]{1.0,1.25,1.5})
        {
            for(int i=0;i<60;i++)source.RecordMetrics(new(24+i%34,30+i%24,46+i%5,null));
            source.RecordMonitor(new MonitorDetails.Snapshot(8UL<<30,16UL<<30,3200000,123000,210L<<30,480L<<30,
                Enumerable.Range(0,20).Select(i=>(double?)((i+1)*17%100)).ToArray(),[
                    new("Fixture editor",12.5,310000000,3),
                    new("Fixture memory",1.3,840000000,2),
                    new("Fixture renderer",7.1,220000000),new("Fixture sync",null,99000000)
                ],3UL<<30,DateTimeOffset.Now));
            var page=new PerformancePage(source);
            var border=new Border{Child=page,Background=System.Windows.Media.Brushes.Black,UseLayoutRounding=true};
            border.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            System.Windows.Documents.TextElement.SetForeground(border,System.Windows.Media.Brushes.White);
            VisualTreeHelper.SetRootDpi(border,new DpiScale(scale,scale));
            border.Measure(new Size(680,292));border.Arrange(new Rect(0,0,680,292));border.UpdateLayout();
            Check(page.PointCount(0)==60&&page.CoreCount==20&&page.FreshnessText.Contains(source.MetricsUpdatedAt!.Value.ToLocalTime().ToString("HH:mm:ss"))&&
                page.ProcessFreshnessText.Contains(source.MonitorSnapshot!.ProcessesAt!.Value.ToLocalTime().ToString("HH:mm:ss")),
                "first frame restores cached samples and freshness immediately");
            for(int i=0;i<20;i++)
            {
                bool memory=(i&1)==1;var sort=Find<Button>(page).First(b=>Equals(b.Tag,memory?"ram-sort":"cpu-sort"));
                sort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                border.UpdateLayout();
                Check(page.SortMemory==memory&&source.PerformanceHistory.Count==60&&page.PointCount(0)==60,
                    "sort changes presentation only, retains metric history");
            }
            var process=Find<RadioButton>(page).First(b=>Equals(b.Tag,"Fixture memory"));
            // Exercise WPF's keyboard activation callback on a detached control,
            // without moving OS focus or injecting keys into the user's session.
            var movement=Find<RadioButton>(page).First(b=>Equals(b.Tag,"Fixture editor"));
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var access=(System.Windows.Input.AccessKeyEventArgs)Activator.CreateInstance(
                typeof(System.Windows.Input.AccessKeyEventArgs),flags,null,["E",false,false],null)!;
            typeof(RadioButton).GetMethod("OnAccessKey",flags)!.Invoke(movement,[access]);
            Check(movement.Focusable&&movement.IsTabStop&&movement.IsChecked==true&&page.SelectedApp=="Fixture editor",
                "WPF keyboard activation callback selects the actual focusable process row");
            var peer=new RadioButtonAutomationPeer(process);
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)!).Select();
            border.UpdateLayout();
            Check(page.SelectedApp=="Fixture memory"&&page.SelectionText.Contains("2×")&&(page.SelectionText.Contains("Working set")||page.SelectionText.Contains("Раб. набор")),
                "process row provides read-only details and count");
            // The clicked control must survive an ordinary data refresh even
            // when ranking changes. Use actual WPF Button identity, not merely
            // the selected name; no physical mouse capture is necessary.
            var changed=source.MonitorSnapshot! with { Apps=source.MonitorSnapshot!.Apps.Select(a=>
                a.Name=="Fixture memory"?a with { Memory=150000000, Cpu=8.5 }:a).ToArray() };
            page.RenderDetails(changed);border.UpdateLayout();
            Check(ReferenceEquals(process,Find<RadioButton>(page).First(b=>Equals(b.Tag,"Fixture memory")))&&
                page.SelectedApp=="Fixture memory"&&page.SelectionText.Contains("8"),"selected process control persists while rankings and values update");
            VerifyNoMotion(page,border);
            source.RecordMonitor(source.MonitorSnapshot! with {ProcessesAt=DateTimeOffset.Now.AddSeconds(-20)});
            page.RenderDetails(source.MonitorSnapshot!);
            Check(page.ProcessFreshnessText.Contains("20")||page.ProcessFreshnessText.Contains("21"),
                "cached process rows explicitly become stale independently of fresh aggregate samples");
            page.RenderDetails(source.MonitorSnapshot! with {ProcessesAt=DateTimeOffset.Now});
            border.UpdateLayout();
            var target=new RenderTargetBitmap((int)Math.Ceiling(680*scale),(int)Math.Ceiling(292*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            target.Render(border);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));
            using var output=File.Create(Path.Combine("artifacts",$"oled-system-feedback-{scale*100:0}.png"));
            encoder.Save(output);
            Console.WriteLine($"OK system feedback, cached first frame, 20 sorts and motionless selection @ {scale:P0}");
        }
        CheckCapsule(shell,actual,source.MonitorSnapshot!);
    }

    // Same test through the actual capsule navigation entry point, with the
    // window still detached. Assert the real spring target, not a mock size.
    static void CheckCapsule(WinNotch.Capsule shell,PerformancePage page,MonitorDetails.Snapshot sample)
    {
        page.RenderDetails(sample);
        shell.Body.UpdateLayout();
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var expanded=typeof(WinNotch.Capsule).GetProperty("Expanded",flags)!;
        bool old=(bool)expanded.GetValue(shell)!;
        expanded.SetValue(shell,true);
        try
        {
            shell.UpdateShape();
            var width=(WinNotch.Animation.Spring)typeof(WinNotch.Capsule).GetField("width",flags)!.GetValue(shell)!;
            var height=(WinNotch.Animation.Spring)typeof(WinNotch.Capsule).GetField("height",flags)!.GetValue(shell)!;
            double priorWidth=width.Target,priorHeight=height.Target;
            foreach(var row in Find<RadioButton>(page).ToArray())
            {
                Activate(row);
                shell.Body.UpdateLayout();
                shell.UpdateShape();
                Check(priorWidth==width.Target&&priorHeight==height.Target&&Motionless(row),
                    "actual expanded capsule target does not move on process selection");
            }
        }
        finally { expanded.SetValue(shell,old); }
    }

    // Real WPF toggle/click path, shared by a native release and Space;
    // raising the Click routed event directly bypasses RadioButton.OnToggle.
    static void Activate(RadioButton row)=>typeof(RadioButton).GetMethod("OnClick",
        System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(row,null);

    static void VerifyRanking()
    {
        string[] live=["New1","New2","B","C","D","E","F","A","Old"];
        Check(PerformancePage.RankWithAnchors(live,[]).SequenceEqual(live.Take(7)),
            "hovering an empty placeholder holds no row; first seven arrive");
        Check(PerformancePage.RankWithAnchors(live,[(3,"A")]).SequenceEqual(
            new[]{"New1","New2","B","A","C","D","E"}),
            "focused or hovered row stays in its slot while both new leaders appear");
        Check(PerformancePage.RankWithAnchors(["B","C"],[(3,"B"),(6,"C")]).SequenceEqual(new[]{"B","C"}),
            "shrinking a list with two anchors keeps identity and order");
        Check(PerformancePage.RankWithAnchors(["B","C"],[(1,"Exited")]).SequenceEqual(new[]{"B","Exited","C"}) &&
            PerformancePage.RankWithAnchors(["B","C"],[]).SequenceEqual(new[]{"B","C"}),
            "departed pressed target survives release only; current ranking takes over");
    }

    static bool Motionless(RadioButton row)=>
        row.RenderTransform.Value.IsIdentity&&!row.RenderTransform.HasAnimatedProperties&&
        !row.HasAnimatedProperties&&row.Opacity==1;

    static void VerifyNoMotion(PerformancePage page,FrameworkElement root)
    {
        var rows=Find<RadioButton>(page).ToArray();
        var scroll=Find<ScrollViewer>(page).First(s=>Find<RadioButton>(s).Any());
        var bounds=rows.Select(b=>new Rect(b.TranslatePoint(new System.Windows.Point(),root),b.RenderSize)).ToArray();
        var viewport=scroll.ActualHeight;
        var offset=scroll.VerticalOffset;
        void Verify()
        {
            root.UpdateLayout();
            Check(scroll.ActualHeight==viewport&&scroll.VerticalOffset==offset,"process details reserve a fixed slot; list does not jump");
            Check(rows.Select((row,i)=>Motionless(row)&&
                new Rect(row.TranslatePoint(new System.Windows.Point(),root),row.RenderSize)==bounds[i]).All(v=>v),
                "process row size/location/opacity/transform stay unchanged");
        }
        for(int i=0;i<20;i++)
        {
            var row=rows[i%rows.Length];
            Activate(row);
            Check(row.IsChecked==true&&page.SelectedApp==(string)row.Tag,"single selection changes immediately");
            Verify();
        }
        foreach(int delay in new[]{16,50,90})
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(delay)};
            timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);
            Verify();
        }
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var item in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return item;
    }
    static void Check(bool ok,string description){if(!ok)throw new InvalidOperationException(description);}
}