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
using Size=System.Windows.Size;
using Brushes=System.Windows.Media.Brushes;
using TextBox=System.Windows.Controls.TextBox;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelQrCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel QR: "+label);
        Console.WriteLine("OK Parallel QR "+label);
    }

    static void Wait(Task task)
    {
        // No HWND, no real picker or clipboard: pump only the fixture dispatcher
        // while bounded ZXing worker tasks complete.
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&watch.Elapsed<TimeSpan.FromSeconds(10))
        {
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(1);
        }
        if(!task.IsCompleted)throw new TimeoutException("Parallel QR fixture timed out.");
        task.GetAwaiter().GetResult();
    }

    internal static void Run()
    {
        var oldContext=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            foreach(bool english in new[]{false,true})
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                string sample=english?"https://example.com/fixture?mode=demo":"Синтетический QR: https://example.com/";
                int copies=0,saves=0,chooseCalls=0,pasteCalls=0,textCopies=0;
                string? copiedText=null;BitmapSource? copiedImage=null;
                bool saveAccepted=false;
                BitmapSource scanned=Toolbox.EncodeQr(sample);
                var white=new byte[64*64*4];Array.Fill(white,(byte)255);
                var noCode=BitmapSource.Create(64,64,96,96,PixelFormats.Bgra32,null,white,64*4);noCode.Freeze();
                var ops=new ParallelQrOperations(
                    image=>{copies++;copiedImage=image;return Task.CompletedTask;},
                    _=>{saves++;return Task.FromResult(saveAccepted);},
                    ()=>{chooseCalls++;return Task.FromResult<BitmapSource?>(scanned);},
                    ()=>{pasteCalls++;return Task.FromResult<BitmapSource?>(noCode);},
                    text=>{textCopies++;copiedText=text;return Task.CompletedTask;});
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
                using var toolbox=new Toolbox{ParallelPresentation=true};
                ParallelQrPage? opened=null;
                toolbox.Opened+=(_,content)=>opened=content as ParallelQrPage;
                toolbox.ShowQr(operations:ops);
                var page=opened??throw new InvalidOperationException("Parallel QR route did not create its native page.");
                root.Child=page;
                double width=narrow?306:500;
                var frame=new System.Windows.Controls.ScrollViewer {Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
                void Layout(string phase)
                {
                    double height=narrow?310:220;
                    VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                    frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                    frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                    if(Directory.Exists("artifacts"))
                    {
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                        bitmap.Render(frame);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create($"artifacts/parallel-qr-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");
                        png.Save(output);
                    }
                }
                Layout("empty");
                Check(!page.GenerateButton.IsEnabled&&page.Preview.Source==null&&copies==0&&saves==0,"empty input disables generate and does not write");
                Check(AutomationProperties.GetName(page.Editor).Length>0&&page.Editor.ActualWidth>0,"editor is keyboard accessible and bounded");
                page.Editor.Text=sample;Layout("valid");Check(page.GenerateButton.IsEnabled,"real input enables generation");
                Wait(page.GenerateAsync());Layout("generated");
                Check(page.Preview.Source is BitmapSource result&&Toolbox.DecodeQr(result)==sample,"real generated QR decodes back to exact input");
                Check(copies==0&&saves==0&&page.CopyButton.IsEnabled&&page.SaveButton.IsEnabled,"generation never writes clipboard or disk automatically");
                Wait(page.CopyAsync());Check(copies==1&&copiedImage==page.Preview.Source,"copy action uses exact displayed QR only");
                Wait(page.SaveAsync());Check(saves==1&&string.IsNullOrEmpty(page.Status.Text),"cancelled save is silent and leaves preview intact");
                saveAccepted=true;Wait(page.SaveAsync());Check(saves==2&&page.Status.Text==(english?"QR code saved":"QR-код сохранён"),"explicit save reports confirmed success");
                page.Editor.Text="changed";Layout("edited");
                Check(page.Preview.Source==null&&!page.CopyButton.IsEnabled&&!page.SaveButton.IsEnabled,"editing invalidates stale image and its actions");
                page.Editor.Text=new string('x',1001);Wait(page.GenerateAsync());Layout("input-error");
                Check(page.Preview.Source==null&&!page.CopyButton.IsEnabled&&page.Status.Foreground==Parallel.Danger,"bounded backend failure shows error and no old QR");
                page.SetMode(true);Layout("scan");
                Check(page.Scanning&&page.ChooseButton.IsEnabled&&page.PasteButton.IsEnabled&&chooseCalls==0&&pasteCalls==0,"scan opens without reading real clipboard or opening file dialog");
                Wait(page.ScanAsync(ops.ChooseImage));Layout("scan-success");
                Check(chooseCalls==1&&page.Decoded.Text==sample&&page.CopyTextButton.IsEnabled&&textCopies==0,"explicit scan shows actual decoded content without writing");
                Wait(page.CopyDecodedAsync());Check(textCopies==1&&copiedText==sample,"explicit copy returns exact decoded text");
                Wait(page.ScanAsync(()=>Task.FromResult<BitmapSource?>(null)));Check(page.Decoded.Text==sample,"cancel preserves previous decoded text");
                Wait(page.ScanAsync(ops.PasteImage));Layout("scan-error");
                Check(pasteCalls==1&&page.Decoded.Text==""&&!page.CopyTextButton.IsEnabled&&page.Status.Foreground==Parallel.Danger,"invalid image shows honest error, clears old decoded text");
                page.SetMode(false);page.Editor.Text=sample;
                Task pending=page.GenerateAsync();page.Editor.Text="new value";Wait(pending);
                Check(page.Preview.Source==null&&!page.CopyButton.IsEnabled,"late generation is discarded after editor change");
                page.SetMode(true);
                var slow=new TaskCompletionSource<BitmapSource?>();
                Task scanPending=page.ScanAsync(()=>slow.Task);page.SetMode(false);slow.SetResult(scanned);Wait(scanPending);
                Check(!page.Scanning&&!page.IsBusy&&page.Decoded.Text=="","late scan is discarded after switching mode");
                Check(page.GenerateButton.ActualWidth<=width&&page.Editor.ActualWidth<=width,"controls are bounded in final viewport");
            }
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(oldContext);}
    }
}
