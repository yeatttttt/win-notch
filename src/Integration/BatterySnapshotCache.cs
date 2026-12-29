using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using WinNotch.Settings;

namespace WinNotch.Integration;

// Raw connected-device metadata shared by the collapsed indicator, expanded
// device cards and game strip. Consumers may copy it but cannot mutate it.
internal sealed class BatterySnapshot
{
    internal IReadOnlyDictionary<string,(string Name,int? Level)> Devices { get; }
    internal IReadOnlyCollection<string> Charging { get; }

    internal BatterySnapshot(IEnumerable<KeyValuePair<string,(string Name,int? Level)>> devices, IEnumerable<string> charging)
    {
        Devices = new ReadOnlyDictionary<string,(string Name,int? Level)>(
            new Dictionary<string,(string Name,int? Level)>(devices,StringComparer.Ordinal));
        Charging = Array.AsReadOnly(charging.ToArray());
    }
}

// Single-flight physical battery scan. A completed success is reused briefly;
// a failed attempt never poisons later requests or claims stale data as fresh.
// If topology is invalidated during a scan, all readers wait for one subsequent
// scan, not overlapping GATT/device enumeration. No I/O while holding the lock.
internal sealed class BatterySnapshotCache
{
    readonly Func<Task<BatterySnapshot>> collect;
    readonly Func<long> time;
    readonly long freshness;
    readonly object gate = new();
    BatterySnapshot? cached;
    long savedAt, generation;
    Task<Result>? inFlight;
    readonly record struct Result(BatterySnapshot Snapshot, long Generation);

    internal BatterySnapshotCache(Func<Task<BatterySnapshot>> collect, Func<long>? time = null, long freshness = 55_000)
    {
        this.collect = collect;
        this.time = time ?? (() => Environment.TickCount64);
        this.freshness = Math.Max(0,freshness);
    }

    internal static bool BackgroundDemand(bool visible, bool gaming, StripWidgets strip, int threshold,
        bool sectionFirst, HomeWidgets pins)
        => visible && !gaming && ((strip.HasFlag(StripWidgets.Devices) && threshold > 0) ||
            (!sectionFirst && pins.HasFlag(HomeWidgets.Devices)));

    internal void Invalidate()
    {
        lock(gate)
        {
            generation++;
            cached = null;
        }
    }

    internal async Task<BatterySnapshot> ReadAsync()
    {
        while(true)
        {
            TaskCompletionSource<Result>? start = null;
            Task<Result> pending;
            long requested = 0;
            lock(gate)
            {
                long age = time() - savedAt;
                if(cached != null && age >= 0 && age < freshness) return cached;
                if(inFlight == null)
                {
                    start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    inFlight = start.Task;
                    requested = generation;
                }
                pending = inFlight;
            }
            // The producer may await native I/O. Launch off the UI thread;
            // subsequent calls share the reserved Task even before it starts.
            if(start != null) _ = Task.Run(() => Complete(start,requested));
            var result = await pending.ConfigureAwait(false);
            lock(gate)
            {
                if(result.Generation == generation) return result.Snapshot;
            }
        }
    }

    async Task Complete(TaskCompletionSource<Result> completion, long request)
    {
        try
        {
            var snapshot = await collect().ConfigureAwait(false);
            lock(gate)
            {
                if(request == generation)
                {
                    cached = snapshot;
                    savedAt = time();
                }
                inFlight = null;
            }
            completion.TrySetResult(new(snapshot,request));
        }
        catch(Exception ex)
        {
            lock(gate) inFlight = null;
            completion.TrySetException(ex);
        }
    }
}
