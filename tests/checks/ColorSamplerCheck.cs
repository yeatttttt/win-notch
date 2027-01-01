using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch.Windowing;

internal static class ColorSamplerCheck
{
    static int checks;
    static void Check(bool state,string label)
    {if(!state)throw new InvalidOperationException("Color sampler: "+label);checks++;Console.WriteLine("OK color sampler "+label);}
    sealed class QueueFixture
    {
        internal readonly Queue<Action> Work=new(),Dispatch=new();
        internal int Created,Disposed,Reads,Inside,Peak;
        internal readonly List<ColorSamplePoint> Points=[];
        internal Action? WhileRead;
        internal bool Error,DisposeError;
        internal int Salt,Reserved,Neighbour;
        internal byte[]? OwnedBuffer;
        internal bool SameBuffer=true;
        internal ColorSampler Pump;
        internal readonly List<int> Colors=[],Picks=[];
        internal int Cancels;
        internal QueueFixture()
        {
            Pump=new(()=>new Raster(this),a=>Work.Enqueue(a),a=>Dispatch.Enqueue(a));
            Pump.Preview+=(buffer,color)=>{Colors.Add(color);CheckCenter(buffer,color);};
            Pump.Picked+=Picks.Add;Pump.Cancelled+=()=>Cancels++;
        }
        void CheckCenter(byte[] buffer,int color)
        {if(ColorSampler.Center(buffer)!=color)throw new Exception("inexact center");}
        internal void StepWork(){Work.Dequeue()();}
        internal void StepDispatch(){Dispatch.Dequeue()();}
        internal void Drain()
        {
            int steps=0;
            while(Work.Count+Dispatch.Count>0)
            {
                if(++steps>20)throw new Exception("unexpected queue backlog");
                if(Work.Count>0)StepWork();else StepDispatch();
            }
        }
        sealed class Raster: IColorRaster
        {
            readonly QueueFixture owner;
            internal Raster(QueueFixture owner){this.owner=owner;owner.Created++;}
            public void Read(ColorSamplePoint point,byte[] pixels)
            {
                owner.Inside++;owner.Peak=Math.Max(owner.Peak,owner.Inside);
                try
                {
                    owner.Reads++;owner.Points.Add(point);
                    if(owner.OwnedBuffer==null)owner.OwnedBuffer=pixels;
                    owner.SameBuffer&=ReferenceEquals(owner.OwnedBuffer,pixels);
                    owner.WhileRead?.Invoke();
                    if(owner.Error)throw new IOException("synthetic capture unavailable");
                    for(int i=0;i<pixels.Length;i+=4)
                    {
                        pixels[i]=(byte)point.Y;pixels[i+1]=(byte)owner.Salt;pixels[i+2]=(byte)point.X;pixels[i+3]=(byte)owner.Reserved;
                    }
                    // Neighbour can change while pointer and center stay put.
                    pixels[0]=(byte)(point.Y+owner.Neighbour);
                }
                finally{owner.Inside--;}
            }
            public void Dispose(){owner.Disposed++;if(owner.DisposeError)throw new IOException("synthetic cleanup failure");}
        }
    }
    static void Scheduler()
    {
        var f=new QueueFixture();var p=f.Pump;
        Check(!p.Offer(new(1,2),p.Revision)&&f.Work.Count==0&&f.Created==0,"hidden source never schedules");
        long token=p.Start();
        Check(p.Offer(new(10,20),token)&&f.Work.Count==1&&p.Busy,"first preview owns one worker");
        for(int i=11;i<=110;i++)p.Offer(new(i,21),token);
        Check(f.Work.Count==1&&p.Pending,"100 cursor updates coalesce into one pending latest point");
        f.StepWork();Check(f.Dispatch.Count==1&&f.Work.Count==0&&p.Busy,"serialized worker retains ownership until UI completion");
        f.StepDispatch();Check(f.Colors.SequenceEqual(new[]{0x0A0014})&&f.Work.Count==1,"first actual completed color paints");
        f.Drain();Check(f.Points.SequenceEqual(new ColorSamplePoint[]{new(10,20),new(110,21)})&&f.Colors.Last()==0x6E0015&&f.Created==1&&f.SameBuffer&&f.Peak==1,
            "latest exact point, shared raster and single reusable buffer");
        int rendered=f.Colors.Count;
        f.Reserved=255;p.Offer(new(110,21),token);f.Drain();
        Check(f.Reads==3&&f.Colors.Count==rendered,"identical visible pixels sampled but not repainted (reserved byte ignored)");
        f.Salt=10;p.Offer(new(110,21),token);f.Drain();
        Check(f.Colors.Count==rendered+1&&f.Colors.Last()==0x6E0A15,"stationary pointer still sees changed screen content");
        rendered=f.Colors.Count;f.Neighbour=2;p.Offer(new(110,21),token);f.Drain();
        Check(f.Colors.Count==rendered+1&&f.Colors.Last()==0x6E0A15,"neighbour-only raster change repaints with identical center HEX");
        p.Offer(new(4,5),token);f.StepWork();
        Check(p.ReserveFinal(token)&&!p.Offer(new(9,9),token),"exact mouse-up reserves final before dispatch, drops preview mailbox");
        Check(p.CompleteFinal(new(77,88),token)&&!p.CompleteFinal(new(99,99),token),"one final request, no duplicate");
        rendered=f.Colors.Count;f.StepDispatch();
        Check(f.Colors.Count==rendered&&f.Work.Count==1,"completed preview cannot paint after final reserved");
        f.StepWork();Check(!p.CompleteFinal(new(99,99),token),"second final rejected even while first final is in-flight");
        f.Drain();
        Check(!p.Active&&!p.Busy&&!p.Pending&&f.Picks.SequenceEqual(new[]{0x4D0A58})&&f.Colors.Last()==0x4D0A58&&f.Disposed==1,
            "clicked coordinate sampled exactly, publishes final real raster/HEX and retires worker");
        Check(!p.CompleteFinal(new(88,99),token)&&f.Picks.Count==1,"retired click cannot pick again");
        token=p.Start();p.Offer(new(1,1),token);int reads=f.Reads;p.Stop();f.Drain();
        Check(f.Reads==reads&&!p.Busy&&!p.Active,"stop before queued worker begins prevents new capture");
        token=p.Start();p.Offer(new(5,6),token);f.StepWork();p.ReserveFinal(token);
        long replacement=p.Start();rendered=f.Colors.Count;
        Check(replacement!=token&&!p.CompleteFinal(new(7,8),token),"old mouse-up continuation stamped before restart cannot select new session");
        p.Offer(new(9,10),replacement);f.Drain();
        Check(f.Colors.Count==rendered+1&&f.Colors.Last()==0x090A0A&&f.Picks.Count==1&&f.Peak==1,"late old frame dropped; replacement receives exactly latest real sample");
        p.Stop();f.Drain();Check(f.Created==f.Disposed&&!p.Busy,"old and replacement native-like resources fully retired");
        token=p.Start();f.Error=true;p.Offer(new(1,1),token);f.Drain();
        Check(p.Active&&f.Cancels==0,"preview failure is not fabricated color or terminal choice");
        Check(p.ReserveFinal(token)&&p.CompleteFinal(new(2,2),token),"failing final executes only exact explicit choice");
        f.DisposeError=true;f.Drain();
        Check(!p.Active&&!p.Busy&&f.Picks.Count==1&&f.Cancels==1&&f.Created==f.Disposed,"read/cleanup failure retires final without false pick");
        f.Error=false;f.DisposeError=false;token=p.Start();p.Offer(new(3,3),token);
        f.WhileRead=()=>{p.Cancel();f.WhileRead=null;};f.Drain();
        Check(!p.Active&&!p.Busy&&f.Cancels==2&&f.Created==f.Disposed&&f.Picks.Count==1,"cancel while one capture runs drops late completion and disposes once");
        token=p.Start();Action<byte[],int> failedProjection=(_,_)=>throw new IOException("synthetic presentation retired");p.Preview+=failedProjection;
        p.ReserveFinal(token);p.CompleteFinal(new(12,13),token);f.Drain();p.Preview-=failedProjection;
        Check(!p.Active&&!p.Busy&&f.Cancels==3&&f.Picks.Count==1&&f.Created==f.Disposed,"failing final presentation cancels without false terminal selection or retained raster");
        token=p.Start();Action badCancel=()=>throw new IOException("synthetic closing listener");f.Pump.Cancelled+=badCancel;
        p.Offer(new(2,2),token);f.Drain();p.Cancel();f.Drain();f.Pump.Cancelled-=badCancel;
        Check(!p.Active&&!p.Busy&&f.Created==f.Disposed&&f.Cancels==4,"failing terminal listener cannot strand native-like ownership");
        token=p.Start();int baseline=f.Reads;for(int i=0;i<1200;i++){p.Offer(new(i%256,i/256),token);f.Drain();}
        p.Stop();f.Drain();
        Check(f.Reads-baseline==1200&&f.Peak==1&&f.Created==f.Disposed&&f.SameBuffer&&!p.Pending&&f.Work.Count==0&&f.Dispatch.Count==0,
            "1200-frame ownership: one worker, bounded buffers, fully retired resources");
        Check(ColorSampler.IntervalMilliseconds==33&&ColorSampler.Duration==TimeSpan.FromSeconds(60),"30.3Hz target dispatch and monotonic timeout contract");
    }

