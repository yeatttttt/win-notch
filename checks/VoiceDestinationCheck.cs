using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Voice;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;
using Border=System.Windows.Controls.Border;
using Review=WinNotch.Voice.VoiceDestinationSelection.Review;

// Real CAS on owned temporary sidecars, actual detached VoiceNote Start gate,
// and real shared session save/retry on only fixture paths. A capture factory
// sentinel throws before any native run/model/microphone can be constructed.
internal static class VoiceDestinationCheck
{
    static int checks;
    static void Check(bool state,string label)
    {
        if(!state)throw new InvalidOperationException("Dictation destination: "+label);
        checks++;Console.WriteLine("OK dictation destination "+label);
    }
    sealed class Fixture(string root)
    {
        internal readonly string Setting=Path.Combine(root,"setting.txt"), A=Path.Combine(root,"Vault-A"),
            B=Path.Combine(root,"Vault-B"), C=Path.Combine(root,"Vault-C"), Local=Path.Combine(root,"local.json"),Legacy=Path.Combine(root,"legacy.txt");
        internal bool FailRead,FailWrite;
        internal int Reads,Writes,Starts;
        internal void Initialize(){Directory.CreateDirectory(A);Directory.CreateDirectory(B);Directory.CreateDirectory(C);Set(A);}
        internal void Set(string value)=>ObsidianNotes.SetVault(value,Setting);
        internal string Current=>ObsidianNotes.ReadVaultSetting(Setting).Value;
        internal VoiceDestinationSelection Selector()=>new(()=>
        {
            Reads++;if(FailRead)throw new UnauthorizedAccessException("synthetic read denial");
            return ObsidianNotes.ReadVaultSetting(Setting);
        },(expected,value)=>
        {
            Writes++;if(FailWrite)throw new IOException("synthetic write denial");
            return ObsidianNotes.SaveVaultIfUnchanged(expected,value);
        });
        internal VoiceNote Page(DictationSession session,bool parallel)=>new(session,parallel,Selector(),_=>
        {Starts++;throw new InvalidOperationException("Fixture prohibits native capture.");});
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
    static void Until(Func<bool> done)
    {
        async Task Poll(){while(!done())await Task.Delay(10);}
        Await(Poll());
    }
    static void Start(VoiceNote page,DictationSession session)
    {
        page.Record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(()=>session.Current.State==DictationSession.Phase.Idle&&page.Record.IsEnabled);
    }
    static ObsidianNotes.Destination Target(VoiceNote page)=>(ObsidianNotes.Destination)typeof(VoiceNote)
        .GetField("destination",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(page)!;

    static void Pure(Fixture f)
    {
        var chooser=f.Selector();var loaded=chooser.Load();byte[] before=File.ReadAllBytes(f.Setting);int writes=f.Writes;
        Check(loaded.Editor.Text==f.A&&loaded.Target.Available,"initial exact snapshot with real temporary A");
        var unchanged=chooser.Prepare(loaded.Editor,f.A);
        Check(unchanged.CanStart&&unchanged.Target.Path==f.A&&f.Writes==writes&&before.SequenceEqual(File.ReadAllBytes(f.Setting)),"untouched A is reread without sidecar write");
        f.Set(f.B);var changed=chooser.Prepare(loaded.Editor,f.A);
        Check(!changed.CanStart&&changed.Reason==Review.Changed&&changed.Editor.Text==f.B&&changed.Target.Path==f.B&&f.Current==f.B&&f.Writes==writes,
            "untouched stale A cannot overwrite B or start before review");
        var accepted=chooser.Prepare(changed.Editor,f.B);
        Check(accepted.CanStart&&accepted.Target.Path==f.B&&f.Writes==writes,"second deliberate Start uses refreshed B, no write");
        var edit=chooser.Prepare(accepted.Editor,f.C);
        Check(edit.CanStart&&edit.Target.Path==f.C&&f.Current==f.C&&f.Writes==writes+1,"explicit edited C succeeds only by exact CAS");
        f.Set(f.B);var conflict=chooser.Prepare(edit.Editor,f.A);
        Check(!conflict.CanStart&&conflict.Reason==Review.Conflict&&conflict.Editor.Text==f.B&&f.Current==f.B,"stale explicit edit cannot replace newer B");
        conflict=chooser.Prepare(edit.Editor,"");
        Check(!conflict.CanStart&&conflict.Reason==Review.Conflict&&f.Current==f.B,"stale explicit clear cannot erase newer B");
        var clear=chooser.Prepare(conflict.Editor,"");
        Check(clear.CanStart&&!clear.Target.Requested&&f.Current=="","deliberate clear on current exact snapshot selects Notes and changes setting");
        f.Set(f.B);f.FailRead=true;loaded=chooser.Load();writes=f.Writes;
        Check(!loaded.CanStart&&loaded.Reason==Review.InitialUnavailable&&loaded.Editor.Snapshot==null&&loaded.Editor.Text=="","read failure never supplies a fake absent setting");
        f.FailRead=false;var recovered=chooser.Prepare(loaded.Editor,"");
        Check(!recovered.CanStart&&recovered.Editor.Text==f.B&&recovered.Reason==Review.Changed&&f.Current==f.B&&f.Writes==writes,
            "temporarily unreadable setting recovered to B, blank initial field never clears it");
        f.FailRead=true;var offer=chooser.Prepare(recovered.Editor,f.B);
        Check(!offer.CanStart&&offer.Editor.LocalOffered&&offer.Reason==Review.ReadUnavailable&&f.Writes==writes,"read error offers explicit local-only Start, no path write");
        f.FailRead=false;int reads=f.Reads;var local=chooser.Prepare(offer.Editor,"");
        Check(local.CanStart&&local.Target==default&&f.Reads==reads&&f.Writes==writes&&f.Current==f.B,"accepted local fallback selects Notes once, even if B recovered, setting untouched");
        recovered=chooser.Prepare(local.Editor,"");
        Check(!recovered.CanStart&&recovered.Editor.Text==f.B&&f.Current==f.B,"next recording rereads B; previous Notes choice is not a permanent override");
        f.FailWrite=true;offer=chooser.Prepare(recovered.Editor,f.C);
        Check(!offer.CanStart&&offer.Reason==Review.SaveUnavailable&&offer.Editor.LocalOffered&&f.Current==f.B,"edited path write failure offers Notes, never claims/configures C");
        f.FailWrite=false;local=chooser.Prepare(offer.Editor,"");
        Check(local.CanStart&&local.Target==default&&f.Current==f.B,"confirmed fallback performs no hidden global clear");
        recovered=chooser.Prepare(local.Editor,"");offer=chooser.Prepare(recovered.Editor,"relative\\invalid");
        Check(!offer.CanStart&&offer.Editor.LocalOffered&&f.Current==f.B,"malformed path offers local fallback without mutating known B");
    }

    static void View(Fixture f,bool parallel,string mode)
    {
        f.Set(f.A);var session=new DictationSession();using var page=f.Page(session,parallel);
        var host=new Border{Child=page};host.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(host.Resources,true);Oled.Apply(host.Resources,6);
        Await(page.LoadDestinationAsync());
        Check(page.VaultPath.Text==f.A&&page.Record.IsEnabled,mode+" loads exact A and is ready");
        int started=f.Starts,writes=f.Writes;f.Set(f.B);Start(page,session);
        Check(f.Starts==started&&f.Writes==writes&&f.Current==f.B&&page.VaultPath.Text==f.B&&page.VaultCaption.ToolTip is string path&&path==f.B&&
            page.Status.Text.Contains(Ui.Pick("снова","again"),StringComparison.OrdinalIgnoreCase),mode+" actual first stale click refreshes B and asks again without capture");
        Start(page,session);
        Check(f.Starts==started+1&&f.Writes==writes&&Target(page).Path==f.B&&f.Current==f.B,mode+" actual second Start freezes B before fake capture sentinel");
        page.VaultPath.Text=f.C;f.Set(f.A);Start(page,session);
        Check(f.Starts==started+1&&f.Current==f.A&&page.VaultPath.Text==f.A&&page.Status.Text.Contains(Ui.Pick("не сохранено","not saved"),StringComparison.OrdinalIgnoreCase),
            mode+" stale edited path conflict visibly reloads A without microphone or overwrite");
        f.FailRead=true;Start(page,session);
        Check(f.Starts==started+1&&f.Current==f.A&&page.VaultPath.Text==""&&page.VaultCaption.Text.Contains("Notes",StringComparison.OrdinalIgnoreCase),
            mode+" unreadable path asks local-only confirmation before capture");
        f.FailRead=false;Start(page,session);
        Check(f.Starts==started+2&&Target(page)==default&&f.Current==f.A,mode+" explicit local-only Start freezes Notes without global clear");
        host.Child=null;
    }

    static void Frozen(Fixture f,bool parallel)
    {
        f.Set(f.A);var target=ObsidianNotes.Plan(f.A);var session=new DictationSession();var id=session.Begin()!.Value;
        Check(session.Recording(id),"actual session reserves exact recording before finish");
        // Both destinations fail, forcing the original final transcript into
        // RAM. A later Settings B must never redirect its Retry.
        Directory.Delete(f.A);File.WriteAllText(f.Local,"invalid JSON");f.Set(f.B);
        var failed=session.Finish(id,Task.FromResult("synthetic frozen transcript"),target,f.Local,f.Legacy)!.GetAwaiter().GetResult();
        Check(failed.SaveError!=null&&session.Current.Draft?.Target==target&&session.Current.State==DictationSession.Phase.Failed,"failed final draft retains immutable original A in shared session");
        int writes=f.Writes;
        using(var page=f.Page(session,parallel))
        {
            Await(page.LoadDestinationAsync());
            Check(page.Result.Text==failed.Text&&page.VaultPath.Text==f.A&&!page.VaultPath.IsEnabled&&page.Retry.IsEnabled&&page.VaultCaption.ToolTip is string path&&path==f.A&&f.Current==f.B,
                "reopened view presents original retry A read-only although Settings now B");
        }
        Directory.CreateDirectory(f.A);
        Check(session.Retry(Guid.NewGuid(),f.Local,f.Legacy)==null,"wrong ID cannot retry a frozen transcript");
        var saved=session.Retry(id,f.Local,f.Legacy)!.GetAwaiter().GetResult();
        Check(saved.Saved is {InVault:true,Path:not null}&&Path.GetDirectoryName(saved.Saved.Value.Path)==f.A&&saved.Target==target&&
            Directory.GetFiles(f.B,"*.md").Length==0&&f.Current==f.B&&f.Writes==writes,"retry writes once to original A, no B write or setting mutation");
        Check(session.Retry(id,f.Local,f.Legacy)==null&&Directory.GetFiles(f.A,"*.md").Length==1,"completed retry cannot duplicate original note");
        // Original A was unavailable at recording start: local fallback was
        // frozen. A becoming available later does not switch a local draft.
        string unavailable=Path.Combine(Path.GetDirectoryName(f.A)!,"InitiallyMissing");
        var localTarget=ObsidianNotes.Plan(unavailable);id=session.Begin()!.Value;session.Recording(id);
        failed=session.Finish(id,Task.FromResult("synthetic local draft"),localTarget,f.Local,f.Legacy)!.GetAwaiter().GetResult();
        Check(failed.SaveError!=null&&failed.Target==localTarget&&!failed.Target.Available,"initially unavailable Obsidian freezes local fallback plan");
        Directory.CreateDirectory(unavailable);File.WriteAllText(f.Local,"[]");
        saved=session.Retry(id,f.Local,f.Legacy)!.GetAwaiter().GetResult();
        Check(saved.Saved is {InVault:false,FellBack:true}&&Directory.GetFiles(unavailable).Length==0&&LocalNoteStore.Read(f.Local,f.Legacy).SequenceEqual(["synthetic local draft"]),
            "retry of local fallback stays Notes after old vault becomes available");
    }

    internal static void Run()
    {
        checks=0;
        var root=Directory.CreateTempSubdirectory("WinNotch-voice-route-test-");
        var prior=SynchronizationContext.Current;bool priorLanguage=Ui.English;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            Fixture New(string name){var f=new Fixture(Directory.CreateDirectory(Path.Combine(root.FullName,name)).FullName);f.Initialize();return f;}
            Pure(New("pure"));
            // Actual pin and standalone use the same Parallel VoiceNote
            // constructor; exercise two independently created views plus legacy.
            View(New("standalone"),true,"Parallel standalone");View(New("pinned"),true,"Parallel pinned");View(New("legacy"),false,"legacy standalone");
            Frozen(New("frozen-parallel"),true);Frozen(New("frozen-legacy"),false);
            Console.WriteLine($"OK {checks} Dictation destination checks (temporary vaults, detached views, forbidden native capture)");
        }
        finally {Ui.Apply(new ResourceDictionary(),priorLanguage);SynchronizationContext.SetSynchronizationContext(prior);root.Delete(true);}
    }
}
