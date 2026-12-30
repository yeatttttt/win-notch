using System.IO;
using System.Collections.Concurrent;
using System.Threading;
using WinNotch.Settings;
using T=WinNotch.Settings.OnboardingStateStore;

// Integration-contract tests for the dormant seam. All settings/markers are
// synthetic owned fixtures; no Program/Core/actual profile or WPF/OS startup.
internal static class OnboardingAdmissionCheck
{
    static int checks;
    static void Check(bool state,string text)
    {
        if(!state)throw new InvalidOperationException("Onboarding admission: "+text);
        checks++;Console.WriteLine("OK onboarding integration "+text);
    }
    sealed class Fixture
    {
        internal readonly string Settings;
        internal readonly T Store;
        internal Fixture(DirectoryInfo root,string name)
        {
            string folder=Path.Combine(root.FullName,name);Directory.CreateDirectory(folder);
            Settings=Path.Combine(folder,"settings.json");Store=new(Settings);
        }
        internal string Marker=>Store.MarkerFile;
    }
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static void Run()
    {
        checks=0;
        var root=Directory.CreateTempSubdirectory("WinNotch-onboarding-admission-");
        try
        {
            RunAsync(root).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            Console.WriteLine($"PASS onboarding-admission {checks}/{checks} (dormant integration seam; no actual startup)");
        }
        finally{root.Delete(true);}
    }

