using System.Drawing;
using Point=System.Drawing.Point;
using Size=System.Drawing.Size;
using WinNotch.Windowing;
using Native=WinNotch.Windowing.WindowsMonitorLayoutAdapter;

internal static class MonitorLayoutCheck
{
    static int checks;
    static void Check(bool value,string label)
    {
        if(!value)throw new Exception("Monitor layout: "+label);
        checks++;Console.WriteLine("OK monitor layout "+label);
    }

    static MonitorTile Tile(int index,Rectangle bounds,MonitorRotation rotation,bool primary)=>
        new(new(1,(uint)index,1,(uint)index,"fixture-"+index),"Display "+index,bounds,rotation,primary,"fixed-signal-"+index);
    static MonitorTopology Original()=>new([Tile(1,new(0,0,2560,1440),MonitorRotation.Landscape,true),
        Tile(2,new(2560,-240,1080,1920),MonitorRotation.Portrait,false)]);
    static MonitorLayoutDraft Rotated()=>new MonitorLayoutDraft(Original()).Rotate(Original().Tiles[1].Id);
    static MonitorTopology MoveExternally(MonitorTopology source)
    {
        var tiles=source.Tiles.ToArray();
        tiles[1]=tiles[1] with {Bounds=new(-tiles[1].Bounds.Width,0,tiles[1].Bounds.Width,tiles[1].Bounds.Height)};
        return source.WithTiles(tiles);
    }

    internal static void Run()
    {
        Geometry();NativeProjection();Transactions().GetAwaiter().GetResult();
        Console.WriteLine($"OK {checks} monitor layout checks (synthetic only; no native display writes)");
    }

