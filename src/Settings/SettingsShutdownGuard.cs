namespace WinNotch.Settings;

internal sealed class SettingsEditLease(Action release):IDisposable
{
    Action? onDispose=release;
    public void Dispose()=>System.Threading.Interlocked.Exchange(ref onDispose,null)?.Invoke();
}

// Called on the UI dispatcher before the process admits quitting. Reacquire
// the authoritative visible view after the ordinary edit may have rebuilt it.
internal static class SettingsShutdownGuard
{
    internal static async Task<IDisposable?> AcquireAsync(Func<Options?> current)
    {
        if(current() is not Options{AutoApplyEnabled:true} options)return new SettingsEditLease(()=>{});
        if(!options.CanSettleForShutdown)return null;
        if(options.HasOrdinaryChanges||options.IsSaving)
        {
            if(!await options.FlushAutosaveAsync())return null;
        }
        if(current() is not Options{AutoApplyEnabled:true} latest)return new SettingsEditLease(()=>{});
        return latest.BlockEditingForShutdown();
    }
}
