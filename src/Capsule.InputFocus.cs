using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;

namespace WinNotch;

public partial class Capsule
{
    internal readonly record struct KeyboardPointerPlan(FrameworkElement Owner,IInputElement? Focus);
    // Optional isolated adapter for real detached route tests; no actual HWND
    // is required to exercise the exact owner admission/release callbacks.
    internal KeyboardInputLease? KeyboardInputFixture{get;set;}
    int keyboardRouteTransfers;
    internal long KeyboardInputRevision=>KeyboardInputFixture?.Revision??Host.KeyboardRevision(this);
    bool OwnsKeyboardInput(object owner,long? revision=null)=>KeyboardInputFixture is {} fixture?fixture.Owns(owner,revision):Host.OwnsKeyboardInput(this,owner,revision);
    void ReleaseAllKeyboardInput(bool restorePrevious=false)
    {
        if(restorePrevious&&keyboardRouteTransfers>0)return;
        if(KeyboardInputFixture is {} fixture)fixture.Release(restorePrevious:restorePrevious);
        else Host.ReleaseKeyboardInput(this,restorePrevious);
    }

    void ReleaseForKeyboardRoute(bool restorePrevious=false)
    {if(keyboardRouteTransfers==0)ReleaseAllKeyboardInput(restorePrevious);}

    // Settings persistence is asynchronous. Capture admission when the actual
    // completion runs, never on a stale Save click; a synchronous rebuild may
    // transfer this exact still-foreground lease, not reactivate after alt-tab.
    internal (IDisposable? Scope,Func<bool> Admission) BeginSettingsKeyboardReopen(Options original)
    {
        long ticket=KeyboardInputRevision;
        bool admitted=ReferenceEquals(PageScroll.Content,original)&&OwnsKeyboardInput(original,ticket);
        return (admitted?BeginKeyboardRouteTransfer():null,()=>admitted&&OwnsKeyboardInput(original,ticket));
    }

    sealed class KeyboardRouteTransfer(Action finish):IDisposable
    {
        public void Dispose()=>finish();
    }
    IDisposable BeginKeyboardRouteTransfer()
    {
        keyboardRouteTransfers++;
        return new KeyboardRouteTransfer(()=>{if(--keyboardRouteTransfers==0)PruneKeyboardInput(restorePrevious:true);});
    }

    FrameworkElement? KeyboardRoot=>PageOpen?PageScroll.Content as FrameworkElement:
        compactMode?CurrentWidget:workspaceContent?.Content as FrameworkElement;
    static bool Within(DependencyObject? source,DependencyObject? root)
    {
        if(root==null)return false;
        for(var node=source;node!=null;node=InputTree.Parent(node))if(ReferenceEquals(node,root))return true;
        return false;
    }
    bool KeyboardRouteCurrent(DependencyObject owner)=>Expanded&&!gameActive&&!sliding&&Within(owner,KeyboardRoot);
    static bool KeyboardUtility(FrameworkElement? view)=>view is NoteBook or ParallelImageReader or ParallelQrPage or ParallelCleanLinkPage or Voice.VoiceNote;
    static FrameworkElement? PointerOwner(DependencyObject source,FrameworkElement root)
    {
        for(var node=source;node!=null;node=InputTree.Parent(node))
        {
            if(node is ClipBoardPage or FileShelf or WeatherPage or AgendaPage or NoteBook or ParallelImageReader or ParallelQrPage or ParallelCleanLinkPage or Voice.VoiceNote)return (FrameworkElement)node;
            if(ReferenceEquals(node,root))return root;
        }
        return null;
    }

    // Actual routed source, not a cursor guess. Detached tests use this exact
    // path without creating an HWND. Normal buttons/hover do not activate.
    internal KeyboardPointerPlan? PlanKeyboardPointer(DependencyObject? source)
    {
        if(!Expanded||gameActive||sliding||source==null||KeyboardRoot is not { } root||!Within(source,root))return null;
        if(ActiveUtilityView is { } utility&&KeyboardUtility(utility)&&Within(source,utility))
        {
            bool control=false;
            for(var node=source;node!=null&&!ReferenceEquals(node,utility);node=InputTree.Parent(node))
                if(node is ButtonBase or TextBoxBase or ListBoxItem or RangeBase or ScrollBar){control=true;break;}
            // Focus the paste surface itself when a user clicks its blank
            // prompt. Keep native default row/button/textbox behavior intact.
            return new(utility,utility is ParallelImageReader&&!control?utility:null);
        }
        if(root is ParallelOnboardingPage&&Within(source,root))return new(root,null);
        if(root is ParallelConnectReceivePage or ParallelFlightRecorderPage)
        {
            for(var node=source;node!=null&&!ReferenceEquals(node,root);node=InputTree.Parent(node))
                if(node is ButtonBase{IsEnabled:true} or ComboBox{IsEnabled:true} or TextBoxBase{IsEnabled:true})return new(root,null);
            return null;
        }
        if(root is AgendaPage{IsDialogOpen:true} calendar&&calendar.IsDialogSource(source))return new(calendar,null);
        for(var node=source;node!=null;node=InputTree.Parent(node))
        {
            if(node is TextBoxBase{IsEnabled:true} or System.Windows.Controls.PasswordBox{IsEnabled:true})
                return new(PointerOwner(source,root)??root,null);
            if(ReferenceEquals(node,root))break;
        }
        return null;
    }

