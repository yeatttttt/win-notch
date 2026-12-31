using System.Reflection;
using System.Windows.Threading;
using Microsoft.Win32;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Windowing;
using R=WinNotch.Integration.FlightRecorderTimeline;
using F=WinNotch.Integration.FlightRecorderFeed;

static class Program
{
    static int checks;
    static void Check(bool success,string detail){if(!success)throw new InvalidOperationException(detail);checks++;}
    static FieldInfo Field(string name)=>typeof(LiveData).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!;
    static bool Idle(LiveData data)=>new[]{"sampling","detailSampling","collecting"}.All(name=>!(bool)Field(name).GetValue(data)!);
    static void Until(Func<bool> done)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task Poll(){while(!done())await Task.Delay(5,timeout.Token);}
        var task=Poll();var frame=new DispatcherFrame();var dispatcher=Dispatcher.CurrentDispatcher;
        _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!task.IsCompleted)Dispatcher.PushFrame(frame);task.GetAwaiter().GetResult();
    }
    [STAThread] static int Main()
    {
        var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try{Run();}finally{SynchronizationContext.SetSynchronizationContext(prior);}
        Console.WriteLine($"PASS {checks} detached recorder candidate lifecycle checks. Synthetic local-session facts/clock/collectors only; no native WTS, live metrics, shared timer or UI launch.");return 0;
    }
    static void Run()
    {
        Check(FlightRecorderSessionEvidence.ValidHeader(0,20,1,0,1),"documented x64 local unlocked active header");
        foreach(var invalid in new[]{(2,20,1,0,1),(0,19,1,0,1),(0,20,0,0,1),(0,20,1,1,1),(0,20,1,0,0),(0,20,1,0,-1)})
            Check(!FlightRecorderSessionEvidence.ValidHeader(invalid.Item1,invalid.Item2,invalid.Item3,invalid.Item4,invalid.Item5),"unknown/locked/remote/truncated facts fail closed");
        long now=0;bool normal=false,unlocked=false,holdProof=false;int queries=0,metrics=0,detail=0,video=0,charge=0,forecast=0;GameMetrics flags=0;
        using var sampleRelease=new ManualResetEventSlim(true);using var proofEntered=new ManualResetEventSlim();using var proofRelease=new ManualResetEventSlim();
        using var data=new LiveData(readForecast:(_,_)=>{forecast++;throw new InvalidOperationException("unexpected synthetic forecast");},
            readMetrics:requested=>{flags=requested;Interlocked.Increment(ref metrics);if(!sampleRelease.Wait(TimeSpan.FromSeconds(8)))throw new TimeoutException();return new(15,35,55,4200);},
            readMonitor:_=>{Interlocked.Increment(ref detail);return new(null,null,null,null,null,null,[],[]);},
            readVideoMemory:()=>{Interlocked.Increment(ref video);return default;},readCharge:()=>{Interlocked.Increment(ref charge);throw new InvalidOperationException("unexpected synthetic charge");});
        data.NeedMetrics=()=>normal;data.NeedCharge=()=>false;
        var feed=data.AttachFlightRecorderCandidate(()=>now)??throw new Exception("candidate attach");Check(data.AttachFlightRecorderCandidate(()=>now)==null,"one candidate feed owner only");
        using var privacy=new FlightRecorderCandidatePrivacy(feed,()=>{Interlocked.Increment(ref queries);if(holdProof){proofEntered.Set();if(!proofRelease.Wait(TimeSpan.FromSeconds(8)))throw new TimeoutException();}return unlocked;});
        Check(feed.ReadState().PrivacyBlocked&&!privacy.TryAction(feed.ReadState().Revision,F.Command.Arm)&&queries==0,"candidate starts blocked before hooks, no arm/query");
        data.TickLocalFeeds(long.MaxValue);Check(metrics==0,"default off, no added request");
                privacy.InitializeAfterHooks();Check(feed.ReadState().PrivacyBlocked&&feed.ReadState().History.State==R.Mode.Disabled&&queries==1,"locked/unknown initial evidence stays blocked");
        unlocked=true;privacy.SessionChanged(SessionSwitchReason.SessionUnlock);Check(!feed.ReadState().PrivacyBlocked&&feed.ReadState().History.State==R.Mode.Disabled&&queries==2,"verified unlock unblocks only, no arm");
        data.TickLocalFeeds(long.MaxValue);Check(metrics==0,"startup proof never arms");
        long oldRevision=feed.ReadState().Revision;Check(privacy.TryAction(oldRevision,F.Command.Arm)&&queries==3,"explicit arm fresh session proof");
        sampleRelease.Reset();data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metrics)==1);data.TickLocalFeeds(long.MaxValue);
        Check(metrics==1&&flags==GameOverlayDemand.Basic&&!Idle(data),"one existing shared Basic request while armed");now=1000;sampleRelease.Set();Until(()=>Idle(data));
        Check(feed.ReadState().History.Points.Single().CpuPermille==150&&data.PerformanceHistory.Count==0&&detail==0,"actual synthetic candidate ring, no normal/detail request");
        Check(!privacy.TryAction(oldRevision,F.Command.Clear),"stale displayed revision rejects action");
        Field("active").SetValue(data,true);data.SetGameOverlayDemand(GameMetrics.Cpu|GameMetrics.Clock);now=2000;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));
        Check(metrics==2&&flags==(GameOverlayDemand.Basic|GameMetrics.Clock)&&data.GameOverlay.Load==new PerformanceSample.Values(15,null,null,4200),"candidate/game union preserves game mask and one shared sampler");
        data.SetGameOverlayDemand(GameMetrics.None);Field("active").SetValue(data,false);normal=true;now=3000;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));normal=false;
        Check(metrics==3&&detail==1&&data.PerformanceHistory.Count==1&&feed.ReadState().History.Points.Count==3,"candidate/normal union preserves existing history/detail behavior");
        SessionSwitchEventHandler? callback=null;var posted=new List<Action>();bool clipboardLocked=false;
        using var subscription=new SessionPrivacySubscription(h=>callback=h,h=>{if(callback==h)callback=null;},a=>posted.Add(a),b=>clipboardLocked=b,privacy.SessionChanged);
        void Signal(SessionSwitchReason reason)=>callback!(null!,new SessionSwitchEventArgs(reason));
        sampleRelease.Reset();now=4000;data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metrics)==4);
        Signal(SessionSwitchReason.SessionLock);Check(feed.ReadState().PrivacyBlocked&&feed.ReadState().History.Points.Count==0&&posted.Count==1&&!clipboardLocked,"existing lock signal clears immediately before dispatcher callback");
        Signal(SessionSwitchReason.SessionUnlock);Check(!feed.ReadState().PrivacyBlocked&&feed.ReadState().History.State==R.Mode.Disabled&&posted.Count==2,"unlock re-proofs, no auto rearm");
        Check(privacy.TryAction(feed.ReadState().Revision,F.Command.Arm),"explicit rearm after unlock");now=5000;sampleRelease.Set();Until(()=>Idle(data));Check(feed.ReadState().History.Points.Count==0,"old pre-lock in-flight generation cannot republish into new arm");
        foreach(var action in posted)action();Check(!clipboardLocked,"ordinary clipboard dispatcher lifecycle unchanged");posted.Clear();
        now=6000;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));Check(feed.ReadState().History.Points.Count==1,"new admitted generation publishes");
        sampleRelease.Reset();now=6500;data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metrics)==6);
        privacy.Suspend();Check(feed.ReadState().PrivacyBlocked&&feed.ReadState().History.Points.Count==0,"suspend clears RAM");unlocked=false;privacy.Resume();Check(feed.ReadState().PrivacyBlocked&&!privacy.TryAction(feed.ReadState().Revision,F.Command.Arm),"resume with unverifiable session remains blocked");
                unlocked=true;Signal(SessionSwitchReason.ConsoleConnect);Check(!feed.ReadState().PrivacyBlocked&&feed.ReadState().History.State==R.Mode.Disabled,"verified console reconnect unblocks only");
        Check(privacy.TryAction(feed.ReadState().Revision,F.Command.Arm),"explicit rearm after suspend");now=7000;sampleRelease.Set();Until(()=>Idle(data));
        Check(feed.ReadState().History.Points.Count==0&&privacy.TryAction(feed.ReadState().Revision,F.Command.Clear),"held pre-suspend sample cannot publish into resumed generation");
        foreach(var reason in new[]{SessionSwitchReason.ConsoleDisconnect,SessionSwitchReason.RemoteConnect,SessionSwitchReason.RemoteDisconnect,SessionSwitchReason.SessionLogoff})
        {Check(privacy.TryAction(feed.ReadState().Revision,F.Command.Arm),"explicit arm before boundary");Signal(reason);Check(feed.ReadState().PrivacyBlocked&&feed.ReadState().History.State==R.Mode.Disabled,"disconnect/remote/logoff clears");Signal(SessionSwitchReason.SessionUnlock);}
        // Force a stale positive unlock proof to return AFTER an authoritative
        // later lock. No native WTS call; deterministic fake evidence only.
        holdProof=true;proofEntered.Reset();proofRelease.Reset();var stale=Task.Run(()=>Signal(SessionSwitchReason.SessionUnlock));
        Check(proofEntered.Wait(TimeSpan.FromSeconds(3)),"held old unlock proof");Signal(SessionSwitchReason.SessionLock);holdProof=false;proofRelease.Set();stale.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        Check(feed.ReadState().PrivacyBlocked&&feed.ReadState().History.State==R.Mode.Disabled,"stale positive proof after lock cannot revive");Signal(SessionSwitchReason.SessionUnlock);
        holdProof=true;proofEntered.Reset();proofRelease.Reset();using(var cancel=new CancellationTokenSource())
        {
            long rev=feed.ReadState().Revision;var arm=Task.Run(()=>privacy.TryAction(rev,F.Command.Arm,cancel.Token));Check(proofEntered.Wait(TimeSpan.FromSeconds(3)),"held explicit candidate arm proof");
            cancel.Cancel();holdProof=false;proofRelease.Set();Check(!arm.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult()&&feed.ReadState().History.State==R.Mode.Disabled,"closed view cancels arm before publication");
        }
        Check(privacy.TryAction(feed.ReadState().Revision,F.Command.Arm),"fresh arm");sampleRelease.Reset();now=8000;data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metrics)==7);
        privacy.Dispose();sampleRelease.Set();Until(()=>Idle(data));Check(feed.ReadState().PrivacyBlocked&&feed.ReadState().History.Points.Count==0&&!privacy.TryAction(feed.ReadState().Revision,F.Command.Arm),"exit clears and late sample cannot publish");
        Check(video==0&&charge==0&&forecast==0,"no unrelated fake producer requested");data.Dispose();
    }
}