    // Optional manual read-only diagnostic; never invokes Validate or Apply.
    internal static void Discover()
    {
        var native=new WindowsMonitorLayoutAdapter();
        var snapshot=native.Read();
        Console.WriteLine($"Monitor count: {snapshot.Tiles.Count}; editable: {snapshot.Editable}");
        foreach(var tile in snapshot.Tiles)
            Console.WriteLine($"{tile.Bounds.Width}x{tile.Bounds.Height}; orientation: {tile.Rotation?.ToString()??"unknown"}; primary: {tile.Primary}");
        if(!snapshot.Editable)Console.WriteLine("Read-only reason: "+snapshot.ReadOnlyReason);
    }
    static void Geometry()
    {
        var topology=Original();
        var tile=topology.Tiles[0];
        var edges=new MonitorBezel[]{MonitorBezel.Bottom,MonitorBezel.Left,MonitorBezel.Top,MonitorBezel.Right,MonitorBezel.Bottom};
        for(int i=0;i<5;i++)
        {
            Check(tile.Bezel==edges[i] && tile.Rotation==(MonitorRotation)(i%4*90) &&
                tile.Bounds.Size==(i%2==0?new Size(2560,1440):new Size(1440,2560)),$"physical bottom bezel and desktop bounds at {i%4*90} degrees");
            tile=tile.RotateRight();
        }
        var original=topology.Tiles.ToArray();
        var draft=new MonitorLayoutDraft(topology);
        var moved=draft.Move(topology.Tiles[1].Id,-1100,-50);
        Check(moved.Dirty && moved.Editable && MonitorLayout.Valid(moved.Tiles) && moved.Tiles[1].Bounds.X<0 &&
            moved.Tiles[0].Bounds.Location==Point.Empty && draft.Tiles.SequenceEqual(original),
            "drag selects adjacent placement without changing original");
        var rot=moved.Rotate(moved.Tiles[1].Id);
        Check(rot.Tiles[1].Bounds.Size==new Size(1920,1080) && rot.Tiles[1].Bezel==MonitorBezel.Top &&
            MonitorLayout.Candidate(topology,rot.Preview),"portrait rotates to inverted landscape, connected geometry");
        Check(!rot.Reset().Dirty && rot.Reset().Tiles.SequenceEqual(original),"Reset is pure and restores exact original");
        var primary=draft.Move(topology.Tiles[0].Id,6500,500);
        Check(primary.Editable && primary.Tiles[0].Bounds.Location==Point.Empty && MonitorLayout.Valid(primary.Tiles),
            "dragging primary normalizes desktop origin");
        var single=new MonitorLayoutDraft(new MonitorTopology([topology.Tiles[0]])).Rotate(topology.Tiles[0].Id);
        Check(single.Tiles[0].Bounds==new Rectangle(0,0,1440,2560),"single monitor rotates without shifting origin");
        var many=new MonitorTopology([topology.Tiles[0],topology.Tiles[1],
            Tile(3,new(-1920,0,1920,1080),MonitorRotation.Landscape,false),
            Tile(4,new(0,1440,1024,768),MonitorRotation.Landscape,false)]);
        var complex=new MonitorLayoutDraft(many).Move(many.Tiles[3].Id,2300,-1250).Rotate(many.Tiles[1].Id);
        Check(complex.Editable && MonitorLayout.Valid(complex.Tiles),"four displays arranged without gaps between connected component or overlap");
        Check(!topology.WithTiles([topology.Tiles[0],topology.Tiles[1] with {Bounds=new(100,0,1080,1920)}]).Editable,
            "overlap cannot be applied");
        Check(!topology.WithTiles([topology.Tiles[0],topology.Tiles[1] with {Bounds=new(2561,0,1080,1920)}]).Editable,
            "gap cannot be applied");
        Check(!MonitorLayout.Candidate(topology,topology.WithTiles([topology.Tiles[0],
            topology.Tiles[1] with {Bounds=new(2560,-240,900,1920)}])),"arbitrary resolution change rejected");
        Check(!MonitorLayout.Candidate(topology,topology.WithTiles([topology.Tiles[0],
            topology.Tiles[1] with {ModeStamp="changed-hz"}])),"arbitrary refresh or signal change rejected");
        var clone=topology.WithTiles([topology.Tiles[0],topology.Tiles[1] with {Id=topology.Tiles[1].Id with {Source=topology.Tiles[0].Id.Source}}]);
        Check(!clone.Editable && !new MonitorLayoutDraft(clone).Dirty,"clones are read-only");
        var malformed=topology.WithTiles([topology.Tiles[0],topology.Tiles[1] with {Rotation=null}]);
        Check(!malformed.Editable,"unknown rotation read-only, no fabricated orientation");
    }

    static (Native.PathInfo[],Native.ModeInfo[],Display[],Native.Names[]) Fixture()
    {
        Native.Luid gpu=new(){Low=19};
        // Virtual-aware active portrait plus a normal landscape, fully supplied
        // source and target signal. Native source dimensions already oriented.
        Native.PathInfo[] paths=[
            new(){Source=new(){Adapter=gpu,Id=1,Index=0,Status=1},
                Target=new(){Adapter=gpu,Id=11,Index=1,Rotation=1,Available=1,Scaling=1,Refresh=new(){Numerator=180,Denominator=1}},Flags=1},
            new(){Source=new(){Adapter=gpu,Id=2,Index=(2u<<16)|0xffff,Status=1},
                Target=new(){Adapter=gpu,Id=12,Index=(3u<<16)|4,Rotation=2,Available=1,Scaling=1,Refresh=new(){Numerator=300,Denominator=1}},Flags=0x19}
        ];
        Native.ModeInfo[] modes=[
            new(){Type=1,Id=1,Adapter=gpu,Source=new(){Width=2560,Height=1440,PixelFormat=4}},
            new(){Type=2,Id=11,Adapter=gpu,Target=new(){PixelRate=400000000,Active=new(){Width=2560,Height=1440},VSync=new(){Numerator=180,Denominator=1}}},
            new(){Type=1,Id=2,Adapter=gpu,Source=new(){Width=1080,Height=1920,PixelFormat=4,Position=new(){X=2560,Y=-240}}},
            new(){Type=2,Id=12,Adapter=gpu,Target=new(){PixelRate=600000000,Active=new(){Width=1920,Height=1080},VSync=new(){Numerator=300,Denominator=1}}},
            new(){Type=3,Id=12,Adapter=gpu,Desktop=new(){Size=new(){X=1080,Y=1920},Region=new(){Right=1080,Bottom=1920},Clip=new(){Right=1080,Bottom=1920}}}
        ];
        Display[] gdi=[new("DISPLAY1",new(0,0,2560,1440),true),new("DISPLAY2",new(2560,-240,1080,1920),false)];
        Native.Names[] names=[new("DISPLAY1","Desk 1","fake-device-1"),new("DISPLAY2","Desk 2","fake-device-2")];
        return(paths,modes,gdi,names);
    }

