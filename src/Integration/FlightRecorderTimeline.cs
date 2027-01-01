using System;
using System.Collections.Generic;

namespace WinNotch.Integration;

// Dormant, opt-in RAM-only retrospective timeline. No collector, timer, disk,
// export, process identity, wall clock, network or UI. Future owner supplies
// only monotonic milliseconds and already-observed aggregate load metrics.
internal sealed class FlightRecorderTimeline : IDisposable
{
    internal const int MaximumPoints=600,MaximumEvents=128;
    internal const long WindowMilliseconds=600_000,SampleBucketMilliseconds=1_000;
    internal enum Mode { Disabled, Armed, Frozen }
    internal enum EventKind { Incident, DisplayChanged, ScreenRecordingStarted, ScreenRecordingStopped }
    // Reference-bound generation; an old asynchronous sampler cannot publish
    // to a new recording or after clear/freeze/session privacy revocation.
    internal sealed class Generation { }
    internal readonly record struct Sample(double? Cpu,double? Gpu,double? Ram);
    internal interface ITimed { long ElapsedMs {get;} }
    // Percentages are represented as nullable permille (0..1000). Null means
    // no trustworthy reading, not zero; GapBefore signals missed time buckets.
    internal readonly record struct Point(long ElapsedMs,ushort? CpuPermille,ushort? GpuPermille,ushort? RamPermille,bool GapBefore):ITimed;
    internal readonly record struct Marker(long ElapsedMs,EventKind Kind):ITimed;
    internal sealed class Snapshot
    {
        internal Mode State {get;}
        internal long AsOfMs {get;}
        internal IReadOnlyList<Point> Points {get;}
        internal IReadOnlyList<Marker> Events {get;}
        internal Snapshot(Mode state,long elapsed,Point[] points,Marker[] events)
        {State=state;AsOfMs=elapsed;Points=Array.AsReadOnly(points);Events=Array.AsReadOnly(events);}
    }
    sealed class Ring<T>(int capacity) where T:struct,ITimed
    {
        readonly T[] items=new T[capacity];
        int head,count;
        internal void Push(T value)
        {
            if(count==items.Length){items[head]=value;head=(head+1)%items.Length;}
            else {items[(head+count)%items.Length]=value;count++;}
        }
        internal void Prune(long lower)
        {
            while(count>0&&items[head].ElapsedMs<lower)
            {items[head]=default;head=(head+1)%items.Length;count--;}
        }
        internal T[] Copy()
        {
            var copy=new T[count];for(int i=0;i<count;i++)copy[i]=items[(head+i)%items.Length];return copy;
        }
        internal void Clear(){Array.Clear(items);head=count=0;}
    }
    static readonly Snapshot Empty=new(Mode.Disabled,0,Array.Empty<Point>(),Array.Empty<Marker>());
    readonly object gate=new();
    Mode state;
    Generation? generation;
    Ring<Point>? points;
    Ring<Marker>? events;
    long started,lastElapsed,lastBucket=-1;
    bool disposed;
    internal Mode State {get{lock(gate)return state;}}

    // Explicit user start only. Repeated start while armed does not silently
    // wipe history; a new recording after freeze starts an empty generation.
    internal Generation? Arm(long nowMs)
    {
        lock(gate)
        {
            if(disposed||state==Mode.Armed||nowMs<0)return null;
            Reset();points=new(MaximumPoints);events=new(MaximumEvents);started=nowMs;
            state=Mode.Armed;return generation=new();
        }
    }
    bool Current(Generation? exact)=>!disposed&&state==Mode.Armed&&exact!=null&&ReferenceEquals(generation,exact);
    bool Advance(long nowMs)
    {
        if(nowMs<started)return false;
        long elapsed=nowMs-started;
        if(elapsed<lastElapsed)return false;
        lastElapsed=elapsed;
        long lower=Math.Max(0,elapsed-WindowMilliseconds);points!.Prune(lower);events!.Prune(lower);
        return true;
    }
    static ushort? Permille(double? value)=>value is double p&&double.IsFinite(p)&&p>=0&&p<=100?
        (ushort)Math.Round(p*10,MidpointRounding.AwayFromZero):null;
    internal bool Record(Generation? exact,long nowMs,Sample values)
    {
        lock(gate)
        {
            if(!Current(exact)||!Advance(nowMs))return false;
            long bucket=lastElapsed/SampleBucketMilliseconds;
            if(bucket<=lastBucket)return false;
            bool gap=bucket>lastBucket+1;
            points!.Push(new(lastElapsed,Permille(values.Cpu),Permille(values.Gpu),Permille(values.Ram),gap));
            lastBucket=bucket;return true;
        }
    }
    internal bool MarkIncident(Generation? exact,long nowMs)=>Mark(exact,nowMs,EventKind.Incident);
    internal bool Mark(Generation? exact,long nowMs,EventKind kind)
    {
        lock(gate)
        {
            if(kind is not(EventKind.Incident or EventKind.DisplayChanged or EventKind.ScreenRecordingStarted or EventKind.ScreenRecordingStopped)||
               !Current(exact)||!Advance(nowMs))return false;
            events!.Push(new(lastElapsed,kind));return true;
        }
    }
    internal bool Freeze(Generation? exact,long nowMs)
    {
        lock(gate)
        {
            if(!Current(exact)||!Advance(nowMs))return false;
            generation=null;state=Mode.Frozen;return true;
        }
    }
    // Snapshot owns independent read-only copies. The future UI must replace
    // or discard prior snapshots on privacy clear/lock and never persist them.
    // nowMs is the trusted local publication time, not an earlier scheduled
    // sample timestamp: late observations cannot reorder the timeline.
    internal Snapshot Inspect(long nowMs)
    {
        lock(gate)
        {
            if(state==Mode.Disabled)return Empty;
            // Active snapshot lazily prunes age; stale time cannot roll the
            // timeline back. Frozen snapshots keep their exact stop horizon.
            if(state==Mode.Armed)Advance(nowMs);
            return new(state,lastElapsed,points!.Copy(),events!.Copy());
        }
    }
    // Future privacy boundary (lock, suspend, explicit clear, disable) invokes
    // this; no stale sample can reach the now-discarded RAM generation.
    internal void Clear(){lock(gate)Reset();}
    void Reset()
    {
        generation=null;state=Mode.Disabled;points?.Clear();events?.Clear();points=null;events=null;
        started=lastElapsed=0;lastBucket=-1;
    }
    public void Dispose(){lock(gate){if(disposed)return;Reset();disposed=true;}}
}
