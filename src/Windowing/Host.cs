using System.Runtime.InteropServices;
using System.Windows.Interop;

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
        var h = new WindowInteropHelper(window).Handle;
        const int exStyle = -20, toolWindow = 0x80, noActivate = 0x08000000;
        SetWindowLongW(h, exStyle, GetWindowLongW(h, exStyle) | toolWindow | noActivate);
        if (Display.All().Find(s => s.Primary) is { } primary) Place(window, primary);
    }

    public static void Place(Window window, Display screen)
    {
        var b = screen.Bounds;
        int width = (int)Math.Round(window.Width * VisualTreeHelper.GetDpi(window).DpiScaleX);
        SetWindowPos(new WindowInteropHelper(window).Handle, -1,
            b.Left + (b.Width - width) / 2, b.Top, 0, 0, 0x11); // NOSIZE | NOACTIVATE
    }
}
