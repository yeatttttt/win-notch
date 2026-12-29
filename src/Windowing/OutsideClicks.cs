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
    bool disposed;
    long generation;
    internal bool Active => handle != 0;

    internal OutsideClicks(Window window, Func<Point, bool> contains, Func<bool>? suppressOutside=null)
    {
        this.window = window;
        this.contains = contains;
        this.suppressOutside=suppressOutside;
        callback = OnMouse;
    }

    // Only the ordinary expanded capsule uses this observer. Game mode is
    // click-through and never installs a global mouse listener.
    internal void Start()
    {
        if(disposed||handle!=0)return;
        ++generation;
        handle=SetWindowsHookExW(14,callback,GetModuleHandleW(null),0);
        if(handle==0)Trace.TraceWarning(Ui.Pick("Не удалось установить обработчик кликов: {0}","Could not install click handler: {0}"),Marshal.GetLastWin32Error());
    }
    internal void Stop()
    {
        if(handle==0)return;
        ++generation;UnhookWindowsHookEx(handle);handle=0;
    }
    nint OnMouse(int code,nint message,nint data)
    {
        if(code>=0&&message is 0x0201 or 0x0204 or 0x0207 or 0x020B)
        {
            var mouse=Marshal.PtrToStructure<MouseData>(data);
            if(window.IsVisible&&!contains(window.PointFromScreen(new Point(mouse.Position.X,mouse.Position.Y)))&&suppressOutside?.Invoke()!=true)
            {
                long admitted=generation;
                window.Dispatcher.BeginInvoke(()=>{if(!disposed&&handle!=0&&generation==admitted)Outside?.Invoke();});
            }
        }
        return CallNextHookEx(handle,code,message,data);
    }
    internal event Action? Outside;
    public void Dispose() { disposed = true; Stop(); }

    [StructLayout(LayoutKind.Sequential)] struct Position { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MouseData
    {
        public Position Position;
        public uint MouseDataValue, Flags, Time;
        public nuint ExtraInfo;
    }
    delegate nint Hook(int code, nint message, nint data);


    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookExW(int id, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
}
