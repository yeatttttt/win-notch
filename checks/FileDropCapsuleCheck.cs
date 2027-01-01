using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Animation;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using static WinNotch.Integration.FileDropRouting;

internal static class FileDropCapsuleCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool ok,string label)
    {if(!ok)throw new InvalidOperationException("File drop capsule: "+label);checks++;Console.WriteLine("OK file drop capsule "+label);}
    static T Field<T>(object source,string name)=>(T)source.GetType().GetField(name,Hidden|BindingFlags.Public)!.GetValue(source)!;
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void Await(Func<bool> done,string name)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!done()&&watch.Elapsed<TimeSpan.FromSeconds(5)){Pump();Thread.Sleep(1);}
        Check(done(),name);
    }
    // Synthetic routed keyboard event, no HwndSource, no physical input and
    // no attachment to the desktop input manager's presentation tree.
    sealed class DetachedKeySource:PresentationSource
    {
        public override Visual RootVisual{get;set;}=new DrawingVisual();
        public override bool IsDisposed=>false;
        protected override CompositionTarget GetCompositionTargetCore()=>null!;
    }
    static bool Escape(Capsule shell)
    {
        var e=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,new DetachedKeySource(),
            Environment.TickCount,System.Windows.Input.Key.Escape){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent};
        shell.RaiseEvent(e);return e.Handled;
    }
    static Point Center(Rect rect)=>new(rect.Left+rect.Width/2,rect.Top+rect.Height/2);
    static void RunRoute(bool en,bool portrait,double dpi)
    {
        // Only generated synthetic paths are passed into the real Shelf
        // import. No native HWND, system clipboard or file data from user.
        var fixture=Directory.CreateTempSubdirectory("WinNotch-drop-capsule-");
        var sources=fixture.CreateSubdirectory("sources");var destination=fixture.CreateSubdirectory("shelf");
        string leftPath=Path.Combine(sources.FullName,"left.txt"),centerPath=Path.Combine(sources.FullName,"center.txt");
        File.WriteAllText(leftPath,"synthetic left");File.WriteAllText(centerPath,"synthetic center");
        var shell=new Capsule(destination.FullName,dismissOnOutsideClick:false);
        string tag=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
        var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
        void Layout(string phase)
        {
            if(shell.Expanded){capture.Invoke(null,[shell,"drop-capsule-"+tag+"-"+phase,portrait,dpi,portrait?510:1024]);return;}
            // A deliberately feed-free detached collapsed capsule can be all
            // black. Arrange its real mask without asserting ink that was never
            // seeded; expanded drop frames use the real screenshot gate above.
            var root=(FrameworkElement)shell.Content;VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
            var native=VisualTreeHelper.GetDpi(shell);
            int w=(int)Math.Round((portrait?510:1024)/dpi*native.DpiScaleX),h=(int)Math.Round(1800/dpi*native.DpiScaleY);
            typeof(Capsule).GetField("dockScreen",Hidden)!.SetValue(shell,new Display("Synthetic",new System.Drawing.Rectangle(0,0,w,h),true));
            shell.UpdateShape();shell.AdvancePresentationFrame(2);
            var size=new System.Windows.Size(shell.Width,Math.Max(shell.Height,376));
            root.Measure(size);root.Arrange(new Rect(new Point(),size));root.UpdateLayout();
            shell.Body.Measure(new System.Windows.Size(952,376));shell.Body.Arrange(new Rect(0,0,952,376));shell.Body.UpdateLayout();
        }
        Point CurrentCenter()=>Center(shell.Body.Clip.Bounds);
        Rect Bounds(Zone zone)=>shell.FileDropZoneBounds(zone)??throw new InvalidOperationException("Zone not arranged");
        void Begin()
        {
            _=shell.PreviewFileDrop(true,true,CurrentCenter());shell.AdvancePresentationFrame(2);Layout("zones");
            Check(shell.FileDropActive&&shell.Expanded,tag+" actual file-format Copy entry expands overlay");
        }
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
            Layout("collapsed");Check(!shell.Expanded&&!shell.FileDropActive,tag+" starts collapsed without listener or focus");

            Check(!shell.PreviewFileDrop(false,true,CurrentCenter()).Accepted&&!shell.FileDropActive&&
                !shell.PreviewFileDrop(true,false,CurrentCenter()).Accepted&&!shell.FileDropActive,tag+" non-file and move-only drag cannot expand");
            var width=Field<Spring>(shell,"width");double original=width.Value;
            _=shell.PreviewFileDrop(true,true,CurrentCenter());
            double target=width.Target;shell.AdvancePresentationFrame(.05);double one=width.Value;
            shell.AdvancePresentationFrame(.05);double two=width.Value;shell.AdvancePresentationFrame(.05);double three=width.Value;
            Check(target>original&&one-original>two-one&&two-one>three-two&&three<=target,tag+" actual expansion travels fast then decelerates at equal time samples");
            shell.AdvancePresentationFrame(2);Layout("zones");
            var left=Bounds(Zone.Shelf);var middle=Bounds(Zone.ShelfAndPhone);var right=Bounds(Zone.Phone);
            Check(Math.Abs(left.Width-middle.Width)<=1&&Math.Abs(left.Width-right.Width)<=1&&
                left.Right<middle.Left&&middle.Right<right.Left&&shell.Body.Clip.FillContains(Center(left))&&
                shell.Body.Clip.FillContains(Center(middle))&&shell.Body.Clip.FillContains(Center(right)),
                tag+" three actual equal hit regions fit current mask and have gaps");
            Check(shell.FileDropZoneAccepted(Zone.Shelf)&&shell.FileDropZoneAccepted(Zone.ShelfAndPhone)&&!shell.FileDropZoneAccepted(Zone.Phone)&&
                shell.FileDropZoneLabel(Zone.ShelfAndPhone).Contains(en?"Shelf only":"Только полка")&&shell.FileDropZoneLabel(Zone.Phone).Contains(en?"Unavailable":"Недоступно"),
                tag+" center explicitly Shelf-only and phone disabled");
            // Exercise the actual mounted drop tiles with synthetic future
            // availability facts. Production FileDropState remains Unavailable;
            // this is not a phone route and never reads the OLE payload.
            var zones=Field<ParallelFileDropZones>(shell,"fileDropZones");
            foreach(var phone in new[]{PhoneAvailability.ChooseRecipient,PhoneAvailability.SelectedRecipient})
            {
                bool choosing=phone==PhoneAvailability.ChooseRecipient;
                string hint=choosing?(en?"Choose phone":"Выбрать телефон"):(en?"Review phone":"Проверить телефон");
                var pending=new State(true,true,false,false,phone);
                zones.Present(pending,Zone.ShelfAndPhone); Layout("pending-"+phone+"-center");
                Check(shell.FileDropZoneAccepted(Zone.Shelf)&&shell.FileDropZoneAccepted(Zone.ShelfAndPhone)&&shell.FileDropZoneAccepted(Zone.Phone)&&
                    shell.FileDropZoneLabel(Zone.ShelfAndPhone).EndsWith(hint,StringComparison.Ordinal)&&shell.FileDropZoneLabel(Zone.Phone).EndsWith(hint,StringComparison.Ordinal),
                    tag+" synthetic "+phone+" both pending tiles describe the next review action");
                string middleFeedback=choosing?(en?"Shelf + choose phone, no send yet.":"Полка + выбор телефона, без отправки."):
                    (en?"Shelf + review phone, no send yet.":"Полка + проверка телефона, без отправки.");
                Check(shell.FileDropFeedback==middleFeedback&&shell.FileDropHover==Zone.ShelfAndPhone&&Bounds(Zone.Shelf)==left&&Bounds(Zone.ShelfAndPhone)==middle&&Bounds(Zone.Phone)==right,
                    tag+" synthetic "+phone+" center distinguishes Shelf plus phone review without changing hit regions");
                zones.Present(pending,Zone.Phone); Layout("pending-"+phone+"-right");
                string phoneFeedback=choosing?(en?"Choose a phone, no send yet.":"Выберите телефон, без отправки."):
                    (en?"Review phone, no send yet.":"Проверьте телефон, без отправки.");
                Check(shell.FileDropFeedback==phoneFeedback&&shell.FileDropHover==Zone.Phone&&zones.Hit(Center(right),shell.Body)==Zone.Phone,
                    tag+" synthetic "+phone+" right explicitly review only, no send");
                zones.Present(pending with{ShelfBusy=true},Zone.ShelfAndPhone);
                Check(!shell.FileDropZoneAccepted(Zone.Shelf)&&!shell.FileDropZoneAccepted(Zone.ShelfAndPhone)&&shell.FileDropZoneAccepted(Zone.Phone)&&
                    shell.FileDropFeedback==(en?"Wait for the Shelf operation to finish.":"Дождитесь завершения операции на полке."),
                    tag+" synthetic "+phone+" busy Shelf blocks both but not separate phone review");
            }
            var restored=shell.PreviewFileDrop(true,true,Center(middle));
            Check(restored.Route==Route.ShelfOnly&&restored.Feedback==Feedback.ShelfPhoneUnavailable&&!shell.FileDropZoneAccepted(Zone.Phone),
                tag+" actual route restores unavailable phone, center only local Shelf copy");
            var d=shell.PreviewFileDrop(true,true,Center(left));
            Check(d.Route==Route.ShelfOnly&&shell.FileDropHover==Zone.Shelf,tag+" left actual hit accepts local copy");Layout("left");
            d=shell.PreviewFileDrop(true,true,Center(middle));Layout("center");
            Check(d.Route==Route.ShelfOnly&&d.Feedback==Feedback.ShelfPhoneUnavailable&&
                shell.FileDropFeedback.Contains(en?"no phone":"без отправки")&&Bounds(Zone.Shelf)==left&&Bounds(Zone.Phone)==right,
                tag+" center accepted explicitly no phone and hover does not move tiles");
            d=shell.PreviewFileDrop(true,true,Center(right));Layout("right");
            Check(!d.Accepted&&shell.FileDropHover==Zone.Phone&&shell.FileDropFeedback.Contains(en?"not available":"недоступна"),tag+" right actual hit rejects unavailable sending");
            var gap=new Point((left.Right+middle.Left)/2,Center(left).Y);
            Check(!shell.PreviewFileDrop(true,true,gap).Accepted&&shell.FileDropHover==Zone.None,tag+" inter-zone gap rejects, no nearest fallback");
            Check(!shell.PreviewFileDrop(true,true,new Point(left.Left+.1,left.Top+.1)).Accepted,tag+" rounded visual corner is not a hidden rectangular target");
            _=shell.PreviewFileDrop(true,true,Center(left));int reads=0;
            var denied=shell.CommitFileDrop(true,true,Center(right),()=>{reads++;return [leftPath];});
            Check(!denied.Decision.Accepted&&denied.Completion==null&&reads==0&&!shell.Expanded&&!shell.FileDropActive,
                tag+" actual drop right cannot reuse stale left hover or read paths");
            double closedTarget=width.Target,closeStart=width.Value;shell.AdvancePresentationFrame(.05);double c1=width.Value;
            shell.AdvancePresentationFrame(.05);double c2=width.Value;shell.AdvancePresentationFrame(.05);double c3=width.Value;
            Check(closeStart>closedTarget&&closeStart-c1>c1-c2&&c1-c2>c2-c3&&c3>=closedTarget,tag+" cancellation collapses with fast then slower actual spring");
            shell.AdvancePresentationFrame(2);Layout("cancelled");

            Begin();var timer=Field<DispatcherTimer>(shell,"dragLeave");
            shell.QueueFileDragLeave();Check(timer.IsEnabled,tag+" real DragLeave schedules delayed cancellation");
            _=shell.PreviewFileDrop(true,true,Center(Bounds(Zone.Shelf)));Check(!timer.IsEnabled&&shell.FileDropActive,tag+" re-enter cancels pending leave");
            shell.QueueFileDragLeave();Await(()=>!shell.FileDropActive,tag+" actual leave timer restores original collapsed state");Check(!shell.Expanded,tag+" no copy on leave");
            shell.AdvancePresentationFrame(2);Layout("leave");
            Check(shell.TryFileDropFormat(()=>false,out bool unrelated)&&!unrelated&&!shell.FileDropActive&&!shell.Expanded,
                tag+" unrelated non-file format event with no active gesture remains unconsumed");
            Begin();_=shell.PreviewFileDrop(true,true,Center(Bounds(Zone.Shelf)));shell.QueueFileDragLeave();
            Check(!shell.TryFileDropFormat(()=>false,out bool vanished)&&!vanished&&!shell.FileDropActive&&!shell.Expanded&&
                shell.FileDropHover==Zone.None&&!timer.IsEnabled&&reads==0,tag+" current native FileDrop format flip immediately cancels collapsed-origin gesture, hover and leave timer without reading paths");
            Begin();Check(Escape(shell)&&!shell.FileDropActive&&!shell.Expanded&&reads==0,tag+" actual routed Escape cancels collapsed-origin gesture without native input");
            shell.AdvancePresentationFrame(2);Layout("format-cancelled");

            Begin();var result=shell.CommitFileDrop(true,true,Center(Bounds(Zone.Shelf)),()=>{reads++;return[leftPath];});
            Check(result.Decision.Route==Route.ShelfOnly&&result.Completion!=null&&reads==1&&shell.Expanded&&shell.SelectedTab==Capsule.CompactTab.Files,
                tag+" explicit left drop opens existing Shelf and reads payload only once");
            Check(shell.FileDropReceiptCurrent(result.Generation),tag+" exact accepted drop receipt is eligible only on its current Shelf route");
            shell.ShowCompactTab(Capsule.CompactTab.System,false,remember:false);shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);
            Check(!shell.FileDropReceiptCurrent(result.Generation),tag+" leaving and returning to Shelf cannot resurrect stale async receipt generation");
            Await(()=>result.Completion!.IsCompleted,tag+" actual synthetic Shelf import completes");
            var leftReceipt=result.Completion!.GetAwaiter().GetResult();
            Check(leftReceipt is {Saved:1,Failed:0}&&leftReceipt.Items[0].SavedPath==Path.Combine(destination.FullName,"left.txt")&&
                File.ReadAllText(leftReceipt.Items[0].SavedPath!)=="synthetic left"&&File.Exists(leftPath),tag+" left creates one exact owned copy and preserves original");
            Layout("after-left");

            Begin();var both=shell.CommitFileDrop(true,true,Center(Bounds(Zone.ShelfAndPhone)),()=>{reads++;return[centerPath];});
            Check(both.Decision.Route==Route.ShelfOnly&&both.Decision.Feedback==Feedback.ShelfPhoneUnavailable&&
                !both.Decision.RequiresPhoneConsent&&both.Completion!=null&&reads==2,tag+" center executes only local copy, no invented phone queue");
            Await(()=>both.Completion!.IsCompleted,tag+" center synthetic Shelf import completes");
            var centerReceipt=both.Completion!.GetAwaiter().GetResult();
            Check(centerReceipt is {Saved:1,Failed:0}&&centerReceipt.Items[0].SavedPath==Path.Combine(destination.FullName,"center.txt")&&
                File.ReadAllText(centerReceipt.Items[0].SavedPath!)=="synthetic center"&&File.Exists(centerPath),tag+" center creates exact second local copy");
            Begin();var oldHover=shell.TryFileDropFormat(()=>{shell.CancelFileDragGesture();shell.ShowDropTarget();return true;},out _);
            Check(!oldHover&&shell.FileDropActive,tag+" retired positive format query cannot modify replacement drag");
            shell.CancelFileDragGesture();Begin();
            var retiredAbsent=shell.TryFileDropFormat(()=>{shell.CancelFileDragGesture();shell.ShowDropTarget();return false;},out bool retiredFormat);
            Check(!retiredAbsent&&!retiredFormat&&shell.FileDropActive,tag+" retired absent-format callback cannot cancel replacement generation");
            shell.CancelFileDragGesture();Begin();
            var oldError=shell.TryFileDropFormat(()=>{shell.CancelFileDragGesture();shell.ShowDropTarget();throw new InvalidOperationException("synthetic format query");},out _);
            Check(!oldError&&shell.FileDropActive,tag+" retired format query exception cannot cancel replacement drag");
            shell.CancelFileDragGesture();Begin();
            var currentError=shell.TryFileDropFormat(()=>throw new InvalidOperationException("synthetic format query"),out _);
            Check(!currentError&&!shell.FileDropActive,tag+" current format query exception cancels own gesture");
            Begin();var old=shell.CommitFileDrop(true,true,Center(Bounds(Zone.Shelf)),()=>{shell.CancelFileDragGesture();shell.ShowDropTarget();return[leftPath];});
            Check(!old.Decision.Accepted&&old.Completion==null&&shell.FileDropActive,tag+" retired OLE payload callback cannot copy or cancel a replacement drag");
            shell.CancelFileDragGesture();
            Begin();var empty=shell.CommitFileDrop(true,true,Center(Bounds(Zone.Shelf)),()=>{reads++;return[];});
            Check(!empty.Decision.Accepted&&empty.Completion==null&&shell.Expanded&&shell.SelectedTab==Capsule.CompactTab.Files,
                tag+" empty payload rejects and preserves prior expanded Shelf state");
            Begin();shell.QueueFileDragLeave();int readCount=reads;
            Check(!shell.TryFileDropFormat(()=>false,out _)&&shell.Expanded&&shell.SelectedTab==Capsule.CompactTab.Files&&!shell.FileDropActive&&
                !timer.IsEnabled&&shell.FileDropHover==Zone.None&&reads==readCount,tag+" current format disappearance restores prior expanded Shelf, clears hover/timer and does not import");
            Begin();Check(Escape(shell)&&shell.Expanded&&shell.SelectedTab==Capsule.CompactTab.Files&&!shell.FileDropActive&&reads==readCount,
                tag+" routed Escape restores prior expanded Shelf without reading paths");

            var shelf=shell.Shelf;var busy=typeof(FileShelf).GetField("busy",Hidden)!;busy.SetValue(shelf,true);
            try
            {
                Begin();int priorReads=reads;var blocked=shell.CommitFileDrop(true,true,Center(Bounds(Zone.ShelfAndPhone)),()=>{reads++;return[leftPath];});
                Check(!blocked.Decision.Accepted&&reads==priorReads&&!shell.FileDropActive,tag+" busy local Shelf refuses actual center drop before reading payload");
            }
            finally{busy.SetValue(shelf,false);}
            var exporting=typeof(FileShelf).GetField("<Exporting>k__BackingField",Hidden)!;exporting.SetValue(shelf,true);
            try{Check(!shell.PreviewFileDrop(true,true,CurrentCenter()).Accepted&&!shell.FileDropActive,tag+" existing drag-out is never intercepted as a new import");}
            finally{exporting.SetValue(shelf,false);}
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,tag+" no native window, mouse or desktop hook used");
        }
        finally
        {
            shell.StopFeeds();shell.Close();
            // Clean only explicitly generated synthetic fixture files, never
            // recurse through a computed/user directory.
            foreach(var name in new[]{leftPath,centerPath,Path.Combine(destination.FullName,"left.txt"),Path.Combine(destination.FullName,"center.txt")})
                if(File.Exists(name))File.Delete(name);
            var incoming=Path.Combine(destination.FullName,".incoming");
            if(Directory.Exists(incoming)&&!Directory.EnumerateFileSystemEntries(incoming).Any())Directory.Delete(incoming);
            if(!sources.EnumerateFileSystemInfos().Any())sources.Delete();
            if(!destination.EnumerateFileSystemInfos().Any())destination.Delete();
            if(!fixture.EnumerateFileSystemInfos().Any())fixture.Delete();
        }
    }
    // Same actual Capsule/drop/page path as the ordinary check. Only explicitly
    // generated files and a disposable private parent are supplied, no window.
    static void RunLocalCandidate(Zone zone,bool cancelBeforeCopy,bool closeBeforeCopy=false,bool replaceBeforeCopy=false,bool offlineBeforeDrop=false,bool offlineBeforePrepare=false)
    {

        using var id=System.Security.Principal.WindowsIdentity.GetCurrent();
        var sid=id.User!;var acl=new System.Security.AccessControl.DirectorySecurity();
        acl.SetOwner(sid);acl.SetAccessRuleProtection(true,false);
        const System.Security.AccessControl.InheritanceFlags flags=System.Security.AccessControl.InheritanceFlags.ContainerInherit|
            System.Security.AccessControl.InheritanceFlags.ObjectInherit;
        acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.NetworkSid,null),
            System.Security.AccessControl.FileSystemRights.FullControl,flags,System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Deny));
        acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid,System.Security.AccessControl.FileSystemRights.FullControl,
            flags,System.Security.AccessControl.PropagationFlags.None,System.Security.AccessControl.AccessControlType.Allow));
        // Reuse the already audited private profile-root fixture boundary.
        // The general TEMP ancestor is not trusted on this machine.
        string profile=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd(Path.DirectorySeparatorChar);
        WinNotch.Integration.Connect.HelperPackageManifest.ValidateTrustedBase(profile);
        var fixture=new DirectoryInfo(Path.Combine(profile,"wnc-local-connect-"+Guid.NewGuid().ToString("N")));
        if(fixture.Exists)throw new InvalidOperationException("generated fixture root already exists");
        fixture.Create(acl);
        var firstDir=fixture.CreateSubdirectory("one");var secondDir=fixture.CreateSubdirectory("two");
        var shelfDir=fixture.CreateSubdirectory("shelf");
        string first=Path.Combine(firstDir.FullName,"one.txt"),second=Path.Combine(secondDir.FullName,"two.txt"),
            sibling=Path.Combine(firstDir.FullName,"unselected.txt"),anchor=Path.Combine(fixture.FullName,"private-anchor");
        File.WriteAllText(first,"first");File.WriteAllText(second,"second");File.WriteAllText(sibling,"not selected");
        new DirectoryInfo(anchor).Create(acl);
        using var owner=new WinNotch.Integration.Connect.LocalConnectCacheOwner(anchor,shelfDir.FullName);
        var shell=new Capsule(shelfDir.FullName,dismissOnOutsideClick:false){LocalPhoneCacheCandidate=owner};
        string tag=zone+"-"+(offlineBeforeDrop?"offline":offlineBeforePrepare?"offline-prepare":replaceBeforeCopy?"replace":closeBeforeCopy?"close":cancelBeforeCopy?"lock":"prepare");
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:true,Accent:6));
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
            shell.ShowDropTarget();shell.AdvancePresentationFrame(2);
            var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
            capture.Invoke(null,[shell,"local-connect-"+tag+"-drop",false,1.0,1024]);
            var hit=Center(shell.FileDropZoneBounds(zone)!.Value);
            Check(shell.PreviewFileDrop(true,true,hit).Feedback==Feedback.PrepareLocalCopy,"candidate "+tag+" local review not send");
            int reads=0;string[] paths=[first,second];
            if(offlineBeforeDrop)
            {
                // A generated local file marked OFFLINE simulates unsupported
                // storage metadata, not a real cloud provider. No recall test
                // or provider traffic is attempted. Restore our own flag only.
                var original=File.GetAttributes(first);
                try
                {
                    File.SetAttributes(first,original|FileAttributes.Offline);
                    Check((File.GetAttributes(first)&FileAttributes.Offline)!=0,"generated offline metadata simulation verified");
                    var rejected=shell.CommitFileDrop(true,true,hit,()=>{reads++;return paths;});
                    Check(!rejected.Decision.Accepted&&reads==1&&owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Empty&&
                        owner.InspectLocal().Usage.Bytes==0&&!Directory.EnumerateFileSystemEntries(anchor).Any(),
                        "candidate offline metadata rejected at drop before payload/cache");
                }
                finally{File.SetAttributes(first,original);}
                foreach(uint flag in new[]{(uint)FileAttributes.Offline,(uint)FileAttributes.ReparsePoint,0x40000u,0x80000u,0x100000u,0x400000u})
                    Check(!WinNotch.Integration.Connect.OwnedCacheRootLease.SelectedSource.SupportedRegularAttributes(flag),
                        "simulated offline/reparse/recall storage bit rejected before open");
                return;
            }
            var drop=shell.CommitFileDrop(true,true,hit,()=>{reads++;return paths;});
            Check(drop.Decision.RequiresPhoneConsent&&reads==1&&owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Review&&
                owner.Local.Names.SequenceEqual(new[]{"one.txt","two.txt"})&&owner.Local.Sizes.SequenceEqual(new long[]{5,6})&&!Directory.EnumerateFileSystemEntries(anchor).Any(),
                "candidate "+tag+" exact OLE selection reviewed before any cache creation");
            paths[0]=sibling; // mutate the source array, must not rebind the frozen selection
            var page=Field<ScrollViewer>(shell,"PageScroll").Content as ParallelConnectSendPage;
            Check(page!=null&&page.PrepareLocal.IsEnabled&&!page.Send.IsEnabled&&!page.Defer.IsEnabled&&owner.Snapshot.Peers.Count==0,
                "candidate "+tag+" existing inline send view has only local action");
            if(drop.Completion!=null)
            {
                Await(()=>drop.Completion.IsCompleted,"candidate "+tag+" independent Shelf completion");
                Check(drop.Completion.Result?.Saved==2&&owner.Local.ShelfSaved==2&&owner.Local.ShelfFailed==0,
                    "candidate "+tag+" center Shelf reports two copies independently");
                Pump();
            }
            else Check(!Directory.EnumerateFileSystemEntries(shelfDir.FullName).Any(),"candidate "+tag+" right does not copy Shelf");
            if(offlineBeforePrepare)
            {
                var original=File.GetAttributes(second);
                try
                {
                    File.SetAttributes(second,original|FileAttributes.Offline);
                    Check((File.GetAttributes(second)&FileAttributes.Offline)!=0,"generated second file marked offline only after metadata drop");
                    page!.PrepareLocal.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Await(()=>owner.Local.State is WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.ReviewChanged or
                        WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Failed or WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cached,
                        "candidate post-drop offline terminal");
                    Check(owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.ReviewChanged&&
                        owner.InspectLocal().Usage.Batches==0&&!Directory.EnumerateFileSystemEntries(anchor).Any()&&owner.Snapshot.Draft==null,
                        "candidate post-drop offline file requires new review, no cache or approved send");
                }
                finally{File.SetAttributes(second,original);}
            }
            else if(replaceBeforeCopy)
            {
                // Preserve both exact generated objects. Same name, same bytes,
                // same length; the original is renamed, not deleted.
                var old=owner.Local;string moved=Path.Combine(firstDir.FullName,"previous.txt");
                File.Move(first,moved);File.WriteAllText(first,"first");
                page!.PrepareLocal.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Await(()=>owner.Local.State is WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.ReviewChanged or
                    WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Failed or WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cached,
                    "candidate changed-source terminal");
                Pump();
                Check(owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.ReviewChanged&&
                    owner.InspectLocal().Usage.Batches==0&&!Directory.EnumerateFileSystemEntries(anchor).Any()&&
                    !page.PrepareLocal.IsEnabled&&owner.Snapshot.Draft==null&&
                    Field<StackPanel>(page,"localPanel").Children.OfType<TextBlock>().Any(t=>t.Text.Contains("drop the files again",StringComparison.Ordinal)),
                    "candidate same-byte replacement rejected before any cache and renewed review displayed");
                Check(File.ReadAllText(moved)=="first"&&File.ReadAllText(first)=="first"&&File.ReadAllText(second)=="second",
                    "candidate replacement and original generated objects untouched");
                shell.ClosePage();
                Check(owner.CanOffer&&!page.PrepareLocalAsync().GetAwaiter().GetResult(),"retired old view cannot confirm replacement; new drag permitted");
                shell.ShowDropTarget();shell.AdvancePresentationFrame(2);
                capture.Invoke(null,[shell,"local-connect-"+tag+"-renewed-drop",false,1.0,1024]);
                hit=Center(shell.FileDropZoneBounds(zone)!.Value);
                var fresh=shell.CommitFileDrop(true,true,hit,()=>[first,second]);
                var renewed=Field<ScrollViewer>(shell,"PageScroll").Content as ParallelConnectSendPage;
                Check(fresh.Decision.RequiresPhoneConsent&&owner.Local.Nonce!=old.Nonce&&owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Review&&
                    renewed?.PrepareLocal.IsEnabled==true&&!Directory.EnumerateFileSystemEntries(anchor).Any(),
                    "candidate renewed exact drop requires separate explicit confirmation");
                renewed!.PrepareLocal.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Await(()=>owner.Local.State is WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cached or
                    WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Failed or WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.ReviewChanged,
                    "candidate renewed source terminal");
                Check(owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cached&&owner.InspectLocal().Usage.Bytes==11&&
                    owner.InspectLocal().Result?.Manifest?.Entries.Count==2,"candidate new identity copied only after renewed drop and consent");
            }
            else if(closeBeforeCopy)
            {
                shell.ClosePage();
                Check(!page!.PrepareLocalAsync().GetAwaiter().GetResult()&&
                    owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cancelled&&
                    !Directory.EnumerateFileSystemEntries(anchor).Any(),"candidate "+tag+" closed page cannot replay local consent");
            }
            else if(cancelBeforeCopy)
            {
                shell.ClipboardTemplateSessionChanged(Microsoft.Win32.SessionSwitchReason.SessionLock);
                Check(!page!.PrepareLocalAsync().GetAwaiter().GetResult()&&
                    owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cancelled&&
                    !Directory.EnumerateFileSystemEntries(anchor).Any(),"candidate "+tag+" immediate physical lock revokes displayed local consent");
            }
            else
            {
                page!.PrepareLocal.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Await(()=>owner.Local.State is WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cached or
                    WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Failed or WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Retained or WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.ReviewChanged,
                    "candidate "+tag+" actual cache worker terminal");
                Pump();
                var proof=owner.InspectLocal();
                Check(owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Cached&&proof.Result?.Owned==true&&
                    proof.Usage.Bytes==11&&proof.Result.Manifest!.WireFiles.Select(f=>f.Name).SequenceEqual(new[]{"one.txt","two.txt"})&&
                    proof.Result.Manifest.Entries.Select(e=>File.ReadAllText(e.Path)).SequenceEqual(new[]{"first","second"})&&
                    File.ReadAllText(sibling)=="not selected"&&File.ReadAllText(first)=="first"&&File.ReadAllText(second)=="second",
                    "candidate "+tag+" exact selected ordinary files copied, independent parents and preserved sibling");
                Check(owner.Snapshot.Draft?.Files.Count==2&&owner.Snapshot.Peers.Count==0&&!page.Send.IsEnabled&&!page.Defer.IsEnabled&&
                    owner.Snapshot.Queue.Count==0,"candidate "+tag+" cache readiness cannot fabricate transport consent or queued job");
                Check(!page.PrepareLocalAsync().GetAwaiter().GetResult()&&owner.InspectLocal().Usage.Bytes==11,
                    "candidate "+tag+" repeated prepare cannot duplicate the held batch");
                page.CancelLocal.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));Pump();
                Check(owner.Local.State==WinNotch.Integration.Connect.LocalConnectCacheOwner.Phase.Retained&&owner.InspectLocal().Usage.Bytes==11,
                    "candidate "+tag+" cancel invalidates local draft and retains charged cache");
            }
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"candidate "+tag+" no native window or physical input");
        }
        finally
        {
            shell.StopFeeds();shell.Close();owner.Dispose();
            // Do not guess deletion authority from a path, receipt or matching
            // digest. A same-byte replacement or re-bound ancestor is possible
            // once handles retire. Preserve these tiny generated fixtures until
            // separately verified exact-handle cleanup, even after cancellation.
            // This path is diagnostic only and never a recovery/delete permit.
            Console.WriteLine("Preserved generated local-cache fixture: "+fixture.FullName);
        }
    }
    internal static void RunLocal()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try{RunLocalCandidate(Zone.Phone,false);RunLocalCandidate(Zone.ShelfAndPhone,false);RunLocalCandidate(Zone.Phone,true);RunLocalCandidate(Zone.Phone,false,true);RunLocalCandidate(Zone.Phone,false,replaceBeforeCopy:true);RunLocalCandidate(Zone.Phone,false,offlineBeforeDrop:true);RunLocalCandidate(Zone.Phone,false,offlineBeforePrepare:true);
            Console.WriteLine($"Local phone cache capsule: {checks} checks passed (generated only; no network)");}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }

    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try{RunRoute(true,false,1);RunRoute(false,true,1.25);RunRoute(true,true,1.5);Console.WriteLine($"File drop capsule: {checks} checks passed");}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }
}
