using System.Reflection;
using System.Windows.Threading;
using WinNotch.Integration;
using WinNotch.Settings;
using T=WinNotch.Integration.FlightRecorderTimeline;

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
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try{Run();}finally{SynchronizationContext.SetSynchronizationContext(prior);}
        Console.WriteLine($"PASS {checks} detached Flight Recorder shared-feed checks. Fake collectors/clock only; no native sampling, shared timer, network or UI.");return 0;
    }
    static void Run()
    {
        long now=0;bool clockFailure=false,normal=false,failNext=false;int clockReads=0,metricCalls=0,monitorCalls=0,videoCalls=0,chargeCalls=0,forecastCalls=0;
        using var release=new ManualResetEventSlim(true);var flags=GameMetrics.None;
        using var feed=new FlightRecorderFeed(()=>{clockReads++;if(clockFailure)throw new InvalidOperationException("fixture clock");return now;});
        // Missing explicit fake producer set must fail before proof attachment.
        try{using var invalid=new LiveData(flightRecorderProof:feed);throw new Exception("implicit native producers allowed");}catch(InvalidOperationException){checks++;}
        using var data=new LiveData(readForecast:(_,_)=>{forecastCalls++;throw new InvalidOperationException("unexpected forecast");},
            readMetrics:requested=>{flags=requested;Interlocked.Increment(ref metricCalls);if(!release.Wait(TimeSpan.FromSeconds(8)))throw new TimeoutException();if(failNext)throw new InvalidOperationException("fixture metrics failure");return new(0,66.6,77.7,4200);},
            readMonitor:_=>{Interlocked.Increment(ref monitorCalls);return new(null,null,null,null,null,null,[],[]);},
            readVideoMemory:()=>{Interlocked.Increment(ref videoCalls);return default;},
            readCharge:()=>{Interlocked.Increment(ref chargeCalls);throw new InvalidOperationException("unexpected charge");},flightRecorderProof:feed);
        data.NeedMetrics=()=>normal;data.NeedCharge=()=>false;
        Check(!feed.Attach(),"second sampler ownership refused");
        try{data.SetActive(true);throw new Exception("proof shared timer started");}catch(InvalidOperationException){checks++;}
        data.TickLocalFeeds(long.MaxValue);Check(metricCalls==0&&feed.Inspect().State==T.Mode.Disabled&&clockReads==0&&!feed.Arm(),"proof begins privacy-blocked, disabled, no clock or sample");
        feed.SetPrivacyBlocked(false);data.TickLocalFeeds(long.MaxValue);Check(metricCalls==0&&clockReads==0&&feed.Inspect().Points.Count==0,"unlock does not arm");
        Check(feed.Arm(),"explicit arm");release.Reset();data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metricCalls)==1);
        data.TickLocalFeeds(long.MaxValue);Check(metricCalls==1&&flags==GameOverlayDemand.Basic&&!Idle(data),"one existing in-flight Basic request even across repeated ticks");
        now=1000;release.Set();Until(()=>Idle(data));var point=feed.Inspect().Points.Single();
        Check(point.CpuPermille==0&&point.GpuPermille==666&&point.RamPermille==777&&point.ElapsedMs==1000,"actual synthetic basic metrics published, exact zero preserved");
        Check(data.PerformanceHistory.Count==0&&monitorCalls==0&&videoCalls==0&&chargeCalls==0&&forecastCalls==0,"recorder-only demand does not collect detail/normal history/other feeds");
        // No SetActive: fake visibility only, same detached test convention as GameOverlayCoreCheck.
        Field("active").SetValue(data,true);data.SetGameOverlayDemand(GameMetrics.Cpu|GameMetrics.Clock);
        now=2000;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));
        Check(metricCalls==2&&flags==(GameOverlayDemand.Basic|GameMetrics.Clock)&&feed.Inspect().Points.Count==2,"game + recorder union shares one request");
        Check(data.GameOverlay.Load==new PerformanceSample.Values(0,null,null,4200)&&data.PerformanceHistory.Count==0,"unrequested game metrics not exposed, no fabricated normal history");
        data.SetGameOverlayDemand(GameMetrics.None);Field("active").SetValue(data,false);normal=true;now=3000;
        data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));Check(metricCalls==3&&flags==GameOverlayDemand.Basic&&monitorCalls==1&&data.PerformanceHistory.Count==1&&feed.Inspect().Points.Count==3,"ordinary + recorder union preserves normal history and existing detail policy");
        normal=false;failNext=true;now=4000;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));failNext=false;
        point=feed.Inspect().Points[^1];Check(metricCalls==4&&point.CpuPermille==null&&point.GpuPermille==null&&point.RamPermille==null,"failed producer records unknown, not invented zero");
        Check(feed.MarkIncident()&&feed.Inspect().Events.Count==1,"incident mark retained without metadata");
        release.Reset();now=5000;data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metricCalls)==5);
        feed.SetPrivacyBlocked(true);Check(feed.Inspect().State==T.Mode.Disabled&&feed.Inspect().Points.Count==0&&feed.Inspect().Events.Count==0&&!feed.Arm(),"lock discards RAM history/marks and disables explicit arm");
        feed.SetPrivacyBlocked(false);Check(feed.Arm(),"unlock permits new explicit arm");now=6000;release.Set();Until(()=>Idle(data));
        Check(feed.Inspect().Points.Count==0,"late pre-lock sample rejected after unlock and new generation");
        now=7000;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));Check(metricCalls==6&&feed.Inspect().Points.Count==1,"new generation accepts only new admitted sample");
        release.Reset();now=8000;data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metricCalls)==7);
        Check(feed.Freeze(),"stop freezes exact horizon");var frozen=feed.Inspect();now=9000;release.Set();Until(()=>Idle(data));
        Check(feed.Inspect().State==T.Mode.Frozen&&feed.Inspect().AsOfMs==frozen.AsOfMs&&feed.Inspect().Points.SequenceEqual(frozen.Points),"late result cannot republish frozen snapshot");
        data.TickLocalFeeds(long.MaxValue);Check(metricCalls==7,"frozen no recorder demand");
        feed.SetPrivacyBlocked(true);Check(feed.Inspect().State==T.Mode.Disabled&&feed.Inspect().Points.Count==0,"lock clears frozen RAM snapshot");feed.SetPrivacyBlocked(false);normal=true;release.Reset();now=10_000;data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metricCalls)==8);
        Check(feed.Arm(),"arm during ordinary sample");now=11_000;release.Set();Until(()=>Idle(data));
        Check(feed.Inspect().Points.Count==0&&data.PerformanceHistory.Count==2,"pre-arm ordinary sample cannot join recorder, ordinary completion preserved");
        now=12_000;clockFailure=true;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));clockFailure=false;
        Check(feed.Inspect().State==T.Mode.Disabled&&data.PerformanceHistory.Count==3,"clock fault clears recorder without breaking ordinary publication");
        normal=false;Check(feed.Arm(),"explicit re-arm after clock fault");now=13_000;release.Reset();data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metricCalls)==10);
        data.Dispose();release.Set();Until(()=>Idle(data));
        Check(feed.Inspect().State==T.Mode.Disabled&&feed.Inspect().Points.Count==0&&!feed.Arm(),"LiveData disposal clears and cannot be revived by late result");
        Check(videoCalls==0&&chargeCalls==0&&forecastCalls==0,"no unrelated fake producer was requested");
    }
}
