using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Voice;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Stage=WinNotch.Voice.VoiceNote.DictationVisualStage;

internal static class DictationNavigationCheck
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Dictation navigation: "+label);
        checks++;Console.WriteLine("OK Dictation navigation "+label);
    }
    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));
        var dispatcher=Dispatcher.CurrentDispatcher;
        var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);
        bounded.GetAwaiter().GetResult();
    }
    static FieldInfo VoiceField(string name)=>typeof(VoiceNote).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!;
    static FieldInfo SessionField(string name)=>typeof(DictationSession).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!;
    static CancellationTokenSource Lifetime(VoiceNote page)=>(CancellationTokenSource)VoiceField("lifetime").GetValue(page)!;
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static bool Shown(DependencyObject node)
    {
        for(DependencyObject? n=node;n!=null;n=VisualTreeHelper.GetParent(n))
            if(n is UIElement element&&element.Visibility!=Visibility.Visible)return false;
        return true;
    }

    // Install a genuine synthetic session reservation, but never construct
    // VoiceCaptureRun, start a model, access a vault, or open a microphone.
    static Guid Own(VoiceNote page,DictationSession session,bool recording)
    {
        var id=session.Begin()!.Value;
        VoiceField("recordingToken").SetValue(page,id);
        VoiceField("ready").SetValue(page,true);VoiceField("busy").SetValue(page,true);
        if(recording){Check(session.Recording(id),"synthetic own session transitions on exact id");page.PresentStage(Stage.Recording);page.Record.IsEnabled=true;}
        else {page.Status.Text=Ui.Pick("Подготовка TinyASR…","Preparing TinyASR…");page.PresentStage(Stage.Preparing);}
        return id;
    }

    internal static void Run()
    {
        checks=0;
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            foreach(bool english in new[]{false,true})
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                var frame=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
                double width=narrow?306:440,height=narrow?350:310;
                void Layout(VoiceNote page,string phase,bool capture=true)
                {
                    if(root.Child!=page)root.Child=page;
                    VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                    frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                    frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                    if(capture&&Directory.Exists("artifacts"))
                    {
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                        bitmap.Render(frame);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create($"artifacts/dictation-navigation-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                    }
                }
                string text=english?"A genuine synthetic provisional transcript that must not be lost.":
                    "Настоящий синтетический промежуточный текст, который нельзя терять.";
                var session=new DictationSession();using(var page=new VoiceNote(session,true))
                {
                    Guid own=Own(page,session,true);page.PresentTranscript(text);page.PresentElapsed(TimeSpan.FromSeconds(17));
                    int resumed=0,abandoned=0,otherResumed=0,otherAbandoned=0;
                    Check(page.BlocksImplicitClose,"actual owned active session blocks automatic collapse/workspace teardown");
                    Check(!page.TryLeaveForNavigation(()=>resumed++,()=>abandoned++)&&page.CloseConfirmationOpen&&
                        session.Current.State==DictationSession.Phase.Recording&&page.Result.Text==text&&!Lifetime(page).IsCancellationRequested,
                        "normal navigation request opens explicit confirmation instead of aborting or clearing partial");
                    Layout(page,"recording-confirm");
                    Check(page.Record.IsEnabled&&Shown(page.Record)&&page.ElapsedText!.Text=="00:17"&&Shown(page.StayRecordingButton!)&&Shown(page.DiscardRecordingButton!)&&
                        AutomationProperties.GetName(page.StayRecordingButton!)==(english?"Keep dictation open":"Остаться в диктовке"),
                        "real Stop remains accessible while confirmation offers safe Stay and explicit discard");
                    var stay=page.StayRecordingButton!;var discard=page.DiscardRecordingButton!;
                    var a=stay.TranslatePoint(new Point(),root);var b=discard.TranslatePoint(new Point(),root);
                    Check(stay.ActualWidth>=40&&discard.ActualWidth>=80&&a.X>=0&&b.X>=0&&
                        a.X+stay.ActualWidth<=width&&b.X+discard.ActualWidth<=width&&
                        a.Y+stay.ActualHeight<=height&&b.Y+discard.ActualHeight<=height,
                        "confirmation actions fit real RU/EN narrow/wide at every DPI");
                    Check(!page.TryLeaveForNavigation(()=>otherResumed++,()=>otherAbandoned++)&&otherAbandoned==1&&
                        resumed==0&&abandoned==0&&page.CloseConfirmationOpen,
                        "second request cannot replace the first; abandoned constructed view is disposed immediately");
                    Click(stay);
                    Check(!page.CloseConfirmationOpen&&abandoned==1&&resumed==0&&otherResumed==0&&
                        session.Current.Id==own&&session.Current.State==DictationSession.Phase.Recording&&page.Result.Text==text&&
                        !Lifetime(page).IsCancellationRequested&&page.BlocksImplicitClose,
                        "Stay preserves exact live draft, session, elapsed state, and abandons the original route once");
                    Check(!page.TryLeaveForNavigation(()=>resumed++,()=>abandoned++),"new deliberate navigation opens fresh confirmation");
                    var cleanup=new TaskCompletionSource<ObsidianNotes.Destination>(TaskCreationOptions.RunContinuationsAsynchronously);
                    // The existing preparation task is a synthetic cleanup
                    // barrier. No native run object is instantiated.
                    VoiceField("preparingDestination").SetValue(page,cleanup.Task);
                    var cancel=page.ConfirmCloseCancellationAsync();Layout(page,"cancelling");
                    Check(session.Current.State==DictationSession.Phase.Cancelling&&page.BlocksImplicitClose&&!page.CloseConfirmationOpen&&
                        Lifetime(page).IsCancellationRequested&&!cancel.IsCompleted&&resumed==0&&page.Result.Text==text&&
                        page.PresentationStage==Stage.Cancelling&&page.ProgressTrack?.Visibility==Visibility.Visible&&!Shown(page.Record),
                        "confirmed discard starts existing cleanup, preserves preview until settled and never claims recording or saving");
                    Check(!page.TryLeaveForNavigation(()=>otherResumed++,()=>otherAbandoned++)&&otherAbandoned==2&&resumed==0,
                        "navigation and automatic teardown blocked until cleanup authoritative");
                    Await(page.ConfirmCloseCancellationAsync());
                    Check(resumed==0&&session.Current.State==DictationSession.Phase.Cancelling,"duplicate confirmation does not resume twice");
                    cleanup.SetResult(default);Await(cancel);Layout(page,"cancelled");
                    Check(session.Current.State==DictationSession.Phase.Idle&&resumed==1&&abandoned==1&&otherResumed==0&&
                        !page.BlocksImplicitClose&&page.PresentationStage==Stage.Cancelled&&page.Result.Text==""&&!Shown(page.Record),
                        "only authoritative cleanup resumes original action exactly once; explicit abort alone clears provisional text");
                    Check(page.TryLeaveForNavigation(()=>otherResumed++,()=>otherAbandoned++)&&otherResumed==0&&otherAbandoned==2,
                        "after confirmed cleanup ordinary navigation is safe and caller owns immediate action");
                    root.Child=null;
                }

                var preparingSession=new DictationSession();using(var page=new VoiceNote(preparingSession,true))
                {
                    Guid id=Own(page,preparingSession,false);
                    int resumed=0,abandoned=0;
                    Check(page.BlocksImplicitClose&&!page.TryLeaveForNavigation(()=>resumed++,()=>abandoned++)&&page.CloseConfirmationOpen,
                        "own asynchronous preparation is guarded before native capture exists");
                    Layout(page,"preparing-confirm");
                    Check(Shown(page.StayRecordingButton!)&&Shown(page.DiscardRecordingButton!)&&
                        !Shown(page.Record)&&!Lifetime(page).IsCancellationRequested&&preparingSession.Current.Id==id,
                        "preparation confirmation exposes Stay/cancel without fake Stop");
                    page.CancelCloseConfirmation();
                    Check(!page.CloseConfirmationOpen&&abandoned==1&&preparingSession.Current.State==DictationSession.Phase.Preparing&&
                        !Lifetime(page).IsCancellationRequested,"Escape/outside cancellation helper leaves preparation unmodified");
                    Check(!page.TryLeaveForNavigation(()=>resumed++,()=>abandoned++),"next deliberate preparation close opens confirmation again");
                    var lookup=new TaskCompletionSource<ObsidianNotes.Destination>(TaskCreationOptions.RunContinuationsAsynchronously);
                    VoiceField("preparingDestination").SetValue(page,lookup.Task);
                    var cancel=page.ConfirmCloseCancellationAsync();
                    Check(Lifetime(page).IsCancellationRequested&&preparingSession.Current.State==DictationSession.Phase.Cancelling&&
                        !cancel.IsCompleted&&resumed==0&&page.BlocksImplicitClose,
                        "lifetime cancelled before awaiting stale preparation; it cannot start mic afterward");
                    lookup.SetResult(default);Await(cancel);
                    Check(preparingSession.Current.State==DictationSession.Phase.Idle&&resumed==1&&abandoned==1,
                        "preparation abort resumes only after existing task settles");
                    root.Child=null;
                }

                var finishSession=new DictationSession();using(var page=new VoiceNote(finishSession,true))
                {
                    Guid id=Own(page,finishSession,true);page.PresentTranscript(text);
                    int resumed=0,abandoned=0;
                    Check(!page.TryLeaveForNavigation(()=>resumed++,()=>abandoned++),"active confirmation can coexist with explicit Stop action");
                    // Authority changes before the WPF status update: a stale
                    // discard button may never cancel the final FIFO phase.
                    SessionField("state").SetValue(finishSession,new DictationSession.Snapshot(DictationSession.Phase.Saving,id,null));
                    Await(page.ConfirmCloseCancellationAsync());
                    Check(!page.CloseConfirmationOpen&&abandoned==1&&resumed==0&&!Lifetime(page).IsCancellationRequested&&page.Result.Text==text,
                        "stale confirmation after authoritative Stop cannot cancel final saving");
                    // Supply the exact authoritative phase the real Finish path
                    // enters; no native capture and no real storage writes.
                    SessionField("state").SetValue(finishSession,new DictationSession.Snapshot(DictationSession.Phase.Saving,id,null));
                    page.PresentStage(Stage.Finishing);Layout(page,"finishing-after-stop");
                    Check(!page.CloseConfirmationOpen&&abandoned==1&&resumed==0&&!Lifetime(page).IsCancellationRequested&&
                        !page.BlocksImplicitClose&&page.Result.Text==text&&page.ProgressTrack?.Visibility==Visibility.Visible,
                        "ordinary Stop-to-save cancels pending navigation and preserves existing FIFO completion, not discard");
                    Check(page.TryLeaveForNavigation(()=>resumed++),"saving state may navigate without discarding final work");
                    var failed=new VoiceNote.FinishedNote(text,null,new IOException("synthetic write failure"));
                    SessionField("state").SetValue(finishSession,new DictationSession.Snapshot(DictationSession.Phase.Failed,id,failed));
                    VoiceField("busy").SetValue(page,false);page.RefreshSession();
                    Check(page.TryLeaveForNavigation(()=>resumed++)&&page.Result.Text==text&&finishSession.Current.Draft?.Text==text&&
                        !page.BlocksImplicitClose&&!page.CloseConfirmationOpen,
                        "failed final draft remains in its existing session and normal navigation cannot remove it");
                    page.BeginParallelDiscard(id);Check(page.DiscardConfirmationOpen&&!page.CloseConfirmationOpen,
                        "failed final draft deletion remains a separate explicit confirmation");
                    page.CancelDiscardButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(finishSession.Current.Draft?.Text==text&&!page.DiscardConfirmationOpen,"cancel final discard retains exact draft");
                    root.Child=null;
                }

                var foreign=new DictationSession();Guid foreignId=foreign.Begin()!.Value;
                using(var page=new VoiceNote(foreign,true))
                {
                    Check(!page.BlocksImplicitClose&&page.TryLeaveForNavigation(()=>throw new InvalidOperationException("safe action must be owned by caller"))&&
                        !page.CloseConfirmationOpen&&!Lifetime(page).IsCancellationRequested,
                        "foreign session reservation is not treated as this view's active recording");
                }
                Check(foreign.Current.Id==foreignId&&foreign.Current.State==DictationSession.Phase.Preparing,"closing view does not cancel foreign recording");
                foreign.Cancel(foreignId);

                var disposalSession=new DictationSession();
                var disposalPage=new VoiceNote(disposalSession,true);
                Own(disposalPage,disposalSession,false);
                int disposedRoute=0,disposedPending=0;
                Check(!disposalPage.TryLeaveForNavigation(()=>disposedRoute++,()=>disposedPending++),"fixture view owns pending navigation before disposal");
                disposalPage.Dispose();
                Check(disposedRoute==0&&disposedPending==1&&!disposalPage.CloseConfirmationOpen,
                    "actual view disposal abandons retained navigation once without invoking a stale route");
            }
            Console.WriteLine($"OK {checks} Dictation navigation checks (synthetic owned sessions; no microphone, storage or model startup)");
        }
        finally {SynchronizationContext.SetSynchronizationContext(prior);}
    }
}
