using System.Windows.Threading;
using WinNotch.Settings;
using T=WinNotch.Settings.OnboardingStateStore;

namespace WinNotch.Widgets;

// The actual canonical shell owns one admitted guide. No automatic window,
// keyboard activation, preview preference write, account or utility action.
internal sealed class OnboardingShellHost:IDisposable
{
    readonly Capsule shell;
    readonly T store;
    readonly OnboardingStartupAdmission admission;
    readonly Func<GuideContext> context;
    readonly Func<bool> blocked,visible;
    OnboardingGuideAdapter? active;
    Task retirement=Task.CompletedTask;
    long generation;
    bool opening,mounting,disposed;
    internal ParallelOnboardingPage? ActivePage=>active?.Page;
    internal OnboardingShellHost(Capsule shell,T store,OnboardingStartupAdmission admission,Func<GuideContext> context,Func<bool> blocked,Func<bool>? visible=null)
    {
        this.shell=shell;this.store=store;this.admission=admission;this.context=context;this.blocked=blocked;this.visible=visible??(()=>shell.IsVisible);
        shell.ExplicitOnboardingEntry+=OfferFirstRun;shell.ModeChanged+=CheckMountedRoute;
        shell.IsVisibleChanged+=VisibilityChanged;shell.Closed+=WindowClosed;
    }
    void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)=>CheckMountedRoute();
    void WindowClosed(object? sender,EventArgs e)=>Dispose();
    bool Safe(FrameworkElement? expected)=>!disposed&&visible()&&!blocked()&&shell.OnboardingRouteSafe(expected);
    long CurrentEpoch()=>!disposed&&(mounting||active is{} current&&Safe(current.Page))?generation:long.MinValue;
    // Only the real general capsule click raises this event. Direct widget
    // actions retain their selected route; launch, hover/focus and programmatic
    // expansion do not claim a first-run reservation.
    void OfferFirstRun()
    {
        if(opening||active!=null||!retirement.IsCompleted||!Safe(null))return;
        var reserved=admission.TakeReserved(explicitEntry:true,mayPresent:true);
        if(reserved!=null)Mount(reserved,null,null);
    }
    internal void AttachHelp(Options options)=>options.AttachOnboardingHelp(store.InspectAsync,()=>OpenFromHelpAsync(options));
    internal async Task<T.Status> OpenFromHelpAsync(Options options)
    {
        if(opening||active!=null||options.CurrentCategory!=Options.Category.Help||!Safe(options))return T.Status.NotEligible;
        opening=true;long request=++generation,helpEpoch=options.OnboardingHelpEpoch;
        bool StillRequested()=>generation==request&&options.OnboardingHelpEpoch==helpEpoch&&options.CurrentCategory==Options.Category.Help&&Safe(options);
        try
        {
            await retirement;
            if(!StillRequested())return T.Status.NotEligible;
            if(admission.TakeReserved(explicitEntry:true,mayPresent:true) is{} reserved)
                return Mount(reserved,null,options)?T.Status.Started:T.Status.NotEligible;
            var result=await store.BeginManualAsync();
            // Never mount an asynchronously completed request after a different
            // page/category or configuration, even if it returns to Help.
            if(!StillRequested())
            {
                if(result.Status==T.Status.Started&&result.Session is{} owned)
                    await OnboardingViewLifetime.CloseOwnedAsync(owned,store.ApplyAsync);
                return T.Status.NotEligible;
            }
            if(result.Status!=T.Status.Started||result.Session==null)return result.Status;
            return Mount(result.Session,result,options)?T.Status.Started:T.Status.NotEligible;
        }
        finally{opening=false;}
    }
    bool Mount(T.Session session,T.Result? manual,Options? source)
    {
        if(!Safe(source)) {retirement=OnboardingViewLifetime.CloseOwnedAsync(session,store.ApplyAsync);return false;}
        long epoch=++generation;mounting=true;
        OnboardingGuideAdapter? adapter=null;
        try
        {
            adapter=manual==null?OnboardingGuideAdapter.FromReserved(session,context(),epoch,CurrentEpoch,store.ApplyAsync):
                OnboardingGuideAdapter.FromManual(manual,context(),epoch,CurrentEpoch,store.ApplyAsync);
            if(adapter==null){retirement=OnboardingViewLifetime.CloseOwnedAsync(session,store.ApplyAsync);return false;}
            active=adapter;adapter.Page.Dismissed+=()=>Retire(adapter);
            if(!adapter.PresentationValid){Retire(adapter);return false;}
            if(source==null)
                shell.OpenPage(Ui.Pick("Обучение","Tutorial"),adapter.Page,()=>false);
            else
            {
                // Transfer only a still-current Settings keyboard lease. An
                // asynchronous Help result cannot reactivate after alt-tab.
                var keyboard=shell.BeginSettingsKeyboardReopen(source);using var scope=keyboard.Scope;
                shell.OpenPage(Ui.Pick("Обучение","Tutorial"),adapter.Page,keyboard.Admission);
            }
        }
        catch
        {
            if(adapter!=null)Retire(adapter);else retirement=OnboardingViewLifetime.CloseOwnedAsync(session,store.ApplyAsync);
            return false;
        }
        finally{mounting=false;}
        if(active!=adapter||!adapter.PresentationValid||!Safe(adapter.Page)){Retire(adapter);return false;}
        return true;
    }
    void CheckMountedRoute()
    {
        if(!mounting&&active is{} current&&!Safe(current.Page))Retire(current);
    }
    void Retire(OnboardingGuideAdapter adapter)
    {
        if(!ReferenceEquals(active,adapter))return;
        active=null;generation++;
        retirement=adapter.RetireAsync();
        // ClosePage itself disposes the guide. Defer shell cleanup so the
        // surrounding route change can finish without recursive ClosePage.
        if(!disposed)shell.Dispatcher.BeginInvoke(()=>{
            if(!disposed&&ReferenceEquals(shell.PageScroll.Content,adapter.Page)&&shell.PageOpen)shell.ClosePage();
        },DispatcherPriority.Normal);
    }
    internal void InvalidateConfiguration()
    {
        if(opening)generation++;
        if(active is{} current)Retire(current);
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;generation++;
        shell.ExplicitOnboardingEntry-=OfferFirstRun;shell.ModeChanged-=CheckMountedRoute;
        shell.IsVisibleChanged-=VisibilityChanged;shell.Closed-=WindowClosed;
        if(active is{} current)Retire(current);
        _=admission.AbandonAsync();
    }
}
