using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using WinNotch.Headphones;

namespace WinNotch.Widgets;

internal static class SonyUi
{
    static readonly ResourceDictionary styles = new() { Source = new Uri("/WinNotch;component/Widgets/Oled.xaml", UriKind.Relative) };
    static readonly ControlTemplate plain = Template(9);
    static readonly ControlTemplate circle = Template(22);
    // A real antialiased ellipse avoids rounded-rectangle border artifacts at small sizes.
    static readonly ControlTemplate modeCircle = ModeTemplate(false);
    static readonly ControlTemplate parallelModeCircle = ModeTemplate(true);
    static ControlTemplate ModeTemplate(bool keyboardOnly) => (ControlTemplate)System.Windows.Markup.XamlReader.Parse($$"""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Grid x:Name="Face" RenderOptions.EdgeMode="Unspecified" SnapsToDevicePixels="False">
            <Ellipse x:Name="Ring" Fill="{TemplateBinding Background}" Stroke="{TemplateBinding BorderBrush}" StrokeThickness="1.25" RenderOptions.EdgeMode="Unspecified" SnapsToDevicePixels="False"/>
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".80"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".55"/></Trigger>
            {{(keyboardOnly ? "" : "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"Ring\" Property=\"Stroke\" Value=\"#9A9A9A\"/></Trigger>")}}
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".40"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal static ControlTemplate ModeCircle=>parallelModeCircle;
    internal static readonly ControlTemplate iconOnly = IconTemplate(false);
    internal static readonly ControlTemplate ParallelIconOnly = IconTemplate(true);
    static ControlTemplate IconTemplate(bool keyboardOnly) => (ControlTemplate)System.Windows.Markup.XamlReader.Parse($$"""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Face" Background="Transparent" Padding="2" CornerRadius="6" BorderThickness="1" BorderBrush="Transparent">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".7"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".5"/></Trigger>
            {{(keyboardOnly ? "" : "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"Face\" Property=\"BorderBrush\" Value=\"#888888\"/></Trigger>")}}
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    static ControlTemplate Template(int radius) => (ControlTemplate)System.Windows.Markup.XamlReader.Parse($$"""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Face" Background="{TemplateBinding Background}" CornerRadius="{{radius}}" BorderBrush="Transparent" BorderThickness="1" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".80"/><Setter TargetName="Face" Property="BorderBrush" Value="#525252"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".55"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#9A9A9A"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".40"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal static ScrollViewer Scroll() => new() { Style=(Style)styles["OledScroll"], VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, VerticalContentAlignment=VerticalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch };
    internal static Button Button(string label, Action click, bool compact = false)
    {
        var b = new Button { Content = label, Style = (Style)styles[typeof(Button)], Template=plain,
            FontSize = compact ? 13 : 14, FontFamily = new("Segoe UI"), Width = double.NaN, Height = double.NaN,
            MinHeight = compact ? 30 : 34, Background=Oled.BrushFrom("#242424"),Foreground=Brushes.White,
            Margin = new(3), Padding = compact ? new(8,4,8,4) : new(10,6,10,6), Focusable = true };
        b.Click += (_, _) => click();
        return b;
    }
    // Own line icons; no external artwork. Button names remain screen-reader accessible.
    internal static Button Round(string label,string icon,Action click,double size=37)
    {
        var b=Button(label,click,true);
        b.Width=b.Height=size; b.MinHeight=0; b.Padding=new(0); b.Template=icon is "anc" or "ambient" or "off" ? modeCircle : circle;
        b.ToolTip=label;
        System.Windows.Automation.AutomationProperties.SetName(b,label);
        if(icon=="gear"||icon=="refresh")
            b.Content=new TextBlock { Text=icon=="gear"?"\uE713":"\uE72C",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=18 };
        else
        {
            string path=icon switch
            {
                "anc"=>"M12,8 A3.1,3.1 0 1 1 11.99,8 Z M5,21 L5,19 Q5,16 12,16 Q19,16 19,19 L19,21 Z M4.3,14.8 A8.2,8.2 0 1 1 19.7,14.8",
                "ambient"=>"M12,8 A3.1,3.1 0 1 1 11.99,8 Z M5,21 L5,19 Q5,16 12,16 Q19,16 19,19 L19,21 Z M4.3,14.8 L4.35,14.8 M3.8,11.7 L3.85,11.7 M4.5,8.5 L4.55,8.5 M6.3,5.7 L6.35,5.7 M9,3.9 L9.05,3.9 M12,3.2 L12.05,3.2 M15,3.9 L15.05,3.9 M17.7,5.7 L17.75,5.7 M19.5,8.5 L19.55,8.5 M20.2,11.7 L20.25,11.7 M19.7,14.8 L19.75,14.8",
                "off"=>"M12,5 A7,7 0 1 1 11.99,5 Z",
                "standard"=>"M3,12 L6,12 L8,7 L11,17 L14,5 L17,17 L19,12 L21,12",
                "music"=>"M9,17 L9,5 L20,2 L20,14 M9,7 L20,4 M9,17 A3,2 0 1 1 3,17 A3,2 0 1 1 9,17 M20,14 A3,2 0 1 1 14,14 A3,2 0 1 1 20,14",
                _=>"M3,6 L21,6 L21,19 L3,19 Z M10,9 L16,12.5 L10,16 Z"
            };
            double glyphSize=icon=="off" ? Math.Round(size*14/40) : icon is "anc" or "ambient" ? Math.Round(size*22/40) : 20;
            var glyph=new System.Windows.Shapes.Path { Data=Geometry.Parse(path), Width=glyphSize,Height=glyphSize,Stretch=Stretch.Uniform,
                StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round };
            glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding("Foreground"){Source=b});
            b.Content=glyph;
        }
        return b;
    }
    internal static Button Gear(string label,Action click)
    {
        var b=Round(label,"gear",click,37);
        b.Template=iconOnly;b.Background=Brushes.Transparent;b.Foreground=Oled.BrushFrom("#B9B9B9");
        b.Margin=new(12,3,3,3);
        return b;
    }
    internal static Slider Slider(int min, int max, string label)
    {
        var s = new Slider { Style = (Style)styles[typeof(Slider)], Minimum = min, Maximum = max,
            IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 1, Height = 24 };
        System.Windows.Automation.AutomationProperties.SetName(s, label);
        return s;
    }
    internal static TextBlock Text(string text, double size = 14, string color = "#C4C4C4") =>
        new() { Text = text, FontSize = size, Foreground = Oled.BrushFrom(color), TextWrapping = TextWrapping.Wrap, Margin = new(3,3,3,3) };
    internal static string Status(SonyState state) => state.Busy ? Ui.Pick("Подключение / запрос…", "Connecting / requesting…")
        : !state.Connected ? Ui.Pick("Не подключены", "Disconnected")
        : state.Error == "confirm" ? Ui.Pick("Изменение не подтверждено", "Change not confirmed")
        : !state.Ready ? Ui.Pick("Управление недоступно", "Control unavailable")
        : Ui.Pick("Подключены", "Connected");
    internal static void Selected(Button button, bool selected)
    {
        if(selected)button.SetResourceReference(Control.BackgroundProperty,"Accent");
        else button.Background=Oled.BrushFrom("#292929");
        button.Foreground = selected ? Brushes.Black : Brushes.White;
        if(button.Template==modeCircle)
        {
            button.BorderBrush=selected?Brushes.Transparent:Oled.BrushFrom("#858585");
            if(!selected){button.Background=Brushes.Transparent;button.Foreground=Oled.BrushFrom("#B9B9B9");}
            if(button.Content is System.Windows.Shapes.Path glyph)glyph.StrokeThickness=selected?1.4:1.2;
        }
    }
}

internal sealed class SonyQuick : Border
{
    readonly SonyHeadphoneProvider provider;
    readonly Button[] modeButtons;
    readonly Button gear;
    readonly bool alwaysVisible;
    readonly bool instrument;
    readonly TextBlock? instrumentTitle;
    readonly TextBlock?[] instrumentMarks = new TextBlock?[3];
    double lastInstrumentExtra;
    void NotifyInstrumentLayout(){ if(instrument && lastInstrumentExtra!=InstrumentExtraHeight){lastInstrumentExtra=InstrumentExtraHeight;AvailabilityChanged?.Invoke();} }
    internal double InstrumentExtraHeight => (ambientRow.Visibility==Visibility.Visible?28:0)+(status.Visibility==Visibility.Visible?20:0);
    readonly TextBlock?[] captions = new TextBlock?[3];
    internal event Action? AvailabilityChanged;
    internal Button TransparencyButton => modeButtons[(int)NoiseMode.Ambient];
    readonly Slider ambient;
    readonly DockPanel ambientRow;
    readonly TextBlock status, level;
    readonly LatestWriter<int> ambientWriter;
    bool updating, subscribed;
    internal SonyQuick(SonyHeadphoneProvider source, Action open,bool separateSystem=false,double modeColumn=98,bool alwaysVisible=false, Style? instrumentSegment=null, Style? instrumentSlider=null, Style? instrumentGear=null)
    {
        provider=source;
        this.alwaysVisible=alwaysVisible;
        instrument=instrumentSegment!=null;
        ambientWriter=new(async next=>
        {
            if(provider.State is {Ready:true,Connected:true,Noise:{Mode:NoiseMode.Ambient} n}&&next!=n.Level)
                await provider.Noise(NoiseMode.Ambient,next,n.Focus);
        },100);
        Background=Brushes.Transparent; Padding=new(0); Margin=new(0,0,0,1);
        Visibility=Visibility.Collapsed;
        var panel=new StackPanel();Child=panel;
        var bar=new Grid();
        Grid? segments = null;
        bar.ColumnDefinitions.Add(new());bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});bar.ColumnDefinitions.Add(new());
        if (separateSystem)
        {
            bar.HorizontalAlignment = HorizontalAlignment.Center;
            bar.ColumnDefinitions[0].Width = new GridLength(2);
            bar.ColumnDefinitions[2].Width = new GridLength(30);
        }
        var modes=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center };
        Grid.SetColumn(modes,1);bar.Children.Add(modes);
        if(instrument)
        {
            System.Windows.Documents.TextElement.SetFontFamily(this,Instrument.Font); bar.Children.Clear();
            bar.ColumnDefinitions.Clear(); bar.RowDefinitions.Add(new(){Height=new GridLength(20)}); bar.RowDefinitions.Add(new(){Height=new GridLength(26)});
            bar.HorizontalAlignment=HorizontalAlignment.Stretch;
            instrumentTitle=new TextBlock { Text="Sony WH-1000XM6", FontFamily=Instrument.Font, FontSize=11, Foreground=Instrument.Muted, VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis };
            bar.Children.Add(instrumentTitle);
            segments=new Grid { Margin=new(0,0,0,0) };
            foreach(double size in new[]{140d,4d,104d,4d,52d})segments.ColumnDefinitions.Add(new(){Width=new GridLength(size,GridUnitType.Star)});
            Grid.SetRow(segments,1);bar.Children.Add(segments);
        }
        modeButtons=new Button[3];
        foreach(var mode in new[]{NoiseMode.Anc,NoiseMode.Ambient,NoiseMode.Off})
        {
            var label=mode switch {NoiseMode.Anc=>Ui.Pick("Шумоподавление","Noise Canceling"),
                NoiseMode.Ambient=>Ui.Pick("Прозрачность","Ambient Sound"),_=>Ui.Pick("Выкл.","Off")};
            var icon=mode switch{NoiseMode.Anc=>"anc",NoiseMode.Ambient=>"ambient",_=>"off"};
            var b=SonyUi.Round(label,icon,async()=>
            {
                if(provider.State.Noise is not {} n||n.Mode==mode)return;
                ambientWriter.CancelPending();
                await provider.Noise(mode,Math.Max(1,n.Level),n.Focus);
            },36);
            if(instrument)
            {
                b.ClearValue(Control.TemplateProperty); b.Style=instrumentSegment;
                b.Width=double.NaN; b.Height=26; b.Margin=new(0); b.Padding=new(0); b.Background=Oled.BrushFrom("#191C21"); b.HorizontalAlignment=HorizontalAlignment.Stretch;
                b.FontFamily=Instrument.Font; b.FontSize=11; b.Focusable=true;
                var text = new TextBlock { Text=mode == NoiseMode.Ambient && Ui.English ? "Ambient" : label, FontFamily=Instrument.Font, FontSize=11, VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis };
                var mark=new TextBlock { Text="✓", FontSize=11, Width=12, Visibility=Visibility.Collapsed, VerticalAlignment=VerticalAlignment.Center };
                mark.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                var content=new StackPanel { Orientation=Orientation.Horizontal, Margin=new(4,0,4,0) };
                content.Children.Add(mark);content.Children.Add(text);
                b.Content=content;instrumentMarks[(int)mode]=mark;
                Grid.SetColumn(b,(int)mode switch { (int)NoiseMode.Anc=>0, (int)NoiseMode.Ambient=>2, _=>4 });
                segments!.Children.Add(b);modeButtons[(int)mode]=b;
                System.Windows.Automation.AutomationProperties.SetName(b,label);
                continue;
            }
            double width = separateSystem ? mode switch { NoiseMode.Anc => 93, NoiseMode.Ambient => 75, _ => 43 } : modeColumn;
            var column=new StackPanel{Width=width,HorizontalAlignment=HorizontalAlignment.Center};
            b.HorizontalAlignment=HorizontalAlignment.Center;b.Margin=new(0,0,0,1);
            column.Children.Add(b);
            var caption=SonyUi.Text(mode switch
            {
                NoiseMode.Anc=>Ui.Pick("Шумоподавление","Noise canceling"),
                NoiseMode.Ambient=>Ui.Pick("Прозрачность","Ambient sound"),
                _=>Ui.Pick("Выкл.","Off")
            },11,"#D0D0D0");
            caption.Margin=new(0);caption.TextAlignment=TextAlignment.Center;
            caption.TextWrapping=TextWrapping.NoWrap;caption.IsHitTestVisible=false;
            if (separateSystem)
            {
                b.Template = SonyUi.iconOnly;
                b.Width = 32;
                b.Height = 27;
                if (b.Content is System.Windows.Shapes.Path glyph)
                {
                    glyph.Width = glyph.Height = mode == NoiseMode.Off ? 16 : 20;
                    if (mode != NoiseMode.Off)
                    {
                        glyph.Data = Geometry.Parse(mode == NoiseMode.Anc
                            ? "M12,8 A3.1,3.1 0 1 1 11.99,8 Z M5,21 A7,6 0 0 1 19,21 M4,14 A8.5,8.5 0 1 1 20,14"
                            : "M12,8 A3.1,3.1 0 1 1 11.99,8 Z M5,21 A7,6 0 0 1 19,21 M4,14 h.1 M3.5,10 h.1 M5,6 h.1 M8,3 h.1 M12,2 h.1 M16,3 h.1 M19,6 h.1 M20.5,10 h.1 M20,14 h.1");
                    }
                    glyph.StrokeThickness = 2;
                }
                caption.FontSize = 10.5;
                if (Ui.English) caption.Text = mode switch { NoiseMode.Anc => "Noise cancel", NoiseMode.Ambient => "Ambient", _ => "Off" };
                captions[(int)mode] = caption;
            }
            column.Children.Add(caption);
            modeButtons[(int)mode]=b;modes.Children.Add(column);
        }
        gear=SonyUi.Gear(Ui.Pick("Настройки наушников","Headphone settings"),open);
        gear.Width=gear.Height=27;gear.Margin=new(0,3,2,3);gear.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(gear,2);bar.Children.Add(gear);
        if (separateSystem && !instrument)
        {
            gear.Width = gear.Height = 26;
            if (gear.Content is TextBlock icon) icon.FontSize = 16;
            var separator = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Left };
            separator.SetResourceReference(BackgroundProperty, "LinearBorder");
            Grid.SetColumn(separator, 2);
            bar.Children.Add(separator);
        }
        if(instrument)
        {
            Grid.SetColumn(gear,0); Grid.SetRow(gear,0); gear.Width=24;gear.Height=20;gear.Margin=new(0);gear.Focusable=true;
            if(instrumentGear!=null){gear.ClearValue(Control.TemplateProperty);gear.Style=instrumentGear;gear.HorizontalContentAlignment=HorizontalAlignment.Center;}
            if(gear.Content is TextBlock glyph)glyph.FontSize=16;
            instrumentTitle!.Margin=new(0,0,28,0);
        }
        panel.Children.Add(bar);
        status=SonyUi.Text("",12,"#D6B0A1");status.TextAlignment=TextAlignment.Center;
        status.Visibility=Visibility.Collapsed;panel.Children.Add(status);
        ambientRow=new DockPanel{Visibility=Visibility.Collapsed,Margin=new(12,separateSystem?0:6,12,0)};
        var ambientLabel=SonyUi.Text(Ui.Pick("Прозрачность","Transparency"),12);
        ambientLabel.VerticalAlignment=VerticalAlignment.Center;ambientLabel.Margin=new(0,0,8,0);
        DockPanel.SetDock(ambientLabel,Dock.Left);ambientRow.Children.Add(ambientLabel);
        level=SonyUi.Text("—",13);level.Width=26;level.TextAlignment=TextAlignment.Right;
        DockPanel.SetDock(level,Dock.Right);ambientRow.Children.Add(level);
        ambient=SonyUi.Slider(1,20,Ui.Pick("Уровень окружающего звука","Ambient Sound level"));ambient.Margin=new(3,0,4,0);
        if(instrument) { ambient.Style=instrumentSlider; ambientRow.Margin=new(0,2,0,0); }
        ambientRow.Children.Add(ambient);panel.Children.Add(ambientRow);
        ambientWriter.Settled+=()=>{if(subscribed)Render();};
        ambient.ValueChanged+=(_,_) =>
        {
            if(updating)return;
            int next=(int)ambient.Value;level.Text=next.ToString();
            if(provider.State is {Ready:true,Connected:true,Noise:{Mode:NoiseMode.Ambient}} && (!provider.State.Busy||ambientWriter.Busy))
                ambientWriter.Submit(next);
        };
        Loaded+=(_,_)=>{if(!subscribed){provider.Changed+=Render;subscribed=true;}Render();};
        Unloaded+=(_,_)=>{if(subscribed){provider.Changed-=Render;subscribed=false;}ambientWriter.CancelPending();};
        Render();
    }
    internal void Render()
    {
        var state=provider.State;
        bool show=state.Connected&&state.Ready&&state.Noise!=null;
        bool visible = show || alwaysVisible;
        if (visible != (Visibility == Visibility.Visible))
        {
            Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            AvailabilityChanged?.Invoke();
        }
        gear.IsEnabled = instrument ? provider.HasPairedDevice || state.Connected : show;
        if(instrumentTitle!=null) instrumentTitle.Text=show?"Sony WH-1000XM6":state.Connected?Ui.Pick("Наушники · управление недоступно","Headphones · controls unavailable"):Ui.Pick("Наушники · не подключены","Headphones · disconnected");
        ToolTip = !show && alwaysVisible ? (instrument?Ui.Pick("Управление доступно при подключении поддерживаемых наушников","Connect supported headphones to use controls"):Ui.Pick("Подключите наушники Sony WH-1000XM6", "Connect Sony WH-1000XM6 headphones")) : null;
        if(!show)
        {
            ambientWriter.CancelPending();
            ambientRow.Visibility = status.Visibility = Visibility.Collapsed;
            foreach(var button in modeButtons)
            {
                button.IsEnabled = false;
                button.SetResourceReference(Control.ForegroundProperty,"LinearMuted");
                if(instrument) {button.Tag=false;button.Background=Oled.BrushFrom("#16191E");button.Foreground=Oled.BrushFrom("#818996");}
            }
            foreach(var caption in captions) caption?.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            if(instrument){ foreach(var mark in instrumentMarks) if(mark!=null)mark.Visibility=Visibility.Collapsed; NotifyInstrumentLayout(); }
            return;
        }
        updating=true;
        try
        {
            var n=state.Noise!;
            status.Text=state.Error=="confirm"?Ui.Pick("Изменение не подтверждено","Change not confirmed"):n.Mode==null?Ui.Pick("Режим неизвестен","Mode unknown"):"";
            status.Visibility=status.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            foreach(var mode in Enum.GetValues<NoiseMode>())
            {
                var b = modeButtons[(int)mode];
                b.IsEnabled = !state.Busy && !ambientWriter.Busy;
                bool selected = n.Mode == mode;
                if(instrument)
                {
                    b.Tag=selected; b.Background=Oled.BrushFrom(selected?"#292F27":"#191C21"); b.SetResourceReference(Control.ForegroundProperty,selected?"LinearText":"LinearMuted");
                    instrumentMarks[(int)mode]!.Visibility=selected?Visibility.Visible:Visibility.Collapsed;
                    System.Windows.Automation.AutomationProperties.SetItemStatus(b,selected?Ui.Pick("Выбрано","Selected"):"");
                }
                else if (captions[(int)mode] is { } caption)
                {
                    b.SetResourceReference(Control.ForegroundProperty, selected ? "Accent" : "LinearMuted");
                    caption.SetResourceReference(TextBlock.ForegroundProperty, selected ? "LinearText" : "LinearMuted");
                }
                else SonyUi.Selected(b, selected);
            }
            bool expand=n.Mode==NoiseMode.Ambient;
            if(expand&&ambientRow.Visibility!=Visibility.Visible){ambientRow.Visibility=Visibility.Visible;Capsule.Transition(ambientRow,6);}
            else if(!expand){ambientRow.Visibility=Visibility.Collapsed;ambientWriter.CancelPending();}
            ambient.IsEnabled=!state.Busy||ambientWriter.Busy;
            if(!ambient.IsMouseCaptureWithin&&!ambientWriter.Busy)
            {ambient.Value=Math.Max(1,n.Level);level.Text=n.Level.ToString();}
        }
        finally{updating=false;}
        NotifyInstrumentLayout();
    }
}


internal sealed record SonyPreset(string Name, int[] Bands);
internal static class SonyPresets
{
    static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "sony-presets.json");
    internal static List<SonyPreset> Load(string? path = null)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<SonyPreset>>(File.ReadAllText(path ?? DefaultPath)) ?? [])
                .Where(p => p.Name != null && p.Name.Length is > 0 and <= 60 && p.Bands is { Length: 10 } && p.Bands.All(b => b is >= -6 and <= 6))
                .Take(100).ToList();
        }
        catch { return []; }
    }
    static readonly object gate = new();
    internal static void Save(SonyPreset preset, string? path = null)
    {
        if (preset.Name.Length is < 1 or > 60 || preset.Bands.Length != 10 || preset.Bands.Any(b => b is < -6 or > 6))
            throw new ArgumentException("Invalid preset");
        path ??= DefaultPath;
        lock (gate)
        {
            var all = Load(path);
            all.RemoveAll(x => x.Name.Equals(preset.Name,StringComparison.OrdinalIgnoreCase));
            if (all.Count >= 100) throw new IOException("Too many presets");
            all.Add(preset);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(all));
            File.Move(path + ".tmp", path, true);
        }
    }
}

// The cards retain their semantic order on small screens; a wide capsule
// measures the two independent stacks side by side, without a layout timer.
internal sealed class SonyColumns : Panel
{
    const double Gap=12, MinimumWide=680;
    readonly bool parallel;
    internal StackPanel Primary {get;}=new();
    internal StackPanel Secondary {get;}=new();
    internal SonyColumns(bool parallel=false){this.parallel=parallel;Children.Add(Primary);Children.Add(Secondary);}
    internal static bool IsWide(double width)=>width>=MinimumWide&&double.IsFinite(width);
    bool Wide(double width)=>parallel?double.IsFinite(width)&&width>=560&&Primary.Children.Count>0&&Secondary.Children.Count>0:IsWide(width);
    protected override Size MeasureOverride(Size available)
    {
        double w=available.Width,gap=parallel?18:Gap;
        bool wide=Wide(w);double column=wide?(w-gap)/2:w;
        Primary.Measure(new(column,double.PositiveInfinity));Secondary.Measure(new(column,double.PositiveInfinity));
        return new(double.IsFinite(w)?w:Math.Max(Primary.DesiredSize.Width,Secondary.DesiredSize.Width),
            wide?Math.Max(Primary.DesiredSize.Height,Secondary.DesiredSize.Height):Primary.DesiredSize.Height+Secondary.DesiredSize.Height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        double gap=parallel?18:Gap;bool wide=Wide(final.Width);double column=wide?(final.Width-gap)/2:final.Width;
        Primary.Arrange(new Rect(0,0,column,Primary.DesiredSize.Height));
        Secondary.Arrange(new Rect(wide?column+gap:0,wide?0:Primary.DesiredSize.Height,column,Secondary.DesiredSize.Height));
        return final;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if(parallel&&Wide(RenderSize.Width))dc.DrawRectangle(Parallel.Hairline,null,new Rect((RenderSize.Width-1)/2,0,1,RenderSize.Height));
    }
}

// One responsive setting row: inline on spacious columns, stacked before labels
// or choices lose their readable width. All real controls retain native focus.
internal sealed class SonyFieldRow : Panel
{
    readonly FrameworkElement label,choices;
    readonly bool fixedChoice;
    internal SonyFieldRow(FrameworkElement label,FrameworkElement choices,bool fixedChoice=false)
    {
        this.label=label;this.choices=choices;this.fixedChoice=fixedChoice;Children.Add(label);Children.Add(choices);Margin=new(0,1,0,3);
    }
    protected override Size MeasureOverride(Size available)
    {
        bool inline=double.IsFinite(available.Width)&&available.Width>=(fixedChoice?170:287);
        double width=available.Width,choice=inline?(fixedChoice?36:width*.57):width,caption=inline?width-choice-7:width;
        label.Measure(new(Math.Max(0,caption),double.PositiveInfinity));choices.Measure(new(Math.Max(0,choice),double.PositiveInfinity));
        return new(double.IsFinite(width)?width:Math.Max(label.DesiredSize.Width,choices.DesiredSize.Width),
            inline?Math.Max(label.DesiredSize.Height,choices.DesiredSize.Height):label.DesiredSize.Height+4+choices.DesiredSize.Height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        bool inline=final.Width>=(fixedChoice?170:287);
        if(inline)
        {
            double choice=fixedChoice?36:final.Width*.57,caption=final.Width-choice-7;
            label.Arrange(new Rect(0,Math.Max(0,(final.Height-label.DesiredSize.Height)/2),caption,label.DesiredSize.Height));
            choices.Arrange(new Rect(caption+7,Math.Max(0,(final.Height-choices.DesiredSize.Height)/2),choice,choices.DesiredSize.Height));
        }
        else
        {
            label.Arrange(new Rect(0,0,final.Width,label.DesiredSize.Height));
            choices.Arrange(new Rect(0,label.DesiredSize.Height+4,final.Width,choices.DesiredSize.Height));
        }
        return final;
    }
}
internal sealed class SonyChoices(int count) : UniformGrid
{
    protected override Size MeasureOverride(Size available)
    {
        int columns=count==4&&available.Width>=365?4:Math.Min(count,3);
        if(Columns!=columns)Columns=columns;
        return base.MeasureOverride(available);
    }
}

internal sealed class SonyPage : Grid, IDisposable
{
    readonly SonyHeadphoneProvider provider;
    readonly bool parallel;
    readonly string? presetStorage;
    readonly Func<int,bool,Task<bool>> ambientCommand;

    readonly TextBlock status, eqStatus, message, codec, firmware, modelName;
    readonly Button retry, apply, save, copy;
    readonly TextBox name;
    readonly SonyColumns options;
    readonly StackPanel sources = new(), presets = new();
    readonly SonyColumns eqPanel;
    readonly StackPanel soundPanel = new(), multipointPanel = new();
    internal ScrollViewer DetailScroller {get;}=SonyUi.Scroll();
    internal Border Header {get;}=new();

    readonly Button[] tabs = new Button[3];
    readonly Border[] tabMarks=new Border[3];
    readonly List<Button> soundActions=[],sourceActions=[];
    readonly DockPanel ambientDetail=new();
    readonly Slider ambientLevel;
    readonly TextBlock ambientValue;
    readonly LatestWriter<int> ambientWriter;
    bool ambientUpdating,ambientRefreshNeeded;
    int? desiredAmbient;
    internal Slider AmbientLevel=>ambientLevel;
    internal TextBlock AmbientValue=>ambientValue;
    internal Task AmbientIdle=>ambientWriter.WhenIdle;
    internal bool ParallelPresentation=>parallel;
    internal event Action? SectionHeightChanged;
    internal bool ConnectedSnapshot=>provider.State.Connected;
    internal Button? BackAction {get;private set;}
    internal void AttachBack(string section,Action back)
    {
        if(!parallel||BackAction!=null||Header.Child is not Grid hero)return;
        hero.Children.Remove(retry);hero.ColumnDefinitions[2].Width=GridLength.Auto;
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,0,0)};
        actions.Children.Add(retry);
        var button=BackAction=PageButton("‹ "+section,back,true);button.Background=Brushes.Transparent;button.Foreground=Parallel.Muted;button.Margin=new(6,0,0,0);button.Padding=new(4,0,2,0);
        System.Windows.Automation.AutomationProperties.SetName(button,Ui.Pick("Назад: ","Back to ")+section);
        actions.Children.Add(button);Grid.SetColumn(actions,2);hero.Children.Add(actions);
    }
    readonly Slider[] bands = new Slider[10];
    readonly LatestWriter<int[]> eqWriter;
    static ControlTemplate? verticalFader,parallelVerticalFader;
    readonly TextBlock[] gains = new TextBlock[10];
    readonly UniformGrid factoryPresets = new() { Columns = 3 };
    bool closed, editing, rendering, loaded;
    SonyState? previous;
    bool previousActive;
    internal SonyPage(SonyHeadphoneProvider source,bool parallel=false,Func<int,bool,Task<bool>>? ambientCommand=null,string? presetStorage=null)
    {
        provider = source;this.parallel=parallel;this.presetStorage=presetStorage;
        this.ambientCommand=ambientCommand??((level,focus)=>provider.Noise(NoiseMode.Ambient,level,focus));
        options=new SonyColumns(parallel);eqPanel=new SonyColumns(parallel);
        if(parallel){Parallel.ApplyHeader(Resources);System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);}
        eqWriter=new(async values=>
        {
            if(!closed&&provider.State is {Connected:true,Ready:true,Eq:not null})
                await provider.Bands(values);
        },100);
        eqWriter.Settled+=()=>
        {
            if(closed)return;
            if(provider.State.Eq is {Bands.Length:10} eq&&eq.Bands.SequenceEqual(Values()))editing=false;
            Render();
        };
        Margin = parallel?new(0,0,0,4):new(5,2,5,12);
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new());
        var hero = new Grid { MinHeight = parallel?50:70 };
        hero.ColumnDefinitions.Add(new() { Width = new(parallel?42:78) }); hero.ColumnDefinitions.Add(new()); hero.ColumnDefinitions.Add(new(){Width=parallel?new GridLength(28):GridLength.Auto});
        // Original schematic silhouette of the XM6: curved seamless headband,
        // oval swivelling cups. No downloaded renders/assets.
        var picture = new Canvas { Width = 112, Height = 104, HorizontalAlignment = HorizontalAlignment.Center };
        void Shape(string path, string fill, string stroke, double width = 1)
        {
            picture.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(path),
                Fill = Oled.BrushFrom(fill), Stroke = Oled.BrushFrom(stroke), StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round });
        }
        Shape("M 16,62 C 12,25 25,8 56,8 C 87,8 100,25 96,62 L 88,62 C 91,32 80,17 56,17 C 32,17 21,32 24,62 Z", "#43444E","#777985");
        Shape("M 22,48 L 23,66 L 17,68 L 15,47 Z M 90,48 L 89,66 L 95,68 L 97,47 Z", "#777985","#777985",.5);
        Shape("M 21,50 C 6,49 6,64 6,76 C 6,96 17,101 29,99 C 42,97 41,84 40,69 C 39,55 33,50 21,50 Z", "#2B2C35","#6D707E");
        Shape("M 91,50 C 106,49 106,64 106,76 C 106,96 95,101 83,99 C 70,97 71,84 72,69 C 73,55 79,50 91,50 Z", "#2B2C35","#6D707E");
        Shape("M 33,54 C 43,58 45,90 33,98 L 29,97 C 35,83 34,67 29,54 Z M 79,54 C 69,58 67,90 79,98 L 83,97 C 77,83 78,67 83,54 Z", "#121218","#464650");
        if(parallel)hero.Children.Add(new TextBlock{Text="\uE7F6",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=30,Foreground=Parallel.Ink,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)});
        else hero.Children.Add(new Viewbox { Child = picture, Stretch = Stretch.Uniform, Width=60,Height=60,Margin=new(0,0,8,0),VerticalAlignment=VerticalAlignment.Center });
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        modelName=PageText("WH-1000XM6",parallel?16:19,"#FFFFFF");modelName.FontWeight=parallel?FontWeights.SemiBold:FontWeights.Normal;info.Children.Add(modelName);
        var metadata=new WrapPanel{Orientation=Orientation.Horizontal};
        status = PageText("", parallel?11:13);if(parallel){status.TextWrapping=TextWrapping.NoWrap;status.TextTrimming=TextTrimming.CharacterEllipsis;status.Tag="sony-detail-status";info.Children.Add(status);}else metadata.Children.Add(status);
        firmware = PageText("",parallel?10.5:12); firmware.Margin=parallel?new(0):new(10,3,3,3);metadata.Children.Add(firmware);
        codec = PageText("",parallel?10.5:13,parallel?"#929298":"#F0F0F0"); codec.Margin=parallel?new(6,0,0,0):new(10,3,3,3);metadata.Children.Add(codec);
        info.Children.Add(metadata);
        retry = SonyUi.Round(Ui.Pick("Обновить состояние", "Refresh state"),"refresh",async () => { if(provider.State.Ready) await provider.Refresh(); else await provider.Retry(); },parallel?25:34);
        if(parallel){retry.Template=SonyUi.ParallelIconOnly;retry.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");retry.Background=Brushes.Transparent;retry.Foreground=Parallel.Muted;retry.Margin=new(0); }
        retry.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(retry,2);hero.Children.Add(retry);
        Grid.SetColumn(info,1); hero.Children.Add(info);
        Header.Background=parallel?Brushes.Transparent:Oled.BrushFrom("#181818"); Header.CornerRadius=new(parallel?0:14); Header.Padding=parallel?new(0,0,0,2):new(9,6,9,6); Header.Child=hero;
        Children.Add(Header);



        Panel nav=parallel?new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,0,0)}:new UniformGrid{Columns=3,Margin=new(0,4,0,4)};
        string[] labels = [Ui.Pick("Звук","Sound"),"EQ","Multipoint"];
        for(int i=0;i<tabs.Length;i++)
        {
            int tab=i;
            tabs[i]=PageButton(labels[i],()=>SelectSection(tab),true);
            if(parallel)
            {
                tabs[i].Background=Brushes.Transparent;tabs[i].BorderThickness=new(0);tabs[i].Padding=new(4,0,4,0);
                tabs[i].Margin=new(0,0,9,0);tabs[i].HorizontalAlignment=HorizontalAlignment.Left;
                var entry=new StackPanel();entry.Children.Add(tabs[i]);
                var mark=tabMarks[i]=new Border{Tag="sony-detail-tab-marker",Height=2,Width=24,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(4,0,0,0),Visibility=Visibility.Collapsed};
                mark.SetResourceReference(Border.BackgroundProperty,"Accent");entry.Children.Add(mark);nav.Children.Add(entry);
            }
            else nav.Children.Add(tabs[i]);
        }
        FrameworkElement navArea=nav;
        if(parallel)
        {
            var stack=new StackPanel{Margin=new(0,0,0,6)};
            stack.Children.Add(nav);stack.Children.Add(new Border{Height=1,Background=Parallel.Hairline});
            navArea=stack;
        }
        Grid.SetRow(navArea,1);Children.Add(navArea);
        Grid.SetRow(DetailScroller,2); Children.Add(DetailScroller);
        ambientLevel=new Slider{Minimum=1,Maximum=20,TickFrequency=1,IsSnapToTickEnabled=true,Style=SoundAndDisplay.ParallelAudioSlider,Tag="sony-detail-ambient",Margin=new(5,0,5,0)};
        ambientValue=PageText("—",11,"#F5F5F7");ambientValue.TextAlignment=TextAlignment.Right;ambientValue.Width=43;ambientValue.VerticalAlignment=VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(ambientLevel,Ui.Pick("Уровень прозрачности","Ambient sound level"));
        DockPanel.SetDock(ambientValue,Dock.Right);ambientDetail.Children.Add(ambientValue);
        var ambientControl=new DockPanel();ambientControl.Children.Add(ambientLevel);ambientDetail.Children.Add(ambientControl);
        ambientWriter=new(async next=>{if(!closed&&provider.State is {Connected:true,Ready:true,Noise:{Mode:NoiseMode.Ambient} n}&&!provider.State.Busy&&next!=n.Level)await this.ambientCommand(next,n.Focus);},100);
        ambientWriter.Settled+=()=>{if(!closed){ambientRefreshNeeded=true;Render();}};
        ambientLevel.ValueChanged+=(_,_)=>{if(ambientUpdating||!parallel)return;var state=provider.State;if(state is {Connected:true,Ready:true,Noise:{Mode:NoiseMode.Ambient,Level:>=1 and <=20}}&&(!state.Busy||ambientWriter.Busy)&&!eqWriter.Busy){int next=(int)ambientLevel.Value;desiredAmbient=next;ambientRefreshNeeded=true;ambientWriter.Submit(next);SetAmbientValue(provider.State);}};
        ambientLevel.LostMouseCapture+=(_,_)=>{if(parallel){ambientRefreshNeeded=true;Render();}};
        ambientDetail.Tag="sony-detail-ambient-row";
        Section(eqPanel.Primary,"Эквалайзер", "Equalizer");
        eqStatus = PageText(""); eqPanel.Primary.Children.Add(eqStatus);
        foreach (var p in new (byte Value,string Label)[] { (0,"Off"),(0x30,"Heavy"),(0x31,"Clear"),(0x32,"Hard"),(0x33,"Soft") })
        {
            var b = PageButton(p.Label, async () => { eqWriter.CancelPending(); editing = false; await provider.Preset(p.Value); });
            b.Tag = p.Value; factoryPresets.Children.Add(b);
        }
        eqPanel.Primary.Children.Add(factoryPresets);
        var curve = new Grid { Margin = new(2,5,2,8) };
        if(parallel){curve.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});curve.RowDefinitions.Add(new RowDefinition{Height=new GridLength(88)});curve.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});var zero=new Border{Height=1,Background=Parallel.Hairline,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,Tag="sony-eq-zero"};Grid.SetRow(zero,1);Grid.SetColumnSpan(zero,10);Panel.SetZIndex(zero,-1);curve.Children.Add(zero);}
        var eqNames = new[] { "31","63","125","250","500","1k","2k","4k","8k","16k" };
        // Compact graphic equalizer: 10 keyboard-accessible vertical faders.
        for(int i = 0; i < bands.Length; i++)
        {
            int index = i; curve.ColumnDefinitions.Add(new());
            var column = new StackPanel(); Grid.SetColumn(column,i);
            var gain=gains[i]=PageText("0",12);gain.TextAlignment=TextAlignment.Center;if(!parallel)column.Children.Add(gain);
            var slider = bands[i] = SonyUi.Slider(-6,6,eqNames[i] + " Hz");
            slider.Orientation = Orientation.Vertical; slider.Height = parallel?88:112; slider.Width = parallel?20:24;
            slider.Template = parallel?(parallelVerticalFader??=VerticalFader(true)):(verticalFader??=VerticalFader());
            slider.ValueChanged += (_,_) =>
            {
                gains[index].Text=((int)slider.Value).ToString("+0;-0;0");
                if(rendering)return;
                editing=true;
                if(provider.State is {Connected:true,Ready:true,Eq:not null}&&(!provider.State.Busy||eqWriter.Busy)&&bands.All(b=>b!=null))
                    eqWriter.Submit(Values());
            };
            if(!parallel)column.Children.Add(slider);
            var label=PageText(eqNames[i],11); label.TextAlignment=TextAlignment.Center; label.Margin = new(0,3,0,0);
            if(parallel){Grid.SetColumn(gain,i);Grid.SetRow(gain,0);curve.Children.Add(gain);Grid.SetColumn(slider,i);Grid.SetRow(slider,1);slider.HorizontalAlignment=HorizontalAlignment.Center;curve.Children.Add(slider);Grid.SetColumn(label,i);Grid.SetRow(label,2);curve.Children.Add(label);}else{column.Children.Add(label);curve.Children.Add(column);}
        }
        eqPanel.Primary.Children.Add(curve);
        var buttons = new UniformGrid { Columns = 2 };
        copy = PageButton(Ui.Pick("Считать с наушников", "Load from headset"), () => { editing = false; Render(); });
        apply = PageButton(Ui.Pick("Применить 10 полос", "Apply 10 bands"), async () =>
        {
            int[] values = Values(); editing = false;
            if (!await provider.Bands(values)) { editing = true; SetValues(values); }
        });
        buttons.Children.Add(copy); buttons.Children.Add(apply); eqPanel.Primary.Children.Add(buttons);
        Section(eqPanel.Secondary,"Локальные пресеты", "Local presets");
        eqPanel.Secondary.Children.Add(PageText(Ui.Pick("Ползунки подключённых наушников работают сразу. Локальный пресет загружается только в редактор; нажмите «Применить» для отправки.", "Connected headset sliders apply live. Local presets load into the editor; use Apply to send them."),12));
        name = new TextBox { MaxLength = 60, Margin = new(2,3,2,3), ToolTip = Ui.Pick("Имя пресета", "Preset name") };
        System.Windows.Automation.AutomationProperties.SetName(name,Ui.Pick("Имя пресета", "Preset name"));
        eqPanel.Secondary.Children.Add(name);
        save = PageButton(Ui.Pick("Сохранить локально", "Save locally"), SavePreset);
        eqPanel.Secondary.Children.Add(save); eqPanel.Secondary.Children.Add(presets);
        message = PageText(""); eqPanel.Secondary.Children.Add(message);
        options.Margin=parallel?new(0):new(0,5,0,0);soundPanel.Children.Add(options);
        Section(multipointPanel,"Подключённые устройства", "Connected devices"); multipointPanel.Children.Add(sources);
        SelectSection(0);
        provider.Changed += Render;
        Loaded += async (_,_) => { if (!loaded) { loaded = true; if(!parallel)Capsule.Transition(picture,8); await LoadPresets(); } };
        Render();
    }
    TextBlock PageText(string text,double size=14,string color="#C4C4C4")
    {
        if(!parallel)return SonyUi.Text(text,size,color);
        var label=Parallel.Text(text,size,Oled.BrushFrom(color));
        label.TextWrapping=TextWrapping.Wrap;label.TextTrimming=TextTrimming.None;
        return label;
    }

    Button PageButton(string label,Action click,bool compact=false)
    {
        if(!parallel)return SonyUi.Button(label,click,compact);
        var b=new Button{Content=new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,FontFamily=Parallel.Font,FontSize=11},
            Background=Parallel.Fill,Foreground=Parallel.Ink,BorderBrush=Parallel.Hairline,BorderThickness=new(1),
            FontFamily=Parallel.Font,FontSize=11,MinHeight=24,Padding=new(6,3,6,3),Margin=new(1,1,1,1)};
        System.Windows.Automation.AutomationProperties.SetName(b,label);
        b.Click+=(_,_)=>click();return b;
    }

    void SelectButton(Button b,bool selected)
    {
        if(!parallel){SonyUi.Selected(b,selected);return;}
        bool round=b.Content is System.Windows.Shapes.Path;
        b.Background=selected?Parallel.Selected:round?Brushes.Transparent:Parallel.Fill;
        b.Foreground=selected?Parallel.Ink:Parallel.Muted;
        b.BorderBrush=round?(selected?Parallel.Ink:Parallel.Track):selected?Parallel.Selected:Parallel.Hairline;
        if(b.Content is System.Windows.Shapes.Path icon)icon.StrokeThickness=selected?1.5:1.2;
        System.Windows.Automation.AutomationProperties.SetItemStatus(b,selected?Ui.Pick("Выбрано","Selected"):"");
    }

    void SetAmbientValue(SonyState state)
    {
        if(!parallel)return;
        var noise=state.Noise;
        bool usable=state.Connected&&state.Ready&&noise is{Mode:NoiseMode.Ambient,Level:>=1 and <=20};
        if(!usable){ambientWriter.CancelPending();desiredAmbient=null;}
        if(usable&&!ambientLevel.IsMouseCaptureWithin&&!ambientWriter.Busy)
        {
            desiredAmbient=null;ambientUpdating=true;
            try{ambientLevel.Value=noise!.Level;}
            finally{ambientUpdating=false;}
        }
        bool pending=usable&&desiredAmbient.HasValue&&(ambientWriter.Busy||ambientLevel.IsMouseCaptureWithin);
        int? value=usable?(pending?desiredAmbient:noise!.Level):null;
        ambientValue.Text=value is int actual?$"{actual} / 20":"—";
        ambientValue.Foreground=pending?Parallel.Warning:Parallel.Ink;
        string caption=pending?Ui.Pick("Ожидает подтверждения наушников","Awaiting headset confirmation"):
            value is int confirmed?Ui.Pick($"Подтверждённый уровень: {confirmed}",$"Confirmed level: {confirmed}"):Ui.Pick("Уровень не получен","Level not reported");
        ambientValue.ToolTip=caption;System.Windows.Automation.AutomationProperties.SetName(ambientValue,caption);
        ambientLevel.IsEnabled=usable&&(!state.Busy||ambientWriter.Busy)&&!eqWriter.Busy;
    }

    internal void RenderState()=>Render();
    async void SavePreset()
    {
        if (string.IsNullOrWhiteSpace(name.Text)) return;
        var preset = new SonyPreset(name.Text.Trim(), Values());
        save.IsEnabled = false;
        try { await Task.Run(() => SonyPresets.Save(preset,presetStorage)); await LoadPresets(); }
        catch { message.Text = Ui.Pick("Не удалось сохранить пресет", "Could not save preset"); }
        finally { save.IsEnabled = true; }
    }
    internal void SelectSection(int tab)
    {
        DetailScroller.Content = tab switch { 0 => soundPanel, 1 => eqPanel, _ => multipointPanel };
        for(int i=0;i<tabs.Length;i++){if(parallel){tabs[i].Foreground=i==tab?Parallel.Ink:Parallel.Muted;tabs[i].Background=Brushes.Transparent;tabMarks[i].Visibility=i==tab?Visibility.Visible:Visibility.Collapsed;System.Windows.Automation.AutomationProperties.SetItemStatus(tabs[i],i==tab?Ui.Pick("Выбрано","Selected"):"");}else SelectButton(tabs[i],i==tab);}
        if(parallel&&tab!=0)ambientWriter.CancelPending();
        if (!parallel && DetailScroller.Content is FrameworkElement view && IsLoaded) Capsule.Transition(view,8);
        DetailScroller.InvalidateMeasure();
        InvalidateMeasure();
        DetailScroller.ScrollToTop();if(parallel)SectionHeightChanged?.Invoke();
    }
    static ControlTemplate VerticalFader(bool parallel=false) => (ControlTemplate)System.Windows.Markup.XamlReader.Parse(("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:widgets="clr-namespace:WinNotch.Widgets;assembly=WinNotch" TargetType="Slider">
          <Grid Background="Transparent">
            <widgets:SliderRail Orientation="Vertical" Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" Value="{TemplateBinding Value}" ThumbSize="12" ThumbCenteredEnds="True" RailBrush="#3A3A3A" FillBrush="{DynamicResource Accent}" IsHitTestVisible="False"/>
            <Track x:Name="PART_Track" Orientation="Vertical" IsDirectionReversed="False">
              <Track.DecreaseRepeatButton><RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False"><RepeatButton.Template><ControlTemplate><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False"><RepeatButton.Template><ControlTemplate><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Height="12" Width="12"><Thumb.Template><ControlTemplate><Ellipse Fill="{DynamicResource Accent}" Stroke="#222222" StrokeThickness="1"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
        """).Replace("{DynamicResource Accent}",parallel?"#F5F5F7":"{DynamicResource Accent}"));
    void Section(StackPanel panel,string ru, string en)
    {
        var title = PageText(Ui.Pick(ru,en),parallel?13:15,"#FFFFFF"); title.FontWeight=FontWeights.SemiBold;title.Margin=parallel?new(0,3,0,6):new(4,12,4,3);
        panel.Children.Add(title);
    }
    int[] Values() => bands.Select(s => (int)s.Value).ToArray();
    void SetValues(int[] values)
    {
        if (values.Length != 10) return;
        rendering = true;
        try { for(int i=0;i<10;i++) bands[i].Value = values[i]; }
        finally { rendering = false; }
    }
    async Task LoadPresets()
    {
        var list = await Task.Run(() => SonyPresets.Load(presetStorage));
        if (closed) return;
        presets.Children.Clear();
        foreach (var p in list)
            presets.Children.Add(PageButton(p.Name, () => { eqWriter.CancelPending(); editing = true; SetValues(p.Bands); }));
    }
    StackPanel Group(StackPanel target,string title)
    {
        var group=new StackPanel();
        if(parallel){var head=new DockPanel{Margin=new(0,0,0,4)};var rail=new Border{Width=2,Height=12,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)};rail.SetResourceReference(Border.BackgroundProperty,"Accent");DockPanel.SetDock(rail,Dock.Left);head.Children.Add(rail);head.Children.Add(PageText(title,11,"#929298"));group.Children.Add(head);group.Margin=new(0,0,0,5);target.Children.Add(group);return group;}
        var label=PageText(title,16,"#FFFFFF");label.FontWeight=FontWeights.SemiBold;label.Margin=new(3,0,3,5);
        group.Children.Add(label);
        target.Children.Add(new Border{Background=Oled.BrushFrom("#191919"),CornerRadius=new(13),Padding=new(8),Margin=new(0,0,0,7),Child=group});
        return group;
    }
    void Row(StackPanel target,string title,string? detail,string[] choices,int current,Action<int> select,bool allowed,bool toggleSwitch=false)
    {
        if(parallel)
        {
            var labels=new StackPanel();
            var label=PageText(title,11.5,"#F5F5F7");labels.Children.Add(label);
            if(detail!=null){var hint=PageText(detail,10,"#929298");hint.Margin=new(0,2,0,0);labels.Children.Add(hint);}
            FrameworkElement controls;
            if(toggleSwitch&&choices.Length==2&&current is 0 or 1)
            {
                bool on=current==1;
                var track=new Grid{Width=30,Height=16};
                var face=new Border{CornerRadius=new(8),Background=Parallel.Track};
                if(on)face.SetResourceReference(Border.BackgroundProperty,"Accent");
                track.Children.Add(face);track.Children.Add(new System.Windows.Shapes.Ellipse{Width=12,Height=12,Fill=on?Parallel.Ink:Parallel.Muted,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=on?HorizontalAlignment.Right:HorizontalAlignment.Left,Margin=new(2)});
                var toggle=PageButton(title,()=>select(on?0:1),true);
                toggle.Content=track;toggle.Background=Brushes.Transparent;toggle.BorderThickness=new(0);toggle.Padding=new(0);
                toggle.Width=36;toggle.Height=24;toggle.HorizontalAlignment=HorizontalAlignment.Right;toggle.IsEnabled=allowed;
                toggle.ToolTip=title+" · "+choices[current];System.Windows.Automation.AutomationProperties.SetItemStatus(toggle,choices[current]);
                if(detail!=null){toggle.ToolTip=toggle.ToolTip+"\n"+detail;System.Windows.Automation.AutomationProperties.SetHelpText(toggle,detail);}
                soundActions.Add(toggle);controls=toggle;
            }
            else
            {
                var segments=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Left};
                for(int i=0;i<choices.Length;i++)
                {
                    int idx=i;var button=PageButton(choices[i],()=>select(idx),true);
                    button.IsEnabled=allowed;button.Margin=new(0,0,2,2);button.Padding=new(4,2,4,2);button.MaxWidth=124;button.MinWidth=34;
                    SelectButton(button,current==i);soundActions.Add(button);segments.Children.Add(button);
                }
                controls=segments;
            }
            target.Children.Add(new SonyFieldRow(labels,controls,toggleSwitch&&choices.Length==2&&current is 0 or 1));return;
        }
        var block=new StackPanel{Margin=new(0,2,0,4)};
        block.Children.Add(PageText(title,14,"#F0F0F0"));
        if(detail!=null)block.Children.Add(PageText(detail,13));
        var buttons=new SonyChoices(choices.Length){Margin=new(0,2,0,0)};
        for(int i=0;i<choices.Length;i++)
        {
            int index=i;
            var b=PageButton(choices[i],()=>select(index),true);
            b.IsEnabled=allowed;SelectButton(b,current==i);buttons.Children.Add(b);
        }
        block.Children.Add(buttons);target.Children.Add(block);
    }
    void RoundModes(StackPanel target,string[] titles,string[] icons,int selected,Action<int> choose,bool allowed)
    {
        var items=new UniformGrid{Columns=titles.Length,Margin=parallel?new(0,1,0,5):new(0,2,0,5)};
        for(int i=0;i<titles.Length;i++)
        {
            int index=i;
            var column=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new(1)};
            var b=SonyUi.Round(titles[i],icons[i],()=>choose(index),parallel?30:40);
            if(parallel){b.Template=SonyUi.ModeCircle;b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");b.Margin=new(0,0,0,1);b.HorizontalAlignment=HorizontalAlignment.Center;soundActions.Add(b);if((icons[i] is "standard" or "music" or "cinema")&&b.Content is System.Windows.Shapes.Path glyph){glyph.Width=glyph.Height=16;glyph.Tag="sony-listening-mode-icon";}}
            b.IsEnabled=allowed;SelectButton(b,i==selected);
            column.Children.Add(b);
            var text=PageText(titles[i],parallel?10.5:12,i==selected?"#FFFFFF":parallel?"#929298":"#B9B9B9");text.TextAlignment=TextAlignment.Center;
            text.MaxWidth=parallel?91:110;text.Margin=new(0,2,0,0);
            column.Children.Add(text);items.Children.Add(column);
        }
        target.Children.Add(items);
    }
    async Task ListenMode(int mode)
    {
        var s=provider.State;
        if(!s.Ready||s.Busy||s.BackgroundMusic==null||s.Cinema==null||s.Room is not byte room)return;
        // The wire represents two independent features. Present a single mode only
        // after both state reports agree; turn off the other mode before enabling.
        if(s.BackgroundMusic==true&&mode!=1)
            if(!await provider.Change(SonyFrame.Command,[0xe8,9,1,room],x=>x.BackgroundMusic==false,[0xe6,9]))return;
        if(provider.State.Cinema==true&&mode!=2)
            if(!await provider.Change(SonyFrame.Command,[0xe8,4,1],x=>x.Cinema==false,[0xe6,4]))return;
        if(mode==1&&provider.State.BackgroundMusic!=true)
            await provider.Change(SonyFrame.Command,[0xe8,9,0,room],x=>x.BackgroundMusic==true,[0xe6,9]);
        if(mode==2&&provider.State.Cinema!=true)
            await provider.Change(SonyFrame.Command,[0xe8,4,0],x=>x.Cinema==true,[0xe6,4]);
    }

    internal static string CodecLabel(SonyState state,string? localCodec) =>
        localCodec is { } local ? Ui.Pick($"Кодек ПК: {local}",$"PC codec: {local}") :
        state.Ready && state.Codec is { } reported ? Ui.Pick($"Кодек наушников: {reported}",$"Headset codec: {reported}") :
        Ui.Pick("Кодек: неизвестен","Codec: unknown");

    void Render()
    {
        if (closed) return;
        var s = provider.State;
        bool active = s.Ready && s.Connected && !s.Busy && !eqWriter.Busy && (!parallel||!ambientWriter.Busy);
        if(!s.Connected||!s.Ready){eqWriter.CancelPending();ambientWriter.CancelPending();}
        SetAmbientValue(s);
        status.Text=SonyUi.Status(s);
        if(parallel)
        {
            // Confirmation belongs to the existing one-line header. Never add
            // or remove a notice row while the user is operating a control.
            string description=status.Text;
            if(s.Connected&&s.Ready&&s.Busy)
            {
                status.Text=Ui.Pick("Ожидаем ответ","Awaiting response");
                description=Ui.Pick("Ожидаем ответ наушников. Изменение ещё не подтверждено.","Waiting for headphones. Change is not yet confirmed.");
            }
            else if(s.Connected&&s.Error=="confirm")
                description=Ui.Pick("Изменение не подтверждено. Обновите состояние.","Change not confirmed. Refresh state.");
            status.ToolTip=description;System.Windows.Automation.AutomationProperties.SetName(status,description);
            modelName.Text=string.IsNullOrWhiteSpace(s.Model)?Ui.Pick("Наушники Sony","Sony headphones"):s.Model;modelName.ToolTip=modelName.Text;
        }
        firmware.Text = s.Firmware is { } fw ? "FW " + fw : "";
        firmware.Visibility = firmware.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        codec.Text = CodecLabel(s,provider.OutputCodec);
        if(parallel){codec.Visibility=s.Ready&&(provider.OutputCodec!=null||s.Codec!=null)?Visibility.Visible:Visibility.Collapsed;firmware.Visibility=s.Ready&&s.Firmware!=null?Visibility.Visible:Visibility.Collapsed;status.Foreground=s.Connected&&s.Ready&&!s.Busy&&s.Error==null?Parallel.Muted:Parallel.Warning;
        }
        retry.Visibility = s.Connected ? Visibility.Visible : Visibility.Collapsed;
        retry.IsEnabled = !s.Busy;
        retry.ToolTip = s.Ready ? Ui.Pick("Обновить состояние","Refresh state") : Ui.Pick("Повторить подключение","Retry control connection");
        System.Windows.Automation.AutomationProperties.SetName(retry,retry.ToolTip.ToString()!);
        eqStatus.Text = parallel&&(!s.Connected||!s.Ready)?Ui.Pick("Локальный редактор. Наушники недоступны.","Local editor. Headset unavailable."):s.Eq is { } eq ? Ui.Pick("Пресет наушников: ", "Headset preset: ") +
            (eq.Preset switch { 0=>"Off",0x30=>"Heavy",0x31=>"Clear",0x32=>"Hard",0x33=>"Soft",0xa0=>"Custom",_=>$"0x{eq.Preset:X2}" })
            : Ui.Pick("Настройки EQ наушников пока не получены. Можно редактировать локальный пресет.", "Headset EQ not reported. You can edit a local preset.");
        foreach (Button b in factoryPresets.Children) { b.IsEnabled = active && s.Eq != null; SelectButton(b,s.Eq?.Preset == (byte)b.Tag); }
        factoryPresets.Visibility = s.Eq != null&&(!parallel||s.Connected&&s.Ready)?Visibility.Visible:Visibility.Collapsed;
        apply.IsEnabled = active && s.Eq != null;
        if(parallel)foreach(var band in bands)band.IsEnabled=!s.Connected||!s.Ready||(!s.Busy||eqWriter.Busy)&&!ambientWriter.Busy;
        copy.IsEnabled = s.Eq?.Bands.Length == 10&&!eqWriter.Busy&&(!parallel||s.Connected&&s.Ready);
        if (!editing && (!parallel||s.Connected&&s.Ready) && s.Eq is { Bands.Length: 10 } known && !bands.Any(b=>b.IsMouseCaptureWithin)) SetValues(known.Bands);
        // A provider Busy/readback transition must not detach the captured
        // horizontal slider. Freeze other sound commands during its gesture
        // and reconcile the rest of the page only after the latest write settles.
        if(parallel&&s.Connected&&s.Ready&&s.Noise?.Mode==NoiseMode.Ambient&&
            (ambientLevel.IsMouseCaptureWithin||ambientWriter.Busy)&&ambientDetail.Parent!=null)
        {
            ambientRefreshNeeded=true;
            foreach(var button in soundActions.Concat(sourceActions))button.IsEnabled=false;
            return;
        }
        if (ReferenceEquals(previous,s)&&previousActive==active&&!ambientRefreshNeeded) return;
        previous = s;previousActive=active;ambientRefreshNeeded=false;
        if(ambientDetail.Parent is Panel oldAmbient)oldAmbient.Children.Remove(ambientDetail);
        soundActions.Clear();options.Primary.Children.Clear();options.Secondary.Children.Clear();
        if(parallel&&(!s.Connected||!s.Ready))
        {
            var title=PageText(!s.Connected?Ui.Pick("Наушники не подключены","Headphones disconnected"):Ui.Pick("Управление недоступно","Controls unavailable"),13,"#F5F5F7");
            title.FontWeight=FontWeights.SemiBold;title.Margin=new(0,4,0,5);options.Primary.Children.Add(title);
            options.Primary.Children.Add(PageText(Ui.Pick("Настройки появятся после получения данных от совместимой модели.","Settings appear after a compatible model reports its capabilities."),11,"#929298"));
        }
        else
        {
        string off=Ui.Pick("Выкл.","Off"),on=Ui.Pick("Вкл.","On");
        void Toggle(StackPanel group,string title,string? description,bool value,byte[] get,Func<int,byte[]> command,Func<SonyState,bool?> result,string? enabledLabel=null)=>
            Row(group,title,description,[off,enabledLabel??on],value?1:0,
              async i=>await provider.Change(SonyFrame.Command,command(i),x=>result(x)==(i==1),get),active,toggleSwitch:enabledLabel==null);
        if(s.Noise is {} n)
        {
            var group=Group(options.Primary,Ui.Pick("Управление окружающим звуком","Ambient Sound Control"));
            RoundModes(group,[Ui.Pick("Шумоподавление","Noise Canceling"),Ui.Pick("Окружающий звук","Ambient Sound"),off],
                ["anc","ambient","off"],n.Mode==NoiseMode.Anc?0:n.Mode==NoiseMode.Ambient?1:n.Mode==NoiseMode.Off?2:-1,
                async i=>{ambientWriter.CancelPending();await provider.Noise(i==0?NoiseMode.Anc:i==1?NoiseMode.Ambient:NoiseMode.Off,Math.Clamp(n.Level,1,20),n.Focus);},active);
            if(n.Mode==null)group.Children.Add(PageText(Ui.Pick("Текущий режим неизвестен","Current mode unknown"),13));
            if(n.Mode==NoiseMode.Ambient)
            {
                if(parallel)
                {
                    var caption=PageText(Ui.Pick("Уровень прозрачности","Ambient level"),11.5,"#F5F5F7");
                    group.Children.Add(new SonyFieldRow(caption,ambientDetail));SetAmbientValue(s);
                }
                Row(group,Ui.Pick("Фокус на голосе","Focus on Voice"),parallel?Ui.Pick("Снижает часть шума, пропускает речь.","Reduces some noise, lets voices through."):null,[off,on],n.Focus?1:0,
                    async i=>{ambientWriter.CancelPending();await provider.Noise(NoiseMode.Ambient,n.Level,i==1);},active&&(!parallel||n.Level is>=1 and<=20),toggleSwitch:true);
            }
        }
        if(s.BackgroundMusic is bool bgm&&s.Cinema is bool cinema&&s.Room is byte room)
        {
            var group=Group(options.Primary,Ui.Pick("Режим прослушивания","Listening Mode"));
            int selected=bgm&&cinema?-1:cinema?2:bgm?1:0;
            RoundModes(group,[Ui.Pick("Стандартный","Standard"),Ui.Pick("Фоновая музыка","Background Music"),Ui.Pick("Кино","Cinema")],
                ["standard","music","cinema"],selected,async i=>await ListenMode(i),active);
            if(bgm)Row(group,Ui.Pick("Размер комнаты","Room Size"),null,[Ui.Pick("Моя комната","My Room"),Ui.Pick("Гостиная","Living Room"),Ui.Pick("Кафе","Cafe")],room,
                async i=>await provider.Change(SonyFrame.Command,[0xe8,9,0,(byte)i],x=>x.BackgroundMusic==true&&x.Room==i,[0xe6,9]),active);
        }
        else if((s.BackgroundMusic!=null&&s.Room!=null)||s.Cinema!=null)
        {
            var group=Group(options.Primary,Ui.Pick("Режим прослушивания","Listening Mode"));
            if(s.BackgroundMusic is bool b&&s.Room is byte r)Toggle(group,"Background Music",null,b,[0xe6,9],i=>[0xe8,9,(byte)(1-i),r],x=>x.BackgroundMusic);
            if(s.Cinema is bool cinemaOnly)Toggle(group,"Cinema",null,cinemaOnly,[0xe6,4],i=>[0xe8,4,(byte)(1-i)],x=>x.Cinema);
        }
        if(s.Dsee is bool dsee)
        {
            var group=Group(options.Primary,Ui.Pick("Качество звука","Sound Quality"));
            Toggle(group,"DSEE Extreme",Ui.Pick("Восстановление деталей сжатого звука.","Enhance compressed audio."),dsee,[0xe6,1],i=>[0xe8,1,(byte)i],x=>x.Dsee,Ui.Pick("Авто","Auto"));
        }
        if(s.Speak!=null||s.Sensitivity!=null&&s.Timeout!=null)
        {
            var group=Group(options.Secondary,"Speak-to-Chat");
            if(s.Speak is bool speak)Toggle(group,Ui.Pick("Автоматическое распознавание голоса","Automatic Voice Detection"),
                Ui.Pick("При разговоре музыка становится тише и включается окружающий звук.","Lowers music and captures ambient sound when you speak."),speak,
                [0xf6,0x0c],i=>[0xf8,0x0c,(byte)(1-i),1],x=>x.Speak);
            if(s.Sensitivity is byte sensitivity&&s.Timeout is byte timeout)
            {
                Row(group,Ui.Pick("Чувствительность обнаружения голоса","Voice Detect Sensitivity"),null,
                    ["Auto",Ui.Pick("Высокая",parallel?"High":"H Sensitivity"),Ui.Pick("Низкая",parallel?"Low":"L Sensitivity")],sensitivity,
                    async i=>await provider.Change(SonyFrame.Command,[0xfc,0x0c,(byte)i,timeout],x=>x.Sensitivity==i&&x.Timeout==timeout,[0xfa,0x0c]),active);
                Row(group,Ui.Pick("Время до окончания режима","Time Until the Mode Ends"),null,
                    [Ui.Pick("Короткое","Short"),Ui.Pick("Обычное","Standard"),Ui.Pick("Долгое","Long"),Ui.Pick("Вручную","Manual")],timeout,
                    async i=>await provider.Change(SonyFrame.Command,[0xfc,0x0c,sensitivity,(byte)i],x=>x.Timeout==i&&x.Sensitivity==sensitivity,[0xfa,0x0c]),active);
            }
        }
        if(s.Power!=null||s.Wearing!=null)
        {
            var group=Group(options.Secondary,Ui.Pick("Система","System"));
            if(s.Power is byte power)Row(group,Ui.Pick("Автоматическое выключение","Automatic Power Off"),null,
                [Ui.Pick("При снятии","When Taken Off"),Ui.Pick("Не выключать","Do Not Turn Off")],power==0x10?0:1,
                async i=>await provider.Change(SonyFrame.Command,[0x28,5,(byte)(0x10+i),0],x=>x.Power==0x10+i,[0x26,5]),active);
            if(s.Wearing is bool wearing)Toggle(group,Ui.Pick("Пауза при снятии наушников","Pause When Headphones Are Removed"),null,
                wearing,[0xf6,1],i=>[0xf8,1,(byte)(1-i)],x=>x.Wearing);
        }
        if(options.Primary.Children.Count+options.Secondary.Children.Count==0)options.Primary.Children.Add(PageText(Ui.Pick("Подключите наушники для проверки доступных функций.","Connect the headset to discover supported controls.")));

        }
        sources.Children.Clear();sourceActions.Clear();
        if (s.Sources is not { } devices||parallel&&(!s.Connected||!s.Ready)) sources.Children.Add(PageText(Ui.Pick("Список устройств пока не получен.","Device list not reported.")));
        else
        {
            int connected=devices.Count(x=>x.Connected);
            string slots=s.MaxConnections is byte maximum?$"{connected} / {maximum}":parallel?connected.ToString():$"{connected} / 2";
            sources.Children.Add(PageText(Ui.Pick($"Подключено: {slots}",$"Connected: {slots}"),12));
            foreach (var d in devices)
            {
                var row = new DockPanel { Margin = new(2,3,2,3) };
                if (d.Connected && !d.Playing && s.SourceSwitchEnabled == true)
                {
                    var b = PageButton(Ui.Pick("Выбрать звук","Play here"),async()=>await provider.Source(d),true);
                    b.IsEnabled=active;if(parallel)sourceActions.Add(b);DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);
                }
                var item = new StackPanel(); item.Children.Add(PageText(d.Name.Length>0?d.Name:Ui.Pick("Устройство","Device"),13,"#FFFFFF"));
                item.Children.Add(PageText(d.Playing?Ui.Pick("Активный источник","Active source"):d.Connected?Ui.Pick("Подключено","Connected"):Ui.Pick("Сопряжено · отключено","Paired · disconnected"),11));
                if (provider.CanConnect(d) || provider.CanDisconnect(d))
                {
                    bool connect = provider.CanConnect(d);
                    var link = PageButton(connect ? Ui.Pick("Подключить","Connect") : Ui.Pick("Отключить","Disconnect"),async()=>await provider.ManageLink(d,connect),true);
                    link.IsEnabled=active;if(parallel)sourceActions.Add(link);
                    item.Children.Add(link);
                }
                row.Children.Add(item);sources.Children.Add(new Border{Background=parallel?Brushes.Transparent:Oled.BrushFrom("#191919"),CornerRadius=new(parallel?0:12),Padding=parallel?new(0,4,0,4):new(8),Margin=parallel?new(0):new(0,0,0,7),Child=row});if(parallel)sources.Children.Add(new Border{Height=1,Background=Parallel.Hairline});
            }
            sources.Children.Add(PageText(Ui.Pick("Переключение звука между активными соединениями. Подключение только в свободный слот. Текущий ПК не отключается из WinNotch.","Playback switches among connected sources. Connect only into a free slot. WinNotch never disconnects the local PC."),11));
        }
        if(parallel)SectionHeightChanged?.Invoke();
    }
    public void Dispose()
    {
        closed = true;eqWriter.CancelPending();ambientWriter.CancelPending();provider.Changed -= Render;
    }
}
