using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Windowing;

namespace WinNotch.Widgets;

internal sealed partial class ParallelMonitorLayout
{
    readonly MonitorProfileStore? profileStore;
    readonly StackPanel profileGroup=new(),profileBody=new(){Visibility=Visibility.Collapsed},profileDiff=new();
    readonly ComboBox profileChoices=new();
    readonly TextBox profileName=new(){MaxLength=64,MinHeight=34,FontFamily=Parallel.Font,FontSize=12,
        Padding=new(8,3,8,3),VerticalContentAlignment=VerticalAlignment.Center};
    readonly TextBlock profileStatus=Wrap("",11,Parallel.Muted);
    Button? profileToggle,profileReload,profilePreview,profileSave,profileRemove;
    MonitorProfileStore.Snapshot? profileSnapshot;
    sealed record NamedStage(MonitorProfileStore.Snapshot Snapshot,MonitorLayoutProfile Profile,MonitorLayoutDraft Draft);
    NamedStage? profileStage;
    Guid? removeConfirmation;
    bool profileBusy,profileOpen,updatingProfiles;
    long profileTicket;

    internal Button? ProfilesButton=>profileToggle;
    internal Button? SaveProfileButton=>profileSave;
    internal Button? PreviewProfileButton=>profilePreview;
    internal Button? DeleteProfileButton=>profileRemove;
    internal Button? ReloadProfileButton=>profileReload;
    internal ComboBox ProfileChoices=>profileChoices;
    internal TextBox ProfileName=>profileName;
    internal TextBlock ProfileStatus=>profileStatus;
    internal StackPanel ProfileDiff=>profileDiff;
    internal bool NamedPreviewActive=>profileStage!=null;

    void BuildProfiles()
    {
        if(profileStore==null)return;
        profileGroup.Margin=new(0,6,0,0);
        profileToggle=ActionButton(Ui.Pick("Профили мониторов ›","Display profiles ›"),()=>_=ToggleProfilesAsync(),border:true);
        profileToggle.HorizontalAlignment=HorizontalAlignment.Stretch;profileGroup.Children.Add(profileToggle);
        profileBody.Margin=new(0,6,0,0);profileGroup.Children.Add(profileBody);
        ConfigurePicker(profileChoices,Ui.Pick("Сохранённый профиль","Saved profile"));
        profileChoices.Margin=new(0,0,0,4);profileBody.Children.Add(profileChoices);
        var actions=new WrapPanel{Margin=new(0,0,0,4)};
        profilePreview=ActionButton(Ui.Pick("Предпросмотр","Preview"),()=>_=PreviewProfileAsync(),border:true);
        profileRemove=ActionButton(Ui.Pick("Удалить","Delete"),()=>_=RemoveProfileAsync(),border:true);
        profileReload=ActionButton(Ui.Pick("Обновить список","Reload list"),()=>_=ReloadProfilesAsync(),border:true);
        foreach(var b in new[]{profilePreview,profileRemove,profileReload}){b.Margin=new(0,0,4,3);actions.Children.Add(b);}
        profileBody.Children.Add(actions);
        string label=Ui.Pick("Название нового профиля","New profile name");AutomationProperties.SetName(profileName,label);
        InputField.SetPlaceholder(profileName,label);profileName.ToolTip=label;
        profileName.GotKeyboardFocus+=(_,_)=>profileName.BringIntoView();
        profileSave=ActionButton(Ui.Pick("Сохранить текущую схему","Save current layout"),()=>_=SaveProfileAsync(),border:true);
        profileSave.Margin=new(0,4,0,4);
        profileBody.Children.Add(profileName);profileBody.Children.Add(profileSave);
        profileBody.Children.Add(Wrap(Ui.Pick("Сохранение и предпросмотр не изменяют мониторы.",
            "Saving and previewing do not change displays."),10.5,Parallel.Muted));
        profileStatus.Margin=new(0,4,0,3);AutomationProperties.SetLiveSetting(profileStatus,AutomationLiveSetting.Polite);
        profileBody.Children.Add(profileStatus);profileBody.Children.Add(profileDiff);
        profileChoices.SelectionChanged+=(_,_) =>
        {
            if(updatingProfiles)return;
            ClearNamedStage(true);removeConfirmation=null;SetProfileStatus("");Render();
        };
        profileName.TextChanged+=(_,_)=>UpdateProfileActions();
        panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        Grid.SetRow((UIElement)panes.Children[1],2);Grid.SetRow(profileGroup,1);panes.Children.Add(profileGroup);
    }

