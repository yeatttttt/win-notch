using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration.Connect;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;
using Border=System.Windows.Controls.Border;
using CheckBox=System.Windows.Controls.CheckBox;
using ComboBoxItem=System.Windows.Controls.ComboBoxItem;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Size=System.Windows.Size;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelConnectReceiveCheck
{
    static int checks;
    static readonly ConnectNicOption[] Nics=[new("a","192.0.2.10","Private fixture"),new("b","198.51.100.10","Second fixture")];
    static readonly ConnectFile[] Files=[new("f1","fixture.jpg",2450,null),
        new("f2","fixture-with-a-deliberately-long-name-and-exact-visible-metadata.txt",1048576,new string('C',64))];
    static ConnectOffer Offer(string id="o1")=>new(id,"Synthetic sender","192.0.2.11",new string('A',64),Files);
    sealed class Fake:IConnectReceiveController
    {
        public ConnectSnapshot Snapshot{get;private set;}=new(ConnectReceiveState.Off,null,[],null,[]);
        public event Action<ConnectSnapshot>? Changed;
        internal readonly List<string> Calls=[];
        internal string? Selected,OfferId,SaveId,Path;
        internal string[] SelectedFiles=[];
        internal bool FailSave;
        internal TaskCompletionSource? PauseStart;
        internal void Publish(ConnectSnapshot next){Snapshot=next;Changed?.Invoke(next);}
        public Task RefreshInterfacesAsync(CancellationToken cancel=default)
        {Calls.Add("refresh");Publish(Snapshot with{Interfaces=Nics,Error=null});return Task.CompletedTask;}
        public async Task StartAsync(ConnectNicOption selected,CancellationToken cancel=default)
        {
            Calls.Add("start");Selected=selected.Id;Publish(Snapshot with{State=ConnectReceiveState.Starting});
            if(PauseStart!=null)await PauseStart.Task;
            Publish(Snapshot with{State=ConnectReceiveState.Receiving,LeaseExpiresAt=DateTimeOffset.UtcNow.AddMinutes(2),
                ReceiveEndpoint="https://192.0.2.10:12345/",ReceiverFingerprint=new string('B',64),ExportFolder=@"C:\fixture-only"});
        }
        public Task StopAsync(CancellationToken cancel=default)
        {Calls.Add("stop");Publish(Snapshot with{State=Snapshot.Ready.Count>0?ConnectReceiveState.StoppedWithFiles:ConnectReceiveState.Off,
            Offer=null,LeaseExpiresAt=null,ReceiveEndpoint=null,ReceiverFingerprint=null});return Task.CompletedTask;}
        public Task DecideAsync(string offerId,IReadOnlyList<string> selectedIds,CancellationToken cancel=default)
        {
            Calls.Add("decide");OfferId=offerId;SelectedFiles=selectedIds.ToArray();
            Publish(Snapshot with{Offer=null,Ready=Files.Where(f=>selectedIds.Contains(f.Id)).ToArray()});
            return Task.CompletedTask;
        }
        public Task SaveAsync(string fileId,string chosenPath,CancellationToken cancel=default)
        {
            Calls.Add("save");SaveId=fileId;Path=chosenPath;if(FailSave)throw new IOException("PRIVATE_FIXTURE_PATH");
            Publish(Snapshot with{Ready=Snapshot.Ready.Where(f=>f.Id!=fileId).ToArray()});return Task.CompletedTask;
        }
        public Task DiscardAsync(CancellationToken cancel=default)
        {Calls.Add("discard");Publish(Snapshot with{Ready=[]});return Task.CompletedTask;}
    }
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Connect UI: "+label);checks++;Console.WriteLine("OK connect UI "+label);}
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void Click(Button b)
    {Check(b.IsEnabled,"explicit enabled "+AutomationProperties.GetName(b));b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();}
    static bool Within(FrameworkElement e,FrameworkElement root)
    {
        if(e.ActualWidth<=0||e.ActualHeight<=0)return false;
        var b=e.TransformToAncestor(root).TransformBounds(new Rect(new Point(),e.RenderSize));
        return b.Left>=-.5&&b.Top>=-.5&&b.Right<=root.ActualWidth+.5&&b.Bottom<=root.ActualHeight+.5;
    }
    static Border Host(bool en,double dpi)
    {
        var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,3);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));return root;
    }
    static void Layout(Border root,double width,double dpi,string? snap=null)
    {
        root.InvalidateMeasure();root.Measure(new Size(width,double.PositiveInfinity));
        double height=Math.Max(220,root.DesiredSize.Height);
        root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();Pump();root.UpdateLayout();
        if(snap!=null)
        {
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
            bmp.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using var output=File.Create("artifacts/connect-ui-"+snap+".png");png.Save(output);
        }
    }
    static void Matrix()
    {
        foreach(bool en in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})foreach(double width in new[]{300d,550d})
        {
            string tag=$"{(en?"en":"ru")}-{width}-{dpi*100:0}";
            var root=Host(en,dpi);var f=new Fake();string? selectedPath=null;int pickerCalls=0;
            using var page=new ParallelConnectReceivePage(f,_=>{pickerCalls++;return selectedPath;});root.Child=page;
            void Draw(string name)=>Layout(root,width,dpi,dpi==1.5&&width==300?tag+"-"+name:null);
            Draw("off");Check(f.Calls.Count==0&&page.Networks.SelectedItem==null&&!page.StartButton.IsEnabled,tag+" hidden work, no default interface or automatic receive");
            Click(page.RefreshButton);Draw("networks");
            Check(page.Networks.Items.Count==2&&page.Networks.SelectedItem==null&&!page.StartButton.IsEnabled&&Within(page.Networks,root),tag+" explicit list but no automatic selection");
            page.Networks.SelectedIndex=1;Click(page.StartButton);Draw("receiving");
            Check(f.Selected=="b"&&page.StopButton.IsEnabled&&page.DetailText.Text.Contains("https://192.0.2.10:12345/")&&page.DetailText.Text.Contains(new string('B',64))
                &&Within(page.DetailText,root),tag+" selected NIC and actual endpoint/pin bounded state");
            f.Publish(f.Snapshot with{Offer=Offer()});Pump();Draw("offer");
            Check(page.Selections.Count==2&&page.Selections.Values.All(b=>b.IsChecked==false&&Within(b,root)&&b.FocusVisualStyle!=null&&AutomationProperties.GetName(b).Length>0)
                &&!page.AcceptButton.IsEnabled&&page.DeclineButton.IsEnabled&&Within(page.DeclineButton,root),tag+" actual checkboxes, labels, no preselection");
            page.Selections["f2"].IsChecked=true;var exact=page.Selections["f2"];
            f.Publish(f.Snapshot with{Offer=Offer()});Pump();Check(ReferenceEquals(exact,page.Selections["f2"])&&exact.IsChecked==true,
                tag+" unchanged offer preserves selection and control identity");
            f.Publish(f.Snapshot with{Offer=Offer("o2")});Pump();Check(!page.AcceptButton.IsEnabled&&page.Selections.Values.All(b=>b.IsChecked==false),tag+" changed offer clears selection");
            page.Selections["f2"].IsChecked=true;Click(page.AcceptButton);Draw("ready");
            Check(f.OfferId=="o2"&&f.SelectedFiles.SequenceEqual(new[]{"f2"})&&page.SaveButtons.Count==1,tag+" exact offer and selected file only");
            Check(page.SaveNames["f2"].Text==Files[1].Name&&page.DestinationText.Text.Contains(@"C:\fixture-only")&&Within(page.SaveNames["f2"],root)&&Within(page.SaveButtons["f2"],root),tag+" inline destination and filename visible, no picker needed");
            var save=page.SaveAsButtons["f2"];Click(save);Check(pickerCalls==1&&!f.Calls.Contains("save"),tag+" cancelled optional local picker no save");
            selectedPath=@"C:\outside-fixture\chosen.txt";Click(save);Check(pickerCalls==2&&!f.Calls.Contains("save"),tag+" optional picker cannot save outside protected folder");
            selectedPath=@"C:\fixture-only\chosen.txt";f.FailSave=true;Click(save);Draw("save-error");
            Check(f.SaveId=="f2"&&f.Path==selectedPath&&page.SaveButtons.Count==1&&!page.MessageText.Text.Contains("PRIVATE_FIXTURE_PATH"),tag+" failed no-overwrite save keeps staged row and hides error path");
            Click(page.StopButton);Draw("stopped");
            Check(f.Snapshot.State==ConnectReceiveState.StoppedWithFiles&&page.SaveButtons.Count==1,tag+" stop retains staged bytes");
            Click(page.DiscardButton);Draw("discard-confirm");
            Check(!f.Calls.Contains("discard")&&Within(page.ConfirmDiscardButton,root)&&page.CancelDiscardButton.IsEnabled,tag+" explicit discard confirmation");
            Click(page.CancelDiscardButton);Check(!f.Calls.Contains("discard")&&page.SaveButtons["f2"].IsEnabled,tag+" cancellation retains staged row");
            f.FailSave=false;page.SaveNames["f2"].Text="chosen-inline.txt";int pickerBefore=pickerCalls;
            Click(page.SaveButtons["f2"]);Draw("saved");
            Check(f.Calls.Count(c=>c=="save")==2&&page.SaveButtons.Count==0&&f.Path==@"C:\fixture-only\chosen-inline.txt"&&pickerCalls==pickerBefore,tag+" primary explicit inline Save uses confirmed local basename without picker");
            page.Dispose();Check(!f.Calls.Contains("discard"),tag+" disposal never silently discards");
        }
    }
    static void EdgeCases()
    {
        var f=new Fake();var root=Host(true,1);
        using var page=new ParallelConnectReceivePage(f,_=>null);root.Child=page;
        Click(page.RefreshButton);page.Networks.SelectedIndex=0;
        f.Publish(f.Snapshot with{Interfaces=[Nics[1]]});Pump();Check(page.Networks.SelectedItem==null&&!page.StartButton.IsEnabled,"stale NIC cleared");
        Click(page.RefreshButton);page.Networks.SelectedIndex=0;Click(page.StartButton);
        f.Publish(f.Snapshot with{Offer=Offer()});Pump();
        Click(page.DeclineButton);Check(f.OfferId=="o1"&&f.SelectedFiles.Length==0,"decline uses exact offer and empty IDs");
        f.Publish(f.Snapshot with{Offer=Offer("expired"),LeaseExpiresAt=DateTimeOffset.UtcNow.AddSeconds(-1)});Pump();
        Check(!page.AcceptButton.IsEnabled&&!page.DeclineButton.IsEnabled&&page.StopButton.IsEnabled&&page.StatusText.Text.Contains("expired"),"expired lease blocks offer actions and leaves Stop available");
        f.Publish(f.Snapshot with{Offer=null,LeaseExpiresAt=DateTimeOffset.UtcNow.AddMinutes(2),Error="saved-source-retained"});Pump();
        Check(page.MessageText.Text.Contains("File saved")&&page.MessageText.Text.Contains("staging copy retained"),"retained staging copy preserved and explicitly described");
        f.Publish(f.Snapshot with{Error="recovery-blocked"});Pump();Check(page.MessageText.Text.Contains("Recovery blocked")&&page.MessageText.Text.Contains("not automatically deleted"),"recovery blocked preserves accepted data");
        f.Publish(f.Snapshot with{Error=null});Pump();
        f.Publish(f.Snapshot with{Ready=Files});Pump();
        foreach(string invalid in new[]{"..","../outside.txt",@"C:\absolute.txt","file:ads","CON.txt","LPT1.txt","trailing.","trailing ","bad\u202Ename.txt"})
        {page.SaveNames["f1"].Text=invalid;Check(!page.SaveButtons["f1"].IsEnabled,"invalid inline basename cannot authorize save: "+invalid);}
        var oldSave=page.SaveButtons["f1"];page.SaveNames["f1"].Text="safe.txt";
        f.Publish(f.Snapshot with{ExportFolder=@"C:\fixture-only-2"});Pump();
        oldSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,oldSave));Pump();
        Check(!f.Calls.Contains("save")&&page.DestinationText.Text.Contains(@"C:\fixture-only-2"),"retired destination bound row cannot save into replacement folder");
        Click(page.DiscardButton);Click(page.ConfirmDiscardButton);Check(f.Calls.Contains("discard")&&page.SaveButtons.Count==0,"second explicit confirmation discards batch");
        page.Dispose();Pump();Check(f.Calls.Contains("stop")&&f.Snapshot.State==ConnectReceiveState.Off,"leaving active page stops receiver");
        var diagnostic=new Fake();using var diagnosticPage=new ParallelConnectReceivePage(diagnostic,_=>null);
        foreach(var (code,phrase) in new[]{("interfaces-unavailable","Windows permissions"),("interfaces-restart-required","did not finish"),("nic-not-private","private network"),("nic-not-physical","physical Wi-Fi"),
            ("nic-interface-isolation-unavailable","traffic isolation"),("nic-address-unsupported","IPv4 address"),("nic-address-ambiguous","ambiguous"),("nic-peer-route-conflict","VPN routing"),("nic-multicast-route-conflict","VPN routing"),
            ("nic-route-unavailable","route"),("port-in-use","53317"),("start-refused","firewall"),("stale-offer","changed or expired"),
            ("save-refused","unused filename"),("discard-refused","Discard was not confirmed"),("command-refused","action was not confirmed"),
            ("package-cleanup-locked","locked"),("package-cleanup-blocked","safely cleaned"),("recovery-blocked","Recovery blocked")})
        {diagnostic.Publish(diagnostic.Snapshot with{State=ConnectReceiveState.Error,Error=code,Interfaces=Nics});Pump();
            Check(diagnosticPage.MessageText.Text.Contains(phrase,StringComparison.OrdinalIgnoreCase),"typed diagnostic "+code);
            if(code=="interfaces-restart-required")Check(diagnosticPage.Networks.Items.Count==0&&diagnosticPage.Networks.SelectedItem==null&&!diagnosticPage.Networks.IsEnabled&&!diagnosticPage.RefreshButton.IsEnabled&&!diagnosticPage.StartButton.IsEnabled,"interface timeout clears stale eligibility and requires restart");
            if(code is "package-cleanup-locked" or "package-cleanup-blocked" or "recovery-blocked")
                Check(!diagnosticPage.RefreshButton.IsEnabled&&!diagnosticPage.StartButton.IsEnabled,"typed cleanup prevents restart "+code);}
        var russianRoot=Host(false,1);var russian=new Fake();using var russianPage=new ParallelConnectReceivePage(russian,_=>null);russianRoot.Child=russianPage;
        russian.Publish(russian.Snapshot with{State=ConnectReceiveState.Error,Error="nic-interface-isolation-unavailable"});Pump();
        Check(russianPage.MessageText.Text.Contains("изоляцию трафика"),"Russian interface isolation explanation");
        russian.Publish(russian.Snapshot with{Error="nic-address-unsupported"});Pump();
        Check(russianPage.MessageText.Text.Contains("IPv4-адрес"),"Russian unsupported address explanation");
        russian.Publish(russian.Snapshot with{Error="interfaces-restart-required",Interfaces=Nics});Pump();
        Check(russianPage.MessageText.Text.Contains("Перезапустите WinNotch")&&!russianPage.RefreshButton.IsEnabled&&!russianPage.StartButton.IsEnabled,"Russian timed-out interface read requires restart");
        Ui.Apply(root.Resources,true);
        var delayed=new Fake{PauseStart=new()};using var delayedPage=new ParallelConnectReceivePage(delayed,_=>null);
        Click(delayedPage.RefreshButton);delayedPage.Networks.SelectedIndex=0;Click(delayedPage.StartButton);
        Check(delayedPage.Pending&&!delayedPage.StartButton.IsEnabled,"busy start rejects duplicate admission");
        delayedPage.Dispose();Check(!delayedPage.CloseCompletion.IsCompleted,"close barrier retains pending start until receiver stops");
        delayed.PauseStart.SetResult();for(int i=0;i<5;i++)Pump();
        Check(delayedPage.CloseCompletion.IsCompleted&&delayed.Snapshot.State==ConnectReceiveState.Off&&delayed.Calls.Count(c=>c=="stop")==1,"closing pending start stops after completion");
    }
    // Real TransferPage route entry, with a synthetic non-user shelf path.
    static void Gate()
    {
        var root=Host(true,1);
        var absent=System.IO.Path.GetFullPath("artifacts/connect-fixture-"+Guid.NewGuid().ToString("N"));
        var gateOff=new TransferPage(new ClipBoardPage([],false,ClipboardGroupCatalog.Memory([]),parallel:true),new FileShelf(absent),true,parallel:true);
        root.Child=gateOff;Layout(root,420,1);
        Check(!gateOff.Children.OfType<Button>().Any(b=>Equals(b.Content,"Receive from phone")),"default route absent");
        int opened=0;
        var gated=new TransferPage(new ClipBoardPage([],false,ClipboardGroupCatalog.Memory([]),parallel:true),new FileShelf(absent),true,parallel:true,openConnect:()=>opened++);
        root.Child=gated;Layout(root,420,1);
        var route=gated.Children.OfType<Button>().Single(b=>Equals(b.Content,"Receive from phone"));
        gated.SetConnectAvailable(false);Check(!route.IsEnabled,"reentry disabled while prior stop pending");
        gated.SetConnectAvailable(true);Click(route);
        Check(opened==1&&Within(route,root),"explicit fake route opens only on click");
    }
    internal static void Run()
    {
        Matrix();EdgeCases();Gate();Console.WriteLine($"Connect UI: {checks} checks passed");
    }
}
