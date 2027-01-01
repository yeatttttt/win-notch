using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;

internal static class BatteryCacheCheck
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new Exception("Battery cache: "+label);
        checks++;
        Console.WriteLine("OK battery cache "+label);
    }

    sealed class Scanner
    {
        readonly ConcurrentQueue<TaskCompletionSource<BatterySnapshot>> queued = new();
        readonly SemaphoreSlim signal = new(0);
        int calls, active, peak;
        internal int Calls => Volatile.Read(ref calls);
        internal int Peak => Volatile.Read(ref peak);

        internal async Task<BatterySnapshot> Collect()
        {
            Interlocked.Increment(ref calls);
            int running=Interlocked.Increment(ref active);
            int previous;
            do { previous=Volatile.Read(ref peak);if(running<=previous)break; }
            while(Interlocked.CompareExchange(ref peak,running,previous)!=previous);

            var request = new TaskCompletionSource<BatterySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            queued.Enqueue(request);signal.Release();
            try { return await request.Task.ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref active); }
        }

        internal async Task<TaskCompletionSource<BatterySnapshot>> Next()
        {
            if(!await signal.WaitAsync(TimeSpan.FromSeconds(5))||!queued.TryDequeue(out var request))
                throw new TimeoutException("Synthetic battery scan did not start");
            return request;
        }
    }

    static BatterySnapshot Snapshot(int level) => new(
        new Dictionary<string,(string,int?)>
        {
            ["pc"]=("PC",80),
            ["mouse"]=("Fixture mouse",level),
            ["speaker"]=("Fixture speaker",null)
        },
        new[]{"pc"});

    static Task<PeripheralCharge.Summary> Summary(BatterySnapshotCache cache) =>
        PeripheralCharge.ReadSnapshot(cache,()=>[(1,"controller fixture")],()=>new(){["mouse"]=2});

    static async Task Failed(Task task)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch(IOException ex) when(ex.Message=="fixture battery failure") { return; }
        throw new Exception("Expected battery scan failure");
    }

    internal static async Task Run()
    {
        checks=0;
        var scanner=new Scanner();
        long tick=1000;
        var cache=new BatterySnapshotCache(scanner.Collect,()=>Interlocked.Read(ref tick),55_000);

        // These are the very same raw page and production summary paths used
        // by Battery cards, LiveData and GameStrip. Only the source and cheap
        // controller/type metadata are synthetic; no hardware/settings used.
        var charging=new HashSet<string>();
        var page=Batteries.Collect(charging,cache);
        var live=Summary(cache);
        var game=Summary(cache);
        var first=await scanner.Next();
        Check(scanner.Calls==1&&!page.IsCompleted&&!live.IsCompleted&&!game.IsCompleted,
            "three simultaneous consumer reads share one held scan");
        Interlocked.Exchange(ref tick,1200);
        var raw=new Dictionary<string,(string Name,int? Level)>
        {
            ["pc"]=("PC",80),["mouse"]=("Fixture mouse",17),["speaker"]=("Fixture speaker",null)
        };
        var chargingRaw=new HashSet<string>{"pc"};
        var initial=new BatterySnapshot(raw,chargingRaw);
        raw["mouse"]=("Changed after capture",0);
        chargingRaw.Clear();
        first.SetResult(initial);
        await Task.WhenAll(new Task[]{page,live,game}).WaitAsync(TimeSpan.FromSeconds(5));
        var cards=await page;
        var collapsed=await live;
        var playing=await game;
        Check(cards.Keys.SequenceEqual(new[]{"pc","mouse","speaker"})&&cards["mouse"].Level==17&&
            cards["speaker"].Level==null&&charging.SetEquals(new[]{"pc"}),
            "page preserves native order, unknown device and actual charging state");
        Check(collapsed.Label=="17%"&&playing.Label==collapsed.Label&&
            collapsed.Devices.SequenceEqual(playing.Devices)&&collapsed.Devices.Length==2&&
            collapsed.Devices[0].Id=="mouse"&&collapsed.Devices[0].Kind==2&&
            collapsed.Details.Contains("Fixture speaker · —")&&playing.Details.Contains("controller fixture"),
            "both summaries preserve known/unknown labels and independent controller metadata");

        cards["mouse"]=("UI-only change",0);
        charging.Clear();
        Interlocked.Exchange(ref tick,56199);
        var fresh=await Batteries.Collect(charging,cache).WaitAsync(TimeSpan.FromSeconds(5));
        Check(scanner.Calls==1&&fresh["mouse"].Level==17&&charging.SetEquals(new[]{"pc"}),
            "fresh cache measured from completion; caller mutations do not corrupt snapshot");

        Interlocked.Exchange(ref tick,56200);
        var expired=Summary(cache);
        var second=await scanner.Next();
        Check(scanner.Calls==2&&!expired.IsCompleted,"exact freshness limit starts a new physical read");
        cache.Invalidate();
        var afterChange=Batteries.Collect(source:cache);
        Check(scanner.Calls==2&&!afterChange.IsCompleted,"topology invalidation never overlaps an in-flight scan");
        second.SetResult(Snapshot(10));
        var third=await scanner.Next();
        Check(scanner.Calls==3&&!expired.IsCompleted&&!afterChange.IsCompleted,
            "all waiting consumers move to one fresh scan after stale completion");
        third.SetResult(Snapshot(42));
        await Task.WhenAll(new Task[]{expired,afterChange}).WaitAsync(TimeSpan.FromSeconds(5));
        Check((await expired).Label=="42%"&&(await afterChange)["mouse"].Level==42&&scanner.Peak==1,
            "stale topology result not published; fresh page/summary and max one physical scan");
        var reused=await Summary(cache).WaitAsync(TimeSpan.FromSeconds(5));
        Check(reused.Label=="42%"&&scanner.Calls==3,"fresh invalidation result reused immediately");

        cache.Invalidate();
        var failPage=Batteries.Collect(source:cache);
        var failSummary=Summary(cache);
        var failed=await scanner.Next();
        failed.SetException(new IOException("fixture battery failure"));
        await Failed(failPage);await Failed(failSummary);
        Check(scanner.Calls==4&&scanner.Peak==1,"shared failure is reported; no fabricated empty or zero values");
        var retry=Batteries.Collect(source:cache);
        var recovered=await scanner.Next();
        recovered.SetResult(Snapshot(51));
        Check((await retry.WaitAsync(TimeSpan.FromSeconds(5)))["mouse"].Level==51&&scanner.Calls==5,
            "failure does not poison future explicit refresh");

        bool Demand(bool visible,bool gaming,StripWidgets strip,int threshold,bool sectionFirst,HomeWidgets pins) =>
            BatterySnapshotCache.BackgroundDemand(visible,gaming,strip,threshold,sectionFirst,pins);
        Check(!Demand(false,false,StripWidgets.Devices,20,true,HomeWidgets.None),"fully hidden capsule has no battery demand");
        Check(!Demand(true,false,StripWidgets.Devices,0,true,HomeWidgets.None),"zero threshold disables low-battery-only background read");
        Check(!Demand(true,false,StripWidgets.Clock,20,true,HomeWidgets.None),"hidden battery indicator has no background read");
        Check(Demand(true,false,StripWidgets.Devices,20,true,HomeWidgets.None),"selected low-battery indicator retains background updates");
        Check(!Demand(true,true,StripWidgets.Devices,20,true,HomeWidgets.None),"game strip owns its explicit request instead of a duplicate ordinary poll");
        Check(Demand(true,false,StripWidgets.Clock,0,false,HomeWidgets.Devices),"legacy pinned device summary keeps updates even with zero alert threshold");
        Check(!Demand(true,false,StripWidgets.Clock,0,true,HomeWidgets.Devices),"legacy pins do not trigger unused section-first collection");
        var explicitPage=await Batteries.Collect(source:cache).WaitAsync(TimeSpan.FromSeconds(5));
        Check(explicitPage["mouse"].Level==51&&scanner.Calls==5&&scanner.Peak==1,
            "explicit device page still usable when collapsed battery polling is disabled");

        Console.WriteLine($"PASS battery-cache {checks}/{checks}");
    }
}
