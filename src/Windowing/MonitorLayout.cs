using System.Collections.Generic;
using System.Drawing;
using Point=System.Drawing.Point;
using Size=System.Drawing.Size;
using System.Linq;

namespace WinNotch.Windowing;

// Restores the arrangement approach from backup/local-main-2026-12-29
// (e13f2db), but separates pure preview geometry from native display writes.
internal enum MonitorRotation { Landscape=0, Portrait=90, InvertedLandscape=180, InvertedPortrait=270 }
internal enum MonitorBezel { Bottom, Left, Top, Right }

internal readonly record struct MonitorId(long SourceAdapter,uint Source,long TargetAdapter,uint Target,string DevicePath);

internal sealed record MonitorTile(MonitorId Id,string Name,Rectangle Bounds,MonitorRotation? Rotation,
    bool Primary,string ModeStamp="",double? Inches=null,string? DeviceName=null,bool CanRotate=true)
{
    internal MonitorBezel? Bezel => Rotation switch
    {
        MonitorRotation.Landscape=>MonitorBezel.Bottom,
        MonitorRotation.Portrait=>MonitorBezel.Left,
        MonitorRotation.InvertedLandscape=>MonitorBezel.Top,
        MonitorRotation.InvertedPortrait=>MonitorBezel.Right,
        _=>null
    };

    internal MonitorTile RotateRight()
    {
        if(!CanRotate || Rotation is not { } current || !MonitorLayout.ValidRotation(current))
            throw new InvalidOperationException("Display orientation unavailable.");
        return this with {Rotation=(MonitorRotation)(((int)current+90)%360),
            Bounds=new(Bounds.X,Bounds.Y,Bounds.Height,Bounds.Width)};
    }
}

// Immutable public snapshot. The adapter's original raw CCD arrays are held
// separately as a private cookie; UI must never manipulate native mode fields.
internal sealed class MonitorTopology
{
    readonly MonitorTile[] tiles;
    internal IReadOnlyList<MonitorTile> Tiles {get;}
    internal bool Editable {get;}
    internal string? ReadOnlyReason {get;}
    internal object? NativeState {get;}

    internal MonitorTopology(IEnumerable<MonitorTile> tiles,bool editable=true,string? readOnlyReason=null,object? nativeState=null)
    {
        this.tiles=tiles.ToArray();
        Tiles=Array.AsReadOnly(this.tiles);
        Editable=editable && MonitorLayout.Valid(this.tiles);
        ReadOnlyReason=Editable?null:readOnlyReason??"Unsupported or unavailable extended-display layout.";
        NativeState=nativeState;
    }

    internal MonitorTopology WithTiles(IEnumerable<MonitorTile> next)=>new(next,Editable,ReadOnlyReason,NativeState);
    internal bool SameTargets(MonitorTopology other)=>tiles.Length==other.tiles.Length &&
        tiles.Select(t=>t.Id).ToHashSet().SetEquals(other.tiles.Select(t=>t.Id));
    internal bool SameLayout(MonitorTopology other)
    {
        if(ReferenceEquals(this,other))return true;
        if(!SameTargets(other) || tiles.Select(t=>t.Id).Distinct().Count()!=tiles.Length || other.tiles.Select(t=>t.Id).Distinct().Count()!=other.tiles.Length)return false;
        // Order may vary across queries. Changed IDs, resolutions, refresh
        // signal, primary or geometry are not the same captured configuration.
        var right=other.tiles.ToDictionary(t=>t.Id);
        return tiles.All(t=>right.TryGetValue(t.Id,out var o) &&
            t.Bounds==o.Bounds && t.Rotation==o.Rotation && t.Primary==o.Primary && t.ModeStamp==o.ModeStamp);
    }
}

internal static class MonitorLayout
{
    // Keep arithmetic in a safe bounded desktop-coordinate range. No layout
    // will be applied when source mode is malformed or unsupported.
    internal const int CoordinateLimit=1_000_000;
    internal const int SizeLimit=131_072;
    internal static bool ValidRotation(MonitorRotation rotation)=>rotation is MonitorRotation.Landscape or
        MonitorRotation.Portrait or MonitorRotation.InvertedLandscape or MonitorRotation.InvertedPortrait;
    static bool Odd(MonitorRotation value)=>value is MonitorRotation.Portrait or MonitorRotation.InvertedPortrait;
    static bool ValidBox(Rectangle r)=>r.Width>0 && r.Height>0 && r.Width<=SizeLimit && r.Height<=SizeLimit &&
        r.Left>=-CoordinateLimit && r.Top>=-CoordinateLimit && (long)r.Left+r.Width<=CoordinateLimit &&
        (long)r.Top+r.Height<=CoordinateLimit;
    static bool Adjacent(Rectangle a,Rectangle b)=>
        (a.Right==b.Left || b.Right==a.Left) && Math.Min(a.Bottom,b.Bottom)>Math.Max(a.Top,b.Top) ||
        (a.Bottom==b.Top || b.Bottom==a.Top) && Math.Min(a.Right,b.Right)>Math.Max(a.Left,b.Left);

