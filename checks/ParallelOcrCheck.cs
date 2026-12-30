using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelOcrCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel OCR: "+label);
        Console.WriteLine("OK Parallel OCR "+label);
    }

    static void Wait(Task task)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&watch.Elapsed<TimeSpan.FromSeconds(10))
        {
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(1);
        }
        if(!task.IsCompleted)throw new TimeoutException("Parallel OCR fixture timed out.");
        task.GetAwaiter().GetResult();
    }

    static BitmapSource Sample(bool english)
    {
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Gainsboro,null,new Rect(0,0,320,200));
            var family=new Typeface("Segoe UI");
            string words=english?"Meeting note\nReview the outline on Friday.\nBring a copy of the agenda.":"Заметка о встрече\nПроверить план в пятницу.\nПринести копию повестки.";
            dc.DrawText(new FormattedText(words,CultureInfo.GetCultureInfo(english?"en-US":"ru-RU"),System.Windows.FlowDirection.LeftToRight,family,15,Brushes.Black,1),new Point(15,15));
        }
        var rendered=new RenderTargetBitmap(320,200,96,96,PixelFormats.Pbgra32);rendered.Render(visual);rendered.Freeze();
        return rendered;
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
                string text=english?"Meeting note\nReview the outline on Friday.\nBring a copy of the agenda.":"Заметка о встрече\nПроверить план в пятницу.\nПринести копию повестки.";
                BitmapSource image=Sample(english);
                int chooseCalls=0,pasteCalls=0,recognizeCalls=0,copyCalls=0;
                string? copied=null;BitmapSource? recognizedInput=null;
                Func<BitmapSource,Task<string>> recognize=_=>Task.FromResult(text);
                var ops=new ParallelOcrOperations(
                    ()=>{chooseCalls++;return Task.FromResult<BitmapSource?>(image);},
                    ()=>{pasteCalls++;return Task.FromResult<BitmapSource?>(image);},
                    _=>Task.FromResult(image),
                    input=>{recognizeCalls++;recognizedInput=input;return recognize(input);},
                    value=>{copyCalls++;copied=value;return Task.CompletedTask;});
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                var frame=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
                using var toolbox=new Toolbox{ParallelPresentation=true};
                ParallelImageReader? view=null;toolbox.Opened+=(_,content)=>view=content as ParallelImageReader;
                toolbox.ShowImageTool(ops);
                var page=view??throw new InvalidOperationException("Parallel OCR route did not create its native page.");
                root.Child=page;
                double width=narrow?306:600,height=narrow?320:240;
                void Layout(string phase)
                {
                    VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                    frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                    frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                    if(Directory.Exists("artifacts"))
                    {
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                        bitmap.Render(frame);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create($"artifacts/parallel-ocr-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                    }
                }
                Layout("idle");
                Check(page.State==ParallelImageReader.Stage.Idle&&page.Preview.Source==null&&page.ChooseButton.IsEnabled&&page.PasteButton.IsEnabled&&chooseCalls==0&&pasteCalls==0,"idle page never reads real images or clipboard");
                Check(AutomationProperties.GetName(page.ChooseButton)==(english?"Choose image":"Выбрать файл")&&AutomationProperties.GetName(page.Result)==(english?"Recognized text":"Распознанный текст"),"accessible correctly localized chooser and output labels");
                var pending=new TaskCompletionSource<string>();
                recognize=_=>pending.Task;
                Task reading=page.ReadAsync(ops.ChooseImage);Layout("reading");
                Check(chooseCalls==1&&recognizeCalls==1&&page.State==ParallelImageReader.Stage.Recognizing&&page.Preview.Source!=null&&page.IsBusy&&!page.CopyButton.IsEnabled,"real pending OCR uses actual image and disables copying");
                Check(recognizedInput is {IsFrozen:true}&&recognizedInput.Format==PixelFormats.Bgra32,"native recognizer input normalized and frozen");
                pending.SetResult(text);Wait(reading);Layout("result");
                Check(page.State==ParallelImageReader.Stage.Result&&page.Result.Text==text&&page.CopyButton.IsEnabled&&copyCalls==0,"real returned OCR text is visible and never automatically copied");
                Check(page.Result.ActualWidth>0&&page.Result.ActualWidth<=width&&page.ChooseButton.ActualWidth<=width,"result and actions fit viewport");
                Wait(page.CopyAsync());Check(copyCalls==1&&copied==text,"explicit copy uses exact OCR result");
                Wait(page.ReadAsync(()=>Task.FromResult<BitmapSource?>(null)));Check(page.State==ParallelImageReader.Stage.Result&&page.Result.Text==text&&recognizeCalls==1,"cancelled chooser preserves previous result");
                recognize=_=>Task.FromResult("");Wait(page.ReadAsync(ops.PasteImage));Layout("no-text");
                Check(pasteCalls==1&&page.State==ParallelImageReader.Stage.NoText&&!page.CopyButton.IsEnabled&&page.Result.Text=="","no text is honest, prior copy unavailable");
                recognize=_=>Task.FromException<string>(new InvalidDataException("fixture"));
                Wait(page.ReadAsync(ops.ChooseImage));Layout("recognizer-error");
                Check(page.State==ParallelImageReader.Stage.Error&&page.Preview.Source!=null&&page.Status.Foreground==Parallel.Danger&&!page.CopyButton.IsEnabled,"real OCR failure keeps selected image for context without stale text");
                Wait(page.ReadAsync(()=>Task.FromException<BitmapSource?>(new InvalidDataException("fixture-format"))));Layout("format-error");
                Check(page.State==ParallelImageReader.Stage.Error&&page.Preview.Source==null&&page.Status.Foreground==Parallel.Danger&&!page.CopyButton.IsEnabled,"unsupported format shows error without fabricated preview");
                pending=new TaskCompletionSource<string>();recognize=_=>pending.Task;
                reading=page.ReadAsync(ops.ChooseImage);root.Child=null;pending.SetResult(text);Wait(reading);
                Check(page.Result.Text==""&&!page.IsBusy&&copyCalls==1,"closed view discards late OCR transcript and no clipboard action");
            }
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(oldContext);}
        ParallelPinnedOcrCheck.Run();
        ParallelOcrInputBoundaryCheck.Run();
    }
}
