using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WinNotch.Integration;

// PDH dedicated usage and DXGI dedicated video capacity have different scopes.
// Pair by the same adapter LUID; do not use WMI's 32-bit AdapterRAM, shared RAM,
// or DXGI's per-process residency budget as a physical VRAM denominator.
internal static class VideoMemory
{
    internal record struct Usage(ulong? Used, ulong? Total);
    internal record struct Measurement(Usage Aggregate,Usage VerifiedSingle);
    internal record struct Counter(string Name, ulong? Bytes);
    internal record struct Adapter(uint High, uint Low, ulong Capacity, bool Software = false);

    static readonly Regex Instance = new(
        @"^luid_0x([0-9a-f]{1,8})_0x([0-9a-f]{1,8})_phys_(\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static Usage Combine(IEnumerable<Counter> counters, IEnumerable<Adapter> adapters)
    {
        var unique = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var known = adapters.Where(a => !a.Software).GroupBy(a => (a.High, a.Low))
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Capacity);
        var excluded = adapters.Where(a => a.Software).Select(a => (a.High, a.Low)).ToHashSet();
        var seen = new HashSet<(uint, uint)>();
        ulong used = 0, total = 0;
        bool complete = true;
        foreach (var counter in counters)
        {
            if (string.Equals(counter.Name, "_Total", StringComparison.OrdinalIgnoreCase)) continue;
            var match = Instance.Match(counter.Name);
            (uint, uint)? luid = match.Success
                ? (uint.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                   uint.Parse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)) : null;
            if (luid is { } id && excluded.Contains(id)) continue;
            if (counter.Bytes is not ulong value) { complete = false; continue; }
            if (unique.TryGetValue(counter.Name, out var previously))
            {
                if (previously != value) complete = false;
                continue;
            }
            unique.Add(counter.Name, value);
            if (ulong.MaxValue - used < value) return default;
            used += value;
            // Do not guess linked-node capacity or combine unmatched devices.
            if (luid is not { } key || !seen.Add(key) ||
                !known.TryGetValue(key, out ulong capacity) || capacity < value ||
                ulong.MaxValue - total < capacity)
                complete = false;
            else total += capacity;
        }
        // Missing nonzero-capacity adapters mean PDH may be measuring only a
        // subset (e.g. a sleeping adapter). A total of the subset would mislead.
        if (known.Any(a => a.Value > 0 && !seen.Contains(a.Key))) complete = false;
        return unique.Count == 0 ? default : new(used, complete && total > 0 ? total : null);
    }

    // The full System page may show trustworthy multi-adapter aggregate. The
    // game strip must never imply that an aggregate is one game's adapter.
    // Require one nonsoftware descriptor, unique LUID, a complete aggregate
    // and exactly one matching physical-node-0 observation. No guessing at
    // linked nodes, absent adapter counters, duplicates or shared GPU memory.
    internal static Measurement Measure(IEnumerable<Counter> counters,IEnumerable<Adapter> adapters)
    {
        var rows=counters.ToArray();var devices=adapters.ToArray();
        var aggregate=Combine(rows,devices);
        var hardware=devices.Where(a=>!a.Software).ToArray();
        if(hardware.Length!=1||aggregate.Used is not ulong used||aggregate.Total is not ulong total||total==0||used>total)
            return new(aggregate,default);
        var only=hardware[0];
        if(only.Capacity!=total||devices.Count(a=>a.High==only.High&&a.Low==only.Low)!=1)return new(aggregate,default);
        var software=devices.Where(a=>a.Software).Select(a=>(a.High,a.Low)).ToHashSet();
        int observed=0;
        foreach(var row in rows)
        {
            if(string.Equals(row.Name,"_Total",StringComparison.OrdinalIgnoreCase))continue;
            var match=Instance.Match(row.Name);
            if(!match.Success)return new(aggregate,default);
            var id=(uint.Parse(match.Groups[1].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture),
                    uint.Parse(match.Groups[2].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture));
            if(software.Contains(id))continue;
            if(id!=(only.High,only.Low)||match.Groups[3].Value!="0"||row.Bytes!=used||++observed!=1)return new(aggregate,default);
        }
        return new(aggregate,observed==1?aggregate:default);
    }

    // DXGI 1.1 is included in Windows. Native interface calls avoid vendor SDKs.
    // IDXGIFactory1::EnumAdapters1 and IDXGIAdapter1::GetDesc1 occupy vtable
    // slots 12 and 10 (including IUnknown and inherited methods).
    internal static Adapter[] DescribeAdapters()
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref iid, out nint factory) < 0 || factory == 0) return [];
        try
        {
            var enumerate = Method<EnumAdapters1>(factory, 12);
            var adapters = new List<Adapter>();
            for (uint index = 0; index < 64; index++)
            {
                int status = enumerate(factory, index, out nint adapter);
                if (status == unchecked((int)0x887A0002)) return adapters.ToArray(); // DXGI_ERROR_NOT_FOUND
                if (status < 0 || adapter == 0) return [];
                try
                {
                    if (Method<GetDesc1>(adapter, 10)(adapter, out var desc) < 0) return [];
                    adapters.Add(new(unchecked((uint)desc.LuidHigh), desc.LuidLow,
                        (ulong)desc.DedicatedVideo, (desc.Flags & 2) != 0));
                }
                finally { Marshal.Release(adapter); }
            }
            return []; // Unexpected enumeration: suppress uncertain capacity.
        }
        finally { Marshal.Release(factory); }
    }

    static T Method<T>(nint instance, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size));

    [DllImport("dxgi.dll", ExactSpelling = true)]
    static extern int CreateDXGIFactory1(ref Guid iid, out nint factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumAdapters1(nint self, uint index, out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDesc1(nint self, out AdapterDesc1 desc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideo, DedicatedSystem, SharedSystem;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }
}

