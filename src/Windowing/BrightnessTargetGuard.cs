using System.Collections.Generic;
using System.Linq;

namespace WinNotch.Windowing;

// A GDI source is a view, not a physical monitor identity. Only the exact
// uniquely identified active CCD target can be bound to a single DDC handle.
internal sealed record BrightnessPath(string Screen, MonitorId Id, bool Available);
internal sealed record BrightnessTarget(BrightnessPath Path, long Generation);
internal readonly record struct BrightnessRange(uint Min,uint Max);

internal static class BrightnessTargetGuard
{
    static bool Equal(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    internal static BrightnessPath? Resolve(IReadOnlyList<BrightnessPath> paths,string screen)
    {
        if(string.IsNullOrWhiteSpace(screen))return null;
        var matches=paths.Where(p=>Equal(p.Screen,screen)).ToArray();
        if(matches.Length!=1)return null;
        var chosen=matches[0];
        var id=chosen.Id;
        if(!chosen.Available||string.IsNullOrWhiteSpace(id.DevicePath))return null;
        // Reject multiple paths to/from this physical route, not unrelated
        // unsupported screens. Count aliases as duplicates, never deduplicate.
        if(paths.Count(p=>p.Id.SourceAdapter==id.SourceAdapter&&p.Id.Source==id.Source)!=1||
           paths.Count(p=>p.Id.TargetAdapter==id.TargetAdapter&&p.Id.Target==id.Target)!=1||
           paths.Count(p=>Equal(p.Id.DevicePath,id.DevicePath))!=1)return null;
        return chosen;
    }

    internal static bool Matches(BrightnessTarget target,Func<long> generation,Func<IReadOnlyList<BrightnessPath>> routes)
    {
        if(!target.Path.Available||target.Generation!=generation())return false;
        var current=Resolve(routes(),target.Path.Screen);
        var original=target.Path.Id;
        return current!=null&&target.Generation==generation()&&
            current.Id.SourceAdapter==original.SourceAdapter&&current.Id.Source==original.Source&&
            current.Id.TargetAdapter==original.TargetAdapter&&current.Id.Target==original.Target&&
            Equal(current.Id.DevicePath,original.DevicePath);
    }

    // One scoped acquisition; use the same opaque physical handle for range
    // and setter. Revalidate before acquisition, after acquisition and after
    // the range read as topology can change during any native call.
    internal static bool WriteDdc<T>(BrightnessTarget target,int percent,
        Func<long> generation,Func<IReadOnlyList<BrightnessPath>> routes,
        Func<string,Func<T[],bool>,bool> acquire,Func<T,BrightnessRange?> range,Func<T,uint,bool> set)
    {
        if(!Matches(target,generation,routes))return false;
        return acquire(target.Path.Screen,physical=>
        {
            if(physical.Length!=1||!Matches(target,generation,routes))return false;
            T handle=physical[0];
            if(range(handle) is not {} limits||limits.Max<=limits.Min||
               !Matches(target,generation,routes))return false;
            uint level=limits.Min+(uint)Math.Round((limits.Max-limits.Min)*Math.Clamp(percent,0,100)/100.0);
            return set(handle,level);
        });
    }

    // WMI's instance-key format is provider-specific. This legacy prefix
    // convention is only a display-label hint; it never becomes a write key.
    internal static int UniqueWmiLabel(string? path,IReadOnlyList<string> keys)
    {
        if(string.IsNullOrWhiteSpace(path))return -1;
        string[] parts=path.Split('#');
        if(parts.Length<4||!Equal(parts[0],@"\\?\DISPLAY")||
           string.IsNullOrWhiteSpace(parts[1])||string.IsNullOrWhiteSpace(parts[2]))return -1;
        string prefix=$@"DISPLAY\{parts[1]}\{parts[2]}_";
        int index=-1;
        for(int i=0;i<keys.Count;i++)
        {
            if(!keys[i].StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||keys[i].Length==prefix.Length)continue;
            if(index>=0)return -1;
            index=i;
        }
        return index;
    }

    internal static int UniqueWmiAssociation(BrightnessPath path,IReadOnlyList<string> keys,IReadOnlyList<BrightnessPath> routes)
    {
        int candidate=UniqueWmiLabel(path.Id.DevicePath,keys);
        return candidate>=0&&routes.Count(p=>UniqueWmiLabel(p.Id.DevicePath,[keys[candidate]])==0)==1?candidate:-1;
    }
    internal static bool WriteWmi(string key,long capturedGeneration,int percent,Func<long> generation,Func<string,int,bool> set) =>
        !string.IsNullOrWhiteSpace(key)&&capturedGeneration==generation()&&set(key,Math.Clamp(percent,0,100));
}