    static void NativeProjection()
    {
        Check(Native.AbiValid,"native CCD struct sizes (Windows x64)");
        var (paths,modes,gdi,names)=Fixture();
        var topology=Native.Materialize(paths,modes,gdi,names);
        Check(topology.Editable && topology.Tiles[1].Bounds.Size==new Size(1080,1920) && topology.Tiles[1].Rotation==MonitorRotation.Portrait,
            "virtual mode indexes decoded, portrait desktop dimensions not double-swapped");
        var rotated=new MonitorLayoutDraft(topology).Rotate(topology.Tiles[1].Id);
        var (nextPaths,nextModes)=Native.BuildArrays(rotated.Preview);
        Check(nextPaths[1].Target.Rotation==3 && nextModes[2].Source.Width==1920 && nextModes[2].Source.Height==1080,
            "rotation writes oriented source dimensions and exact native code");
        Check(nextModes[4].Desktop.Size.X==1920 && nextModes[4].Desktop.Region.Right==1920 && nextModes[4].Desktop.Clip.Bottom==1080,
            "full virtual desktop region follows rotated dimensions");
        Check(nextPaths[1].Target.Index==paths[1].Target.Index && nextPaths[1].Target.Refresh.Numerator==300 &&
            nextPaths[1].Flags==paths[1].Flags && nextModes[3].Target.PixelRate==modes[3].Target.PixelRate &&
            nextModes[3].Target.Active.Width==1920 && nextModes[3].Target.VSync.Numerator==300 &&
            modes[2].Source.Width==1080 && paths[1].Target.Rotation==2,
            "target mode, Hz, physical signal, flags, and original raw arrays preserved");
        var after=Native.Materialize(nextPaths,nextModes,rotated.Tiles.Select(t=>new Display(t.DeviceName!,t.Bounds,t.Primary)).ToArray(),names);
        Check(after.SameLayout(rotated.Preview),"exact projected native read-back matches preview");
        var desktopHints=((Native.NativeState)topology.NativeState!).Entries.Where(e=>e.NativeAxes.HasValue)
            .ToDictionary(e=>e.Id,e=>e.NativeAxes!.Value);
        after=Native.Materialize(nextPaths,nextModes,rotated.Tiles.Select(t=>new Display(t.DeviceName!,t.Bounds,t.Primary)).ToArray(),names,desktopHints);
        Check(after.Tiles[1].CanRotate && !after.Tiles[0].CanRotate,"remember only observed physical ID convention through landscape");
        var returnDesktop=new MonitorLayoutDraft(after).Rotate(after.Tiles[1].Id);
        returnDesktop=returnDesktop.Rotate(after.Tiles[1].Id).Rotate(after.Tiles[1].Id);
        var (_,desktopReturnModes)=Native.BuildArrays(returnDesktop.Preview);
        Check(returnDesktop.Tiles[1].Rotation==MonitorRotation.Portrait &&
            desktopReturnModes[2].Source.Width==1080 && desktopReturnModes[2].Source.Height==1920,
            "desktop-axis roundtrip preserves native target signal and portrait dimensions");
        bool unknownBlocked=false;
        try {new MonitorLayoutDraft(topology).Rotate(topology.Tiles[0].Id);}
        catch(InvalidOperationException){unknownBlocked=true;}
        Check(unknownBlocked && new MonitorLayoutDraft(topology).Move(topology.Tiles[0].Id,3000,0).Editable,
            "ambiguous landscape rotation disabled; pure reposition remains available");

        // Observed AMD virtual CCD convention: raw source AND full virtual
        // image stay in unrotated native dimensions, while GDI is portrait.
        var (nativePaths,nativeModes,nativeGdi,nativeNames)=Fixture();
        nativeModes[2].Source.Width=1920;nativeModes[2].Source.Height=1080;
        nativeModes[4].Desktop.Size=new(){X=1920,Y=1080};
        nativeModes[4].Desktop.Region=nativeModes[4].Desktop.Clip=new(){Right=1920,Bottom=1080};
        nativeModes[2].Source.Position=new(){X=-1080,Y=-480};
        nativeGdi[1]=new("DISPLAY2",new(-1080,-480,1080,1920),false);
        var nativeTopology=Native.Materialize(nativePaths,nativeModes,nativeGdi,nativeNames);
        Check(nativeTopology.Editable && nativeTopology.Tiles[1].CanRotate &&
            nativeTopology.Tiles[1].Bounds.Size==new Size(1080,1920),"AMD native-axis fixture resolves actual portrait correctly");
        var nativeDraft=new MonitorLayoutDraft(nativeTopology).Rotate(nativeTopology.Tiles[1].Id);
        var (nativeRotatedPaths,nativeRotatedModes)=Native.BuildArrays(nativeDraft.Preview);
        Check(nativeRotatedModes[2].Source.Width==1920 && nativeRotatedModes[2].Source.Height==1080 &&
            nativeRotatedModes[4].Desktop.Size.X==1920 && nativeRotatedModes[4].Desktop.Clip.Bottom==1080 &&
            nativeDraft.Tiles[1].Bounds.Size==new Size(1920,1080),
            "native-axis rotation keeps raw source/virtual image and rotates only actual desktop geometry");
        var nativeHints=((Native.NativeState)nativeTopology.NativeState!).Entries.Where(e=>e.NativeAxes.HasValue)
            .ToDictionary(e=>e.Id,e=>e.NativeAxes!.Value);
        var nativeAfter=Native.Materialize(nativeRotatedPaths,nativeRotatedModes,nativeDraft.Tiles.Select(t=>new Display(t.DeviceName!,t.Bounds,t.Primary)).ToArray(),nativeNames,nativeHints);
        Check(nativeAfter.SameLayout(nativeDraft.Preview) && nativeAfter.Tiles[1].CanRotate,"native-axis landscape read-back retains exact path hint");
        var nativeReturn=new MonitorLayoutDraft(nativeAfter).Rotate(nativeAfter.Tiles[1].Id)
            .Rotate(nativeAfter.Tiles[1].Id).Rotate(nativeAfter.Tiles[1].Id);
        var (_,nativeReturnModes)=Native.BuildArrays(nativeReturn.Preview);
        Check(nativeReturn.Tiles[1].Rotation==MonitorRotation.Portrait && nativeReturn.Tiles[1].Bounds.Size==new Size(1080,1920) &&
            nativeReturnModes[2].Source.Width==1920 && nativeReturnModes[2].Source.Height==1080 &&
            nativeReturnModes[3].Target.VSync.Numerator==300,"native-axis roundtrip preserves 300Hz and source resolution");
        nativeNames[1]=nativeNames[1] with {DevicePath="different-physical-device"};
        var changed=Native.Materialize(nativeRotatedPaths,nativeRotatedModes,nativeDraft.Tiles.Select(t=>new Display(t.DeviceName!,t.Bounds,t.Primary)).ToArray(),nativeNames,nativeHints);
        Check(!changed.Tiles[1].CanRotate,"different physical ID cannot inherit rotation hint");
        bool unavailableGuard=false,changedGuard=false;
        try {Native.RequireExpected(topology,rotated.Preview,new MonitorTopology(topology.Tiles,false,"transition"));}
        catch(MonitorTopologyUnavailableException){unavailableGuard=true;}
        try {Native.RequireExpected(topology,rotated.Preview,new MonitorTopology([topology.Tiles[0]]));}
        catch(MonitorTopologyChangedException){changedGuard=true;}
        Check(unavailableGuard && changedGuard,"native guard distinguishes unreadable transition from known changed target");
        modes[4].Desktop.Clip.Right=100;
        Check(!Native.Materialize(paths,modes,gdi,names).Editable,"custom cropped virtual mode read-only");
        modes[4].Desktop.Clip.Right=1080;
        paths[1].Target.Available=0;
        Check(!Native.Materialize(paths,modes,gdi,names).Editable,"disconnected active target is read-only");
        paths[1].Target.Available=1;
        gdi[1]=gdi[1] with {Bounds=new(2560,0,1920,1080)};
        Check(!Native.Materialize(paths,modes,gdi,names).Editable,"mismatched GDI/CCD geometry refuses edits");
        gdi[1]=new("DISPLAY2",new(2560,-240,1080,1920),false);
        paths[1].Source.Index=(255u<<16)|0xffff;
        Check(!Native.Materialize(paths,modes,gdi,names).Editable,"invalid native index handled safely");
    }

