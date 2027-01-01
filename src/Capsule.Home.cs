using System.Windows.Controls;
using WinNotch.Audio;
using WinNotch.Integration;
using WinNotch.Widgets;

namespace WinNotch;

public partial class Capsule
{
    readonly LiveData data = new();
    internal Headphones.SonyHeadphoneProvider Sony { get; } = new(Dispatcher.CurrentDispatcher);
    bool showCollapsedCodec=true;
    internal string? CollapsedCodec=>showCollapsedCodec&&StripPlayer?Sony.OutputCodec:null;
    void OpenSony()
    {
        if (gameActive || sliding) return;
        OpenSonyDetail(new SonyPage(Sony,sectionFirst));
    }
    internal void OpenSonyDetail(SonyPage page)
    {
        if(gameActive||sliding){page.Dispose();return;}
        if(page.ParallelPresentation&&compactMode&&compactTab is CompactTab.Mixer or CompactTab.Devices)
        {
            page.AttachBack(SectionTabName(compactTab),ClosePage);
            page.SectionHeightChanged+=RefitInlineTool;
        }
        OpenPage(Ui.Pick("Управление наушниками","Headphone controls"),page);
    }
    void RenderSony()
    {
        var codec = Sony.OutputCodec;
        Player.ShowSonyCodec(codec);
        home?.ShowSonyCodec(codec);
        UpdateShape();
    }
    internal LiveData Feeds => data;
    Settings.StripWidgets AvailableStrip => data.CodexInstalled == true ? strip : strip & ~Settings.StripWidgets.Codex;
    ClipListener? clipboard;
    Home? home;
    Settings.HomeWidgets pinnedHome = Settings.HomeWidgets.Default;
    internal event Action<Settings.HomeWidgets>? HomePinsChanged;
    internal bool HomeVisible => !sectionFirst && !PageOpen && !dragging && compactMode && compactTab == CompactTab.Home && pinnedHome.HasFlag(Settings.HomeWidgets.Music);
    internal void RefreshHomeMedia()
    {
        if (home?.IsVisible == true) home.RenderMedia();
    }
    internal ContentControl? HomeSignal => home?.Signal;
    Readings? readings;
    VolumeState volume;
    internal event Action<AudioVolumeIntent>? SetMaster;
    internal Func<string,string,Task<string>>? CommitForecastCity {get;set;}

    internal void UpdateVolume(VolumeState value)
    {
        volume = value;
        home?.UpdateVolume(value);
    }

    internal bool LiveReady => data.Weather != null && data.Limits.Length > 0;

    internal void StartFeeds()
    {
        readings = new Readings(data) { Height = 30, VerticalAlignment = VerticalAlignment.Top };
        readings.Configure(AvailableStrip,sectionPreferences);
        data.CodexInstallationChanged += RefreshCodex;
        readings.Orient(CounterAngle);
        readings.WidthChanged += UpdateShape;
        Body.Children.Insert(0, readings);
        data.NeedMetrics = () => !gameActive;
        data.GameOverlayChanged+=RenderGameOverlay;
        data.NeedCharge = () => BatterySnapshotCache.BackgroundDemand(IsVisible,gameActive,strip,data.BatteryThreshold,sectionFirst,pinnedHome);
        IsVisibleChanged += FeedVisibilityChanged;
        data.SetActive(IsVisible);
        Player.BindSony(Sony, OpenSony);
        Sony.Changed += RenderSony;
        Sony.Discovered += () => Notify(SectionFirstMode?Ui.Pick("Sony WH-1000XM6: настройки в Звуке", "Sony WH-1000XM6: controls in Sound"):Ui.Pick("Sony WH-1000XM6: настройки в Устройствах", "Sony WH-1000XM6: controls in Devices"), "\uE7F6", true);
        Sony.Start();
        ConfigureClipboard();
        UpdateShape();
    }

    void FeedVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => data.SetActive(IsVisible);

    void NotifyCodexRecovery(CodexRecoveryWatch.Notice notice)
    {
        string caption=Ui.Pick("Codex: сервер подтвердил доступность обычной квоты","Codex: server reported ordinary usage allowed")+
            " · "+notice.Observed.ToLocalTime().ToString("HH:mm:ss");
        if(inbox.AddConfirmedCodexRecovery(notice,caption))Notify(caption,"\uE91F");
    }

