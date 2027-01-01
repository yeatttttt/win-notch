using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

// Dormant serializer for an explicitly frozen, volatile recorder snapshot.
// This creates in-memory UTF-8 bytes ONLY. No export destination, file I/O,
// background upload, screenshot, process/device identity, absolute time, or
// automatic export. A future owner must show the exact scope and ask the user
// to choose/save it explicitly; cancellation or invalid data returns no bytes.
internal static class FlightRecorderExport
{
    internal const int MaximumExportBytes=256*1024;
    internal const string Schema="winnotch.flight-recorder";
    internal const int Version=1;
    internal static byte[] SerializeFrozen(FlightRecorderTimeline.Snapshot snapshot,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(snapshot==null||snapshot.State!=FlightRecorderTimeline.Mode.Frozen||snapshot.AsOfMs<0||
           snapshot.Points.Count>FlightRecorderTimeline.MaximumPoints||snapshot.Events.Count>FlightRecorderTimeline.MaximumEvents)
            throw Invalid();
        // Independent defensive read; no mutation of the caller's snapshot.
        var points=snapshot.Points.ToArray();var events=snapshot.Events.ToArray();
        if(points.Length>FlightRecorderTimeline.MaximumPoints||events.Length>FlightRecorderTimeline.MaximumEvents)throw Invalid();
        long start=Math.Max(0,snapshot.AsOfMs-FlightRecorderTimeline.WindowMilliseconds);
        long duration=snapshot.AsOfMs-start;
        long previousBucket=-1;
        foreach(var p in points)
        {
            cancel.ThrowIfCancellationRequested();
            if(p.ElapsedMs<start||p.ElapsedMs>snapshot.AsOfMs||!Percent(p.CpuPermille)||!Percent(p.GpuPermille)||!Percent(p.RamPermille))throw Invalid();
            long bucket=p.ElapsedMs/FlightRecorderTimeline.SampleBucketMilliseconds;
            if(bucket<=previousBucket||(previousBucket>=0&&bucket>previousBucket+1&&!p.GapBefore))throw Invalid();
            previousBucket=bucket;
        }
        long previousEvent=-1;
        foreach(var e in events)
        {
            cancel.ThrowIfCancellationRequested();
            if(e.ElapsedMs<start||e.ElapsedMs>snapshot.AsOfMs||e.ElapsedMs<previousEvent||EventName(e.Kind)==null)throw Invalid();
            previousEvent=e.ElapsedMs;
        }
        using var buffer=new MemoryStream();
        using(var json=new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();json.WriteString("schema",Schema);json.WriteNumber("version",Version);
            // Shift to the exported window's origin. Never expose the time of
            // process launch/arming or absolute wall-clock information.
            json.WriteNumber("windowDurationMs",duration);
            json.WriteStartArray("samples");
            foreach(var p in points)
            {
                cancel.ThrowIfCancellationRequested();
                json.WriteStartObject();json.WriteNumber("tMs",p.ElapsedMs-start);
                Metric(json,"cpuPermille",p.CpuPermille);Metric(json,"gpuPermille",p.GpuPermille);Metric(json,"ramPermille",p.RamPermille);
                json.WriteBoolean("gapBefore",p.GapBefore);json.WriteEndObject();Bound(json);
            }
            json.WriteEndArray();json.WriteStartArray("events");
            foreach(var e in events)
            {
                cancel.ThrowIfCancellationRequested();
                json.WriteStartObject();json.WriteNumber("tMs",e.ElapsedMs-start);json.WriteString("kind",EventName(e.Kind));json.WriteEndObject();Bound(json);
            }
            json.WriteEndArray();json.WriteEndObject();Bound(json);json.Flush();
        }
        cancel.ThrowIfCancellationRequested();
        if(buffer.Length>MaximumExportBytes)throw Invalid();
        var bytes=buffer.ToArray();cancel.ThrowIfCancellationRequested();return bytes;
    }
    static void Bound(Utf8JsonWriter writer){if(writer.BytesCommitted+writer.BytesPending>MaximumExportBytes)throw Invalid();}
    static bool Percent(ushort? value)=>value is null or <=1000;
    static void Metric(Utf8JsonWriter writer,string name,ushort? value)
    {if(value.HasValue)writer.WriteNumber(name,value.Value);else writer.WriteNull(name);}
    static string? EventName(FlightRecorderTimeline.EventKind kind)=>kind switch
    {
        FlightRecorderTimeline.EventKind.Incident=>"incident",
        FlightRecorderTimeline.EventKind.DisplayChanged=>"displayChanged",
        FlightRecorderTimeline.EventKind.ScreenRecordingStarted=>"screenRecordingStarted",
        FlightRecorderTimeline.EventKind.ScreenRecordingStopped=>"screenRecordingStopped",
        _=>null
    };
    static InvalidDataException Invalid()=>new("Invalid frozen flight recorder snapshot");
}
