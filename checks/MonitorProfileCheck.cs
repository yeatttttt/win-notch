using System.Drawing;
using Point=System.Drawing.Point;
using Size=System.Drawing.Size;
using WinNotch.Windowing;

// P001-A only: synthetic same-target geometry. No WindowsMonitorLayoutAdapter,
// controller.Shared, actual display enumeration, validation or writes.
internal static class MonitorProfileCheck
{
    static int checks;
    static readonly Guid PortraitId=new("11111111-1111-1111-1111-111111111111"),
        LandscapeId=new("22222222-2222-2222-2222-222222222222"),
        OtherId=new("33333333-3333-3333-3333-333333333333");
    static readonly MonitorApplyResult Settled=new(MonitorApplyStatus.Unchanged);
    static void Check(bool state,string text)
    {
        if(!state)throw new InvalidOperationException("Monitor profiles: "+text);
        checks++;Console.WriteLine("OK monitor profile "+text);
    }
    static MonitorTile Tile(int index,Rectangle bounds,MonitorRotation rotation,bool primary,bool canRotate=true)=>
        new(new(1,(uint)index,2,(uint)index,"fixture-display-"+index),"Identical friendly name",
            bounds,rotation,primary,"synthetic-mode-"+index,DeviceName:"fixture-source-"+index,CanRotate:canRotate);
    static MonitorTopology Landscape()=>new([
        Tile(1,new(0,0,2560,1440),MonitorRotation.Landscape,true),
        Tile(2,new(2560,0,1920,1080),MonitorRotation.Landscape,false)],nativeState:new object());
    static MonitorTopology Portrait()=>new([
        Tile(1,new(0,0,2560,1440),MonitorRotation.Landscape,true),
        Tile(2,new(2560,-240,1080,1920),MonitorRotation.Portrait,false)],nativeState:new object());
    static MonitorTopology Change(MonitorTopology source,int index,Func<MonitorTile,MonitorTile> edit)=>
        new(source.Tiles.Select((tile,i)=>i==index?edit(tile):tile));
    static MonitorLayoutDraft Read(MonitorTopology topology)=>new(topology);
    static MonitorProfileCapture Capture(Guid id,string? name,MonitorTopology topology)=>
        MonitorLayoutProfile.Capture(id,name,Read(topology),Settled,false);
    static MonitorProfilePlan Plan(MonitorLayoutProfile profile,MonitorTopology topology)=>
        profile.Plan(Read(topology),Settled,false);
    static bool Refused(MonitorProfilePlan plan,MonitorProfileStatus status)=>
        plan.Status==status&&plan.Desired.Count==0&&plan.Changes.Count==0;
    internal static void Run()
    {
        checks=0;
        var portrait=Portrait();var landscape=Landscape();
        var p=Capture(PortraitId,"  Writing portrait  ",portrait);
        var l=Capture(LandscapeId,"Gaming landscape",landscape);
        Check(p is {Status:MonitorProfileStatus.Captured,Profile:not null}&&
              l is {Status:MonitorProfileStatus.Captured,Profile:not null}&&
              p.Profile.Id==PortraitId&&p.Profile.Name=="Writing portrait"&&l.Profile.Id==LandscapeId&&
              p.Profile.Placements.Count==2&&p.Profile.Placements[1].Id==portrait.Tiles[1].Id&&
              p.Profile.Placements[1].Bounds==portrait.Tiles[1].Bounds&&p.Profile.Placements[1].ModeStamp==portrait.Tiles[1].ModeStamp,
            "two independent named in-memory profiles retain exact opaque IDs and confirmed geometry");
        var portraitProfile=p.Profile!;var landscapeProfile=l.Profile!;
        var plan=Plan(portraitProfile,landscape);
        Check(plan.ProfileId==PortraitId&&plan.Status==MonitorProfileStatus.PreviewReady&&plan.Desired.Count==2&&
              plan.Changes.Count==1&&plan.Changes[0].Before.Bounds==landscape.Tiles[1].Bounds&&
              plan.Changes[0].After.Bounds==portrait.Tiles[1].Bounds&&plan.Changes[0].After.Rotation==MonitorRotation.Portrait&&
              plan.Desired[0].Bounds.Location==Point.Empty&&plan.Desired[1].Bounds.Y==-240,
            "landscape-to-portrait preview preserves exact saved negative Y and primary, not automatic Arrange");
        var reverse=Plan(landscapeProfile,new MonitorTopology(portrait.Tiles.Reverse()));
        Check(reverse.Status==MonitorProfileStatus.PreviewReady&&reverse.Changes.Count==1&&
              reverse.Changes[0].Before.Rotation==MonitorRotation.Portrait&&reverse.Changes[0].After.Rotation==MonitorRotation.Landscape&&
              reverse.Desired.Single(x=>x.Id==landscape.Tiles[1].Id).Bounds==landscape.Tiles[1].Bounds,
            "reverse portrait-to-landscape exact rotation and placement, enumeration order irrelevant");
        Check(landscape.Tiles[1].Bounds.Size==new Size(1920,1080)&&portrait.Tiles[1].Bounds.Size==new Size(1080,1920),
            "dry run does not mutate supplied snapshot or saved profile");
        var same=Plan(portraitProfile,new MonitorTopology(portrait.Tiles.Reverse()));
        Check(same.Status==MonitorProfileStatus.AlreadyActive&&same.Changes.Count==0&&same.Desired.Count==2,
            "identical saved layout is a no-op preview even after enumeration reorder");
        bool immutable=false;
        try{((IList<MonitorProfilePlacement>)portraitProfile.Placements)[0]=default;}
        catch(NotSupportedException){immutable=true;}
        Check(immutable&&portraitProfile.Placements[0].Id==portrait.Tiles[0].Id,
            "immutable captured placements cannot be modified by a later caller");
        Check(typeof(MonitorLayoutProfile).GetProperties(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                .All(property=>property.PropertyType!=typeof(MonitorTopology)&&property.PropertyType!=typeof(MonitorLayoutDraft))&&
              typeof(MonitorProfilePlacement).GetProperties().All(property=>property.Name!="NativeState"&&property.Name!="CanRotate"&&property.Name!="Name"),
            "saved profile is only scalar identity/mode/geometry, never raw native state or persisted axis hint");

        var invertedLandscape=Change(landscape,1,t=>t with {Rotation=MonitorRotation.InvertedLandscape});
        var invertedPortrait=Change(portrait,1,t=>t with {Rotation=MonitorRotation.InvertedPortrait});
        var invL=Capture(OtherId,"180",invertedLandscape).Profile!;
        var invP=Capture(OtherId,"270",invertedPortrait).Profile!;
        Check(Plan(invL,landscape) is {Status:MonitorProfileStatus.PreviewReady} half&&
              half.Changes.Single().After.Bounds.Size==new Size(1920,1080)&&
              half.Changes.Single().After.Rotation==MonitorRotation.InvertedLandscape,
            "180-degree change retains axis parity and exact dimensions");
        Check(Plan(invP,portrait) is {Status:MonitorProfileStatus.PreviewReady} oddHalf&&
              oddHalf.Changes.Single().After.Bounds.Size==new Size(1080,1920)&&
              oddHalf.Changes.Single().After.Rotation==MonitorRotation.InvertedPortrait&&
              Plan(invP,invertedLandscape) is {Status:MonitorProfileStatus.PreviewReady} parity&&
              parity.Changes.Single().After.Bounds.Size==new Size(1080,1920),
            "90-to-270 preserves odd parity; 180-to-270 swaps axes exactly");
        var unknownAxes=Change(landscape,1,t=>t with {CanRotate=false});
        Check(Refused(Plan(portraitProfile,unknownAxes),MonitorProfileStatus.RotationUnavailable),
            "saved known portrait does not restore an axis hint into fresh unknown-axis landscape");
        var movedLeft=Change(landscape,1,t=>t with {Bounds=new(-1920,0,1920,1080)});
        var left=Capture(OtherId,"Left",movedLeft).Profile!;
        Check(Plan(left,unknownAxes) is {Status:MonitorProfileStatus.PreviewReady} move&&
              move.Changes.Single().After.Bounds.X==-1920&&move.Changes.Single().After.Rotation==MonitorRotation.Landscape,
            "unknown rotation convention does not prevent same-axis exact position-only preview");

        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {DevicePath="different-panel"}})),
            MonitorProfileStatus.TargetsChanged),"same friendly name and dimensions, different physical path refused");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {DevicePath=t.Id.DevicePath.ToUpperInvariant()}})),
            MonitorProfileStatus.TargetsChanged),"saved opaque path is exact, no case-fold remap");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {SourceAdapter=17}})),
            MonitorProfileStatus.TargetsChanged),"same physical path but different adapter/source identity refused");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {Target=99}})),
            MonitorProfileStatus.TargetsChanged),"same path and adapter/source but changed target ID refused");
        Check(Refused(Plan(portraitProfile,new MonitorTopology([landscape.Tiles[0]])),MonitorProfileStatus.TargetsChanged),
            "disconnected target refused; no subset restore");
        Check(Refused(Plan(portraitProfile,new MonitorTopology([..landscape.Tiles,Tile(3,new(-1920,0,1920,1080),MonitorRotation.Landscape,false)])),
            MonitorProfileStatus.TargetsChanged),"new third active display refused; no automatic omission");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {ModeStamp=t.ModeStamp+"-changed-Hz"})),
            MonitorProfileStatus.ModeChanged),"changed target signal/stamp refused even with same ID and source geometry");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Bounds=new(2560,0,1600,900)})),
            MonitorProfileStatus.ModeChanged),"same stamp but changed desktop resolution/rotation parity dimensions refused");
        var otherPrimary=new MonitorTopology([
            landscape.Tiles[0] with {Primary=false,Bounds=new(-2560,0,2560,1440)},
            landscape.Tiles[1] with {Primary=true,Bounds=new(0,0,1920,1080)}]);
        Check(Refused(Plan(portraitProfile,otherPrimary),MonitorProfileStatus.PrimaryChanged),
            "changed primary display refused, not silently moved or rebased");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {DevicePath=landscape.Tiles[0].Id.DevicePath}})),
            MonitorProfileStatus.LayoutUnavailable),"ambiguous duplicate physical paths refused despite different source/target indices");
        Check(Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {DevicePath=landscape.Tiles[0].Id.DevicePath.ToUpperInvariant()}})),
            MonitorProfileStatus.LayoutUnavailable)&&Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Id=t.Id with {Source=landscape.Tiles[0].Id.Source}})),MonitorProfileStatus.LayoutUnavailable),
            "duplicate case-variant physical path or shared cloned source is not an unambiguous layout");
        Check(Refused(Plan(portraitProfile,new MonitorTopology(landscape.Tiles,editable:false)),MonitorProfileStatus.LayoutUnavailable)&&
              Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {Rotation=null})),MonitorProfileStatus.LayoutUnavailable)&&
              Refused(Plan(portraitProfile,Change(landscape,1,t=>t with {ModeStamp=""})),MonitorProfileStatus.LayoutUnavailable),
            "read-only topology, unknown rotation or missing mode evidence refused");
        Check(Capture(OtherId,"Incomplete",Change(landscape,1,t=>t with {ModeStamp=""})).Status==MonitorProfileStatus.LayoutUnavailable,
            "profile capture also rejects an incomplete mode signature, not just later preview");
        var overlap=Change(landscape,1,t=>t with {Bounds=new(0,0,1920,1080)});
        var gap=Change(landscape,1,t=>t with {Bounds=new(2700,0,1920,1080)});
        Check(Capture(OtherId,"Overlap",overlap).Status==MonitorProfileStatus.LayoutUnavailable&&
              Capture(OtherId,"Disconnected",gap).Status==MonitorProfileStatus.LayoutUnavailable&&
              Refused(Plan(portraitProfile,overlap),MonitorProfileStatus.LayoutUnavailable),
            "invalid overlapping/disconnected geometry cannot be saved or previewed");
        var dirty=Read(landscape).Move(landscape.Tiles[1].Id,-1920,0);
        Check(dirty.Dirty&&MonitorLayoutProfile.Capture(OtherId,"Dirty",dirty,Settled,false).Status==MonitorProfileStatus.SnapshotUnsettled&&
              Refused(portraitProfile.Plan(dirty,Settled,false),MonitorProfileStatus.SnapshotUnsettled),
            "uncommitted interactive draft is never treated as fresh actual layout");

        foreach(var state in new[]{
            new MonitorApplyResult(MonitorApplyStatus.PendingConfirmation,OtherId),
            new MonitorApplyResult(MonitorApplyStatus.RollbackPending,OtherId),
            new MonitorApplyResult(MonitorApplyStatus.RollbackFailed,OtherId),
            new MonitorApplyResult(MonitorApplyStatus.ConfirmationFailed,PersistenceUncertain:true),
            new MonitorApplyResult(MonitorApplyStatus.Confirmed,PersistenceUncertain:true),
            new MonitorApplyResult(MonitorApplyStatus.ExternalChange),
            new MonitorApplyResult(MonitorApplyStatus.Busy),
            new MonitorApplyResult(MonitorApplyStatus.Stale),
            new MonitorApplyResult(MonitorApplyStatus.Rejected),
            new MonitorApplyResult(MonitorApplyStatus.Confirmed,OtherId)})
        {
            Check(MonitorLayoutProfile.Capture(OtherId,"Unsettled",Read(landscape),state,false).Status==MonitorProfileStatus.SnapshotUnsettled&&
                  Refused(portraitProfile.Plan(Read(landscape),state,false),MonitorProfileStatus.SnapshotUnsettled),
                "unsettled/uncertain/pending transaction state cannot capture or plan: "+state.Status);
        }
        Check(MonitorLayoutProfile.Capture(OtherId,"shutdown",Read(landscape),Settled,true).Status==MonitorProfileStatus.SnapshotUnsettled&&
              Refused(portraitProfile.Plan(Read(landscape),Settled,true),MonitorProfileStatus.SnapshotUnsettled),
            "shutdown admission blocks profile capture and planning without any native access");
        foreach(var status in new[]{MonitorApplyStatus.Unchanged,MonitorApplyStatus.Confirmed,MonitorApplyStatus.Reverted,MonitorApplyStatus.TimedOutReverted})
            Check(portraitProfile.Plan(Read(landscape),new(status),false).Status==MonitorProfileStatus.PreviewReady,
                "fresh supplied layout with settled transaction admits geometry-only preview: "+status);
        foreach(var name in new string?[]{null,"","  ","bad\nname","bad\u202Ename","bad\u2028name",new string('x',65)})
            Check(Capture(OtherId,name,landscape).Status==MonitorProfileStatus.InvalidProfile,
                "blank, multiline, directional or oversized user label refused, no path or persistence");
        Check(Capture(Guid.Empty,"missing id",landscape).Status==MonitorProfileStatus.InvalidProfile,
            "named profile needs a stable nonempty caller identity");
        Console.WriteLine($"PASS monitor-profile-dry-run {checks}/{checks} (pure synthetic only; no hardware query, validation or apply)");
    }
}
