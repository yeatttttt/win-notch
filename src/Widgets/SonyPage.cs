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
    // Use WinNotch's existing styles even inside the player's icon-only resources.
    static readonly ResourceDictionary styles = new() { Source = new Uri("/WinNotch;component/Widgets/Oled.xaml", UriKind.Relative) };
    internal static Button Button(string label, Action click, bool compact = false)
    {
        var b = new Button { Content = label, Style = (Style)styles[typeof(Button)], FontSize = compact ? 11 : 13,
            FontFamily = new("Segoe UI"), Width = double.NaN, Height = double.NaN, MinHeight = compact ? 24 : 30,
            Margin = new(2), Padding = compact ? new(7,3,7,3) : new(10,6,10,6), Focusable = true };
        b.Click += (_, _) => click();
        return b;
    }
    internal static Slider Slider(int min, int max, string label)
    {
        var s = new Slider { Style = (Style)styles[typeof(Slider)], Minimum = min, Maximum = max,
            IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 1, Height = 22 };
        System.Windows.Automation.AutomationProperties.SetName(s, label);
        return s;
    }
    internal static TextBlock Text(string text, double size = 12, string color = "#B7B7C6") =>
        new() { Text = text, FontSize = size, Foreground = Oled.BrushFrom(color), TextWrapping = TextWrapping.Wrap, Margin = new(4,2,4,2) };
    internal static string Status(SonyState state) => state.Busy ? Ui.Pick("Подключение / запрос…", "Connecting / requesting…")
        : !state.Connected ? Ui.Pick("Не подключены", "Disconnected")
        : state.Error == "confirm" ? Ui.Pick("Наушники не подтвердили изменение", "Headphones did not confirm the change")
        : !state.Ready ? Ui.Pick("Управление недоступно · Повторить", "Control unavailable · Retry")
        : Ui.Pick("Подключены · Sony MDR v2", "Connected · Sony MDR v2");
    internal static void Selected(Button button, bool selected)
    {
        if (selected) button.SetResourceReference(Control.BackgroundProperty, "Accent");
        else button.Background = Oled.BrushFrom("#1C1C26");
        button.Foreground = selected ? Brushes.Black : Brushes.White;
    }
}

