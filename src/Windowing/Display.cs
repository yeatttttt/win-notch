using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Drawing;

namespace WinNotch.Windowing;

internal sealed record Display(string DeviceName, Rectangle Bounds, bool Primary)
{
    internal static List<Display> All()
    {
        List<Display> result = [];
        EnumDisplayMonitors(0,0,(h,_,_,_) =>
        {
            var info = new Info { size = Marshal.SizeOf<Info>() };
            if (GetMonitorInfoW(h, ref info))
                result.Add(new(info.name, Rectangle.FromLTRB(info.left, info.top, info.right, info.bottom), (info.flags & 1) != 0));
            return true;
        },0);
        return result;
    }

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
