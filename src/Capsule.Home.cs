using System.Windows.Controls;
using WinNotch.Audio;
using WinNotch.Integration;
using WinNotch.Widgets;

namespace WinNotch;

public partial class Capsule
{
    readonly LiveData data = new();
    ClipListener? clipboard;
    Home? home;
    Readings? readings;
    VolumeState volume;
    internal event Action<float>? SetMaster;
    internal event Func<string, Task>? CitySelected;

    internal void UpdateVolume(VolumeState value)
    {
        volume = value;
        home?.UpdateVolume(value);
    }

    internal bool LiveReady => data.Weather != null && data.Limits.Length > 0;

    internal void StartFeeds()
    {
        readings = new Readings(data, tab =>
        {
            if (Expanded || sliding || gameActive) return;
            Toggle();
            if (compactMode) Navigate(tab);
        }) { Height = 30, VerticalAlignment = VerticalAlignment.Top };
        readings.WidthChanged += UpdateShape;
        Body.Children.Insert(0, readings);
        data.NeedMetrics = () => !Expanded && !gameActive && !sliding;
        IsVisibleChanged += FeedVisibilityChanged;
        data.SetActive(IsVisible);
        ConfigureClipboard();
        UpdateShape();
    }

    void FeedVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => data.SetActive(IsVisible);

    bool captureText;
    void ConfigureClipboard()
    {
        if (readings == null || !IsSourceInitialized()) return;
        if (captureText && clipboard == null)
            clipboard = new ClipListener(this, text =>
            {
                if (ClipBoardPage.Remember(clips, text) && CurrentWidget is ClipBoardPage page) page.Render();
            });
        if (!captureText && clipboard != null) { clipboard.Dispose(); clipboard = null; }
    }

    bool IsSourceInitialized() => PresentationSource.FromVisual(this) != null;

    internal void StopFeeds()
    {
        IsVisibleChanged -= FeedVisibilityChanged;
        clipboard?.Dispose();
        clipboard = null;
        if (readings != null) readings.WidthChanged -= UpdateShape;
        data.Dispose();
    }

    Home CreateHome()
    {
        var result = new Home(data, tools!, Player, Navigate, () => SettingsRequested?.Invoke(), level => SetMaster?.Invoke(level));
        result.UpdateVolume(volume);
        return result;
    }

    void Navigate(CompactTab tab)
    {
        if (tab == CompactTab.Weather && data.City.Length == 0)
        {
            if (VisibleTab(tab)) ShowCompactTab(tab);
            EditCity();
            return;
        }
        if (VisibleTab(tab)) { ShowCompactTab(tab); return; }
        FrameworkElement content = tab switch
        {
            CompactTab.System => new PerformancePage { Height = 248 },
            CompactTab.Devices => new Batteries(),
            CompactTab.Codex => new UsagePage(data),
            CompactTab.Mixer => new SoundAndDisplay { Height = 240 },
            CompactTab.Brightness => new BrightnessPanel(),
            _ => new WeatherPage(data, EditCity)
        };
        OpenPage(TabName(tab), content);
    }

    void EditCity()
    {
        var box = new TextBox { Text = data.City, MaxLength = 100, Margin = new(0,10,0,10) };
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
                if (CitySelected != null) await CitySelected(value);
                city = value;
                data.SetCity(value);
                if (panel.IsVisible) ClosePage();
            }
            catch { hint.Text = Ui.Pick("Не удалось сохранить город.", "Could not save city."); apply.IsEnabled = true; }
        };
        OpenPage(Ui.Pick("Город для прогноза", "Weather city"), panel);
        box.SelectAll();
    }
}
