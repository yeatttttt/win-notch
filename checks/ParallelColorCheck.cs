using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelColorCheck
{
    sealed class SampleSession:IColorPickerSession
    {
        public event Action<BitmapSource,string>? Preview;
        public event Action<string>? Picked;
        public event Action? Cancelled;
        public Func<Point,bool>? Inside{set{}}
        internal int Starts,Stops;
        internal bool CanStart=true;
        internal bool Active;
        public bool Start(){Starts++;return Active=CanStart;}
        public void Stop(){Stops++;Active=false;}
        public void Dispose()=>Stop();
        internal void Show(BitmapSource image,string hex)=>Preview?.Invoke(image,hex);
        internal void Pick(string hex){Active=false;Picked?.Invoke(hex);}
        internal void Cancel(){Active=false;Cancelled?.Invoke();}
    }

    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel Color: "+label);
        Console.WriteLine("OK Parallel Color "+label);
    }

    static BitmapSource Pixels(Color center)
    {
        var colors=new[]{Color.FromRgb(10,132,255),Color.FromRgb(152,219,176),Color.FromRgb(230,232,240),Color.FromRgb(156,185,255)};
        byte[] bytes=new byte[13*13*4];
        for(int y=0;y<13;y++)for(int x=0;x<13;x++)
        {
            Color c=x==6&&y==6?center:colors[(x*3+y*2)%colors.Length];
            int i=(y*13+x)*4;bytes[i]=c.B;bytes[i+1]=c.G;bytes[i+2]=c.R;bytes[i+3]=255;
        }
        var image=BitmapSource.Create(13,13,96,96,PixelFormats.Bgra32,null,bytes,52);image.Freeze();return image;
    }

    internal static void Run()
    {
        foreach(bool english in new[]{false,true})
        foreach(bool narrow in new[]{false,true})
        foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
            var frame=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
            var session=new SampleSession();
            int copies=0,notices=0;string? copied=null;
            using var page=new PickerPreview(true,session,value=>{copies++;copied=value;return Task.CompletedTask;});
            page.Finished+=_=>notices++;
            root.Child=page;
            double width=narrow?306:432,height=narrow?300:235;
            var bitmap=Pixels(Color.FromRgb(156,185,255));
            void Layout(string phase)
            {
                VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                if(Directory.Exists("artifacts"))
                {
                    var screen=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                    screen.Render(frame);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(screen));
                    using var output=File.Create($"artifacts/parallel-color-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                }
            }
            Layout("idle");
            Check(session.Starts==0&&page.State==PickerPreview.Stage.Idle&&page.SelectedHex==null&&page.Preview.Source==null,"detached constructor never samples screen");
            Check(ReferenceEquals(page.PrimaryButton.Background,Parallel.Ink)&&page.PrimaryButton.Foreground==Brushes.Black&&
                page.PrimaryButton.BorderBrush==Brushes.Transparent&&page.PrimaryButton.FocusVisualStyle!=null&&
                new[]{ControlSurfaceConverter.StateBrush(page.PrimaryButton.Background,true,false,true),ControlSurfaceConverter.StateBrush(page.PrimaryButton.Background,true,true,true)}
                    .All(brush=>brush is SolidColorBrush solid&&solid.Color.R>190),"Choose is visibly primary with high contrast on hover/press and keyboard focus");
            double idleActionHeight=page.PrimaryButton.ActualHeight;
            page.PrimaryButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));Layout("waiting");
            Check(ReferenceEquals(page.PrimaryButton.Background,Parallel.Fill)&&ReferenceEquals(page.PrimaryButton.Foreground,Parallel.Ink)&&
                Math.Abs(page.PrimaryButton.ActualHeight-idleActionHeight)*dpi<=1.01&&page.PrimaryButton.MinHeight==27,"explicit Choose starts injected session and becomes neutral Cancel retains same nominal height (within one physical pixel rounding)");
            Check(session.Starts==1&&session.Active&&page.State==PickerPreview.Stage.Picking&&page.Hex.Text.Contains('—'),"explicit begin starts only injected picker, no fabricated pixel");
            session.Show(bitmap,"#9CB9FF");Layout("picking");
            Check(page.Preview.Source==bitmap&&page.Hex.Text=="#9CB9FF"&&page.Rgb.Text=="RGB  156 185 255"&&page.SelectedHex==null&&copies==0,"live projection uses actual sample and no unselected copy");
            Check(AutomationProperties.GetName(page.PrimaryButton)==(english?"Cancel":"Отмена"),"cancel is correctly localized and accessible");
            page.CopySelectedAsync().GetAwaiter().GetResult();Check(copies==0,"no clipboard action before selection");
            session.Pick("#9CB9FF");Layout("selected");
            Check(page.State==PickerPreview.Stage.Selected&&page.SelectedHex=="#9CB9FF"&&copies==0&&page.Preview.Source==bitmap,"actual final same-color selection retains labeled last preview without automatic copy");
            double beforeCopy=page.ActualHeight;var beforeAction=page.PrimaryButton.TranslatePoint(new Point(),root);
            page.CopySelectedAsync().GetAwaiter().GetResult();Layout("copied");
            Check(copies==1&&copied=="#9CB9FF"&&notices==1,"explicit copy sends exact selected HEX and notification only after success");
            Check(Math.Abs(beforeCopy-page.ActualHeight)<.1&&beforeAction==page.PrimaryButton.TranslatePoint(new Point(),root),
                "HEX copy feedback does not change page height or move primary action");
            page.BeginSelection();session.Show(bitmap,"#9CB9FF");
            session.Pick("#102030");Layout("changed");
            Check(page.Hex.Text=="#102030"&&page.Rgb.Text=="RGB  16 32 48"&&page.Preview.Source==null&&page.SelectedHex=="#102030","changed final pixel uses exact selection and hides stale zoom");
            page.BeginSelection();session.Show(bitmap,"#9CB9FF");page.CancelSelection();Layout("cancelled");
            Check(page.State==PickerPreview.Stage.Cancelled&&page.SelectedHex==null&&!session.Active&&session.Stops>0,"visible cancellation stops sampling and clears selected state");
            Check(ReferenceEquals(page.PrimaryButton.Background,Parallel.Ink)&&page.PrimaryButton.Foreground==Brushes.Black,"cancelled state restores discoverable Choose");
            page.CopySelectedAsync().GetAwaiter().GetResult();Check(copies==1&&notices==1,"cancelled last preview never copies");
            page.BeginSelection();session.Cancel();
            Check(page.State==PickerPreview.Stage.Cancelled&&!session.Active,"external Escape/timeout cancellation uses same state");
            session.CanStart=false;page.BeginSelection();Layout("unavailable");
            Check(page.State==PickerPreview.Stage.Unavailable&&page.SelectedHex==null&&page.Preview.Source==null,"failed native start honest, no fabricated sample");
            Check(ReferenceEquals(page.PrimaryButton.Background,Parallel.Ink)&&page.PrimaryButton.Foreground==Brushes.Black,"unavailable state restores discoverable retry action");
            Check(page.PrimaryButton.ActualWidth>0&&page.PrimaryButton.ActualWidth<=width&&page.Hex.ActualWidth<=width,"controls bounded at actual width");
            page.Dispose();int stop=session.Stops;session.Show(bitmap,"#9CB9FF");session.Pick("#9CB9FF");
            Check(session.Stops==stop&&page.SelectedHex==null&&copies==1,"disposed session cannot publish late sample or write clipboard");
            var pinnedSession=new SampleSession();
            using var pinned=new PickerPreview(true,pinnedSession,_=>Task.CompletedTask,autoBegin:false);
            root.Child=pinned;pinned.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Check(pinnedSession.Starts==0&&pinned.State==PickerPreview.Stage.Idle,"mounted pinned color tool never automatically samples desktop");
            pinned.BeginSelection();Check(pinnedSession.Starts==1,"explicit pinned Pick starts only injected picker");
        }
    }
}
