using System.Threading;
using WinNotch.Windowing;

namespace WinNotch;

// A permit owns monitor/recording/dictation shutdown admission until the
// actual caller commits exit. Disposing an uncommitted permit (e.g. updater
// launch failed or exit declined) reopens admission. A committed one stays
// closed for the remainder of this process.
internal sealed class ShutdownPermit(Action release):IDisposable
{
    Action? abort=release;
    internal void Commit()=>Interlocked.Exchange(ref abort,null);
    public void Dispose()=>Interlocked.Exchange(ref abort,null)?.Invoke();
}

// Shared by tray Quit and updater. Pure injectable lifecycle, no display I/O
// beyond the controller; no WPF dependencies or OS session-ending interception.
internal sealed class ShutdownCoordinator(MonitorLayoutController monitors,Func<IDisposable>? blockNewDictation=null,Func<IDisposable>? blockNoteEditing=null)
{
    int active;
    internal bool InProgress=>Volatile.Read(ref active)!=0;

    internal async Task<ShutdownPermit?> PrepareAsync(Func<Task<bool>> settleRecording,
        Func<MonitorShutdownAttempt,bool> acceptDisplayState)
    {
        if(Interlocked.CompareExchange(ref active,1,0)!=0)return null;
        MonitorShutdownLease? displayLease=null;
        IDisposable? dictationLease=null;
        IDisposable? noteLease=null;
        bool handed=false;
        void Release()
        {
            try {displayLease?.Dispose();}
            finally
            {
                try {dictationLease?.Dispose();}
                finally
                {
                    try {noteLease?.Dispose();}
                    finally {Volatile.Write(ref active,0);}
                }
            }
        }
        try
        {
            // Reserve voice admission before any await. The existing session
            // can still finish, cancel, retry or discard as explicitly chosen.
            dictationLease=blockNewDictation?.Invoke();
            noteLease=blockNoteEditing?.Invoke();
            var attempt=await monitors.BeginShutdownAsync();
            displayLease=attempt.Lease;
            // Inform caller of a refused rollback even when no lease granted.
            bool accepted=acceptDisplayState(attempt);
            if(displayLease==null || !accepted)return null;
            if(!await settleRecording())return null;
            var permit=new ShutdownPermit(Release);
            handed=true;
            return permit;
        }
        finally {if(!handed)Release();}
    }
}
