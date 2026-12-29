using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;

namespace WinNotch.Settings;

public partial class Options
{
    readonly CheckBox detailMedia = new(),detailReset = new(),detailWeather = new(),detailBattery = new();
    int legacyHiddenDraft;
    bool legacyPlayerDraft,legacyCodexDraft;
    int? sectionHiddenDraft;
    Capsule.CompactTab? startupDraft;
    bool? codexInstalled;
    bool updatingStartup;
    bool SectionUi => SectionFirstMode.IsChecked==true;
    static int Bit(Capsule.CompactTab tab)=>1<<(int)tab;
    int SectionMask => SectionNavigation.Hidden(previous with { SectionHiddenTabs=sectionHiddenDraft,HiddenTabs=legacyHiddenDraft });
    static string SectionLabel(Capsule.CompactTab tab)=>tab==Capsule.CompactTab.Files
        ?Ui.Pick("Буфер и файлы","Clipboard & files"):Capsule.SectionTabName(tab);

    void InitializeSectionOptions()
    {
        legacyHiddenDraft=previous.HiddenTabs;
        legacyPlayerDraft=previous.ShowPlayerTab;
        legacyCodexDraft=previous.ShowCodexTab;
        sectionHiddenDraft=previous.SectionHiddenTabs;
        startupDraft=previous.StartupSection;
        SectionFirstMode.Content=Ui.Pick("Открывать вкладки напрямую, без главной","Open sections directly, without Home");
        SectionFirstMode.IsChecked=previous.SectionFirst;
        DensityTitle.Text=Ui.Pick("Размер капсулы","Capsule size");
        DensityHint.Text=Ui.Pick("S — компактнее, M — стандарт, L — свободнее. Состав и дополнительные значения выбираются отдельно.",
            "S is compact, M is standard, L is roomier. Choose widgets and extra details independently.");
        WidgetChoiceTitle.Text=Ui.Pick("Виджеты в свёрнутой капсуле","Widgets in the collapsed capsule");
        DetailTitle.Text=Ui.Pick("Дополнительные значения","Extra details");
        DetailHint.Text=Ui.Pick("Скрытие вкладки не меняет виджеты; настройки сохраняются, даже если источник сейчас недоступен.",
            "Hidden tabs do not hide widgets; details are kept even when the source is unavailable.");
        foreach(var (density,label,description) in new[]{
            (CollapsedDensity.Compact,Ui.Pick("S · Плотно","S · Compact"),Ui.Pick("Компактный размер","Compact size")),
            (CollapsedDensity.Standard,Ui.Pick("M · Обычно","M · Standard"),Ui.Pick("Стандартный размер","Standard size")),
            (CollapsedDensity.Detailed,Ui.Pick("L · Свободно","L · Roomier"),Ui.Pick("Свободный размер","Roomier size"))})
        {
            var choice=new RadioButton { GroupName="CapsuleDensity", Content=label, Tag=density, Style=(Style)FindResource("DensityRadio"),
                IsChecked=(Enum.IsDefined(previous.Density)?previous.Density:CollapsedDensity.Standard)==density };
            AutomationProperties.SetName(choice,description);
            DensityChoices.Children.Add(choice);
        }
        void AddDetail(CheckBox choice,string label,bool value)
        { choice.Content=label;choice.IsChecked=value;choice.Margin=new(0,0,8,2);choice.MinWidth=148;DetailChoices.Children.Add(choice); }
        AddDetail(detailMedia,Ui.Pick("Название трека","Track title"),previous.CollapsedMediaTitle);
        AddDetail(detailReset,Ui.Pick("Время сброса Codex","Codex reset time"),previous.CollapsedQuotaReset);
        AddDetail(detailWeather,Ui.Pick("Температура","Temperature"),previous.CollapsedWeatherTemperature);
        AddDetail(detailBattery,Ui.Pick("Процент заряда","Battery percent"),previous.CollapsedBatteryPercent);
        StartupSectionLabel.Text=Ui.Pick("Вкладка при открытии","Section on open");
        AutomationProperties.SetName(StartupSectionChoice,StartupSectionLabel.Text);
        TabChoiceTitle.Text=Ui.Pick("Разделы в меню","Sections in navigation");
        StartupSectionChoice.SelectionChanged+=(_,_) =>
        {
            if(updatingStartup)return;
            startupDraft=(StartupSectionChoice.SelectedItem as ComboBoxItem)?.Tag as Capsule.CompactTab?;
            UpdateStartupHint();
        };
        SectionFirstMode.Checked+=(_,_)=>RefreshSectionOptions();
        SectionFirstMode.Unchecked+=(_,_)=>RefreshSectionOptions();
        Compact.Checked+=(_,_)=>RefreshSectionOptions();
        Compact.Unchecked+=(_,_)=>RefreshSectionOptions();
        RefreshSectionOptions();
    }

