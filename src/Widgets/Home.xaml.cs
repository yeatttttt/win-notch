using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using WinNotch.Integration;
using WinNotch.Audio;

namespace WinNotch.Widgets;

public partial class Home : UserControl
{
    readonly LiveData data;
    readonly ToolsPanel tools;
    readonly Player player;
    IReadOnlyList<MonitorBrightness.Entry> monitors = [];
    bool reading, writing, adjusting, adjustingLight;
    LatestWriter<double>? lightWriter;

    internal Home(LiveData source, ToolsPanel tools, Player player, Action<Capsule.CompactTab> go, Action<float> volume, Headphones.SonyHeadphoneProvider? sony = null, Action? openSony = null)
    {
        InitializeComponent();
        data = source;
        if (!SystemParameters.ClientAreaAnimation)
            Quota.Style = Timer.Style = Forecast.Style = (Style)Resources["Bare"];
        HomeGrid.SizeChanged += (_,_) => Fit();
        var pet = new PetView(data.Pets,28);
        if (sony != null && openSony != null)
        {
            var quick = new SonyQuick(sony,openSony,true,96);
            SonyControl.Content = quick;
            (bool Show, bool Side)? previous = null;
            void Space()
            {
                bool show = quick.Visibility == Visibility.Visible;
                bool side = show && HomeGrid.ActualWidth >= 590;
                if (previous == (show, side)) return;
                previous = (show, side);
                SonyBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                Grid.SetRow(SonyBlock, side ? 4 : 3);
                Grid.SetRowSpan(SonyBlock, side ? 2 : 1);
                Grid.SetColumn(SonyBlock, side ? 1 : 0);
                Grid.SetColumnSpan(SonyBlock, side ? 1 : 2);
                SonyBlock.Margin = side ? new(0,6,0,6) : new(0,20,0,4);
                SonyBlock.BorderThickness = side ? new(1,0,0,0) : new(0);
                HomeGrid.ColumnDefinitions[1].Width = new GridLength(side ? 376 : 0);
                SoundRow.Margin = LightRow.Margin = side ? new(0,0,20,0) : new(0);
                Apps.Visibility = Displays.Visibility = VolumeLabel.Visibility = LightLabel.Visibility =
                    side ? Visibility.Collapsed : Visibility.Visible;
                VolumeCaption.Visibility = BrightnessCaption.Visibility = show && !side ? Visibility.Visible : Visibility.Collapsed;
            }
            quick.AvailabilityChanged += Space;
            HomeGrid.SizeChanged += (_,_) => Space();
            Space();
        }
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

    void FitStatus()
    {
        bool show = Quota.Visibility == Visibility.Visible;
        StatusGrid.ColumnDefinitions[0].Width = show ? new(4, GridUnitType.Star) : new(0);
        TimerBorder.BorderThickness = show ? new(1,0,0,0) : new(0);
    }

    void Fit()
    {
        FitStatus();
        bool narrow = HomeGrid.ActualWidth < 590;
        HomeGrid.RowDefinitions[2].Height = new(narrow ? 94 : 135);
        HomePlayer.Margin = narrow ? new(0,4,0,4) : new(0,10,0,14);
        HomePlayer.ColumnDefinitions[0].Width = new(narrow ? 86 : 126);
        Album.Width = Album.Height = narrow ? 76 : 104;
        Prev.Width = Next.Width = narrow ? 34 : 54;
        Play.Width = narrow ? 40 : 56;
        Track.FontSize = narrow ? 17 : player.NoSession ? 21 : 24;
        Artist.FontSize = narrow ? 13 : 18;
        Signal.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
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
        Quota.Visibility = data.CodexInstalled == true ? Visibility.Visible : Visibility.Collapsed;
        FitStatus();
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
        Track.FontSize = HomeGrid.ActualWidth < 590 ? 17 : empty ? 21 : 24;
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
