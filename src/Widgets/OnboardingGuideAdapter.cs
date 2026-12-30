using T=WinNotch.Settings.OnboardingStateStore;
using WinNotch.Settings;

namespace WinNotch.Widgets;

// Dormant bridge only: the eventual host supplies an explicitly admitted
// Session, exact WPF route epoch and the single owned store's ApplyAsync.
// This type does not discover a profile, start admission, open a window,
// perform an actual focus/hotkey operation or read/write normal preferences.
internal sealed class OnboardingGuideAdapter
{
    readonly OnboardingViewLifetime lifetime;
    readonly Guid ownerId;
    readonly long epoch;
    readonly Func<long> currentEpoch;
    bool retired;
    internal ParallelOnboardingPage Page{get;}
    internal bool PresentationValid=>OwnsPresentation();
    internal T.Session? Current=>OwnsPresentation()?lifetime.Current:null;

    OnboardingGuideAdapter(T.Session initial,GuideContext context,long routeEpoch,Func<long> routeGeneration,
        Func<T.Session,T.Action,Task<T.Result>> apply)
    {
        ownerId=initial.Id;epoch=routeEpoch;currentEpoch=routeGeneration??throw new ArgumentNullException(nameof(routeGeneration));
        lifetime=new(initial,apply??throw new ArgumentNullException(nameof(apply)));
        Page=new ParallelOnboardingPage(Map(initial),context,ApplyAsync,OwnsPresentation);
        Page.Dismissed+=OnPageDismissed;
    }
    static bool Valid(T.Session? session)
    {
        if(session is not{Id:var id,Sequence:0,Progress:{}}||id==Guid.Empty||!Enum.IsDefined(session.CurrentStep))return false;
        bool pending=session.Progress.Outcome==T.Outcome.Pending&&session.Progress.CurrentStep==session.CurrentStep;
        return session.Kind switch
        {
            T.SessionKind.FirstRun or T.SessionKind.ManualStart=>pending&&session.CurrentStep==T.Step.Capsule,
            T.SessionKind.Resume=>pending,
            T.SessionKind.Replay=>session.CurrentStep==T.Step.Capsule&&session.Progress.Outcome is T.Outcome.Completed or T.Outcome.Skipped&&session.Progress.CurrentStep==null,
            _=>false
        };
    }
    // Only the real unclaimed FirstRun reservation taken after explicit safe
    // admission may use this constructor. No reservation is fabricated here.
    internal static OnboardingGuideAdapter? FromReserved(T.Session? session,GuideContext sample,long epoch,Func<long> routeEpoch,
        Func<T.Session,T.Action,Task<T.Result>> apply)=>Valid(session)&&session!.Kind==T.SessionKind.FirstRun&&session.CurrentStep==T.Step.Capsule?
            new(session,sample,epoch,routeEpoch,apply):null;
    internal static OnboardingGuideAdapter? FromManual(T.Result result,GuideContext sample,long epoch,Func<long> routeEpoch,
        Func<T.Session,T.Action,Task<T.Result>> apply)=>result.Status==T.Status.Started&&Valid(result.Session)&&result.Session!.Kind!=T.SessionKind.FirstRun&&
            result.Progress==result.Session.Progress?new(result.Session,sample,epoch,routeEpoch,apply):null;

    static GuideCursor Map(T.Session session)=>new(session.Id,session.Sequence,session.CurrentStep switch
    {
        T.Step.Capsule=>GuideStep.Capsule,T.Step.Personalize=>GuideStep.Personalize,T.Step.Overlay=>GuideStep.QuickAccess,
        _=>throw new ArgumentOutOfRangeException(nameof(session))
    });
    static T.Action Map(GuideAction action)=>action switch
    {
        GuideAction.Next=>T.Action.Next,GuideAction.Back=>T.Action.Back,GuideAction.Done=>T.Action.Done,
        GuideAction.Skip=>T.Action.Skip,GuideAction.Close=>T.Action.Close,_=>throw new ArgumentOutOfRangeException(nameof(action))
    };
    bool OwnsPresentation()
    {
        if(retired||!lifetime.PresentationValid)return false;
        try{return epoch==currentEpoch();}catch{return false;}
    }
    async Task<GuideReply> ApplyAsync(GuideCursor expected,GuideAction action)
    {
        // A deferred Close can carry the last displayed, older sequence. The
        // lifetime owns the latest confirmed same-ID session, not that cursor.
        if(expected.Id!=ownerId)return new(expected,false);
        if(action==GuideAction.Close)
        {
            retired=true;await lifetime.CloseAsync();return new(expected,true,true);
        }
        if(!OwnsPresentation())
        {
            await RetireAsync();return new(expected,false);
        }
        if(lifetime.Current is not{} session||Map(session)!=expected||!Enum.IsDefined(action))return new(expected,false);
        var result=await lifetime.SubmitAsync(session,Map(action));
        // Check before returning to WPF, AND ParallelOnboardingPage rechecks
        // owner epoch immediately before rendering its Dispatcher continuation.
        if(!OwnsPresentation())
        {
            await RetireAsync();return new(expected,false);
        }
        if(result is{Status:T.Status.Changed,Session:{ } changed}&&changed.Id==ownerId)return new(Map(changed),true);
        if(result is{Session:null}&&((action==GuideAction.Done&&result.Status==T.Status.Completed)||
            (action==GuideAction.Skip&&result.Status is T.Status.Skipped or T.Status.Closed)))
            return new(expected,true,true);
        return new(expected,false);
    }
    void OnPageDismissed()
    {
        // Immediate retirement invalidates presentation even when a write is
        // held. CloseAsync is idempotent and waits only our admitted action.
        retired=true;_=lifetime.CloseAsync();
    }
    internal async Task RetireAsync()
    {
        Page.Dispatcher.VerifyAccess();retired=true;
        var closing=lifetime.CloseAsync();var dismiss=Page.DismissAsync();
        await Task.WhenAll(closing,dismiss);
    }
    // The adapter cannot acquire an OS focus lease. An explicitly requested
    // entry may delegate to the future host's authorized input/focus boundary;
    // a passive offer, retired or stale route cannot call this callback.
    internal bool TryRequestKeyboardEntry(bool explicitEntry,Func<FrameworkElement,bool> request)
    {
        Page.Dispatcher.VerifyAccess();
        if(!explicitEntry||Page.Closed||Page.Busy||!OwnsPresentation())return false;
        return request(Page.SkipButton);
    }
}