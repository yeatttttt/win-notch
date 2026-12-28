using System.Windows.Media.Animation;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using WinNotch.Integration;
using WinNotch.Audio;

namespace WinNotch.Widgets;

public partial class Home : UserControl
{
    readonly LiveData data;
    readonly ToolsPanel tools;
    readonly Player player;
    readonly Gauge quota = new(23, "#BC9AFF", true);
    IReadOnlyList<MonitorBrightness.Entry> monitors = [];
    bool reading, writing, adjusting, adjustingLight;
    LatestWriter<double>? lightWriter;

    internal Home(LiveData source, ToolsPanel tools, Player player, Action<Capsule.CompactTab> go, Action settings, Action<float> volume, Headphones.SonyHeadphoneProvider? sony = null, Action? openSony = null)
    {
        InitializeComponent();
        data = source;
        var pet = new PetView(data.Pets,72);
        if (sony != null && openSony != null)
        {
            var quick = new SonyQuick(sony,openSony,true);
            SonyControl.Content = quick;
            void Space()
            {
                bool show = quick.Visibility == Visibility.Visible;
                HomeGrid.RowDefinitions[0].Height = new(32);
                HomeGrid.RowDefinitions[1].Height = new(show ? 72 : 92);
                HomeGrid.RowDefinitions[2].Height = new(show ? 68 : 86);
                HomePlayer.Margin = show ? new(2,2,2,2) : new(2,10,2,10);
                pet.Width=pet.Height=show?52:72;
                Mixer.Height=Apps.Height=Light.Height=Displays.Height=show?26:32;
                VolumeCaption.Visibility=BrightnessCaption.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            }
            quick.IsVisibleChanged += (_,_) => Space();
            quick.SizeChanged += (_,_) => Space();
            Space();
        }
        this.tools = tools;
        this.player = player;
        Ring.Content = quota;
        Settings.Click += (_,_) => settings();
        var flip = new ScaleTransform();
        Quota.RenderTransformOrigin = new(.5,.5);
        Quota.RenderTransform = flip;
        Quota.Click += (_,_) =>
        {
            if (flip.HasAnimatedProperties) return;
            void Swap() => Quota.Content = Quota.Content == pet ? LimitFace : pet;
            if (!SystemParameters.ClientAreaAnimation) { Swap(); return; }
            var fold = new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(125)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            fold.Completed += (_,_) =>
            {
                Swap();
                var unfold = new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(175)) { EasingFunction = new QuadraticEase() };
                unfold.Completed += (_,_) => flip.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                flip.BeginAnimation(ScaleTransform.ScaleXProperty,unfold);
            };
            flip.BeginAnimation(ScaleTransform.ScaleXProperty,fold);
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
        Date.Text = DateTime.Now.ToString(Ui.Pick("HH:mm   ·   d MMMM, dddd", "HH:mm   ·   dddd, MMMM d"),
            System.Globalization.CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU"));
        Quota.Visibility = data.CodexInstalled == true ? Visibility.Visible : Visibility.Collapsed;
        var entry = data.DisplayLimit;
        Remaining.Text = entry == null ? "—" : $"{entry.Remaining}%";
        quota.Set(entry?.Remaining);
        Quota.ToolTip = data.QuotaHint + Ui.Pick(" · Перевернуть карточку", " · Flip card");
        Time.Text = tools.TimeLabel.Text;
        TimerLabel.Text = string.IsNullOrEmpty(tools.TimerTitle.Text) ? Ui.Pick("Таймер", "Timer") : tools.TimerTitle.Text;
        if (tools.Active && !tools.Running) TimerLabel.Text = Ui.Pick("Пауза", "Paused");
        City.Text = data.Weather?.Place ?? (data.City.Length == 0 ? Ui.Pick("Город", "City") : data.City);
        Temperature.Text = data.Weather is { } w ? $"{WeatherPage.Icon(w.Code)}  {w.Temperature:0}°" : data.City.Length == 0 ? "+" : "—";
        Art.ImageSource = player.Cover.ImageSource;
        Track.Text = string.IsNullOrEmpty(player.Title.Text) ? Ui.Pick("Нет воспроизведения", "Nothing playing") : player.Title.Text;
        Artist.Text = !player.Toggle.IsEnabled && string.IsNullOrEmpty(player.Artist.Text) ? Ui.Pick("Включите музыку или видео", "Play music or a video") : player.Artist.Text;
        Play.Content = player.Toggle.Content;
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
