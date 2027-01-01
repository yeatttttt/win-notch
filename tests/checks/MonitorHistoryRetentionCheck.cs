using System.Runtime.CompilerServices;
using WinNotch.Integration;

internal static class MonitorHistoryRetentionCheck
{
    const int Groups=200, Cores=32, Samples=20, Capacity=16;
    sealed record Payload(WeakReference<MonitorDetails.Snapshot> Snapshot,
        WeakReference<MonitorDetails.App[]> Apps,WeakReference<double?[]> CoreValues,
        long SnapshotBytes,long AppBytes,long CoreBytes);

    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("monitor history: "+label);
        Console.WriteLine("OK monitor history "+label);
    }

    static double? Download(int i)=>i%5==0?null:i%5==1?0:i*125.5;
    static double? Upload(int i)=>i%4==0?null:i%4==1?0:i*24.5;

    // Model independent heavy snapshots, but share the fixture names across
    // samples. Only retained array/record payload is counted, not name strings,
    // collector work, UI objects, weak references or graph allocations.
    // No OS/WinRT/PDH system sampling is invoked.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Payload Record(LiveData source,string[] names,int i)
    {
        long start=GC.GetAllocatedBytesForCurrentThread();
        var apps=new MonitorDetails.App[Groups];
        for(int j=0;j<apps.Length;j++)apps[j]=new(names[j],j%4==0?null:j%50,1024L*j,j%3+1);
        long appBytes=GC.GetAllocatedBytesForCurrentThread()-start;
        start=GC.GetAllocatedBytesForCurrentThread();
        var cores=new double?[Cores];
        for(int j=0;j<cores.Length;j++)cores[j]=j%4==0?null:j;
        long coreBytes=GC.GetAllocatedBytesForCurrentThread()-start;
        start=GC.GetAllocatedBytesForCurrentThread();
        var snapshot=new MonitorDetails.Snapshot(8UL<<30,16UL<<30,Download(i),Upload(i),100L<<30,200L<<30,
            cores,apps,2UL<<30,DateTimeOffset.UnixEpoch.AddSeconds(i),4UL<<30);
        long snapshotBytes=GC.GetAllocatedBytesForCurrentThread()-start;
        source.RecordMonitor(snapshot);
        return new(new(snapshot),new(apps),new(cores),snapshotBytes,appBytes,coreBytes);
    }

    static bool Alive<T>(WeakReference<T> reference) where T:class=>reference.TryGetTarget(out _);

    internal static void Run()
    {
        using var source=new LiveData();
        var names=Enumerable.Range(0,Groups).Select(i=>"Synthetic group "+i).ToArray();
        int notifications=0,metricsChanged=0;
        source.MonitorChanged+=()=>notifications++;
        source.MetricsChanged+=()=>metricsChanged++;

        var payloads=new Payload[Samples];
        for(int i=0;i<Samples;i++)payloads[i]=Record(source,names,i);
        Check(source.MonitorHistory.Count==Capacity&&
            source.MonitorHistory.Select(p=>(p.Download,p.Upload)).SequenceEqual(
                Enumerable.Range(Samples-Capacity,Capacity).Select(i=>(Download(i),Upload(i)))),
            "last 16 network values remain chronological, including null and true zero");
        Check(notifications==Samples&&source.MonitorUpdatedAt.HasValue,
            "all monitor publications and freshness preserved");

        // Force collection only in this synthetic, inactive test process.
        // No worktree/live WinNotch process is being profiled.
        GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,true,true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,true,true);
        int snapshots=payloads.Count(p=>Alive(p.Snapshot)),apps=payloads.Count(p=>Alive(p.Apps)),
            cores=payloads.Count(p=>Alive(p.CoreValues));
        long retained=payloads.Sum(p=>(Alive(p.Snapshot)?p.SnapshotBytes:0)+
            (Alive(p.Apps)?p.AppBytes:0)+(Alive(p.CoreValues)?p.CoreBytes:0));
        Console.WriteLine($"INFO monitor-history synthetic {Groups} process groups/{Cores} cores per sample, {Samples} samples: " +
            $"live snapshots={snapshots}, app arrays={apps}, core arrays={cores}, measured payload={retained} bytes. " +
            "Shared names and history queue excluded; not process RSS or real hardware data.");
        Check(snapshots==1&&apps==1&&cores==1,
            "only current full detail payload retained; old chart points do not own process or core arrays");
        Check(payloads[^1].Snapshot.TryGetTarget(out var latest)&&ReferenceEquals(source.MonitorSnapshot,latest)&&
              latest!.Cores.Length==Cores&&latest.Apps.Length==Groups&&latest.Apps[199].Instances==2&&
              latest.Vram==2UL<<30&&latest.VramTotal==4UL<<30&&latest.UsedRam==8UL<<30&&
              latest.DiskTotal==200L<<30&&latest.ProcessesAt==DateTimeOffset.UnixEpoch.AddSeconds(19),
            "latest complete detail, identity and process timestamp intact");

        for(int i=0;i<65;i++) source.RecordMetrics(new(i==63?null:i,i==64?null:0,32,(uint)i));
        Check(source.PerformanceHistory.Count==60&&source.PerformanceHistory[0].Cpu==5&&
            source.PerformanceHistory[^2].Cpu==null&&source.PerformanceHistory[^1].Cpu==64&&
            source.PerformanceHistory[^1].Gpu==null&&source.Load.Mhz==64&&
            source.MetricsUpdatedAt.HasValue&&metricsChanged==65,
            "separate 60-sample CPU/GPU/RAM history, clock, nulls and publication preserved");
        source.Dispose();
        source.RecordMonitor(latest! with {Download=777});
        source.RecordMetrics(default);
        Check(notifications==Samples&&metricsChanged==65&&source.MonitorHistory.Count==Capacity&&
            ReferenceEquals(source.MonitorSnapshot,latest),
            "disposed feed still rejects late records");
        GC.KeepAlive(source);
    }
}
