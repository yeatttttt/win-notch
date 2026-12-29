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
    readonly AudioVolumeGesture volumeGesture=new();
    readonly LatestWriter<AudioVolumeIntent> volumeWriter;
    HomeWidgets pinned = HomeWidgets.Default;
    readonly Headphones.SonyHeadphoneProvider? headphoneProvider;
    internal bool HeadphoneControlsAvailable => headphoneProvider is { } provider && (provider.HasPairedDevice || provider.State.Connected);
    double fitWidth = 632;
    SonyQuick? quick;
    internal event Action? LayoutRequested;
    internal ContextMenu WidgetMenu => Customize.ContextMenu;
    internal void ShowWidgetMenu(FrameworkElement anchor){ var menu=WidgetMenu; menu.PlacementTarget=anchor; menu.IsOpen=true; }
    internal event Action<HomeWidgets>? PinsChanged;
    internal HomeWidgets Pinned => pinned;

    internal Home(LiveData source, ToolsPanel tools, Player player, Action<Capsule.CompactTab> go, Action<AudioVolumeIntent> volume, Headphones.SonyHeadphoneProvider? sony = null, Action? openSony = null)
    {
        InitializeComponent();
        data = source;
        FontFamily=Instrument.Font;
        QuotaCaption.Text="Codex"; QuotaDetail.Text=Ui.Pick("осталось","left"); TimerCaption.Text=Ui.Pick("Таймер","Timer");
        TintFact(Quota, Oled.BrushFrom("#B9A2F0").Color, QuotaCaption, CodexIcon);
        TintFact(Timer, Oled.BrushFrom("#E9A86B").Color, TimerCaption, TimerIcon);
        TintFact(Forecast, Oled.BrushFrom("#8ABFE8").Color, WeatherCaption, WeatherIcon);

        SetFactAnimationPolicy(null);
        HomeGrid.SizeChanged += (_,_) => FitWidth(HomeGrid.ActualWidth);
        var pet = new PetView(data.Pets,20);
        if (sony != null && openSony != null)
        {
            quick = new SonyQuick(sony,openSony,separateSystem:true,alwaysVisible:true, instrumentSegment:(Style)Resources["InstrumentSegment"], instrumentSlider:(Style)Resources["InstrumentSlider"], instrumentGear:(Style)Resources["Bare"]);
            quick.AvailabilityChanged += ()=>LayoutRequested?.Invoke();
            SonyControl.Content = quick;
            SonyBlock.Visibility = Visibility.Visible;
            headphoneProvider = sony;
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

        PetButton.Click += (_,_) => { PetButton.Content=ReferenceEquals(PetButton.Content,pet)?PetBadge:pet; };
        Quota.Click += (_,_) => go(Capsule.CompactTab.Codex);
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
            Inline.Child = !open ? null : Oled.Scroll(sound ? new SoundAndDisplay(true) : new BrightnessPanel());
            Inline.Height = open ? 176 : 0;
            LayoutRequested?.Invoke();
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
        volumeWriter=Player.DragBound(Volume,v=>VolumeLabel.Text=$"{v:P0}",volumeGesture.Bind,
            intent=>{volume(intent);return Task.CompletedTask;},held=>{adjusting=held;volumeGesture.Capture(held);});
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
        FitWidth(fitWidth);
    }

    // Tint only semantic labels/icons. Numeric readings keep their original
    // foreground, and the button's hit target/background never changes.
    internal readonly Dictionary<TextBlock,System.Windows.Media.Animation.AnimationClock> FactColorClocks=new();
    bool? factAnimationOverride;
    internal bool FactAnimationEnabled=>factAnimationOverride??SystemParameters.ClientAreaAnimation;
    // Per-instance policy seam for detached native fixtures. Null always
    // follows the actual Windows preference; never change global OS settings.
    internal void SetFactAnimationPolicy(bool? animated)
    {
        factAnimationOverride=animated;Quota.Style=Timer.Style=Forecast.Style=(Style)Resources[FactAnimationEnabled?"Status":"StatusStill"];
    }
    void TintFact(Button button,Color hover,params TextBlock[] fields)
    {
        var channels=fields.Select(field=>
        {
            var rested=(field.Foreground as SolidColorBrush)?.Color??Color.FromRgb(169,175,185);
            var brush=new SolidColorBrush(rested);
            field.Foreground=brush;
            return (Field:field,Brush:brush,Rested:rested);
        }).ToArray();
        void Paint(bool over)
        {
            foreach(var channel in channels)
            {
                var current=channel.Brush.Color;
                var target=over&&button.IsEnabled?hover:channel.Rested;
                channel.Brush.BeginAnimation(SolidColorBrush.ColorProperty,null);
                channel.Brush.Color=target;
                FactColorClocks.Remove(channel.Field);
                if(FactAnimationEnabled&&current!=target)
                {
                    var animation=new System.Windows.Media.Animation.ColorAnimation(current,target,TimeSpan.FromMilliseconds(150))
                    { FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop,
                      EasingFunction=new System.Windows.Media.Animation.CubicEase { EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut } };
                    var clock=(System.Windows.Media.Animation.AnimationClock)animation.CreateClock(true);
                    FactColorClocks[channel.Field]=clock;
                    channel.Brush.ApplyAnimationClock(SolidColorBrush.ColorProperty,clock);
                }
            }
        }
        button.MouseEnter+=(_,_)=>Paint(true);
        button.MouseLeave+=(_,_)=>Paint(false);
        button.IsEnabledChanged+=(_,_)=>Paint(button.IsMouseOver);
    }

    void SetupPins(Action<Capsule.CompactTab> go)
    {
        Customize.ToolTip = Ui.Pick("Настроить главную", "Customize Home");
        Customize.Content=Ui.Pick("Выбрать виджеты","Choose widgets");
        System.Windows.Automation.AutomationProperties.SetName(Customize, (string)Customize.ToolTip);
        EmptyHome.Text = Ui.Pick("Добавьте виджеты на главную", "Pin widgets to Home");
        var menuStyles = new ResourceDictionary { Source = new Uri("/WinNotch;component/Widgets/ClipboardMenu.xaml",UriKind.Relative) };
        var menu = new ContextMenu { Style = (Style)menuStyles["ClipboardMenu"], FontFamily=Instrument.Font };
        var widgets = new (HomeWidgets Widget,string Label)[]
        {
            (HomeWidgets.Music, Ui.Pick("Плеер", "Player")),
            (HomeWidgets.Volume, Ui.Pick("Громкость", "Volume")),
            (HomeWidgets.Brightness, Ui.Pick("Яркость", "Brightness")),
            (HomeWidgets.Sony, Ui.Pick("Управление наушниками", "Headphone controls")),
            (HomeWidgets.Codex, "Codex"),
            (HomeWidgets.Timer, Ui.Pick("Таймер", "Timer")),
            (HomeWidgets.Weather, Ui.Pick("Погода", "Weather")),
            (HomeWidgets.Devices, Ui.Pick("Устройства", "Devices"))
        };
        menu.Items.Add(new MenuItem { Header=Ui.Pick("Закрепить на главной","Pin to Home"), Style=(Style)menuStyles["ClipboardMenuItem"], IsEnabled=false });
        foreach (var (widget,label) in widgets)
        {
            var item = new MenuItem { Header = label, Style = (Style)menuStyles["ClipboardMenuItem"], IsCheckable = true, StaysOpenOnClick = true };
            if(widget==HomeWidgets.Sony) item.ToolTip=Ui.Pick("Появляется только при наличии поддерживаемых наушников. Сейчас: WH-1000XM6.","Appears only with supported headphones. Currently WH-1000XM6.");
            item.Click += (_,_) => { SetPinned(item.IsChecked ? pinned | widget : pinned & ~widget); PinsChanged?.Invoke(pinned); };
            menu.Opened += (_,_) => item.IsChecked = pinned.HasFlag(widget);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header=Ui.Pick("Открыть раздел","Open section"), Style=(Style)menuStyles["ClipboardMenuItem"], IsEnabled=false });
        menu.Items.Add(OledMenu(Ui.Pick("Открыть плеер", "Open player"), ()=>go(Capsule.CompactTab.Player)));
        var codexAction=OledMenu("Codex", ()=>go(Capsule.CompactTab.Codex)); menu.Items.Add(codexAction);
        menu.Opened += (_,_)=>codexAction.IsEnabled=data.CodexInstalled==true;
        Customize.ContextMenu = menu;
        Customize.Click += (_,_) => ShowWidgetMenu(Customize);
        DeviceSummary.Click += (_,_) => go(Capsule.CompactTab.Devices);
        MenuItem OledMenu(string label, Action action)
        { var item = new MenuItem { Header=label, Style = (Style)menuStyles["ClipboardMenuItem"] }; item.Click += (_,_)=>action(); return item; }
    }

    internal void SetPinned(HomeWidgets value)
    {
        pinned = value & HomeWidgets.All;
        if(Inline.Child!=null && Inline.Tag is bool sound && !pinned.HasFlag(sound?HomeWidgets.Volume:HomeWidgets.Brightness))
        { Inline.Child=null; Inline.Visibility=Visibility.Collapsed; Apps.Content=Displays.Content="\uE76C"; }
        FitWidth(fitWidth);
    }

    readonly record struct Layout(bool Music,bool Sound,bool Light,bool Sony,bool Status,bool Side,bool DualSliders,bool Narrow,bool Summary,bool Empty,bool StackTransport,double ControlTop,double VolumeRow,double LightRow,double ControlBottom,double Extra)
    {
        internal double Height => (Status?44:0)+(Music?(StackTransport?120:88):0)+ControlTop+VolumeRow+LightRow+ControlBottom+(Summary?28:0)+(Empty?44:0)+Extra;
    }

    Layout Plan(double width)
    {
        bool On(HomeWidgets w)=>pinned.HasFlag(w);
        bool music=On(HomeWidgets.Music), sound=On(HomeWidgets.Volume), light=On(HomeWidgets.Brightness);
        bool sony=On(HomeWidgets.Sony)&&HeadphoneControlsAvailable, status=On(HomeWidgets.Codex)||On(HomeWidgets.Timer)||On(HomeWidgets.Weather);
        bool side=width>=580&&sony&&(sound||light);
        bool dual=width>=580&&!sony&&sound&&light;
        bool narrow=width<580;
        var extra=sony?(quick?.InstrumentExtraHeight??0):0;
        double controlTop=side?4:sony?58+extra:sound||light?12:0;
        double volumeRow=sound||side?28:0;
        double lightRow=side?Math.Max(30,28+extra):light&&!dual?28:0;
        double controlBottom=sony||sound||light?6:0;
        return new(music,sound,light,sony,status,side,dual,narrow,On(HomeWidgets.Devices),!music&&!sound&&!light&&!sony&&!status&&!On(HomeWidgets.Devices),width<400,
            controlTop,volumeRow,lightRow,controlBottom,Inline.Visibility==Visibility.Visible?181:0);
    }
    internal double DesiredHeight(double width) => Plan(width).Height;

    internal void FitWidth(double width)
    {
        if(width <= 0) return;
        fitWidth=width;
        var p=Plan(width);
        bool On(HomeWidgets w)=>pinned.HasFlag(w);
        Visibility V(bool on)=>on?Visibility.Visible:Visibility.Collapsed;
        CodexFact.Visibility=V(On(HomeWidgets.Codex)); TimerBorder.Visibility=V(On(HomeWidgets.Timer)); WeatherBorder.Visibility=V(On(HomeWidgets.Weather));
        StatusGrid.ColumnDefinitions[0].Width=On(HomeWidgets.Codex)?new(1,GridUnitType.Star):new(0);
        StatusGrid.ColumnDefinitions[1].Width=On(HomeWidgets.Timer)?new(1,GridUnitType.Star):new(0);
        StatusGrid.ColumnDefinitions[2].Width=On(HomeWidgets.Weather)?new(1,GridUnitType.Star):new(0);
        StatusGrid.Visibility=V(p.Status);
        FitFactText(width);
        TimerCaption.Visibility=V(width>=480||!On(HomeWidgets.Codex));
        Time.Margin=TimerCaption.Visibility==Visibility.Collapsed?new(6,0,0,0):new(0);
        WeatherCaption.Visibility=V(width>=580||!On(HomeWidgets.Codex));
        Temperature.Margin=WeatherCaption.Visibility==Visibility.Collapsed?new(6,0,0,0):new(0);
        HomeGrid.RowDefinitions[0].Height=new(p.Status?44:0);
        HomeGrid.RowDefinitions[1].Height=new(0);
        HomeGrid.RowDefinitions[2].Height=new(p.Music?(p.StackTransport?120:88):0);
        HomePlayer.RowDefinitions[0].Height=new(p.StackTransport?68:36);
        NowPlaying.RowDefinitions[0].Height=new(36);
        NowPlaying.RowDefinitions[1].Height=new(p.StackTransport?32:0);
        Grid.SetRow(Transport,p.StackTransport?1:0); Grid.SetColumnSpan(TrackStack,p.StackTransport?3:1);
        Transport.HorizontalAlignment=HorizontalAlignment.Right;
        HomePlayer.Visibility=V(p.Music);
        Signal.Visibility=V(!p.Narrow);
        SonyBlock.Visibility=V(p.Sony);
        Grid.SetRow(SonyBlock,p.Side?4:3); Grid.SetRowSpan(SonyBlock,p.Side?2:1);
        Grid.SetColumn(SonyBlock,p.Side?1:0); Grid.SetColumnSpan(SonyBlock,p.Side?1:2);
        SonyBlock.Margin=p.Side?new(0,8,0,0):new(0,8,0,4);
        SonyBlock.Padding=p.Side?new(12,0,0,0):new(0);
        SonyBlock.BorderThickness=p.Side?new(1,0,0,0):new(0);
        HomeGrid.ColumnDefinitions[1].Width=p.Side||p.DualSliders?new GridLength(width/2):new(0);
        Grid.SetRow(LightRow,p.DualSliders?4:5); Grid.SetColumn(LightRow,p.DualSliders?1:0);
        SoundRow.Visibility=V(p.Sound); LightRow.Visibility=V(p.Light);
        SoundRow.Margin=p.Side||p.DualSliders?new(0,0,12,0):new(0); LightRow.Margin=p.Side?new(0,0,12,0):p.DualSliders?new(12,0,0,0):new(0);
        HomeGrid.RowDefinitions[3].Height=new(p.ControlTop);
        HomeGrid.RowDefinitions[4].Height=new(p.VolumeRow);
        HomeGrid.RowDefinitions[5].Height=new(p.LightRow);
        HomeGrid.RowDefinitions[8].Height=new(p.ControlBottom);
        ControlsSeparator.Visibility=V(p.Music&&(p.Sony||p.Sound||p.Light));
        DeviceSummary.Visibility=V(On(HomeWidgets.Devices));
        EmptyHome.Visibility=Customize.Visibility=V(p.Empty);
        EmptyHome.Text=p.Empty&&On(HomeWidgets.Sony)&&!p.Sony?Ui.Pick("Нет поддерживаемых наушников","No supported headphones"):Ui.Pick("Добавьте виджеты на главную","Pin widgets to Home");
        PinRow.Visibility=V(p.Summary||p.Empty);
        PinRow.Margin=p.Empty?new(0,10,0,2):new(0);
        if (!p.Sound&&!p.Light) { Inline.Child=null; Inline.Visibility=Visibility.Collapsed; }
    }

    void FitFactText(double width)
    {
        bool codex=pinned.HasFlag(HomeWidgets.Codex);
        int slots=(codex?1:0)+(pinned.HasFlag(HomeWidgets.Timer)?1:0)+(pinned.HasFlag(HomeWidgets.Weather)?1:0);
        if(!codex||slots==0)return;
        double available=width/slots-8-28-2-10; // retain breathing room for WPF layout rounding and full reset
        double TextWidth(TextBlock value) => new FormattedText(value.Text??"",System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,new Typeface(value.FontFamily,value.FontStyle,value.FontWeight,value.FontStretch),value.FontSize,
            Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace+value.Margin.Left+value.Margin.Right;
        double core=TextWidth(QuotaCaption)+TextWidth(Remaining);
        double resetWidth=TextWidth(Reset)-Reset.Margin.Left-Reset.Margin.Right;
        bool inline=Reset.Text.Length>0&&core+resetWidth+7<=available;
        bool below=Reset.Text.Length>0&&!inline&&resetWidth<=available&&core<=available;
        // A whole reset timestamp matters more than a one-line presentation.
        // On narrow displays use the existing 44-DIP status row, not a wider capsule.
        if (below!=(LimitFace.Children.IndexOf(Reset)==0))
        {
            LimitFace.Children.Remove(Reset);
            if(below) { DockPanel.SetDock(Reset,Dock.Bottom); LimitFace.Children.Insert(0,Reset); }
            else { DockPanel.SetDock(Reset,Dock.Left); LimitFace.Children.Add(Reset); }
        }
        Reset.Margin=below?new(0,1,0,0):new(7,0,0,0);
        Quota.Height=below?38:28;
        Reset.Visibility=inline||below?Visibility.Visible:Visibility.Collapsed;
        QuotaDetail.Visibility=core+(inline?resetWidth+7:0)+TextWidth(QuotaDetail)<=available
            ?Visibility.Visible:Visibility.Collapsed;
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
        if(volumeGesture.Update(state))
        {
            volumeWriter.CancelPending();
            if(Volume.IsMouseCaptured)Volume.ReleaseMouseCapture();
            adjusting=false;
        }
        Volume.IsEnabled = state.Available;
        if (adjusting) return;
        Volume.Value = state.Available ? state.Level : 0;
        VolumeLabel.Text = state.Available ? $"{state.Level:P0}" : "—";
        Mixer.Content = state.Muted ? "\uE74F" : "\uE767";
    }

    internal void Render()
    {
        PetButton.IsEnabled = Quota.IsEnabled = data.CodexInstalled == true;
        var entry = data.DisplayLimit;
        Remaining.Text = entry == null ? "—" : $"{entry.Remaining}%";
        if (entry?.Reset is { } reset && reset > DateTimeOffset.Now)
        {
            var delta = reset - DateTimeOffset.Now;
            Reset.Text = Ui.Pick("до ","at ") + reset.ToLocalTime().ToString(reset.ToLocalTime().Date==DateTime.Today?"HH:mm":"dd.MM HH:mm");
        }
        else Reset.Text = "";
        FitFactText(fitWidth);
        Quota.ToolTip = data.QuotaHint; PetButton.ToolTip=Ui.Pick("Показать или скрыть питомца","Toggle pet");
        Time.Text = string.IsNullOrEmpty(tools.TimeLabel.Text) ? "–:––" : tools.TimeLabel.Text;
        Timer.ToolTip = tools.Active && !tools.Running ? Ui.Pick("Таймер на паузе", "Timer paused") : Ui.Pick("Таймер", "Timer");
        Forecast.ToolTip = data.Weather?.Place ?? (data.City.Length == 0 ? Ui.Pick("Выбрать город", "Choose city") : data.City);
        WeatherCaption.Text=data.Weather?.Place??(data.City.Length>0?data.City:Ui.Pick("Город","City"));
        Temperature.Text = data.Weather is { } w ? $"{w.Temperature:0}°" : "—";
        DeviceValues.Text = Ui.Pick("Заряд: ", "Battery: ") + data.Charge;
        RenderMedia();
    }

    internal void RenderMedia()
    {
        Art.ImageSource = player.Cover.ImageSource;
        Track.Text = string.IsNullOrEmpty(player.Title.Text) ? Ui.Pick("Нет воспроизведения", "Nothing playing") : player.Title.Text;
        Artist.Text = !player.Toggle.IsEnabled && string.IsNullOrEmpty(player.Artist.Text) ? Ui.Pick("Включите музыку или видео", "Play music or a video") : player.Artist.Text;
        bool empty = player.NoSession;
        Timeline.Visibility = Transport.Visibility = Visibility.Visible;
        Grid.SetRowSpan(NowPlaying,1);
        Track.FontSize = 16;
        Track.ToolTip = Track.Text;
        Artist.ToolTip = Artist.Text;
        bool playing=player.Toggle.Content is "\uE769";
        PlayGlyph.Data = playing ? PauseShape : PlayShape;
        PlayGlyph.RenderTransform = playing ? Transform.Identity : new TranslateTransform(2,0);
        Play.ToolTip = player.Toggle.ToolTip;
        Play.IsEnabled = !empty && player.Toggle.IsEnabled;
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
            if (monitors.Count == 0) { Brightness.Value=0; LightLabel.Text = "—"; return; }
            Brightness.Value = monitors.Average(m => m.Level) / 100;
            LightLabel.Text = $"{Brightness.Value:P0}";
            Brightness.IsEnabled = true;
        }
        catch { Brightness.Value=0; LightLabel.Text = "—"; }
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