    static async Task RunAsync(DirectoryInfo root)
    {
        var fresh=new Fixture(root,"fresh");
        var admission=new OnboardingStartupAdmission(fresh.Store);
        int initialized=0;
        int startup=await admission.PrepareAsync(async()=>{
            initialized++;
            var marker=await fresh.Store.InspectAsync();
            Check(marker.Progress is {Outcome:T.Outcome.Pending,CurrentStep:T.Step.Capsule}&&
                File.Exists(fresh.Marker)&&!File.Exists(fresh.Settings),
                "durable Pending reservation precedes normal startup's first synthetic settings write");
            Check(admission.TakeReserved(true,true)==null,"no offer while normal initialization is incomplete");
            File.WriteAllText(fresh.Settings,"{}"); // fake normalization/write only after reservation
            return 42;
        });
        Check(startup==42&&initialized==1&&admission.AdmissionStatus==T.Status.Started,
            "normal initializer result preserved after strict admission");
        Check(admission.TakeReserved(false,true)==null&&admission.TakeReserved(true,false)==null,
            "passive/blocked expansion cannot consume a reserved first offer");
        var start=admission.TakeReserved(true,true)!;
        Check(start is {Kind:T.SessionKind.FirstRun,CurrentStep:T.Step.Capsule}&&admission.TakeReserved(true,true)==null,
            "one explicit allowed expansion or Help action takes the reservation exactly once");
        Check(await admission.AbandonAsync()==null,
            "startup owner never closes a session already handed to a view");
        var life=new OnboardingViewLifetime(start,fresh.Store.ApplyAsync);
        var moved=await life.SubmitAsync(start,T.Action.Next);
        Check(moved is {Status:T.Status.Changed,Session:{CurrentStep:T.Step.Personalize}}&&life.Current==moved.Session,
            "same-owner durable step accepted only through actual store result");
        Check(await life.SubmitAsync(start,T.Action.Next)==null,"old displayed session cannot issue another write");
        Check((await life.CloseAsync())?.Status==T.Status.Closed&&!life.PresentationValid&&life.Current==null,
            "explicit close retires latest admitted view without marking Skip/Done");
        var resumed=await fresh.Store.BeginManualAsync();
        Check(resumed is {Status:T.Status.Started,Session:{Kind:T.SessionKind.Resume,CurrentStep:T.Step.Personalize}}&&
            File.ReadAllText(fresh.Settings)=="{}","manual resume preserves last durable step and synthetic prefs");
        await fresh.Store.ApplyAsync(resumed.Session!,T.Action.Close);
        try{await admission.PrepareAsync(()=>Task.FromResult(0));throw new Exception("duplicate initializer accepted");}
        catch(InvalidOperationException){Check(initialized==1,"one coordinator cannot run startup callback twice");}

        foreach(string text in new[]{"{}","{ invalid"})
        {
            var existing=new Fixture(root,text=="{}"?"existing":"corrupt");
            File.WriteAllText(existing.Settings,text);
            var prior=new OnboardingStartupAdmission(existing.Store);int calls=0;
            await prior.PrepareAsync(()=>{
                calls++;
                Check(!File.Exists(existing.Marker)&&File.ReadAllText(existing.Settings)==text,
                    "legacy or malformed synthetic preferences are not a first-run profile");
                return Task.FromResult(true);
            });
            Check(calls==1&&prior.AdmissionStatus==T.Status.NotEligible&&prior.TakeReserved(true,true)==null&&
                !File.Exists(existing.Marker)&&File.ReadAllText(existing.Settings)==text,
                "existing/corrupt admission suppression does not block ordinary initializer or rewrite settings");
            await prior.AbandonAsync();
        }

        var markerBlocked=new Fixture(root,"marker-blocked");
        Directory.CreateDirectory(markerBlocked.Marker);
        var blocked=new OnboardingStartupAdmission(markerBlocked.Store);int normal=0;
        await blocked.PrepareAsync(()=>{normal++;return Task.FromResult(true);});
        Check(normal==1&&blocked.AdmissionStatus==T.Status.PersistenceUnavailable&&blocked.TakeReserved(true,true)==null&&
            Directory.Exists(markerBlocked.Marker)&&!File.Exists(markerBlocked.Settings),
            "unavailable marker suppresses offer, does not repair or block ordinary initialization");
        await blocked.AbandonAsync();

        var failedReservation=new OnboardingStartupAdmission(
            ()=>Task.FromException<T.Result>(new IOException("owned injected admission failure")),markerBlocked.Store.ApplyAsync);
        Check(await failedReservation.PrepareAsync(()=>Task.FromResult(19))==19&&
            failedReservation.AdmissionStatus==T.Status.PersistenceUnavailable&&failedReservation.TakeReserved(true,true)==null,
            "exceptional admission still permits normal initialization and never offers a tour");
        await failedReservation.AbandonAsync();

        var alreadySaved=new Fixture(root,"prefs-appear");
        var reserveEntered=Signal();var reserveRelease=Signal();
        var racing=new OnboardingStartupAdmission(async()=>{
            reserveEntered.TrySetResult();await reserveRelease.Task.ConfigureAwait(false);
            return await alreadySaved.Store.TryBeginAutomaticAsync().ConfigureAwait(false);
        },alreadySaved.Store.ApplyAsync);
        int ordinaryCalls=0;
        var preparing=racing.PrepareAsync(()=>{ordinaryCalls++;return Task.FromResult(7);});
        await reserveEntered.Task;
        Check(ordinaryCalls==0&&racing.TakeReserved(true,true)==null,
            "normal initialization cannot run ahead of held strict admission");
        File.WriteAllText(alreadySaved.Settings,"{}"); // other owned fixture writer before actual admission
        reserveRelease.TrySetResult();
        Check(await preparing==7&&ordinaryCalls==1&&racing.TakeReserved(true,true)==null&&!File.Exists(alreadySaved.Marker),
            "settings appearing before actual admission prevent a false fresh offer");
        await racing.AbandonAsync();

        var held=new Fixture(root,"abandon-reservation");
        var entered=Signal();var released=Signal();
        var closing=new OnboardingStartupAdmission(async()=>{
            entered.TrySetResult();await released.Task.ConfigureAwait(false);
            return await held.Store.TryBeginAutomaticAsync().ConfigureAwait(false);
        },held.Store.ApplyAsync);
        var initializing=closing.PrepareAsync(()=>Task.FromResult(11));
        await entered.Task;var abandoning=closing.AbandonAsync();
        Check(ReferenceEquals(abandoning,closing.AbandonAsync())&&!abandoning.IsCompleted&&
            closing.TakeReserved(true,true)==null,"dismissal during held reservation prevents any later auto offer");
        released.TrySetResult();
        Check(await initializing==11&&(await abandoning)?.Status==T.Status.Closed&&closing.TakeReserved(true,true)==null,
            "a late committed reservation is closed exactly, normal initialization still returns");
        var heldResume=await held.Store.BeginManualAsync();
        Check(heldResume is {Status:T.Status.Started,Session:{Kind:T.SessionKind.Resume,CurrentStep:T.Step.Capsule}},
            "late unclaimed admission preserves Pending for manual resume, not repeated automatic startup");
        await held.Store.ApplyAsync(heldResume.Session!,T.Action.Close);

        var failedStartup=new Fixture(root,"initializer-fault");
        var failed=new OnboardingStartupAdmission(failedStartup.Store);
        try
        {
            await failed.PrepareAsync<int>(()=>Task.FromException<int>(new IOException("owned initialization failure")));
            throw new Exception("normal startup failure swallowed");
        }
        catch(IOException){Check(failed.TakeReserved(true,true)==null,"normal initialization failure suppresses reserved offer and propagates");}
        var failedResume=await failedStartup.Store.BeginManualAsync();
        Check(failedResume is {Status:T.Status.Started,Session:{Kind:T.SessionKind.Resume,CurrentStep:T.Step.Capsule}},
            "failed initialization retires reservation without rewriting Pending");
        await failedStartup.Store.ApplyAsync(failedResume.Session!,T.Action.Close);

        var fixture=new Fixture(root,"held-next-close");
        var initial=(await fixture.Store.BeginManualAsync()).Session!;
        var stepEntered=Signal();var stepRelease=Signal();
        ConcurrentQueue<(Guid Id,long Sequence,T.Action Action)> commands=new();
        async Task<T.Result> HeldApply(T.Session session,T.Action action)
        {
            commands.Enqueue((session.Id,session.Sequence,action));
            if(action==T.Action.Next){stepEntered.TrySetResult();await stepRelease.Task.ConfigureAwait(false);}
            return await fixture.Store.ApplyAsync(session,action).ConfigureAwait(false);
        }
        var view=new OnboardingViewLifetime(initial,HeldApply);
        var pending=view.SubmitAsync(initial,T.Action.Next);await stepEntered.Task;
        Check(await view.SubmitAsync(initial,T.Action.Skip)==null&&commands.Count==1,
            "duplicate action while Next is held never reaches the store");
        var dismissed=view.CloseAsync();
        Check(!view.PresentationValid&&view.Current==null&&!dismissed.IsCompleted&&
            ReferenceEquals(dismissed,view.CloseAsync())&&await view.SubmitAsync(initial,T.Action.Skip)==null,
            "Close invalidates presentation immediately, waits for held work and forbids further actions");
        stepRelease.TrySetResult();
        Check(await pending==null&&(await dismissed)?.Status==T.Status.Closed&&
            commands.ToArray().SequenceEqual(new[]{(initial.Id,0L,T.Action.Next),(initial.Id,1L,T.Action.Close)}),
            "late Next result is not published; dismiss closes latest confirmed same-ID session, not stale sequence");
        var later=await fixture.Store.BeginManualAsync();
        Check(later is {Status:T.Status.Started,Session:{Kind:T.SessionKind.Resume,CurrentStep:T.Step.Personalize}},
            "accepted held Next remains durable, dismiss does not pretend Skip or discard progress");
        await fixture.Store.ApplyAsync(later.Session!,T.Action.Close);

        var stale=new Fixture(root,"same-owner-newer");
        var old=(await stale.Store.BeginManualAsync()).Session!;
        var staleLife=new OnboardingViewLifetime(old,stale.Store.ApplyAsync);
        var newer=await stale.Store.ApplyAsync(old,T.Action.Next);
        Check(newer.Status==T.Status.Changed&&(await staleLife.CloseAsync())?.Status==T.Status.Closed,
            "stale Close can retire the explicitly returned newer same-ID sequence once");
        var sameResume=await stale.Store.BeginManualAsync();
        Check(sameResume is {Status:T.Status.Started,Session:{CurrentStep:T.Step.Personalize}},
            "same-ID close retry releases the owner but retains the actual saved step");
        await stale.Store.ApplyAsync(sameResume.Session!,T.Action.Close);

        var alien=initial with {Id=Guid.NewGuid(),Sequence=1,CurrentStep=T.Step.Personalize};
        List<(Guid Id,T.Action Action)> callsSeen=[];
        var unrelated=new OnboardingViewLifetime(initial,(session,action)=>{
            callsSeen.Add((session.Id,action));
            return Task.FromResult(action==T.Action.Close?new T.Result(T.Status.StaleSession,alien,alien.Progress):
                new T.Result(T.Status.Changed,alien,alien.Progress));
        });
        var rejected=await unrelated.SubmitAsync(initial,T.Action.Next);
        Check(rejected is {Status:T.Status.Conflict}&&rejected.Session==initial&&unrelated.Current==initial&&
            await unrelated.CloseAsync()==null&&callsSeen.SequenceEqual(new[]{(initial.Id,T.Action.Next),(initial.Id,T.Action.Close)}),
            "unexpected other-session result is sanitized and never adopted or closed");

        var locked=new Fixture(root,"view-write-failure");
        var lockedInitial=(await locked.Store.BeginManualAsync()).Session!;
        var failedView=new OnboardingViewLifetime(lockedInitial,locked.Store.ApplyAsync);
        using(var blocker=new FileStream(locked.Marker,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var attempted=await failedView.SubmitAsync(lockedInitial,T.Action.Next);
            Check(attempted is {Status:T.Status.PersistenceUnavailable}&&attempted.Session==lockedInitial&&failedView.Current==lockedInitial,
                "failed durable transition keeps the displayed/current session, never advances optimistically");
            Check((await failedView.CloseAsync())?.Status==T.Status.Closed&&!failedView.PresentationValid,
                "even with marker locked, view can dismiss without writing progress");
        }
        var reopened=await locked.Store.BeginManualAsync();
        Check(reopened is {Status:T.Status.Started,Session:{CurrentStep:T.Step.Capsule}},
            "manual resume after failed transition and close sees exactly the last durable step");
        await locked.Store.ApplyAsync(reopened.Session!,T.Action.Close);

        var terminal=new Fixture(root,"terminal");
        var terminalStart=(await terminal.Store.BeginManualAsync()).Session!;
        var terminalView=new OnboardingViewLifetime(terminalStart,terminal.Store.ApplyAsync);
        Check((await terminalView.SubmitAsync(terminalStart,T.Action.Skip))?.Status==T.Status.Skipped&&
            terminalView.Current==null&&await terminalView.CloseAsync()==null,
            "terminal explicit Skip publishes once; later Close cannot repeat or change it");
        string terminalMarker=File.ReadAllText(terminal.Marker);
        var replay=(await terminal.Store.BeginManualAsync()).Session!;
        var replayView=new OnboardingViewLifetime(replay,terminal.Store.ApplyAsync);
        var replayNext=await replayView.SubmitAsync(replay,T.Action.Next);
        Check(replayNext is {Status:T.Status.Changed,Session:{CurrentStep:T.Step.Personalize}}&&
            (await replayView.SubmitAsync(replayNext.Session!,T.Action.Skip))?.Status==T.Status.Closed&&
            File.ReadAllText(terminal.Marker)==terminalMarker,
            "view lifetime accepts replay navigation and preserves original terminal marker on replay dismissal");
    }
}