    Guid? ChosenProfile=>profileChoices.SelectedItem is ComboBoxItem {Tag:Guid id}?id:null;
    bool CanManageProfiles=>profileStore!=null&&profileOpen&&attached&&!disposed&&!IsBusy&&!controller.ShutdownInProgress&&
        !controller.LastResult.Pending&&overlay.Visibility!=Visibility.Visible;
    bool CanPlanProfile=>CanManageProfiles&&CanEdit&&(draft?.Dirty!=true||profileStage!=null);
    void UpdateProfileActions()
    {
        if(profileToggle==null)return;
        bool manage=CanManageProfiles,loaded=profileSnapshot!=null;
        profileToggle.IsEnabled=attached&&!disposed&&!IsBusy&&!controller.ShutdownInProgress&&!controller.LastResult.Pending;
        profileChoices.IsEnabled=manage&&loaded&&profileChoices.Items.Count>0;
        profilePreview!.IsEnabled=CanPlanProfile&&loaded&&ChosenProfile.HasValue;
        profileReload!.IsEnabled=manage;
        profileRemove!.IsEnabled=manage&&loaded&&ChosenProfile.HasValue;
        profileRemove.Content=removeConfirmation.HasValue?Ui.Pick("Подтвердить удаление","Confirm delete"):Ui.Pick("Удалить","Delete");
        AutomationProperties.SetName(profileRemove,profileRemove.Content.ToString()!);
        profileName.IsEnabled=manage&&loaded;
        profileSave!.IsEnabled=CanPlanProfile&&draft?.Dirty==false&&loaded&&!string.IsNullOrWhiteSpace(profileName.Text)&&
            profileSnapshot!.Profiles.Count<MonitorProfileStore.MaximumProfiles;
        profileSave.ToolTip=loaded&&profileSnapshot!.Profiles.Count>=MonitorProfileStore.MaximumProfiles
            ?Ui.Pick("Достигнут предел сохранённых профилей.","Saved profile limit reached.")
            :Ui.Pick("Сохранить только текущее расположение мониторов.","Save only the current physical layout.");
    }

    void SetProfileStatus(string text,bool warning=false)
    {profileStatus.Text=text;profileStatus.Foreground=warning?Parallel.Warning:Parallel.Muted;}
    void ClearNamedStage(bool reset)
    {
        if(reset&&profileStage!=null&&ReferenceEquals(draft,profileStage.Draft))draft=draft!.Reset();
        profileStage=null;profileDiff.Children.Clear();
    }
    void ManualProfileEdit()
    {
        if(profileStage==null)return;
        ClearNamedStage(false);SetProfileStatus(Ui.Pick("Ручной предпросмотр · профиль не изменён","Custom preview · saved profile unchanged"));
    }
    void InvalidateProfileObservation()
    {
        ++profileTicket;ClearNamedStage(true);removeConfirmation=null;
        if(profileOpen)SetProfileStatus(Ui.Pick("Состояние мониторов изменилось. Предпросмотрите профиль снова.",
            "Display state changed. Preview the profile again."));
    }
    async Task ToggleProfilesAsync()
    {
        if(profileToggle?.IsEnabled!=true)return;
        profileOpen=!profileOpen;profileToggle.Content=profileOpen?Ui.Pick("Профили мониторов ▾","Display profiles ▾"):Ui.Pick("Профили мониторов ›","Display profiles ›");
        AutomationProperties.SetName(profileToggle,profileToggle.Content.ToString()!);
        profileBody.Visibility=profileOpen?Visibility.Visible:Visibility.Collapsed;
        removeConfirmation=null;
        if(!profileOpen){ClearNamedStage(true);SetProfileStatus("");Render();return;}
        Render();await ReloadProfilesAsync();
    }
    bool ProfileWorkCurrent(long ticket)=>attached&&!disposed&&profileOpen&&ticket==profileTicket;
    async Task RunProfileWork(Func<long,Task> work)
    {
        if(!CanManageProfiles)return;
        profileBusy=true;long ticket=++profileTicket;Render();
        try{await work(ticket);}
        catch(MonitorProfileConflictException)
        {
            if(ProfileWorkCurrent(ticket))
            {
                ClearNamedStage(true);profileSnapshot=null;SetProfileStatus(Ui.Pick("Список профилей изменился. Обновите список.",
                    "Saved profiles changed. Reload the list."),true);
            }
        }

        catch(Exception)
        {
            if(ProfileWorkCurrent(ticket))
            {
                ClearNamedStage(true);profileSnapshot=null;SetProfileStatus(Ui.Pick("Не удалось проверить список профилей. Обновите список. Мониторы не изменены.",
                    "Could not verify profiles. Reload the list. Displays were not changed."),true);
            }
        }
        finally
        {
            profileBusy=false;
            if(attached&&!disposed){Render();KickRead();}
        }
    }