    internal static bool Valid(IReadOnlyList<MonitorTile> tiles)
    {
        if(tiles.Count is <1 or >64 || tiles.Count(t=>t.Primary)!=1 ||
            tiles.Select(t=>t.Id).Distinct().Count()!=tiles.Count ||
            tiles.Select(t=>(t.Id.SourceAdapter,t.Id.Source)).Distinct().Count()!=tiles.Count ||
            tiles.Select(t=>(t.Id.TargetAdapter,t.Id.Target)).Distinct().Count()!=tiles.Count ||
            tiles.Any(t=>string.IsNullOrWhiteSpace(t.Id.DevicePath) || t.Rotation is not { } r ||
                !ValidRotation(r) || !ValidBox(t.Bounds) || (t.Bounds.Location==Point.Empty)!=t.Primary))
            return false;
        for(int i=0;i<tiles.Count;i++)
            for(int j=i+1;j<tiles.Count;j++)if(tiles[i].Bounds.IntersectsWith(tiles[j].Bounds))return false;
        var connected=new HashSet<int>{0};
        while(true)
        {
            int before=connected.Count;
            for(int i=0;i<tiles.Count;i++)
                if(!connected.Contains(i) && connected.Any(j=>Adjacent(tiles[i].Bounds,tiles[j].Bounds)))connected.Add(i);
            if(connected.Count==before)return connected.Count==tiles.Count;
        }
    }

    internal static bool Candidate(MonitorTopology original,MonitorTopology next)
    {
        if(!original.Editable || !next.Editable || !original.SameTargets(next))return false;
        var prior=original.Tiles.ToDictionary(t=>t.Id);
        foreach(var tile in next.Tiles)
        {
            var old=prior[tile.Id];
            if(old.Primary!=tile.Primary || old.ModeStamp!=tile.ModeStamp || old.Rotation is not { } a || tile.Rotation is not { } b)
                return false;
            if(a!=b && !old.CanRotate)return false;
            bool swapped=Odd(a)!=Odd(b);
            if(tile.Bounds.Size!=(swapped?new Size(old.Bounds.Height,old.Bounds.Width):old.Bounds.Size))return false;
        }
        return true;
    }

    // Same closest-edge behavior as the backup, anchored to the primary.
    // Always use oriented desktop pixels, not guessed physical inches.
    internal static Rectangle[] Arrange(Rectangle[] desired,int primary,int moving=-1)
    {
        if(desired.Length is <1 or >64 || primary<0 || primary>=desired.Length ||
            moving< -1 || moving>=desired.Length || desired.Any(r=>!ValidBox(r)))
            throw new ArgumentException("Invalid display geometry.");
        var result=desired.ToArray();
        if(result.Length==1) return [new(Point.Empty,result[0].Size)];
        var unplaced=Enumerable.Range(0,desired.Length).ToList();
        int first=primary==moving?unplaced.First(i=>i!=moving):primary;
        var placed=new List<int>{first};
        unplaced.Remove(first);
        while(unplaced.Count>0)
        {
            double best=double.MaxValue;
            int next=-1;
            Rectangle choice=default;
            foreach(int i in unplaced)
            {
                if(i==moving && unplaced.Count>1)continue;
                var d=desired[i];
                foreach(int j in placed)
                {
                    var r=result[j];
                    int x=Align(d.X,d.Width,r.X,r.Width),y=Align(d.Y,d.Height,r.Y,r.Height);
                    // Try preferred alignment, then both end alignments. The
                    // outer edge of the connected component is always available.
                    foreach(int edgeY in new[]{y,r.Top,r.Bottom-d.Height})
                    { Try(r.Left-d.Width,edgeY);Try(r.Right,edgeY); }
                    foreach(int edgeX in new[]{x,r.Left,r.Right-d.Width})
                    { Try(edgeX,r.Top-d.Height);Try(edgeX,r.Bottom); }
                }
                void Try(int x,int y)
                {
                    var candidate=new Rectangle(x,y,d.Width,d.Height);
                    double score=Math.Pow((double)x-d.X,2)+Math.Pow((double)y-d.Y,2);
                    if(score>=best || placed.Any(k=>result[k].IntersectsWith(candidate)))return;
                    best=score;next=i;choice=candidate;
                }
            }
            if(next<0)throw new InvalidOperationException("No non-overlapping connected display layout.");
            result[next]=choice;placed.Add(next);unplaced.Remove(next);
        }
        var origin=result[primary].Location;
        for(int i=0;i<result.Length;i++)result[i].Offset(-origin.X,-origin.Y);
        if(result.Any(r=>!ValidBox(r)))throw new InvalidOperationException("Display arrangement exceeds supported coordinates.");
        return result;
    }

