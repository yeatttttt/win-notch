namespace WinNotch.Widgets;

// One write in flight, one latest pending value; first input is immediate,
// subsequent input is paced so slow hardware cannot build an unbounded queue.
internal sealed class LatestWriter<T>(Func<T,Task> apply,int intervalMs)
{
    readonly object gate=new();
    T latest=default!;
    bool pending,running;
    long sent=long.MinValue;
    TaskCompletionSource<bool>? idle;
    internal bool Busy { get { lock(gate)return running; } }
    internal event Action? Settled;
    internal Task WhenIdle { get { lock(gate)return idle?.Task??Task.CompletedTask; } }
    internal void Submit(T value)
    {
        lock(gate)
        {
            latest=value; pending=true;
            if(running)return;
            running=true;
            idle=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _=Drain();
    }
    internal void CancelPending(){lock(gate)pending=false;}
    async Task Drain()
    {
        while(true)
        {
            int delay;
            TaskCompletionSource<bool>? finished=null;
            lock(gate)
            {
                if(!pending){running=false;finished=idle;delay=0;}
                else delay=sent==long.MinValue?0:(int)Math.Max(0,intervalMs-(Environment.TickCount64-sent));
            }
            if(finished!=null){finished.TrySetResult(true);Settled?.Invoke();return;}
            if(delay>0)await Task.Delay(delay);
            T value;
            lock(gate)
            {
                if(!pending)continue;
                value=latest;pending=false;sent=Environment.TickCount64;
            }
            try{await apply(value);}
            catch(Exception ex){Trace.TraceWarning("Live slider: "+ex.GetType().Name);}
        }
    }
}