    void SetProfileChoices(MonitorProfileStore.Snapshot value,Guid? preferred)
    {
        profileSnapshot=value;updatingProfiles=true;
        try
        {
            profileChoices.Items.Clear();
            foreach(var p in value.Profiles)
            {
                var item=new ComboBoxItem{Content=p.Name,Tag=p.Id,ToolTip=p.Name};
                AutomationProperties.SetName(item,p.Name);profileChoices.Items.Add(item);
            }
            profileChoices.SelectedItem=profileChoices.Items.OfType<ComboBoxItem>().FirstOrDefault(c=>c.Tag is Guid id&&id==preferred)
                ??profileChoices.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }
        finally{updatingProfiles=false;}
    }

    internal Task ReloadProfilesAsync()
    {
        if(!CanManageProfiles)return Task.CompletedTask;
        var chosen=ChosenProfile;ClearNamedStage(true);removeConfirmation=null;
        return RunProfileWork(async ticket=>
        {
            var loaded=await Task.Run(profileStore!.Read);
            if(!ProfileWorkCurrent(ticket))return;
            SetProfileChoices(loaded,chosen);SetProfileStatus(loaded.Profiles.Count==0?Ui.Pick("Нет сохранённых профилей.","No saved profiles."):"");
        });
    }

    async Task<MonitorLayoutController.ProfileObservation?> FreshProfileObservation(long ticket)
    {
        MonitorLayoutController.ProfileObservation proof;
        try{proof=await controller.ReadProfileAsync();}
        catch(Exception)
        {
            if(ProfileWorkCurrent(ticket))SetProfileStatus(Ui.Pick("Не удалось прочитать мониторы. Обновите список мониторов.","Could not read displays. Refresh displays."),true);
            return null;
        }
        if(!ProfileWorkCurrent(ticket)||!ReferenceEquals(proof.Outcome,controller.LastResult)||controller.ShutdownInProgress||
            controller.LastResult.Pending)return null;
        if(proof.Draft==null||proof.ReadProof==null)
        {
            SetProfileStatus(ProfileRefusal(MonitorProfileStatus.SnapshotUnsettled),true);return null;
        }
        return proof;
    }

    internal Task SaveProfileAsync()
    {
        if(profileSave?.IsEnabled!=true||!CanPlanProfile||profileSnapshot is not {} expected||draft is not {Dirty:false} before)
            return Task.CompletedTask;
        string name=profileName.Text;
        if(expected.Profiles.Any(p=>string.Equals(p.Name,name.Trim(),StringComparison.OrdinalIgnoreCase)))
        {SetProfileStatus(Ui.Pick("Название уже занято.","Profile name already used."),true);Render();return Task.CompletedTask;}
        return RunProfileWork(async ticket=>
        {
            var proof=await FreshProfileObservation(ticket);if(proof==null)return;
            var fresh=proof.Draft!;
            if(!before.Original.SameLayout(fresh.Original))
            {
                draft=fresh;SetProfileStatus(Ui.Pick("Расположение изменилось. Проверьте текущую схему и сохраните снова.",
                    "Displays changed. Review the current layout and save again."),true);return;
            }
            var capture=MonitorLayoutProfile.Capture(Guid.NewGuid(),name,fresh,proof.ReadProof!,false);
            if(capture.Profile is not {} profile){SetProfileStatus(ProfileRefusal(capture.Status),true);return;}
            var saved=await Task.Run(()=>profileStore!.Add(expected,profile));
            if(!ProfileWorkCurrent(ticket))return;
            SetProfileChoices(saved,profile.Id);profileName.Clear();SetProfileStatus(Ui.Pick("Текущая схема сохранена.","Current layout saved."));
        });
    }

