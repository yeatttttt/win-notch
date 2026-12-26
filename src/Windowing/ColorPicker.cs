using System.Runtime.InteropServices;

namespace WinNotch.Windowing;

// One-shot screen sampling. No screenshot is retained.
internal sealed class ColorPicker : IDisposable
{
    readonly Hook callback;
    readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromMilliseconds(100) };
    nint hook;
    int ticks;
    string? selected;
    internal event Action<string>? Picked;
    internal event Action? Cancelled;

    internal ColorPicker()
    {
        callback = Mouse;
        timeout.Tick += (_,_) =>
        {
            if ((GetAsyncKeyState(0x1B) & 0x8000) != 0 || ++ticks >= 150) Cancel();
        };
    }

    internal bool Start()
    {
        Stop();
        hook = SetWindowsHookExW(14, callback, GetModuleHandleW(null), 0);
        if (hook == 0) return false;
        ticks = 0;
        selected = null;
        timeout.Start();
        return true;
    }

    nint Mouse(int code, nint message, nint data)
    {
        if (code >= 0 && message == 0x201)
        {
            var p = Marshal.PtrToStructure<MouseData>(data).Position;
            nint dc = GetDC(0);
            if (dc != 0)
            {
                uint color = GetPixel(dc, p.X, p.Y);
                ReleaseDC(0, dc);
                if (color != 0xFFFFFFFF)
                    selected = $"#{color & 255:X2}{(color >> 8) & 255:X2}{(color >> 16) & 255:X2}";
            }
            return 1;
        }
        if (code >= 0 && message == 0x202 && selected != null)
        {
            string value = selected;
            Dispatcher.CurrentDispatcher.BeginInvoke(() => { Stop(); Picked?.Invoke(value); });
            return 1;
        }
        return CallNextHookEx(hook, code, message, data);
    }

    void Cancel() { Stop(); Cancelled?.Invoke(); }
    void Stop()
    {
        timeout.Stop();
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }
    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)] struct Position { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MouseData
    {
        public Position Position;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }
    delegate nint Hook(int code, nint message, nint data);
    [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int id, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint h);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint h, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
}