    void RefreshSectionOptions()
    {
        var active=SectionUi;
        VisualPaletteTitle.Visibility=VisualPaletteChoices.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        // Section-first already uses the tab workspace. Preserve the old toggle
        // untouched for an explicit opt-out to the previous shell.
        Compact.IsEnabled=!active;
        Compact.ToolTip=active?Ui.Pick("В этом режиме всегда используются вкладки","Sections always use the tab workspace"):null;
        var visibility=active?Visibility.Visible:Visibility.Collapsed;
        CollapsedDensityControls.Visibility=CollapsedDetailControls.Visibility=StartupSectionControls.Visibility=visibility;
        TabsTitle.Text=active?Ui.Pick("Развёрнутая капсула","Expanded capsule"):Ui.Pick("Вкладки панели","Panel tabs");
        TabChoices.Children.Clear();
        var tabs=active?Capsule.SectionStartupTabs(previous with { SectionFirst=true,Compact=true,SectionHiddenTabs=0 },true)
                .Append(Capsule.CompactTab.Clipboard).ToArray()
            :Enum.GetValues<Capsule.CompactTab>().Where(Capsule.Optional).ToArray();
        foreach(var tab in tabs)
        {
            if(active && tab==Capsule.CompactTab.Home)continue;
            int bit=Bit(tab);
            bool mandatory=active&&tab is Capsule.CompactTab.Files or Capsule.CompactTab.Tools;
            bool enabled=active?mandatory||(SectionMask&bit)==0:tab switch
            {
                Capsule.CompactTab.Player=>legacyPlayerDraft,
                Capsule.CompactTab.Codex=>legacyCodexDraft,
                _=>(legacyHiddenDraft&bit)==0
            };
            string label=active?(tab==Capsule.CompactTab.Clipboard
                ?Ui.Pick("Буфер внутри «Файлов»","Clipboard within Files"):SectionLabel(tab)):Capsule.TabName(tab);
            var box=new CheckBox { Content=label, Tag=bit,IsEnabled=!mandatory,
                MinWidth=148,Margin=new(0,0,8,2),IsChecked=enabled,
                ToolTip=mandatory?Ui.Pick("Раздел всегда доступен","This section remains available"):null };
            void Changed(object? sender,RoutedEventArgs args)
            {
                bool on=box.IsChecked==true;
                if(active) sectionHiddenDraft=on?SectionMask&~bit:SectionMask|bit;
                else
                {
                    legacyHiddenDraft=on?legacyHiddenDraft&~bit:legacyHiddenDraft|bit;
                    if(tab==Capsule.CompactTab.Player)legacyPlayerDraft=on;
                    if(tab==Capsule.CompactTab.Codex)legacyCodexDraft=on;
                }
                RefreshStartupChoices();
            }
            box.Checked+=Changed;box.Unchecked+=Changed;TabChoices.Children.Add(box);
        }
        RefreshCodexChoices(codexInstalled);
    }

    void RefreshCodexChoices(bool? installed)
    {
        codexInstalled=installed;
        var active=SectionUi;
        CodexInstall.Visibility=installed==false?Visibility.Visible:Visibility.Collapsed;
        foreach(CheckBox item in StripChoices.Children)
            if((StripWidgets)item.Tag==StripWidgets.Codex)
            { item.Visibility=active||installed==true?Visibility.Visible:Visibility.Collapsed;item.IsEnabled=!active||installed==true; }
        foreach(CheckBox item in TabChoices.Children)
            if((int)item.Tag==Bit(Capsule.CompactTab.Codex))
            { item.Visibility=active||installed==true?Visibility.Visible:Visibility.Collapsed;item.IsEnabled=active||installed==true; }
        detailReset.IsEnabled=installed==true;
        RefreshStartupChoices();
    }

    void RefreshStartupChoices()
    {
        if(!SectionUi)return;
        updatingStartup=true;
        try
        {
            StartupSectionChoice.Items.Clear();
            var last=new ComboBoxItem { Content=Ui.Pick("Последняя вкладка","Last used section") };
            StartupSectionChoice.Items.Add(last);
            var choices=Capsule.SectionStartupTabs(previous with { SectionFirst=true,Compact=true,SectionHiddenTabs=SectionMask },codexInstalled);
            ComboBoxItem? selected=startupDraft==null?last:null;
            foreach(var tab in choices)
            {
                var item=new ComboBoxItem { Content=SectionLabel(tab),Tag=tab };
                StartupSectionChoice.Items.Add(item);
                if(startupDraft==tab)selected=item;
            }
            // Keep a saved desired section when it is hidden or its provider is unavailable.
            // It can become valid again without rewriting the user's selection.
            if(selected==null&&startupDraft is { } unavailable)
            {
                selected=new ComboBoxItem { Content=SectionLabel(unavailable),Tag=unavailable,IsEnabled=false };
                StartupSectionChoice.Items.Add(selected);
            }
            StartupSectionChoice.SelectedItem=selected??last;
        }
        finally { updatingStartup=false; }
        UpdateStartupHint();
    }

    void UpdateStartupHint()
    {
        bool unavailable=StartupSectionChoice.SelectedItem is ComboBoxItem { IsEnabled:false };
        StartupSectionHint.Text=unavailable
            ?Ui.Pick("Выбранная вкладка недоступна. При открытии используется другая доступная; выбор сохранится.",
                "The selected section is unavailable. Another available section opens; your choice remains saved.")
            :Ui.Pick("Если выбранная или последняя вкладка недоступна, откроется доступная. Клик по виджету открывает его раздел.",
                "If the chosen or last section is unavailable, an available one opens. Clicking a widget opens its section.");
    }

    CollapsedDensity DraftDensity => DensityChoices.Children.OfType<RadioButton>().FirstOrDefault(b=>b.IsChecked==true)?.Tag is CollapsedDensity size
        ?size:CollapsedDensity.Standard;
}