    sealed class Fake(MonitorTopology initial):IMonitorLayoutAdapter
    {
        internal MonitorTopology Current=initial;
        internal readonly List<(MonitorTopology State,bool Persist)> Writes=[];
        internal int Validations;
        internal bool RejectValidate,RejectWrite,PartialWrite,RejectPersist,WrongTargetAfterWrite,RejectRollback,ChangeAfterValidate;
        internal int UnreadableReads,TransientAfterApply,TransientAfterRollback;
        internal bool UnreadablePersistPreflight,UnreadableRecoveryPreflight,ChangeBeforePersist;
        public MonitorTopology Read()=>UnreadableReads-->0?new MonitorTopology(Current.Tiles,false,"fixture transition"):Current;
        void Expect(MonitorTopology expected)
        {if(!expected.SameLayout(Current))throw new MonitorTopologyChangedException("fixture changed");}
        public void Validate(MonitorTopology expected,MonitorTopology desired)
        {
            Validations++;Expect(expected);
            if(RejectValidate)throw new InvalidOperationException("fixture validation failure");
            if(!desired.Editable || !expected.SameTargets(desired))throw new InvalidOperationException("fixture invalid target");
            if(ChangeAfterValidate)Current=MoveExternally(Current);
        }
        public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist)
        {
            if(persist && ChangeBeforePersist)Current=MoveExternally(Current);
            if(persist && UnreadablePersistPreflight || !persist && Writes.Count==1 && UnreadableRecoveryPreflight)
            {
                UnreadablePersistPreflight=false;UnreadableRecoveryPreflight=false;
                Native.RequireExpected(expected,desired,new MonitorTopology(Current.Tiles,false,"native pre-Set transient"));
            }
            Native.RequireExpected(expected,desired,Current);
            Writes.Add((desired,persist));
            if(RejectWrite || persist && RejectPersist || RejectRollback && Writes.Count>1)
                throw new InvalidOperationException("fixture write failure");
            if(PartialWrite && Writes.Count==1){Current=MoveExternally(desired);return;}
            if(WrongTargetAfterWrite && Writes.Count==1){Current=new MonitorTopology([desired.Tiles[0]]);return;}
            Current=desired;
            UnreadableReads=Writes.Count==1?TransientAfterApply:TransientAfterRollback;
        }
    }

    sealed class ManualTimeout
    {
        internal readonly TaskCompletionSource Fire=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Wait(TimeSpan _,CancellationToken token)=>Fire.Task.WaitAsync(token);
        internal async Task<MonitorApplyResult> Expire(MonitorLayoutController controller)
        {
            var result=new TaskCompletionSource<MonitorApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Receive(MonitorApplyResult value){if(!value.Pending)result.TrySetResult(value);}
            controller.Changed+=Receive;
            try {Fire.TrySetResult();return await result.Task.WaitAsync(TimeSpan.FromSeconds(5));}
            finally{controller.Changed-=Receive;}
        }
    }

    static async Task Transactions()
    {
        var original=Original();var draft=Rotated();var f=new Fake(original);var timer=new ManualTimeout();
        var c=new MonitorLayoutController(f,wait:timer.Wait);
        var read=await c.ReadAsync();
        Check(!read.Dirty && f.Writes.Count==0 && f.Validations==0,"read/preview/reset never call Validate or Apply");
        var pending=await c.ApplyAsync(draft);
        Check(pending.Pending && pending.Token.HasValue && pending.DeadlineUtc.HasValue &&
            f.Writes.Count==1 && !f.Writes[0].Persist && draft.Preview.SameLayout(f.Current),"explicit Apply is temporary and verified");
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Busy && f.Writes.Count==1,"second Apply blocked during confirmation");
        Check((await c.ConfirmAsync(Guid.NewGuid())).Status==MonitorApplyStatus.Stale && f.Writes.Count==1,"stale confirmation token cannot persist");
        var confirmed=await c.ConfirmAsync(pending.Token!.Value);
        Check(confirmed.Status==MonitorApplyStatus.Confirmed && f.Writes.Count==2 && f.Writes[1].Persist &&
            draft.Preview.SameLayout(f.Current),"only matching explicit Keep persists exact layout");
        Check((await c.ConfirmAsync(pending.Token.Value)).Status==MonitorApplyStatus.Stale && f.Writes.Count==2,"no duplicate persisted write");

        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        var expired=await timer.Expire(c);
        Check(expired.Status==MonitorApplyStatus.TimedOutReverted && original.SameLayout(f.Current) &&
            f.Writes.Count==2 && f.Writes.All(w=>!w.Persist),"timeout restores original captured active layout, never persists unconfirmed mode");
        Check((await c.ConfirmAsync(pending.Token!.Value)).Status==MonitorApplyStatus.Stale && f.Writes.Count==2,"late confirmation rejected");

        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        Check((await c.RevertPendingAsync()).Status==MonitorApplyStatus.Reverted && original.SameLayout(f.Current),
            "explicit revert / normal shutdown restores original");

        f=new Fake(MoveExternally(original));c=new(f);
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Stale && f.Writes.Count==0,"changed topology/geometry rejected before validation");

        f=new Fake(original){RejectValidate=true};c=new(f);
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Rejected && f.Validations==1 && f.Writes.Count==0,"validation failure causes zero writes");

        f=new Fake(original){ChangeAfterValidate=true};c=new(f);
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.ExternalChange && f.Writes.Count==0 &&
            MoveExternally(original).SameLayout(f.Current),"external change between validate and apply is never overwritten or rolled back");
        f=new Fake(original){RejectWrite=true};c=new(f);
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Rejected && original.SameLayout(f.Current),"native apply rejection leaves captured original");

        f=new Fake(original){PartialWrite=true};c=new(f);
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Rejected && original.SameLayout(f.Current) &&
            f.Writes.Count==2 && f.Writes.All(w=>!w.Persist),"unexpected native read-back restores exact original without persistence");

        f=new Fake(original){TransientAfterApply=1,TransientAfterRollback=2};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        Check(pending.CanConfirm && draft.Preview.SameLayout(f.Current),"transient CCD/GDI mismatch after Apply retries to exact stable candidate");
        expired=await timer.Expire(c);
        Check(expired.Status==MonitorApplyStatus.TimedOutReverted && original.SameLayout(f.Current),
            "transient rollback verification retries to exact restored layout");
        f=new Fake(original){TransientAfterApply=6};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        Check(pending.Status==MonitorApplyStatus.RollbackPending && pending.Token.HasValue && !pending.CanConfirm && f.Writes.Count==1,
            "unverified temporary mode still arms rollback and forbids Keep");
        expired=await timer.Expire(c);
        Check(expired.Status==MonitorApplyStatus.TimedOutReverted && original.SameLayout(f.Current) &&
            f.Writes.Count==2 && !f.Writes[1].Persist,"unknown read back later stabilizes and restores instead of dropping timer");
        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);f.UnreadableReads=6;
        var retry=await c.RevertAsync(pending.Token!.Value);
        Check(retry.Status==MonitorApplyStatus.RollbackPending && f.Writes.Count==1 && retry.Token==pending.Token,
            "unreadable rollback preserves original snapshot and token for retry");
        Check((await c.RevertAsync(pending.Token.Value)).Status==MonitorApplyStatus.Reverted && original.SameLayout(f.Current),
            "retry after transition restores same target without substituting modes");
        f=new Fake(original){WrongTargetAfterWrite=true};c=new(f);
        Check((await c.ApplyAsync(draft)).Status==MonitorApplyStatus.ExternalChange && f.Writes.Count==1,"disconnect during apply refuses blind write to changed topology");

        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);f.Current=new MonitorTopology([f.Current.Tiles[0]]);
        expired=await timer.Expire(c);
        Check(expired.Status==MonitorApplyStatus.ExternalChange && f.Writes.Count==1,"disconnect before timeout refuses stale original paths");

        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);f.Current=MoveExternally(f.Current);
        Check((await c.RevertAsync(pending.Token!.Value)).Status==MonitorApplyStatus.ExternalChange && f.Writes.Count==1,"external rearrangement is not overwritten");

        f=new Fake(original){UnreadablePersistPreflight=true};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        var unknownKeep=await c.ConfirmAsync(pending.Token!.Value);
        Check(unknownKeep.Status==MonitorApplyStatus.RollbackPending && unknownKeep.Token==pending.Token &&
            !unknownKeep.CanConfirm && f.Writes.Count==1,"native pre-Set unreadable confirmation retains rollback token and does not persist");
        Check((await c.RevertAsync(pending.Token.Value)).Status==MonitorApplyStatus.Reverted && original.SameLayout(f.Current),
            "confirmation recovery restores original when pre-Set read stabilizes");

        f=new Fake(original){PartialWrite=true,UnreadableRecoveryPreflight=true};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        var unknownRecovery=await c.ApplyAsync(draft);
        Check(unknownRecovery.Status==MonitorApplyStatus.RollbackPending && unknownRecovery.Token.HasValue &&
            f.Writes.Count==1,"native pre-Set unreadable immediate recovery still arms rollback");
        Check((await c.RevertAsync(unknownRecovery.Token!.Value)).Status==MonitorApplyStatus.Reverted && original.SameLayout(f.Current),
            "immediate recovery retry restores exact original, never saves temporary configuration");

        f=new Fake(original){ChangeBeforePersist=true};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        Check((await c.ConfirmAsync(pending.Token!.Value)).Status==MonitorApplyStatus.ExternalChange && f.Writes.Count==1,
            "known external change before Keep is not persisted or overwritten");
        f=new Fake(original){RejectPersist=true};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
        Check((await c.ConfirmAsync(pending.Token!.Value)).Status==MonitorApplyStatus.ConfirmationFailed && original.SameLayout(f.Current) &&
            f.Writes.Count==3 && !f.Writes[2].Persist,"persistence failure is honest and restores original active (not claimed saved)");

        f=new Fake(original){RejectRollback=true};timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        pending=await c.ApplyAsync(draft);
                Check((await c.RevertAsync(pending.Token!.Value)).Status==MonitorApplyStatus.RollbackPending && f.Writes.Count==2,
            "rollback write failure never claims success and retains token");
        f.RejectRollback=false;
        Check((await c.RevertAsync(pending.Token.Value)).Status==MonitorApplyStatus.Reverted && original.SameLayout(f.Current),
            "rollback retry recovers once native write succeeds");
    }
}
