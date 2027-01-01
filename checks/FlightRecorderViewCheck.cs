using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Widgets;
using R=WinNotch.Integration.FlightRecorderTimeline;
using Border=System.Windows.Controls.Border;
using Size=System.Windows.Size;
using Rect=System.Windows.Rect;

internal static class FlightRecorderViewCheck
{
    static int checks;
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException("Flight recorder view: "+label);checks++;Console.WriteLine("OK "+label);}
    sealed class Fake:IFlightRecorderViewOwner,IDisposable
    {
        readonly R ring=new();R.Generation? gen;long now;long revision;
        public FlightRecorderViewState State=>new(revision,ring.Inspect(now));
        public event Action<FlightRecorderViewState>? Changed;
        internal readonly List<(long Revision,FlightRecorderViewAction Action)> Calls=[];
        public Task RequestAsync(long expectedRevision,FlightRecorderViewAction action)
        {
            if(expectedRevision!=revision)throw new InvalidOperationException("stale synthetic state");Calls.Add((expectedRevision,action));
            switch(action){case FlightRecorderViewAction.Arm:gen=ring.Arm(now);break;case FlightRecorderViewAction.MarkIncident:ring.MarkIncident(gen,now);break;
                case FlightRecorderViewAction.Freeze:ring.Freeze(gen,now);gen=null;break;case FlightRecorderViewAction.Clear:ring.Clear();gen=null;break;}
            Revision();return Task.CompletedTask;
        }
        internal void Revision(){revision++;Changed?.Invoke(State);}
        internal void Sample(long time,double? cpu,double? gpu,double? ram){now=time;ring.Record(gen,now,new(cpu,gpu,ram));Revision();}
        internal void Event(long time,R.EventKind kind){now=time;ring.Mark(gen,now,kind);Revision();}
        internal void PrivacyClear(){ring.Clear();gen=null;Revision();}
        internal void Time(long time){now=time;Revision();}
        public void Dispose()=>ring.Dispose();
    }
    sealed class NonCooperativeExportOwner:IFlightRecorderExportViewOwner
    {
        internal readonly R.Snapshot Frozen=new(R.Mode.Frozen,1000,[new R.Point(1000,100,200,300,false)],[]);
        public FlightRecorderViewState State{get;private set;}
        public event Action<FlightRecorderViewState>? Changed;
        internal int Calls,Closes;internal System.Threading.CancellationToken Token;
        internal TaskCompletionSource<FlightRecorderExportViewReceipt?>? Pending;
        internal NonCooperativeExportOwner()=>State=new(1,Frozen,false,new object());
        internal void Publish(FlightRecorderViewState state){State=state;Changed?.Invoke(state);}
        public Task RequestAsync(long expectedRevision,FlightRecorderViewAction action)=>Task.CompletedTask;
        public Task<FlightRecorderExportViewReceipt?> RequestFrozenExportAsync(long expectedRevision,object exactPermission,System.Threading.CancellationToken cancel)
        {Calls++;Token=cancel;Pending=new();return Pending.Task;}
        public void CloseExportView()=>Closes++;
    }
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void Layout(Border root,double width,double dpi)
    {VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));root.InvalidateMeasure();root.Measure(new Size(width,double.PositiveInfinity));root.Arrange(new Rect(0,0,width,Math.Max(220,root.DesiredSize.Height)));root.UpdateLayout();Pump();root.UpdateLayout();}
    static void Frame(Border root,string name,double dpi)
    {
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);bitmap.Render(root);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output=System.IO.File.Create(System.IO.Path.Combine("artifacts",name+".png"));encoder.Save(output);
    }
    static void Click(System.Windows.Controls.Button b){Check(b.IsEnabled&&b.Focusable,"explicit reachable keyboard control");b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,b));Pump();}
    static void RunOne(bool en,double dpi,double width)
    {
        string tag=(en?"EN":"RU")+" "+dpi;string file="flight-recorder-"+(en?"en":"ru")+"-"+(int)(dpi*100);
        var root=new Border{Background=System.Windows.Media.Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,3);
        using var fake=new Fake();using var view=new ParallelFlightRecorderPage(fake);root.Child=view;Layout(root,width,dpi);Frame(root,file+"-off",dpi);
        Check(view.Arm.IsEnabled&&view.HistoryCard.Visibility==Visibility.Collapsed&&fake.Calls.Count==0&&view.Arm.Template!=null,tag+" default off and no passive sampler/command");
        fake.Revision();Check(!view.RequestAsync(FlightRecorderViewAction.Arm).GetAwaiter().GetResult(),tag+" stale arm cannot create new recording");Pump();
        Click(view.Arm);Check(fake.State.History.State==R.Mode.Armed&&fake.Calls.Count==1&&view.Mark.IsEnabled&&view.Freeze.IsEnabled,tag+" explicit opt-in arms synthetic ring only");
        for(int i=0;i<60;i++)
        {
            if(i is 21 or 22 or 23 or 24)continue;
            double cpu=i is >=37 and <=42?96:18+((i*17)%19);double? gpu=i is >=13 and <=16?null:30+((i*7)%23);double ram=47+Math.Sin(i/5d)*4;
            if(i==32)cpu=0;
            fake.Sample(i*1000,cpu,gpu,ram);
            if(i==17)fake.Event(i*1000,R.EventKind.DisplayChanged);
            if(i==35)fake.Event(i*1000,R.EventKind.ScreenRecordingStarted);
            if(i==40){Pump();Click(view.Mark);}
            if(i==48)fake.Event(i*1000,R.EventKind.ScreenRecordingStopped);
        }
        Pump();Layout(root,width,dpi);Frame(root,file+"-armed",dpi);var hist=fake.State.History;
        int expectedSegments=0,expectedDots=0;
        for(int lane=0;lane<3;lane++)
        {
            R.Point? prev=null;
            foreach(var p in hist.Points)
            {
                ushort? v=lane switch{0=>p.CpuPermille,1=>p.GpuPermille,_=>p.RamPermille};if(v==null){prev=null;continue;}
                if(prev is {} previous&&!p.GapBefore&&p.ElapsedMs-previous.ElapsedMs<=2000)expectedSegments++;else expectedDots++;
                prev=p;
            }
        }
        Check(view.Chart.Segments==expectedSegments&&view.Chart.SampleDots==expectedDots&&view.Chart.IncidentVisible&&view.Chart.EventTicks==4,tag+" exact observed samples, explicit gaps/nulls, three lanes and four sparse ticks");
        Check(hist.Points.Any(p=>p.CpuPermille==0)&&hist.Points.Any(p=>p.GpuPermille==null),tag+" true zero visibly distinct from unavailable reading");
        Check(view.IncidentText.Text.Contains(en?"Incident marked":"Проблема отмечена")&&view.IncidentText.Text.Contains(en?"19 s":"19 с")&&view.IncidentReadings.Text.Contains("CPU 96%")&&view.EventRows.Children.Count==4,tag+" retrospective incident relative time and event list");
        Click(view.Freeze);var frozen=fake.State.History;fake.Time(200_000);Pump();Layout(root,width,dpi);Frame(root,file+"-frozen",dpi);
        Check(frozen.AsOfMs==fake.State.History.AsOfMs&&view.Chart.EventTicks==4&&view.Arm.IsEnabled&&!view.Mark.IsEnabled&&view.ExportFrozen.Visibility==Visibility.Collapsed,tag+" frozen horizon unchanged, no more incident marks");
        Click(view.Arm);Check(view.Confirm.IsEnabled&&fake.Calls.Count(c=>c.Action==FlightRecorderViewAction.Arm)==1,tag+" new arm cannot silently discard frozen history");
        Click(view.Cancel);Check(frozen.Points.SequenceEqual(fake.State.History.Points),tag+" cancel replacement preserves ring");
        Click(view.Clear);fake.Revision();Check(!view.RequestAsync(FlightRecorderViewAction.Clear,true).GetAwaiter().GetResult(),tag+" stale confirmation cannot clear replacement revision");Pump();
        Click(view.Clear);Click(view.Confirm);Check(fake.State.History.State==R.Mode.Disabled&&view.Chart.Segments==0&&view.EventRows.Children.Count==1&&view.HistoryCard.Visibility==Visibility.Collapsed,tag+" explicit clear disables and removes plot/event history");
        Click(view.Arm);fake.Sample(201_000,20,30,40);Pump();Layout(root,width,dpi);Frame(root,file+"-fresh",dpi);Check(view.Chart.SampleDots==3&&!view.Chart.IncidentVisible,tag+" fresh generation cannot inherit old plot or incident");
        fake.PrivacyClear();Pump();Layout(root,width,dpi);Check(view.HistoryCard.Visibility==Visibility.Collapsed&&view.Chart.Segments==0&&view.Chart.SampleDots==0&&view.Chart.EventTicks==0&&!view.Chart.IncidentVisible,tag+" external privacy clear retires detached render");
        Check(System.Windows.PresentationSource.FromVisual(view)==null&&view.ActualWidth<=width+1,tag+" no physical window/input, layout fits");
    }
    static void WaitFor(Func<bool> done)
    {
        var deadline=DateTime.UtcNow.AddSeconds(5);while(!done()&&DateTime.UtcNow<deadline){Pump();System.Threading.Thread.Sleep(1);}
        if(!done())throw new TimeoutException("synthetic export did not drain");
    }
    static void StaleExportReceipt()
    {
        var owner=new NonCooperativeExportOwner();using var view=new ParallelFlightRecorderPage(owner);
        var stale=owner.State;owner.Publish(stale with{FrozenExportPermission=new object()});
        Check(!view.RequestFrozenExportAsync().GetAwaiter().GetResult()&&owner.Calls==0,"equal revision but different opaque permission cannot submit stale export");Pump();
        var exact=owner.State;var blocked=view.RequestFrozenExportAsync();Check(owner.Calls==1&&!view.ExportFrozen.IsEnabled,"export awaiting owner disables duplicate button");
        using var cancelEntered=new System.Threading.ManualResetEventSlim();using var releaseCancel=new System.Threading.ManualResetEventSlim();
        using var callback=owner.Token.Register(()=>{cancelEntered.Set();releaseCancel.Wait(TimeSpan.FromSeconds(5));});
        owner.Publish(new(exact.Revision+1,owner.Frozen,true,new object())); // malformed blocked projection must not retain old metrics or permission
        WaitFor(()=>cancelEntered.IsSet);Check(!releaseCancel.IsSet&&view.HistoryCard.Visibility==Visibility.Collapsed,"privacy retirement returns while arbitrary owner cancellation callback remains blocked off dispatcher");
        Check(owner.Token.IsCancellationRequested&&view.HistoryCard.Visibility==Visibility.Collapsed&&view.ExportFrozen.Visibility==Visibility.Collapsed&&view.ExportNotice.Text.Length==0,"privacy cancellation immediately clears export and malformed history");
        owner.Pending!.SetResult(new(exact.Revision,exact.FrozenExportPermission!,99));Pump();
        Check(!blocked.IsCompleted,"new export remains unavailable until retired cancellation drains");releaseCancel.Set();WaitFor(()=>blocked.IsCompleted);
        Check(blocked.IsCompleted&&!blocked.GetAwaiter().GetResult()&&view.ExportNotice.Text.Length==0,"non-cooperative owner stale success receipt never becomes UI success after privacy retirement");
        owner.Publish(new(exact.Revision+2,owner.Frozen,false,new object()));Pump();var next=owner.State;
        var leaving=view.RequestFrozenExportAsync();Check(owner.Calls==2,"new explicit owner grant permits another request");view.Dispose();
        Check(owner.Token.IsCancellationRequested&&owner.Closes==1,"disposing route cancels and closes exact export session");
        owner.Pending!.SetResult(new(next.Revision,next.FrozenExportPermission!,100));WaitFor(()=>leaving.IsCompleted);
        Check(leaving.IsCompleted&&!leaving.GetAwaiter().GetResult()&&view.ExportNotice.Text.Length==0&&view.IsRetired,"late success after route disposal is discarded even if owner ignores cancellation");
    }
    static void QueuedPrivacyRetirement()
    {
        var owner=new NonCooperativeExportOwner();using var view=new ParallelFlightRecorderPage(owner);
        bool retired=false;view.SectionHeightChanged+=()=>{if(view.HistoryCard.Visibility==Visibility.Collapsed&&view.ModeText.Text.Contains(Ui.Pick("до разблокировки","for privacy")))retired=true;};
        var original=owner.State;Task.Run(()=>{owner.Publish(new(original.Revision+1,owner.Frozen,true,null));owner.Publish(new(original.Revision+2,new R.Snapshot(R.Mode.Disabled,0,[],[]),false,null));}).GetAwaiter().GetResult();
        Pump();Check(retired&&view.HistoryCard.Visibility==Visibility.Collapsed&&view.Arm.IsEnabled,"queued lock always retires old plot before later unlock, which remains explicitly off");
    }
    internal static void Run(){QueuedPrivacyRetirement();StaleExportReceipt();RunOne(true,1,440);RunOne(false,1.25,346);RunOne(true,1.5,300);Console.WriteLine("Flight Recorder view: "+checks+" checks passed");}
}
