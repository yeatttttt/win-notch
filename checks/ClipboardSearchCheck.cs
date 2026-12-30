using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using S=WinNotch.Widgets.ClipBoardPage.Snippet;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using MenuItem=System.Windows.Controls.MenuItem;
using Border=System.Windows.Controls.Border;

internal static class ClipboardSearchCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool ok,string label)
    {if(!ok)throw new InvalidOperationException("Clipboard search: "+label);checks++;Console.WriteLine("OK clipboard search "+label);}
    static T Field<T>(object source,string name)=>(T)source.GetType().GetField(name,Hidden)!.GetValue(source)!;
    static IEnumerable<T> Find<T>(DependencyObject source)where T:DependencyObject
    {
        if(source is T item)yield return item;
        foreach(var child in LogicalTreeHelper.GetChildren(source).OfType<DependencyObject>())
            foreach(var value in Find<T>(child))yield return value;
    }
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    static void Menu(MenuItem m)=>m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,m));
    sealed class FakeFocus:IKeyboardActivationHost
    {
        public nint Handle=>101;public nint Foreground{get;set;}=201;
        internal int Calls;
        public bool SetActivatable(bool enabled)=>true;
        public bool Activate(nint target){Calls++;Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>new(target,(uint)target,42);
    }
    static S ImageFixture()
    {
        var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{1,2,3,255},4);bitmap.Freeze();
        return ClipBoardPage.FromImage(bitmap)!;
    }
    static void Pure()
    {
        var favorite=new S("Текст Needle",ClipboardGroupCatalog.Work,true);favorite.BlockCloud();
        var later=new S("needle in notes",0,false);var image=ImageFixture();
        S[] source=[favorite,image,later];
        var result=ClipboardTextSearch.Project(source,0,"nEEdle");
        Check(result.Rows.Select(r=>r.Item).SequenceEqual(new[]{favorite,later})&&ReferenceEquals(result.Rows[0].Item,favorite)&&result.Rows[0].Item.CloudRestricted&&
            !result.AllowCategoryClear&&result.GroupCount==3,"literal case-insensitive matches preserve actual order, identity and cloud restriction");
        Check(ClipboardTextSearch.Project(source,ClipboardGroupCatalog.Work,"ТЕКСТ").Rows.Single().Item==favorite,"Cyrillic and current group intersect");
        Check(ClipboardTextSearch.Project(source,0,image.Text).Status==ClipboardSearchStatus.NoMatches,"image identity/hash excluded without OCR");
        Check(ClipboardTextSearch.Project(source,0," ").Rows.Count==2&&!ClipboardTextSearch.Project(source,0," ").AllowCategoryClear,"nonempty whitespace literal, never a clear-all query");
        Check(ClipboardTextSearch.Project(source,0,new string('x',257)).Status==ClipboardSearchStatus.InvalidQuery&&
            ClipboardTextSearch.Project(source,0,"").Rows.Select(r=>r.Item).SequenceEqual(source)&&ClipboardTextSearch.Project(source,0,"").AllowCategoryClear,
            "overlong query rejected and empty query restores all exact entries");
        Check(ClipboardTextSearch.Project(Enumerable.Repeat(later,51).ToArray(),0,"needle").Status==ClipboardSearchStatus.SourceUnavailable&&
            ClipboardTextSearch.Project([new S(new string('n',32001),0,false)],0,"n").Status==ClipboardSearchStatus.SourceUnavailable,
            "unexpected oversized history fails closed");
    }

    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(10));var dispatcher=Dispatcher.CurrentDispatcher;var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);bounded.GetAwaiter().GetResult();
    }

    static void Route(string folder,bool en,bool portrait,double dpi)
    {
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        var fake=new FakeFocus();var lease=new KeyboardInputLease(fake);shell.KeyboardInputFixture=lease;
        var source=Field<List<S>>(shell,"clips");
        var restricted=new S(new string('x',145)+" Needle Текст protected original",ClipboardGroupCatalog.Work,true);restricted.BlockCloud();
        var ordinary=new S("needle ordinary",0,false);var image=ImageFixture();var other=new S("different",ClipboardGroupCatalog.Work,false);
        source.AddRange(new[]{restricted,image,ordinary,other});
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
            shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,explicitRoute:true);
            var view=(TransferPage)shell.CurrentWidget!;var page=view.Clipboard;
            var key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
            var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
            void Layout(string phase)=>capture.Invoke(null,[shell,"clipboard-search-"+key+"-"+phase,portrait,dpi,null]);
            Button B(string tag)=>Find<Button>(page).Single(b=>Equals(b.Tag,tag));
            Button Tab(int id)=>Find<Button>(page).Single(b=>Equals(b.Tag,id));
            MenuItem Clear(int id)=>Tab(id).ContextMenu!.Items.OfType<MenuItem>().Single(m=>Equals(m.Tag,"group-clear"));
            Button[] Rows()=>Find<Button>(page).Where(b=>Equals(b.Tag,"clip-row")).ToArray();
            Layout("browse");
            Check(!page.SearchOpen&&Rows().Length==4&&fake.Calls==0,"actual Clipboard route begins browsing, no passive focus");
            var oldClear=Clear(ClipboardGroupCatalog.Work);var oldBrowseRow=Rows()[0];
            Click(B("clip-search-open"));Layout("active");
            var input=page.SearchInput!;
            Check(page.SearchOpen&&input.IsUndoEnabled==false&&input.MaxLength==256&&input.ActualHeight>=28&&
                AutomationProperties.GetName(input).Length>0&&lease.Owns(page),"explicit search acquires actual Clipboard keyboard owner, input bounded and accessible");
            Check(shell.PlanKeyboardPointer(input)?.Owner==page,"actual search input pointer uses existing scoped lease route");
            void Query(string value)
            {
                var provider=(IValueProvider)new TextBoxAutomationPeer(input).GetPattern(PatternInterface.Value)!;
                provider.SetValue(value);
            }
            int writes=0;string? copied=null;bool noCloud=false;
            page.ClipboardPublisherFixture=data=>{writes++;copied=data.GetText();noCloud=ClipboardHistoryPublication.HasNoCloudDword(data);};
            Query("nEEdle");Layout("results");
            Check(page.SearchBlocksBulkClear&&Rows().Length==2&&Find<TextBlock>(Rows()[0]).Any(t=>t.Text.Contains("Needle"))&&source.Count==4,
                "actual UIA query filters rendered original text rows and previews a distant match without altering source");
            var current=Rows()[0];Click(current);Await(page.LastCopyCompletion);
            var menu=current.ContextMenu!;menu.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.ContextMenu.OpenedEvent,menu));
            var staleRowMenu=menu.Items.OfType<MenuItem>().Last();
            var activeGroupMenu=Tab(ClipboardGroupCatalog.Work).ContextMenu!;
            var staleRename=activeGroupMenu.Items.OfType<MenuItem>().Single(m=>Equals(m.Tag,"group-rename"));
            Check(writes==1&&copied==restricted.Text&&noCloud,"actual filtered row copies complete original protected text through private OLE DWORD-zero publication");
            Click(oldBrowseRow);Await(page.LastCopyCompletion);Check(writes==1,"retired browse row cannot perform stale copy");
            Check(!B("clear-category").IsEnabled&&!Clear(ClipboardGroupCatalog.Work).IsEnabled,"search disables header and all group bulk-clear commands");
            Menu(Clear(ClipboardGroupCatalog.Work));Menu(oldClear);Click(B("clear-category"));
            Check(Field<int>(page,"group")==ClipboardGroupCatalog.All&&!page.ClearDialogOpen&&source.Count==4,"stale/current clear callbacks cannot switch category or bypass search guard");
            Query("no match");Layout("empty");
            Menu(staleRowMenu);Menu(staleRename);Check(source.Count==4&&Field<TextBox?>(page,"nameEditor")==null,"retired row and group menu callbacks cannot act after a later query edit");
            Check(page.SearchBlocksBulkClear&&Rows().Length==0&&!B("clear-category").IsEnabled&&!page.ClearDialogOpen,
                "zero-match query also forbids bulk clear");
            Click(current);Await(page.LastCopyCompletion);Check(writes==1,"retired filtered row cannot copy after a new query");
            Query(image.Text);Check(Rows().Length==0,"actual search never matches image hash");
            Query("ТЕКСТ");Check(Rows().Length==1,"actual Cyrillic search");
            Query(" ");Check(Rows().Length==2,"actual literal whitespace search");
            input.Text=new string('x',257);Check(page.SearchBlocksBulkClear&&input.Text.Length<=256&&Rows().Length==0,"oversized automation value never retained or authorizes clear");
            Click(B("clip-search-reset"));Layout("reset");
            Check(page.SearchOpen&&input.Text.Length==0&&!page.SearchBlocksBulkClear&&Rows().Length==4&&B("clear-category").IsEnabled,
                "clear search restores exact browsing and existing clear eligibility");
            Menu(oldClear);
            Check(!page.ClearDialogOpen&&Field<int>(page,"group")==ClipboardGroupCatalog.All,"old menu ticket cannot become authorized again after search reset");
            Query("needle");Click(Tab(ClipboardGroupCatalog.Work));Layout("category");
            Check(!page.SearchOpen&&page.SearchQuery.Length==0&&Rows().Length==2&&Field<int>(page,"group")==ClipboardGroupCatalog.Work,
                "category change clears search and shows only chosen group");
            Click(B("clip-search-open"));Query("needle");
            source.Insert(0,new S("Needle fresh capture",ClipboardGroupCatalog.Work,false));
            page.Render();Check(page.SearchOpen&&input.Text=="needle"&&Rows().Length==2&&lease.Owns(page),"synthetic capture refresh updates same active query without stealing focus");
            shell.ShowCompactTab(Capsule.CompactTab.Files,false,explicitRoute:true);Check(!page.SearchOpen&&page.SearchQuery.Length==0&&input.Text.Length==0,"Files pane switch scrubs query and undo state");
            shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,explicitRoute:true);Layout("returned");Check(Rows().Length==3&&!page.SearchOpen,"return to Clipboard has fresh ordinary browsing");
            Click(B("clip-search-open"));Query("needle");shell.Toggle();
            Check(!page.SearchOpen&&input.Text.Length==0&&lease.Owner==null&&Rows().Length==0,"collapse clears query and row references, releases input lease");
            shell.OpenCollapsedSection(Capsule.CompactTab.Clipboard);Layout("reopened");
            Check(!page.SearchOpen&&Rows().Length==3,"reopen restores saved category without a retired query");
            Click(B("clip-search-open"));Query("needle");
            shell.ShowCompactTab(Capsule.CompactTab.System,false,remember:false);
            Check(!page.SearchOpen&&input.Text.Length==0&&Rows().Length==0&&lease.Owner==null,"switching sections retires search refs and input");
            shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,explicitRoute:true);Layout("browse-return");
            Click(B("clip-search-open"));Query("needle");
            var options=new Options(new Preferences(SectionFirst:true,AutoClipboard:false,English:en),shell.Feeds,startupReader:()=>Task.FromResult(false),
                persist:(_,_,_)=>throw new InvalidOperationException("fixture must not save"),
                vaultReader:()=>Task.FromResult(WinNotch.Voice.ObsidianNotes.ReadVaultSetting(Path.Combine(folder,"fixture-vault.txt"))),cityReader:()=>Task.FromResult(""));
            shell.OpenPage("Settings",options);
            // Detached roots do not receive real visibility changes. Exercise
            // the same retirement callback which the actual hidden pane sees.
            page.RetireSearchSurface();
            Check(!page.SearchOpen&&input.Text.Length==0&&Rows().Length==0,"opening Settings scrubs hidden Clipboard search surface");
            shell.ClosePage();
            Check(Rows().Length==3&&!page.SearchOpen,"contextual Back restores ordinary Clipboard synchronously, without old query");
            Click(B("clip-search-open"));Query("needle");
            var lastRow=Rows()[0];var sessionQueue=new Queue<Action>();Microsoft.Win32.SessionSwitchEventHandler? notify=null;
            int subscribes=0,unsubscribes=0;
            using(var notification=new SessionPrivacySubscription(handler=>{subscribes++;notify=handler;},
                handler=>{if(notify==handler){unsubscribes++;notify=null;}},sessionQueue.Enqueue,shell.SetClipboardSessionLocked))
            {
                var oldNotify=notify!;int beforeCalls=fake.Calls;
                oldNotify(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));
                Check(sessionQueue.Count==1&&page.SearchOpen,"fake Windows SessionLock schedules actual privacy route on its owner dispatcher");
                sessionQueue.Dequeue()();
                Check(shell.ClipboardSessionLocked&&!page.SearchOpen&&input.Text.Length==0&&Rows().Length==0&&source.Count==5&&
                    lease.Owner==null&&fake.Calls==beforeCalls,"session lock clears search/query/undo/row references without history loss or foreground activation");
                Click(B("clip-search-open"));view.SelectFiles(true);view.SelectFiles(false);Click(lastRow);
                Check(!page.SearchOpen&&Rows().Length==0&&writes==1,"locked route cannot remount search or issue stale result copy");
                oldNotify(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock));sessionQueue.Dequeue()();
                Check(!shell.ClipboardSessionLocked&&!page.SearchOpen&&Rows().Length==3&&fake.Calls==beforeCalls,"session unlock restores only ordinary browse on current route, without focus activation");
                shell.ShowCompactTab(Capsule.CompactTab.System,false,remember:false);
                oldNotify(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));sessionQueue.Dequeue()();
                oldNotify(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock));sessionQueue.Dequeue()();
                Check(Rows().Length==0&&!page.SearchOpen,"unlock on another section never remounts hidden Clipboard rows");
                shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,explicitRoute:true);Layout("unlock-return");
                oldNotify(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));
                notification.Dispose();sessionQueue.Dequeue()();
                oldNotify(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));
                Check(!shell.ClipboardSessionLocked&&sessionQueue.Count==0&&subscribes==1&&unsubscribes==1&&notify==null,
                    "session privacy subscription unhooks once and rejects queued or late disposed events");
            }
            Click(B("clip-search-open"));Query("needle");fake.Foreground=202;var calls=fake.Calls;
            typeof(Window).GetMethod("OnDeactivated",Hidden)!.Invoke(shell,[EventArgs.Empty]);
            Check(!page.SearchOpen&&input.Text.Length==0&&fake.Foreground==202&&fake.Calls==calls&&lease.Owner==null,
                "actual Deactivated path scraps query without stealing another app foreground");
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual desktop HWND or input hook");
        }
        finally{shell.StopFeeds();shell.Close();}
    }

    internal static void Run()
    {
        checks=0;Pure();var previous=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());var folder=Directory.CreateTempSubdirectory("WinNotch-clipboard-search-");
        try
        {
            Route(folder.FullName,false,false,1);
            Route(folder.FullName,true,true,1.5);
            Route(folder.FullName,false,true,1.25);
        }
        finally{foreach(var file in folder.GetFiles())file.Delete();folder.Delete(true);SynchronizationContext.SetSynchronizationContext(previous);}
        Console.WriteLine($"OK {checks} production Clipboard search checks (synthetic only)");
    }
}