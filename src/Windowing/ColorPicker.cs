using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace WinNotch.Windowing;

// Only a small area around the pointer is sampled while the tool is visible.
internal sealed class ColorPicker : IDisposable
{
    readonly Hook callback;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(ColorSampler.IntervalMilliseconds)};
    readonly Stopwatch lifetime=new();
    readonly ColorSampler sampler;
    nint hook;
    bool pressed,choosing;
    WriteableBitmap? previewImage;
    int? previewColor;
    string? previewHex;
    internal event Action<BitmapSource,string>? Preview;
    internal event Action<string>? Picked;
    internal event Action? Cancelled;

    internal ColorPicker()
    {
        callback=Mouse;
        sampler=new(()=>new ColorRaster(),action=>_ = Task.Run(action),action=>timer.Dispatcher.BeginInvoke(action,DispatcherPriority.Background));
        sampler.Preview+=Publish;
        sampler.Picked+=color=>{StopNative();Picked?.Invoke(Hex(color));};
        sampler.Cancelled+=()=>{StopNative();Cancelled?.Invoke();};
        timer.Tick+=(_,_) =>
        {
            if((GetAsyncKeyState(0x1B)&0x8000)!=0||lifetime.Elapsed>=ColorSampler.Duration){sampler.Cancel();return;}
            if(!pressed&&!choosing&&GetCursorPos(out var p))
                sampler.Offer(new(p.X,p.Y),sampler.Revision);
        };
    }

    static string Hex(int color)=>$"#{color:X6}";
    void Publish(byte[] raster,int color)
    {
        previewImage??=new(ColorSampler.Side,ColorSampler.Side,96,96,PixelFormats.Bgr32,null);
        previewImage.WritePixels(new Int32Rect(0,0,ColorSampler.Side,ColorSampler.Side),raster,ColorSampler.Stride,0);
        if(previewColor!=color){previewColor=color;previewHex=Hex(color);}
        Preview?.Invoke(previewImage,previewHex!);
    }

    internal bool Start()
    {
        Stop();
        hook=SetWindowsHookExW(14,callback,GetModuleHandleW(null),0);
        if(hook==0)return false;
        sampler.Start();lifetime.Restart();
        timer.Start();
        return true;
    }

    nint Mouse(int code,nint message,nint data)
    {
        if(code>=0&&message==0x201&&hook!=0&&!choosing)
        {
            var p=Marshal.PtrToStructure<MouseData>(data).Position;
            if(Inside?.Invoke(new Point(p.X,p.Y))==true)return CallNextHookEx(hook,code,message,data);
            pressed=true;
            return 1;
        }
        if(code>=0&&message==0x202&&pressed)
        {
            var p=Marshal.PtrToStructure<MouseData>(data).Position;
            pressed=false;
            long ticket=sampler.Revision;
            if(sampler.ReserveFinal(ticket))
            {
                choosing=true;
                var point=new ColorSamplePoint(p.X,p.Y);
                timer.Dispatcher.BeginInvoke(new Action(()=>sampler.CompleteFinal(point,ticket)),DispatcherPriority.Input);
            }
            return 1;
        }
        return CallNextHookEx(hook,code,message,data);
    }

    internal Func<Point,bool>? Inside;
    void StopNative()
    {
        timer.Stop();lifetime.Reset();pressed=choosing=false;
        if(hook!=0)UnhookWindowsHookEx(hook);
        hook=0;previewImage=null;previewColor=null;previewHex=null;
    }
    void Stop(){StopNative();sampler.Stop();}
    public void Dispose()=>Stop();

    [StructLayout(LayoutKind.Sequential)] struct Position { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] struct MouseData
    {
        public Position Position;
        public uint Data,Flags,Time;
        public nuint ExtraInfo;
    }
    delegate nint Hook(int code,nint message,nint data);
    [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int id,Hook callback,nint module,uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint h);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint h,int code,nint message,nint data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Position p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
}
