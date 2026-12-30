using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Widgets;
using T=WinNotch.Settings.OnboardingStateStore;
using Parallel=WinNotch.Widgets.Parallel;

namespace WinNotch.Settings;

public partial class Options
{
    Button? onboardingHelpAction;
    TextBlock? onboardingHelpStatus;
    Func<Task<T.Inspection>>? inspectOnboarding;
    Func<Task<T.Status>>? openOnboarding;
    T.ManualEntry? onboardingEntry;
    long onboardingHelpGeneration;
    bool onboardingHelpBusy,onboardingHelpDetached;
    internal Button? OnboardingHelpAction=>onboardingHelpAction;
    internal long OnboardingHelpEpoch=>onboardingHelpGeneration;
    void BuildOnboardingHelp(StackPanel panel)
    {
        var intro=Caption(Ui.Pick("Короткое знакомство: вкладки, виджеты и настройки. Пример не меняет ваши данные или параметры.",
            "A short tour of sections, widgets and Settings. The preview does not change your data or preferences."));
        intro.TextWrapping=TextWrapping.Wrap;intro.TextTrimming=TextTrimming.None;intro.Margin=new(0,0,0,9);panel.Children.Add(intro);
        onboardingHelpAction=new Button{Content=Ui.Pick("Обучение","Tutorial"),IsEnabled=false,MinHeight=28,HorizontalAlignment=HorizontalAlignment.Left,
            Padding=new(9,3,9,3),Background=Parallel.Ink,Foreground=Brushes.Black,BorderThickness=new(0)};
        onboardingHelpAction.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(onboardingHelpAction,onboardingHelpAction.Content.ToString());
        onboardingHelpAction.Click+=async(_,_)=>await OpenOnboardingHelpAsync();panel.Children.Add(onboardingHelpAction);
        onboardingHelpStatus=Caption(Ui.Pick("Обучение недоступно","Tutorial unavailable"));
        onboardingHelpStatus.TextWrapping=TextWrapping.Wrap;onboardingHelpStatus.TextTrimming=TextTrimming.None;onboardingHelpStatus.Margin=new(0,6,0,0);
        AutomationProperties.SetLiveSetting(onboardingHelpStatus,AutomationLiveSetting.Polite);panel.Children.Add(onboardingHelpStatus);
        DraftChanged+=RefreshOnboardingHelpAction;
        Loaded+=(_,_)=>onboardingHelpDetached=false; Unloaded+=(_,_)=>{onboardingHelpDetached=true;onboardingHelpGeneration++;};
    }
    internal void AttachOnboardingHelp(Func<Task<T.Inspection>> inspect,Func<Task<T.Status>> open)
    {
        inspectOnboarding=inspect;openOnboarding=open;
        if(CurrentCategory==Category.Help)_=RefreshOnboardingHelpAsync();
    }
    void RefreshOnboardingHelpAction()
    {
        if(onboardingHelpAction==null)return;
        string name=onboardingEntry switch
        {
            T.ManualEntry.Start=>Ui.Pick("Начать обучение","Start tutorial"),
            T.ManualEntry.Resume=>Ui.Pick("Продолжить обучение","Resume tutorial"),
            T.ManualEntry.Replay=>Ui.Pick("Повторить обучение","Replay tutorial"),
            _=>Ui.Pick("Обучение","Tutorial")
        };
        onboardingHelpAction.Content=name;AutomationProperties.SetName(onboardingHelpAction,name);
        onboardingHelpAction.IsEnabled=!onboardingHelpBusy&&!BlocksNavigation&&openOnboarding!=null&&onboardingEntry is T.ManualEntry.Start or T.ManualEntry.Resume or T.ManualEntry.Replay;
        onboardingHelpAction.ToolTip=BlocksNavigation?Ui.Pick("Завершите или отмените изменения в настройках","Finish or discard Settings changes"):null;
    }
    internal async Task RefreshOnboardingHelpAsync()
    {
        if(onboardingHelpStatus==null||onboardingHelpBusy||CurrentCategory!=Category.Help)return;
        long generation=++onboardingHelpGeneration;onboardingEntry=null;RefreshOnboardingHelpAction();
        if(inspectOnboarding==null){onboardingHelpStatus.Text=Ui.Pick("Обучение недоступно","Tutorial unavailable");return;}
        onboardingHelpStatus.Text=Ui.Pick("Проверяем состояние обучения…","Checking tutorial progress…");
        T.Inspection? info=null;try{info=await inspectOnboarding();}catch{/* no raw paths in UI */}
        if(generation!=onboardingHelpGeneration||CurrentCategory!=Category.Help||onboardingHelpDetached)return;
        onboardingEntry=info?.ManualEntry??T.ManualEntry.Unavailable;
        onboardingHelpStatus.Text=onboardingEntry==T.ManualEntry.Unavailable?Ui.Pick("Не удалось прочитать состояние обучения. Настройки не изменены.","Could not read tutorial progress. Settings are unchanged."):
            onboardingEntry==T.ManualEntry.Resume?Ui.Pick("Продолжите с подтверждённого шага.","Continue from the confirmed step."):
            Ui.Pick("Можно пропустить или закрыть в любой момент.","Skip or close at any time.");
        RefreshOnboardingHelpAction();SectionHeightChanged?.Invoke();
    }
    internal async Task OpenOnboardingHelpAsync()
    {
        if(onboardingHelpAction?.IsEnabled!=true||onboardingHelpBusy||openOnboarding==null||CurrentCategory!=Category.Help||BlocksNavigation)return;
        long generation=++onboardingHelpGeneration;onboardingHelpBusy=true;RefreshOnboardingHelpAction();
        onboardingHelpStatus!.Text=Ui.Pick("Открываем обучение…","Opening tutorial…");
        T.Status result;try{result=await openOnboarding();}catch{result=T.Status.PersistenceUnavailable;}
        onboardingHelpBusy=false; if(generation!=onboardingHelpGeneration&&!onboardingHelpDetached&&CurrentCategory==Category.Help){_=RefreshOnboardingHelpAsync();return;}
        if(generation!=onboardingHelpGeneration||CurrentCategory!=Category.Help||onboardingHelpDetached)return;
        if(result!=T.Status.Started)
            onboardingHelpStatus.Text=Ui.Pick("Не удалось открыть обучение. Повторите попытку.","Could not open tutorial. Try again.");
        RefreshOnboardingHelpAction();SectionHeightChanged?.Invoke();
    }
}
