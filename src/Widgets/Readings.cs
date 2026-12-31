using System.Windows.Controls;
using System.Linq;
using System.Windows.Shapes;
using WinNotch.Integration;
using WinNotch.Settings;

namespace WinNotch.Widgets;

internal sealed class Gauge : Grid
{
    readonly Ellipse arc;
    readonly double length;
    int? last = -1;
    internal Gauge(double size, string color, bool clock = false)
    {
        Width = Height = size;
        Background = Brushes.Transparent;
        double stroke = size > 19 ? 3 : 2;
        length = Math.PI * (size - stroke) / stroke;
        Children.Add(new Ellipse { Stroke = Oled.BrushFrom("#37373C"), StrokeThickness = stroke });
        arc = new Ellipse { Stroke = Oled.BrushFrom(color), StrokeThickness = stroke,
            RenderTransformOrigin = new Point(.5,.5), RenderTransform = new RotateTransform(-90) };
        Children.Add(arc);
        if (clock)
        {
            var hands = new Polyline { Stroke = Brushes.White, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round,
                Points = new PointCollection { new(size * .5, size * .29), new(size * .5, size * .5), new(size * .65, size * .60) } };
            Children.Add(hands);
        }
        Set(null);
    }
    internal void SetInk(Brush brush)=>arc.Stroke=brush;
    internal void Set(double? value)
    {
        int? next = value is double d ? (int)Math.Round(d) : null;
        if (last == next) return;
        last = next;
        arc.Visibility = next == null ? Visibility.Hidden : Visibility.Visible;
        if (next != null) arc.StrokeDashArray = new DoubleCollection { length * Math.Clamp(next.Value, 0, 100) / 100, length + 1 };
    }
}

