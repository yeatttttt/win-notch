using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WinNotch.Integration;

internal sealed class ClipListener : IDisposable
{
    readonly HwndSource source;
    readonly Action<string> add;
    int version;
    bool disposed;
    internal ClipListener(Window window, Action<string> add)
    {
        this.add = add;
        source = (HwndSource)PresentationSource.FromVisual(window)!;
        source.AddHook(Watch);
        AddClipboardFormatListener(source.Handle);
    }

    nint Watch(nint h, int message, nint w, nint l, ref bool handled)
    {
        if (message == 0x31D && !disposed) _ = Capture(++version);
        return 0;
    }

    async Task Capture(int request)
    {
        await Task.Delay(45);
        if (disposed || request != version) return;
        try
        {
            var text = await Task.Run(Read);
            if (!disposed && request == version && !string.IsNullOrWhiteSpace(text)) add(text);
        }
        catch (Exception ex) { Trace.TraceWarning(ex.GetType().Name); }
    }

    static string? Read()
    {
        if (!IsClipboardFormatAvailable(13) || !OpenClipboard(0)) return null;
        try
        {
            if (IsClipboardFormatAvailable(RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing")) ||
                IsClipboardFormatAvailable(RegisterClipboardFormatW("Clipboard Viewer Ignore"))) return null;
            uint history = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
            if (IsClipboardFormatAvailable(history))
            {
                var policy = GetClipboardData(history);
                if (GlobalSize(policy) < 4) return null;
                var pointer = GlobalLock(policy);
                if (pointer == 0) return null;
                try { if (Marshal.ReadInt32(pointer) != 1) return null; }
                finally { GlobalUnlock(policy); }
            }
            var data = GetClipboardData(13);
            var bytes = GlobalSize(data);
            if (bytes is < 2 or > 65536) return null;
            var p = GlobalLock(data);
            if (p == 0) return null;
            try
            {
                var text = Marshal.PtrToStringUni(p, (int)bytes / 2);
                int end = text.IndexOf('\0');
                return end >= 0 ? text[..end] : text;
            }
            finally { GlobalUnlock(data); }
        }
        finally { CloseClipboard(); }
    }

    public void Dispose()
    {
        disposed = true;
        if (source.IsDisposed) return;
        RemoveClipboardFormatListener(source.Handle);
        source.RemoveHook(Watch);
    }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint handle);
}
