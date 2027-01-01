using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using WinNotch.Settings;
using T=WinNotch.Settings.OnboardingStateStore;

internal static class OnboardingStateCheck
{
    static int checks;
    static void Check(bool state,string label)
    {
        if(!state)throw new InvalidOperationException(label);
        checks++;Console.WriteLine("OK onboarding "+label);
    }
    static R Await<R>(Task<R> task)=>task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
    sealed class Fixture
    {
        internal readonly string Settings;
        internal readonly T Store;
        internal Fixture(DirectoryInfo root,string name,bool create=true)
        {
            var folder=Path.Combine(root.FullName,name);
            if(create)Directory.CreateDirectory(folder);
            Settings=Path.Combine(folder,"settings.json");Store=new(Settings);
        }
        internal string Marker=>Store.MarkerFile;
        internal T.Inspection Inspect()=>Await(Store.InspectAsync());
        internal T.Result Auto()=>Await(Store.TryBeginAutomaticAsync());
        internal T.Result Manual()=>Await(Store.BeginManualAsync());
        internal T.Result Act(T.Session s,T.Action a)=>Await(Store.ApplyAsync(s,a));
        internal string Bytes()=>File.ReadAllText(Marker);
    }
    internal static void Run()
    {
        checks=0;
        var root=Directory.CreateTempSubdirectory("WinNotch-onboarding-check-");
        try
        {
            var first=new Fixture(root,"new-profile",create:false);
            var info=first.Inspect();
            Check(info.Settings==T.FileState.Absent&&info.Marker==T.FileState.Absent&&info.CanAutoOffer&&info.ManualEntry==T.ManualEntry.Start&&!Directory.Exists(Path.GetDirectoryName(first.Settings)),"strict absent profile is fresh; probe does not create directory/settings/state");
            var started=first.Auto();var session=started.Session!;
            Check(started.Status==T.Status.Started&&session.Kind==T.SessionKind.FirstRun&&session.CurrentStep==T.Step.Capsule&&File.Exists(first.Marker)&&!File.Exists(first.Settings),"first auto view returned only after standalone Pending marker commit");
            Check(first.Inspect().Progress==session.Progress&&session.Progress.Outcome==T.Outcome.Pending&&session.Progress.CurrentStep==T.Step.Capsule&&!first.Inspect().CanAutoOffer,"Pending is durable before first view and immediately suppresses future auto");
            Check(first.Auto().Status==T.Status.AlreadyOpen&&first.Manual().Status==T.Status.AlreadyOpen,"duplicate startup or manual clicks cannot open another session in same owner store");
            var bytes=first.Bytes();
            Check(first.Act(session,T.Action.Done).Status==T.Status.InvalidAction&&first.Act(session,T.Action.Back).Status==T.Status.InvalidAction&&first.Bytes()==bytes,"cannot finish before last step or back from first, no writes");
            var next=first.Act(session,T.Action.Next);var personalize=next.Session!;
            Check(next.Status==T.Status.Changed&&personalize.CurrentStep==T.Step.Personalize&&first.Inspect().Progress==personalize.Progress&&!File.Exists(first.Settings),"Next persists only current tutorial step, not previewed preferences");
            Check(first.Act(session,T.Action.Next).Status==T.Status.StaleSession&&first.Inspect().Progress==personalize.Progress,"repeat click with old session sequence cannot skip a step");
            var back=first.Act(personalize,T.Action.Back).Session!;
            Check(back.CurrentStep==T.Step.Capsule&&back.Progress.Revision!=session.Progress.Revision,"Back persists new revision even on original step, no stale ABA reuse");
            Check(first.Act(session,T.Action.Skip).Status==T.Status.StaleSession,"old captured click cannot terminate newer same-step state");
            var again=first.Act(back,T.Action.Next).Session!;
            // Actual atomic-write fault: source can be read but cannot be replaced.
            bytes=first.Bytes();
            using(var locked=new FileStream(first.Marker,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var failed=first.Act(again,T.Action.Next);
                Check(failed.Status==T.Status.PersistenceUnavailable&&failed.Session==again&&failed.Progress==again.Progress&&first.Bytes()==bytes,"failed step persistence does not advance or falsely report success; exact retry remains");
            }
            var third=first.Act(again,T.Action.Next).Session!;
            Check(third.CurrentStep==T.Step.Overlay&&third.Progress.CurrentStep==T.Step.Overlay&&!Directory.GetFiles(Path.GetDirectoryName(first.Marker)!,"*.tmp").Any(),"retry succeeds after lock releases, no orphan owned temp");
            Check(first.Act(third,T.Action.Next).Status==T.Status.InvalidAction,"third page has explicit Done, not automatic completion");
            bytes=first.Bytes();
            Check(first.Act(third,T.Action.Close).Status==T.Status.Closed&&first.Bytes()==bytes&&first.Inspect().ManualEntry==T.ManualEntry.Resume,"close/dismiss preserves Pending and last durable step, never marks Skip/Done");
            Check(first.Auto().Status==T.Status.NotEligible,"no automatic reopen after pending dismissal");
            var afterRestart=new T(first.Settings); // simulate new app store, not real launch
            Check(Await(afterRestart.TryBeginAutomaticAsync()).Status==T.Status.NotEligible,"new store/startup never resumes existing Pending automatically");
            session=Await(afterRestart.BeginManualAsync()).Session!;
            Check(session.Kind==T.SessionKind.Resume&&session.CurrentStep==T.Step.Overlay,"explicit resume opens last durable step");
            bytes=first.Bytes();
            using(var locked=new FileStream(first.Marker,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var refused=Await(afterRestart.ApplyAsync(session,T.Action.Done));
                Check(refused.Status==T.Status.PersistenceUnavailable&&refused.Session==session&&refused.Progress!.Outcome==T.Outcome.Pending&&first.Bytes()==bytes,"failed Done never claims Completed");
                refused=Await(afterRestart.ApplyAsync(session,T.Action.Skip));
                Check(refused.Status==T.Status.PersistenceUnavailable&&refused.Progress!.Outcome==T.Outcome.Pending&&first.Bytes()==bytes,"failed Skip never claims terminal outcome");
            }
            var completed=Await(afterRestart.ApplyAsync(session,T.Action.Done));
            Check(completed.Status==T.Status.Completed&&completed.Session==null&&completed.Progress!.Outcome==T.Outcome.Completed&&completed.Progress.CurrentStep==null&&!File.Exists(first.Settings),"explicit Done terminal persisted without any settings file");
            Check(Await(afterRestart.InspectAsync()).ManualEntry==T.ManualEntry.Replay&&!Await(afterRestart.InspectAsync()).CanAutoOffer,"Completed always manual Replay, never automatic tour");
            Check(Await(afterRestart.ApplyAsync(session,T.Action.Done)).Status==T.Status.StaleSession,"stale Done after completion does not rewrite");

            var legacy=new Fixture(root,"legacy");
            string legacyBytes="{\"Accent\":4,\"Theme\":1,\"City\":\"synthetic legacy city\",\"OldUnknownField\":true}";
            File.WriteAllText(legacy.Settings,legacyBytes);
            Check(legacy.Inspect().Settings==T.FileState.Readable&&!legacy.Inspect().CanAutoOffer&&legacy.Inspect().ManualEntry==T.ManualEntry.Start,"readable configured legacy profile never eligible for auto");
            Check(legacy.Auto().Status==T.Status.NotEligible&&!File.Exists(legacy.Marker)&&File.ReadAllText(legacy.Settings)==legacyBytes,"legacy suppression only in memory; no automatic state or prefs migration");
            session=legacy.Manual().Session!;
            Check(session.Kind==T.SessionKind.ManualStart&&session.CurrentStep==T.Step.Capsule&&legacy.Inspect().Progress!.Outcome==T.Outcome.Pending,"existing user explicitly starts tutorial and commits Pending");
            var skipped=legacy.Act(session,T.Action.Skip);
            Check(skipped.Status==T.Status.Skipped&&skipped.Progress!.Outcome==T.Outcome.Skipped&&skipped.Progress.CurrentStep==null&&legacy.Inspect().ManualEntry==T.ManualEntry.Replay,"first-run/manual-start Skip on any step is terminal");
            bytes=legacy.Bytes();
            session=legacy.Manual().Session!;
            Check(session.Kind==T.SessionKind.Replay&&session.CurrentStep==T.Step.Capsule&&legacy.Bytes()==bytes,"replay starts at step1 without downgrading Skipped to Pending");
            session=legacy.Act(session,T.Action.Next).Session!;
            Check(session.CurrentStep==T.Step.Personalize&&legacy.Bytes()==bytes,"replay navigation is memory-only");
            Check(legacy.Act(session,T.Action.Close).Status==T.Status.Closed&&legacy.Bytes()==bytes&&legacy.Inspect().Progress!.Outcome==T.Outcome.Skipped,"closing replay preserves old Skipped");
            session=legacy.Manual().Session!;
            Check(legacy.Act(session,T.Action.Skip).Status==T.Status.Closed&&legacy.Bytes()==bytes,"skipping a replay dismisses it without claiming a new persisted outcome");
            session=legacy.Manual().Session!;session=legacy.Act(session,T.Action.Next).Session!;session=legacy.Act(session,T.Action.Next).Session!;
            completed=legacy.Act(session,T.Action.Done);
            Check(completed.Status==T.Status.Completed&&completed.Progress!.Outcome==T.Outcome.Completed&&legacy.Inspect().Progress==completed.Progress,"explicit Done at last replay can upgrade old Skipped to Completed");
            bytes=legacy.Bytes();session=legacy.Manual().Session!;session=legacy.Act(session,T.Action.Next).Session!;session=legacy.Act(session,T.Action.Next).Session!;
            Check(legacy.Act(session,T.Action.Done).Status==T.Status.Completed&&legacy.Bytes()==bytes,"replay Done on Completed makes no redundant write");
            session=legacy.Manual().Session!;
            Check(legacy.Act(session,T.Action.Skip).Status==T.Status.Closed&&legacy.Bytes()==bytes&&legacy.Inspect().Progress!.Outcome==T.Outcome.Completed,"replay skip cannot regress Completed");
            var old=Preferences.LoadFile(legacy.Settings);
            Check(File.ReadAllText(legacy.Settings)==legacyBytes&&old.Accent==4&&old.Theme==1&&old.City=="synthetic legacy city","old Preferences reader/unknown fields unchanged; separate sidecar ignored");

            var queued=new Fixture(root,"queued-actions");session=queued.Manual().Session!;
            var queuedNext=queued.Store.ApplyAsync(session,T.Action.Next);
            var queuedSkip=queued.Store.ApplyAsync(session,T.Action.Skip);
            var accepted=Await(queuedNext);
            Check(accepted.Status==T.Status.Changed&&Await(queuedSkip).Status==T.Status.StaleSession&&queued.Inspect().Progress!.CurrentStep==T.Step.Personalize,"FIFO concurrent clicks accept first captured action once, reject stale second click");
            queued.Act(accepted.Session!,T.Action.Close);

            var concurrent=new Fixture(root,"concurrent");
            Check(concurrent.Inspect().CanAutoOffer,"read-only eligibility before another settings writer");
            File.WriteAllText(concurrent.Settings,"{}");
            Check(concurrent.Auto().Status==T.Status.NotEligible&&!File.Exists(concurrent.Marker),"settings appeared between preview and admission: no auto tour or marker");
            var existingEmpty=new Fixture(root,"empty-object");File.WriteAllText(existingEmpty.Settings,"{}");
            Check(existingEmpty.Inspect().Settings==T.FileState.Readable&&existingEmpty.Auto().Status==T.Status.NotEligible&&!File.Exists(existingEmpty.Marker),"empty JSON preferences object is existing user, not fresh defaults");
            var bom=new Fixture(root,"utf16-legacy");File.WriteAllText(bom.Settings,"{\"Accent\":3}",new UnicodeEncoding(false,true,true));
            Check(bom.Inspect().Settings==T.FileState.Readable&&bom.Auto().Status==T.Status.NotEligible&&!File.Exists(bom.Marker),"legacy encoding parsed by actual Preferences shape without mutation");
            foreach(var (text,index) in new[]{("null",0),("{\"City\":",1),("[]",2),("{\"Accent\":\"wrong type\"}",3),("",4)})
            {
                var corrupt=new Fixture(root,"settings-corrupt-"+index);File.WriteAllText(corrupt.Settings,text);
                Check(corrupt.Inspect().Settings==T.FileState.Corrupt&&!corrupt.Inspect().CanAutoOffer&&corrupt.Auto().Status==T.Status.NotEligible&&!File.Exists(corrupt.Marker)&&File.ReadAllText(corrupt.Settings)==text,"corrupt settings fail closed, no auto metadata or destructive repair: fixture "+index);
            }
            var hugeSettings=new Fixture(root,"oversized-settings");
            using(var output=File.Create(hugeSettings.Settings))output.SetLength(2*1024*1024+1L);
            Check(hugeSettings.Inspect().Settings==T.FileState.Corrupt&&hugeSettings.Auto().Status==T.Status.NotEligible&&!File.Exists(hugeSettings.Marker)&&new FileInfo(hugeSettings.Settings).Length==2*1024*1024+1L,"oversized existing settings not misclassified as fresh or truncated");
            var unreadable=new Fixture(root,"settings-locked");File.WriteAllText(unreadable.Settings,"{}");
            using(var locked=new FileStream(unreadable.Settings,FileMode.Open,FileAccess.Read,FileShare.None))
                Check(unreadable.Inspect().Settings==T.FileState.Unreadable&&unreadable.Auto().Status==T.Status.NotEligible&&!File.Exists(unreadable.Marker),"temporarily locked settings not inferred as absent");
            var notFile=new Fixture(root,"settings-directory");Directory.CreateDirectory(notFile.Settings);
            Check(notFile.Inspect().Settings==T.FileState.Unreadable&&notFile.Auto().Status==T.Status.NotEligible&&!File.Exists(notFile.Marker),"settings path that is a directory is not fresh");
            var invalidParent=Path.Combine(root.FullName,"parent-is-file");File.WriteAllText(invalidParent,"fixture");
            Check(T.ProbeSettings(Path.Combine(invalidParent,"settings.json"))==T.FileState.Unreadable&&T.ProbeSettings("relative-settings.json")==T.FileState.Unreadable,"invalid parent or relative path cannot become first-run candidate");
            var explicitManual=new Fixture(root,"explicit-corrupt");File.WriteAllText(explicitManual.Settings,"{ invalid");
            Check(explicitManual.Auto().Status==T.Status.NotEligible&&!File.Exists(explicitManual.Marker),"legacy corrupt settings untouched during auto attempt");
            session=explicitManual.Manual().Session!;
            Check(session.Kind==T.SessionKind.ManualStart&&File.ReadAllText(explicitManual.Settings)=="{ invalid"&&File.Exists(explicitManual.Marker),"explicit manual help can create marker without repairing corrupt prefs");
            explicitManual.Act(session,T.Action.Close);

            var failedStart=new Fixture(root,"blocked-marker");Directory.CreateDirectory(failedStart.Marker);
            Check(failedStart.Inspect().Marker==T.FileState.Unreadable&&!failedStart.Inspect().CanAutoOffer&&failedStart.Auto().Status==T.Status.PersistenceUnavailable&&!File.Exists(failedStart.Settings),"unavailable marker blocks first view, no false Pending");
            Directory.Delete(failedStart.Marker);
            Check(failedStart.Auto().Status==T.Status.NotEligible&&!File.Exists(failedStart.Marker),"failed auto admission cannot loop/retry auto in same process even after storage recovers");
            session=failedStart.Manual().Session!;
            Check(session.Kind==T.SessionKind.ManualStart&&failedStart.Inspect().Progress!.Outcome==T.Outcome.Pending,"user may retry explicitly after destination repair");
            failedStart.Act(session,T.Action.Close);
            var orphan=new Fixture(root,"orphan-marker");string orphanPath=Path.Combine(Path.GetDirectoryName(orphan.Marker)!,"."+Guid.NewGuid().ToString("N")+".tmp");
            File.WriteAllText(orphanPath,"interrupted synthetic fixture");
            Check(orphan.Inspect().Marker==T.FileState.Absent&&orphan.Inspect().CanAutoOffer,"pre-commit orphan is not Pending and no tour was acknowledged");
            session=orphan.Auto().Session!;
            Check(File.Exists(orphanPath)&&orphan.Inspect().Progress!.Outcome==T.Outcome.Pending,"atomic creation never deletes foreign orphan; durable marker now suppresses auto");
            orphan.Act(session,T.Action.Close);

            // Simulate process loss after a committed step; no actual app start.
            var crash=new Fixture(root,"crash-pending");var abandoned=crash.Auto().Session!;abandoned=crash.Act(abandoned,T.Action.Next).Session!;
            var process2=new T(crash.Settings);
            Check(Await(process2.TryBeginAutomaticAsync()).Status==T.Status.NotEligible&&Await(process2.InspectAsync()).Progress!.CurrentStep==T.Step.Personalize,"crash after Pending/step commit never auto resumes, durable step retained");
            var resumed=Await(process2.BeginManualAsync()).Session!;
            Check(resumed.Kind==T.SessionKind.Resume&&resumed.CurrentStep==T.Step.Personalize,"fresh owner manually resumes interrupted tutorial");
            resumed=Await(process2.ApplyAsync(resumed,T.Action.Next)).Session!;
            Check(crash.Act(abandoned,T.Action.Skip).Status==T.Status.Conflict&&Await(process2.InspectAsync()).Progress==resumed.Progress,"other instance's stale progress cannot overwrite newer durable step");
            Check(crash.Act(abandoned,T.Action.Close).Status==T.Status.Closed,"stale session may close safely without writes");
            bytes=crash.Bytes();File.AppendAllText(crash.Marker," ");
            Check(Await(process2.ApplyAsync(resumed,T.Action.Done)).Status==T.Status.Conflict&&crash.Bytes()!=bytes,"external same-revision byte change rejects CAS instead of rewriting");
            File.WriteAllText(crash.Marker,bytes);
            Check(Await(process2.ApplyAsync(resumed,T.Action.Done)).Status==T.Status.Completed,"retry after exact prior marker restored can finish");

            // Serialize malformed marker fixtures; no invalid state is treated
            // as a new profile and none is replaced automatically or manually.
            var marker=new Fixture(root,"marker-corrupt");session=marker.Manual().Session!;marker.Act(session,T.Action.Skip);
            var valid=JsonNode.Parse(marker.Bytes())!.AsObject();
            void Bad(Action<JsonObject> mutate,string label)
            {
                var node=(JsonObject)valid.DeepClone();mutate(node);string text=node.ToJsonString();
                File.WriteAllText(marker.Marker,text);
                Check(marker.Inspect().Marker==T.FileState.Corrupt&&!marker.Inspect().CanAutoOffer&&marker.Inspect().ManualEntry==T.ManualEntry.Unavailable&&marker.Manual().Status==T.Status.PersistenceUnavailable&&marker.Bytes()==text,label);
            }
            Bad(n=>n["version"]=2,"unknown future guide schema cannot auto replay or be overwritten");
            Bad(n=>n.Remove("currentStep"),"missing required field rejected");
            Bad(n=>n["outcome"]="notStarted","invalid fresh outcome never accepted");
            Bad(n=>n["outcome"]="pending","Pending requires actual step");
            Bad(n=>n["currentStep"]="capsule","terminal outcome cannot carry a pending step");
            Bad(n=>n["outcome"]=0,"numeric or unknown enum state is not a valid marker");
            Bad(n=>n["revision"]=Guid.Empty.ToString(),"invalid revision rejected");
            Bad(n=>n["extra"]=true,"unknown fields rejected to avoid accidental forward-schema writes");
            string duplicate="{\"version\":1,"+valid.ToJsonString()[1..];File.WriteAllText(marker.Marker,duplicate);
            Check(marker.Inspect().Marker==T.FileState.Corrupt&&marker.Auto().Status==T.Status.PersistenceUnavailable&&marker.Manual().Status==T.Status.PersistenceUnavailable&&marker.Bytes()==duplicate,"duplicate field/corrupt marker never auto rewrites");
            File.WriteAllText(marker.Marker,"null");
            Check(marker.Inspect().Marker==T.FileState.Corrupt&&marker.Manual().Status==T.Status.PersistenceUnavailable&&marker.Bytes()=="null","null marker is corruption, not absence");
            File.WriteAllText(marker.Marker,new string('x',4097));
            Check(marker.Inspect().Marker==T.FileState.Corrupt&&marker.Manual().Status==T.Status.PersistenceUnavailable&&new FileInfo(marker.Marker).Length==4097,"oversized marker refused without truncation");
            File.WriteAllText(marker.Marker,valid.ToJsonString());
            using(var locked=new FileStream(marker.Marker,FileMode.Open,FileAccess.Read,FileShare.None))
                Check(marker.Inspect().Marker==T.FileState.Unreadable&&marker.Manual().Status==T.Status.PersistenceUnavailable,"locked marker is unavailable, no repair or replay claimed");
            session=marker.Manual().Session!;
            using(var locked=new FileStream(marker.Marker,FileMode.Open,FileAccess.Read,FileShare.None))
                Check(marker.Act(session,T.Action.Close).Status==T.Status.Closed,"closing replay never trapped by unavailable storage");
            Check(marker.Inspect().Progress!.Outcome==T.Outcome.Skipped&&!File.Exists(marker.Settings),"original terminal preserved after unlock, no preferences created");
            OnboardingAdmissionCheck.Run();
            Console.WriteLine($"PASS onboarding-state {checks}/{checks} (synthetic only; no real settings or tour)");
        }
        finally{root.Delete(true);}
    }
}
