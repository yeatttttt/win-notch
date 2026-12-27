using System.Runtime.InteropServices;

namespace WinNotch.Windowing;

// Only a small area around the pointer is sampled while the tool is visible.
internal sealed class ColorPicker : IDisposable
{
    readonly Hook callback;
    readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromMilliseconds(48) };
    nint hook;
    int ticks;
    bool pressed, sampling;
    int generation;
    internal event Action<System.Windows.Media.Imaging.BitmapSource,string>? Preview;
    static (System.Windows.Media.Imaging.BitmapSource Image,string Color) Read(Position p)
    {
        using var bitmap = new System.Drawing.Bitmap(13,13,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(p.X-6,p.Y-6,0,0,bitmap.Size);
        var center = bitmap.GetPixel(6,6);
        var pixels = new byte[13*13*4];
        var bits = bitmap.LockBits(new System.Drawing.Rectangle(0,0,13,13), System.Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try { Marshal.Copy(bits.Scan0,pixels,0,pixels.Length); }
        finally { bitmap.UnlockBits(bits); }
        var image = System.Windows.Media.Imaging.BitmapSource.Create(13,13,96,96,PixelFormats.Bgr32,null,pixels,52);
        image.Freeze();
        return (image,$"#{center.R:X2}{center.G:X2}{center.B:X2}");
    }
    async Task Sample(Position p, bool choose)
    {
        int request = generation;
        if (!choose) sampling = true;
        try
        {
            var result = await Task.Run(() => Read(p));
            if (request != generation) return;
            if (choose) { Stop(); Picked?.Invoke(result.Color); }
            else Preview?.Invoke(result.Image,result.Color);
        }
        catch { if (choose && request == generation) Cancel(); }
        finally { if (!choose) sampling = false; }
    }
    internal event Action<string>? Picked;
    internal event Action? Cancelled;

    internal ColorPicker()
    {
        callback = Mouse;
        timeout.Tick += (_,_) =>
        {
            if ((GetAsyncKeyState(0x1B) & 0x8000) != 0 || ++ticks >= 1250) { Cancel(); return; }
            if (!sampling && !pressed && GetCursorPos(out var p)) _ = Sample(p,false);
        };
    }

    internal bool Start()
    {
        Stop();
        hook = SetWindowsHookExW(14, callback, GetModuleHandleW(null), 0);
        if (hook == 0) return false;
        ticks = 0;
        pressed = false;
        timeout.Start();
        return true;
    }

    nint Mouse(int code, nint message, nint data)
    {
        if (code >= 0 && message == 0x201 && hook != 0)
        {
            var p = Marshal.PtrToStructure<MouseData>(data).Position;
            if (Inside?.Invoke(new Point(p.X,p.Y)) == true) return CallNextHookEx(hook,code,message,data);
            pressed = true;
            return 1;
        }
        if (code >= 0 && message == 0x202 && pressed)
        {
            var p = Marshal.PtrToStructure<MouseData>(data).Position;
            pressed = false;
            timeout.Dispatcher.BeginInvoke(new Action(() => { if (hook != 0) _ = Sample(p,true); }));
            return 1;
        }
        return CallNextHookEx(hook, code, message, data);
    }

    internal Func<Point,bool>? Inside;
    void Cancel() { Stop(); Cancelled?.Invoke(); }
    void Stop()
    {
        generation++;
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
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Position p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
}
