using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using WinNotch.Audio;
using WinNotch.Widgets;

// Fake serial worker + delayed UI dispatcher using the SAME pure gate as
// AudioService. No NAudio object, system endpoint, mute/volume or capture call.
internal static class AudioRouteCheck
{
    static int checks;
    static void Check(bool state,string message)
    {
        if(!state)throw new InvalidOperationException(message);
        checks++;Console.WriteLine("OK audio route "+message);
    }
    sealed class Output(string id,float level)
    {
        internal readonly string Id=id;
        internal float Level=level;
        internal bool Muted;
        internal int Writes;
    }
    sealed class Fixture
    {
        internal readonly AudioRouteGate Gate=new();
        internal readonly Output A=new("synthetic-A",.4f),B=new("synthetic-B",.7f),C=new("synthetic-C",.5f);
        readonly Queue<Action> worker=new(),ui=new();
        Output? output;
        AudioRouteStamp? actual;
        internal VolumeState Shown;
        internal long Change(Output? next)
        {
            long request=Gate.RequestRebind();
            if(request!=0)worker.Enqueue(()=>Connect(request,next));
            return request;
        }
        void Connect(long request,Output? next)
        {
            if(!Gate.IsRequested(request))return;
            output=null;actual=null;
            if(next==null||Gate.Bind(request,next.Id) is not { } route)
            {
                Gate.Unavailable(request);
                ui.Enqueue(()=>{if(Gate.IsUnavailable(request))Shown=default;});return;
            }
            output=next;actual=route;
            Publish(new(next.Level,next.Muted,true,route));
        }
        internal void Publish(VolumeState reading)
        {
            // Same pre- and post-dispatch route admission as the real service.
            if(!Gate.IsBound(reading.Route))return;
            ui.Enqueue(()=>{if(Gate.IsBound(reading.Route))Shown=reading;});
        }
        internal void Level(AudioVolumeIntent intent)=>worker.Enqueue(()=>
        {
            if(output is { } target&&Gate.TryLevel(intent,actual,out float level))
            {target.Level=level;target.Writes++;}
        });
        internal void Mute(AudioRouteStamp? intent)=>worker.Enqueue(()=>
        {
            if(output is { } target&&Gate.CanWrite(intent,actual)){target.Muted=!target.Muted;target.Writes++;}
        });
        internal void DrainWorker(){while(worker.TryDequeue(out var a))a();}
        internal void DrainUi(){while(ui.TryDequeue(out var a))a();}
        internal void StartA(){Change(A);DrainWorker();DrainUi();}
    }
    internal static void Run()
    {
        checks=0;
        var f=new Fixture();f.StartA();var a=f.Shown.Route!.Value;
        Check(f.Shown.Available&&a.EndpointId==f.A.Id&&a.Generation>0&&f.Gate.IsBound(a),"initial actual endpoint ID + generation delivered with observed volume");
        f.Level(new(a,.21f));f.Mute(a);f.DrainWorker();
        Check(f.A.Level==.21f&&f.A.Muted&&f.B.Level==.7f&&!f.B.Muted&&f.A.Writes==2,"current exact route preserves ordinary volume and mute");
        f.Level(new(a,-.2f));f.DrainWorker();Check(f.A.Level==0,"finite under-range slider value normalized to zero");
        f.Level(new(a,1.2f));f.DrainWorker();Check(f.A.Level==1,"finite over-range slider value normalized to one");
        int before=f.A.Writes;
        f.Level(new(a,float.NaN));f.Level(new(a,float.PositiveInfinity));f.Level(new(null,.3f));f.Mute(null);f.DrainWorker();
        Check(f.A.Writes==before,"nonfinite or unbound intents never reach native setters");

        // The pre-fix source/fake reproduction wrote B using a closure over
        // mutable output while the UI still showed A. Invalidate synchronously
        // at the notification, including intents already waiting in the FIFO.
        f.Level(new(a,.31f));
        f.Publish(new(.91f,false,true,a)); // queued old UI callback before switch
        f.Change(f.B);
        Check(f.Shown.Route==a&&!f.Gate.IsBound(a),"default notification invalidates old generation before Connect or UI delivery");
        f.Level(new(a,.16f));f.Mute(a);f.DrainWorker();
        Check(f.Shown.Route==a&&f.A.Writes==before&&f.B.Writes==0&&f.B.Level==.7f&&!f.B.Muted,
            "stale queued A volume/mute cannot change old A or replacement B");
        f.DrainUi();var b=f.Shown.Route!.Value;
        Check(b.EndpointId==f.B.Id&&b.Generation>a.Generation&&f.Shown.Level==.7f,"new endpoint observed and delivered; queued old A callback dropped");
        f.Publish(new(.99f,true,true,a));f.DrainUi();
        Check(f.Shown.Route==b&&f.Shown.Level==.7f&&!f.Shown.Muted,"old callback delivered after new route cannot overwrite B level/mute");
        f.Publish(new(.61f,false,true,b));f.DrainUi();Check(f.Shown.Level==.61f,"current callback still updates UI");
        Check(!f.Gate.CanWrite(b,a)&&!f.Gate.TryLevel(new(b,.3f),a,out _),"matching generation alone cannot target a different bound endpoint");
        f.Level(new(b,.55f));f.Mute(b);f.DrainWorker();
        Check(f.B.Level==.55f&&f.B.Muted,"fresh explicit B gesture remains functional");

        // Same endpoint ID after resume/reconnect still receives a fresh stamp.
        f.Change(f.B);f.DrainWorker();f.DrainUi();var b2=f.Shown.Route!.Value;
        Check(b.EndpointId==b2.EndpointId&&b.Generation!=b2.Generation&&!f.Gate.IsBound(b),"same physical endpoint ID reconnect invalidates former generation");
        before=f.B.Writes;f.Level(new(b,.88f));f.Mute(b);f.DrainWorker();Check(f.B.Writes==before,"stale same-ID command cannot reanimate on reconnect");
        f.Change(f.A);f.Change(f.C);f.DrainWorker();f.DrainUi();var c=f.Shown.Route!.Value;
        Check(c.EndpointId==f.C.Id&&c.Generation>b2.Generation&&!f.Gate.IsBound(b2),"outdated queued Connect does not bind or publish intermediate route");
        f.Change(null);f.DrainWorker();f.DrainUi();
        Check(!f.Shown.Available&&f.Shown.Route==null&&!f.Gate.IsBound(c),"unavailable/default device loss clears route instead of leaving actionable old state");
        before=f.C.Writes;f.Level(new(c,.99f));f.Mute(c);f.DrainWorker();Check(f.C.Writes==before,"no active endpoint means no write");

        var gate=new AudioRouteGate();long old=gate.RequestRebind(),fresh=gate.RequestRebind();
        Check(gate.Bind(old,"old")==null&&!gate.IsRequested(old)&&gate.IsRequested(fresh),"out-of-order connect completion rejected by request epoch");
        gate.Unavailable(old);
        Check(gate.IsRequested(fresh)&&gate.IsUnavailable(fresh)&&gate.Bind(fresh,"")==null,"stale failure cannot invalidate current request; missing endpoint ID cannot bind");
        var valid=gate.Bind(fresh,"actual")!.Value;
        Check(gate.Bind(fresh,"another")==null&&gate.IsBound(valid),"one request cannot bind two endpoint IDs");
        gate.Unavailable(old);Check(gate.IsBound(valid)&&!gate.IsUnavailable(old),"late unavailable notification cannot blank newer binding");
        gate.Unavailable(fresh);Check(gate.IsUnavailable(fresh)&&!gate.IsBound(valid)&&gate.Bind(fresh,"actual")==null,"failed current binding invalidated, stale same-epoch rebinding forbidden");
        Check(gate.Close()&&!gate.Close()&&gate.RequestRebind()==0&&!gate.IsRequested(fresh)&&!gate.IsBound(valid),"dispose invalidates existing commands/callbacks and prevents rebind");

        // Real paced writer with typed gesture payload. Old A's value stays A
        // even if its drain is delayed beyond a new B delivery. This is the
        // exact failure reproduced by LatestWriter<double> before the fix.
        f=new();f.StartA();var gesture=new AudioVolumeGesture();
        Check(gesture.Update(f.Shown)&&gesture.Displayed==f.Shown.Route,"gesture tracks actual delivered route, not worker's hidden default");
        gesture.Capture(true);
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int sent=0;
        var writer=new LatestWriter<AudioVolumeIntent>(intent=>
        {
            f.Level(intent);
            return ++sent==1?held.Task:Task.CompletedTask;
        },0);
        var firstIntent=gesture.Bind(.20);var delayedOld=gesture.Bind(.86);
        Check(firstIntent.Route==f.Shown.Route&&delayedOld.Route==firstIntent.Route,"stamp embedded at gesture submission before paced writer");
        writer.Submit(firstIntent);writer.Submit(delayedOld);f.DrainWorker();
        Check(writer.Busy&&f.A.Level==.20f&&f.B.Level==.7f,"real LatestWriter holds next old stamped value while first A command in flight");
        f.Change(f.B);f.DrainWorker();f.DrainUi();
        Check(gesture.Update(f.Shown)&&gesture.Displayed!.Value.EndpointId==f.B.Id&&gesture.Bind(.99).Route==null,"route change clears captured gesture; late delivered input cannot capture replacement B without new gesture");
        held.SetResult();writer.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();f.DrainWorker();
        Check(f.A.Level==.20f&&f.B.Level==.7f&&f.B.Writes==0,"old A paced value dropped on worker, never applied to B even without UI cancellation");
        gesture.Capture(true);var newIntent=gesture.Bind(.64);writer.Submit(newIntent);writer.WhenIdle.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();f.DrainWorker();
        Check(newIntent.Route==f.Shown.Route&&f.B.Level==.64f&&f.B.Writes==1,"new explicit B gesture submits fresh stamped value");
        gesture.Capture(false);Check(gesture.Bind(.9).Route==null,"gesture finish cannot produce further bound values");
        gesture.Capture(true);var keyboard=gesture.Bind(.62);gesture.Capture(false);
        f.Change(f.A);f.DrainWorker();f.DrainUi();gesture.Update(f.Shown);f.Level(keyboard);f.DrainWorker();
        Check(f.B.Level==.64f&&f.A.Level==.20f,"queued old keyboard action also remains bound and is safely rejected");
        Check(!gesture.Update(f.Shown),"same route update does not cancel a legitimate active gesture");

        f=new();f.StartA();a=f.Shown.Route!.Value;f.Level(new(a,.1f));f.Publish(new(.99f,true,true,a));f.Gate.Close();f.DrainWorker();f.DrainUi();
        Check(f.A.Level==.4f&&f.A.Writes==0&&f.Shown.Level==.4f,"dispose before queued callbacks/writes drains without native changes or stale UI update");
        DetachedRoutes();
        Console.WriteLine($"PASS audio-route {checks}/{checks} (fake endpoints, real LatestWriter, detached widgets; no devices)");
    }
    // These are actual existing WPF views, not a mock view model. No real
    // AudioService, audio/brightness feed, HWND, mouse or keyboard is used.
    static void DetachedRoutes()
    {
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        WinNotch.Ui.Apply(app.Resources,false);
        var player=new Player();
        using var data=new WinNotch.Integration.LiveData();using var tools=new ToolsPanel();
        var submitted=new List<AudioVolumeIntent>();
        var home=new Home(data,tools,player,_=>{},submitted.Add);
        var a=new AudioRouteStamp(1,"synthetic-widget-a");var b=new AudioRouteStamp(2,"synthetic-widget-b");
        var first=new VolumeState(.41f,false,true,a);var next=new VolumeState(.73f,true,true,b);
        player.ShowVolume(first);home.UpdateVolume(first);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var playerGesture=(AudioVolumeGesture)typeof(Player).GetField("volumeGesture",flags)!.GetValue(player)!;
        var homeGesture=(AudioVolumeGesture)typeof(Home).GetField("volumeGesture",flags)!.GetValue(home)!;
        var playerAdjusting=typeof(Player).GetField("adjusting",flags)!;
        var homeAdjusting=typeof(Home).GetField("adjusting",flags)!;
        playerGesture.Capture(true);homeGesture.Capture(true);playerAdjusting.SetValue(player,true);homeAdjusting.SetValue(home,true);
        player.Volume.Value=.89;home.Volume.Value=.89;
        player.ShowVolume(new VolumeState(.50f,false,true,a));home.UpdateVolume(new VolumeState(.50f,false,true,a));
        Check(Math.Abs(player.Volume.Value-.89)<.0001&&Math.Abs(home.Volume.Value-.89)<.0001&&playerGesture.Bind(.9).Route==a&&homeGesture.Bind(.9).Route==a,
            "detached Player/Home preserve an active same-route preview");
        player.ShowVolume(next);home.UpdateVolume(next);
        Check(Math.Abs(player.Volume.Value-.73)<.0001&&Math.Abs(home.Volume.Value-.73)<.0001&&
            !((bool)playerAdjusting.GetValue(player)!)&&!((bool)homeAdjusting.GetValue(home)!)&&
            playerGesture.Bind(.99).Route==null&&homeGesture.Bind(.99).Route==null&&submitted.Count==0,
            "actual Player/Home route change replaces old slider preview, clears gesture, does not submit a hardware write");
        player.ShowVolume(default);home.UpdateVolume(default);
        Check(!player.Volume.IsEnabled&&!player.Mute.IsEnabled&&!home.Volume.IsEnabled&&playerGesture.Displayed==null&&homeGesture.Displayed==null,
            "actual detached controls disable on unavailable route and hold no writable stamp");
    }
}
