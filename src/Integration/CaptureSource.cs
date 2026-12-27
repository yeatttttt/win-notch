using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics.Capture;
using WinNotch.Windowing;

namespace WinNotch.Integration;

// Enumerating titles and monitor geometry never starts a capture session.
internal sealed record CaptureSource(nint Handle, uint? ProcessId, string Name, string Detail, string Identity)
{
    internal bool Monitor => ProcessId == null;

    internal static List<CaptureSource> List(bool monitors)
    {
        var items = new List<CaptureSource>();
        if (monitors)
        {
            var displays = Display.All();
            foreach (var (handle,device) in Display.Handles())
            {
                var screen = displays.FirstOrDefault(d => d.DeviceName == device);
                if (screen == null) continue;
                string number = device.Replace(@"\\.\DISPLAY","");
                var title = Ui.Pick("Экран ", "Display ") + number;
                var detail = $"{screen.Bounds.Width} × {screen.Bounds.Height}" +
                    (screen.Primary ? Ui.Pick("  ·  Основной","  ·  Primary") : "");
                items.Add(new(handle,null,title,detail,device));
            }
        }
        else
        {
            EnumWindows((hwnd,_) =>
            {
                if (!Available(hwnd)) return true;
                GetWindowThreadProcessId(hwnd,out uint pid);
                if (pid == 0 || pid == Environment.ProcessId) return true;
                var title = new StringBuilder(512);
                if (GetWindowTextW(hwnd,title,title.Capacity) == 0) return true;
                string label = title.ToString().Trim();
                if (label.Length == 0 || label == "Program Manager") return true;
                string app = System.IO.Path.GetFileNameWithoutExtension(Desktop.ImagePath(pid));
                items.Add(new(hwnd,pid,label,app,label));
                return true;
            },0);
        }
        return items;
    }

    static bool Available(nint hwnd) => IsWindowVisible(hwnd) && !IsIconic(hwnd) &&
        (GetWindowLongW(hwnd,-20) & 0x80) == 0 &&
        (DwmGetWindowAttribute(hwnd,14,out int cloaked,sizeof(int)) != 0 || cloaked == 0);

    internal GraphicsCaptureItem Open()
    {
        bool valid;
        if (Monitor) valid = Display.Handles().Any(d => d.Handle == Handle && d.Name == Identity);
        else
        {
            GetWindowThreadProcessId(Handle,out uint pid);
            valid = pid == ProcessId && Available(Handle);
        }
        if (!valid) throw new InvalidOperationException(Ui.Pick("Источник недоступен. Обновите список.","Source unavailable. Refresh the list."));
        return CreateItem(Handle,Monitor);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateItemMethod(nint self, nint handle, in Guid iid, out nint item);

    internal static GraphicsCaptureItem CreateItem(nint handle, bool monitor)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException();
        using var factory = WinRT.ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem",
            new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"));
        // IGraphicsCaptureItemInterop extends IUnknown with CreateForWindow and CreateForMonitor.
        var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory.ThisPtr), (monitor ? 4 : 3) * IntPtr.Size);
        var create = Marshal.GetDelegateForFunctionPointer<CreateItemMethod>(method);
        var iid = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        Marshal.ThrowExceptionForHR(create(factory.ThisPtr,handle,in iid,out var item));
        try { return GraphicsCaptureItem.FromAbi(item); }
        finally { Marshal.Release(item); }
    }

    delegate bool WindowProc(nint hwnd,nint arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc callback,nint arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowTextW(nint hwnd,StringBuilder title,int length);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out int value,int size);
}