    void RefreshCodex()
    {
        readings?.Configure(AvailableStrip,sectionPreferences);
        if (compactMode && compactContent != null)
        {
            if (!VisibleTab(compactTab) && compactTab==CompactTab.Codex)
            {
                if(sectionFirst)OpenStartupSection(); else ShowCompactTab(CompactTab.Home,false);
            }
            RefreshCompactNavigation();
        }
        UpdateShape();
    }

    bool captureText;
    void ConfigureClipboard()
    {
        if (readings == null || !IsSourceInitialized()) return;
        if (captureText && clipboard == null)
            clipboard = new ClipListener(this, text =>
            {
                if (ClipBoardPage.Remember(clips, text) && CurrentWidget is TransferPage page) page.Clipboard.Render();
            });
        if (!captureText && clipboard != null) { clipboard.Dispose(); clipboard = null; }
    }

    bool IsSourceInitialized() => PresentationSource.FromVisual(this) != null;

    internal void StopFeeds()
    {
        IsVisibleChanged -= FeedVisibilityChanged;
        data.CodexInstallationChanged -= RefreshCodex;
        data.CodexRecoveryReady-=NotifyCodexRecovery;
        data.GameOverlayChanged-=RenderGameOverlay;
        clipboard?.Dispose();
        clipboard = null;
        if (readings != null) readings.WidthChanged -= UpdateShape;
        Sony.Changed -= RenderSony;
        Sony.Dispose();
        data.Dispose();
    }

    Home CreateHome()
    {
        var result = new Home(data, tools!, Player, Navigate, intent => SetMaster?.Invoke(intent), Sony, OpenSony);
        result.SetPinned(pinnedHome);
        result.PinsChanged += pins => { pinnedHome = pins; HomePinsChanged?.Invoke(pins); UpdateShape(); };
        result.LayoutRequested += UpdateShape;
        result.UpdateVolume(volume);
        result.ShowSonyCodec(Sony.OutputCodec);
        return result;
    }

    void Navigate(CompactTab tab)
    {
        if(SectionFirstMode)
        {
            ShowCompactTab(tab==CompactTab.Home?CompactTab.Calendar:tab,explicitRoute:true);
            return;
        }
        if (tab == CompactTab.Codex && data.CodexInstalled != true) return;
        if (tab == CompactTab.Weather && data.City.Length == 0)
        {
            if (VisibleTab(tab)) ShowCompactTab(tab);
            EditCity();
            return;
        }
        if (VisibleTab(tab)) { ShowCompactTab(tab); return; }
        FrameworkElement content = tab switch
        {
            CompactTab.System => new PerformancePage(data) { Height = 248 },
            CompactTab.Devices => new Batteries(Sony, OpenSony),
            CompactTab.Codex => new UsagePage(data),
            CompactTab.Mixer => new SoundAndDisplay { Height = 240 },
            CompactTab.Brightness => new BrightnessPanel(),
            _ => new WeatherPage(data, EditCity)
        };
        OpenPage(TabName(tab), content);
    }

    void EditCity()
    {
        string expected=data.City;
        var box = new TextBox { Text = expected, MaxLength = 100, Margin = new(0,10,0,10) };
        InputField.SetPlaceholder(box,Ui.Pick("Город и страна","City and country"));
        var panel = new StackPanel();
        panel.Children.Add(Oled.Text(Ui.Pick("Город и страна, например Казань, Россия", "City and country, e.g. Berlin, Germany")));
        panel.Children.Add(box);
        var apply = new Button { Content = Ui.Pick("Сохранить", "Save"), IsDefault = true };
        panel.Children.Add(apply);
        var hint = Oled.Text(Ui.Pick("Прогноз обновляется через Open-Meteo. Очистите поле, чтобы отключить запросы.",
            "Weather updates via Open-Meteo. Clear the city to stop requests."));
        hint.Margin = new(0,12,0,0);
        panel.Children.Add(hint);
        apply.Click += async (_,_) =>
        {
            string value = box.Text.Trim();
            apply.IsEnabled = false;
            try
            {
                if(CommitForecastCity!=null)await CommitForecastCity(expected,value);
                else ApplyForecastCity(value);
                if (panel.IsVisible) ClosePage();
            }
            catch { hint.Text = Ui.Pick("Не удалось сохранить город.", "Could not save city."); apply.IsEnabled = true; }
        };
        OpenPage(Ui.Pick("Город для прогноза", "Weather city"), panel);
        box.SelectAll();
    }
}
