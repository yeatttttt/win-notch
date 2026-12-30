using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;

internal static class GameOverlayCoreCheck
{
    static int checks;
    static void Check(bool state,string label)
    {
        if(!state)throw new InvalidOperationException("Game overlay: "+label);
        checks++;Console.WriteLine("OK game overlay "+label);
    }
    const ulong GiB=1024UL*1024*1024;
    static readonly VideoMemory.Adapter adapter=new(0x12,0x34,16*GiB);
    const string counter="luid_0x00000012_0x00000034_phys_0";
    static VideoMemory.Measurement Single(ulong amount)=>VideoMemory.Measure([new(counter,amount)],[adapter]);
    static void Pure()
    {
        var defaults=new Preferences();
        Check(!defaults.GameOverlay&&defaults.Metrics==GameMetrics.Performance&&defaults.GameAnchor==GameOverlayAnchor.TopCenter,"fresh overlay off, core four metric choices and independent top-center anchor");
        var old=JsonSerializer.Deserialize<Preferences>("{\"GameOverlay\":true,\"Metrics\":31}")!.Normalized();
        Check(old.GameOverlay&&(int)old.Metrics==31&&!old.Metrics.HasFlag(GameMetrics.Vram)&&old.GameAnchor==GameOverlayAnchor.TopCenter,"previous numeric mask exactly preserved, no forced optional migration");
        var odd=defaults with{Metrics=(GameMetrics)255,GameAnchor=(GameOverlayAnchor)99};
        Check(odd.Normalized().Metrics==GameMetrics.All&&odd.Normalized().GameAnchor==GameOverlayAnchor.TopCenter,"unknown flags and anchor normalize without moving ordinary dock");
        var latest=defaults with{Position=new("fixture",DockEdge.Left,true),GameAnchor=GameOverlayAnchor.TopLeft};
        var edited=defaults with{GameAnchor=GameOverlayAnchor.TopRight,GameOverlay=true,Metrics=GameMetrics.Vram};
        var merged=Preferences.MergeOptions(latest,defaults,edited);
        Check(merged.Position==latest.Position&&merged.GameAnchor==GameOverlayAnchor.TopRight&&merged.Metrics==GameMetrics.Vram,"explicit game anchor/flags merge independent of ordinary dock");
        var automatic=Preferences.OrdinaryOptionsDraft(defaults,edited);
        Check(automatic.GameAnchor==defaults.GameAnchor&&automatic.GameOverlay==defaults.GameOverlay&&automatic.Metrics==defaults.Metrics,"ordinary auto-save cannot activate or change explicit game settings");
        Check(GameOverlayDemand.Visible(true,true,false,false,true,GameMetrics.Performance)==GameMetrics.Performance&&
            GameOverlayDemand.Visible(true,true,false,false,true,0)==0,"visible enabled metrics admitted only by game strip demand");
        foreach(var item in new[]{GameOverlayDemand.Visible(false,true,false,false,true,GameMetrics.All),
            GameOverlayDemand.Visible(true,true,false,true,true,GameMetrics.All),GameOverlayDemand.Visible(true,true,false,false,false,GameMetrics.All),
            GameOverlayDemand.Visible(true,false,false,false,true,GameMetrics.All),GameOverlayDemand.Visible(true,true,true,false,true,GameMetrics.All)})
            Check(item==0,"hidden/sliding/dismissed/non-game/expanded overlay has no demand");
        Check(GameOverlayDemand.For(false,true,GameMetrics.Cpu|GameMetrics.Clock|GameMetrics.Vram,false,20)==new GameOverlayDemand(GameMetrics.Cpu|GameMetrics.Clock,false,true,false),
            "game-only reads requested real CPU clock and VRAM, not disabled GPU/RAM or process/network details");
        Check(GameOverlayDemand.For(false,true,GameMetrics.Battery,false,0)==default&&GameOverlayDemand.For(false,false,GameMetrics.All,true,20)==default,
            "explicitly disabled low threshold and inactive game never request battery or other samples");
        Check(GameOverlayDemand.For(true,false,0,true,20)==new GameOverlayDemand(GameOverlayDemand.Basic,true,false,false),"existing normal history retains own policy independent of hidden game");
        Check(GameOverlayDemand.For(true,true,GameMetrics.Clock|GameMetrics.Battery,false,20)==new GameOverlayDemand(GameOverlayDemand.Basic|GameMetrics.Clock,true,false,true),"ordinary and game demands union one shared request, not two schedulers");
        Check(!GameOverlayDemand.OutsideObserver(true,false,false,true,true,false)&&!GameOverlayDemand.OutsideObserver(true,true,false,false,true,false)&&
            GameOverlayDemand.OutsideObserver(true,false,false,false,true,false)&&!GameOverlayDemand.OutsideObserver(true,false,false,false,true,true),
            "only stable ordinary expanded capsule may observe outside mouse; never game or slide/hover preview");
        Check(ShortcutKeys.TryParse("Alt+=",out var keys)&&keys.MatchesMessage((nint)(0xBBu<<16|1u))&&
            !keys.MatchesMessage((nint)(0xBBu<<16|2u))&&!keys.MatchesMessage((nint)(0x41u<<16|1u))&&!default(ShortcutKeys).MatchesMessage(0),
            "stale differently registered WM_HOTKEY cannot toggle; no input hook or registration in fixture");
        long previous=0,start=System.Diagnostics.Stopwatch.Frequency;
        Check(!PerformanceSample.FreshInterval(ref previous,start)&&PerformanceSample.FreshInterval(ref previous,start*2)&&
            !PerformanceSample.FreshInterval(ref previous,start*8)&&PerformanceSample.FreshInterval(ref previous,start*9),
            "first sample and long no-demand gap reprime rates, never show old interval as current utilization");
        var measured=Single(3*GiB);
        Check(measured.VerifiedSingle==new VideoMemory.Usage(3*GiB,16*GiB)&&Single(0).VerifiedSingle.Used==0,"single identified adapter true dedicated usage/capacity including zero");
        var second="luid_0x00000056_0x00000078_phys_0";var other=new VideoMemory.Adapter(0x56,0x78,8*GiB);
        measured=VideoMemory.Measure([new(counter,3*GiB),new(second,GiB)],[adapter,other]);
        Check(measured.Aggregate==new VideoMemory.Usage(4*GiB,24*GiB)&&measured.VerifiedSingle==default,"valid multi-adapter aggregate remains System-only; overlay unknown");
        Check(VideoMemory.Measure([new(counter,3*GiB)],[adapter,other]).VerifiedSingle==default&&
            VideoMemory.Measure([new(counter,3*GiB)],[]).VerifiedSingle==default,"missing counter or capacity never claims dedicated fraction");
        Check(VideoMemory.Measure([new(counter,3*GiB),new(second,GiB)],[adapter,other with{Software=true}]).VerifiedSingle.Total==16*GiB,
            "known software descriptor excluded, single physical proof retained");
        Check(VideoMemory.Measure([new(counter,3*GiB),new(counter,3*GiB)],[adapter]).VerifiedSingle==default&&
            VideoMemory.Measure([new(counter.Replace("phys_0","phys_1"),3*GiB)],[adapter]).VerifiedSingle==default&&
            VideoMemory.Measure([new(counter,17*GiB)],[adapter]).VerifiedSingle==default,"duplicate, linked-node or impossible usage not claimed as one GPU");
        Check(VideoMemory.Measure([new(counter,1)],[adapter,adapter]).VerifiedSingle==default&&
            VideoMemory.Measure([new(counter,0)],[adapter with{Capacity=0}]).VerifiedSingle==default,"ambiguous same LUID and zero capacity rejected");
        var snapshot=new GameOverlaySnapshot(GameMetrics.Cpu|GameMetrics.Vram|GameMetrics.Battery,default,default,null,false)
            .WithLoad(new(double.NaN,90,80,4000)).WithVram(new(17,16)).WithBatteries([new("bad","fixture",-1,0)],20);
        Check(snapshot.Load==default&&snapshot.VerifiedVram==default&&snapshot.LowBattery==null&&!snapshot.BatteryKnown,"invalid/disabled values never fabricated or shown");
        snapshot=snapshot.WithLoad(new(0,90,80,4000)).WithVram(new(0,16)).WithBatteries([new("healthy","fixture",50,0),new("warn","fixture",20,0)],20);
        Check(snapshot.Load.Cpu==0&&snapshot.VerifiedVram.Used==0&&snapshot.BatteryKnown&&snapshot.LowBattery==null,"genuine zero valid, healthy/equal-threshold battery not shown as warning");
        snapshot=snapshot.WithBatteries([new("a","fixture",15,0),new("b","fixture",7,0)],20);
        Check(snapshot.LowBattery?.Level==7&&snapshot.WithBatteries(null,20).LowBattery==null&&snapshot.WithBatteries([new("b","fixture",7,0)],0).LowBattery==null,
            "only actual lowest below threshold, missing or disabled drops warning");
    }
    static FieldInfo Field(string name)=>typeof(LiveData).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!;
    static bool Idle(LiveData data)=>new[]{"sampling","detailSampling","collecting"}.All(name=>!(bool)Field(name).GetValue(data)!);
    static void Until(Func<bool> done)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task Poll(){while(!done())await Task.Delay(10,timeout.Token);}
        var task=Poll();var frame=new DispatcherFrame();var dispatcher=Dispatcher.CurrentDispatcher;
        _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!task.IsCompleted)Dispatcher.PushFrame(frame);task.GetAwaiter().GetResult();
    }
    static void SharedFeeds()
    {
        using var release=new ManualResetEventSlim(false);var charge=new TaskCompletionSource<PeripheralCharge.Summary>(TaskCreationOptions.RunContinuationsAsynchronously);
        int metricCalls=0,videoCalls=0,chargeCalls=0,monitorCalls=0,events=0;GameMetrics seen=0;bool normal=false;
        using var data=new LiveData(readMetrics:flags=>{seen=flags;Interlocked.Increment(ref metricCalls);if(!release.Wait(10000))throw new TimeoutException();return new(55,66,77,4200);},
            readMonitor:heavy=>{Interlocked.Increment(ref monitorCalls);return new(null,null,null,null,null,null,[],[]);},
            readVideoMemory:()=>{Interlocked.Increment(ref videoCalls);if(!release.Wait(10000))throw new TimeoutException();return Single(3*GiB);},
            readCharge:()=>{Interlocked.Increment(ref chargeCalls);return charge.Task;});
        data.NeedMetrics=()=>normal;data.NeedCharge=()=>false;data.GameOverlayChanged+=()=>events++;
        // Never call SetActive (starts network/shared timer). Exercise exact
        // local tick route with fake collectors and detached visibility state.
        Field("active").SetValue(data,true);
        data.TickLocalFeeds(long.MaxValue);Check(metricCalls==0&&videoCalls==0&&chargeCalls==0&&monitorCalls==0,"visible capsule with no normal/game demand does not start local collectors");
        data.SetGameOverlayDemand(GameMetrics.Cpu|GameMetrics.Clock|GameMetrics.Vram|GameMetrics.Battery);
        data.TickLocalFeeds(long.MaxValue);Until(()=>Volatile.Read(ref metricCalls)==1&&Volatile.Read(ref videoCalls)==1&&Volatile.Read(ref chargeCalls)==1);
        Check(seen==(GameMetrics.Cpu|GameMetrics.Clock)&&monitorCalls==0&&!Idle(data),"one shared in-flight sample, VRAM-only detail, one shared battery read; no process/network details");
        data.TickLocalFeeds(long.MaxValue);Check(metricCalls==1&&videoCalls==1&&chargeCalls==1,"repeated tick coalesces in-flight requests");
        data.SetGameOverlayDemand(GameMetrics.None);data.TickLocalFeeds(long.MaxValue);
        Check(data.GameOverlay==default&&metricCalls==1&&videoCalls==1&&chargeCalls==1,"hide immediately clears snapshot and schedules no further game work");
        release.Set();charge.SetResult(new("fixture","fixture",[new("device","fixture",7,0)]));Until(()=>Idle(data));
        Check(data.GameOverlay==default&&data.PerformanceHistory.Count==0&&data.MonitorHistory.Count==0,"late pre-hide completion cannot republish game or fabricate normal history");
        data.SetGameOverlayDemand(GameMetrics.All);data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));
        Check(metricCalls==2&&videoCalls==2&&chargeCalls==2&&monitorCalls==0&&data.GameOverlay.Load==new PerformanceSample.Values(55,66,77,4200)&&
            data.GameOverlay.VerifiedVram==new VideoMemory.Usage(3*GiB,16*GiB)&&data.GameOverlay.LowBattery?.Level==7,"reopened game publishes actual new snapshot from existing shared fake producers");
        data.SetBatteryThreshold(0);Check(data.GameOverlay.LowBattery==null&&!data.GameOverlay.BatteryKnown,"changing explicit battery threshold immediately clears game alert");
        data.SetGameOverlayDemand(GameMetrics.Battery);data.TickLocalFeeds(long.MaxValue);Check(metricCalls==2&&videoCalls==2&&chargeCalls==2,"battery-only + disabled threshold admits zero work");
        data.SetGameOverlayDemand(GameMetrics.None);Field("active").SetValue(data,false);normal=true;data.TickLocalFeeds(long.MaxValue);Until(()=>Idle(data));
        Check(metricCalls==3&&seen==GameOverlayDemand.Basic&&monitorCalls==1&&videoCalls==2&&chargeCalls==2&&data.PerformanceHistory.Count==1&&data.MonitorHistory.Count==1,
            "normal bounded history continues with original actual basic sampler and no hidden game-only work");
        Check(events>=5&&data.GameOverlay==default,"game snapshot change events and zero-demand state remain coherent");
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try{Pure();SharedFeeds();Console.WriteLine($"OK {checks} Game overlay core checks (synthetic shared feeds; no game, hardware, hotkey registration or mouse hook)");}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }
}
