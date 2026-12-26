using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace WinNotch.Windowing;

internal sealed class Desktop : IDisposable
{
    readonly Capsule window;
    readonly WinEvent callback;
    readonly nint foregroundHook, boundsHook;
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(95) };
    string monitor = "";
    bool autoHide, hidden, disposed;
    internal event Action? Resumed;

    internal Desktop(Capsule window)
    {
        this.window = window;
        callback = OnEvent;
        foregroundHook = Hook(3); // EVENT_SYSTEM_FOREGROUND
        boundsHook = Hook(0x800B); // EVENT_OBJECT_LOCATIONCHANGE
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        SystemEvents.PowerModeChanged += Power;
        window.DpiChanged += Dpi;
        debounce.Tick += (_,_) => { debounce.Stop(); Refresh(); };
    }

    internal void Apply(string name, bool fullscreen, bool hide)
    {
        monitor = name;
        autoHide = fullscreen;
        hidden = hide;
        Refresh();
    }

    void Refresh()
    {
        if (disposed) return;
        var displays = Display.All();
        var screen = displays.Find(s => s.DeviceName == monitor) ?? displays.Find(s => s.Primary);
        if (screen == null || hidden || (autoHide && CoversScreen(Host.GetForegroundWindow(), screen)))
        {
            window.Hide();
            return;
        }
        if (!window.IsVisible) window.Show();
        Host.Place(window, screen);
    }

    void OnEvent(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint ms)
    {
        if (disposed || hidden || !autoHide || (type != 3 && (obj != 0 || child != 0 || hwnd != Host.GetForegroundWindow()))) return;
        debounce.Start();
    }

    void ScreensChanged(object? sender, EventArgs e) => window.Dispatcher.InvokeAsync(() => debounce.Start());
    void Dpi(object sender, DpiChangedEventArgs e) => debounce.Start();
    void Power(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        window.Dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            Resumed?.Invoke();
            debounce.Start();
        });
    }

    static bool CoversScreen(nint h, Display screen)
    {
        if (h == 0 || IsIconic(h) || !GetWindowRect(h, out var r)) return false;
        var b = screen.Bounds;
        if (r.left > b.Left || r.top > b.Top || r.right < b.Right || r.bottom < b.Bottom) return false;
        var name = new StringBuilder(128);
        GetClassNameW(h, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        // A maximized window may extend a resize frame beyond the monitor.
        const int caption = 0x00C00000;
        return !IsZoomed(h) || (GetWindowLongW(h, -16) & caption) == 0;
    }

    public void Dispose()
    {
        disposed = true;
        debounce.Stop();
        window.DpiChanged -= Dpi;
        SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        SystemEvents.PowerModeChanged -= Power;
        if (boundsHook != 0) UnhookWinEvent(boundsHook);
        if (foregroundHook != 0) UnhookWinEvent(foregroundHook);
    }

    nint Hook(uint id) => SetWinEventHook(id,id,0,callback,0,0,2); // OUTOFCONTEXT | SKIPOWNPROCESS
    delegate void WinEvent(nint hook, uint type, nint h, int obj, int child, uint thread, uint ms);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int left,top,right,bottom; }
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint min,uint max,nint module,WinEvent callback,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint h);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out Bounds r);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder name, int size);
}