    static int Align(int value,int length,int start,int span)
    {
        int overlap=Math.Max(1,Math.Min(length,span)/10);
        if(Math.Abs(value-start)<overlap/2)return start;
        int end=start+span-length;
        if(Math.Abs(value-end)<overlap/2)return end;
        return Math.Clamp(value,start-length+overlap,start+span-overlap);
    }
}

internal sealed class MonitorLayoutDraft
{
    internal MonitorTopology Original {get;}
    internal MonitorTopology Preview {get;}
    internal IReadOnlyList<MonitorTile> Tiles=>Preview.Tiles;
    internal bool Editable=>Original.Editable;
    internal bool Dirty=>!Original.SameLayout(Preview);

    internal MonitorLayoutDraft(MonitorTopology original):this(original,original){}
    MonitorLayoutDraft(MonitorTopology original,MonitorTopology preview){Original=original;Preview=preview;}
    internal MonitorLayoutDraft Reset()=>new(Original);
    // Exact profile geometry, never Arrange/snap. The caller must compute the
    // plan against this clean current read; the controller separately revalidates
    // live native state before any Apply.
    internal MonitorLayoutDraft StageExactProfile(MonitorProfilePlan plan)
    {
        if(Dirty||plan.Status is not (MonitorProfileStatus.PreviewReady or MonitorProfileStatus.AlreadyActive)||
            plan.Desired.Count!=Original.Tiles.Count||plan.Desired.Select(p=>p.Id).Distinct().Count()!=plan.Desired.Count)
            throw new InvalidOperationException("Invalid display profile preview.");
        var saved=plan.Desired.ToDictionary(p=>p.Id);
        if(Original.Tiles.Any(t=>!saved.ContainsKey(t.Id)))throw new InvalidOperationException("Display targets changed.");
        var next=Original.WithTiles(Original.Tiles.Select(t=>
        {
            var p=saved[t.Id];
            if(p.Primary!=t.Primary||p.ModeStamp!=t.ModeStamp)throw new InvalidOperationException("Display mode changed.");
            return t with {Bounds=p.Bounds,Rotation=p.Rotation};
        }));
        if(!MonitorLayout.Candidate(Original,next))throw new InvalidOperationException("Unsafe display profile preview.");
        var actualChanges=Original.Tiles.Select(t=>new MonitorProfilePlacement(t.Id,t.Bounds,t.Rotation!.Value,t.Primary,t.ModeStamp))
            .Select(before=>new MonitorProfileChange(before,saved[before.Id])).Where(change=>change.Before!=change.After).ToHashSet();
        if(plan.ProfileId==Guid.Empty||actualChanges.Count!=plan.Changes.Count||!actualChanges.SetEquals(plan.Changes)||
            (actualChanges.Count==0)!=(plan.Status==MonitorProfileStatus.AlreadyActive))
            throw new InvalidOperationException("Display profile preview is stale.");
        return new(Original,next);
    }
    internal MonitorLayoutDraft Rotate(MonitorId id)=>Change(id,null);
    internal MonitorLayoutDraft Move(MonitorId id,int x,int y)=>Change(id,new Point(x,y));

    MonitorLayoutDraft Change(MonitorId id,Point? point)
    {
        if(!Editable)throw new InvalidOperationException(Original.ReadOnlyReason);
        var next=Tiles.ToArray();
        int selected=Array.FindIndex(next,t=>t.Id==id),primary=Array.FindIndex(next,t=>t.Primary);
        if(selected<0)throw new ArgumentException("Unknown display identity.",nameof(id));
        if(point is { } pos)
        {
            var b=next[selected].Bounds;
            next[selected]=next[selected] with {Bounds=new(Math.Clamp(pos.X,-MonitorLayout.CoordinateLimit,MonitorLayout.CoordinateLimit-b.Width),
                Math.Clamp(pos.Y,-MonitorLayout.CoordinateLimit,MonitorLayout.CoordinateLimit-b.Height),b.Width,b.Height)};
        }
        else next[selected]=next[selected].RotateRight();
        var boxes=MonitorLayout.Arrange(next.Select(t=>t.Bounds).ToArray(),primary,selected);
        for(int i=0;i<next.Length;i++)next[i]=next[i] with {Bounds=boxes[i]};
        var preview=Original.WithTiles(next);
        if(!MonitorLayout.Candidate(Original,preview))throw new InvalidOperationException("Unsafe display preview.");
        return new(Original,preview);
    }
}
