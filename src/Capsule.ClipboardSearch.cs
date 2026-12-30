namespace WinNotch;

public partial class Capsule
{
    internal bool ClipboardSessionLocked{get;private set;}
    internal void SetClipboardSessionLocked(bool locked)
    {
        if(ClipboardSessionLocked==locked)return;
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
    }
}