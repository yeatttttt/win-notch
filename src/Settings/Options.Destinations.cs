using System.Windows.Controls;
using System.Windows.Automation;
using WinNotch.Voice;
using WinNotch.Widgets;
using Parallel=WinNotch.Widgets.Parallel;

namespace WinNotch.Settings;

public partial class Options
{
    readonly Func<Task<ObsidianNotes.VaultSettingSnapshot>> vaultReader;
    readonly Func<ObsidianNotes.VaultSettingSnapshot,string,Task<ObsidianNotes.VaultSettingSnapshot>> vaultPersist;
    readonly Func<Task<string>> cityReader;
    readonly Func<string,string,Task<string>> cityPersist;
    ObsidianNotes.VaultSettingSnapshot? vaultBaseline;
    bool vaultReadAttempted,destinationBinding,vaultRecovery,cityRecovery,vaultConflict,cityConflict;
    internal TextBox? VaultInput {get;private set;}
    internal TextBox? CityInput {get;private set;}
    internal Button? VaultApply {get;private set;}
    internal Button? CityApply {get;private set;}
    Button? vaultReload,cityReload;
    TextBlock? vaultStatus,cityStatus;
    bool VaultDirty=>vaultBaseline!=null&&VaultInput!=null&&!string.Equals(VaultDraft(),vaultBaseline.Value,StringComparison.Ordinal);
    bool CityDirty=>CityInput!=null&&!string.Equals(CityInput.Text.Trim(),city,StringComparison.Ordinal);
    internal bool HasDestinationDraft=>VaultDirty||CityDirty;
    string VaultDraft()=>VaultInput?.Text.Trim().Trim('"')??"";
    internal sealed record DestinationReopen(ObsidianNotes.VaultSettingSnapshot? Vault,string? VaultDraft,string? CityExpected,string? CityDraft,bool VaultRecovery=false,bool CityRecovery=false,bool VaultConflict=false,bool CityConflict=false);
    DestinationReopen CaptureDestinations(bool preserve)=>new(
        preserve&&VaultDirty?vaultBaseline:null,preserve&&VaultDirty?VaultInput?.Text:null,
        preserve&&CityDirty?city:null,preserve&&CityDirty?CityInput?.Text:null,preserve&&vaultRecovery,preserve&&cityRecovery,preserve&&vaultConflict,preserve&&cityConflict);
    void RestoreDestinations(DestinationReopen state)
    {
        if(VaultInput==null||CityInput==null)return;
        destinationBinding=true;
        try
        {
            if(state.Vault!=null){vaultBaseline=state.Vault;vaultReadAttempted=true;VaultInput.Text=state.VaultDraft??state.Vault.Value;VaultInput.IsEnabled=true;}
            if(state.CityExpected!=null){city=state.CityExpected;if(initialDraft!=null)initialDraft=initialDraft with{City=city};CityInput.Text=state.CityDraft??city;}
            vaultRecovery=state.VaultRecovery;cityRecovery=state.CityRecovery;vaultConflict=state.VaultConflict;cityConflict=state.CityConflict;
            if(vaultRecovery)SetVaultStatus(Ui.Pick("Прочитайте сохранённый путь. Ваш черновик останется.","Read the saved path. Your draft will remain."),true);
            if(cityRecovery)SetCityStatus(Ui.Pick("Прочитайте сохранённый город. Ваш черновик останется.","Read the saved city. Your draft will remain."),true);
        }
        finally{destinationBinding=false;RefreshDestinationState();}
    }

