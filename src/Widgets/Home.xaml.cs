using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using WinNotch.Integration;
using WinNotch.Audio;
using WinNotch.Settings;

namespace WinNotch.Widgets;

public partial class Home : UserControl
{
    readonly LiveData data;
    readonly ToolsPanel tools;
    readonly Player player;
    IReadOnlyList<MonitorBrightness.Entry> monitors = [];
    bool reading, writing, adjusting, adjustingLight;
    LatestWriter<double>? lightWriter;
    HomeWidgets pinned = HomeWidgets.Default;
    bool hasSony;
    double fitWidth = 608;
    internal event Action<HomeWidgets>? PinsChanged;
    internal HomeWidgets Pinned => pinned;

    internal Home(LiveData source, ToolsPanel tools, Player player, Action<Capsule.CompactTab> go, Action<float> volume, Headphones.SonyHeadphoneProvider? sony = null, Action? openSony = null)
    {
        InitializeComponent();
        data = source;
        if (!SystemParameters.ClientAreaAnimation)
            Quota.Style = Timer.Style = Forecast.Style = (Style)Resources["Bare"];
        HomeGrid.SizeChanged += (_,_) => FitWidth(HomeGrid.ActualWidth);
        var pet = new PetView(data.Pets,28);
        if (sony != null && openSony != null)
        {
            var quick = new SonyQuick(sony,openSony,separateSystem:true,alwaysVisible:true);
            SonyControl.Content = quick;
            SonyBlock.Visibility = Visibility.Visible;
            hasSony = true;
        }
        SetupPins(go);
        this.tools = tools;
        this.player = player;
        Seek.SetBinding(Slider.ValueProperty, new Binding(nameof(Slider.Value)) { Source = player.Seek, Mode = BindingMode.OneWay });
        Seek.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = player.Seek });
        Elapsed.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = player.Elapsed });
        Duration.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = player.Duration });
        player.AttachSeek(Seek);
        Volume.SetBinding(ToolTipProperty, new Binding("Text") { Source = VolumeLabel });
        Brightness.SetBinding(ToolTipProperty, new Binding("Text") { Source = LightLabel });

        void UpdateQuotaHint() => Quota.ToolTip = data.QuotaHint + (Quota.Content == pet ? Ui.Pick(" · Показать лимиты", " · Show usage") : Ui.Pick(" · Показать питомца", " · Show pet"));
        Quota.Click += (_,_) =>
        {
            Quota.Content = Quota.Content == pet ? LimitFace : pet;
            UpdateQuotaHint();
        };
        Timer.Click += (_,_) => go(Capsule.CompactTab.Tools);
        Forecast.Click += (_,_) => go(Capsule.CompactTab.Weather);
        Album.Click += (_,_) => go(Capsule.CompactTab.Player);
        Apps.ToolTip = Capsule.TabName(Capsule.CompactTab.Mixer);
        Displays.ToolTip = Capsule.TabName(Capsule.CompactTab.Brightness);
        void Expand(bool sound)
        {
            bool open = Inline.Child == null || (bool)Inline.Tag != sound;
            Inline.Tag = sound;
            Apps.Content = open && sound ? "\uE70E" : "\uE76C";
            Displays.Content = open && !sound ? "\uE70E" : "\uE76C";
            Inline.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Inline.Child = !open ? null : sound ? new SoundAndDisplay(true) : Oled.Scroll(new BrightnessPanel());
            if (open) Capsule.Transition(Inline, 12);
            else _ = ReadLight();
        }
        Apps.Click += (_,_) => Expand(true);
        Mixer.Click += (_,_) => Expand(true);
        Displays.Click += (_,_) => Expand(false);
        Light.Click += (_,_) => Expand(false);
        Prev.Click += (_,_) => Click(player.Previous);
        Play.Click += (_,_) => Click(player.Toggle);
        Next.Click += (_,_) => Click(player.Next);
        Player.Drag(Volume, v => VolumeLabel.Text = $"{v:P0}", v => { volume((float)v);return Task.CompletedTask; }, held => adjusting = held);
        lightWriter=Player.Drag(Brightness, v => LightLabel.Text = $"{v:P0}", WriteLight, held=>adjustingLight=held,150);
        IsVisibleChanged += (_,_) =>
        {
            data.Changed -= Render;
            tools.CountdownChanged -= Render;
            if (!IsVisible) return;
            data.Changed += Render;
            tools.CountdownChanged += Render;
            Render();
            _ = ReadLight();
        };
    }

    void SetupPins(Action<Capsule.CompactTab> go)
    {
        Customize.ToolTip = Ui.Pick("Настроить главную", "Customize Home");
        System.Windows.Automation.AutomationProperties.SetName(Customize, (string)Customize.ToolTip);
        EmptyHome.Text = Ui.Pick("Добавьте виджеты на главную", "Pin widgets to Home");
        var menuStyles = new ResourceDictionary { Source = new Uri("/WinNotch;component/Widgets/ClipboardMenu.xaml",UriKind.Relative) };
        var menu = new ContextMenu { Style = (Style)menuStyles["ClipboardMenu"] };
        var widgets = new (HomeWidgets Widget,string Label)[]
        {
            (HomeWidgets.Music, Ui.Pick("Плеер", "Player")),
            (HomeWidgets.Volume, Ui.Pick("Громкость", "Volume")),
            (HomeWidgets.Brightness, Ui.Pick("Яркость", "Brightness")),
            (HomeWidgets.Sony, Ui.Pick("Управление звуком (Sony)", "Sound control (Sony)")),
            (HomeWidgets.Codex, "Codex"),
            (HomeWidgets.Timer, Ui.Pick("Таймер", "Timer")),
            (HomeWidgets.Weather, Ui.Pick("Погода", "Weather")),
            (HomeWidgets.System, Ui.Pick("Система", "System")),
            (HomeWidgets.Devices, Ui.Pick("Устройства", "Devices"))
        };
        foreach (var (widget,label) in widgets)
        {
            var item = new MenuItem { Header = label, Style = (Style)menuStyles["ClipboardMenuItem"], IsCheckable = true, StaysOpenOnClick = true };
            item.Click += (_,_) => { SetPinned(item.IsChecked ? pinned | widget : pinned & ~widget); PinsChanged?.Invoke(pinned); };
            menu.Opened += (_,_) => item.IsChecked = pinned.HasFlag(widget);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(OledMenu(Ui.Pick("Открыть плеер", "Open player"), ()=>go(Capsule.CompactTab.Player)));
        menu.Items.Add(OledMenu("Codex", ()=>go(Capsule.CompactTab.Codex)));
        Customize.ContextMenu = menu;
        Customize.Click += (_,_) => { menu.PlacementTarget = Customize; menu.IsOpen = true; };
        SystemSummary.Click += (_,_) => go(Capsule.CompactTab.System);
        DeviceSummary.Click += (_,_) => go(Capsule.CompactTab.Devices);
        MenuItem OledMenu(string label, Action action)
        { var item = new MenuItem { Header=label, Style = (Style)menuStyles["ClipboardMenuItem"] }; item.Click += (_,_)=>action(); return item; }
    }

    internal void SetPinned(HomeWidgets value)
    {
        pinned = value & HomeWidgets.All;
        FitWidth(fitWidth);
    }

    internal double DesiredHeight(double width)
    {
        bool On(HomeWidgets w)=>pinned.HasFlag(w);
        bool music=On(HomeWidgets.Music), sound=On(HomeWidgets.Volume), light=On(HomeWidgets.Brightness);
        bool sony=On(HomeWidgets.Sony)&&hasSony, status=On(HomeWidgets.Codex)||On(HomeWidgets.Timer)||On(HomeWidgets.Weather);
        bool side=width>=505&&sony&&(sound||light);
        double h=(status?30:0)+(status&&music?1:0)+(music||Inline.Visibility==Visibility.Visible?64:0)+27;
        if(side) h+=70;
        else h+=(sony?80:music&&(sound||light)?10:0)+(sound?26:0)+(light?34:0);
        return h;
    }

    internal void FitWidth(double width)
    {
        if(width <= 0) return;
        fitWidth=width;
        bool On(HomeWidgets w)=>pinned.HasFlag(w);
        Visibility V(bool on)=>on?Visibility.Visible:Visibility.Collapsed;
        bool music=On(HomeWidgets.Music), sound=On(HomeWidgets.Volume), light=On(HomeWidgets.Brightness);
        bool sony=On(HomeWidgets.Sony)&&hasSony, status=On(HomeWidgets.Codex)||On(HomeWidgets.Timer)||On(HomeWidgets.Weather);
        bool side=width>=505&&sony&&(sound||light);
        bool narrow=width<505;
        Quota.Visibility=V(On(HomeWidgets.Codex)); TimerBorder.Visibility=V(On(HomeWidgets.Timer)); WeatherBorder.Visibility=V(On(HomeWidgets.Weather));
        StatusGrid.ColumnDefinitions[0].Width=On(HomeWidgets.Codex)?new(1,GridUnitType.Star):new(0);
        StatusGrid.ColumnDefinitions[1].Width=On(HomeWidgets.Timer)?new(1,GridUnitType.Star):new(0);
        StatusGrid.ColumnDefinitions[2].Width=On(HomeWidgets.Weather)?new(1,GridUnitType.Star):new(0);
        StatusGrid.Visibility=V(status);
        StatusSeparator.Visibility=V(status&&music);
        HomeGrid.RowDefinitions[0].Height=new(status?30:0);
        HomeGrid.RowDefinitions[1].Height=new(status&&music?1:0);
        HomeGrid.RowDefinitions[2].Height=new(music?64:Inline.Visibility==Visibility.Visible?64:0);
        HomePlayer.Visibility=V(music);
        HomePlayer.Margin=new(0,3,0,3);
        HomePlayer.ColumnDefinitions[0].Width=new(60);
        Album.Width=Album.Height=54;
        Prev.Width=Next.Width=26; Play.Width=29;
        Prev.Height=Next.Height=Play.Height=28;
        Track.FontSize=14; Artist.FontSize=11;
        Signal.Visibility=V(!narrow);
        SonyBlock.Visibility=V(sony);
        Grid.SetRow(SonyBlock,side?4:3); Grid.SetRowSpan(SonyBlock,side?2:1);
        Grid.SetColumn(SonyBlock,side?1:0); Grid.SetColumnSpan(SonyBlock,side?1:2);
        SonyBlock.Margin=side?new(0,0,0,0):new(0,5,0,3);
        SonyBlock.BorderThickness=side?new(1,0,0,0):new(0);
        HomeGrid.ColumnDefinitions[1].Width=new(side?248:0);
        SoundRow.Visibility=V(sound); LightRow.Visibility=V(light);
        SoundRow.Margin=LightRow.Margin=side?new(0,0,8,0):new(0);
        VolumeCaption.Visibility=BrightnessCaption.Visibility=Visibility.Collapsed;
        HomeGrid.RowDefinitions[4].Height=new(sound||side?26:0);
        HomeGrid.RowDefinitions[5].Height=new(light||side?34:0);
        ControlsSeparator.Visibility=V(music&&(sony||sound||light));
        SystemSummary.Visibility=V(On(HomeWidgets.System)); DeviceSummary.Visibility=V(On(HomeWidgets.Devices));
        EmptyHome.Visibility=V(pinned==HomeWidgets.None);
        if (!sound&&!light) { Inline.Child=null; Inline.Visibility=Visibility.Collapsed; }
    }

    static readonly Geometry PlayShape = Geometry.Parse("M2,2 L22,14 L2,26 Z");
    static readonly Geometry PauseShape = Geometry.Parse("M2,2 H8 V26 H2 Z M15,2 H21 V26 H15 Z");

    static void Click(Button button)
    {
        if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal void ShowSonyCodec(string? codec)
    {
        SonyCodec.Text = codec ?? "";
        SonyCodec.Visibility = codec != null ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void UpdateVolume(VolumeState state)
    {
        Volume.IsEnabled = state.Available;
        if (adjusting) return;
        Volume.Value = state.Level;
        VolumeLabel.Text = state.Available ? $"{state.Level:P0}" : "—";
        Mixer.Content = state.Muted ? "\uE74F" : "\uE767";
    }

    internal void Render()
    {
        Quota.IsEnabled = data.CodexInstalled == true;
        var entry = data.DisplayLimit;
        Remaining.Text = entry == null ? "—" : $"{entry.Remaining}%";
        if (entry?.Reset is { } reset && reset > DateTimeOffset.Now)
        {
            var delta = reset - DateTimeOffset.Now;
            Reset.Text = delta.TotalHours >= 24 ? $"· {Math.Ceiling(delta.TotalDays):0}{Ui.Pick("д", "d")}" : $"· {(int)delta.TotalHours:00}:{delta.Minutes:00}";
        }
        else Reset.Text = "";
        Quota.ToolTip = data.QuotaHint + (Quota.Content == LimitFace ? Ui.Pick(" · Показать питомца", " · Show pet") : Ui.Pick(" · Показать лимиты", " · Show usage"));
        Time.Text = string.IsNullOrEmpty(tools.TimeLabel.Text) ? "–:––" : tools.TimeLabel.Text;
        Timer.ToolTip = tools.Active && !tools.Running ? Ui.Pick("Таймер на паузе", "Timer paused") : Ui.Pick("Таймер", "Timer");
        Forecast.ToolTip = data.Weather?.Place ?? (data.City.Length == 0 ? Ui.Pick("Выбрать город", "Choose city") : data.City);
        Temperature.Text = data.Weather is { } w ? $"{w.Temperature:0}°" : data.City.Length == 0 ? "+" : "—";
        string Percent(double? value) => value.HasValue ? $"{value:0}%" : "–";
        SystemValues.Text = $"CPU {Percent(data.Load.Cpu)}   GPU {Percent(data.Load.Gpu)}   RAM {Percent(data.Load.Ram)}";
        DeviceValues.Text = Ui.Pick("Заряд: ", "Battery: ") + data.Charge;
        RenderMedia();
    }

    internal void RenderMedia()
    {
        Art.ImageSource = player.Cover.ImageSource;
        Track.Text = string.IsNullOrEmpty(player.Title.Text) ? Ui.Pick("Нет воспроизведения", "Nothing playing") : player.Title.Text;
        Artist.Text = !player.Toggle.IsEnabled && string.IsNullOrEmpty(player.Artist.Text) ? Ui.Pick("Включите музыку или видео", "Play music or a video") : player.Artist.Text;
        bool empty = player.NoSession;
        Timeline.Visibility = Transport.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRowSpan(NowPlaying, empty ? 2 : 1);
        Track.FontSize = 14;
        Track.ToolTip = Track.Text;
        Artist.ToolTip = Artist.Text;
        PlayGlyph.Data = player.Toggle.Content is "\uE769" ? PauseShape : PlayShape;
        Play.ToolTip = player.Toggle.ToolTip;
        Play.IsEnabled = player.Toggle.IsEnabled;
        Next.IsEnabled = player.Next.IsEnabled;
        Prev.IsEnabled = player.Previous.IsEnabled;
    }

    async Task ReadLight()
    {
        if (reading || writing || adjustingLight || lightWriter?.Busy==true) return;
        reading = true;
        Brightness.IsEnabled = false;
        try
        {
            monitors = (await MonitorBrightness.Get()).Where(m => m.Apply != null).ToArray();
            if (monitors.Count == 0) { LightLabel.Text = "—"; return; }
            Brightness.Value = monitors.Average(m => m.Level) / 100;
            LightLabel.Text = $"{Brightness.Value:P0}";
            Brightness.IsEnabled = true;
        }
        catch { LightLabel.Text = "—"; }
        finally { reading = false; }
    }

    async Task WriteLight(double level)
    {
        if (writing || reading || monitors.Count == 0) return;
        writing = true;
        try
        {
            int value = (int)Math.Round(level * 100);
            bool success = await Task.Run(() =>
            {
                bool ok = true;
                foreach (var monitor in monitors)
                {
                    try { ok &= monitor.Apply!(value); }
                    catch { ok = false; }
                }
                return ok;
            });
            MonitorBrightness.Invalidate();
            if(Math.Abs(Brightness.Value-level)<.005) LightLabel.Text = success ? $"{value}%" : "-";
        }
        finally { writing = false; }
    }
}
