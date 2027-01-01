using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Linq;
using System.Collections.Generic;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class UsagePage : DockPanel
{
    readonly StackPanel rows = new();
    readonly TextBlock status = Oled.Label("", "LinearCaption");
    readonly TextBlock name = Oled.Label("", "LinearBody");
    readonly LiveData source;
    readonly bool sectionFirst;
    readonly StackPanel providerHeader=new();
    readonly Grid providerCards=new();
    int providerColumns;
    ScrollViewer? providerScroll;
    readonly Dictionary<string,AiUsageProviderState> states=new(StringComparer.Ordinal);
    internal event Action? SectionHeightChanged,AmbientGeometryChanged;
    internal bool FourColumns=>providerColumns==4;

    // Real visible quota groups only. A stale/failed/unknown snapshot keeps
    // its honest labels, but cannot leave a colored light under that column.
    internal (string Id,Rect Bounds)[] AmbientGroups(Visual ancestor)
    {
        if(!sectionFirst||providerScroll==null||providerScroll.ActualHeight<=0)return [];
        Rect viewport;
        try{viewport=providerScroll.TransformToAncestor(ancestor).TransformBounds(new Rect(new Point(),providerScroll.RenderSize));}
        catch(InvalidOperationException){return [];}
        var result=new List<(string,Rect)>();
        foreach(var card in providerCards.Children.OfType<Border>())
        {
            if(card.Tag is not string id||!states.TryGetValue(id,out var state)||state.Status!=AiUsageStatus.Ready||
                state.Updated==null||!state.Provider.Capabilities.HasFlag(AiUsageCapability.QuotaWindows)||
                !state.Windows.Any(window=>window.RemainingPercent is >=0 and <=100)||card.ActualWidth<=0||card.ActualHeight<=0)continue;
            try
            {
                var bounds=card.TransformToAncestor(ancestor).TransformBounds(new Rect(new Point(),card.RenderSize));
                if(bounds.IntersectsWith(viewport))result.Add((id,bounds));
            }
            catch(InvalidOperationException){}
        }
        return result.ToArray();
    }

    internal UsagePage(LiveData data,bool sectionFirst=false)
    {
        source = data;
        this.sectionFirst=sectionFirst;
        if(sectionFirst){BuildProviderView();return;}
        Margin = new(8);
        var title = Oled.Label("Codex", "LinearTitle");
        SetDock(title,Dock.Top);
        Children.Add(title);
        status.Margin = new(0,8,0,0);
        status.TextWrapping = TextWrapping.Wrap;
        SetDock(status,Dock.Bottom);
        Children.Add(status);

        var portrait = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var pet = new PetView(data.Pets,80) { HorizontalAlignment = HorizontalAlignment.Center };
        portrait.Children.Add(pet);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = 104;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.Margin = new(0,8,0,0);
        name.FontWeight = FontWeights.SemiBold;
        portrait.Children.Add(name);
        var change = new Button
        {
            Width = 112, Margin = new(0,8,12,0), Content = portrait, Padding = new(0),
            BorderThickness = new(0),
            ToolTip = Ui.Pick("Нажмите, чтобы питомец подпрыгнул","Click to make your pet jump")
        };
        change.SetResourceReference(Control.BackgroundProperty, "LinearSurface");
        change.Click += async (_,_) =>
        {
            if (data.Pets.Current.Jump is { Length: > 0 }) pet.Jump();
            else await data.Pets.Load(true);
        };
        SetDock(change,Dock.Left);
        Children.Add(change);
        rows.VerticalAlignment = VerticalAlignment.Top;
        rows.Margin = new(0,4,0,0);
        Children.Add(Oled.Scroll(rows));
        IsVisibleChanged += (_,_) => source.SetLimitsVisible(IsVisible);
        Loaded += (_,_) =>
        {
            source.LimitsChanged += Render;
            source.Pets.Changed += Rename;
            Rename();
            Render();
        };
        Unloaded += (_,_) => { source.LimitsChanged -= Render; source.Pets.Changed -= Rename; };
    }

    void BuildProviderView()
    {
        System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);
        Parallel.ApplyHeader(Resources);
        Margin=new(0,0,0,0);
        var heading=new DockPanel{Margin=new(0,0,0,4)};
        heading.Children.Add(Parallel.Text(Ui.Pick("Остаток лимитов","Remaining allowance"),10.5,Parallel.Muted));
        watchStatus=Parallel.Text("",10.5,Parallel.Muted);watchStatus.Tag="codex-watch-status";watchStatus.TextWrapping=TextWrapping.Wrap;watchStatus.Margin=new(0,0,0,3);
        providerHeader.Children.Add(heading);providerHeader.Children.Add(watchStatus);SetDock(providerHeader,Dock.Top);Children.Add(providerHeader);
        RefreshWatch();
        rows.Children.Add(providerCards);providerScroll=Oled.Scroll(rows);Children.Add(providerScroll);
        providerCards.SizeChanged+=(_,_)=>AmbientGeometryChanged?.Invoke();
        providerScroll.ScrollChanged+=(_,e)=>{if(e.VerticalChange!=0||e.ViewportHeightChange!=0)AmbientGeometryChanged?.Invoke();};
        SizeChanged+=(_,e)=>{if(e.WidthChanged)FitProviderColumns(e.NewSize.Width);};
        IsVisibleChanged+=(_,_)=>{if(IsLoaded)SetProviderPresentation(IsVisible);};
        Loaded+=(_,_)=>SetProviderPresentation(IsVisible);
        Unloaded+=(_,_)=>SetProviderPresentation(false);
        RefreshProvider();
    }

    // The capsule often keeps this view loaded while its panel is hidden.
    // Shared provider collection still owns the latest data. Only an actually
    // visible presentation subscribes/rebuilds; reopening paints once from
    // the authoritative snapshot, not any captured intermediate update.
    Action? providerRefresh,watchRefresh,resetRefresh;
    readonly List<(TextBlock Text,DateTimeOffset At,DateTime? Updated,bool Ready,bool Trusted)> resetLabels=[];
    TextBlock? watchStatus;
    long providerPresentationVersion;
    void SetProviderPresentation(bool show)
    {
        if(show==(providerRefresh!=null))return;
        long version=++providerPresentationVersion;
        if(!show)
        {
            var retired=providerRefresh;var retiredWatch=watchRefresh;
            var retiredReset=resetRefresh;
            providerRefresh=null;watchRefresh=null;resetRefresh=null;
            if(retiredReset!=null)source.Changed-=retiredReset;
            if(retired!=null)source.AiUsageChanged-=retired;
            if(retiredWatch!=null)source.CodexWatchChanged-=retiredWatch;
            source.SetAiUsageVisible(AiUsageProviders.Codex,false);
            return;
        }
        Action refresh=()=>{if(version==providerPresentationVersion&&providerRefresh!=null)RefreshProvider();};
        providerRefresh=refresh;
        // Demand can publish synchronously. Read the resulting authoritative
        // latest state once, after admission, rather than painting twice.
        source.SetAiUsageVisible(AiUsageProviders.Codex,true);
        if(!ReferenceEquals(providerRefresh,refresh))return;
        source.AiUsageChanged+=refresh;
        Action statusRefresh=()=>{if(version==providerPresentationVersion&&watchRefresh!=null)RefreshWatch();};
        watchRefresh=statusRefresh;source.CodexWatchChanged+=statusRefresh;
        Action resetTick=()=>{if(version==providerPresentationVersion&&resetRefresh!=null)RefreshResetEstimates(DateTimeOffset.Now);};
        resetRefresh=resetTick;source.Changed+=resetTick;
        RefreshWatch();refresh();
    }

    void RefreshWatch()
    {
        if(watchStatus==null)return;
        var snapshot=source.CodexWatch;
        var old=watchStatus.Visibility;string oldText=watchStatus.Text;
        watchStatus.Visibility=snapshot.Enabled&&snapshot.State is (CodexRecoveryState.Blocked or CodexRecoveryState.Unavailable)?Visibility.Visible:Visibility.Collapsed;
        watchStatus.Text=snapshot.State switch
        {
            CodexRecoveryState.Waiting=>Ui.Pick("Проверка обычной квоты.","Checking ordinary usage."),
            CodexRecoveryState.Unavailable=>Ui.Pick("Подтверждение обычной квоты недоступно.","Ordinary usage confirmation unavailable."),
            CodexRecoveryState.Blocked=>Ui.Pick("Обычная квота заблокирована. Ждём восстановления.","Ordinary usage blocked. Waiting for recovery."),
            CodexRecoveryState.Allowed=>Ui.Pick("Сервер подтвердил доступность обычной квоты.","Server reports ordinary usage allowed."),
            _=>""
        };
        // Hidden usage pages do not repaint or resize on watch publications.
        if(providerRefresh!=null&&(old!=watchStatus.Visibility||oldText!=watchStatus.Text))SectionHeightChanged?.Invoke();
    }

    void RefreshProvider()
    {
        foreach(var snapshot in source.AiUsage)states[snapshot.Provider.Id]=snapshot;
        RebuildProviders();
    }
    void FitProviderColumns(double width)
    {
        int count=width>=640?4:width>=278?2:1;
        int rows=(providerCards.Children.Count+count-1)/count;
        if(providerColumns==count&&providerCards.RowDefinitions.Count==rows)return;
        providerColumns=count;providerCards.ColumnDefinitions.Clear();providerCards.RowDefinitions.Clear();
        for(int i=0;i<count;i++)providerCards.ColumnDefinitions.Add(new ColumnDefinition());
        for(int i=0;i<rows;i++)providerCards.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        for(int i=0;i<providerCards.Children.Count;i++)
        {
            Grid.SetRow(providerCards.Children[i],i/count);Grid.SetColumn(providerCards.Children[i],i%count);
            if(providerCards.Children[i] is Border card)
            {card.Padding=new(i%count==0?0:10,2,10,6);card.BorderThickness=new(0,0,i%count==count-1?0:1,0);}
        }
        // A quota group mounted while the window has no width can be measured
        // as a one-column placeholder. Refresh the actual grid/scroll extent
        // once columns change, so the watch header never hides quota values.
        providerCards.InvalidateMeasure();this.rows.InvalidateMeasure();
    }
    internal double HeightAt(double width)
    {
        double room=Math.Max(1,width-Margin.Left-Margin.Right);FitProviderColumns(room);
        var size=new Size(room,double.PositiveInfinity);providerHeader.Measure(size);rows.Measure(size);
        return Margin.Top+Margin.Bottom+providerHeader.DesiredSize.Height+rows.DesiredSize.Height;
    }
    // Fixtures and the native collector share the same rendering entrypoint. A
    // partial update changes only the matching provider, never fabricates others.
    internal void RenderProvider(AiUsageProviderState value)
    {
        if(!sectionFirst)return;
        states[value.Provider.Id]=value;RebuildProviders();
    }
    void RebuildProviders()
    {
        providerCards.Children.Clear();resetLabels.Clear();
        foreach(var value in states.Values)
        {
            var card=ProviderColumn(value);card.SizeChanged+=(_,_)=>AmbientGeometryChanged?.Invoke();
            providerCards.Children.Add(card);
        }
        providerColumns=0;
        FitProviderColumns(ActualWidth);RefreshResetEstimates(DateTimeOffset.Now);
        SectionHeightChanged?.Invoke();AmbientGeometryChanged?.Invoke();
    }
    FrameworkElement ProviderColumn(AiUsageProviderState value)
    {
        var panel=new StackPanel();
        var header=new DockPanel{Margin=new(0,0,0,8)};
        var rail=new Border{Width=2,Height=14,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Background=Parallel.Provider(value.Provider.Id)};
        SetDock(rail,Dock.Left);header.Children.Add(rail);
        var title=Parallel.Text(value.Provider.DisplayName,15,Parallel.Ink,true);
        title.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(title);panel.Children.Add(header);
        if(value.Provider.Capabilities.HasFlag(AiUsageCapability.QuotaWindows)&&value.Windows.Count>0)
        {
            var quotas=new UniformGrid{Columns=2};
            // The canonical Codex horizons occupy fixed lanes even when a
            // collector reports only one. Unknown is not 0%, and has no reset
            // or colored gauge. Preserve any other real windows after the pair.
            var entries=value.Windows;
            if(value.Provider.Id==AiUsageProviders.Codex)
            {
                foreach(int horizon in new[]{300,10080})
                {
                    var entry=entries.FirstOrDefault(e=>e.DurationMinutes==horizon);
                    quotas.Children.Add(QuotaRow(value,horizon,entry?.RemainingPercent,entry?.Reset,entry?.ResetEstimateTrusted==true));
                }
                entries=entries.Where(e=>e.DurationMinutes is not (300 or 10080)).ToArray();
            }
            foreach(var entry in entries)quotas.Children.Add(QuotaRow(value,entry.DurationMinutes,entry.RemainingPercent,entry.Reset,entry.ResetEstimateTrusted));
            panel.Children.Add(quotas);
            panel.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,6,0,5)});
            string updated=value.Updated is { } time?Ui.Pick("Обновлено ","Updated ")+time.ToString("HH:mm:ss"):"";
            var timestamp=Parallel.Text(updated,10,Parallel.Muted);timestamp.ToolTip=updated;panel.Children.Add(timestamp);
            if(value.Status==AiUsageStatus.Unavailable)
            {
                var stale=Parallel.Text(Ui.Pick("Данные устарели","Data is stale"),10,Parallel.Warning);stale.TextWrapping=TextWrapping.Wrap;panel.Children.Add(stale);
            }
        }
        else
        {
            string message=value.Status switch
            {
                AiUsageStatus.NotConfigured=>Ui.Pick("Интеграция планируется","Integration planned"),
                AiUsageStatus.NotInstalled=>Ui.Pick("Установите Codex CLI","Install Codex CLI"),
                AiUsageStatus.Detecting=>Ui.Pick("Проверка…","Checking…"),
                AiUsageStatus.Loading=>Ui.Pick("Получаем лимиты…","Checking limits…"),
                AiUsageStatus.Unavailable=>Ui.Pick("Проверьте вход в CLI","Check CLI sign-in"),
                _=>Ui.Pick("Нет данных","No data")
            };
            var empty=Parallel.Text(message,11,Parallel.Muted);
            empty.TextWrapping=TextWrapping.Wrap;empty.TextTrimming=TextTrimming.None;
            empty.ToolTip=value.Status==AiUsageStatus.NotConfigured
                ?Ui.Pick("Источник пока не поддерживается. Данные не собираются.","Source not supported yet. No data is collected."):message;
            panel.Children.Add(empty);
        }
        var card=new Border{Tag=value.Provider.Id,Child=panel,Padding=new(10,2,10,2),
            BorderBrush=Parallel.Hairline,BorderThickness=new(0,0,1,0)};
        return card;
    }
    FrameworkElement QuotaRow(AiUsageProviderState value,int? minutes,int? remaining,DateTimeOffset? reset,bool trusted)
    {
        string provider=value.Provider.DisplayName,id=value.Provider.Id;
        var info=new StackPanel{Margin=new(0,0,6,0)};
        string duration=minutes switch{10080=>Ui.Pick("Неделя","Weekly"),int m when m%60==0=>m/60+Ui.Pick(" ч","-hour"),int m=>m+Ui.Pick(" мин"," min"),_=>provider};
        var label=Parallel.Text(duration,10.5,Parallel.Muted);label.ToolTip=duration;info.Children.Add(label);
        var ink=remaining==null?Parallel.Subtle:remaining<=15?Parallel.Warning:Parallel.Ink;
        var percent=Parallel.Text(remaining is int actual?$"{actual}%":"—",21,ink,true);info.Children.Add(percent);
        if(remaining is null)
        {
            var empty=new Border{Tag="quota-missing-window",Child=info,ToolTip=duration+" · "+Ui.Pick("Нет данных","No data")};
            System.Windows.Automation.AutomationProperties.SetName(empty,empty.ToolTip.ToString());
            return empty;
        }
        int known=remaining.Value;
        var gauge=new Grid{Height=4,Margin=new(0,3,0,3)};
        gauge.ColumnDefinitions.Add(new ColumnDefinition{Width=new(Math.Clamp(known,0,100),GridUnitType.Star)});
        gauge.ColumnDefinitions.Add(new ColumnDefinition{Width=new(100-Math.Clamp(known,0,100),GridUnitType.Star)});
        var track=new Border{CornerRadius=new(2),Background=Parallel.Track};Grid.SetColumnSpan(track,2);gauge.Children.Add(track);
        if(known>0)gauge.Children.Add(new Border{CornerRadius=new(2),Background=remaining<=15?Parallel.Warning:Parallel.Provider(id)});
        info.Children.Add(gauge);
        if(reset is { } at)
        {
            var timer=Parallel.Text("",10,Parallel.Muted);timer.Tag="quota-reset-estimate";
            timer.ToolTip=Ui.Pick("Расчётное время сброса этого периода, не подтверждение восстановления квоты.",
                "Estimated reset for this window, not confirmation of quota recovery.")+" "+at.ToLocalTime().ToString("dd.MM · HH:mm");
            System.Windows.Automation.AutomationProperties.SetName(timer,(string)timer.ToolTip);
            resetLabels.Add((timer,at,value.Updated,value.Status==AiUsageStatus.Ready,id==AiUsageProviders.Codex&&trusted&&known is >=0 and <=100));
            info.Children.Add(timer);
        }
        var card=new Border{Tag="quota-window",Child=info,ToolTip=duration+" · "+remaining+"%"+(reset is { } when?" · "+when.ToLocalTime().ToString("dd.MM HH:mm"):"")};
        System.Windows.Automation.AutomationProperties.SetName(card,card.ToolTip.ToString());
        return card;
    }

    internal void RefreshResetEstimates(DateTimeOffset now)
    {
        foreach(var (timer,at,updated,ready,trusted) in resetLabels)
        {
            bool near=CodexLimits.ResetImminent(at,trusted,updated,ready,now);
            string relative=CodexLimits.Countdown(at,now);
            string text=relative.Length>0?"≈ "+relative:"—";
            if(timer.Text!=text)timer.Text=text;
            string tag=near?"quota-reset-imminent":"quota-reset-estimate";
            if(!Equals(timer.Tag,tag))timer.Tag=tag;
            var ink=near?Parallel.Codex:Parallel.Muted;if(timer.Foreground!=ink)timer.Foreground=ink;
        }
    }

    void Rename() => name.Text = source.Pets.Current.Name;

    void Render() => RenderLimits(source.Limits,source.Updated,source.LimitsFailed);

    internal void RenderLimits(CodexLimits.Window[] limits, DateTime? updated, bool failed)
    {
        if(sectionFirst){RenderProvider(AiUsageProviders.CodexSnapshot(true,limits,updated,failed));return;}
        rows.Children.Clear();
        foreach (var entry in limits)
        {
            string title = entry.Minutes switch
            {
                10080 => Ui.Pick("Неделя","Weekly"),
                int m when m % 60 == 0 => m / 60 + Ui.Pick(" ч"," h"),
                int m => m + Ui.Pick(" мин"," min"),
                _ => "Codex"
            };
            var info = new StackPanel();
            var line = new DockPanel();
            var percent = Oled.Label($"{entry.Remaining}%", "LinearValue");
            SetDock(percent, Dock.Right);
            line.Children.Add(percent);
            var label = Oled.Label(title + Ui.Pick(" · осталось", " · remaining"), "LinearCaption");
            label.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(label);
            info.Children.Add(line);
            var gauge = new Grid { Height = 5, Margin = new(0,4,0,4) };
            gauge.ColumnDefinitions.Add(new ColumnDefinition { Width = new(Math.Clamp(entry.Remaining,0,100),GridUnitType.Star) });
            gauge.ColumnDefinitions.Add(new ColumnDefinition { Width = new(100-Math.Clamp(entry.Remaining,0,100),GridUnitType.Star) });
            var rail = new Border { CornerRadius = new(2.5) };
            rail.SetResourceReference(Border.BackgroundProperty, "LinearBorder");
            Grid.SetColumnSpan(rail,2);
            gauge.Children.Add(rail);
            if (entry.Remaining > 0) {
                var bar = new Border { CornerRadius = new(2.5) };
                if (entry.Remaining <= 15) bar.Background = Oled.BrushFrom("#F1AD72");
                else bar.SetResourceReference(Border.BackgroundProperty, entry.Minutes == 10080 ? "LinearRam" : "Accent");
                gauge.Children.Add(bar);
            }
            info.Children.Add(gauge);
            if (entry.Reset is { } reset)
                info.Children.Add(Oled.Label(Ui.Pick("Сброс ", "Resets ") + reset.ToString("dd.MM · HH:mm"), "LinearCaption"));
            var row = new Border { BorderThickness = new(0,0,0,1), Padding = new(0,4,0,8), Child = info };
            row.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            rows.Children.Add(row);
        }
        status.Text = failed ? Ui.Pick("Проверьте вход в Codex CLI. Повторим через минуту.", "Check Codex CLI sign-in. Retrying in a minute.")
            : updated is { } at ? Ui.Pick("Обновлено ", "Updated ") + at.ToString("HH:mm:ss")
            : Ui.Pick("Получаем лимиты…", "Checking limits…");
        if (limits.Length == 0)
        {
            var empty = Oled.Text(status.Text,14);
            rows.Children.Add(empty);
            status.Text = "";
        }
    }
}
