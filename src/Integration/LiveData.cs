using System.Collections.Generic;
using System.Threading;
using WinNotch.Widgets;
using WinNotch.Settings;

namespace WinNotch.Integration;

// One source per window. UI consumers never initiate their own periodic requests.
internal sealed class LiveData : IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource lifetime = new();
    readonly PerformanceSample metrics = new();
    readonly MonitorDetails monitorDetails = new();
    readonly Func<GameMetrics,PerformanceSample.Values> readMetrics;
    readonly Func<bool,MonitorDetails.Snapshot> readMonitor;
    readonly Func<VideoMemory.Measurement> readVideoMemory;
    readonly Func<Task<PeripheralCharge.Summary>> readCharge;
    readonly FlightRecorderFeed? flightRecorderProof;
#if FLIGHT_RECORDER_CANDIDATE
    FlightRecorderFeed? flightRecorderCandidate;
    internal FlightRecorderFeed? AttachFlightRecorderCandidate(Func<long>? clock=null)
    {
        if(disposed||flightRecorderProof!=null||flightRecorderCandidate!=null)return null;
        var feed=new FlightRecorderFeed(clock??(()=>Environment.TickCount64));
        if(!feed.Attach()){feed.Dispose();return null;}return flightRecorderCandidate=feed;
    }
    FlightRecorderFeed? AttachedRecorder=>flightRecorderProof??flightRecorderCandidate;
#else
    FlightRecorderFeed? AttachedRecorder=>flightRecorderProof;
