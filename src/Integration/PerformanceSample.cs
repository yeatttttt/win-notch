using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using WinNotch.Settings;

namespace WinNotch.Integration;

internal sealed class PerformanceSample : IDisposable
{
    internal readonly record struct Values(double? Cpu, double? Gpu, double? Ram, uint? Mhz);
    readonly object sync = new();
    ulong lastIdle, lastTotal;
    long lastCpuAt,lastGpuAt;
    nint query, counter;
    bool disposed, gpuInitialized;

    internal Values Read(GameMetrics metrics)
    {
        lock (sync)
        {
            if (disposed) return default;
            return new(metrics.HasFlag(GameMetrics.Cpu) ? Cpu() : null,
                metrics.HasFlag(GameMetrics.Gpu) ? Gpu() : null,
                metrics.HasFlag(GameMetrics.Ram) ? Ram() : null,
                metrics.HasFlag(GameMetrics.Clock) ? Clock() : null);
        }
    }

    // Rate counters after an extended no-demand interval are not current
    // utilization. Prime once and show unknown until a fresh short interval.
    internal static bool FreshInterval(ref long previous,long now)
    {
        bool fresh=previous!=0&&now>previous&&Stopwatch.GetElapsedTime(previous,now).TotalSeconds<=3;
        previous=now;return fresh;
    }

    double? Cpu()
    {
        if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user)){lastCpuAt=0;return null;}
        ulong total = kernel + user;
        bool fresh=FreshInterval(ref lastCpuAt,Stopwatch.GetTimestamp());
        double? value = fresh && lastTotal != 0 && total > lastTotal && idle>=lastIdle
            ? Math.Clamp(100 * (1 - (double)(idle - lastIdle) / (total - lastTotal)), 0, 100) : null;
        lastIdle = idle;
        lastTotal = total;
        return value;
    }

    static double? Ram()
    {
        var info = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref info) ? info.Load : null;
    }

    static uint? Clock()
    {
        var all = new ProcessorPowerInfo[Math.Max(1, Environment.ProcessorCount)];
        if (CallNtPowerInformation(11, 0, 0, all, (uint)(all.Length * Marshal.SizeOf<ProcessorPowerInfo>())) != 0) return null;
        uint current = all.Max(item => item.CurrentMhz);
        return current > 0 ? current : null;
    }

    double? Gpu()
    {
        if (!gpuInitialized)
        {
            gpuInitialized = true;
            if (PdhOpenQueryW(null, 0, out query) == 0)
                PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out counter);
        }
        if(counter==0||PdhCollectQueryData(query)!=0){lastGpuAt=0;return null;}
        if(!FreshInterval(ref lastGpuAt,Stopwatch.GetTimestamp()))return null;
        uint bytes = 0, count = 0;
        const uint formatDouble = 0x200;
        if (PdhGetFormattedCounterArrayW(counter, formatDouble, ref bytes, ref count, 0) != 0x800007D2 ||
            bytes == 0 || bytes > 4_000_000) return null;
        nint buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, formatDouble, ref bytes, ref count, buffer) != 0) return null;
            var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            int stride = Marshal.SizeOf<CounterItem>();
            for (int index = 0; index < count; index++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + index * stride);
                if (item.Status > 1 || !double.IsFinite(item.Value)) continue;
                string name = Marshal.PtrToStringUni(item.Name) ?? "";
                int adapter = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
                if (adapter < 0) continue;
                string engine = name[adapter..];
                engines[engine] = engines.GetValueOrDefault(engine) + item.Value;
            }
            return engines.Count > 0 ? Math.Clamp(engines.Values.Max(), 0, 100) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            if (query != 0) PdhCloseQuery(query);
            query = counter = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus { public uint Size, Load; public ulong Total, Available, Page, PageAvailable, Virtual, VirtualAvailable, Extended; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessorPowerInfo { public uint Number, MaxMhz, CurrentMhz, LimitMhz, MaxIdle, CurrentIdle; }
    [StructLayout(LayoutKind.Sequential)] struct CounterItem { public nint Name; public uint Status; public double Value; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, nint input, uint inputSize, [Out] ProcessorPowerInfo[] output, uint outputSize);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern uint PdhOpenQueryW(string? source, nint data, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint data, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", ExactSpelling = true)] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, ref uint items, nint buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
}
