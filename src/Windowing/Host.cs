using System.Runtime.InteropServices;
using System.Windows.Interop;
using WinNotch.Settings;

namespace WinNotch.Windowing;

internal static class Host
{
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLongW(nint h, int index, int style);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(System.Drawing.Point pixel);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);

    internal static void Input(Window window, bool enabled)
    {
        var h = new WindowInteropHelper(window).Handle;
        if (h == 0) return;
        const int exStyle = -20, noActivate = 0x08000000;
        int flags = GetWindowLongW(h, exStyle);
        SetWindowLongW(h, exStyle, enabled ? flags & ~noActivate : flags | noActivate);
        if (enabled) SetForegroundWindow(h);
    }

    internal static void PassMouseThrough(Window window, bool enabled)
    {
        var h = new WindowInteropHelper(window).Handle;
        if (h == 0) return;
        const int exStyle = -20, transparent = 0x20, noActivate = 0x08000000;
        int flags = GetWindowLongW(h, exStyle);
        int next = enabled ? flags | transparent | noActivate : flags & ~transparent;
        if (next != flags) SetWindowLongW(h, exStyle, next);
    }

    public static void Configure(Window window)
    {
        // Keep the small layered WPF window independent of a saturated game GPU.
        if (PresentationSource.FromVisual(window) is HwndSource source)
            source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        var h = new WindowInteropHelper(window).Handle;
        const int exStyle = -20, toolWindow = 0x80, noActivate = 0x08000000;
        SetWindowLongW(h, exStyle, GetWindowLongW(h, exStyle) | toolWindow | noActivate);
        if (Display.All().Find(s => s.Primary) is { } primary) Place(window, primary);
    }

    internal static void FollowPointer(Window window, Point cursor, Point anchor)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        int x = (int)Math.Round(cursor.X - anchor.X * dpi.DpiScaleX);
        int y = (int)Math.Round(cursor.Y - anchor.Y * dpi.DpiScaleY);
        SetWindowPos(new WindowInteropHelper(window).Handle, 0, x, y, 0, 0, 0x15);
    }

    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point cursor);

    internal static Point CursorPosition()
    {
        GetCursorPos(out var pixel);
        return new(pixel.X, pixel.Y);
    }

    internal static bool PointerInside(Rect area) =>
        GetCursorPos(out var pixel) && area.Contains(pixel.X, pixel.Y);

    public static void Place(Window window, Display screen, DockEdge edge = DockEdge.Top)
    {
        var origin = DockOrigin(window, screen, edge);
        SetWindowPos(new WindowInteropHelper(window).Handle, -1, (int)origin.X, (int)origin.Y, 0, 0, 0x11);
    }

    internal static void PlaceGameOverlay(Window window,Display screen,GameOverlayAnchor anchor)
    {
        var dpi=VisualTreeHelper.GetDpi(window);
        var origin=GameOverlayLayout.Origin(screen.WorkArea,window.Width,dpi.DpiScaleX,anchor);
        SetWindowPos(new WindowInteropHelper(window).Handle,-1,(int)origin.X,(int)origin.Y,0,0,0x11);
    }
    internal static Point DockOrigin(Window window, Display screen, DockEdge edge)
    {
        var b = screen.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        int width = (int)Math.Round(window.Width * dpi.DpiScaleX);
        int height = (int)Math.Round(window.Height * dpi.DpiScaleY);
        int x = edge == DockEdge.Left ? b.Left : edge == DockEdge.Right ? b.Right - width : b.Left + (b.Width - width) / 2;
        int y = edge == DockEdge.Top ? b.Top : edge == DockEdge.Bottom ? b.Bottom - height : b.Top + (b.Height - height) / 2;
        return new Point(x, y);
    }
}