#endif
    GameMetrics gameDemand;
    long gameRevision,nextGameVram;
    internal GameOverlaySnapshot GameOverlay {get;private set;}
    internal event Action? GameOverlayChanged;

    internal void SetGameOverlayDemand(GameMetrics requested)
    {
        if(disposed)return;
        requested&=GameMetrics.All;
        if(gameDemand==requested)return;
        gameDemand=requested;++gameRevision;
        PublishGame(new(requested,default,default,null,false));
        // Next existing dispatcher tick admits only the requested work.
        if((requested&GameOverlayDemand.SampleMask)!=0)nextSample=0;
        if(requested.HasFlag(GameMetrics.Vram))nextGameVram=0;
        if(requested.HasFlag(GameMetrics.Battery))nextCharge=0;
    }
    bool CurrentGame(long revision)=>!disposed&&active&&gameDemand!=0&&revision==gameRevision;
    void PublishGame(GameOverlaySnapshot snapshot)
    {
        if(disposed||GameOverlay==snapshot)return;
        GameOverlay=snapshot;GameOverlayChanged?.Invoke();
    }
    // The historical chart consumes only network values; retain the full
    // snapshot (processes, cores, capacities) solely as the current detail.
    internal readonly record struct NetworkPoint(double? Download,double? Upload);
    readonly Queue<NetworkPoint> monitorHistory = new(16);
    internal IReadOnlyCollection<NetworkPoint> MonitorHistory => monitorHistory;
    internal MonitorDetails.Snapshot? MonitorSnapshot {get; private set;}
    internal event Action? MonitorChanged;
    internal DateTimeOffset? MonitorUpdatedAt {get; private set;}
    internal DateTimeOffset? MetricsUpdatedAt {get; private set;}
    bool detailSampling, monitorVisible;
    long nextDetail;
    internal void SetMonitorVisible(bool show)
    {
        if(disposed||monitorVisible==show)return;
        monitorVisible=show;
        if(show)
        {
            nextDetail=0;
            if(active && !detailSampling && NeedMetrics?.Invoke()==true) _=SampleMonitor();
        }
    }
    internal void RecordMonitor(MonitorDetails.Snapshot sample)
    {
        if(disposed)return;
        MonitorSnapshot=sample; MonitorUpdatedAt=DateTimeOffset.Now;
        if(monitorHistory.Count==16)monitorHistory.Dequeue();
        monitorHistory.Enqueue(new(sample.Download,sample.Upload));
        MonitorChanged?.Invoke();
    }
    async Task SampleMonitor()
    {
        detailSampling=true;
        bool heavy=active&&monitorVisible;
        nextDetail=Environment.TickCount64+(heavy?1800:4000);
        try{RecordMonitor(await Task.Run(()=>readMonitor(heavy)));}
        catch(Exception ex){Trace.TraceWarning(ex.Message);}
        finally
        {
            detailSampling=false;
            // A visible page opened while a lightweight reading was in flight.
            // Start one fresh heavy reading as soon as the previous task releases the sampler.
            if(!disposed && !heavy && active && monitorVisible && NeedMetrics?.Invoke()==true) _=SampleMonitor();
        }
    }
    async Task SampleGameVram()
    {
        detailSampling=true;
        long revision=gameRevision;
        nextGameVram=Environment.TickCount64+10000;
        try
        {
            var measured=await Task.Run(readVideoMemory);
            if(CurrentGame(revision))PublishGame(GameOverlay.WithVram(measured.VerifiedSingle));
        }
        catch(Exception ex)
        {
            if(CurrentGame(revision))PublishGame(GameOverlay.WithVram(default));
            Trace.TraceWarning(ex.GetType().Name);
        }
        finally
        {
            detailSampling=false;
            if(!disposed&&active&&monitorVisible&&NeedMetrics?.Invoke()==true)_=SampleMonitor();
        }
    }
    long nextLimits, nextWeather, nextCharge, nextSample;
    bool active, limitsVisible, forecasting, sampling, collecting, chargeDemand, disposed;
    CancellationTokenSource? limitsRequest;
    CancellationTokenSource? weatherRequest;
    long weatherRevision;
    readonly Func<string,CancellationToken,Task<Forecast>> readForecast;
    readonly AiUsageProviderRegistry aiUsage;
    readonly CodexRecoveryWatch codexRecovery=new(initialEnabled:true);
    internal CodexRecoveryWatch.Presentation CodexWatch=>codexRecovery.Snapshot;
    internal event Action? CodexWatchChanged;
    internal event Action<CodexRecoveryWatch.Notice>? CodexRecoveryReady;
    internal void SetCodexWatch(bool enable)
    {
        if(disposed)return;
        codexRecovery.SetEnabled(enable);CodexWatchChanged?.Invoke();
        // Preference changes never schedule work. Only the next otherwise eligible quota read observes it.
    }
    internal void CodexWatchSessionChanged(Microsoft.Win32.SessionSwitchReason reason)
    {
        if(reason==Microsoft.Win32.SessionSwitchReason.SessionLock)codexRecovery.SessionEvent(true);
        else if(reason is Microsoft.Win32.SessionSwitchReason.SessionLogoff or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)codexRecovery.SessionLost();
        else if(reason==Microsoft.Win32.SessionSwitchReason.SessionUnlock)codexRecovery.SessionEvent(false);
    }
    internal void ApplyCodexWatchSessionState(bool locked)
    {codexRecovery.ApplySessionState(locked);if(!disposed)CodexWatchChanged?.Invoke();}
    internal void PublishCodexWatch(CodexRecoveryWatch.Notice? notice)
    {
        if(disposed)return;
        if(notice!=null&&codexRecovery.AdmitNotice(notice))CodexRecoveryReady?.Invoke(notice);
        CodexWatchChanged?.Invoke();
    }
    void InvalidateCodexWatch(bool unavailable=false)
    {codexRecovery.Invalidate(unavailable);if(!disposed&&CodexWatch.Enabled)CodexWatchChanged?.Invoke();}
    internal IReadOnlyList<AiUsageProviderState> AiUsage=>aiUsage.Snapshots;
    internal event Action? AiUsageChanged{add=>aiUsage.Changed+=value;remove=>aiUsage.Changed-=value;}
    internal void SetAiUsageVisible(string providerId,bool visible)=>aiUsage.SetVisible(providerId,visible);
    public CodexLimits.Window[] Limits { get; private set; } = [];
    internal PetLibrary Pets { get; } = new();
    internal bool? CodexInstalled { get; private set; }
    internal CodexLimits.Window? DisplayLimit => CodexLimits.DisplayWindow(Limits);
    internal event Action? CodexInstallationChanged;
    public DateTime? Updated { get; private set; }
    internal string QuotaHint => Limits.Length == 0 ? Ui.Pick("Лимиты Codex недоступны", "Codex limits unavailable")
        : "Codex · " + string.Join(" / ", Array.ConvertAll(Limits, w => $"{w.Remaining}%")) + Ui.Pick(" осталось", " left") +
          (DisplayLimit?.Reset is { } reset ? Ui.Pick(" · сброс ", " · resets ") + reset.ToString("dd.MM HH:mm")+Ui.Pick(" (оценка сброса периода)"," (window reset estimate)") : "");
    public bool LimitsFailed { get; private set; }
    public Forecast? Weather { get; private set; }
    public string City { get; private set; } = "";
    public DateTime ForecastTime { get; private set; }
    public bool WeatherFailed { get; private set; }
    internal bool WeatherFetching=>forecasting;
    public PerformanceSample.Values Load { get; private set; }
    readonly List<PerformanceSample.Values> performanceHistory = new(60);
    internal IReadOnlyList<PerformanceSample.Values> PerformanceHistory => performanceHistory;
    internal event Action? MetricsChanged;
    internal void RecordMetrics(PerformanceSample.Values values)
    {
        if(disposed)return;
        Load=values; MetricsUpdatedAt=DateTimeOffset.Now;
        if(performanceHistory.Count==60)performanceHistory.RemoveAt(0);
        performanceHistory.Add(values);
        MetricsChanged?.Invoke();
    }
    public string Charge { get; private set; } = "—";
    PeripheralCharge.Reading[] deviceCharges=[];
    internal PeripheralCharge.Reading[] LowBattery {get;private set;}=[];
    internal int BatteryThreshold {get;private set;}=20;
    internal void SetBatteryThreshold(int threshold)
    {
        BatteryThreshold=Math.Clamp(threshold,0,100);
        LowBattery=PeripheralCharge.Low(deviceCharges,BatteryThreshold);
        if(active&&gameDemand.HasFlag(GameMetrics.Battery))PublishGame(GameOverlay.WithBatteries(GameOverlay.BatteryKnown?deviceCharges:null,BatteryThreshold));
        Changed?.Invoke();
    }
    internal void RecordDeviceCharges(PeripheralCharge.Reading[] readings)
    {
        deviceCharges=readings;
        LowBattery=PeripheralCharge.Low(readings,BatteryThreshold);
    }
    public string Details { get; private set; } = "";
    internal event Action? Changed, ForecastChanged, LimitsChanged;
    internal Func<bool>? NeedMetrics, NeedCharge;
    internal LiveData(Func<string,CancellationToken,Task<Forecast>>? readForecast=null,
        Func<GameMetrics,PerformanceSample.Values>? readMetrics=null,Func<bool,MonitorDetails.Snapshot>? readMonitor=null,
        Func<VideoMemory.Measurement>? readVideoMemory=null,Func<Task<PeripheralCharge.Summary>>? readCharge=null,
        FlightRecorderFeed? flightRecorderProof=null)
    {
        // A recorder owner is admitted ONLY by an explicit detached test
        // construction supplying all producers. Production constructs none.
        if(flightRecorderProof!=null&&(readForecast==null||readMetrics==null||readMonitor==null||readVideoMemory==null||readCharge==null||!flightRecorderProof.Attach()))
            throw new InvalidOperationException("Flight recorder proof requires one detached producer set");
        this.flightRecorderProof=flightRecorderProof;
        this.readForecast=readForecast??Forecast.Read;
        this.readMetrics=readMetrics??metrics.Read;
        this.readMonitor=readMonitor??monitorDetails.Read;
        this.readVideoMemory=readVideoMemory??monitorDetails.ReadVideoMemory;
        this.readCharge=readCharge??PeripheralCharge.Read;
        aiUsage=AiUsageProviders.Create(this);
        timer.Tick+=Tick;
    }

    internal void SetActive(bool visible)
    {
        if(disposed)return;
        if(flightRecorderProof!=null)throw new InvalidOperationException("Detached recorder proof cannot start shared timer");
        bool first=!timer.IsEnabled;
        if(!first&&active==visible)return;
        active=visible;
        if(!visible)SetGameOverlayDemand(GameMetrics.None);
        Pets.SetAutomaticRefresh(active&&CodexInstalled==true);
        // The shared timer continues collecting a bounded metrics history even
        // while the capsule is hidden. Network and peripheral feeds stay paused.
        if(first)timer.Start();
        if(visible && limitsVisible)nextLimits=0;
        if(!visible){InvalidateCodexWatch();limitsRequest?.Cancel();}
        Tick(null,EventArgs.Empty);
    }

    // Manual refresh uses the same bounded single request as regular sampling.
    // Detached fixtures never activate the collector or initiate process/network work.
    long lastManualRefresh=long.MinValue;
    internal void RefreshAiUsage()
    {
        if(disposed||!active||!limitsVisible||limitsRequest!=null)return;
        long now=Environment.TickCount64;
        if(lastManualRefresh!=long.MinValue&&now-lastManualRefresh<5000)return;
        lastManualRefresh=now;nextLimits=0;
        _=FetchLimits();
    }

    internal void SetLimitsVisible(bool visible)
    {
        if (disposed || limitsVisible == visible) return;
        limitsVisible = visible;
        if (visible && !LimitsFailed) nextLimits = 0;
        if (!visible&&limitsRequest!=null){InvalidateCodexWatch();limitsRequest.Cancel();}
        if (visible && active && limitsRequest == null && Environment.TickCount64 >= nextLimits)
            _ = FetchLimits();
    }

    long lastManualForecast=long.MinValue;
    internal void RefreshWeather()
    {
        if(disposed||!active||forecasting||City.Length==0)return;
        long now=Environment.TickCount64;
        if(lastManualForecast!=long.MinValue&&now-lastManualForecast<5000)return;
        lastManualForecast=now;nextWeather=0;
        _=FetchWeather();
    }

    internal void SetCity(string city)
    {
        if (disposed || City == city) return;
        City = city;
        ++weatherRevision;
        try{weatherRequest?.Cancel();}catch(AggregateException){Trace.TraceWarning("Forecast cancellation failed.");}
        Weather = null;
        ForecastTime = default;
        WeatherFailed = false;
        nextWeather = 0;
        ForecastChanged?.Invoke();
        if (active) Tick(null, EventArgs.Empty);
    }

    // Shared local feed pump is also the deterministic synthetic test entry;
    // it never starts AI/network/model work. Normal history remains bounded.
    internal void TickLocalFeeds(long now)
    {
        if(disposed)return;
        bool normal=NeedMetrics?.Invoke()==true;
        var demand=GameOverlayDemand.For(normal,active,gameDemand,active&&NeedCharge?.Invoke()==true,BatteryThreshold);
        if(!sampling&&now>=nextSample)
        {
            var recorderAdmission=AttachedRecorder?.CaptureAdmission();
            var flags=demand.SampleMetrics|(recorderAdmission!=null?GameOverlayDemand.Basic:GameMetrics.None);
            if(flags!=0)_=Sample(flags,normal,recorderAdmission);
        }
        if(!detailSampling)
        {
            if(demand.NormalDetails&&now>=nextDetail)_=SampleMonitor();
            else if(demand.VideoMemory&&now>=nextGameVram)_=SampleGameVram();
        }
        if(demand.Charge&&!chargeDemand)nextCharge=0;
        chargeDemand=demand.Charge;
        if(demand.Charge&&!collecting&&now>=nextCharge)_=FetchCharge();
    }

    void Tick(object? sender, EventArgs args)
    {
        long now = Environment.TickCount64;
        TickLocalFeeds(now);
        if(!active)return;
        Pets.RefreshVisible();
        if (limitsRequest == null && now >= nextLimits) _ = FetchLimits();
        if (!forecasting && City.Length > 0 && now >= nextWeather) _ = FetchWeather();
        Changed?.Invoke();
    }

    internal void SetCodexInstalled(bool installed)
    {
        if (CodexInstalled == installed) return;
        CodexInstalled = installed;
        Pets.SetAutomaticRefresh(active&&installed);
        if (!installed)
        {
            InvalidateCodexWatch(unavailable:true);
            Limits = [];
            Updated = null;
            LimitsFailed = false;
        }
        CodexInstallationChanged?.Invoke();
    }

    void PublishLimits(CodexLimits.Window[] snapshot)
    {
        if (snapshot.Length == 0) throw new InvalidOperationException();
        Limits = snapshot;
        Updated = DateTime.Now;
        LimitsFailed = false;
        long delay = 60000;
        foreach (var window in snapshot)
        {
            if (window.Reset is not { } reset) continue;
            var ms = (reset - DateTimeOffset.Now).TotalMilliseconds;
            if (ms > 0) delay = Math.Min(delay,(long)ms + 1000);
        }
        nextLimits = Environment.TickCount64 + delay;
        LimitsChanged?.Invoke();
        Changed?.Invoke();
    }

    async Task FetchLimits()
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        limitsRequest = request;
        bool live = limitsVisible;
        nextLimits = Environment.TickCount64 + 60000;
        try
        {
            var executable = await Task.Run(CodexLimits.FindExecutable);
            if (request.IsCancellationRequested) return;
            SetCodexInstalled(executable != null);
            if (executable == null){if(CodexWatch.Enabled)InvalidateCodexWatch(unavailable:true);return;}

            live = limitsVisible;
            var progress = live ? new Progress<CodexLimits.Window[]>(snapshot =>
            {
                if (limitsRequest == request && !request.IsCancellationRequested)
                    PublishLimits(snapshot);
            }) : null;
            var watchProgress=new Progress<CodexRecoveryWatch.Notice?>(notice=>
            {
                // The watch admission is independently generation-scoped; an
                // ordinary one-shot may finish before the queued UI callback.
                if(!request.IsCancellationRequested)PublishCodexWatch(notice);
            });
            var result = await Task.Run(() => CodexLimits.Read(request.Token,executable,progress,codexRecovery,watchProgress));
            if (!request.IsCancellationRequested) PublishLimits(result);
        }
        catch (Exception) when (request.IsCancellationRequested) { InvalidateCodexWatch(); }
        catch
        {
            InvalidateCodexWatch(unavailable:true);
            LimitsFailed = true;
            nextLimits = Environment.TickCount64 + 60000;
            LimitsChanged?.Invoke();
        }
        finally
        {
            limitsRequest = null;
            // A tab can reopen while the previous process is still shutting down.
            if (limitsVisible && (!live || request.IsCancellationRequested) && !LimitsFailed)
                nextLimits = 0;
        }
    }

    async Task FetchWeather()
    {
        if(disposed||forecasting||City.Length==0)return;
        using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        weatherRequest=request;forecasting=true;
        string city=City;
        long revision=weatherRevision;
        bool Current()=>!disposed&&ReferenceEquals(weatherRequest,request)&&!request.IsCancellationRequested&&
            revision==weatherRevision&&city==City;
        try
        {
            ForecastChanged?.Invoke();
            if(!Current())return;
            var forecast=await Task.Run(()=>readForecast(city,request.Token));
            if(!Current())return;
            Weather=forecast;
            ForecastTime=DateTime.Now;
            WeatherFailed=false;
        }
        catch(Exception) when(!Current()){}
        catch{WeatherFailed=true;}
        finally
        {
            // One in-flight collector until the old worker really settles,
            // even if the source ignores cancellation. A→B→A never reuses A's
            // prior result or marks today's new selection as failed.
            if(ReferenceEquals(weatherRequest,request))
            {
                bool accepted=Current();
                weatherRequest=null;forecasting=false;
                if(!disposed)
                {
                    nextWeather=accepted?Environment.TickCount64+(WeatherFailed?120000:1200000):0;
                    ForecastChanged?.Invoke();
                }
            }
        }
    }
    async Task FetchCharge()
    {
        collecting = true;
        long revision=gameRevision;
        try
        {
            var summary = await Task.Run(readCharge);
            if(disposed)return;
            Charge = summary.Label;
            Details = summary.Details;
            RecordDeviceCharges(summary.Devices);
            if(CurrentGame(revision))PublishGame(GameOverlay.WithBatteries(summary.Devices,BatteryThreshold));
        }
        catch
        {
            if(!disposed){Charge="—";Details="";RecordDeviceCharges([]);}
            if(CurrentGame(revision))PublishGame(GameOverlay.WithBatteries(null,BatteryThreshold));
        }
        finally
        {
            collecting=false;
            nextCharge=CurrentGame(gameRevision)&&gameDemand.HasFlag(GameMetrics.Battery)&&revision!=gameRevision?0:Environment.TickCount64+60000;
        }
    }

    async Task Sample(GameMetrics flags,bool normal,FlightRecorderTimeline.Generation? recorderAdmission)
    {
        sampling=true;
        long revision=gameRevision;
        nextSample=Environment.TickCount64+950;
        bool observed=false;
        try
        {
            var sample=await Task.Run(()=>readMetrics(flags));observed=true;
            AttachedRecorder?.Publish(recorderAdmission,sample);
            if(normal)RecordMetrics(sample);
            if(CurrentGame(revision))PublishGame(GameOverlay.WithLoad(sample));
        }
        catch(Exception ex)
        {
            if(!observed)AttachedRecorder?.Publish(recorderAdmission,default);
            if(CurrentGame(revision))PublishGame(GameOverlay.WithLoad(default));
            Trace.TraceWarning(ex.GetType().Name);
        }
        finally{sampling=false;}
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        codexRecovery.Dispose();
        AttachedRecorder?.Dispose();
        Pets.SetAutomaticRefresh(false);
        aiUsage.Dispose();
        timer.Stop();
        timer.Tick -= Tick;
        lifetime.Cancel();
        _ = Task.Run(metrics.Dispose);
    }
}