    // Apples-to-apples tiny in-memory GDI raster, no CopyFromScreen, pointer,
    // desktop or HWND. Baseline reproduces the old per-frame allocation path;
    // new path reuses capture, buffer and WPF WriteableBitmap. This measures
    // synchronous capture+projection work, not paint/display latency.
    static void Draw(System.Drawing.Graphics graphics,ColorSamplePoint point)
    {
        graphics.Clear(System.Drawing.Color.FromArgb(point.X&255,point.Y&255,(point.X+point.Y)&255));
    }
    static int Legacy(ColorSamplePoint point,out BitmapSource image)
    {
        using var bitmap=new System.Drawing.Bitmap(13,13,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using(var graphics=System.Drawing.Graphics.FromImage(bitmap))Draw(graphics,point);
        var center=bitmap.GetPixel(6,6);
        var bytes=new byte[13*13*4];
        var bits=bitmap.LockBits(new System.Drawing.Rectangle(0,0,13,13),System.Drawing.Imaging.ImageLockMode.ReadOnly,bitmap.PixelFormat);
        try{Marshal.Copy(bits.Scan0,bytes,0,bytes.Length);}finally{bitmap.UnlockBits(bits);}
        image=BitmapSource.Create(13,13,96,96,PixelFormats.Bgr32,null,bytes,52);image.Freeze();
        return center.R<<16|center.G<<8|center.B;
    }
    readonly record struct Bench(long Alloc,double P50,double P95,double Total,long Digest);
    static Bench Measure(int count,Func<ColorSamplePoint,int> frame)
    {
        for(int i=0;i<100;i++)_=frame(new(i,2*i)); // warm JIT/GDI/WPF
        var milliseconds=new double[count];long start=GC.GetAllocatedBytesForCurrentThread();var overall=Stopwatch.StartNew();long digest=0;
        for(int i=0;i<count;i++)
        {
            long tick=Stopwatch.GetTimestamp();
            int color=frame(new(i,3*i));digest+=color;
            milliseconds[i]=Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
        }
        overall.Stop();long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
        Array.Sort(milliseconds);return new(allocated,milliseconds[count/2],milliseconds[(int)(count*.95)],overall.Elapsed.TotalMilliseconds,digest);
    }
    static void Benchmark()
    {
        const int frames=1200;
        BitmapSource? oldImage=null;
        Bench old=Measure(frames,p=>Legacy(p,out oldImage));
        // Actual production raster class with memory-only draw injection.
        using var raster=new ColorRaster(Draw);var bytes=new byte[ColorSampler.Bytes];
        var current=new WriteableBitmap(13,13,96,96,PixelFormats.Bgr32,null);
        Bench next=Measure(frames,p=>{raster.Read(p,bytes);current.WritePixels(new Int32Rect(0,0,13,13),bytes,52,0);return ColorSampler.Center(bytes);});
        Check(old.Digest==next.Digest&&oldImage!=null,"baseline/new 1200 synthetic memory-raster centers exactly match");
        Check(next.Alloc<old.Alloc,"reused raster+buffer+image lower managed allocations on the same workload");
        Console.WriteLine(FormattableString.Invariant($"INFO synthetic 1200-frame old: managed {old.Alloc} B; p50 {old.P50:F4} ms; p95 {old.P95:F4} ms; total {old.Total:F2} ms"));
        Console.WriteLine(FormattableString.Invariant($"INFO synthetic 1200-frame new: managed {next.Alloc} B; p50 {next.P50:F4} ms; p95 {next.P95:F4} ms; total {next.Total:F2} ms"));
        Console.WriteLine("INFO timings are in-memory synchronous capture/projection only, not actual screen/dispatcher/display latency or retained RAM.");
    }
    sealed class CountedRaster : IColorRaster
    {
        readonly ColorRaster raster=new(Draw);readonly Action done;
        internal CountedRaster(Action done){this.done=done;}
        public void Read(ColorSamplePoint point,byte[] pixels)=>raster.Read(point,pixels);
        public void Dispose(){try{raster.Dispose();}finally{done();}}
    }
    static void ThreadedRaster()
    {
        // Production dispatch pattern with real GDI memory-only capture. No
        // Dispatcher-owned window or input, Task.Run never uses a desktop DC.
        const int frames=160;int created=0,disposed=0,count=0,picked=0;
        var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame=new System.Windows.Threading.DispatcherFrame();
        var image=new WriteableBitmap(13,13,96,96,PixelFormats.Bgr32,null);
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(10)};
        var stop=Stopwatch.StartNew();Exception? failure=null;
        var sampler=new ColorSampler(()=>{System.Threading.Interlocked.Increment(ref created);return new CountedRaster(()=>System.Threading.Interlocked.Increment(ref disposed));},a=>_ = Task.Run(a),a=>dispatcher.BeginInvoke(a,System.Windows.Threading.DispatcherPriority.Background));
        long ticket=sampler.Start();
        sampler.Preview+=(buffer,color)=>
        {
            try{if(color!=((count&255)<<16|(3*count&255)<<8|(4*count&255)))throw new Exception("inexact threaded raster");image.WritePixels(new Int32Rect(0,0,13,13),buffer,52,0);count++;if(count==frames)sampler.Stop();else sampler.Offer(new(count,3*count),ticket);}
            catch(Exception ex){failure=ex;sampler.Stop();}
        };
        sampler.Picked+=_=>picked++;
        timer.Tick+=(_,_)=>{if(!sampler.Busy&&!sampler.Active||stop.Elapsed>TimeSpan.FromSeconds(10)){timer.Stop();frame.Continue=false;}};
        sampler.Offer(new(0,0),ticket);timer.Start();System.Windows.Threading.Dispatcher.PushFrame(frame);
        Check(failure==null&&count==frames&&created==1&&disposed==1&&picked==0&&!sampler.Busy&&!sampler.Pending,"real Task.Run + Dispatcher serialized memory raster owns one GDI pair, 160 exact frames then retires");
    }
    internal static void Run()
    {
        checks=0;Scheduler();ThreadedRaster();Benchmark();Console.WriteLine($"OK {checks} color sampler checks (synthetic only)");
    }
}