    internal Task PreviewProfileAsync()
    {
        if(profilePreview?.IsEnabled!=true||!CanPlanProfile||profileSnapshot is not {} expected||ChosenProfile is not {} id)
            return Task.CompletedTask;
        var selectedProfile=expected.Profiles.Single(p=>p.Id==id);
        ClearNamedStage(true);removeConfirmation=null;
        return RunProfileWork(async ticket=>
        {
            var latest=await Task.Run(profileStore!.Read);
            if(!ProfileWorkCurrent(ticket))return;
            if(latest.Revision!=expected.Revision)throw new MonitorProfileConflictException();
            var proof=await FreshProfileObservation(ticket);if(proof==null)return;
            var fresh=proof.Draft!;draft=fresh;transientResult=null;previewError=null;
            var plan=selectedProfile.Plan(fresh,proof.ReadProof!,false);
            if(plan.Status is not (MonitorProfileStatus.PreviewReady or MonitorProfileStatus.AlreadyActive))
            {SetProfileStatus(ProfileRefusal(plan.Status),true);return;}
            if(plan.Status==MonitorProfileStatus.AlreadyActive)
            {SetProfileStatus(Ui.Pick("Текущая схема уже соответствует профилю.","Current layout already matches this profile."));return;}
            draft=fresh.StageExactProfile(plan);profileStage=new(expected,selectedProfile,draft);
            SetProfileStatus(Ui.Pick("Предпросмотр · ","Preview · ")+selectedProfile.Name);
            var numbers=fresh.Original.Tiles.Select((t,i)=>(t.Id,Number:i+1)).ToDictionary(x=>x.Id,x=>x.Number);
            foreach(var change in plan.Changes)
            {
                var row=new StackPanel{Margin=new(0,0,0,4)};
                row.Children.Add(Wrap(Ui.Pick("Монитор ","Display ")+numbers[change.Before.Id],12,Parallel.Ink,true));
                row.Children.Add(Wrap(Ui.Pick("Сейчас: ","Current: ")+ProfilePlacement(change.Before),11,Parallel.Muted));
                row.Children.Add(Wrap(Ui.Pick("По профилю: ","Preview: ")+ProfilePlacement(change.After),11,Parallel.Codex));
                profileDiff.Children.Add(row);
            }
        });
    }
    static string ProfilePlacement(MonitorProfilePlacement p)=>$"{p.Bounds.Width} × {p.Bounds.Height} · {(int)p.Rotation}° · ({p.Bounds.X}, {p.Bounds.Y})";
    static string ProfileRefusal(MonitorProfileStatus state)=>state switch
    {
        MonitorProfileStatus.InvalidProfile=>Ui.Pick("Введите обычное название (до 64 символов).","Enter a plain name (up to 64 characters)."),
        MonitorProfileStatus.SnapshotUnsettled=>Ui.Pick("Текущее состояние мониторов не подтверждено. Завершите изменение и обновите список мониторов.","Current display state is unverified. Settle the change and refresh displays."),
        MonitorProfileStatus.LayoutUnavailable=>Ui.Pick("Не удалось подтвердить текущую схему.","Current display layout is unavailable."),
        MonitorProfileStatus.TargetsChanged=>Ui.Pick("Набор подключённых мониторов изменился.","Connected displays differ from this profile."),
        MonitorProfileStatus.PrimaryChanged=>Ui.Pick("Основной монитор изменился.","Primary display has changed."),
        MonitorProfileStatus.ModeChanged=>Ui.Pick("Режим или разрешение монитора изменились.","Display mode or resolution has changed."),
        MonitorProfileStatus.RotationUnavailable=>Ui.Pick("Поворот монитора сейчас недоступен.","Display rotation is currently unavailable."),
        _=>Ui.Pick("Безопасный предпросмотр недоступен.","Safe preview unavailable.")
    };

    internal Task RemoveProfileAsync()
    {
        if(profileRemove?.IsEnabled!=true||!CanManageProfiles||profileSnapshot is not {} expected||ChosenProfile is not {} id)
            return Task.CompletedTask;
        if(removeConfirmation!=id)
        {
            removeConfirmation=id;SetProfileStatus(Ui.Pick("Удалить этот профиль? Расположение мониторов не изменится.",
                "Delete this profile? Display arrangement will not change."));Render();return Task.CompletedTask;
        }
        removeConfirmation=null;
        return RunProfileWork(async ticket=>
        {
            var saved=await Task.Run(()=>profileStore!.Remove(expected,id));
            if(!ProfileWorkCurrent(ticket))return;
            ClearNamedStage(true);SetProfileChoices(saved,null);SetProfileStatus(Ui.Pick("Профиль удалён.","Profile deleted."));
        });
    }

    async Task ApplyNamedProfileAsync(NamedStage stage,MonitorLayoutDraft current)
    {
        bool verified=false;
        await RunProfileWork(async ticket=>
        {
            var latest=await Task.Run(profileStore!.Read);
            if(!ProfileWorkCurrent(ticket))return;
            if(latest.Revision!=stage.Snapshot.Revision||!latest.Profiles.Any(p=>p.Id==stage.Profile.Id))throw new MonitorProfileConflictException();
            verified=true;
        });
        if(verified&&CanEdit&&ReferenceEquals(profileStage,stage)&&ReferenceEquals(draft,current)&&
            ReferenceEquals(stage.Draft,current))await OperateAsync(()=>controller.ApplyAsync(current));
    }

    void ProfilesDetached()
    {
        ++profileTicket;ClearNamedStage(true);profileSnapshot=null;removeConfirmation=null;
        profileOpen=false;profileBody.Visibility=Visibility.Collapsed;
        if(profileToggle!=null)profileToggle.Content=Ui.Pick("Профили мониторов ›","Display profiles ›");
    }
}
