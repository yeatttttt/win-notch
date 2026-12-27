using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Drawing;

namespace WinNotch.Windowing;

internal sealed record Display(string DeviceName, Rectangle Bounds, bool Primary)
{
    internal Rectangle WorkArea { get; init; } = Bounds;

    internal static List<Display> All()
    {
        List<Display> result = [];
        EnumDisplayMonitors(0,0,(h,_,_,_) =>
        {
            var info = new Info { size = Marshal.SizeOf<Info>() };
            if (GetMonitorInfoW(h, ref info))
                result.Add(new(info.name, Rectangle.FromLTRB(info.left, info.top, info.right, info.bottom), (info.flags & 1) != 0)
                { WorkArea = Rectangle.FromLTRB(info.workLeft, info.workTop, info.workRight, info.workBottom) });
            return true;
        },0);
        return result;
    }

    internal static List<(nint Handle, string Name)> Handles()
    {
        List<(nint, string)> result = [];
        EnumDisplayMonitors(0,0,(handle,_,_,_) =>
        {
            var info = new Info { size = Marshal.SizeOf<Info>() };
            if (GetMonitorInfoW(handle, ref info)) result.Add((handle, info.name));
            return true;
        },0);
        return result;
    }

    internal static string? MonitorInterface(string display)
    {
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        return EnumDisplayDevicesW(display, 0, ref device, 1) ? device.Id : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool EnumDisplayDevicesW(string name, uint index, ref DisplayDevice device, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Info
    {
        public int size, left, top, right, bottom, workLeft, workTop, workRight, workBottom, flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name;
    }
    delegate bool MonitorProc(nint h, nint dc, nint rect, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorProc proc,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfoW(nint h,ref Info info);
}
