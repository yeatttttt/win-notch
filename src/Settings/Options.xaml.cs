using System.Linq;
using System.Windows.Controls;
using System.Windows.Automation;
using WinNotch.Widgets;
using Parallel=WinNotch.Widgets.Parallel;

namespace WinNotch.Settings;

public partial class Options : System.Windows.Controls.UserControl
{
    internal event Action<Preferences>? Saved;
    internal event Action? Cancelled, Saving;

    static readonly string[] EnglishColors = ["Purple", "Lime", "Blue", "Green", "Pink", "White", "Parallel blue"];
    string city;readonly string legacyGames;
    internal StripWidgets SelectedStrip
    {
        get
        {
            StripWidgets selected = StripWidgets.None;
            foreach (CheckBox option in StripChoices.Children)
                if (option.IsChecked == true) selected |= (StripWidgets)option.Tag;
            return selected;
        }
    }
    readonly DockPosition? position;
    readonly Preferences previous;
    readonly bool canonicalUserMode;
    int accent, theme;
    VisualPalette visualPalette;
    readonly Func<Task<bool>> startupReader;
    readonly Func<Preferences,Preferences,bool?,Task> persist;
    Preferences? initialDraft;
    bool? startupBaseline;
    bool startupAttempted;
    internal bool IsSaving {get;private set;}
    internal bool HasChanges=>initialDraft!=null&&(CapturePreferences()!=initialDraft||startupBaseline is bool prior&&Startup.IsChecked!=prior);
    internal event Action? DraftChanged;

