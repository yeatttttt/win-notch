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
    class Fake:IConnectReceiveController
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
    sealed class SetupFake:Fake,IConnectSetupController
    {
        internal readonly List<(string Command,long Revision,ConnectNicOption? Nic)> SetupCalls=[];
        internal readonly List<(long Revision,ConnectPermissionScope Grant)> VerifiedStarts=[];
        internal readonly List<(long Revision,ConnectPermissionScope Grant,DateTimeOffset Lease,string Offer,string[] Ids)> VerifiedDecisions=[];
        internal void SetSetup(ConnectSetupSnapshot setup)=>Publish(Snapshot with{Setup=setup});
        bool ExactGrant(long revision,ConnectPermissionScope grant)=>Snapshot.Setup is {Permission:ConnectPermissionState.Granted} current&&
            current.Revision==revision&&current.GrantedScope==grant;
        public Task StartVerifiedAsync(long expectedRevision,ConnectPermissionScope expectedGrant,CancellationToken cancel=default)
        {
            if(!ExactGrant(expectedRevision,expectedGrant))throw new InvalidOperationException("stale synthetic grant");
            VerifiedStarts.Add((expectedRevision,expectedGrant));return StartAsync(expectedGrant.Interface,cancel);
        }
        public Task DecideVerifiedAsync(long expectedRevision,ConnectPermissionScope expectedGrant,DateTimeOffset expectedLeaseExpiresAt,string offerId,IReadOnlyList<string> selectedIds,CancellationToken cancel=default)
        {
            if(!ExactGrant(expectedRevision,expectedGrant)||Snapshot.State!=ConnectReceiveState.Receiving||
                Snapshot.Offer?.OfferId!=offerId||Snapshot.LeaseExpiresAt is not {} lease||lease!=expectedLeaseExpiresAt||lease<=DateTimeOffset.UtcNow||selectedIds.Count==0)
                throw new InvalidOperationException("stale synthetic admission");
            VerifiedDecisions.Add((expectedRevision,expectedGrant,expectedLeaseExpiresAt,offerId,selectedIds.ToArray()));
            return DecideAsync(offerId,selectedIds,cancel);
        }
        public Task RefreshSetupAsync(long expectedRevision,CancellationToken cancel=default)
        {SetupCalls.Add(("refresh-setup",expectedRevision,null));return Task.CompletedTask;}
        public Task InstallAddonAsync(long expectedRevision,CancellationToken cancel=default)
        {SetupCalls.Add(("install",expectedRevision,null));return Task.CompletedTask;}
        public Task RequestPrivatePermissionAsync(long expectedRevision,ConnectNicOption selected,CancellationToken cancel=default)
        {SetupCalls.Add(("allow",expectedRevision,selected));return Task.CompletedTask;}
        public Task DeclinePrivatePermissionAsync(long expectedRevision,ConnectNicOption selected,CancellationToken cancel=default)
        {SetupCalls.Add(("decline",expectedRevision,selected));SetSetup(Snapshot.Setup! with{Revision=expectedRevision+1,Permission=ConnectPermissionState.Denied});return Task.CompletedTask;}
        public Task RevokePrivatePermissionAsync(long expectedRevision,CancellationToken cancel=default)
        {SetupCalls.Add(("revoke",expectedRevision,null));return Task.CompletedTask;}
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
    static void SetupLifecycle()
    {
        var root=Host(true,1.5);var fake=new SetupFake();
        using var page=new ParallelConnectReceivePage(fake,_=>null);root.Child=page;
        void Draw(string name){Layout(root,300,1.5);Layout(root,300,1.5,"setup-en-150-"+name);}
        Draw("unknown");Check(page.SetupCard.Visibility==Visibility.Visible&&!page.StartButton.IsEnabled&&!page.RefreshButton.IsEnabled&&fake.SetupCalls.Count==0&&fake.Calls.Count==0,
            "setup-capable owner with no verified state starts nothing and admits nothing");
        var missing=new ConnectSetupSnapshot(1,ConnectAddonState.Unavailable,ConnectPermissionState.Unknown,CanInstall:true);
        fake.SetSetup(missing);Pump();Draw("unavailable");
        Check(!page.InstallAddonButton.IsEnabled&&page.InstallAddonButton.Visibility==Visibility.Collapsed&&!page.StartButton.IsEnabled,
            "unavailable trusted release never exposes Install even with inconsistent capability hint");
        Click(page.RefreshSetupButton);Check(fake.SetupCalls.Single()==("refresh-setup",1,null)&&fake.Calls.Count==0,"explicit setup refresh only, no network/permission side effect");
        fake.SetSetup(missing with{Revision=2,Addon=ConnectAddonState.Missing,Permission=ConnectPermissionState.NotGranted});Pump();Draw("missing");
        Click(page.InstallAddonButton);Check(fake.SetupCalls.Last()==("install",2,null)&&page.SetupStatusText.Text.Contains("not installed")&&!page.StartButton.IsEnabled,
            "explicit install request does not report success or request permissions/start implicitly");
        fake.SetSetup(missing with{Revision=3,Addon=ConnectAddonState.Installing});Pump();Draw("installing");
        Check(!page.InstallAddonButton.IsEnabled&&!page.RefreshSetupButton.IsEnabled&&!page.StartButton.IsEnabled,"install pending is truthful and blocks competing actions");
        fake.SetSetup(missing with{Revision=4,Addon=ConnectAddonState.Refused});Pump();
        Check(page.SetupStatusText.Text.Contains("verification failed")&&page.InstallAddonButton.IsEnabled&&!page.AllowPermissionButton.IsEnabled,
            "untrusted add-on only offers explicit repair when trusted source capability supplied");
        const string helper=@"C:\Program Files\WinNotch\Connect\payload\WinNotch.Connect.Helper.exe";
        var exactScope=new ConnectPermissionScope(Nics[0],"192.0.2.0/24","192.0.2.0/24",helper,"1.0.0",53317,true);
        var verified=new ConnectSetupSnapshot(5,ConnectAddonState.Verified,ConnectPermissionState.NotGranted,"1.0.0",[exactScope],
            CanRequestPermission:true);
        fake.SetSetup(verified);Pump();Draw("verified");
        Check(page.SetupStatusText.Text.Contains("1.0.0")&&!page.AllowPermissionButton.IsEnabled&&!page.StartButton.IsEnabled,"verified package alone grants no permission or listener");
        Click(page.RefreshButton);page.Networks.SelectedIndex=0;Draw("request");
        Check(page.AllowPermissionButton.IsEnabled&&page.NotNowButton.IsEnabled&&!page.StartButton.IsEnabled&&
            page.PermissionScopeText.Text.Contains(Nics[0].Address)&&page.PermissionScopeText.Text.Contains(Nics[0].Id)&&
            page.PermissionScopeText.Text.Contains("192.0.2.0/24")&&page.PermissionScopeText.Text.Contains(helper)&&page.PermissionScopeText.Text.Contains("TCP 53317")&&
            Within(page.AllowPermissionButton,root),"chosen exact private scope visible before permission request");
        Click(page.NotNowButton);Draw("denied");
        Check(fake.SetupCalls.Last()==("decline",5,Nics[0])&&page.PermissionStatusText.Text.Contains("not granted")&&page.AllowPermissionButton.IsEnabled&&
            !page.NotNowButton.IsEnabled&&!fake.Calls.Contains("start"),"Not now is explicit local refusal with no automatic retry or receive");
        fake.SetSetup(verified with{Revision=7,Permission=ConnectPermissionState.Denied});
        page.AllowPermissionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,page.AllowPermissionButton));Pump();
        Check(fake.SetupCalls.Count(c=>c.Command=="allow")==0,"stale revision cannot authorize old permission action");
        Click(page.AllowPermissionButton);
        Check(fake.SetupCalls.Last()==("allow",7,Nics[0])&&!page.StartButton.IsEnabled&&page.PermissionStatusText.Text.Contains("not granted"),
            "explicit retry sends exact revision/interface and still claims no grant");
        fake.SetSetup(verified with{Revision=8,Permission=ConnectPermissionState.Requesting});Pump();Draw("requesting");
        Check(!page.AllowPermissionButton.IsEnabled&&!page.StartButton.IsEnabled&&page.PermissionStatusText.Text.Contains("Waiting"),"pending OS consent not a success or active listener");
        fake.SetSetup(verified with{Revision=9,Permission=ConnectPermissionState.Granted,GrantedScope=exactScope with{TcpPort=12345},CanRevokePermission=true});Pump();
        Check(!page.StartButton.IsEnabled&&page.PermissionStatusText.Text.Contains("not verified"),"invalid or unverified scope never displays grant");
        fake.SetSetup(verified with{Revision=10,Permission=ConnectPermissionState.Granted,GrantedScope=exactScope,CanRevokePermission=true});Pump();Draw("granted");
        Check(page.StartButton.IsEnabled&&!fake.Calls.Contains("start")&&page.PermissionStatusText.Text.Contains("receiving off"),"verified grant alone leaves receiving off");
        fake.Publish(fake.Snapshot with{Interfaces=[Nics[1]]});Pump();
        Check(!page.StartButton.IsEnabled&&page.PermissionStatusText.Text.Contains("not verified"),"retired granted NIC does not display a valid permission or allow Start");
        fake.Publish(fake.Snapshot with{Interfaces=Nics});Pump();page.Networks.SelectedIndex=0;
        page.Networks.SelectedIndex=1;Check(!page.StartButton.IsEnabled&&page.PermissionStatusText.Text.Contains("another network"),"exact grant cannot authorize a different NIC");
        page.StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,page.StartButton));Pump();Check(!fake.Calls.Contains("start"),"stale disabled Start cannot bind alternate interface");
        page.Networks.SelectedIndex=0;
        var exactGrant=fake.Snapshot.Setup!;
        fake.SetSetup(exactGrant with{GrantedScope=exactScope with{RemoteScope="192.0.2.0/25"}});
        Check(!page.StartAsync().GetAwaiter().GetResult()&&fake.VerifiedStarts.Count==0&&fake.Calls.Count(c=>c=="start")==0,"changed grant cannot start even with a stale equal revision");
        fake.SetSetup(exactGrant with{Revision=11});
        Check(!page.StartAsync().GetAwaiter().GetResult()&&fake.VerifiedStarts.Count==0,"stale displayed revision cannot start");Pump();
        Click(page.StartButton);Check(fake.Calls.Count(c=>c=="start")==1&&fake.VerifiedStarts.Single()==(11,exactScope),"third explicit action submits exact displayed revision and grant to verified owner");
        fake.Publish(fake.Snapshot with{Offer=Offer()});Pump();page.Selections["f1"].IsChecked=true;
        Check(page.AcceptButton.IsEnabled,"verified active grant permits explicit selected offer");
        fake.SetSetup(fake.Snapshot.Setup! with{Revision=12});
        Check(!page.DecideAsync(false).GetAwaiter().GetResult()&&fake.VerifiedDecisions.Count==0,"stale displayed setup revision cannot accept offer");Pump();
        var current=fake.Snapshot.Setup!;fake.SetSetup(current with{GrantedScope=exactScope with{RemoteScope="192.0.2.0/25"}});
        Check(!page.DecideAsync(false).GetAwaiter().GetResult()&&fake.VerifiedDecisions.Count==0,"changed exact grant cannot accept even at same revision");
        fake.SetSetup(current);Pump();
        var lease=fake.Snapshot.LeaseExpiresAt;fake.Publish(fake.Snapshot with{LeaseExpiresAt=lease!.Value.AddSeconds(1)});
        Check(!page.DecideAsync(false).GetAwaiter().GetResult()&&fake.VerifiedDecisions.Count==0,"changed authoritative lease cannot use stale displayed offer selection");Pump();
        page.Selections["f1"].IsChecked=true;Click(page.AcceptButton);
        var decision=fake.VerifiedDecisions.Single();Check(decision.Revision==12&&decision.Grant==exactScope&&decision.Lease==fake.Snapshot.LeaseExpiresAt&&decision.Offer=="o1"&&decision.Ids.SequenceEqual(new[]{"f1"}),"accept submits exact verified revision, grant, offer and selected files");
        fake.Publish(fake.Snapshot with{Ready=Files,Offer=Offer("o2")});Pump();page.Selections["f1"].IsChecked=true;
        Click(page.RevokePermissionButton);Check(!page.AcceptButton.IsEnabled,"armed revoke confirmation blocks competing offer acceptance");Draw("revoke-confirm");
        Check(page.ConfirmRevokeButton.IsEnabled&&fake.SetupCalls.All(c=>c.Command!="revoke")&&page.SaveButtons.Count==2,"revoke confirmation retains ready files and issues no early command");
        Click(page.CancelRevokeButton);Check(fake.SetupCalls.All(c=>c.Command!="revoke"),"cancel revoke changes no owner permission");
        Click(page.RevokePermissionButton);
        fake.SetSetup(fake.Snapshot.Setup! with{Revision=13});Pump();
        Check(!page.ConfirmRevokeButton.IsEnabled,"new owner revision retires stale revoke confirmation");
        Click(page.RevokePermissionButton);Click(page.ConfirmRevokeButton);
        Check(fake.SetupCalls.Last()==("revoke",13,null)&&page.PermissionStatusText.Text.Contains("allowed")&&page.SaveButtons.Count==2,
            "explicit revoke command is not yet a claimed system result");
        fake.Publish(fake.Snapshot with{State=ConnectReceiveState.Stopping,Offer=null,Setup=fake.Snapshot.Setup! with{Revision=14,Permission=ConnectPermissionState.Revoking}});
        Pump();Draw("revoking");
        Check(!page.StartButton.IsEnabled&&page.PermissionStatusText.Text.Contains("revocation confirmation")&&page.SaveButtons.Count==2,
            "revoking stops new admission and keeps staged metadata pending");
        fake.Publish(fake.Snapshot with{State=ConnectReceiveState.StoppedWithFiles,Setup=fake.Snapshot.Setup! with{Revision=15,Permission=ConnectPermissionState.Revoked,GrantedScope=null,CanRevokePermission=false}});
        Pump();Draw("revoked");
        Check(page.PermissionStatusText.Text.Contains("Access revoked")&&page.PermissionScopeText.Visibility==Visibility.Collapsed&&page.SaveButtons.Count==2&&page.SaveButtons.Values.All(b=>b.IsEnabled)&&!page.StartButton.IsEnabled,
            "authoritative revoked state retains inline save/discard with no receiving");
        fake.SetSetup(verified with{Revision=16,Permission=ConnectPermissionState.Failed,CanRevokePermission=true,StatusCode="PRIVATE_RAW_RULE_INFO"});Pump();
        Check(page.PermissionStatusText.Text.Contains("not verified")&&!page.PermissionStatusText.Text.Contains("PRIVATE_RAW_RULE_INFO")&&!page.StartButton.IsEnabled,
            "failed permission outcome stays blocked and does not expose raw status");
        var ruRoot=Host(false,1.25);var ru=new SetupFake();
        using var ruPage=new ParallelConnectReceivePage(ru,_=>null);ruRoot.Child=ruPage;
        ru.SetSetup(verified with{Revision=1,Permission=ConnectPermissionState.Denied});Pump();Layout(ruRoot,346,1.25,"setup-ru-125-denied");
        Check(ruPage.PermissionStatusText.Text.Contains("Доступ не предоставлен")&&!ruPage.StartButton.IsEnabled,"Russian denied status clearly blocks receive");
        Ui.Apply(root.Resources,true);
    }
    internal static void Run()
    {
        Matrix();EdgeCases();Gate();SetupLifecycle();Console.WriteLine($"Connect UI: {checks} checks passed");
    }
}