internal sealed class SonyQuick : Border
{
    readonly SonyHeadphoneProvider provider;
    readonly Button[] modeButtons;
    readonly Slider ambient;
    readonly DockPanel ambientRow;
    readonly TextBlock status, level;
    bool updating, subscribed;
    internal SonyQuick(SonyHeadphoneProvider source, Action open)
    {
        provider = source;
        Background = Oled.BrushFrom("#191923"); CornerRadius = new(12); Padding = new(6,3,6,4); Margin = new(0,2,0,2);
        Visibility = Visibility.Collapsed;
        var panel = new StackPanel(); Child = panel;
        var title = new DockPanel();
        var settings = SonyUi.Button(Ui.Pick("Настройки ›", "Settings ›"), open, true);
        DockPanel.SetDock(settings, Dock.Right); title.Children.Add(settings);
        status = SonyUi.Text("Sony WH-1000XM6", 12, "#ECECF4");
        status.VerticalAlignment = VerticalAlignment.Center; title.Children.Add(status); panel.Children.Add(title);
        var modes = new UniformGrid { Columns = 3 };
        modeButtons = new Button[3];
        foreach (var mode in new[] { NoiseMode.Anc, NoiseMode.Ambient, NoiseMode.Off })
        {
            var b = SonyUi.Button(mode switch { NoiseMode.Anc => "ANC", NoiseMode.Ambient => "Ambient", _ => "Off" }, async () =>
            {
                if (provider.State.Noise is not { } n) return;
                await provider.Noise(mode, Math.Max(1, n.Level), n.Focus);
            }, true);
            modeButtons[(int)mode] = b; modes.Children.Add(b);
        }
        panel.Children.Add(modes);
        ambientRow = new DockPanel { Visibility = Visibility.Collapsed };
        level = SonyUi.Text("—", 11); DockPanel.SetDock(level, Dock.Right); level.Width = 25; ambientRow.Children.Add(level);
        ambient = SonyUi.Slider(1,20,"Ambient level"); ambient.Margin = new(4,0,4,0);
        ambientRow.Children.Add(ambient); panel.Children.Add(ambientRow);
        ambient.ValueChanged += (_,_) => { if (!updating) level.Text = ((int)ambient.Value).ToString(); };
        ambient.PreviewMouseLeftButtonUp += async (_,_) => await CommitLevel();
        ambient.KeyUp += async (_,e) => { if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) await CommitLevel(); };
        Loaded += (_,_) => { if (!subscribed) { provider.Changed += Render; subscribed = true; } Render(); };
        Unloaded += (_,_) => { if (subscribed) { provider.Changed -= Render; subscribed = false; } };
        Render();
    }
    async Task CommitLevel()
    {
        if (updating || provider.State.Noise is not { Mode: NoiseMode.Ambient } n || provider.State.Busy) return;
        int next = (int)ambient.Value;
        if (next != n.Level) await provider.Noise(NoiseMode.Ambient,next,n.Focus);
    }
    internal void Render()
    {
        var state = provider.State;
        bool show = state.Connected && state.Ready && state.Noise != null;
        Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        updating = true;
        try
        {
            var n = state.Noise!;
            status.Text = state.Error == "confirm" ? Ui.Pick("Не подтверждено", "Not confirmed")
                : n.Mode == null ? Ui.Pick("Sony · режим неизвестен", "Sony · mode unknown") : "Sony WH-1000XM6";
            foreach (var mode in Enum.GetValues<NoiseMode>())
            { var b = modeButtons[(int)mode]; b.IsEnabled = !state.Busy; SonyUi.Selected(b,n.Mode == mode); }
            bool expand = n.Mode == NoiseMode.Ambient;
            if (expand && ambientRow.Visibility != Visibility.Visible) { ambientRow.Visibility = Visibility.Visible; Capsule.Transition(ambientRow, 6); }
            else if (!expand) ambientRow.Visibility = Visibility.Collapsed;
            ambient.IsEnabled = !state.Busy;
            if (!ambient.IsMouseCaptureWithin)
            {
                ambient.Value = Math.Max(1,n.Level);
                level.Text = n.Level.ToString();
            }
        }
        finally { updating = false; }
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

internal sealed class SonyPage : StackPanel, IDisposable
{
    readonly SonyHeadphoneProvider provider;

    readonly TextBlock status, eqStatus, message, codec;
    readonly Button retry, apply, save, copy;
    readonly TextBox name;
    readonly StackPanel options = new(), sources = new(), presets = new();
    readonly StackPanel eqPanel = new(), soundPanel = new(), multipointPanel = new();
    readonly Border detail = new();
    readonly Button[] tabs = new Button[3];
    readonly Slider[] bands = new Slider[10];
    static ControlTemplate? verticalFader;
    readonly TextBlock[] gains = new TextBlock[10];
    readonly UniformGrid factoryPresets = new() { Columns = 3 };
    bool closed, editing, rendering, loaded;
    SonyState? previous;
    internal SonyPage(SonyHeadphoneProvider source)
    {
        provider = source;
        Margin = new(4,0,4,10);
        var hero = new Grid { Height = 82, Margin = new(0,0,0,6) };
        hero.ColumnDefinitions.Add(new() { Width = new(94) }); hero.ColumnDefinitions.Add(new());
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
        hero.Children.Add(new Viewbox { Child = picture, Stretch = Stretch.Uniform, Margin = new(6) });
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(SonyUi.Text("WH-1000XM6", 19, "#FFFFFF"));
        status = SonyUi.Text("", 11); info.Children.Add(status);
        codec = SonyUi.Text("",11); info.Children.Add(codec);
        retry = SonyUi.Button(Ui.Pick("Повторить подключение", "Retry control connection"), async () => { if(provider.State.Ready) await provider.Refresh(); else await provider.Retry(); }, true);
        info.Children.Add(retry); Grid.SetColumn(info,1); hero.Children.Add(info);
        Children.Add(new Border { Background = Oled.BrushFrom("#17171F"), CornerRadius = new(14), Child = hero });



        var nav = new UniformGrid { Columns = 3, Margin = new(0,4,0,4) };
        string[] labels = [Ui.Pick("Звук","Sound"),"EQ","Multipoint"];
        for(int i=0;i<tabs.Length;i++)
        {
            int tab=i;
            tabs[i]=SonyUi.Button(labels[i],()=>SelectSection(tab),true);
            nav.Children.Add(tabs[i]);
        }
        Children.Add(nav);
        Children.Add(detail);
        Section(eqPanel,"Эквалайзер", "Equalizer");
        eqStatus = SonyUi.Text(""); eqPanel.Children.Add(eqStatus);
        foreach (var p in new (byte Value,string Label)[] { (0,"Off"),(0x30,"Heavy"),(0x31,"Clear"),(0x32,"Hard"),(0x33,"Soft") })
        {
            var b = SonyUi.Button(p.Label, async () => { editing = false; await provider.Preset(p.Value); });
            b.Tag = p.Value; factoryPresets.Children.Add(b);
        }
        eqPanel.Children.Add(factoryPresets);
        var curve = new Grid { Margin = new(2,5,2,8) };
        var eqNames = new[] { "31","63","125","250","500","1k","2k","4k","8k","16k" };
        // Compact graphic equalizer: 10 keyboard-accessible vertical faders.
        for(int i = 0; i < bands.Length; i++)
        {
            int index = i; curve.ColumnDefinitions.Add(new());
            var column = new StackPanel(); Grid.SetColumn(column,i);
            var gain = gains[i] = SonyUi.Text("0",10); gain.TextAlignment = TextAlignment.Center; column.Children.Add(gain);
            var slider = bands[i] = SonyUi.Slider(-6,6,eqNames[i] + " Hz");
            slider.Orientation = Orientation.Vertical; slider.Height = 88; slider.Width = 22;
            slider.Template = verticalFader ??= VerticalFader();
            slider.ValueChanged += (_,_) => { gains[index].Text = ((int)slider.Value).ToString("+0;-0;0"); if (!rendering) editing = true; };
            column.Children.Add(slider);
            var label=SonyUi.Text(eqNames[i],10); label.TextAlignment=TextAlignment.Center; label.Margin = new(0,3,0,0);
            column.Children.Add(label); curve.Children.Add(column);
        }
        eqPanel.Children.Add(curve);
        var buttons = new UniformGrid { Columns = 2 };
        copy = SonyUi.Button(Ui.Pick("Считать с наушников", "Load from headset"), () => { editing = false; Render(); });
        apply = SonyUi.Button(Ui.Pick("Применить 10 полос", "Apply 10 bands"), async () =>
        {
            int[] values = Values(); editing = false;
            if (!await provider.Bands(values)) { editing = true; SetValues(values); }
        });
        buttons.Children.Add(copy); buttons.Children.Add(apply); eqPanel.Children.Add(buttons);
        Section(eqPanel,"Локальные пресеты", "Local presets");
        eqPanel.Children.Add(SonyUi.Text(Ui.Pick("Сохраняются на ПК. Не изменяют наушники без «Применить».", "Saved on this PC. Nothing is written to the headset until Apply."),11));
        name = new TextBox { MaxLength = 60, Margin = new(2,3,2,3), ToolTip = Ui.Pick("Имя пресета", "Preset name") };
        System.Windows.Automation.AutomationProperties.SetName(name,Ui.Pick("Имя пресета", "Preset name"));
        eqPanel.Children.Add(name);
        save = SonyUi.Button(Ui.Pick("Сохранить локально", "Save locally"), SavePreset);
        eqPanel.Children.Add(save); eqPanel.Children.Add(presets);
        message = SonyUi.Text(""); eqPanel.Children.Add(message);
        Section(soundPanel,"Управление звуком", "Sound controls"); soundPanel.Children.Add(options);
        Section(multipointPanel,"Подключённые устройства", "Connected devices"); multipointPanel.Children.Add(sources);
        SelectSection(0);
        provider.Changed += Render;
        Loaded += async (_,_) => { if (!loaded) { loaded = true; Capsule.Transition(picture,8); await LoadPresets(); } };
        Render();
    }
    async void SavePreset()
    {
        if (string.IsNullOrWhiteSpace(name.Text)) return;
        var preset = new SonyPreset(name.Text.Trim(), Values());
        save.IsEnabled = false;
        try { await Task.Run(() => SonyPresets.Save(preset)); await LoadPresets(); }
        catch { message.Text = Ui.Pick("Не удалось сохранить пресет", "Could not save preset"); }
        finally { save.IsEnabled = true; }
    }
    internal void SelectSection(int tab)
    {
        detail.Child = null;
        detail.Child = tab switch { 0 => soundPanel, 1 => eqPanel, _ => multipointPanel };
        for(int i=0;i<tabs.Length;i++) SonyUi.Selected(tabs[i],i==tab);
        if (detail.Child is FrameworkElement view && IsLoaded) Capsule.Transition(view,8);
        InvalidateMeasure();
        for(DependencyObject? node=this;node!=null;node=VisualTreeHelper.GetParent(node))
            if(node is ScrollViewer scroll){scroll.ScrollToTop();break;}
    }
    static ControlTemplate VerticalFader() => (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
          <Grid Background="Transparent">
            <Border Width="4" Background="#363641" CornerRadius="2" Margin="0,6"/>
            <Track x:Name="PART_Track" Orientation="Vertical" IsDirectionReversed="False">
              <Track.DecreaseRepeatButton><RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False"><RepeatButton.Template><ControlTemplate><Border Background="{DynamicResource Accent}" Width="4" CornerRadius="2"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False"><RepeatButton.Template><ControlTemplate><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Height="12" Width="12"><Thumb.Template><ControlTemplate><Ellipse Fill="{DynamicResource Accent}" Stroke="#121218" StrokeThickness="1"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
        """);
    void Section(StackPanel panel,string ru, string en)
    {
        var title = SonyUi.Text(Ui.Pick(ru,en),15,"#FFFFFF"); title.FontWeight = FontWeights.SemiBold; title.Margin = new(4,12,4,3);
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
        var list = await Task.Run(() => SonyPresets.Load());
        if (closed) return;
        presets.Children.Clear();
        foreach (var p in list)
            presets.Children.Add(SonyUi.Button(p.Name, () => { editing = true; SetValues(p.Bands); }));
    }
    void Row(StackPanel target, string title, string? detail, string[] choices, int current, Action<int> select, bool allowed)
    {
        target.Children.Add(SonyUi.Text(title,13,"#ECECF3"));
        if (detail != null) target.Children.Add(SonyUi.Text(detail,11));
        var buttons = new UniformGrid { Columns = Math.Min(choices.Length,3) };
        for(int i=0;i<choices.Length;i++)
        {
            int index = i;
            var b = SonyUi.Button(choices[i], () => select(index), true);
            b.IsEnabled = allowed; SonyUi.Selected(b,current == i); buttons.Children.Add(b);
        }
        target.Children.Add(buttons);
    }
    void Render()
    {
        if (closed) return;
        var s = provider.State;
        bool active = s.Ready && !s.Busy;
        status.Text = SonyUi.Status(s); codec.Text = (s.Firmware is { } fw ? "FW " + fw : "") + (provider.OutputCodec is { } c ? "  ·  " + c : "");
        retry.Visibility = s.Connected ? Visibility.Visible : Visibility.Collapsed;
        retry.IsEnabled = !s.Busy;
        retry.Content = s.Ready ? Ui.Pick("Обновить состояние","Refresh state") : Ui.Pick("Повторить подключение","Retry control connection");
        eqStatus.Text = s.Eq is { } eq ? Ui.Pick("Пресет наушников: ", "Headset preset: ") +
            (eq.Preset switch { 0=>"Off",0x30=>"Heavy",0x31=>"Clear",0x32=>"Hard",0x33=>"Soft",0xa0=>"Custom",_=>$"0x{eq.Preset:X2}" })
            : Ui.Pick("Настройки EQ наушников пока не получены. Можно редактировать локальный пресет.", "Headset EQ not reported. You can edit a local preset.");
        foreach (Button b in factoryPresets.Children) { b.IsEnabled = active && s.Eq != null; SonyUi.Selected(b,s.Eq?.Preset == (byte)b.Tag); }
        factoryPresets.Visibility = s.Eq != null ? Visibility.Visible : Visibility.Collapsed;
        apply.IsEnabled = active && s.Eq != null;
        copy.IsEnabled = s.Eq?.Bands.Length == 10;
        if (!editing && s.Eq is { Bands.Length: 10 } known && !bands.Any(b=>b.IsMouseCaptureWithin)) SetValues(known.Bands);
        if (ReferenceEquals(previous,s)) return;
        previous = s;
        options.Children.Clear();
        if (s.Noise is { } n)
        {
            Row(options,"ANC / Ambient / Off",n.Mode == null ? Ui.Pick("Текущий режим неизвестен", "Current mode unknown") : null,
                ["ANC","Ambient","Off"],n.Mode == NoiseMode.Anc ? 0 : n.Mode == NoiseMode.Ambient ? 1 : n.Mode == NoiseMode.Off ? 2 : -1,
                async i => await provider.Noise(i == 0 ? NoiseMode.Anc : i == 1 ? NoiseMode.Ambient : NoiseMode.Off,Math.Max(1,n.Level),n.Focus),active);
            if (n.Mode == NoiseMode.Ambient)
                Row(options,Ui.Pick("Фокус на голосе","Focus on Voice"),null,[Ui.Pick("Выкл.","Off"),Ui.Pick("Вкл.","On")],n.Focus ? 1 : 0,
                    async i => await provider.Noise(NoiseMode.Ambient,n.Level,i==1),active);
        }
        void Toggle(string title,string? detail,bool value,byte[] get,Func<int, byte[]> command,Func<SonyState,bool?> result) =>
            Row(options,title,detail,[Ui.Pick("Выкл.","Off"),Ui.Pick("Вкл.","On")],value ? 1 : 0,
                async i => await provider.Change(SonyFrame.Command,command(i),x=>result(x)==(i==1),get), active);
        if (s.Dsee is bool dsee) Toggle("DSEE",Ui.Pick("Восстановление деталей сжатого звука.","Enhance compressed audio."),dsee,[0xe6,1],i=>[0xe8,1,(byte)i],x=>x.Dsee);
        if (s.Speak is bool speak) Toggle("Speak-to-Chat",Ui.Pick("При разговоре музыка приостанавливается, включается прозрачность.","Pauses music and enables ambient sound when you speak."),speak,
            [0xf6,0x0c],i=>[0xf8,0x0c,(byte)(1-i),1],x=>x.Speak);
        if (s.Sensitivity is byte sensitivity && s.Timeout is byte timeout)
        {
            Row(options,Ui.Pick("Чувствительность","Sensitivity"),null,["Auto",Ui.Pick("Высокая","High"),Ui.Pick("Низкая","Low")],sensitivity,
                async i=>await provider.Change(SonyFrame.Command,[0xfc,0x0c,(byte)i,timeout],x=>x.Sensitivity==i&&x.Timeout==timeout,[0xfa,0x0c]),active);
            Row(options,Ui.Pick("Возобновление музыки","Resume timing"),null,[Ui.Pick("Быстро","Short"),Ui.Pick("Обычно","Standard"),Ui.Pick("Долго","Long"),Ui.Pick("Вручную","Manual")],timeout,
                async i=>await provider.Change(SonyFrame.Command,[0xfc,0x0c,sensitivity,(byte)i],x=>x.Timeout==i&&x.Sensitivity==sensitivity,[0xfa,0x0c]),active);
        }
        if (s.Power is byte power)
            Row(options,Ui.Pick("Автовыключение","Auto power off"),null,[Ui.Pick("При снятии","When taken off"),Ui.Pick("Никогда","Never")],power==0x10?0:1,
                async i=>await provider.Change(SonyFrame.Command,[0x28,5,(byte)(0x10+i),0],x=>x.Power==0x10+i,[0x26,5]),active);
        if (s.Wearing is bool wearing) Toggle(Ui.Pick("Пауза при снятии","Pause when taken off"),null,wearing,[0xf6,1],i=>[0xf8,1,(byte)(1-i)],x=>x.Wearing);
        if (s.BackgroundMusic is bool bgm && s.Room is byte room)
        {
            Toggle("Background Music",null,bgm,[0xe6,9],i=>[0xe8,9,(byte)(1-i),room],x=>x.BackgroundMusic);
            if (bgm) Row(options,Ui.Pick("Размер комнаты","Room size"),null,["My Room","Living Room","Cafe"],room,
                async i=>await provider.Change(SonyFrame.Command,[0xe8,9,0,(byte)i],x=>x.BackgroundMusic==true&&x.Room==i,[0xe6,9]),active);
        }
        if (s.Cinema is bool cinema) Toggle("Cinema",null,cinema,[0xe6,4],i=>[0xe8,4,(byte)(1-i)],x=>x.Cinema);
        if (options.Children.Count==0) options.Children.Add(SonyUi.Text(Ui.Pick("Подключите наушники для проверки доступных функций.","Connect the headset to discover supported controls.")));
        sources.Children.Clear();
        if (s.Sources is not { } devices) sources.Children.Add(SonyUi.Text(Ui.Pick("Список устройств пока не получен.","Device list not reported.")));
        else
        {
            sources.Children.Add(SonyUi.Text(Ui.Pick($"Подключено: {devices.Count(x=>x.Connected)} / {s.MaxConnections?.ToString()??"2"}", $"Connected: {devices.Count(x=>x.Connected)} / {s.MaxConnections?.ToString()??"2"}"),12));
            foreach (var d in devices)
            {
                var row = new DockPanel { Margin = new(2,3,2,3) };
                if (d.Connected && !d.Playing && s.SourceSwitchEnabled == true)
                {
                    var b = SonyUi.Button(Ui.Pick("Выбрать звук","Play here"),async()=>await provider.Source(d),true);
                    b.IsEnabled=active; DockPanel.SetDock(b,Dock.Right); row.Children.Add(b);
                }
                var item = new StackPanel(); item.Children.Add(SonyUi.Text(d.Name.Length>0?d.Name:Ui.Pick("Устройство","Device"),13,"#FFFFFF"));
                item.Children.Add(SonyUi.Text(d.Playing?Ui.Pick("Активный источник","Active source"):d.Connected?Ui.Pick("Подключено","Connected"):Ui.Pick("Сопряжено · отключено","Paired · disconnected"),11));
                if (provider.CanConnect(d) || provider.CanDisconnect(d))
                {
                    bool connect = provider.CanConnect(d);
                    var link = SonyUi.Button(connect ? Ui.Pick("Подключить","Connect") : Ui.Pick("Отключить","Disconnect"),async()=>await provider.ManageLink(d,connect),true);
                    link.IsEnabled = active;
                    item.Children.Add(link);
                }
                row.Children.Add(item); sources.Children.Add(row);
            }
            sources.Children.Add(SonyUi.Text(Ui.Pick("Переключение звука между активными соединениями. Подключение только в свободный слот. Текущий ПК не отключается из WinNotch.","Playback switches among connected sources. Connect only into a free slot. WinNotch never disconnects the local PC."),11));
        }
    }
    public void Dispose()
    {
        closed = true; provider.Changed -= Render;
    }
}
