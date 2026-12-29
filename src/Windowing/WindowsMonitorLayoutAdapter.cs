using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using Point=System.Drawing.Point;
using Size=System.Drawing.Size;
using System.Linq;
using System.Runtime.InteropServices;

namespace WinNotch.Windowing;

// CCD structures and flags follow wingdi.h / QueryDisplayConfig.
// Source surfaces can use desktop or native axes; infer from actual portrait geometry, never guess.
// A fully supplied path retains the target signal and refresh, including
// Windows 11 dynamic refresh. No SDC_ALLOW_CHANGES or mode-index invalidation.
internal sealed class WindowsMonitorLayoutAdapter : IMonitorLayoutAdapter
{
    const uint Active=0x2,QueryVirtual=0x10,QueryRefresh=0x40;
    const uint Supplied=0x20,ValidateFlag=0x40,ApplyFlag=0x80,SaveFlag=0x200,
        SetVirtual=0x8000,SetRefresh=0x20000;
    const uint ActivePath=1,VirtualPath=8;
    const uint QueryFlags=Active|QueryVirtual|QueryRefresh;
    const uint SetFlags=Supplied|SetVirtual|SetRefresh;
    const uint SourceType=1,TargetType=2,DesktopType=3;

    [StructLayout(LayoutKind.Sequential)] internal struct Luid
    {
        public uint Low;public int High;
        internal readonly long Value=>((long)High<<32)|Low;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Rational
    {public uint Numerator,Denominator;}
    [StructLayout(LayoutKind.Sequential)] internal struct Region
    {public uint Width,Height;}
    [StructLayout(LayoutKind.Sequential)] internal struct SourceInfo
    {public Luid Adapter;public uint Id,Index,Status;}
    [StructLayout(LayoutKind.Sequential)] internal struct TargetInfo
    {
        public Luid Adapter;public uint Id,Index;public int Technology,Rotation,Scaling;
        public Rational Refresh;public int Scanline,Available;public uint Status;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct PathInfo
    {
        public SourceInfo Source;public TargetInfo Target;public uint Flags;
        internal readonly bool Virtual=>(Flags&VirtualPath)!=0;
        internal readonly uint SourceIndex=>Virtual?Source.Index>>16:Source.Index;
        internal readonly uint TargetIndex=>Virtual?Target.Index>>16:Target.Index;
        internal readonly uint DesktopIndex=>Virtual?Target.Index&0xffff:uint.MaxValue;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct PointL
    {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] internal struct RectL
    {
        public int Left,Top,Right,Bottom;
        internal readonly bool Full(uint w,uint h)=>Left==0 && Top==0 && Right==w && Bottom==h;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct SourceMode
    {public uint Width,Height,PixelFormat;public PointL Position;}
    [StructLayout(LayoutKind.Sequential)] internal struct Signal
    {
        public ulong PixelRate;public Rational HSync,VSync;public Region Active,Total;
        public uint Additional;public int Scanline;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct DesktopImage
    {
        public PointL Size;public RectL Region,Clip;
        internal readonly bool Full(SourceMode source)=>Size.X==source.Width && Size.Y==source.Height &&
            Region.Full(source.Width,source.Height) && Clip.Full(source.Width,source.Height);
    }
    [StructLayout(LayoutKind.Explicit,Size=64)] internal struct ModeInfo
    {
        [FieldOffset(0)]public uint Type;
        [FieldOffset(4)]public uint Id;
        [FieldOffset(8)]public Luid Adapter;
        [FieldOffset(16)]public SourceMode Source;
        [FieldOffset(16)]public Signal Target;
        [FieldOffset(16)]public DesktopImage Desktop;
    }
    [StructLayout(LayoutKind.Sequential)] struct Header
    {public uint Type,Size;public Luid Adapter;public uint Id;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct SourceName
    {
        public Header Head;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct TargetName
    {
        public Header Head;public uint Flags;public int Technology;
        public ushort Manufacturer,Product;public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string Friendly;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string DevicePath;
    }
    internal sealed record Names(string Gdi,string Friendly,string DevicePath);
    internal sealed record Entry(MonitorId Id,int Path,int Source,int Target,int Desktop,Rectangle Bounds,bool? NativeAxes,MonitorRotation Rotation);
    internal sealed record NativeState(PathInfo[] Paths,ModeInfo[] Modes,Entry[] Entries);
    readonly Dictionary<MonitorId,bool> axisHints=new();
    MonitorTopology? lastDiscovery;

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags,ref uint n,[Out] PathInfo[] paths,
        ref uint m,[Out] ModeInfo[] modes,nint topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint n,[In] PathInfo[] paths,uint m,[In] ModeInfo[] modes,uint flags);
    [DllImport("user32.dll",EntryPoint="DisplayConfigGetDeviceInfo")] static extern int SourceDeviceInfo(ref SourceName name);
    [DllImport("user32.dll",EntryPoint="DisplayConfigGetDeviceInfo")] static extern int TargetDeviceInfo(ref TargetName name);

    internal static bool AbiValid=>Marshal.SizeOf<Luid>()==8 && Marshal.SizeOf<SourceInfo>()==20 &&
        Marshal.SizeOf<TargetInfo>()==48 && Marshal.SizeOf<PathInfo>()==72 && Marshal.SizeOf<SourceMode>()==20 &&
        Marshal.SizeOf<Signal>()==48 && Marshal.SizeOf<DesktopImage>()==40 && Marshal.SizeOf<ModeInfo>()==64 &&
        Marshal.SizeOf<Header>()==20 && Marshal.SizeOf<SourceName>()==84 && Marshal.SizeOf<TargetName>()==420;

    static void Check(int result){if(result!=0)throw new Win32Exception(result);}

    static (PathInfo[],ModeInfo[]) Query()
    {
        if(!AbiValid)throw new InvalidOperationException("Unsupported native display structure layout.");
        for(int attempt=0;attempt<4;attempt++)
        {
            Check(GetDisplayConfigBufferSizes(QueryFlags,out var n,out var m));
            if(n is <1 or >64 || m is <1 or >256)throw new InvalidOperationException("Unsupported active display topology.");
            var paths=new PathInfo[n];var modes=new ModeInfo[m];
            int error=QueryDisplayConfig(QueryFlags,ref n,paths,ref m,modes,0);
            if(error==122)continue; // hot-plug changed required buffer size
            Check(error);
            if(n>paths.Length || m>modes.Length)throw new InvalidOperationException("Invalid display buffer length.");
            return (paths[..(int)n],modes[..(int)m]);
        }
        throw new InvalidOperationException("Displays are changing; try again.");
    }

    static Names GetNames(PathInfo path)
    {
        var source=new SourceName {Head=new Header {Type=1,Size=(uint)Marshal.SizeOf<SourceName>(),
            Adapter=path.Source.Adapter,Id=path.Source.Id}};
        var target=new TargetName {Head=new Header {Type=2,Size=(uint)Marshal.SizeOf<TargetName>(),
            Adapter=path.Target.Adapter,Id=path.Target.Id}};
        Check(SourceDeviceInfo(ref source));Check(TargetDeviceInfo(ref target));
        return new(source.Name??"",target.Friendly??"",target.DevicePath??"");
    }

    // Identity-only active paths for brightness routing. Do not construct a
    // layout draft, infer axis conventions, or call any SetDisplayConfig path.
    // Keep unavailable/blank and duplicate paths as evidence of ambiguity.
    internal static IReadOnlyList<BrightnessPath> ReadActiveIdentities()
    {
        var (paths,_)=Query();
        return paths.Select(path=>
        {
            var source=new SourceName{Head=new Header{Type=1,Size=(uint)Marshal.SizeOf<SourceName>(),
                Adapter=path.Source.Adapter,Id=path.Source.Id}};
            var target=new TargetName{Head=new Header{Type=2,Size=(uint)Marshal.SizeOf<TargetName>(),
                Adapter=path.Target.Adapter,Id=path.Target.Id}};
            bool sourceKnown=SourceDeviceInfo(ref source)==0,targetKnown=TargetDeviceInfo(ref target)==0;
            return ProjectBrightnessIdentity(path,sourceKnown?source.Name:null,targetKnown?target.DevicePath:null);
        }).ToArray();
    }

    internal static BrightnessPath ProjectBrightnessIdentity(PathInfo path,string? screen,string? devicePath)=>
        new(screen??"",new MonitorId(path.Source.Adapter.Value,path.Source.Id,path.Target.Adapter.Value,path.Target.Id,devicePath??""),
            !string.IsNullOrWhiteSpace(screen)&&!string.IsNullOrWhiteSpace(devicePath)&&(path.Flags&ActivePath)!=0&&path.Target.Available!=0);

    // Read-only driver convention diagnostic: geometry only, never IDs/names.
    internal static string[] GeometryDiagnostic()
    {
        var (paths,modes)=Query();var screens=Display.All();
        var rows=new List<string>();
        foreach(var path in paths)
        {
            if(!Index(path.SourceIndex,modes))continue;
            var raw=modes[path.SourceIndex].Source;
            var desktop=screens.FirstOrDefault(x=>string.Equals(x.DeviceName,GetNames(path).Gdi,StringComparison.OrdinalIgnoreCase));
            if(desktop==null)continue;
            string image="none";
            if(Index(path.DesktopIndex,modes))
            {
                var d=modes[path.DesktopIndex].Desktop;
                image=$"{d.Size.X}x{d.Size.Y}; region {d.Region.Left},{d.Region.Top},{d.Region.Right},{d.Region.Bottom}; clip {d.Clip.Left},{d.Clip.Top},{d.Clip.Right},{d.Clip.Bottom}";
            }
            rows.Add($"source {raw.Width}x{raw.Height} at {raw.Position.X},{raw.Position.Y}; rotation {(path.Target.Rotation-1)*90}°; GDI {desktop.Bounds.Width}x{desktop.Bounds.Height} at {desktop.Bounds.X},{desktop.Bounds.Y}; virtual {image}");
        }
        return rows.ToArray();
    }
    public MonitorTopology Read()
    {
        var gdi=Display.All();
        try
        {
            var (paths,modes)=Query();
            var names=paths.Select(GetNames).ToArray();
            // Re-read GDI after CCD discovery. A mismatch is read-only rather
            // than guessing about orientation, DPI virtualization or unplug.
            var screens=Display.All();
            lock(axisHints)
            {
                var current=Materialize(paths,modes,screens,names,axisHints);
                // Only retain directly observed evidence for the exact same
                // physical path set. A hot-plug invalidates old conventions.
                // A GDI-only fallback is an UNKNOWN state, not evidence of
                // different hardware. Retain the hint through a mode switch;
                // clear it only on a later identified change of physical IDs.
                if(current.NativeState is NativeState)
                {
                    if(lastDiscovery!=null && !lastDiscovery.SameTargets(current))
                    {axisHints.Clear();current=Materialize(paths,modes,screens,names);}
                    if(current.NativeState is NativeState state)
                    {
                        foreach(var entry in state.Entries)
                            if(entry.NativeAxes is bool nativeAxes)axisHints[entry.Id]=nativeAxes;
                        lastDiscovery=current;
                    }
                }
                return current;
            }
        }
        catch(Win32Exception ex){return Forget(gdi,ex.Message);}
        catch(InvalidOperationException ex){return Forget(gdi,ex.Message);}
        catch(UnauthorizedAccessException ex){return Forget(gdi,ex.Message);}
    }

    MonitorTopology Forget(IEnumerable<Display> gdi,string reason)
    {
        return ReadOnly(gdi,reason);
    }
    static MonitorTopology ReadOnly(IEnumerable<Display> gdi,string reason)=>new(
        gdi.Select((screen,index)=>new MonitorTile(new(0,(uint)index,0,(uint)index,screen.DeviceName),screen.DeviceName,
            screen.Bounds,null,screen.Primary,CanRotate:false)),false,reason);

    static bool ModeMatches(ModeInfo mode,uint type,Luid adapter,uint id)=>
        mode.Type==type && mode.Adapter.Value==adapter.Value && mode.Id==id;
    static bool Index(uint index,ModeInfo[] modes)=>index<(uint)modes.Length;

    // Pure materialization also used by synthetic ABI/geometry tests. Never
    // calls QueryDisplayConfig or SetDisplayConfig itself.
    internal static MonitorTopology Materialize(PathInfo[] paths,ModeInfo[] modes,
        IReadOnlyList<Display> gdi,IReadOnlyList<Names> names,IReadOnlyDictionary<MonitorId,bool>? axisHints=null)
    {
        MonitorTopology Fail(string why)=>ReadOnly(gdi,why);
        if(paths.Length!=names.Count || paths.Length!=gdi.Count || paths.Length==0)
            return Fail("Display paths are cloned, unavailable or changed.");
        var tiles=new List<MonitorTile>();
        var entries=new List<Entry>();
        string? reason=null;
        for(int i=0;i<paths.Length;i++)
        {
            var path=paths[i];var name=names[i];
            var desktop=gdi.FirstOrDefault(d=>string.Equals(d.DeviceName,name.Gdi,StringComparison.OrdinalIgnoreCase));
            if((path.Flags&ActivePath)==0 || path.Target.Available==0 || desktop==null ||
                !Index(path.SourceIndex,modes) || !Index(path.TargetIndex,modes) ||
                path.Target.Rotation is <1 or >4)
                return Fail("Display path or orientation is unavailable.");
            int si=(int)path.SourceIndex,ti=(int)path.TargetIndex,di=-1;
            var source=modes[si];var target=modes[ti];
            if(!ModeMatches(source,SourceType,path.Source.Adapter,path.Source.Id) ||
                !ModeMatches(target,TargetType,path.Target.Adapter,path.Target.Id))
                return Fail("Display mode indexes do not match the current path.");
            var sm=source.Source;
            if(sm.Width is <1 or >MonitorLayout.SizeLimit || sm.Height is <1 or >MonitorLayout.SizeLimit ||
                target.Target.Active.Width==0 || target.Target.Active.Height==0)
                return Fail("Source or target display dimensions unavailable.");
            // Position is in desktop coordinates; source dimensions may either
            // already be oriented or remain in native panel axes (as seen on
            // AMD virtual paths). Use GDI as the truth, not rotation alone.
            var bounds=desktop.Bounds;
            bool odd=path.Target.Rotation%2==0;
            bool direct=sm.Width==bounds.Width && sm.Height==bounds.Height;
            bool swapped=odd && sm.Width==bounds.Height && sm.Height==bounds.Width;
            if((!direct && !swapped) || sm.Position.X!=bounds.X || sm.Position.Y!=bounds.Y ||
                desktop.Primary!=(bounds.Location==Point.Empty))
                return Fail("Desktop coordinates and native source mode disagree.");
            var id=new MonitorId(path.Source.Adapter.Value,path.Source.Id,path.Target.Adapter.Value,path.Target.Id,
                name.DevicePath.ToUpperInvariant());
            // Only a non-square odd rotation actually identifies the axis
            // convention. Remember that exact target for the return rotation.
            bool? nativeAxes=odd && direct!=swapped?swapped:
                axisHints!=null && axisHints.TryGetValue(id,out bool known)?known:null;
            if(odd && nativeAxes is bool axes && (axes?!swapped:!direct))
                return Fail("Display source axis convention changed.");
            var rotation=(MonitorRotation)((path.Target.Rotation-1)*90);
            if(path.Virtual)
            {
                if(!Index(path.DesktopIndex,modes))reason="Virtual desktop image is unavailable.";
                else
                {
                    di=(int)path.DesktopIndex;
                    if(modes[di].Type!=DesktopType || !modes[di].Desktop.Full(sm))
                        reason="Custom virtual desktop scaling or cropping is read-only.";
                }
            }
            if(string.IsNullOrWhiteSpace(name.DevicePath))reason="Physical display identity unavailable.";
            tiles.Add(new(id,string.IsNullOrWhiteSpace(name.Friendly)?name.Gdi:name.Friendly,bounds,
                rotation,desktop.Primary,Stamp(path,source,target),DeviceName:name.Gdi,CanRotate:nativeAxes.HasValue));
            entries.Add(new(id,i,si,ti,di,bounds,nativeAxes,rotation));
        }
        if(entries.Select(e=>e.Source).Distinct().Count()!=entries.Count ||
            entries.Select(e=>e.Target).Distinct().Count()!=entries.Count ||
            entries.Where(e=>e.Desktop>=0).Select(e=>e.Desktop).Distinct().Count()!=entries.Count(e=>e.Desktop>=0))
            reason="Shared or cloned native display surfaces cannot be edited.";
        return new MonitorTopology(tiles,reason==null,reason,new NativeState(paths.ToArray(),modes.ToArray(),entries.ToArray()));
    }

    // Only orientation and source placement/dimensions may change. Target
    // signal, pixel format and boost/refresh/scaling are compared verbatim.
    static string Stamp(PathInfo p,ModeInfo s,ModeInfo t)
    {
        var a=t.Target;
        return FormattableString.Invariant($"{s.Source.PixelFormat}:{p.Target.Technology}:{p.Target.Scaling}:{p.Target.Refresh.Numerator}/{p.Target.Refresh.Denominator}:{p.Target.Scanline}:{p.Flags&0x18}:{a.PixelRate}:{a.HSync.Numerator}/{a.HSync.Denominator}:{a.VSync.Numerator}/{a.VSync.Denominator}:{a.Active.Width}x{a.Active.Height}:{a.Total.Width}x{a.Total.Height}:{a.Additional}:{a.Scanline}");
    }

    // Build pure candidate arrays from the ORIGINAL fully-specified mode
    // snapshot. Keep target mode indices and signal fields; no best-mode logic.
    internal static (PathInfo[] Paths,ModeInfo[] Modes) BuildArrays(MonitorTopology desired)
    {
        if(!desired.Editable || desired.NativeState is not NativeState native)
            throw new InvalidOperationException("No editable native display snapshot.");
        var paths=native.Paths.ToArray();var modes=native.Modes.ToArray();
        var tiles=desired.Tiles.ToDictionary(t=>t.Id);
        if(tiles.Count!=native.Entries.Length)throw new InvalidOperationException("Display target set changed.");
        foreach(var entry in native.Entries)
        {
            if(!tiles.TryGetValue(entry.Id,out var tile) || tile.Rotation is not { } rotation)
                throw new InvalidOperationException("Display target or orientation missing.");
            ref var path=ref paths[entry.Path];
            ref var source=ref modes[entry.Source].Source;
            bool swapped=(path.Target.Rotation%2==0)!=((int)rotation/90%2!=0);
            if(tile.ModeStamp!=Stamp(path,modes[entry.Source],modes[entry.Target]) ||
                tile.Bounds.Size!=(swapped?new Size(entry.Bounds.Height,entry.Bounds.Width):entry.Bounds.Size) ||
                (entry.Rotation!=rotation && entry.NativeAxes==null))
                throw new InvalidOperationException("Display candidate changed a non-layout mode or has unknown rotation axes.");
            path.Target.Rotation=(int)rotation/90+1;
            source.Position=new PointL {X=tile.Bounds.X,Y=tile.Bounds.Y};
            if(swapped && entry.NativeAxes==false)(source.Width,source.Height)=(source.Height,source.Width);
            if(entry.Desktop>=0)
            {
                // In native-axis modes the raw virtual image stays native size.
                // In desktop-axis modes its fully specified surface rotates too.
                ref var image=ref modes[entry.Desktop].Desktop;
                image.Size=new PointL {X=(int)source.Width,Y=(int)source.Height};
                image.Region=image.Clip=new RectL {Right=(int)source.Width,Bottom=(int)source.Height};
            }
        }
        return (paths,modes);
    }

    // Pure guard shared with synthetic tests. A transient read-only fallback
    // has no reliable native IDs/geometry and must not clear rollback state.
    internal static void RequireExpected(MonitorTopology expected,MonitorTopology desired,MonitorTopology current)
    {
        if(!current.Editable)
            throw new MonitorTopologyUnavailableException("Display state is temporarily unavailable; no native write performed.");
        if(!expected.SameLayout(current) || !current.SameTargets(desired))
            throw new MonitorTopologyChangedException("Display topology or configuration changed; refresh the preview.");
    }

    // SameLayout intentionally describes the oriented desktop and target
    // signal, not how the driver represents a raw source/virtual-image axis.
    // Two snapshots can have identical public geometry yet opposite raw-axis
    // conventions. Never feed an old raw cookie to SetDisplayConfig after
    // such a change, and do not guess/rebase a desired or rollback snapshot.
    // Treat disagreement as unavailable, not a proof of different hardware,
    // so the controller retains an existing rollback token for later retry.
    internal static void RequireNativeBasis(MonitorTopology expected,MonitorTopology desired,MonitorTopology current)
    {
        static MonitorTopologyUnavailableException Unavailable()=>new("Native display axis convention is unavailable or changed; no native write performed.");
        static bool Contradicts(bool? a,bool? b)=>a.HasValue&&b.HasValue&&a.Value!=b.Value;
        if(expected.NativeState is not NativeState before||desired.NativeState is not NativeState target||
            current.NativeState is not NativeState live)throw Unavailable();
        static Dictionary<MonitorId,Entry> Entries(NativeState state,int count)
        {
            if(state.Entries.Length!=count||state.Entries.Select(e=>e.Id).Distinct().Count()!=count)throw Unavailable();
            return state.Entries.ToDictionary(e=>e.Id);
        }
        var expectedEntries=Entries(before,expected.Tiles.Count);
        var desiredEntries=Entries(target,desired.Tiles.Count);
        var liveEntries=Entries(live,current.Tiles.Count);
        var desiredTiles=desired.Tiles.ToDictionary(t=>t.Id);
        foreach(var tile in current.Tiles)
        {
            if(!expectedEntries.TryGetValue(tile.Id,out var prior)||!liveEntries.TryGetValue(tile.Id,out var now)||
                !desiredEntries.TryGetValue(tile.Id,out var saved)||!desiredTiles.TryGetValue(tile.Id,out var requested)||
                prior.Bounds!=tile.Bounds||now.Bounds!=tile.Bounds||prior.Rotation!=tile.Rotation||now.Rotation!=tile.Rotation||
                !Index((uint)prior.Source,before.Modes)||!Index((uint)now.Source,live.Modes)||!Index((uint)saved.Source,target.Modes))throw Unavailable();
            var a=before.Modes[prior.Source].Source;var b=live.Modes[now.Source].Source;
            if(a.Width!=b.Width||a.Height!=b.Height||(prior.Desktop>=0)!=(now.Desktop>=0)||
                Contradicts(prior.NativeAxes,now.NativeAxes)||Contradicts(now.NativeAxes,saved.NativeAxes)||
                Contradicts(prior.NativeAxes,saved.NativeAxes))throw Unavailable();
            // A plain move/reapply at the same orientation does not need a
            // non-square portrait inference. Any rotation, including use of
            // the saved cookie to project a target, must still have known
            // compatible axes in all snapshots at the native call boundary.
            if((now.Rotation!=requested.Rotation||saved.Rotation!=requested.Rotation)&&
                (!prior.NativeAxes.HasValue||!now.NativeAxes.HasValue||!saved.NativeAxes.HasValue))throw Unavailable();
        }
    }

    void Set(MonitorTopology expected,MonitorTopology desired,uint operation)
    {
        var current=Read();
        RequireExpected(expected,desired,current);
        RequireNativeBasis(expected,desired,current);
        var (paths,modes)=BuildArrays(desired);
        // No real native mutation occurs on ValidateFlag. No fallback that
        // changes resolution, Hz, scaling, topology or selects another mode.
        Check(SetDisplayConfig((uint)paths.Length,paths,(uint)modes.Length,modes,SetFlags|operation));
    }
    public void Validate(MonitorTopology expected,MonitorTopology desired)=>Set(expected,desired,ValidateFlag);
    public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist)=>
        Set(expected,desired,ApplyFlag|(persist?SaveFlag:0));
}
