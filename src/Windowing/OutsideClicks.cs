using System.Runtime.InteropServices;

namespace WinNotch.Windowing;

// Observes dismissal gestures without consuming any mouse input.
internal sealed class OutsideClicks : IDisposable
{
    readonly Window window;
    readonly Func<Point, bool> contains;
    readonly Func<bool>? suppressOutside;
    readonly Hook callback;
    nint handle;
    bool disposed, game;
    uint? lastClick;
    Position lastPoint;
    uint clickTime;
    int clickWidth, clickHeight;
    internal bool Active => handle != 0;

    internal OutsideClicks(Window window, Func<Point, bool> contains, Func<bool>? suppressOutside=null)
    {
        this.window = window;
        this.contains = contains;
        this.suppressOutside=suppressOutside;
        callback = OnMouse;
    }

    internal void Start(bool gameMode = false)
    {
        if (disposed) return;
        if (game != gameMode || handle == 0)
        {
            game = gameMode;
            lastClick = null;
            if (game)
            {
                clickTime = GetDoubleClickTime();
                clickWidth = Math.Max(1, GetSystemMetrics(36) / 2);
                clickHeight = Math.Max(1, GetSystemMetrics(37) / 2);
            }
        }
        if (handle != 0) return;
        handle = SetWindowsHookExW(14, callback, GetModuleHandleW(null), 0);
        if (handle == 0) Trace.TraceWarning(Ui.Pick("Не удалось установить обработчик кликов: {0}", "Could not install click handler: {0}"), Marshal.GetLastWin32Error());
    }

    internal void Stop()
    {
        if (handle == 0) return;
        UnhookWindowsHookEx(handle);
        handle = 0;
        lastClick = null;
    }

    nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && message is 0x0201 or 0x0204 or 0x0207 or 0x020B)
        {
            var mouse = Marshal.PtrToStructure<MouseData>(data);
            if (window.IsVisible)
            {
                var p = mouse.Position;
                bool inside = contains(window.PointFromScreen(new Point(p.X, p.Y)));
                if (game)
                {
                    if (message == 0x0201 && inside && (mouse.Flags & 1) == 0)
                    {
                        if (lastClick is { } first && unchecked(mouse.Time - first) <= clickTime
                            && Math.Abs(p.X - lastPoint.X) <= clickWidth && Math.Abs(p.Y - lastPoint.Y) <= clickHeight)
                        {
                            lastClick = null;
                            window.Dispatcher.BeginInvoke(() => GameDoubleClick?.Invoke());
                        }
                        else { lastClick = mouse.Time; lastPoint = p; }
                    }
                    else lastClick = null;
                }
                else if (!inside && suppressOutside?.Invoke()!=true) window.Dispatcher.BeginInvoke(() => Outside?.Invoke());
            }
        }
        return CallNextHookEx(handle, code, message, data);
    }

    internal event Action? Outside, GameDoubleClick;
    public void Dispose() { disposed = true; Stop(); }

    [StructLayout(LayoutKind.Sequential)] struct Position { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MouseData
    {
        public Position Position;
        public uint MouseDataValue, Flags, Time;
        public nuint ExtraInfo;
    }
    delegate nint Hook(int code, nint message, nint data);
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookExW(int id, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
}
