using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;

internal static class ClipboardTemplateCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool ok,string label)
    {if(!ok)throw new InvalidOperationException("Clipboard templates: "+label);checks++;Console.WriteLine("OK clipboard templates "+label);}
    static IEnumerable<T> Find<T>(DependencyObject source)where T:DependencyObject
    {
        if(source is T item)yield return item;
        foreach(var child in LogicalTreeHelper.GetChildren(source).OfType<DependencyObject>())
            foreach(var value in Find<T>(child))yield return value;
    }
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    sealed class FakeFocus:IKeyboardActivationHost
    {
        public nint Handle=>101;public nint Foreground{get;set;}=201;
        public bool SetActivatable(bool enabled)=>true;
        public bool Activate(nint target){Foreground=target;return true;}
        public KeyboardWindowIdentity? Identify(nint target)=>new(target,(uint)target,42);
    }
    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(10));var dispatcher=Dispatcher.CurrentDispatcher;var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);bounded.GetAwaiter().GetResult();
    }
    static void Pure()
    {
        var model=ClipboardTemplate.Parse("Shipping","Hello {{Name}}, order {{номер}} from {{name}}")!;
        Check(model!=null&&model.Fields.SequenceEqual(new[]{"Name","номер"}),"named repeated fields are case-insensitively canonical and ordered");
        Check(model!.Fill(new Dictionary<string,string>{{"Name","Alex"},{"номер","42"}})=="Hello Alex, order 42 from Alex","fill substitutes every occurrence, Unicode supported");
        Check(model.Fill(new Dictionary<string,string>{{"Name","{{not_code}}"},{"номер","42"}})=="Hello {{not_code}}, order 42 from {{not_code}}","filled input is literal, never a macro");
        Check(model.Fill(new Dictionary<string,string>{{"Name","Alex"}})==null&&model.Fill(new Dictionary<string,string>{{"Name"," "},{"номер","x"}})==null,"missing and blank fill values cannot publish");
        foreach(var invalid in new[]{"plain","{{}}","{{bad id}}","{{a","}}","{{{{a}}}}","{{1name}}","{{a}} }}"})
            Check(ClipboardTemplate.Parse("Example",invalid)==null,"invalid grammar fails closed");
        Check(ClipboardTemplate.Parse("Example",string.Concat(Enumerable.Range(0,9).Select(i=>"{{a"+i+"}}")))==null&&
            ClipboardTemplate.Parse("Example",new string('x',4097))==null&&ClipboardTemplate.Parse(new string('t',61),"{{a}}")==null,
            "skeleton bounds checked before retention");
        Check(model.Fill(new Dictionary<string,string>{{"Name",new string('x',1025)},{"номер","a"}})==null,"fill value cap enforced");
        var many=ClipboardTemplate.Parse("Large",string.Concat(Enumerable.Repeat("{{a}}",20)))!;
        Check(many.Fill(new Dictionary<string,string>{{"a",new string('x',1024)}})==null,"expanded output cap enforced");
        var store=new ClipboardTemplateSession();Check(store.Add(model)&&!store.Add(model),"duplicate session names rejected");
        for(int i=1;i<ClipboardTemplateSession.Capacity;i++)Check(store.Add(ClipboardTemplate.Parse("T"+i,"{{a}}")!),"bounded session insertion");
        Check(!store.Add(ClipboardTemplate.Parse("Overflow","{{a}}")!)&&store.Remove(model)&&!store.Remove(model),"session count bound and explicit deletion");
    }
    static void Admission()
    {
        var gate=new ClipboardTemplateCopyGate();var first=gate.Reserve()!;
        Check(gate.Reserve()==null&&gate.IsPending(first),"only one reservation before any worker submission");
        Check(gate.Revoke(first)==ClipboardTemplateCopyGate.Revocation.PendingCancelled&&!gate.Admit(first),"pending cancellation denies pre-publication admission");
        var second=gate.Reserve()!;gate.Complete(first);
        Check(gate.IsPending(second),"late completion from revoked reservation cannot release new ticket");
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        bool admitted=false;
        var held=Task.Run(()=>{admitted=gate.Admit(second);entered.Set();if(admitted)release.Wait(TimeSpan.FromSeconds(10));gate.Complete(second);});
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(10))&&admitted,"held writer enters admission once");
            Check(gate.Revoke(second)==ClipboardTemplateCopyGate.Revocation.AlreadyWriting&&gate.Reserve()==null,"admitted irreversible writer owns slot; cancel cannot admit a second writer");
            gate.SessionEvent(true);gate.SessionEvent(false);gate.ApplySessionState(false);
            Check(gate.Reserve()==null,"physical lock revokes and old unlock cannot rearm before UI retirement");
        }
        finally{release.Set();held.GetAwaiter().GetResult();}
        Check(gate.Reserve()==null,"completion does not bypass undispatched lock retirement");
        gate.ApplySessionState(true);gate.ApplySessionState(false);var after=gate.Reserve()!;
        Check(after!=null&&gate.IsPending(after),"only latest retired UI unlock admits fresh request");gate.Revoke(after);
        var queued=gate.Reserve()!;gate.SessionEvent(true);Check(!gate.Admit(queued)&&gate.Reserve()==null,"lock event synchronously revokes queued pre-admission writer");
        gate.SessionEvent(false);gate.ApplySessionState(true);gate.ApplySessionState(false);gate.Complete(queued);
    }
    static void Route(string folder,bool en,bool portrait,double dpi)
    {
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        var lease=new KeyboardInputLease(new FakeFocus());shell.KeyboardInputFixture=lease;
        var source=(List<ClipBoardPage.Snippet>)typeof(Capsule).GetField("clips",Hidden)!.GetValue(shell)!;
        source.Add(new("fixture history",0,true));
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
            shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,explicitRoute:true);
            var view=(TransferPage)shell.CurrentWidget!;var page=view.Clipboard;
            var key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
            var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
            void Layout(string phase)=>capture.Invoke(null,[shell,"clipboard-template-"+key+"-"+phase,portrait,dpi,null]);
            Button B(string tag)=>Find<Button>(page).Single(b=>Equals(b.Tag,tag));
            TextBox T(string tag)=>Find<TextBox>(page).Single(t=>Equals(t.Tag,tag));
            int writes=0;string? copied=null;bool both=false;
            page.ClipboardPublisherFixture=data=>{writes++;copied=data.GetText();both=ClipboardHistoryPublication.HasNoCloudDword(data)&&ClipboardHistoryPublication.HasNoHistoryDword(data);};
            Click(B("clip-search-open"));page.SearchInput!.Text="fixture";var staleHistory=B("clip-row");
            Click(B("clip-templates"));Layout("list");
            Check(!page.SearchOpen&&page.SearchInput.Text==""&&lease.Owner==null,"opening Templates retires search without restoring an old foreground");Check(page.TemplateEditorOpen&&source.Count==1,"actual Clipboard route opens inline session template list");
            Click(staleHistory);Await(page.LastCopyCompletion);Check(writes==0,"history action retired while template editor is open");
            Click(B("clip-template-new"));Layout("editor");
            var title=T("clip-template-title");var body=T("clip-template-body");
            Check(!title.IsUndoEnabled&&!body.IsUndoEnabled&&body.MaxLength==ClipboardTemplate.MaxBody&&!B("clip-template-save").IsEnabled&&lease.Owns(page),"editor input bounded, accessible scoped keyboard lease");
            title.Text="Demo delivery";body.Text="Hi {{name}}, order {{id}}, again {{Name}}";
            Check(B("clip-template-save").IsEnabled,"valid user-authored template ready");
            Click(B("clip-template-save"));Check(title.Text==""&&body.Text=="","saved skeleton clears editor text and old controls");
            Click(B("clip-template-use"));var fields=Find<TextBox>(page).Where(t=>Equals(t.Tag,"clip-template-field")).ToArray();
            Check(fields.Length==2&&fields.All(f=>!f.IsUndoEnabled&&f.MaxLength==ClipboardTemplate.MaxValue)&&!B("clip-template-copy").IsEnabled,"one field per distinct name and no incomplete copy");
            Check(fields.All(f=>f.CommandBindings.Cast<System.Windows.Input.CommandBinding>().Count(x=>x.Command==System.Windows.Input.ApplicationCommands.Copy||x.Command==System.Windows.Input.ApplicationCommands.Cut)==2),"filled input cannot bypass protected result Copy through default Cut/Copy commands");
            fields[0].Text="Synthetic";fields[1].Text="42";Layout("filled");
            var stale=B("clip-template-copy");
            var copyBounds=stale.TransformToAncestor(page).TransformBounds(new Rect(stale.RenderSize));
            Check(stale.ActualHeight>=20&&copyBounds.Left>=0&&copyBounds.Right<=page.ActualWidth+.5&&copyBounds.Bottom<=page.ActualHeight+.5,"Copy remains inside visible capsule action lane");
            Check(Find<TextBlock>(page).Single(t=>Equals(t.Tag,"clip-template-preview")).Text=="Hi Synthetic, order 42, again Synthetic"&&writes==0,"actual repeated-name preview before explicit copy");
            Click(stale);Await(page.LastCopyCompletion);
            Check(writes==1&&both&&copied=="Hi Synthetic, order 42, again Synthetic"&&fields.All(f=>f.Text=="")&&source.Count==1,"explicit copy uses BOTH verified private OLE DWORD-zero flags, then clears fields without history insertion");
            Click(stale);Await(page.LastCopyCompletion);Check(writes==1,"stale fill copy cannot publish again");
            Click(B("clip-template-use"));fields=Find<TextBox>(page).Where(t=>Equals(t.Tag,"clip-template-field")).ToArray();
            Check(fields.All(f=>f.Text==""),"new use never inherits values");
            fields[0].Text="discard";fields[1].Text="this";stale=B("clip-template-copy");
            Click(B("clip-template-cancel"));Check(fields.All(f=>f.Text=="")&&writes==1,"cancel scrubs fields without publishing");
            Click(B("clip-template-use"));fields=Find<TextBox>(page).Where(t=>Equals(t.Tag,"clip-template-field")).ToArray();fields[0].Text="private";
            shell.SetClipboardSessionLocked(true);
            Check(!page.TemplateEditorOpen&&fields.All(f=>f.Text=="")&&lease.Owner==null,"session lock retires editor and releases scoped focus");
            Click(stale);Await(page.LastCopyCompletion);Check(writes==1,"retired action remains blocked when locked");
            shell.SetClipboardSessionLocked(false);
            // Deterministic queued worker: the real private publication path
            // runs only once this fixture releases the pre-admission work.
            var workerQueue=new Queue<(Func<bool> Work,TaskCompletionSource<bool> Completion)>();
            page.TemplateWorkerFixture=work=>{var tcs=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);workerQueue.Enqueue((work,tcs));return tcs.Task;};
            void ReleaseWorker()
            {
                var job=workerQueue.Dequeue();var completion=page.LastCopyCompletion;
                try{job.Completion.TrySetResult(job.Work());}catch(Exception ex){job.Completion.TrySetException(ex);}
                Await(completion);
            }
            TextBox[] FillFields(string name)
            {
                Click(B("clip-template-use"));
                var inputs=Find<TextBox>(page).Where(t=>Equals(t.Tag,"clip-template-field")).ToArray();
                inputs[0].Text=name;inputs[1].Text="42";return inputs;
            }
            Click(B("clip-templates"));fields=FillFields("old");
            var firstCopy=B("clip-template-copy");Click(firstCopy);Click(firstCopy);
            Check(workerQueue.Count==1&&!firstCopy.IsEnabled&&fields.All(f=>!f.IsEnabled)&&!B("clip-template-remove").IsEnabled&&B("clip-template-cancel").IsEnabled,"pending copy is single flight and disables inputs plus destructive actions");
            fields[0].Text="new";ReleaseWorker();
            Check(writes==1&&fields.All(f=>f.IsEnabled)&&B("clip-template-copy").IsEnabled,"late field edit revokes pending old text without publication");
            Click(B("clip-template-copy"));ReleaseWorker();Check(writes==2&&copied=="Hi new, order 42, again new"&&both,"fresh copy publishes only the updated preview");
            fields=FillFields("cancel");Click(B("clip-template-copy"));Click(B("clip-template-cancel"));ReleaseWorker();
            Check(writes==2&&fields.All(f=>f.Text==""),"cancel before admission blocks writer and clears pending fields");
            fields=FillFields("locked");Click(B("clip-template-copy"));
            var sessionQueue=new Queue<Action>();Microsoft.Win32.SessionSwitchEventHandler? notify=null;
            using(var notification=new SessionPrivacySubscription(handler=>notify=handler,handler=>notify=null,
                sessionQueue.Enqueue,shell.SetClipboardSessionLocked,shell.ClipboardTemplateSessionChanged))
            {
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));
                Check(sessionQueue.Count==1&&page.TemplateEditorOpen&&!shell.ClipboardSessionLocked,"actual session event posts UI lock but synchronously revokes pending admission");
                ReleaseWorker();Check(writes==2,"pre-dispatch lock blocks queued private OLE writer");
                sessionQueue.Dequeue()();Check(!page.TemplateEditorOpen&&fields.All(f=>f.Text==""),"dispatched lock scrubs editor after synchronous revoke");
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock));sessionQueue.Dequeue()();
            }
            Click(B("clip-templates"));fields=FillFields("retire");Click(B("clip-template-copy"));
            shell.ShowCompactTab(Capsule.CompactTab.System,false,remember:false);ReleaseWorker();
            Check(writes==2&&!page.TemplateEditorOpen&&fields.All(f=>f.Text=="")&&lease.Owner==null,"leaving Clipboard route scrubs all ephemeral values and revokes queued writer");
            shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false,explicitRoute:true);
            Click(B("clip-templates"));Click(B("clip-template-use"));Click(B("clip-template-remove"));
            Check(!Find<Button>(page).Any(b=>Equals(b.Tag,"clip-template-use")),"explicit removal only removes session template");
            Click(B("clip-template-back"));Check(!page.TemplateEditorOpen&&source.Count==1&&source[0].Favorite&&B("clip-row")!=null,"return retains original clipboard and favorites");
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual desktop HWND or input hook");
        }
        finally{shell.StopFeeds();shell.Close();}
    }
    internal static void Run()
    {
        checks=0;Pure();Admission();var previous=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder=Directory.CreateTempSubdirectory("WinNotch-clipboard-templates-");
        try{Route(folder.FullName,false,false,1);Route(folder.FullName,true,true,1.5);Route(folder.FullName,false,true,1.25);}
        finally{folder.Delete(true);SynchronizationContext.SetSynchronizationContext(previous);}
        Console.WriteLine($"OK {checks} production Clipboard template checks (synthetic only)");
    }
}
