using System.Threading;
using WinNotch.Windowing;

namespace WinNotch;

// A permit owns monitor/recording/dictation shutdown admission until the
// actual caller commits exit. Disposing an uncommitted permit (e.g. updater
// launch failed or exit declined) reopens admission. A committed one stays
// closed for the remainder of this process.
internal sealed class ShutdownPermit(Action release,Func<bool>? readyToHandoff=null,Action? commit=null):IDisposable
{
    Action? abort=release;
    // Called synchronously on the actual tray/updater dispatcher continuation,
    // immediately before launch/shutdown. A newer staged edit after the last
    // await invalidates permission; the caller aborts/disposes the permit.
    internal bool ReadyToHandoff()=>Volatile.Read(ref abort)!=null&&(readyToHandoff?.Invoke()??true);
    internal void Commit(){if(Interlocked.Exchange(ref abort,null)!=null)commit?.Invoke();}
    public void Dispose()=>Interlocked.Exchange(ref abort,null)?.Invoke();
}

// Shared by tray Quit and updater. Pure injectable lifecycle, no display I/O
// beyond the controller; no WPF dependencies or OS session-ending interception.
internal sealed class ShutdownCoordinator(MonitorLayoutController monitors,Func<IDisposable>? blockNewDictation=null,Func<IDisposable>? blockNoteEditing=null)
{
    int active;
    internal bool InProgress=>Volatile.Read(ref active)!=0;

    internal async Task<ShutdownPermit?> PrepareAsync(Func<Task<bool>> settleRecording,
        Func<MonitorShutdownAttempt,bool> acceptDisplayState,Func<Task<bool>>? settleFinalNotes=null,Func<bool>? notesReadyToHandoff=null)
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
            // Recording settlement/dialogs may outlive the first successful
            // Notes flush. Retain the input gate and verify the latest revision
            // again *after* all other settlement, before handing out a permit.
            if(settleFinalNotes!=null&&!await settleFinalNotes())return null;
            if(notesReadyToHandoff!=null&&!notesReadyToHandoff())return null;
            var permit=new ShutdownPermit(Release,notesReadyToHandoff);
            handed=true;
            return permit;
        }
        finally {if(!handed)Release();}
    }
}
