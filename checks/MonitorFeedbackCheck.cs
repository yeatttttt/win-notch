using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch.Integration;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;

internal static class MonitorFeedbackCheck
{
    internal static void Run()
    {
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
            var process=Find<Button>(page).First(b=>Equals(b.Tag,"Fixture memory"));
            process.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));border.UpdateLayout();
            Check(page.SelectedApp=="Fixture memory"&&page.SelectionText.Contains("2×")&&(page.SelectionText.Contains("Working set")||page.SelectionText.Contains("Раб. набор")),
                "process row provides read-only details and count");
            // The clicked control must survive an ordinary data refresh even
            // when ranking changes. Use actual WPF Button identity, not merely
            // the selected name; no physical mouse capture is necessary.
            var changed=source.MonitorSnapshot! with { Apps=source.MonitorSnapshot!.Apps.Select(a=>
                a.Name=="Fixture memory"?a with { Memory=150000000, Cpu=8.5 }:a).ToArray() };
            page.RenderDetails(changed);border.UpdateLayout();
            Check(ReferenceEquals(process,Find<Button>(page).First(b=>Equals(b.Tag,"Fixture memory")))&&
                page.SelectedApp=="Fixture memory"&&page.SelectionText.Contains("8"),"selected process control persists while rankings and values update");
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
            Console.WriteLine($"OK system feedback, cached first frame and 20 sort toggles @ {scale:P0}");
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