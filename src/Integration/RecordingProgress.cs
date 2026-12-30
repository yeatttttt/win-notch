using System.Globalization;
namespace WinNotch.Integration;

// Measured wall-clock capture activity, not the eventual encoded file duration.
internal sealed class RecordingProgress(TimeProvider? timeProvider=null)
{
    readonly TimeProvider clock=timeProvider??TimeProvider.System;
    readonly object gate=new();
    long? started,stopped;
    internal void FirstFrame(){lock(gate){if(stopped==null)started??=clock.GetTimestamp();}}
    internal void Stop(){lock(gate)stopped??=clock.GetTimestamp();}
    internal TimeSpan? Elapsed
    {
        get{lock(gate)return started is long first?clock.GetElapsedTime(first,stopped??clock.GetTimestamp()):null;}
    }
    internal string Text
    {
        get
        {
            if(Elapsed is not { } elapsed)return "—:—";
            long seconds=(long)Math.Max(0,elapsed.TotalSeconds);
            return seconds<3600?string.Create(CultureInfo.InvariantCulture,$"{seconds/60:00}:{seconds%60:00}"):
                string.Create(CultureInfo.InvariantCulture,$"{seconds/3600}:{seconds/60%60:00}:{seconds%60:00}");
        }
    }
}
