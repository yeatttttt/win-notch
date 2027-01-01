using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Widgets;
using WinNotch.Integration.Connect;
using Scope=WinNotch.Integration.Connect.DeferredPhoneSendQueue.VerifiedScope;
using Border=System.Windows.Controls.Border;
using Size=System.Windows.Size;
using Rect=System.Windows.Rect;

internal static class ConnectSendViewCheck
{
    static int checks;
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException("Connect send view: "+label);checks++;Console.WriteLine("OK "+label);}
    sealed class Fake:IConnectSendViewOwner
    {
        public SendViewSnapshot Snapshot{get;private set;}=new(0,[],null,[]);
        public event Action<SendViewSnapshot>? Changed;
        internal readonly List<SendApproval> Approvals=[];
        internal readonly List<(long Revision,Guid Nonce,Scope Scope)> Cancels=[];
        internal readonly List<(long Revision,Guid Nonce,Guid Origin,long Route)> Declines=[];
        internal void Publish(SendViewSnapshot s){Snapshot=s;Changed?.Invoke(s);}
        public Task ApproveAsync(SendApproval expected,CancellationToken cancel=default){Approvals.Add(expected);return Task.CompletedTask;}
        public Task CancelAsync(long expectedRevision,Guid nonce,Scope exactScope,CancellationToken cancel=default){Cancels.Add((expectedRevision,nonce,exactScope));return Task.CompletedTask;}
        public Task DeclineDraftAsync(long expectedRevision,Guid nonce,Guid viewInstance,long routeRevision,CancellationToken cancel=default){Declines.Add((expectedRevision,nonce,viewInstance,routeRevision));return Task.CompletedTask;}
    }
    sealed class Clock:TimeProvider{internal DateTimeOffset Now;public override DateTimeOffset GetUtcNow()=>Now;}
    static readonly Scope Phone=new("22222222-2222-3333-4444-555555555555","11111111-2222-3333-4444-555555555555","192.168.10.2",24,"192.168.10.3",53317,new string('A',64));
    static readonly Scope Other=Phone with{PhoneDerSha256=new string('B',64)};
    static readonly SendFileView[] Files=[new("a","fixture photo.jpg",101),new("b","long exact fixture name with spaces.pdf",102)];
    static void Pump(){var f=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>f.Continue=false));Dispatcher.PushFrame(f);}
    static void Layout(Border root,double width,double dpi)
    {
        System.Windows.Media.VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
        root.InvalidateMeasure();root.Measure(new Size(width,double.PositiveInfinity));root.Arrange(new Rect(0,0,width,Math.Max(220,root.DesiredSize.Height)));root.UpdateLayout();Pump();root.UpdateLayout();
    }
    static void Frame(Border root,string name,double dpi)
    {
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);bitmap.Render(root);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output=System.IO.File.Create(System.IO.Path.Combine("artifacts",name+".png"));encoder.Save(output);
    }
    static void RunOne(bool en,double dpi,double width)
    {
        var root=new Border{Background=System.Windows.Media.Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,3);var fake=new Fake();var clock=new Clock{Now=DateTimeOffset.UtcNow};
        using var view=new ParallelConnectSendPage(fake,clock); root.Child=view;
        string tag=en?"EN ":"RU ";tag+=dpi;
        var d=new SendDraftView(Guid.NewGuid(),Guid.NewGuid(),4,new string('C',64),Files,true);
        var offline=new SendPeerView("My phone",Phone,true,false);var spoof=new SendPeerView("My phone",Other,false,true);
        fake.Publish(new(1,[offline,spoof],d,[]));Pump();Layout(root,width,dpi);
        Check(view.Peers.Items.Count==1&&view.Peers.SelectedIndex<0&&!view.Send.IsEnabled&&!view.Defer.IsEnabled&&view.Decline.IsEnabled&&view.Peers.Template!=null&&view.Send.Template!=null&&view.Peers.Focusable&&view.Defer.Focusable,tag+" styled focusable controls; no auto-select or unverified peer; Shelf copy does not imply sending");
        view.Peers.SelectedIndex=0;
        // Same-revision live rows must still be checked before approval; even
        // an invalid/unverified duplicate poisons the exact scope.
        foreach(var duplicate in new[]{offline with{Label="Another alias"},offline with{Reachable=true},offline with{PreviouslyVerified=false},offline with{Label="bad\nlabel"}})
        {
            fake.Publish(fake.Snapshot with{Peers=[offline,duplicate,spoof]});
            Check(!view.ApproveAsync(true).GetAwaiter().GetResult()&&fake.Approvals.Count==0,tag+" pre-render duplicate exact scope denied despite stale enabled button");
            Pump();Check(view.Peers.Items.Count==0&&!view.Defer.IsEnabled&&view.IdentityText.Visibility==Visibility.Collapsed,tag+" render excludes both ambiguous scope rows");
            fake.Publish(fake.Snapshot with{Peers=[offline,spoof]});Pump();Check(view.Peers.SelectedIndex<0,tag+" retired recipient selection cannot silently revive");view.Peers.SelectedIndex=0;
        }
        var namesake=offline with{ExactScope=Other with{RemoteAddress="192.168.10.4"},Reachable=true};
        fake.Publish(fake.Snapshot with{Peers=[offline,namesake]});Pump();
        var labels=view.Peers.Items.OfType<System.Windows.Controls.ComboBoxItem>().Select(item=>(string)item.Content).ToArray();
        Check(labels.Length==2&&labels[0]!=labels[1]&&labels[0].Contains(Phone.RemoteAddress)&&labels[1].Contains(namesake.ExactScope.RemoteAddress),tag+" same-name verified distinct scopes are visibly distinguished");
        fake.Publish(fake.Snapshot with{Peers=[offline,spoof]});Pump();view.Peers.SelectedIndex=0;
        Check(!view.Send.IsEnabled&&view.Defer.IsEnabled&&view.Peers.SelectionBoxItem is string visible&&visible.Contains("My phone"),tag+" offline verified peer visibly selected and permits only explicit deferred consent");
        fake.Publish(fake.Snapshot with{Peers=[offline with{Label="renamed"},spoof]});
        Check(!view.ApproveAsync(true).GetAwaiter().GetResult(),tag+" stale peer label at equal revision rejects current consent before render");Pump();
        fake.Publish(fake.Snapshot with{Peers=[offline with{Reachable=true},spoof]});
        Check(!view.ApproveAsync(true).GetAwaiter().GetResult(),tag+" stale peer reachability at equal revision rejects current consent");Pump();
        fake.Publish(fake.Snapshot with{Peers=[offline,spoof]});Pump();view.Peers.SelectedIndex=0;
        var unsafeDrafts=new[]{d with{Files=[Files[0] with{Name="unsafe-synthetic/secret.txt"}]},d with{Files=[Files[0] with{Name="unsafe\u202e.txt"}]},
            d with{Files=[Files[0] with{Id="bad/id"}]},d with{Files=[Files[0] with{Bytes=PhoneSendProtocol.MaximumFileBytes+1}]},
            d with{Files=[Files[0] with{Bytes=PhoneSendProtocol.MaximumFileBytes},Files[1] with{Bytes=PhoneSendProtocol.MaximumFileBytes},new SendFileView("c","extra.txt",1)]},
            d with{Files=Enumerable.Range(0,17).Select(i=>new SendFileView("i"+i,"bounded.txt",1)).ToArray()}};
        foreach(var malformed in unsafeDrafts)
        {
            fake.Publish(fake.Snapshot with{Draft=malformed});
            Check(!view.ApproveAsync(true).GetAwaiter().GetResult()&&fake.Approvals.Count==0,tag+" pre-render malformed current draft denied");Pump();
            Check(!view.Send.IsEnabled&&!view.Defer.IsEnabled&&view.DraftLines.Count==1&&view.DraftLines[0].Contains(en?"could not be verified":"Не удалось проверить")&&
                !view.DraftLines[0].Contains("unsafe")&&!view.DraftLines[0].Contains("secret.txt"),tag+" invalid draft renders only generic rejection, no raw filename or consent");
            fake.Publish(fake.Snapshot with{Draft=d});Pump();view.Peers.SelectedIndex=0;
        }
        var mutable=Files.ToList();fake.Publish(fake.Snapshot with{Draft=d with{Files=mutable}});Pump();
        mutable[0]=Files[0] with{Name="stale replacement.jpg"};
        Check(!view.ApproveAsync(true).GetAwaiter().GetResult()&&view.DraftLines.Any(line=>line.Contains(Files[0].Name))&&!view.DraftLines.Any(line=>line.Contains("stale replacement")),
            tag+" immutable displayed draft remains original while same-revision live list mutation rejects consent");
        fake.Publish(fake.Snapshot with{Draft=d});Pump();view.Peers.SelectedIndex=0;
        view.Identity.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,view.Identity));Check(view.IdentityText.IsVisible==false||view.IdentityText.Visibility==Visibility.Visible,tag+" fingerprint can be shown inline");
        Check(view.IdentityText.Visibility==Visibility.Visible&&view.IdentityText.Text.Contains(Phone.PhoneDerSha256),tag+" exact full fingerprint not alias");
        Layout(root,width,dpi);Frame(root,"connect-send-view-"+(en?"en":"ru")+"-"+(int)(dpi*100)+"-consent",dpi);
        fake.Publish(fake.Snapshot with{Revision=2});Check(!view.ApproveAsync(true).GetAwaiter().GetResult()&&fake.Approvals.Count==0,tag+" stale snapshot cannot queue");Pump();
        Check(view.ApproveAsync(true).GetAwaiter().GetResult(),tag+" explicit deferred request submitted");var a=fake.Approvals.Single();
        Check(a.Revision==2&&a.Nonce==d.Nonce&&a.ViewInstance==d.ViewInstance&&a.RouteRevision==d.RouteRevision&&a.ManifestSha256==d.ManifestSha256&&a.ExactScope==Phone&&a.Defer&&a.Lifetime==TimeSpan.FromMinutes(30)&&a.SelectedIds.SequenceEqual(new[]{"a","b"}),tag+" exact immutable revision origin digest peer IDs TTL passed");
        Check(view.QueueBadge==0&&!view.Defer.IsEnabled&&!view.ApproveAsync(true).GetAwaiter().GetResult(),tag+" command response alone does not invent queued state or submit again");
        var nonce=Guid.NewGuid();var q=new SendQueueView(nonce,"My phone",Phone,clock.Now.AddMinutes(30),SendQueuePhase.Pending,Files.Select(f=>(f,SendItemPhase.Pending)).ToArray());
        fake.Publish(new(3,[offline],null,[q]));Pump();Layout(root,width,dpi);
        Check(view.QueueBadge==1&&view.Cancels[nonce].IsEnabled&&!view.Send.IsEnabled,tag+" authoritative pending badge/cancel, no fresh approval");
        clock.Now=clock.Now.AddMinutes(31);fake.Publish(fake.Snapshot with{Revision=4});Pump();Check(view.States[nonce].Text.Contains(en?"awaiting":"подтверждения"),tag+" local expiry cannot claim actual stop");
        fake.Publish(fake.Snapshot with{Revision=5});Check(!view.CancelAsync(q).GetAwaiter().GetResult()&&fake.Cancels.Count==0,tag+" stale cancel does not cancel replacement");Pump();
        Check(view.CancelAsync(q).GetAwaiter().GetResult()&&fake.Cancels.Single()==(5,nonce,Phone),tag+" explicit exact cancel");
        Check(view.QueueBadge==1&&!view.Cancels[nonce].IsEnabled&&!view.CancelAsync(q).GetAwaiter().GetResult(),tag+" cancel request alone does not claim cancelled or allow duplicate");
        q=q with{Phase=SendQueuePhase.NeedsConfirmation,Files=[(Files[0],SendItemPhase.Acknowledged),(Files[1],SendItemPhase.Uncertain)]};
        fake.Publish(fake.Snapshot with{Revision=6,Queue=[q]});Pump();Layout(root,width,dpi);
        Check(view.QueueBadge==1&&!view.Cancels.ContainsKey(nonce)&&view.States[nonce].Text.Contains(en?"Review required":"Нужна проверка"),tag+" uncertain partial delivery requires review, no invented retry");
        Frame(root,"connect-send-view-"+(en?"en":"ru")+"-"+(int)(dpi*100)+"-partial",dpi);
        foreach(var phase in new[]{SendQueuePhase.Ready,SendQueuePhase.Sending,SendQueuePhase.Acknowledged,SendQueuePhase.Failed,SendQueuePhase.Cancelled,SendQueuePhase.Revoked,SendQueuePhase.Expired})
        {fake.Publish(fake.Snapshot with{Revision=fake.Snapshot.Revision+1,Queue=[q with{Phase=phase}]});Pump();Layout(root,width,dpi);Check(!string.IsNullOrWhiteSpace(view.States[nonce].Text)&&view.ActualWidth<=width+1,tag+" state fits: "+phase);}
        var online=offline with{Reachable=true};fake.Publish(new(20,[online],d,[]));Pump();view.Peers.SelectedIndex=0;
        Check(view.Send.IsEnabled&&view.Defer.IsEnabled,tag+" verified online peer may explicitly send now");
        fake.Publish(fake.Snapshot with{Draft=d with{RouteRevision=5}});Check(!view.ApproveAsync(false).GetAwaiter().GetResult(),tag+" changed origin route fails even at equal display revision");Pump();
        Check(view.ApproveAsync(false).GetAwaiter().GetResult()&&!fake.Approvals.Last().Defer,tag+" explicit immediate action separate from defer");
        fake.Publish(fake.Snapshot with{Revision=21});Pump();
        Check(view.DeclineAsync().GetAwaiter().GetResult()&&fake.Declines.Single().Nonce==d.Nonce,tag+" decline leaves Shelf only, exact draft owner command");
        fake.Publish(new(22,[online with{ExactScope=Other}],d,[]));Pump();Check(view.Peers.SelectedIndex<0&&!view.Send.IsEnabled,tag+" different fingerprint never inherits selection");
        Check(System.Windows.PresentationSource.FromVisual(view)==null,tag+" detached no HWND or physical input");
    }
    internal static void Run(){RunOne(true,1,440);RunOne(false,1.25,346);RunOne(true,1.5,300);Console.WriteLine("Connect send view: "+checks+" checks passed");}
}