internal sealed class Readings : Grid
{
    readonly PetView pet, sidePet;
    readonly StackPanel leadingPanel;
    readonly QuotaPair pair = new(false), sidePair = new(true);
    bool parallel;
    int topFit,topFitExternalGroups;double topFitBudget=-1;string? topFitKey;bool fittingTop,wideDetailedSpacing;
    bool CompactingTop=>parallel&&!vertical;
    internal double TopGroupGap=>CompactingTop?topFit>=6?topFit>=7?4:6:wideDetailedSpacing?10:density.Group:density.Group;
    bool SuppressTopReset=>CompactingTop&&topFit>=3;
    int widthBatch;bool widthPending;
    void SignalWidth(){if(fittingTop)return;if(widthBatch>0){widthPending=true;return;}WidthChanged?.Invoke();}
    void EndWidthBatch(){if(--widthBatch==0&&widthPending){widthPending=false;SignalWidth();}}
    readonly Gauge quota = new(17, "#BB9BFF", true), cpu = new(16, "#C6A0FF"), gpu = new(16, "#55DAFA"), ram = new(16, "#68E7AE");
    readonly TextBlock time=Label(),weather=Label(),countdown=Label();
    readonly StackPanel batteries=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed};
    readonly StackPanel sideBatteries=new(){Visibility=Visibility.Collapsed};
    PeripheralCharge.Reading[] renderedAlerts=[];
    Preferences stripPreferences=new(SectionFirst:false);
    bool adaptive;
    CollapsedLayout.Preset density=CollapsedLayout.For(CollapsedDensity.Standard);
    readonly System.Collections.Generic.Dictionary<FrameworkElement,double> sideGaps=new();
    readonly StackPanel trailingPanel;
    internal int VisibleBatteryAlerts => batteries.Visibility==Visibility.Visible?batteries.Children.Count:0;
    bool vertical;
    readonly StackPanel column = new() { Width = 30, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock sideClock = Label(), sideWeather = Label(), sideReset = Label(), sideTimer = Label();
    readonly Gauge sideQuota = new(18, "#BB9BFF", true), sideCpu = new(18,"#C6A0FF"), sideGpu = new(18,"#55DAFA"), sideRam = new(18,"#68E7AE");
    ImageBrush? sourceArt;
    readonly ImageBrush uprightArt = new() { Stretch = Stretch.UniformToFill };
    static readonly Brush ArtPlaceholder = Oled.BrushFrom("#282635");
    readonly TextBlock sideCodec = Label();
    readonly Border sideArt = new() { Width = 22, Height = 22, CornerRadius = new(7) };
    StripWidgets selection;
    internal double SideLength { get; private set; }
    internal void ArrangeColumn(bool playing, bool timer, string timerValue, ImageBrush cover, string? codec = null,string? mediaTitle=null,string? timerGlyph=null)
    {
        if (!vertical) return;
        sourceArt = cover;
        UpdateArt();
        if(parallel)
        {
            string glyph=string.IsNullOrEmpty(timerGlyph)?"\uE916":timerGlyph;
            string key=glyph+timerValue;
            if(sideTimer.Uid!=key)
            {
                sideTimer.Uid=key;sideTimer.Inlines.Clear();
                sideTimer.Inlines.Add(new System.Windows.Documents.Run(glyph){FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=12,Foreground=Parallel.Warning});
                sideTimer.Inlines.Add(new System.Windows.Documents.LineBreak());
                sideTimer.Inlines.Add(new System.Windows.Documents.Run(timerValue){Foreground=Parallel.Ink});
            }
            sideTimer.Height=30;
        }
        else {sideTimer.Uid="";sideTimer.Text=timerValue;sideTimer.Height=16;}
        sideCodec.Text = codec ?? "";
        sideClock.Text=parallel&&stripPreferences.Density!=CollapsedDensity.Detailed?DateTime.Now.ToString("HH\nmm"):DateTime.Now.ToString("HH:mm");
        sideCodec.ToolTip = codec;
        sideArt.ToolTip=string.IsNullOrWhiteSpace(mediaTitle)?Ui.Pick("Плеер","Player"):mediaTitle;
        System.Windows.Automation.AutomationProperties.SetName(sideArt,(string)sideArt.ToolTip);
        sideWeather.ToolTip = weather.ToolTip;
        double length = 0;
        foreach (FrameworkElement cell in column.Children)
        {
            var flag = (StripWidgets)cell.DataContext;
            bool show = selection.HasFlag(flag) && (cell != sideArt || playing) && (cell != sideCodec || playing && codec != null) && (cell != sideTimer || timer)
                && (cell != sideBatteries || renderedAlerts.Length>0) && (cell != sideReset || countdownWidth > 0);
            if(parallel){
                if(cell==sidePet||cell==sideQuota)show=false;
                if(cell==sideCodec&&stripPreferences.Density==CollapsedDensity.Compact)show=false;
            }else if(cell==sidePair)show=false;
            cell.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) length += cell.Height + cell.Margin.Top + cell.Margin.Bottom;
        }
        SideLength = length;
    }
    void UpdateArt()
    {
        if (!vertical) return;
        uprightArt.ImageSource = sourceArt?.ImageSource;
        sideArt.Background = uprightArt.ImageSource != null ? uprightArt : ArtPlaceholder;
        sideArt.Child!.Opacity = uprightArt.ImageSource == null ? 1 : 0;
    }
    double countdownWidth;
    bool devices;
    double leadingWidth;
    internal double LeadingWidth => leadingWidth + countdownWidth;
    internal double TrailingWidth { get; private set; }

    internal void Configure(StripWidgets widgets,Preferences? preferences=null)
    {
        widthBatch++;try{
        selection = widgets;
        bool repaint=preferences!=null&&(stripPreferences.CollapsedBatteryPercent!=preferences.CollapsedBatteryPercent || stripPreferences.Density!=preferences.Density || stripPreferences.SectionFirst!=preferences.SectionFirst);
        if(preferences!=null)stripPreferences=preferences;
        if(topFit!=0){topFit=0;repaint=true;}wideDetailedSpacing=false;topFitBudget=-1;topFitKey=null;
        adaptive=CollapsedLayout.Adaptive(stripPreferences);
        parallel=stripPreferences.SectionFirst;
        density=CollapsedLayout.For(stripPreferences.Density,parallel);
        cpu.SetInk(parallel?Parallel.Cpu:Oled.BrushFrom("#C6A0FF"));gpu.SetInk(parallel?Parallel.Gpu:Oled.BrushFrom("#55DAFA"));ram.SetInk(parallel?Parallel.Ram:Oled.BrushFrom("#68E7AE"));
        sideCpu.SetInk(parallel?Parallel.Cpu:Oled.BrushFrom("#C6A0FF"));sideGpu.SetInk(parallel?Parallel.Gpu:Oled.BrushFrom("#55DAFA"));sideRam.SetInk(parallel?Parallel.Ram:Oled.BrushFrom("#68E7AE"));
        column.Width=parallel?CollapsedLayout.SideDepth(stripPreferences.Density):30;
        sideClock.Width=parallel?column.Width-4:32;
        sideClock.Height=parallel&&stripPreferences.Density!=CollapsedDensity.Detailed?30:16;
        sideTimer.FontFamily=parallel?Parallel.Font:new FontFamily("Segoe UI Variable Text, Segoe UI");
        sideTimer.Foreground=parallel?Parallel.Ink:Brushes.Orange;
        sideArt.Width=sideArt.Height=parallel?20:22;
        leadingPanel.Margin=new(0);
        time.FontFamily=weather.FontFamily=sideClock.FontFamily=sideWeather.FontFamily=parallel?Parallel.Font:new FontFamily("Segoe UI Variable Text, Segoe UI");
        time.FontSize=parallel?11.5:12;time.Foreground=parallel?Parallel.Ink:Brushes.White;
        pet.Margin=new(0,0,adaptive?density.Inner+1:6,0);
        countdown.Margin=new(adaptive?density.Inner+1:6,0,0,0);
        time.Tag=sideClock.Tag=stripPreferences.SectionFirst?Capsule.CompactTab.Calendar:Capsule.CompactTab.Home;
        foreach(var (cell,gap) in sideGaps)
        {
            double adjusted=parallel?4:adaptive?Math.Max(1,gap+(density.Inner-5)/2):gap;
            cell.Margin=new(0,adjusted,0,adjusted);
        }
        Visibility Show(StripWidgets item) => widgets.HasFlag(item) ? Visibility.Visible : Visibility.Collapsed;
        pet.Visibility = quota.Visibility = parallel?Visibility.Collapsed:Show(StripWidgets.Codex);
        pair.Visibility=parallel?Show(StripWidgets.Codex):Visibility.Collapsed;
        pair.Density=sidePair.Density=stripPreferences.Density;
        if(parallel){
            column.Children.Remove(sideArt);column.Children.Insert(0,sideArt);
            column.Children.Remove(sideCodec);column.Children.Insert(1,sideCodec);
            sidePair.Height=stripPreferences.Density switch{CollapsedDensity.Compact=>16,CollapsedDensity.Detailed=>42,_=>29};
        }else{
            column.Children.Remove(sideArt);column.Children.Insert(7,sideArt);
            column.Children.Remove(sideCodec);column.Children.Insert(8,sideCodec);
        }
        UpdateCountdown();
        cpu.Visibility = Show(StripWidgets.Cpu);
        gpu.Visibility = Show(StripWidgets.Gpu);
        ram.Visibility = Show(StripWidgets.Ram);
        devices = widgets.HasFlag(StripWidgets.Devices);
        UpdateBatteries(repaint);
        time.Visibility = Show(StripWidgets.Clock);
        weather.Visibility = Show(StripWidgets.Weather);
        RecalculateLeading();
        UpdateGaps();
        UpdateTrailing(true);
        Update();
        SignalWidth();
        }finally{EndWidthBatch();}
    }

    void RecalculateLeading()
    {
        pair.Measure(new Size(double.PositiveInfinity,30));
        leadingWidth=selection.HasFlag(StripWidgets.Codex)?parallel?pair.DesiredSize.Width:pet.Width+pet.Margin.Right+quota.Width:0;
        bool first = true;
        foreach (var gauge in new[] { cpu, gpu, ram })
        {
            if (gauge.Visibility != Visibility.Visible) continue;
            double gap = first ? (leadingWidth > 0 ? (adaptive?TopGroupGap:12) : 0) : (parallel?TopGroupGap:adaptive?density.Inner:5);
            gauge.Margin = new(gap,0,0,0);
            leadingWidth += gauge.Width + gap;
            first = false;
        }
    }
    internal void MediaLeading(double space){leadingPanel.Margin=new(parallel?space:0,0,0,0);}
    internal event Action? WidthChanged;
    readonly LiveData data;
    static TextBlock Label() => new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

    internal Readings(LiveData source)
    {
        data = source;
        var left = leadingPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        pet = new PetView(data.Pets,24) { Margin = new(0,0,6,0) };
        left.Children.Add(pet);
        left.Children.Add(quota);
        pair.Visibility=Visibility.Collapsed;left.Children.Add(pair);
        countdown.Foreground = Oled.BrushFrom("#E6E6E9");
        countdown.TextAlignment = TextAlignment.Center;
        countdown.Margin = new(6,0,0,0);
        countdown.FontSize = 13;
        countdown.Visibility = Visibility.Collapsed;
        left.Children.Add(countdown);
        foreach (var gauge in new[] { cpu, gpu, ram }) left.Children.Add(gauge);
        var right = trailingPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.SizeChanged += (_, e) =>
        {
            if (vertical || adaptive || !e.WidthChanged) return;
            TrailingWidth = e.NewSize.Width;
            SignalWidth();
        };
        right.Children.Add(batteries);
        right.Children.Add(weather);
        right.Children.Add(time);
        Children.Add(left);
        Children.Add(right);
        void Link(FrameworkElement element, Capsule.CompactTab tab)
        {
            element.Cursor = System.Windows.Input.Cursors.Hand;
            element.Tag = tab;
            ToolTipService.SetInitialShowDelay(element, 90);
        }
        Link(pet, Capsule.CompactTab.Codex);
        Link(quota, Capsule.CompactTab.Codex);
        Link(pair,Capsule.CompactTab.Codex);
        Link(countdown, Capsule.CompactTab.Codex);
        Link(cpu, Capsule.CompactTab.System);
        Link(gpu, Capsule.CompactTab.System);
        Link(ram, Capsule.CompactTab.System);
        Link(batteries,Capsule.CompactTab.Devices);
        Link(weather, Capsule.CompactTab.Weather);
        Link(time, Capsule.CompactTab.Home);
        void Cell(FrameworkElement cell, StripWidgets flag, Capsule.CompactTab tab, double height, double gap = 3)
        {
            cell.Height = height;
            cell.DataContext = flag;
            cell.Margin = new(0,gap,0,gap);
            sideGaps[cell]=gap;
            if (cell is TextBlock label)
            {
                label.FontSize = 11;
                label.TextAlignment = TextAlignment.Center;
                label.Foreground = Brushes.White;
            }
            Link(cell, tab);
            column.Children.Add(cell);
        }
        sideArt.Child = new TextBlock { Text = "♫", FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Cell(sidePet=new PetView(data.Pets,24), StripWidgets.Codex, Capsule.CompactTab.Codex, 24, 2);
        Cell(sideQuota, StripWidgets.Codex, Capsule.CompactTab.Codex, 18, 2);
        Cell(sidePair, StripWidgets.Codex, Capsule.CompactTab.Codex, 16, 2);
        Cell(sideReset, StripWidgets.Codex, Capsule.CompactTab.Codex, 30, 1);
        sideReset.Foreground = countdown.Foreground;
        sideReset.VerticalAlignment = VerticalAlignment.Center;
        Cell(sideCpu, StripWidgets.Cpu, Capsule.CompactTab.System, 18);
        Cell(sideGpu, StripWidgets.Gpu, Capsule.CompactTab.System, 18);
        Cell(sideRam, StripWidgets.Ram, Capsule.CompactTab.System, 18);
        Cell(sideArt, StripWidgets.Player, Capsule.CompactTab.Player, 26, 6);
        Cell(sideCodec, StripWidgets.Player, Capsule.CompactTab.Player, 18, 1);
        sideCodec.FontSize = 9;
        Cell(sideTimer, StripWidgets.Timer, Capsule.CompactTab.Tools, 16);
        sideTimer.Foreground = Brushes.Orange;
        Cell(sideBatteries,StripWidgets.Devices,Capsule.CompactTab.Devices,0);
        Cell(sideWeather, StripWidgets.Weather, Capsule.CompactTab.Weather, 34);
        Cell(sideClock, StripWidgets.Clock, Capsule.CompactTab.Home, 16);
        sideClock.Width = 32;
        column.Visibility = Visibility.Collapsed;
        Children.Add(column);
        IsVisibleChanged += (_,_) =>
        {
            data.Changed -= Update;
            if (IsVisible) { data.Changed += Update; Update(); }
        };
    }

    readonly RotateTransform counterRotation = new();
    internal void Rotate(double angle) => counterRotation.Angle = angle;

    internal void Orient(int angle)
    {
        widthBatch++;try{
        Rotate(angle);
        double previous = countdownWidth;
        bool changed = vertical != (angle != 0);
        vertical = angle != 0;
        if(changed&&(topFit!=0||wideDetailedSpacing)){topFit=0;wideDetailedSpacing=false;topFitBudget=-1;topFitKey=null;pair.Density=stripPreferences.Density;UpdateBatteries(true);RenderTopWeather();}
        column.LayoutTransform = new RotateTransform(angle);
        column.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        Children[0].Visibility = Children[1].Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        UpdateCountdown();
        foreach (var item in new FrameworkElement[] { pet, quota, pair, countdown, cpu, gpu, ram, batteries, time, weather })
        {
            item.RenderTransformOrigin = new(.5, .5);
            item.RenderTransform = counterRotation;
        }
        foreach (var label in new[] { time, weather })
        {
            label.Width = angle == 0 ? double.NaN : 36;
            label.FontSize = angle == 0 ? parallel?11.5:12 : 9.5;
            label.TextAlignment = TextAlignment.Center;
        }
        if(changed){RecalculateLeading();UpdateGaps();topFitBudget=-1;topFitKey=null;}
        UpdateTrailing(true);
        if (changed || previous != countdownWidth) SignalWidth();
        }finally{EndWidthBatch();}
    }

    void UpdateCountdown()
    {
        var limit=parallel?data.Limits.OrderBy(w=>w.Remaining).FirstOrDefault():data.DisplayLimit;
        bool detail=stripPreferences.CollapsedQuotaReset&&(!parallel||stripPreferences.Density!=CollapsedDensity.Compact||limit?.Remaining<=15);
        var now=DateTimeOffset.Now;
        string text = detail && selection.HasFlag(StripWidgets.Codex)
            ? CodexLimits.Countdown(limit?.Reset,now) : "";
        bool show = text.Length > 0;
        bool near=show&&CodexLimits.ResetImminent(limit?.Reset,limit?.ResetEstimateTrusted==true,data.Updated,!data.LimitsFailed&&data.CodexInstalled==true,now);
        countdown.Visibility = show&&!SuppressTopReset ? Visibility.Visible : Visibility.Collapsed;
        sideReset.Text = text.Replace(' ', '\n');
        if(parallel){
            sideReset.FontSize=10;sideReset.Height=25;
            // Top reset shares the actual quota labels' font metrics and baseline.
            // The smaller upright side label is a separate stacked row.
            countdown.FontFamily=Parallel.Font;countdown.FontSize=11.5;countdown.Foreground=Parallel.Muted;
        }else{countdown.ClearValue(TextBlock.FontFamilyProperty);countdown.FontSize=13;countdown.Foreground=Oled.BrushFrom("#E6E6E9");}
        if(near)countdown.Foreground=Parallel.Codex;
        sideReset.Foreground=countdown.Foreground;
        countdown.Text = text;
        string? hint=limit?.Reset is {} at?Ui.Pick("Оценка сброса этого периода, не подтверждение восстановления квоты: ","Estimated reset for this window, not quota recovery confirmation: ")+at.ToLocalTime().ToString("dd.MM HH:mm"):null;
        countdown.ToolTip=sideReset.ToolTip=hint;
        if (show&&!SuppressTopReset) countdown.Measure(new Size(double.PositiveInfinity,30));
        countdownWidth = !show||SuppressTopReset ? 0 : vertical ? 33 : countdown.DesiredSize.Width;
    }


    void RenderTopWeather()
    {
        bool showTemp=stripPreferences.CollapsedWeatherTemperature&&(!parallel||stripPreferences.Density!=CollapsedDensity.Compact)&&(!CompactingTop||topFit<2);
        weather.Text = data.Weather is { } w ? WeatherPage.Icon(w.Code)+(showTemp?$" {w.Temperature:0}°":"") : stripPreferences.CollapsedWeatherTemperature?"☁ —":"☁";
    }

    // Display-width fallback is local to the collapsed top presentation. It
    // drops only optional detail, not selected modules or the persisted S/M/L.
    // Preserve both critical battery icons and <=5% label, all route targets.
    internal void FitTopDetails(double budget,int externalGroups)
    {
        if(!CompactingTop||widthBatch>0)return;
        budget=Math.Max(0,budget);
        string key=$"{selection}|{stripPreferences.Density}|{stripPreferences.CollapsedQuotaReset}|{stripPreferences.CollapsedWeatherTemperature}|{stripPreferences.CollapsedBatteryPercent}|{time.Text}|{data.Weather?.Temperature}|{data.Weather?.Code}|{string.Join(",",data.Limits.Select(w=>$"{w.Remaining}:{CodexLimits.Countdown(w.Reset,DateTimeOffset.Now)}"))}|{string.Join(",",data.LowBattery.Select(d=>$"{d.Level}:{d.Kind}"))}";
        if(Math.Abs(topFitBudget-budget)<.1&&key==topFitKey&&externalGroups==topFitExternalGroups)return;
        topFitBudget=budget;topFitKey=key;topFitExternalGroups=externalGroups;fittingTop=true;
        try
        {
            void Stage(int stage)
            {
                if(topFit==stage)return;bool repaintBattery=(topFit>=4)!=(stage>=4);topFit=stage;
                pair.Density=stage>=5?CollapsedDensity.Compact:stage>=1&&stripPreferences.Density==CollapsedDensity.Detailed?CollapsedDensity.Standard:stripPreferences.Density;
                UpdateCountdown();RecalculateLeading();RenderTopWeather();if(repaintBattery)UpdateBatteries(true);UpdateGaps();UpdateTrailing(true);
            }
            double Need()=>LeadingWidth+TrailingWidth+(LeadingWidth>0&&TrailingWidth>0?TopGroupGap:0);
            void WideSpacing(bool enabled)
            {
                if(wideDetailedSpacing==enabled)return;wideDetailedSpacing=enabled;
                RecalculateLeading();UpdateGaps();UpdateTrailing(true);
            }
            WideSpacing(false);Stage(0);
            // The chosen Large treatment is only for a roomy top strip with
            // every enabled detail still visible. No saved density mutation.
            if(stripPreferences.Density==CollapsedDensity.Detailed&&Need()<=budget+.1)
            {
                WideSpacing(true);
                // The caller reserves 8 DIP for the external media/timer gaps.
                if(Need()+2*externalGroups>budget+.1)WideSpacing(false);
            }
            // Only after optional labels are exhausted do tightly constrained
            // displays reduce inter-group gaps, still keeping distinct targets.
            for(int stage=1;stage<=7&&Need()>budget+.1;stage++)Stage(stage);
        }
        finally{fittingTop=false;}
    }

    void UpdateGaps()
    {
        bool clock = selection.HasFlag(StripWidgets.Clock);
        bool forecast = selection.HasFlag(StripWidgets.Weather);
        double gap=adaptive?TopGroupGap:12;
        batteries.Margin = new(0,0,forecast || clock ? gap : 0,0);
        weather.Margin = new(0,0,clock ? gap : 0,0);
    }

    void UpdateTrailing(bool invalidate=false)
    {
        if(!adaptive || vertical || trailingPanel==null)return;
        // Text/visibility invalidation may be queued until the next render.
        // Refresh the natural width now, before the capsule allocates its span.
        if(invalidate)trailingPanel.InvalidateMeasure();
        trailingPanel.Measure(new Size(double.PositiveInfinity,30));
        double next=trailingPanel.DesiredSize.Width;
        if(Math.Abs(next-TrailingWidth)<.01)return;
        TrailingWidth=next;
        SignalWidth();
    }

    internal void UpdateBatteries(bool force=false)
    {
        var alerts=data.LowBattery;
        bool shown=devices&&alerts.Length>0;
        var visibility=shown?Visibility.Visible:Visibility.Collapsed;
        bool visChanged=batteries.Visibility!=visibility;
        batteries.Visibility=sideBatteries.Visibility=visibility;
        if(force || !alerts.SequenceEqual(renderedAlerts))
        {
            renderedAlerts=alerts;
            batteries.Children.Clear();sideBatteries.Children.Clear();
            const int max=3;
            var red=parallel?Parallel.Danger:Oled.BrushFrom("#FF6969");
            FrameworkElement Badge(string glyph,string value,string hint,bool side,bool numberVisible=true)
            {
                var cell=new StackPanel{Orientation=side?Orientation.Vertical:Orientation.Horizontal,
                    VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
                    Cursor=System.Windows.Input.Cursors.Hand,Tag=Capsule.CompactTab.Devices,ToolTip=hint};
                if(side)cell.Height=numberVisible?33:20;
                System.Windows.Automation.AutomationProperties.SetName(cell,hint);
                if(glyph.Length>0)
                {
                    var icon=new TextBlock{Text=glyph,FontFamily=new("Segoe Fluent Icons"),FontSize=side?16:13,Foreground=red,
                        VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
                        Margin=side||!numberVisible?new(0):new(0,0,4,0)};
                    cell.Children.Add(icon);
                }
                var number=Label();number.Text=value;number.Foreground=red;number.FontSize=side?11:12;
                number.TextAlignment=TextAlignment.Center;number.HorizontalAlignment=HorizontalAlignment.Center;
                if(numberVisible)cell.Children.Add(number);
                ToolTipService.SetInitialShowDelay(cell,90);
                return cell;
            }
            foreach(var d in alerts.Take(max))
            {
                string hint=d.Name+" · "+d.Level+"%";
                string glyph=DeviceCard.Icons[Math.Clamp(d.Kind,0,DeviceCard.Icons.Length-1)];
                bool show=CollapsedLayout.BatteryText(stripPreferences.CollapsedBatteryPercent&&(!parallel||stripPreferences.Density!=CollapsedDensity.Compact),d.Level);
                var row=Badge(glyph,$"{d.Level}%",hint,false,show&&(!CompactingTop||topFit<4||d.Level<=5));
                row.Margin=new(batteries.Children.Count==0?0:adaptive?density.Inner+2:8,0,0,0);
                batteries.Children.Add(row);
                sideBatteries.Children.Add(Badge(glyph,$"{d.Level}%",hint,true,show));
            }
            if(alerts.Length>max)
            {
                string rest=$"+{alerts.Length-max}";
                string hint=string.Join(Environment.NewLine,alerts.Skip(max).Select(d=>$"{d.Name} · {d.Level}%"));
                var more=Badge("",rest,hint,false);more.Margin=new(8,0,0,0);
                batteries.Children.Add(more);
                sideBatteries.Children.Add(Badge("",rest,hint,true));
            }
            sideBatteries.Height=sideBatteries.Children.OfType<FrameworkElement>().Sum(cell=>cell.Height);
            visChanged=true;
        }
        if(visChanged){UpdateGaps();UpdateTrailing(true);SignalWidth();}
    }
    internal void Update()
    {
        widthBatch++;try{
        string oldWeather=weather.Text,oldTime=time.Text;
        UpdateArt();
        double previous = countdownWidth;
        UpdateCountdown();
        if (previous != countdownWidth) SignalWidth();
        pair.Update(data.Limits,data.LimitsFailed);sidePair.Update(data.Limits,data.LimitsFailed);
        if(parallel){double old=leadingWidth;RecalculateLeading();if(Math.Abs(old-leadingWidth)>.01)SignalWidth();}
        sideQuota.Set(data.DisplayLimit?.Remaining);
        sideQuota.ToolTip = data.QuotaHint;
        quota.Set(data.DisplayLimit?.Remaining);
        quota.ToolTip = data.QuotaHint;
        void Paint(Gauge gauge, string title, double? value)
        {
            gauge.Set(value);
            gauge.ToolTip = title + (value.HasValue ? $" · {value:0}%" : " —");
        }
        Paint(cpu, "CPU", data.Load.Cpu);
        Paint(gpu, "GPU", data.Load.Gpu);
        Paint(ram, "RAM", data.Load.Ram);
        UpdateBatteries();
        bool showTemp=stripPreferences.CollapsedWeatherTemperature&&(!parallel||stripPreferences.Density!=CollapsedDensity.Compact);
        RenderTopWeather();
        weather.ToolTip = data.Weather is { } known?$"{known.Place} · {known.Temperature:0}°":Ui.Pick("Выберите город во вкладке «Погода»", "Set a city in Weather");
        System.Windows.Automation.AutomationProperties.SetName(weather,(string)weather.ToolTip);
        sideCpu.Set(data.Load.Cpu); sideGpu.Set(data.Load.Gpu); sideRam.Set(data.Load.Ram);
        sideCpu.ToolTip = cpu.ToolTip; sideGpu.ToolTip = gpu.ToolTip; sideRam.ToolTip = ram.ToolTip;
        void Value(TextBlock label, string glyph, string value)
        {

            if (label.Uid == glyph + value) return;
            label.Uid = glyph + value;
            label.Inlines.Clear();
            label.Inlines.Add(new System.Windows.Documents.Run(glyph) { FontFamily = label == sideWeather ? new("Segoe UI Symbol, Segoe UI Emoji") : new("Segoe Fluent Icons"), FontSize = 16 });
            if(value.Length>0){label.Inlines.Add(new System.Windows.Documents.LineBreak());label.Inlines.Add(value);}
        }
        sideWeather.Height=showTemp?34:22;
        Value(sideWeather, data.Weather is { } forecast ? WeatherPage.Icon(forecast.Code) : "☁", showTemp?(data.Weather is { } temp ? $"{temp.Temperature:0}°" : "—"):"");
        sideWeather.ToolTip = weather.ToolTip;
        time.Text=DateTime.Now.ToString("HH:mm");
        sideClock.Text=parallel&&stripPreferences.Density!=CollapsedDensity.Detailed?DateTime.Now.ToString("HH\nmm"):time.Text;
        UpdateTrailing(oldWeather!=weather.Text||oldTime!=time.Text);
        }finally{EndWidthBatch();}
    }
}
