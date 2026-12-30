using System.Runtime.InteropServices;
using System.Windows.Interop;
using WinNotch.Widgets;
using Snippet = WinNotch.Widgets.ClipBoardPage.Snippet;

namespace WinNotch.Integration;

internal sealed class ClipListener : IDisposable
{
    readonly HwndSource source;
    readonly Action<Snippet> add;
    int version;
    bool disposed;
    internal ClipListener(Window window, Action<Snippet> add)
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
            var text = await ClipBoardPage.OnSta(Read);
            if (!disposed && request == version && text != null) add(text);
        }
        catch (Exception ex) { Trace.TraceWarning(ex.GetType().Name); }
    }

    internal static Snippet? Read()
    {
        uint version = GetClipboardSequenceNumber();
        if (!OpenClipboard(0)) return null;
        bool image = false;
        bool blockCloud = true;
        string? value = null;
        try { value = ReadAllowed(out image,out blockCloud); }
        finally { CloseClipboard(); }
        if (version != GetClipboardSequenceNumber()) return null;
        Snippet? result;
        if (!image) result=string.IsNullOrWhiteSpace(value) ? null : new(value,0,false);
        else
        {
            var bitmap = Toolbox.ReadImage();
            if (version != GetClipboardSequenceNumber()) return null;
            result=ClipBoardPage.FromImage(bitmap);
        }
        if(blockCloud)result?.BlockCloud();
        return result;
    }

    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    static ClipboardFlag ReadFlag(uint format)
    {
        if(!IsClipboardFormatAvailable(format))return ClipboardFlag.Absent;
        var policy=GetClipboardData(format);
        if(policy==0||GlobalSize(policy)<4)return ClipboardFlag.Invalid;
        var pointer=GlobalLock(policy);
        if(pointer==0)return ClipboardFlag.Invalid;
        try{return ClipboardHistoryPolicy.Flag(true,Marshal.ReadInt32(pointer));}
        finally{GlobalUnlock(policy);}
    }

    static string? ReadAllowed(out bool image,out bool blockCloud)
    {
        image = false;
        blockCloud = true;
        uint exclude=RegisterClipboardFormatW(ClipboardHistoryPolicy.ExcludeFormat),
            ignore=RegisterClipboardFormatW(ClipboardHistoryPolicy.IgnoreFormat),
            history=RegisterClipboardFormatW(ClipboardHistoryPolicy.HistoryFormat),
            cloud=RegisterClipboardFormatW(ClipboardHistoryPolicy.CloudFormat);
        bool registered=exclude!=0&&ignore!=0&&history!=0&&cloud!=0;
        bool excluded=registered&&(IsClipboardFormatAvailable(exclude)||IsClipboardFormatAvailable(ignore));
        // Policy reads are lazy: never ask for any contents of an excluded or
        // uninspectable clipboard; never ask for cloud data if history denies.
        var admission=ClipboardHistoryPolicy.Assess(registered,excluded,()=>ReadFlag(history),()=>ReadFlag(cloud));
        if(!admission.AllowLocal)return null;
        blockCloud=admission.BlockCloud;
        if (IsClipboardFormatAvailable(RegisterClipboardFormatW("PNG")) || IsClipboardFormatAvailable(8) || IsClipboardFormatAvailable(17) || IsClipboardFormatAvailable(2))
        {
            image = true;
            return null;
        }
        if (!IsClipboardFormatAvailable(13)) return null;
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
