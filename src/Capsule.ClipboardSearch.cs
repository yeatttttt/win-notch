namespace WinNotch;

public partial class Capsule
{
    internal bool ClipboardSessionLocked{get;private set;}
    // Existing Windows session callback runs before the queued UI update.
    // Only the pure clipboard gate is touched from that event thread.
    internal void ClipboardTemplateSessionChanged(Microsoft.Win32.SessionSwitchReason reason)
    {
        data.CodexWatchSessionChanged(reason);
        if(reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.SessionLogoff or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
            LocalPhoneCacheCandidate?.Retire();
        if(reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.SessionLogoff or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)MicrophoneCandidate?.SessionEvent(true);
        else if(reason==Microsoft.Win32.SessionSwitchReason.SessionUnlock)MicrophoneCandidate?.SessionEvent(false);
        if(reason==Microsoft.Win32.SessionSwitchReason.SessionLock)clipboardTemplateSession.CopyGate.SessionEvent(true);
        else if(reason==Microsoft.Win32.SessionSwitchReason.SessionUnlock)clipboardTemplateSession.CopyGate.SessionEvent(false);
    }
    internal void SetClipboardSessionLocked(bool locked)
    {
        if(locked)LocalPhoneCacheCandidate?.Retire();
        if(!locked)MicrophoneCandidate?.ApplySessionUnlock();
        if(locked)clipboardTemplateSession.CopyGate.BlockUi();
        if(ClipboardSessionLocked==locked){clipboardTemplateSession.CopyGate.ApplySessionState(locked);data.ApplyCodexWatchSessionState(locked);return;}
        ClipboardSessionLocked=locked;
        if(locked)
        {
            // Clear only the search surface; history and all other drafts
            // stay intact. Never restore another app's foreground on lock.
            ReleaseAllKeyboardInput();
            transfer?.Clipboard.RetireSearchSurface();
        }
        else if((IsVisible||KeyboardInputFixture!=null)&&Expanded&&!PageOpen&&CurrentWidget is Widgets.TransferPage page)
            page.RestoreSearchAfterPage();
        // Re-arm only after the actual UI retirement for the latest lock.
        clipboardTemplateSession.CopyGate.ApplySessionState(locked);
        data.ApplyCodexWatchSessionState(locked);
    }
}