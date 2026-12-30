using System.Drawing;
using System.IO;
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
        Geometry();NativeProjection();NativeBasisGuard().GetAwaiter().GetResult();Transactions().GetAwaiter().GetResult();ShutdownLifecycle().GetAwaiter().GetResult();
        MonitorProfileCheck.Run();MonitorProfileStoreCheck.Run();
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

    // Real pure native snapshots with the SAME public geometry/signal/IDs but
    // two raw source-axis conventions; never query the host or call Set.
    static (MonitorTopology Desktop,MonitorTopology Native,Native.Names[] Names) BasisFixture()
    {
        var (paths,modes,gdi,names)=Fixture();
        var desktop=Native.Materialize(paths,modes,gdi,names);
        modes[2].Source.Width=1920;modes[2].Source.Height=1080;
        modes[4].Desktop.Size=new(){X=1920,Y=1080};
        modes[4].Desktop.Region=modes[4].Desktop.Clip=new(){Right=1920,Bottom=1080};
        return (desktop,Native.Materialize(paths,modes,gdi,names),names);
    }
    static MonitorTopology Project(MonitorTopology desired,Native.Names[] names,bool retainHints=true)
    {
        var (paths,modes)=Native.BuildArrays(desired);
        var hints=retainHints?((Native.NativeState)desired.NativeState!).Entries.Where(e=>e.NativeAxes.HasValue)
            .ToDictionary(e=>e.Id,e=>e.NativeAxes!.Value):null;
        return Native.Materialize(paths,modes,desired.Tiles.Select(t=>new Display(t.DeviceName!,t.Bounds,t.Primary)).ToArray(),names,hints);
    }
    static bool BasisUnavailable(MonitorTopology expected,MonitorTopology desired,MonitorTopology current)
    {
        try{Native.RequireExpected(expected,desired,current);Native.RequireNativeBasis(expected,desired,current);return false;}
        catch(MonitorTopologyUnavailableException){return true;}
    }
    sealed class BasisFake(MonitorTopology initial,Native.Names[] names):IMonitorLayoutAdapter
    {
        internal MonitorTopology Current=initial;
        internal readonly List<(MonitorTopology State,bool Persist)> Writes=[];
        internal Action? AfterValidate;
        public MonitorTopology Read()=>Current;
        void Guard(MonitorTopology expected,MonitorTopology desired)
        {
            Native.RequireExpected(expected,desired,Current);Native.RequireNativeBasis(expected,desired,Current);
        }
        public void Validate(MonitorTopology expected,MonitorTopology desired)
        {
            Guard(expected,desired);_=Native.BuildArrays(desired);
            var change=AfterValidate;AfterValidate=null;change?.Invoke();
        }
        public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist)
        {
            Guard(expected,desired);var projected=Project(desired,names);
            Writes.Add((desired,persist));Current=projected;
        }
    }
    static async Task NativeBasisGuard()
    {
        var (desktop,native,names)=BasisFixture();
        Check(desktop.Editable&&native.Editable&&desktop.SameLayout(native)&&desktop.SameTargets(native),"same oriented geometry does not identify raw source-axis basis");
        var desktopDraft=new MonitorLayoutDraft(desktop).Rotate(desktop.Tiles[1].Id);
        var nativeDraft=new MonitorLayoutDraft(native).Rotate(native.Tiles[1].Id);
        Check(!BasisUnavailable(desktop,desktopDraft.Preview,desktop)&&!BasisUnavailable(native,nativeDraft.Preview,native),"both exact stable axis conventions pass new native boundary guard");
        Check(BasisUnavailable(desktop,desktopDraft.Preview,native)&&BasisUnavailable(native,nativeDraft.Preview,desktop),"same public portrait geometry with changed raw source dimensions is unavailable before native writes");
        Check(BasisUnavailable(native,desktop,native)&&BasisUnavailable(desktop,native,desktop),"known conflicting saved raw cookie cannot be replayed as original on same physical targets");
        var appliedDesktop=Project(desktopDraft.Preview,names);
        var appliedNative=Project(nativeDraft.Preview,names);
        Check(appliedDesktop.SameLayout(appliedNative)&&appliedDesktop.Tiles[1].CanRotate&&appliedNative.Tiles[1].CanRotate,"landscape raw dimensions can match despite proven opposite in-memory basis");
        Check(BasisUnavailable(appliedDesktop,appliedDesktop,appliedNative),"same raw landscape size still detects contradictory known axis hint before Keep");
        Check(BasisUnavailable(appliedNative,desktop,appliedNative),"rollback original portrait cookie blocked by known opposite live axis convention");
        var unknown=Project(desktopDraft.Preview,names,retainHints:false);
        Check(unknown.SameLayout(appliedDesktop)&&!unknown.Tiles[1].CanRotate&&BasisUnavailable(appliedDesktop,desktop,unknown),"loss of known live axes blocks rotation/rollback instead of guessing");
        Check(BasisUnavailable(appliedDesktop,appliedNative,unknown),"loss of live hint does not reconcile two contradictory captured snapshots");
        var move=new MonitorLayoutDraft(unknown).Move(unknown.Tiles[1].Id,-1900,0);
        Check(move.Dirty&&!BasisUnavailable(unknown,move.Preview,unknown)&&!BasisUnavailable(unknown,unknown,unknown),"unchanged unknown axes still allow pure move/reapply at same orientation");
        Check(BasisUnavailable(desktop,desktop,new MonitorTopology(desktop.Tiles)),"missing native cookie rejected; no raw reconstruction from public geometry");

        var raw=(Native.NativeState)desktop.NativeState!;
        var badCookie=new MonitorTopology(desktop.Tiles,true,null,raw with {Entries=[raw.Entries[0],raw.Entries[0]]});
        Check(BasisUnavailable(desktop,desktop,badCookie),"ambiguous raw cookie entries are unavailable rather than a generic native write failure");
        var fake=new BasisFake(desktop,names);
        fake.AfterValidate=()=>fake.Current=native;
        var controller=new MonitorLayoutController(fake);
        var rejected=await controller.ApplyAsync(desktopDraft);
        Check(rejected.Status==MonitorApplyStatus.Rejected&&fake.Writes.Count==0&&native.SameLayout(fake.Current),"basis changes between validation and Apply cause zero fake native writes");

        var timer=new ManualTimeout();fake=new(desktop,names);controller=new(fake,wait:timer.Wait);
        var pending=await controller.ApplyAsync(desktopDraft);
        Check(pending.CanConfirm&&fake.Writes.Count==1&&!fake.Writes[0].Persist&&appliedDesktop.SameLayout(fake.Current),"known stable basis temporary Apply remains possible");
        fake.AfterValidate=()=>fake.Current=appliedNative;
        var keep=await controller.ConfirmAsync(pending.Token!.Value);
        Check(keep.Status==MonitorApplyStatus.RollbackPending&&keep.Token==pending.Token&&!keep.CanConfirm&&fake.Writes.Count==1,"basis switch after Keep validation prevents persistence and retains rollback token");
        var inconsistent=await controller.RevertAsync(pending.Token.Value);
        Check(inconsistent.Status==MonitorApplyStatus.RollbackPending&&inconsistent.Token==pending.Token&&fake.Writes.Count==1,"unsafe old rollback cookie retained but never written while basis conflicts");
        fake.Current=appliedDesktop;
        Check((await controller.RevertAsync(pending.Token.Value)).Status==MonitorApplyStatus.Reverted&&desktop.SameLayout(fake.Current)&&fake.Writes.Count==2&&fake.Writes.All(w=>!w.Persist),"restored compatible basis permits exact original rollback, no persistence");

        timer=new();fake=new(desktop,names);controller=new(fake,wait:timer.Wait);
        pending=await controller.ApplyAsync(desktopDraft);fake.Current=appliedNative;
        var exit=await controller.BeginShutdownAsync();
        Check(exit.Lease==null&&exit.HadPending&&exit.Result.Pending&&exit.Result.Token==pending.Token&&fake.Writes.Count==1&&!controller.ShutdownInProgress,
            "ordinary quit/update blocked on incompatible rollback basis, token retained and retry admission reopens");
        timer.Fire.TrySetResult();
        for(int i=0;i<250&&controller.LastResult.Status!=MonitorApplyStatus.RollbackFailed;i++)await Task.Delay(20);
        Check(controller.LastResult.Status==MonitorApplyStatus.RollbackFailed&&controller.LastResult.Token==pending.Token&&fake.Writes.Count==1,
            "timeout retries on conflicting basis never write and retain original/token for manual retry");
        fake.Current=appliedDesktop;
        Check((await controller.RevertAsync(pending.Token!.Value)).Status==MonitorApplyStatus.Reverted&&fake.Writes.Count==2&&desktop.SameLayout(fake.Current),"manual retry after timeout restores exact layout when observed axes stable");
    }

    sealed class Fake(MonitorTopology initial):IMonitorLayoutAdapter
    {
        internal MonitorTopology Current=initial;
        internal readonly List<(MonitorTopology State,bool Persist)> Writes=[];
        internal int Validations, Reads;
        internal Action? BeforeNativeWrite, BeforeValidate;
        internal bool RejectValidate,RejectWrite,PartialWrite,RejectPersist,WrongTargetAfterWrite,RejectRollback,ChangeAfterValidate;
        internal int UnreadableReads,TransientAfterApply,TransientAfterRollback;
        internal bool UnreadablePersistPreflight,UnreadableRecoveryPreflight,ChangeBeforePersist;
        public MonitorTopology Read(){Reads++;return UnreadableReads-->0?new MonitorTopology(Current.Tiles,false,"fixture transition"):Current;}
        void Expect(MonitorTopology expected)
        {if(!expected.SameLayout(Current))throw new MonitorTopologyChangedException("fixture changed");}
        public void Validate(MonitorTopology expected,MonitorTopology desired)
        {
            Validations++;Expect(expected);BeforeValidate?.Invoke();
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
            BeforeNativeWrite?.Invoke();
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

    static async Task ShutdownLifecycle()
    {
        var original=Original();var draft=Rotated();var f=new Fake(original);var timer=new ManualTimeout();
        var c=new MonitorLayoutController(f,wait:timer.Wait);
        var voice=new WinNotch.Voice.DictationSession();
        var coordinator=new WinNotch.ShutdownCoordinator(c,voice.BlockNewStarts);

        var settling=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settlingEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prepare=coordinator.PrepareAsync(()=>{settlingEntered.TrySetResult();return settling.Task;},attempt=>attempt.Lease!=null);
        await settlingEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(coordinator.InProgress && c.ShutdownInProgress && f.Reads==0 && f.Validations==0 && f.Writes.Count==0,
            "no pending exit holds admission without querying native displays");
        Check(voice.Begin()==null,"normal shutdown blocks new dictation reservation while awaiting settlement");
        Check(await coordinator.PrepareAsync(()=>Task.FromResult(true),_=>true)==null &&
            (await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Busy &&
            (await c.ConfirmAsync(Guid.NewGuid())).Status==MonitorApplyStatus.Busy,
            "concurrent quit, new Apply and Keep refused while awaiting recording decision");
        settling.SetResult(false);
        Check(await prepare==null && !coordinator.InProgress && !c.ShutdownInProgress,
            "declined recording/dictation exit releases both admission gates");
        var voiceToken=voice.Begin();
        Check(voiceToken.HasValue,"declined exit reopens dictation reservation");
        using(var blocker=voice.BlockNewStarts())
        {
            await voice.CancelAfter(voiceToken!.Value,Task.CompletedTask);
            Check(voice.Current.State==WinNotch.Voice.DictationSession.Phase.Idle && voice.Begin()==null,
                "active dictation can cancel under gate, no new capture allowed");
        }
        voiceToken=voice.Begin();Check(voiceToken.HasValue,"released dictation gate allows new capture");
        voice.Cancel(voiceToken!.Value);

        // A real in-flight fake native Apply cannot be abandoned. Exit queues
        // behind it and must restore its eventual temporary state first.
        using(var release=new ManualResetEventSlim(false))
        {
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.BeforeNativeWrite=()=>{if(f.Writes.Count==0){entered.TrySetResult();if(!release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException("fixture");}};
            var applying=c.ApplyAsync(draft);
            Task<MonitorShutdownAttempt>? shutting=null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                shutting=c.BeginShutdownAsync();
                Check(c.ShutdownInProgress && !shutting.IsCompleted && (await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Busy,
                    "shutdown synchronously closes admission and waits for in-flight native Apply");
            }
            finally{release.Set();}
            var pending=await applying;
            var attempt=await shutting!;
            using var lease=attempt.Lease;
            Check(pending.Pending && attempt.HadPending && lease!=null && attempt.Result.Status==MonitorApplyStatus.Reverted &&
                original.SameLayout(f.Current) && f.Writes.Count==2 && f.Writes.All(w=>!w.Persist),
                "in-flight temporary Apply drains and is restored before shutdown lease");
            Check((await c.ConfirmAsync(pending.Token!.Value)).Status==MonitorApplyStatus.Busy &&
                (await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Busy && f.Writes.Count==2,
                "lease prevents Apply and Keep between rollback and actual process exit");
        }
        Check(!c.ShutdownInProgress,"aborting shutdown lease reopens admission");

        // Keep was clicked before quit, but is waiting in validation rather
        // than already inside the final native save. It must not persist.
        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);
        var toKeep=await c.ApplyAsync(draft);
        using(var release=new ManualResetEventSlim(false))
        {
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.BeforeValidate=()=>{if(f.Validations==2){entered.TrySetResult();if(!release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException("fixture");}};
            var keep=c.ConfirmAsync(toKeep.Token!.Value);
            Task<MonitorShutdownAttempt>? gate=null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                gate=c.BeginShutdownAsync();
                Check((await c.ConfirmAsync(toKeep.Token.Value)).Status==MonitorApplyStatus.Busy,
                    "new Keep refused while earlier validation drains");
            }
            finally{release.Set();}
            var result=await keep;var attempt=await gate!;
            using var lease=attempt.Lease;
            Check(result.Status==MonitorApplyStatus.Busy && lease!=null && attempt.Result.Status==MonitorApplyStatus.Reverted &&
                f.Writes.Count==2 && f.Writes.All(w=>!w.Persist) && original.SameLayout(f.Current),
                "Keep not yet entered native persist yields to shutdown rollback");
        }

        // Failed rollback forbids normal shutdown but keeps token and allows
        // the existing retry flow after releasing the aborted admission gate.
        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);coordinator=new(c);
        var active=await c.ApplyAsync(draft);f.RejectRollback=true;
        bool calledRecording=false,shownPending=false;
        var refused=await coordinator.PrepareAsync(()=>{calledRecording=true;return Task.FromResult(true);},attempt=>
        {shownPending=attempt.Result.Pending && attempt.HadPending;return true;});
        Check(refused==null && shownPending && !calledRecording && !c.ShutdownInProgress && !coordinator.InProgress &&
            c.LastResult.Pending && c.LastResult.Token==active.Token && !c.LastResult.CanConfirm,
            "rollback write failure refuses quit/update, retains Retry and never stops recording for failed exit");
        f.RejectRollback=false;
        using(var permit=await coordinator.PrepareAsync(()=>Task.FromResult(true),attempt=>attempt.Lease!=null))
        {
            Check(permit!=null && original.SameLayout(f.Current) && c.ShutdownInProgress,
                "subsequent normal exit retries rollback and obtains permit");
        }
        Check(!c.ShutdownInProgress && !coordinator.InProgress,"uncommitted permit restores both gates after updater launch failure");

        // Known external reconfiguration is never written over, even on exit.
        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);coordinator=new(c);
        active=await c.ApplyAsync(draft);f.Current=MoveExternally(f.Current);
        bool warned=false;calledRecording=false;
        refused=await coordinator.PrepareAsync(()=>{calledRecording=true;return Task.FromResult(true);},attempt=>
        {warned=attempt.HadPending && attempt.Result.Status==MonitorApplyStatus.ExternalChange;return false;});
        Check(refused==null && warned && !calledRecording && f.Writes.Count==1 && !c.ShutdownInProgress &&
            !c.LastResult.Pending,"known externally changed layout gives warning, no blind rollback or forced exit");

        // A native write failure after attempting persistence may have changed
        // the Windows display database. Retain the structured warning across
        // ordinary rejected/no-op previews; never claim database restoration.
        f=new Fake(original);timer=new ManualTimeout();c=new(f,wait:timer.Wait);coordinator=new(c);
        active=await c.ApplyAsync(draft);f.RejectPersist=true;
        var uncertain=await c.ConfirmAsync(active.Token!.Value);
        Check(uncertain.Status==MonitorApplyStatus.ConfirmationFailed && uncertain.PersistenceUncertain &&
            original.SameLayout(f.Current),"failed native persist restores active layout but reports database uncertainty");
        Check((await c.ApplyAsync(new MonitorLayoutDraft(original))).PersistenceUncertain,
            "unchanged preview does not erase database uncertainty");
        warned=false;
        refused=await coordinator.PrepareAsync(()=>Task.FromResult(true),attempt=>
        {warned=attempt.Result.PersistenceUncertain;return false;});
        Check(refused==null && warned && !c.ShutdownInProgress,
            "uncertain persistence is disclosed before a normal exit even without active pending state");
        f.RejectPersist=false;active=await c.ApplyAsync(draft);
        Check((await c.ConfirmAsync(active.Token!.Value)).Status==MonitorApplyStatus.Confirmed &&
            !c.LastResult.PersistenceUncertain,"successful verified Keep clears old persistence warning");

        // A failed updater process start (or an exception in any later step)
        // disposes a permit and releases admission. No real process launches.
        f=new Fake(original);c=new(f);voice=new();coordinator=new(c,voice.BlockNewStarts);
        try
        {
            using var permit=await coordinator.PrepareAsync(()=>Task.FromResult(true),_=>true);
            Check(permit!=null && c.ShutdownInProgress && coordinator.InProgress,"normal exit permit guards actual handoff");
            throw new IOException("synthetic updater launch failure");
        }
        catch(IOException){}
        Check(!c.ShutdownInProgress && !coordinator.InProgress && f.Reads==0,
            "updater launch exception releases both gates without display discovery");
        voiceToken=voice.Begin();Check(voiceToken.HasValue,"updater launch failure reopens dictation admission");
        voice.Cancel(voiceToken!.Value);
        bool settleFailed=false;
        try{await coordinator.PrepareAsync(()=>Task.FromException<bool>(new IOException("fixture save")),_=>true);}
        catch(IOException){settleFailed=true;}
        Check(settleFailed && !c.ShutdownInProgress && !coordinator.InProgress,"recording save exception releases both gates");
        using(var permit=await coordinator.PrepareAsync(()=>Task.FromResult(true),_=>true))
        {
            Check(permit!=null,"successful normal shutdown receives permit");
            permit!.Commit();
        }
        Check(c.ShutdownInProgress && coordinator.InProgress &&
            (await c.ApplyAsync(draft)).Status==MonitorApplyStatus.Busy && f.Writes.Count==0,
            "committed shutdown cannot reopen admission before process exit");
        Check(voice.Begin()==null,"committed process exit refuses new dictation reservation");
    }
}