    void BuildDestinationSettings(StackPanel panel)
    {
        var title=Parallel.Text(Ui.Pick("Хранилище заметок","Note storage"),13,Parallel.Ink,true);
        title.Margin=new(0,12,0,4);panel.Children.Add(title);
        var local=Caption(Ui.Pick("Ручные заметки хранятся локально. Диктовку можно сохранять в Obsidian; при недоступности папки текст останется в локальных заметках.",
            "Manual notes are local. Dictation can save to Obsidian; if the folder is unavailable, the transcript stays in local notes."));
        local.TextWrapping=TextWrapping.Wrap;local.TextTrimming=TextTrimming.None;panel.Children.Add(local);
        VaultInput=new TextBox{FontFamily=Parallel.Font,FontSize=12,MinHeight=30,Margin=new(0,5,0,4),IsEnabled=false};
        InputField.SetPlaceholder(VaultInput,Ui.Pick("Путь к хранилищу Obsidian (необязательно)","Obsidian vault path (optional)"));
        AutomationProperties.SetName(VaultInput,Ui.Pick("Путь к хранилищу Obsidian","Obsidian vault path"));
        panel.Children.Add(VaultInput);
        VaultApply=DestinationButton(Ui.Pick("Применить путь","Apply path"),async()=>await ApplyVaultAsync());
        vaultReload=DestinationButton(Ui.Pick("Прочитать сохранённый путь","Read saved path"),async()=>await ReadDestinationsAsync(true));
        vaultStatus=Caption(Ui.Pick("Чтение пути…","Reading vault path…"));vaultStatus.TextWrapping=TextWrapping.Wrap;vaultStatus.TextTrimming=TextTrimming.None;
        AddDestinationButtons(panel,vaultStatus,vaultReload,VaultApply);

        var weatherTitle=Parallel.Text(Ui.Pick("Город прогноза","Forecast city"),13,Parallel.Ink,true);
        weatherTitle.Margin=new(0,12,0,4);panel.Children.Add(weatherTitle);
        CityInput=new TextBox{Text=city,FontFamily=Parallel.Font,FontSize=12,MinHeight=30,MaxLength=100,Margin=new(0,3,0,4)};
        InputField.SetPlaceholder(CityInput,Ui.Pick("Город и страна","City and country"));
        AutomationProperties.SetName(CityInput,Ui.Pick("Город прогноза","Forecast city"));panel.Children.Add(CityInput);
        CityApply=DestinationButton(Ui.Pick("Применить город","Apply city"),async()=>await ApplyCityAsync());
        cityReload=DestinationButton(Ui.Pick("Прочитать сохранённый город","Read saved city"),async()=>await ReloadCityAsync());
        cityStatus=Caption(city.Length==0?Ui.Pick("Прогноз отключён: город не задан.","Forecast off: city not set."):Ui.Pick("Пустое поле отключает прогноз.","An empty field turns the forecast off."));
        cityStatus.TextWrapping=TextWrapping.Wrap;cityStatus.TextTrimming=TextTrimming.None;
        AddDestinationButtons(panel,cityStatus,cityReload,CityApply);
        foreach(var field in new[]{VaultInput,CityInput})field.TextChanged+=(_,_)=>{if(!destinationBinding){RefreshDestinationState();DraftChanged?.Invoke();}};
        DraftChanged+=RefreshDestinationButtons;
        Loaded+=async (_,_)=>await ReadDestinationsAsync();
        RefreshDestinationButtons();
    }
    Button DestinationButton(string label,Func<Task> run)
    {
        var button=new Button{Content=label,MinHeight=26,Padding=new(6,3,6,3),Margin=new(0,0,5,3),FontSize=11};
        AutomationProperties.SetName(button,label);button.Click+=async (_,_)=>await run();return button;
    }
    static void AddDestinationButtons(StackPanel panel,TextBlock status,Button reload,Button apply)
    {
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        actions.Children.Add(reload);actions.Children.Add(apply);panel.Children.Add(status);panel.Children.Add(actions);
    }
    void RefreshDestinationButtons()
    {
        bool ready=!shutdownEditingBlocked&&!IsSaving&&!HasOrdinaryChanges;
        if(VaultApply!=null)VaultApply.IsEnabled=ready&&VaultDirty&&!vaultConflict;
        if(vaultReload!=null){vaultReload.Visibility=vaultRecovery?Visibility.Visible:Visibility.Collapsed;vaultReload.IsEnabled=ready&&vaultRecovery;}
        if(CityApply!=null)CityApply.IsEnabled=ready&&CityDirty&&!cityConflict;
        if(cityReload!=null){cityReload.Visibility=cityRecovery?Visibility.Visible:Visibility.Collapsed;cityReload.IsEnabled=ready&&cityRecovery;}
    }
    void RefreshDestinationState()
    {
        if(!vaultRecovery&&vaultStatus!=null&&vaultBaseline!=null)SetVaultStatus(VaultDirty?Ui.Pick("Путь не применён.","Path not applied."):vaultBaseline.Value.Length==0?Ui.Pick("Диктовка сохраняется локально.","Dictation uses local notes."):Ui.Pick("Путь сохранён.","Path saved."));
        if(!cityRecovery&&cityStatus!=null)SetCityStatus(CityDirty?Ui.Pick("Город не применён.","City not applied."):city.Length==0?Ui.Pick("Прогноз отключён.","Forecast is off."):Ui.Pick("Город сохранён.","City saved."));
        RefreshDestinationButtons();
    }
    void SetVaultStatus(string message,bool error=false){if(vaultStatus!=null){vaultStatus.Text=message;vaultStatus.Foreground=error?Parallel.Danger:Parallel.Muted;}}
    void SetCityStatus(string message,bool error=false){if(cityStatus!=null){cityStatus.Text=message;cityStatus.Foreground=error?Parallel.Danger:Parallel.Muted;}}
    internal async Task<bool> ReadDestinationsAsync(bool explicitReload=false)
    {
        if(VaultInput==null||vaultReadAttempted&&!explicitReload||shutdownEditingBlocked||IsSaving||HasOrdinaryChanges)return false;
        var retained=explicitReload&&VaultDirty?VaultInput.Text:null;
        vaultReadAttempted=true;IsSaving=explicitReload;RefreshDirty();if(explicitReload)IsEnabled=false;
        try
        {
            var snapshot=await vaultReader();
            vaultBaseline=snapshot;vaultRecovery=vaultConflict=false;destinationBinding=true;
            try{VaultInput.Text=retained??snapshot.Value;VaultInput.IsEnabled=true;}finally{destinationBinding=false;}
            if(retained!=null)SetVaultStatus(Ui.Pick($"Сохранённый путь: {(snapshot.Value.Length==0?"локальные заметки":snapshot.Value)}. Черновик сохранён; примените только при необходимости.",$"Saved path: {(snapshot.Value.Length==0?"local notes":snapshot.Value)}. Draft kept; apply only if intended."));
            else SetVaultStatus(snapshot.Value.Length==0?Ui.Pick("Диктовка сохраняется в локальные заметки.","Dictation uses local notes."):
                Ui.Pick("Путь сохранён. Доступность проверяется при диктовке.","Path saved. Availability is checked during dictation."));
            return true;
        }
        catch(Exception ex)
        {
            Trace.TraceWarning(ex.Message);vaultRecovery=true;SetVaultStatus(Ui.Pick("Не удалось прочитать путь. Прочитайте сохранённый путь; черновик останется.","Could not read the vault path. Read saved path; your draft will remain."),true);
            if(vaultBaseline==null)VaultInput.IsEnabled=false;
            return false;
        }
        finally{if(explicitReload){IsSaving=false;IsEnabled=true;}RefreshDirty();}
    }
    internal async Task<bool> ApplyVaultAsync()
    {
        if(vaultConflict||!VaultDirty||vaultBaseline==null||VaultInput==null||shutdownEditingBlocked||IsSaving||HasOrdinaryChanges)return false;
        string draft=VaultDraft();var expected=vaultBaseline;
        IsSaving=true;IsEnabled=false;SetVaultStatus(Ui.Pick("Сохранение пути…","Saving path…"));RefreshDirty();
        try
        {
            var saved=await vaultPersist(expected,draft);
            vaultBaseline=saved;vaultRecovery=false;destinationBinding=true;
            try{VaultInput.Text=saved.Value;}finally{destinationBinding=false;}
            SetVaultStatus(saved.Value.Length==0?Ui.Pick("Диктовка сохраняется локально. Заметки не перемещены.","Dictation uses local notes. Existing notes were not moved."):
                Ui.Pick("Путь сохранён. Существующие заметки не перемещены.","Path saved. Existing notes were not moved."));
            return true;
        }
        catch(Exception ex)
        {
            Trace.TraceWarning(ex.Message);vaultRecovery=true;vaultConflict=ex is ObsidianNotes.VaultSettingConflictException;SetVaultStatus(vaultConflict?
                Ui.Pick("Путь изменён в другом месте. Прочитайте сохранённый путь; черновик останется.","Vault path changed elsewhere. Read saved path; your draft will remain."):
                Ui.Pick("Путь не сохранён. Укажите полный путь или повторите.","Path not saved. Enter an absolute path or try again."),true);return false;
        }
        finally{IsSaving=false;IsEnabled=true;RefreshDirty();}
    }
    internal async Task<bool> ApplyCityAsync()
    {
        if(cityConflict||!CityDirty||CityInput==null||shutdownEditingBlocked||IsSaving||HasOrdinaryChanges)return false;
        var expected=city;var desired=CityInput.Text.Trim();
        IsSaving=true;IsEnabled=false;SetCityStatus(Ui.Pick("Сохранение города…","Saving city…"));RefreshDirty();
        try
        {
            var saved=await cityPersist(expected,desired);cityRecovery=cityConflict=false;BindSavedCity(saved);
            SetCityStatus(saved.Length==0?Ui.Pick("Прогноз отключён.","Forecast is off."):Ui.Pick("Город сохранён.","City saved."));return true;
        }
        catch(Exception ex)
        {
            Trace.TraceWarning(ex.Message);cityRecovery=true;cityConflict=ex is Preferences.SettingsConflictException;SetCityStatus(cityConflict?
                Ui.Pick("Город изменён в другом месте. Прочитайте сохранённый город; черновик останется.","City changed elsewhere. Read saved city; your draft will remain."):
                Ui.Pick("Город не сохранён. Повторите.","City not saved. Try again."),true);return false;
        }
        finally{IsSaving=false;IsEnabled=true;RefreshDirty();}
    }
    async Task<bool> ReloadCityAsync()
    {
        if(CityInput==null||shutdownEditingBlocked||IsSaving||HasOrdinaryChanges)return false;
        string? retained=CityDirty?CityInput.Text:null;
        IsSaving=true;IsEnabled=false;RefreshDirty();
        try{var saved=await cityReader();BindSavedCity(saved);cityRecovery=cityConflict=false;
            if(retained!=null){destinationBinding=true;try{CityInput.Text=retained;}finally{destinationBinding=false;}
                SetCityStatus(Ui.Pick($"Сохранённый город: {(saved.Length==0?"прогноз отключён":saved)}. Черновик сохранён; примените только при необходимости.",$"Saved city: {(saved.Length==0?"forecast off":saved)}. Draft kept; apply only if intended."));}
            else SetCityStatus(Ui.Pick("Текущий сохранённый город.","Current saved city."));return true;}
        catch(Exception ex){Trace.TraceWarning(ex.Message);cityRecovery=true;SetCityStatus(Ui.Pick("Не удалось прочитать сохранённый город.","Could not read saved city."),true);return false;}
        finally{IsSaving=false;IsEnabled=true;RefreshDirty();}
    }
    void BindSavedCity(string saved)
    {
        city=saved;durableBaseline=durableBaseline with{City=saved};
        if(initialDraft!=null)initialDraft=initialDraft with{City=saved};
        destinationBinding=true;try{CityInput!.Text=saved;}finally{destinationBinding=false;}
    }
}