    // Explicit editor click/open only. These calls are never made by Loaded,
    // passive pin mounting, hover expansion or an idle UI refresh.
    internal bool RequestKeyboardInput(DependencyObject owner,IInputElement? target=null)
    {
        if(!KeyboardRouteCurrent(owner))return false;
        if(KeyboardInputFixture is {} fixture)return fixture.Acquire(owner);
        if(!IsVisible||!Host.Input(this,true,owner))return false;
        if(target!=null)FocusKeyboardTarget(owner,target);
        return true;
    }
    void FocusKeyboardTarget(DependencyObject owner,IInputElement target)
    {
        long ticket=KeyboardInputRevision;
        bool TryFocus()
        {
            if(!KeyboardRouteCurrent(owner)||!OwnsKeyboardInput(owner,ticket)||target is not UIElement{IsVisible:true,IsEnabled:true,Focusable:true} element||!Within(element,owner))return false;
            return element.Focus();
        }
        if(!TryFocus())Dispatcher.BeginInvoke(()=>{_=TryFocus();},DispatcherPriority.Input);
    }
    internal void ReleaseKeyboardInput(DependencyObject owner,bool restorePrevious=true)
    {
        if(KeyboardInputFixture is {} fixture)fixture.Release(owner,restorePrevious);
        else Host.ReleaseKeyboardInput(this,owner,restorePrevious);
    }
    void PruneKeyboardInput(bool restorePrevious=false)
    {
        if(keyboardRouteTransfers>0)return;
        object? current=KeyboardInputFixture is {} fixture?fixture.Owner:Host.KeyboardOwner(this);
        if(current is DependencyObject owner&&!KeyboardRouteCurrent(owner))ReleaseAllKeyboardInput(restorePrevious);
    }
    void ActivatePointerEditor(DependencyObject? source)
    {
        if(PlanKeyboardPointer(source) is { } plan)_=RequestKeyboardInput(plan.Owner,plan.Focus);
    }

    // Called after explicit Tools navigation, never by layout/mount. A menu
    // persistence continuation may transfer an existing Tools lease only if
    // the same HWND still has foreground; no late focus stealing after alt-tab.
    void FocusPinnedKeyboardSurface(long? toolsTicket=null)
    {
        if(toolsTicket.HasValue&&(tools==null||!OwnsKeyboardInput(tools,toolsTicket)))return;
        if(ActiveUtilityView is not { } view||!KeyboardUtility(view))
        {
            if(toolsTicket.HasValue&&tools!=null)ReleaseKeyboardInput(tools);
            return;
        }
        IInputElement? target=view switch
        {
            ParallelImageReader=>view,
            ParallelQrPage qr=>qr.Editor,
            ParallelCleanLinkPage link=>link.Input,
            NoteBook=>FindEditor(view),
            // Vault may be collapsed; require an explicit field click.
            _=>null
        };
        _=RequestKeyboardInput(view,target);
    }
    long? BeginExplicitPinKeyboard(PinnedUtility pin)
    {
        if(tools==null||tools.PinnedBlocksImplicitClose)return null;
        bool keyboardPin=pin is PinnedUtility.Notes or PinnedUtility.Qr or PinnedUtility.Ocr or PinnedUtility.CleanLink or PinnedUtility.Dictation;
        object? current=KeyboardInputFixture is {} fixture?fixture.Owner:Host.KeyboardOwner(this);
        // An explicitly selected non-keyboard pin may retire existing
        // input, but must never activate an idle passive window.
        if(!keyboardPin&&(current==null||!OwnsKeyboardInput(current)))return null;
        return RequestKeyboardInput(tools)?KeyboardInputRevision:null;
    }
}
