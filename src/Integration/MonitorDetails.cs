using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace WinNotch.Integration;

// Process details are refreshed only while visible; slower disk/VRAM gauges are cached.
// The existing shared sampler continues owning the 60-point CPU/GPU/RAM history.
internal sealed class MonitorDetails
{
    internal record App(string Name, double? Cpu, long Memory, int Instances = 1);
    internal record Snapshot(ulong? UsedRam, ulong? TotalRam, double? Download, double? Upload,
        long? DiskUsed, long? DiskTotal, double?[] Cores, App[] Apps, ulong? Vram = null, DateTimeOffset? ProcessesAt = null, ulong? VramTotal = null);
    readonly Dictionary<int,(DateTime Started, TimeSpan Cpu)> processes = new();
    readonly Dictionary<string,(long Read,long Sent)> networks = new(StringComparer.Ordinal);
    CoreTimes[] previous = [];
    long last, lastProcesses, lastCapacity, lastVram;
    DateTimeOffset? appsTime;
    long? cachedDiskUsed,cachedDiskTotal;
    VideoMemory.Measurement cachedVideo;
    App[] cachedApps=[];

    internal Snapshot Read(bool includeHeavy = true)
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = last == 0 ? 0 : Stopwatch.GetElapsedTime(last,now).TotalSeconds;
        last = now;
        var memory = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
        bool gotMemory = GlobalMemoryStatusEx(ref memory);
        double? read = null, sent = null;
        try
        {
            var next = new Dictionary<string,(long Read,long Sent)>(StringComparer.Ordinal);
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try {
                    var n = nic.GetIPStatistics();
                    next[nic.Id] = (n.BytesReceived,n.BytesSent);
                    if(elapsed>0 && networks.TryGetValue(nic.Id,out var prior) && n.BytesReceived>=prior.Read && n.BytesSent>=prior.Sent)
                    { read=(read??0)+(n.BytesReceived-prior.Read)/elapsed; sent=(sent??0)+(n.BytesSent-prior.Sent)/elapsed; }
                } catch(NetworkInformationException) { }
            }
            networks.Clear(); foreach(var item in next) networks[item.Key]=item.Value;
        } catch(NetworkInformationException) { }
        var coreValues=Cores();
        if(!includeHeavy)
        {
            processes.Clear();lastProcesses=0;
            return new(gotMemory?memory.Total-memory.Available:null,gotMemory?memory.Total:null,read,sent,cachedDiskUsed,cachedDiskTotal,coreValues,cachedApps,cachedVideo.Aggregate.Used,appsTime,cachedVideo.Aggregate.Total);
        }
        double processElapsed=lastProcesses==0?0:Stopwatch.GetElapsedTime(lastProcesses,now).TotalSeconds;
        lastProcesses=now;
        // Capacity and dedicated memory are gauges, not process CPU deltas. Avoid
        // reopening PDH and interrogating disk on each fast visible process sample.
        if(lastCapacity==0 || Stopwatch.GetElapsedTime(lastCapacity,now).TotalSeconds>=10)
        {
            lastCapacity=now;
            long? total=null, used=null;
            try {
                var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                if(drive.IsReady) { total=drive.TotalSize; used=total-drive.TotalFreeSpace; }
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
            cachedDiskUsed=used; cachedDiskTotal=total;
        }
        _=ReadVideoMemory();
        var apps = new List<App>();
        var clocks = new Dictionary<int,(DateTime Started,TimeSpan Cpu)>();
        foreach(var p in Process.GetProcesses())
        using(p)
        {
            try {
                string name=p.ProcessName;
                var rss=p.WorkingSet64;
                double? cpu=null;
                try {
                    var started=p.StartTime; var time=p.TotalProcessorTime;
                    clocks[p.Id]=(started,time);
                    if(processElapsed>0 && processes.TryGetValue(p.Id,out var prior) && prior.Started==started && time>=prior.Cpu)
                        cpu=Math.Clamp((time-prior.Cpu).TotalSeconds*100/(processElapsed*Environment.ProcessorCount),0,100);
                } catch(System.ComponentModel.Win32Exception) {} catch(InvalidOperationException) {}
                if(p.Id!=0) apps.Add(new(name,cpu,rss));
            } catch(System.ComponentModel.Win32Exception) {} catch(InvalidOperationException) {}
        }
        processes.Clear(); foreach(var p in clocks) processes[p.Key]=p.Value;
        var grouped=apps.GroupBy(a=>a.Name,StringComparer.OrdinalIgnoreCase).Select(g=>new App(g.Key,g.Any(a=>a.Cpu.HasValue)?Math.Clamp(g.Sum(a=>a.Cpu??0),0,100):null,g.Sum(a=>a.Memory),g.Count())).ToArray();
        cachedApps=grouped;appsTime=DateTimeOffset.Now;
        return new(gotMemory?memory.Total-memory.Available:null,gotMemory?memory.Total:null,read,sent,cachedDiskUsed,cachedDiskTotal,coreValues,grouped,cachedVideo.Aggregate.Used,appsTime,cachedVideo.Aggregate.Total);
    }

    // NT class 8 returns one cumulative time record per logical processor.
    // Kernel time includes idle; subtract idle from total interval.
    double?[] Cores()
    {
        var current = new CoreTimes[Math.Max(1,Environment.ProcessorCount)];
        if(NtQuerySystemInformation(8,current, (uint)(current.Length*Marshal.SizeOf<CoreTimes>()),out uint actual)!=0 ||
            actual==0 || actual/(uint)Marshal.SizeOf<CoreTimes>() != current.Length) return [];
        var result=new double?[current.Length];
        if(previous.Length==current.Length)
            for(int i=0;i<current.Length;i++) {
                long idle=current[i].Idle-previous[i].Idle;
                long total=current[i].Kernel-previous[i].Kernel+current[i].User-previous[i].User;
                if(idle>=0 && total>0) result[i]=Math.Clamp(100d*(total-idle)/total,0,100);
            }
        previous=current;
        return result;
    }

    // Dedicated usage is a gauge (not a delta). Sum reported physical adapter
    // instances, never confuse it with total VRAM capacity or GPU temperature.
    // Called by the same serialized detail worker for either System or game
    // VRAM-only demand. No extra process/network/disk query for the overlay.
    internal VideoMemory.Measurement ReadVideoMemory()
    {
        long now=Stopwatch.GetTimestamp();
        if(lastVram!=0&&Stopwatch.GetElapsedTime(lastVram,now).TotalSeconds<10)return cachedVideo;
        lastVram=now;cachedVideo=default;
        return cachedVideo=DedicatedMemory();
    }

    static VideoMemory.Measurement DedicatedMemory()
    {
        if(PdhOpenQueryW(null,0,out nint query)!=0)return default;
        try {
            if(PdhAddEnglishCounterW(query,@"\GPU Adapter Memory(*)\Dedicated Usage",0,out nint counter)!=0 ||
                PdhCollectQueryData(query)!=0)return default;
            uint bytes=0,count=0;
            if(PdhGetFormattedCounterArrayW(counter,0x200,ref bytes,ref count,0)!=0x800007D2 || bytes==0 || bytes>1_000_000)return default;
            nint buffer=Marshal.AllocHGlobal((int)bytes);
            try {
                if(PdhGetFormattedCounterArrayW(counter,0x200,ref bytes,ref count,buffer)!=0)return default;
                var counters=new List<VideoMemory.Counter>(); int stride=Marshal.SizeOf<CounterItem>();
                for(int i=0;i<count && (long)(i+1)*stride<=bytes;i++){
                    var row=Marshal.PtrToStructure<CounterItem>(buffer+i*stride);
                    ulong? value=row.Status<=1 && double.IsFinite(row.Value) && row.Value>=0 && row.Value<ulong.MaxValue ? (ulong)row.Value : null;
                    string name=Marshal.PtrToStringUni(row.Name)??"";
                    counters.Add(new(name,value));
                }
                VideoMemory.Adapter[] adapters;
                try { adapters=VideoMemory.DescribeAdapters(); }
                catch (DllNotFoundException) { adapters=[]; }
                catch (EntryPointNotFoundException) { adapters=[]; }
                catch (COMException) { adapters=[]; }
                return VideoMemory.Measure(counters,adapters);
            } finally {Marshal.FreeHGlobal(buffer);}
        } finally {PdhCloseQuery(query);}
    }
    [StructLayout(LayoutKind.Sequential)] struct CounterItem {public nint Name;public uint Status;public double Value;}
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhOpenQueryW(string? source,nint data,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhAddEnglishCounterW(nint query,string path,nint data,out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll",ExactSpelling=true)] static extern uint PdhGetFormattedCounterArrayW(nint counter,uint format,ref uint bytes,ref uint count,nint buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);

    [StructLayout(LayoutKind.Sequential)] struct CoreTimes { public long Idle,Kernel,User,Dpc,Interrupt; public uint InterruptCount; }
    [StructLayout(LayoutKind.Sequential)] struct Memory { public uint Size,Load;public ulong Total,Available,Page,PageAvailable,Virtual,VirtualAvailable,Extended; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory data);
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int type,[Out] CoreTimes[] data,uint bytes,out uint returned);
}
