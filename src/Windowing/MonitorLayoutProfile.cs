using System.Drawing;
using Size=System.Drawing.Size;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;

namespace WinNotch.Windowing;

// Named display geometry model; planning remains entirely pure. The
// result is NOT an executable MonitorLayoutDraft or native CCD snapshot.
internal enum MonitorProfileStatus
{
    Captured, PreviewReady, AlreadyActive,
    InvalidProfile, SnapshotUnsettled, LayoutUnavailable, TargetsChanged,
    PrimaryChanged, ModeChanged, RotationUnavailable, InvalidGeometry
}

internal readonly record struct MonitorProfilePlacement(MonitorId Id,Rectangle Bounds,
    MonitorRotation Rotation,bool Primary,string ModeStamp);
internal readonly record struct MonitorProfileChange(MonitorProfilePlacement Before,MonitorProfilePlacement After);
internal sealed record MonitorProfileCapture(MonitorProfileStatus Status,MonitorLayoutProfile? Profile=null);
internal sealed record MonitorProfilePlan(Guid ProfileId,MonitorProfileStatus Status,
    IReadOnlyList<MonitorProfilePlacement> Desired,IReadOnlyList<MonitorProfileChange> Changes);

internal sealed class MonitorLayoutProfile
{
    internal Guid Id {get;}
    internal string Name {get;}
    internal IReadOnlyList<MonitorProfilePlacement> Placements {get;}
    const int MaxName=64,MaxPath=1024,MaxModeStamp=1024;

    MonitorLayoutProfile(Guid id,string name,IEnumerable<MonitorProfilePlacement> placements)
    {
        Id=id;Name=name;Placements=Array.AsReadOnly(placements.ToArray());
    }

    // The future owner must obtain a fresh successful actual discovery,
    // not a cached preview, and pass the current transaction + shutdown gate.
    // These are pure supplied values; never query a controller/screen here.
    static MonitorProfileStatus? Refusal(MonitorLayoutDraft observed,MonitorApplyResult transaction,bool shutdown)
    {
        if(shutdown||transaction.Pending||transaction.PersistenceUncertain||transaction.Token.HasValue||
           transaction.DeadlineUtc.HasValue||transaction.Status is not (MonitorApplyStatus.Unchanged or
            MonitorApplyStatus.Confirmed or MonitorApplyStatus.Reverted or MonitorApplyStatus.TimedOutReverted)||
           observed.Dirty)
            return MonitorProfileStatus.SnapshotUnsettled;
        var topology=observed.Original;
        if(!topology.Editable||!MonitorLayout.Valid(topology.Tiles)||
           topology.Tiles.Any(t=>string.IsNullOrWhiteSpace(t.Id.DevicePath)||t.Id.DevicePath.Length>MaxPath||
               string.IsNullOrWhiteSpace(t.ModeStamp)||t.ModeStamp.Length>MaxModeStamp)||
           topology.Tiles.Select(t=>t.Id.DevicePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=topology.Tiles.Count)
            return MonitorProfileStatus.LayoutUnavailable;
        return null;
    }
    static bool ValidName(string name)=>!string.IsNullOrWhiteSpace(name)&&name.Length<=MaxName&&
        !name.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c) is UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
    static MonitorProfilePlacement Placement(MonitorTile tile)=>
        new(tile.Id,tile.Bounds,tile.Rotation!.Value,tile.Primary,tile.ModeStamp);

    // Storage uses the same strict geometry/identity admission as a fresh capture.
    internal static MonitorLayoutProfile? FromSaved(Guid id,string? name,IReadOnlyList<MonitorProfilePlacement> placements)
    {
        if(name==null||name!=name.Trim()||placements.Count is <1 or >64)return null;
        var observed=new MonitorTopology(placements.Select(p=>new MonitorTile(p.Id,"",p.Bounds,p.Rotation,p.Primary,p.ModeStamp)));
        return Capture(id,name,new MonitorLayoutDraft(observed),new(MonitorApplyStatus.Unchanged),false).Profile;
    }

    // Caller supplies a new stable opaque profile GUID. No filename is derived
    // from the label. Never store Name/DeviceName of
    // the monitor, prior CanRotate hint, native state, or an active token.
    internal static MonitorProfileCapture Capture(Guid id,string? name,MonitorLayoutDraft observed,
        MonitorApplyResult transaction,bool shutdown)
    {
        if(id==Guid.Empty||name==null||!ValidName(name))
            return new(MonitorProfileStatus.InvalidProfile);
        if(Refusal(observed,transaction,shutdown) is { } refusal)return new(refusal);
        return new(MonitorProfileStatus.Captured,new MonitorLayoutProfile(id,name.Trim(),
            observed.Original.Tiles.Select(Placement)));
    }

    static bool Odd(MonitorRotation rotation)=>rotation is MonitorRotation.Portrait or MonitorRotation.InvertedPortrait;
    MonitorProfilePlan Refused(MonitorProfileStatus status)=>new(Id,status,Array.Empty<MonitorProfilePlacement>(),Array.Empty<MonitorProfileChange>());

    // Dry run only. Complete exact target identity + current non-layout mode
    // must match what was captured. Never remap by friendly name, display
    // index, physical path alone or size; don't snap/arrange saved positions.
    internal MonitorProfilePlan Plan(MonitorLayoutDraft fresh,MonitorApplyResult transaction,bool shutdown)
    {
        if(Refusal(fresh,transaction,shutdown) is { } refusal)return Refused(refusal);
        var original=fresh.Original;
        var saved=Placements.ToDictionary(p=>p.Id);
        if(saved.Count!=original.Tiles.Count||original.Tiles.Any(t=>!saved.ContainsKey(t.Id)))
            return Refused(MonitorProfileStatus.TargetsChanged);
        List<MonitorTile> desired=[];
        List<MonitorProfilePlacement> layout=[];
        List<MonitorProfileChange> changes=[];
        foreach(var current in original.Tiles)
        {
            var captured=saved[current.Id];
            if(captured.Primary!=current.Primary)return Refused(MonitorProfileStatus.PrimaryChanged);
            var rotation=current.Rotation!.Value;
            if(!string.Equals(captured.ModeStamp,current.ModeStamp,StringComparison.Ordinal)||
               captured.Bounds.Size!=(Odd(captured.Rotation)!=Odd(rotation)
                   ?new Size(current.Bounds.Height,current.Bounds.Width):current.Bounds.Size))
                return Refused(MonitorProfileStatus.ModeChanged);
            if(captured.Rotation!=rotation&&!current.CanRotate)
                return Refused(MonitorProfileStatus.RotationUnavailable);
            // Preserve all freshly observed non-layout metadata. Ephemeral
            // candidate has no native-state cookie; geometry must pass exact
            // connected/non-overlap/parity checks of the existing core.
            desired.Add(current with {Bounds=captured.Bounds,Rotation=captured.Rotation});
            layout.Add(captured);
            var before=Placement(current);
            if(before!=captured)changes.Add(new(before,captured));
        }
        var preview=new MonitorTopology(desired);
        if(!MonitorLayout.Candidate(original,preview))return Refused(MonitorProfileStatus.InvalidGeometry);
        return new(Id,changes.Count==0?MonitorProfileStatus.AlreadyActive:MonitorProfileStatus.PreviewReady,
            Array.AsReadOnly(layout.ToArray()),Array.AsReadOnly(changes.ToArray()));
    }
}
