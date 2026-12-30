using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Widgets;
using DataObject=System.Windows.DataObject;
using IDataObject=System.Windows.IDataObject;
using DragEventArgs=System.Windows.DragEventArgs;
using DragDropEffects=System.Windows.DragDropEffects;
using DragDropKeyStates=System.Windows.DragDropKeyStates;
using DragDrop=System.Windows.DragDrop;
using DataFormats=System.Windows.DataFormats;
using Point=System.Windows.Point;
using Border=System.Windows.Controls.Border;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelOcrInputBoundaryCheck
{
    // An injected WPF IDataObject representing an expired/broken OLE provider.
    // No OS clipboard, native drag, HWND or user-owned files are touched.
    sealed class Provider(BitmapSource image):IDataObject
    {
        internal bool FailPresence,FailRead;
        internal int PresenceChecks,Reads;
        static COMException Unavailable()=>new("Synthetic data provider unavailable",unchecked((int)0x800401D0));
        public object GetData(string format,bool autoConvert)
        {
            Reads++;
            if(FailRead)throw Unavailable();
            return format==DataFormats.Bitmap?image:null!;
        }
        public object GetData(string format)=>GetData(format,true);
        public object GetData(Type format)=>GetData(format.FullName!,true);
        public bool GetDataPresent(string format,bool autoConvert)
        {
            PresenceChecks++;
            if(FailPresence)throw Unavailable();
            return format==DataFormats.Bitmap;
        }
        public bool GetDataPresent(string format)=>GetDataPresent(format,true);
        public bool GetDataPresent(Type format)=>GetDataPresent(format.FullName!,true);
        public string[] GetFormats(bool autoConvert)=>[DataFormats.Bitmap];
        public string[] GetFormats()=>GetFormats(true);
        public void SetData(string format,object data,bool autoConvert)=>throw new NotSupportedException();
        public void SetData(string format,object data)=>throw new NotSupportedException();
        public void SetData(Type format,object data)=>throw new NotSupportedException();
        public void SetData(object data)=>throw new NotSupportedException();
    }

    static void Check(bool success,string label)
    { if(!success)throw new InvalidOperationException("OCR input boundary: "+label);Console.WriteLine("OK OCR input boundary "+label); }

    static DragEventArgs Drag(Provider provider,DependencyObject target,RoutedEvent routed)
    {
        // WPF's internal DragEventArgs constructor is used only for the
        // detached routed-event fixture; no DoDragDrop or native interop.
        var constructor=typeof(DragEventArgs).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single(c=>c.GetParameters().Length==5);
        var args=constructor.GetParameters().Select(p=>
            p.ParameterType==typeof(IDataObject)?(object)provider:
            p.ParameterType==typeof(DragDropKeyStates)?DragDropKeyStates.None:
            p.ParameterType==typeof(int)?0:
            p.ParameterType==typeof(DragDropEffects)?DragDropEffects.Copy:
            p.ParameterType==typeof(DependencyObject)?target:
            p.ParameterType==typeof(Point)?new Point(0,0):
            throw new InvalidOperationException("Unexpected DragEventArgs signature "+p.ParameterType)).ToArray();
        var result=(DragEventArgs)constructor.Invoke(args);result.RoutedEvent=routed;return result;
    }

    static void Idle()
    {
        var frame=new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }

    internal static void Run()
    {
        var oldContext=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            foreach(bool en in new[]{false,true})
            {
                var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,0,255},4);image.Freeze();
                int recognized=0,pasted=0,chosen=0,copied=0,loaded=0;
                var operations=new ParallelOcrOperations(
                    ()=>{chosen++;return Task.FromResult<BitmapSource?>(image);},
                    ()=>{pasted++;return Task.FromResult<BitmapSource?>(image);},
                    _=>{loaded++;return Task.FromResult(image);},
                    _=>Task.FromResult("Synthetic result "+(++recognized)),
                    _=>{copied++;return Task.CompletedTask;});
                var root=new Border();
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,6);
                var page=new ParallelImageReader(operations);root.Child=page;
                page.ReadAsync(operations.ChooseImage).GetAwaiter().GetResult();
                Check(page.State==ParallelImageReader.Stage.Result&&page.Result.Text=="Synthetic result 1","fixture prior result established");
                var preview=page.Preview.Source;
                bool Prior()=>page.State==ParallelImageReader.Stage.Result&&page.Result.Text=="Synthetic result 1"&&
                    ReferenceEquals(page.Preview.Source,preview)&&page.CopyButton.IsEnabled&&!page.IsBusy&&recognized==1&&pasted==0&&loaded==0&&copied==0;
                var deadPresence=new Provider(image){FailPresence=true};
                var over=Drag(deadPresence,page,DragDrop.DragOverEvent);
                page.RaiseEvent(over); // red: original handler lets COMException escape
                Check(over.Handled&&over.Effects==DragDropEffects.None&&deadPresence.PresenceChecks>0&&deadPresence.Reads==0&&Prior(),
                    "failing drag format probe declines without crashing or mutating previous OCR result");

                var brokenDropProbe=new Provider(image){FailPresence=true};
                var rejectedDrop=Drag(brokenDropProbe,page,DragDrop.DropEvent);
                page.RaiseEvent(rejectedDrop);Idle();
                Check(rejectedDrop.Handled&&rejectedDrop.Effects==DragDropEffects.None&&brokenDropProbe.Reads==0&&Prior(),
                    "failing drop format probe does not request data or replace result");

                var deadRead=new Provider(image){FailRead=true};
                var drop=Drag(deadRead,page,DragDrop.DropEvent);
                page.RaiseEvent(drop);Idle();
                Check(drop.Handled&&drop.Effects==DragDropEffects.None&&deadRead.Reads==1&&Prior()&&page.Status.Foreground==Parallel.Danger,
                    "failing drop data read preserves result, reports error and starts no second OCR");

                var brokenPaste=new Provider(image);
                var paste=new DataObjectPastingEventArgs(brokenPaste,false,DataFormats.Bitmap){RoutedEvent=DataObject.PastingEvent};
                brokenPaste.FailPresence=true;
                page.RaiseEvent(paste);Idle();
                Check(paste.CommandCancelled&&brokenPaste.PresenceChecks>0&&Prior()&&page.Status.Foreground==Parallel.Danger,
                    "failing pasted IDataObject cancels native command and preserves previous result");

                var good=new Provider(image);
                var goodOver=Drag(good,page,DragDrop.DragOverEvent);page.RaiseEvent(goodOver);
                Check(goodOver.Handled&&goodOver.Effects==DragDropEffects.Copy&&recognized==1,"recovered format probe permits genuine drop but never reads image");
                var goodDrop=Drag(good,page,DragDrop.DropEvent);page.RaiseEvent(goodDrop);Idle();
                Check(goodDrop.Handled&&page.State==ParallelImageReader.Stage.Result&&page.Result.Text=="Synthetic result 2"&&
                    recognized==2&&good.Reads==1&&!page.IsBusy&&pasted==0&&chosen==1&&loaded==0&&copied==0,
                    "recovered provider recognizes exactly one image after failed admission");
                var validPaste=new DataObjectPastingEventArgs(new Provider(image),false,DataFormats.Bitmap){RoutedEvent=DataObject.PastingEvent};
                page.RaiseEvent(validPaste);Idle();
                Check(validPaste.CommandCancelled&&page.State==ParallelImageReader.Stage.Result&&page.Result.Text=="Synthetic result 3"&&
                    recognized==3&&pasted==1&&!page.IsBusy&&chosen==1&&loaded==0&&copied==0,
                    "valid Paste after provider failure runs exactly one recognition");
                root.Child=null;
                Check(System.Windows.PresentationSource.FromVisual(page)==null,"no actual window or clipboard used");
            }
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(oldContext);}
    }
}