    async void OpenCodex(object sender, RoutedEventArgs args)
    {
        try
        {
            await Task.Run(() => Process.Start(new ProcessStartInfo("https://developers.openai.com/codex/cli/")
                { UseShellExecute = true })?.Dispose());
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    internal void ShowCodexOptions(bool? installed) => RefreshCodexChoices(installed);

    internal Options(Preferences current, Integration.LiveData? feeds = null,Func<Task<bool>>? startupReader=null,Func<Preferences,Preferences,bool?,Task>? persist=null,
        bool autoApply=false,Func<Preferences,Preferences,Task<Preferences>>? checkedPersist=null,Func<bool,bool,Task<bool>>? startupPersist=null,Func<Task<Preferences>>? checkedRead=null,
        Func<Task<Voice.ObsidianNotes.VaultSettingSnapshot>>? vaultReader=null,Func<Voice.ObsidianNotes.VaultSettingSnapshot,string,Task<Voice.ObsidianNotes.VaultSettingSnapshot>>? vaultPersist=null,
        Func<Task<string>>? cityReader=null,Func<string,string,Task<string>>? cityPersist=null,bool canonicalUserMode=false)
    {
        InitializeComponent();
        this.canonicalUserMode=canonicalUserMode;if(canonicalUserMode)current=current.RuntimeProjection();
        previous = current;durableBaseline=current;this.autoApply=autoApply;
        this.checkedPersist=checkedPersist??((next,baseline)=>next.SaveCheckedOptionsAsync(baseline));
        this.startupPersist=startupPersist??Preferences.SaveStartupIfUnchangedAsync;
        this.checkedRead=checkedRead??Preferences.ReadCurrentStrictAsync;
        this.vaultReader=vaultReader??(()=>Task.Run(()=>Voice.ObsidianNotes.ReadVaultSetting()));
        this.vaultPersist=vaultPersist??((expected,path)=>Task.Run(()=>Voice.ObsidianNotes.SaveVaultIfUnchanged(expected,path)));
        this.cityReader=cityReader??(async()=> (await Preferences.ReadCurrentStrictAsync()).City);
        this.cityPersist=cityPersist??(async (expected,value)=>(await Preferences.SaveCityIfUnchangedAsync(expected,value)).City);
        this.startupReader=startupReader??(()=>Task.Run(Preferences.Startup));
        this.persist=persist??(async (next,baseline,startup)=>{await next.SaveCheckedOptionsAsync(baseline,startup);});
        Locale.SelectedIndex = current.English ? 1 : 0;
        city = current.City;
        position = current.Position;
        LockPosition.Content = Ui.Pick("Закрепить положение капсулы", "Lock capsule position");
        LockPosition.IsChecked = position?.Locked == true;
        AutoClipboard.Content = Ui.Pick("Хранить текст и картинки буфера до выхода", "Keep copied text and images until exit");
        AutoClipboard.IsChecked = current.AutoClipboard;
        ThemeTitle.Text = Ui.Pick("Тема панели", "Panel theme");
        ChooseTheme(current.Theme);
        VisualPaletteTitle.Text=Ui.Pick("Палитра буфера (прежняя)","Clipboard palette");
        ChooseVisualPalette(current.Palette);
         Fullscreen.IsChecked = current.Fullscreen;
        Notch.IsChecked = current.Style == CapsuleStyle.Notch;
        Compact.IsChecked = current.Compact;
        GameOverlay.IsChecked = current.GameOverlay;
        legacyGames = current.Games;
        StripTitle.Text = Ui.Pick("Свёрнутая капсула", "Collapsed capsule");
        CollapsedCodec.IsChecked=current.ShowCollapsedCodec;
        BatteryThresholdTitle.Text=Ui.Pick("Порог низкого заряда","Low battery threshold");
        BatteryThresholdHint.Text=Ui.Pick("В свёрнутой капсуле отображаются только устройства с зарядом ниже порога. 0% отключает индикаторы.","Only devices below this level appear in the collapsed capsule. 0% disables indicators.");
        BatteryThreshold.Value=Math.Clamp(current.LowBatteryThreshold,0,100);
        AutomationProperties.SetName(BatteryThreshold,BatteryThresholdTitle.Text);
        void ShowThreshold()=>BatteryThresholdValue.Text=BatteryThreshold.Value==0?Ui.Pick("Выкл.","Off"):$"{BatteryThreshold.Value:0}%";
        BatteryThreshold.ValueChanged+=(_,_)=>ShowThreshold();
        ShowThreshold();
        void AddWidget(StripWidgets flag, string label) =>
            StripChoices.Children.Add(new CheckBox { Content = label, Tag = flag, Width = 164, IsChecked = current.Strip.HasFlag(flag) });
        AddWidget(StripWidgets.Player, Ui.Pick("Плеер", "Player"));
        AddWidget(StripWidgets.Codex, "Codex");
        AddWidget(StripWidgets.Timer, Ui.Pick("Таймер", "Timer"));
        AddWidget(StripWidgets.Clock, Ui.Pick("Часы", "Clock"));
        AddWidget(StripWidgets.Devices, Ui.Pick("Заряд устройств", "Device batteries"));
        AddWidget(StripWidgets.Weather, Ui.Pick("Погода", "Weather"));
        AddWidget(StripWidgets.Cpu, "CPU");
        AddWidget(StripWidgets.Gpu, "GPU");
        AddWidget(StripWidgets.Ram, "RAM");
        MissingCodex.Text = Ui.Pick("Codex не найден", "Codex not found");
        DownloadCodex.Content = Ui.Pick("Скачать Codex ↗", "Get Codex ↗");
        DownloadCodex.ToolTip = Ui.Pick("Открыть инструкции OpenAI по установке Codex CLI", "Open OpenAI’s Codex CLI installation guide");
        InitializeSectionOptions();
        if (feeds != null)
        {
            void Refresh() => ShowCodexOptions(feeds.CodexInstalled);
            Refresh();
            Loaded += (_,_) => { feeds.CodexInstallationChanged += Refresh; Refresh(); };
            Unloaded += (_,_) => feeds.CodexInstallationChanged -= Refresh;
        }
        Shortcut.Text = current.GameShortcut;
        Cpu.IsChecked = current.Metrics.HasFlag(GameMetrics.Cpu);
        Gpu.IsChecked = current.Metrics.HasFlag(GameMetrics.Gpu);
        Ram.IsChecked = current.Metrics.HasFlag(GameMetrics.Ram);
        Battery.IsChecked = current.Metrics.HasFlag(GameMetrics.Battery);
        Clock.IsChecked = current.Metrics.HasFlag(GameMetrics.Clock);
        Vram.IsChecked = current.Metrics.HasFlag(GameMetrics.Vram);
        Vram.Content=Ui.Pick("VRAM (если доступна)","VRAM (if available)");
        Battery.Content=Ui.Pick("Низкий заряд","Low battery");
        GamePositionTitle.Text=Ui.Pick("Положение оверлея","Overlay position");
        AutomationProperties.SetName(GameAnchorChoice,GamePositionTitle.Text);
        foreach(var anchor in new[]{GameOverlayAnchor.TopLeft,GameOverlayAnchor.TopCenter,GameOverlayAnchor.TopRight})
            GameAnchorChoice.Items.Add(new ComboBoxItem{Tag=anchor,Content=anchor switch
            {GameOverlayAnchor.TopLeft=>Ui.Pick("Верх · слева","Top · left"),GameOverlayAnchor.TopRight=>Ui.Pick("Верх · справа","Top · right"),_=>Ui.Pick("Верх · центр","Top · center")}});
        SelectGameAnchor(current.GameAnchor);
        ChooseAccent(current.Accent);
        Hover.IsChecked = current.HoverToOpen;
        Visualizer.IsChecked = current.Visualizer;
        Alerts.IsChecked = current.Alerts;
        CodexRecoveryNotifications.IsChecked=current.CodexRecoveryNotifications;
        CodexRecoveryNotifications.Content=Ui.Pick("Уведомления о квоте Codex","Codex recovery notifications");
        string recoveryHelp=Ui.Pick("Локальное уведомление только после подтверждения сервером перехода обычной квоты из недоступной в доступную. Не прогноз полного сброса.",
            "Local notification only after the server confirms ordinary usage changed from blocked to allowed. Not a full-reset prediction.");
        CodexRecoveryNotifications.ToolTip=recoveryHelp;AutomationProperties.SetHelpText(CodexRecoveryNotifications,recoveryHelp);
        AutomationProperties.SetName(CodexRecoveryNotifications,CodexRecoveryNotifications.Content.ToString());
        string audioHelp=Ui.Pick("При свёрнутой капсуле сообщает об изменении громкости или выключении звука. Смена аудиовыхода попадает в уведомления. Если играет музыка, уведомление не перекрывает плеер.","When collapsed, reports volume or mute changes. Changes of audio output go to Notifications. While music is displayed, the alert does not cover the player.");
        Alerts.ToolTip=audioHelp;System.Windows.Automation.AutomationProperties.SetHelpText(Alerts,audioHelp);
        initialDraft=CapturePreferences();
        if(ParallelPresentation)BuildParallelSettings();
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,new RoutedEventHandler((_,_)=>RefreshDirty()));
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent,new RoutedEventHandler((_,_)=>RefreshDirty()));
        AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,new SelectionChangedEventHandler((_,_)=>RefreshDirty()));
        AddHandler(System.Windows.Controls.Primitives.RangeBase.ValueChangedEvent,new RoutedPropertyChangedEventHandler<double>((_,_)=>RefreshDirty()));
        AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>RefreshDirty()));
        Loaded+=async (_,_)=>await ReadStartupAsync();
        InitializeAutoApply();RefreshDirty();
    }

    internal async Task ReadStartupAsync()
    {
        if(startupAttempted)return;startupAttempted=true;
        try
        {
            bool enabled=await startupReader();startupBaseline=enabled;Startup.IsChecked=restoreStartup??enabled;Startup.IsEnabled=true;restoreStartup=null;
        }
        catch(Exception ex)
        {
            // A restricted registry affects just its one setting. Do not
            // turn an unavailable read into a write of "false" or block the editor.
            startupBaseline=null;Startup.IsEnabled=false;
            Startup.Content=Ui.Pick("Запуск с Windows (недоступно)","Launch with Windows (unavailable)");
            Startup.ToolTip=ex.Message;
        }
        RefreshDirty();
    }

    void RefreshDirty()
    {
        if(initialDraft==null)return;
        Save.IsEnabled=!IsSaving&&HasChanges;
        UpdateAutoApplyState();DraftChanged?.Invoke();
    }

    void ChooseTheme(int value)
    {
        theme = Math.Clamp(value, 0, 2);
        Themes.Children.Clear();
        if(ParallelPresentation)
        {
            // Parallel is currently black/Dark only. Do not normalize the old
            // saved theme: returning to legacy still restores the user's choice.
            Themes.Children.Add(Parallel.Text(Ui.Pick("Тёмная","Dark"),12,Parallel.Muted));
            RefreshDirty();return;
        }
        string[] labels = [Ui.Pick("Тёмная", "Dark"), Ui.Pick("Сумерки", "Dusk"), Ui.Pick("Океан", "Ocean")];
        for (int i = 0; i < labels.Length; i++)
        {
            int choice = i;
            var button = new Button { Content = (theme == i ? "✓  " : "") + labels[i], Margin = new(0,0,5,0) };
            button.Click += (_,_) => ChooseTheme(choice);
            Themes.Children.Add(button);
        }
        RefreshDirty();
    }

    void ChooseVisualPalette(VisualPalette value)
    {
        visualPalette=Enum.IsDefined(value)?value:VisualPalette.Classic;
        VisualPaletteChoices.Children.Clear();
        if(canonicalUserMode){visualPalette=VisualPalette.Classic;return;}
        foreach(var choice in Enum.GetValues<VisualPalette>())
        {
            string label=choice==VisualPalette.Impulse?Ui.Pick("Импульс","Impulse"):Ui.Pick("Текущая","Classic");
            bool selected=choice==visualPalette;
            var button=new Button{Content=label,Tag=choice,Margin=new(0,0,5,0),Padding=new(8,3,8,3),MinHeight=25};
            if(selected)button.SetResourceReference(Control.BackgroundProperty,"LinearPressed");
            AutomationProperties.SetName(button,label);AutomationProperties.SetItemStatus(button,selected?Ui.Pick("Выбрано","Selected"):"");
            button.ToolTip=choice==VisualPalette.Impulse?Ui.Pick("Тестовая палитра только для системы и буфера. Акцент и данные не изменяются.","Optional vivid Clipboard colors. Layout, accent and data stay unchanged."):Ui.Pick("Вернуть прежние цвета","Use approved Parallel colors");
            button.Click+=(_,_)=>ChooseVisualPalette(choice);VisualPaletteChoices.Children.Add(button);
        }
        RefreshDirty();
    }

    void ChooseAccent(int value)
    {
        accent = Math.Clamp(value, 0, Oled.Accents.Length - 1);
        // Preview the draft inside Settings only; the actual capsule changes
        // only after the durable settings commit applies it.
        if(ParallelPresentation)Oled.Apply(Resources,accent);
        Palette.Children.Clear();
        for (int index = 0; index < Oled.Accents.Length; index++)
        {
            int choice = index;
            string name = Ui.English ? EnglishColors[index] : Oled.Accents[index].Name;
            var circle = new Border
            {
                Background = Oled.Accent(index), Width = 17, Height = 17, CornerRadius = new CornerRadius(9),
                Child = index == accent ? new TextBlock
                {
                    Text = "✓", Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center
                } : null
            };
            var button = new Button { Content = circle, Tag=index, ToolTip = name, Margin = new(0,0,4,0), Padding = new(4) };
            AutomationProperties.SetItemStatus(button,index==accent?Ui.Pick("Выбран","Selected"):"");
            AutomationProperties.SetName(button, index == accent ? Ui.Pick($"{name}, выбран", $"{name}, selected") : name);
            button.Click += (_,_) => ChooseAccent(choice);
            Palette.Children.Add(button);
        }
        RefreshDirty();
    }

    private void Cancel(object sender, RoutedEventArgs e) {CancelCategoryTransition();if(AutoApplyEnabled){DiscardLiveDraft();return;}if(!IsSaving)Cancelled?.Invoke();}

    private async void Apply(object sender,RoutedEventArgs e){CancelCategoryTransition();await SaveDraftAsync();}

    internal async Task<bool> SaveDraftAsync()
    {
        if(AutoApplyEnabled)return await ApplyLiveExplicitAsync();
        if(IsSaving||!HasChanges)return false;
        string shortcut=Shortcut.Text.Trim();
        if(shortcut!=initialDraft!.GameShortcut&&!Windowing.ShortcutKeys.TryParse(shortcut,out _))
        {
            Error.Text=Ui.Pick("Укажите сочетание Alt или Ctrl с клавишей, например Alt+=.","Use Alt or Ctrl with a key, for example Alt+=.");
            SelectCategory(Category.Game);Shortcut.Focus();RefreshDirty();return false;
        }
        Error.Text="";
        var next=CapturePreferences();
        bool? auto=startupBaseline is bool baseline&&Startup.IsChecked!=baseline?Startup.IsChecked:null;
        IsSaving=true;IsEnabled=false;RefreshDirty();
        try
        {
            Saving?.Invoke();
            await persist(next,previous,auto);
            if(auto.HasValue)startupBaseline=auto;
            initialDraft=next;
        }
        catch(Exception ex)
        {
            Error.Text=Ui.Pick("Не удалось сохранить настройки.","Could not save settings.");
            Error.ToolTip=ex.Message;
            IsSaving=false;IsEnabled=true;RefreshDirty();return false;
        }
        IsSaving=false;IsEnabled=true;RefreshDirty();
        Saved?.Invoke(next);return true;
    }

    // Pure snapshot for the editor and synthetic tests: applying a layout choice
    // must not erase the old Home/pin/navigation preferences used for rollback.
    void SelectGameAnchor(GameOverlayAnchor anchor)
    {
        GameAnchorChoice.SelectedItem=GameAnchorChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,anchor))??GameAnchorChoice.Items[1];
    }
    GameOverlayAnchor SelectedGameAnchor=>GameAnchorChoice.SelectedItem is ComboBoxItem {Tag:GameOverlayAnchor anchor}?anchor:GameOverlayAnchor.TopCenter;

    internal Preferences CapturePreferences()
    {
        GameMetrics metrics = GameMetrics.None;
        if (Cpu.IsChecked == true) metrics |= GameMetrics.Cpu;
        if (Gpu.IsChecked == true) metrics |= GameMetrics.Gpu;
        if (Ram.IsChecked == true) metrics |= GameMetrics.Ram;
        if (Battery.IsChecked == true) metrics |= GameMetrics.Battery;
        if (Clock.IsChecked == true) metrics |= GameMetrics.Clock;
        if (Vram.IsChecked == true) metrics |= GameMetrics.Vram;
        return previous with
        {
            Fullscreen=Fullscreen.IsChecked==true,Visualizer=Visualizer.IsChecked==true,Alerts=Alerts.IsChecked==true,CodexRecoveryNotifications=CodexRecoveryNotifications.IsChecked==true,HoverToOpen=Hover.IsChecked==true,
            Style=Notch.IsChecked==true?CapsuleStyle.Notch:CapsuleStyle.Island,Compact=canonicalUserMode||Compact.IsChecked==true,Accent=accent,
            GameOverlay=GameOverlay.IsChecked==true,Metrics=metrics,Games=legacyGames,GameShortcut=Shortcut.Text.Trim(),GameAnchor=SelectedGameAnchor,
            English=Locale.SelectedIndex==1,Theme=theme,Palette=canonicalUserMode?VisualPalette.Classic:visualPalette,City=city,HiddenTabs=legacyHiddenDraft,AutoClipboard=AutoClipboard.IsChecked==true,
            Position=(position??new()) with { Locked=LockPosition.IsChecked==true },Strip=SelectedStrip,ShowCollapsedCodec=CollapsedCodec.IsChecked==true,
            LowBatteryThreshold=(int)BatteryThreshold.Value,ShowPlayerTab=legacyPlayerDraft,ShowCodexTab=legacyCodexDraft,
            SectionFirst=canonicalUserMode||SectionFirstMode.IsChecked==true,SectionHiddenTabs=sectionHiddenDraft,StartupSection=startupDraft,Density=DraftDensity,
            CollapsedMediaTitle=detailMedia.IsChecked==true,CollapsedQuotaReset=detailReset.IsChecked==true,
            CollapsedWeatherTemperature=detailWeather.IsChecked==true,CollapsedBatteryPercent=detailBattery.IsChecked==true
        };
    }
}
