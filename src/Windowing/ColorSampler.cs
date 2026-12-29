using System.Threading;
using System.Runtime.InteropServices;

namespace WinNotch.Windowing;

internal readonly record struct ColorSamplePoint(int X,int Y);
internal interface IColorRaster : IDisposable
{
    void Read(ColorSamplePoint point,byte[] pixels);
}

// Lifetime belongs to the serialized worker, not to the mouse hook or
// Dispatcher. The optional target draw callback exists only for fixtures.
internal sealed class ColorRaster : IColorRaster
{
    readonly System.Drawing.Bitmap bitmap;
    readonly System.Drawing.Graphics graphics;
    readonly Action<System.Drawing.Graphics,ColorSamplePoint> copy;
    internal ColorRaster(Action<System.Drawing.Graphics,ColorSamplePoint>? fixture=null)
    {
        bitmap=new(ColorSampler.Side,ColorSampler.Side,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try{graphics=System.Drawing.Graphics.FromImage(bitmap);}
        catch{bitmap.Dispose();throw;}
        copy=fixture??((target,point)=>target.CopyFromScreen(point.X-6,point.Y-6,0,0,bitmap.Size));
    }
    public void Read(ColorSamplePoint point,byte[] pixels)
    {
        copy(graphics,point);
        var bits=bitmap.LockBits(new System.Drawing.Rectangle(0,0,ColorSampler.Side,ColorSampler.Side),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,bitmap.PixelFormat);
        try
        {
            if(bits.Stride==ColorSampler.Stride)Marshal.Copy(bits.Scan0,pixels,0,ColorSampler.Bytes);
            else for(int y=0;y<ColorSampler.Side;y++)Marshal.Copy(bits.Scan0+y*bits.Stride,pixels,y*ColorSampler.Stride,ColorSampler.Stride);
        }
        finally{bitmap.UnlockBits(bits);}
    }
    public void Dispose(){try{graphics.Dispose();}finally{bitmap.Dispose();}}
}

// All state transitions on the owning Dispatcher. The worker exclusively
// owns native resources and one writable buffer until completion is posted.
// No unbounded tasks or pointer history: one in-flight, one latest request.
internal sealed class ColorSampler(Func<IColorRaster> create,Action<Action> work,Action<Action> dispatch)
{
    internal const int Side=13,Stride=Side*4,Bytes=Stride*Side;
    internal const int IntervalMilliseconds=33;
    internal static readonly TimeSpan Duration=TimeSpan.FromSeconds(60);
    readonly record struct Request(long Revision,ColorSamplePoint Point,bool Final);
    readonly byte[] pixels=new byte[Bytes],published=new byte[Bytes];
    IColorRaster? raster;
    long rasterRevision;
    long revision;
    bool active,busy,choosing,finalSubmitted,hasFrame;
    Request? pending;
    internal long Revision=>revision;
    internal bool Active=>active;
    internal bool Busy=>busy;
    internal bool Pending=>pending.HasValue;
    // Synchronous Dispatcher callback; buffer must not escape this call.
    internal event Action<byte[],int>? Preview;
    internal event Action<int>? Picked;
    internal event Action? Cancelled;
    internal static int Center(byte[] bytes)
    {
        int i=6*Stride+6*4;
        return bytes[i+2]<<16|bytes[i+1]<<8|bytes[i];
    }
    internal long Start()
    {
        Stop();active=true;hasFrame=false;return revision;
    }
    internal void Stop()
    {
        Interlocked.Increment(ref revision);active=choosing=finalSubmitted=false;pending=null;hasFrame=false;Kick();
    }
    internal void Cancel(){if(!active)return;Stop();try{Cancelled?.Invoke();}catch(Exception ex){Trace.TraceWarning("Color cancel callback: "+ex.GetType().Name);}}
    internal bool Offer(ColorSamplePoint point,long ticket)
    {
        if(!active||ticket!=revision||choosing)return false;
        pending=new(ticket,point,false);Kick();return true;
    }
    // Called at the exact mouse-up event, BEFORE any queued Dispatcher
    // continuation. Stop/restart invalidates a delayed click and no preview
    // can overtake a final selection. The hook remains nonblocking.
    internal bool ReserveFinal(long ticket)
    {
        if(!active||ticket!=revision||choosing)return false;
        choosing=true;finalSubmitted=false;pending=null;return true;
    }
    internal bool CompleteFinal(ColorSamplePoint point,long ticket)
    {
        if(!active||ticket!=revision||!choosing||finalSubmitted)return false;
        finalSubmitted=true;pending=new(ticket,point,true);Kick();return true;
    }
    void Retire()
    {
        var owned=raster;raster=null;
        if(owned!=null)try{owned.Dispose();}catch(Exception ex){Trace.TraceWarning("Color raster cleanup: "+ex.GetType().Name);}
    }
    void Kick()
    {
        if(busy)return;
        if(active&&pending is {} request)
        {
            pending=null;busy=true;
            work(()=>
            {
                bool success=false;
                try
                {
                    if(Volatile.Read(ref revision)!=request.Revision)return;
                    if(rasterRevision!=request.Revision)Retire();
                    raster??=create();rasterRevision=request.Revision;
                    if(Volatile.Read(ref revision)!=request.Revision)return;
                    raster.Read(request.Point,pixels);success=true;
                }
                catch(Exception ex){if(request.Final)Trace.TraceWarning("Color selection: "+ex.GetType().Name);Retire();}
                finally{dispatch(()=>Finish(request,success));}
            });
        }
        else if(raster!=null&&(!active||rasterRevision!=revision))
        {
            busy=true;work(()=>{Retire();dispatch(()=>{busy=false;Kick();});});
        }
    }
    void Finish(Request request,bool success)
    {
        // Keep busy through publication. A subscriber may synchronously
        // change session; generation is checked again before terminal event.
        try
        {
            if(!active||request.Revision!=revision||choosing&&!request.Final)return;
            if(!success){if(request.Final)Cancel();return;}
            int center=Center(pixels);
            if(!hasFrame||!EqualRgb())
            {
                Array.Copy(pixels,published,Bytes);hasFrame=true;
                try{Preview?.Invoke(pixels,center);}
                catch(Exception ex)
                {
                    // A disappearing/invalid presentation must not crash or
                    // falsely commit a final color. A new frame may retry.
                    Trace.TraceWarning("Color preview: "+ex.GetType().Name);
                    if(active&&request.Revision==revision){hasFrame=false;if(request.Final)Cancel();}
                    return;
                }
            }
            if(request.Final&&active&&request.Revision==revision){Stop();try{Picked?.Invoke(center);}catch(Exception ex){Trace.TraceWarning("Color picked callback: "+ex.GetType().Name);}}
        }
        finally{busy=false;Kick();}
    }
    // Format32bppRgb's reserved byte is not a displayed channel. Ignore it,
    // but do sample stationary pointers so moving screen content still paints.
    bool EqualRgb()
    {
        for(int i=0;i<Bytes;i+=4)
            if(pixels[i]!=published[i]||pixels[i+1]!=published[i+1]||pixels[i+2]!=published[i+2])return false;
        return true;
    }
}
