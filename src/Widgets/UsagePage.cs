using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Linq;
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
    readonly UniformGrid quotaCards=new() { Columns=1 };
    string selectedProvider=AiUsageProviders.Codex;
    internal event Action? SectionHeightChanged;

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
        System.Windows.Documents.TextElement.SetFontFamily(this,Instrument.Font);Margin=new(8);
        var title=Oled.Label(Ui.Pick("Использование ИИ","AI Usage"),"LinearTitle");
        title.Margin=new(0,0,0,4);providerHeader.Children.Add(title);
        var selectors=new WrapPanel { Margin=new(0,0,0,3) };
        foreach(var provider in source.AiUsage.Select(s=>s.Provider))
        {
            var button=new Button { Content=provider.DisplayName,Tag=provider.Id,Height=24,MinHeight=0,Padding=new(8,0,8,0),Margin=new(0,0,4,4),FontSize=11.5 };
            System.Windows.Automation.AutomationProperties.SetName(button,provider.DisplayName);
            button.Click+=(_,_)=>
            {
                if(selectedProvider==provider.Id)return;
                if(IsLoaded&&IsVisible)source.SetAiUsageVisible(selectedProvider,false);
                selectedProvider=provider.Id;
                if(IsLoaded&&IsVisible)source.SetAiUsageVisible(selectedProvider,true);
                RefreshProvider();
            };
            selectors.Children.Add(button);
        }
        providerHeader.Children.Add(selectors);SetDock(providerHeader,Dock.Top);Children.Add(providerHeader);
        status.Margin=new(0,5,0,0);status.FontSize=11;status.TextWrapping=TextWrapping.Wrap;SetDock(status,Dock.Bottom);Children.Add(status);
        rows.Margin=new(0);Children.Add(Oled.Scroll(rows));
        SizeChanged+=(_,e)=>{if(e.WidthChanged)FitQuotaColumns(e.NewSize.Width);};
        IsVisibleChanged+=(_,_)=>{if(IsLoaded)source.SetAiUsageVisible(selectedProvider,IsVisible);};
        Loaded+=(_,_)=>{source.AiUsageChanged-=RefreshProvider;source.AiUsageChanged+=RefreshProvider;source.SetAiUsageVisible(selectedProvider,IsVisible);RefreshProvider();};
        Unloaded+=(_,_)=>{source.AiUsageChanged-=RefreshProvider;source.SetAiUsageVisible(selectedProvider,false);};
        RefreshProvider();
    }

    void RefreshProvider()
    {
        var snapshot=source.AiUsage.FirstOrDefault(p=>p.Provider.Id==selectedProvider);
        if(snapshot!=null)RenderProvider(snapshot);
    }
    void FitQuotaColumns(double width)=>quotaCards.Columns=width>=460&&quotaCards.Children.Count>1?2:1;
    internal double HeightAt(double width)
    {
        double room=Math.Max(1,width-Margin.Left-Margin.Right);FitQuotaColumns(room);
        var size=new Size(room,double.PositiveInfinity);providerHeader.Measure(size);rows.Measure(size);status.Measure(size);
        return Margin.Top+Margin.Bottom+providerHeader.DesiredSize.Height+rows.DesiredSize.Height+status.DesiredSize.Height;
    }
    internal void RenderProvider(AiUsageProviderState value)
    {
        if(!sectionFirst)return;
        foreach(var tab in ((WrapPanel)providerHeader.Children[1]).Children.OfType<Button>())
        {
            bool selected=Equals(tab.Tag,value.Provider.Id);
            tab.SetResourceReference(Control.ForegroundProperty,selected?"LinearText":"LinearMuted");
            tab.SetResourceReference(Control.BackgroundProperty,selected?"LinearPressed":"LinearSurface");
            System.Windows.Automation.AutomationProperties.SetItemStatus(tab,selected?Ui.Pick("Выбрано","Selected"):"");
        }
        rows.Children.Clear();quotaCards.Children.Clear();status.Text="";
        if(value.Provider.Capabilities.HasFlag(AiUsageCapability.QuotaWindows)&&value.Windows.Count>0)
        {
            foreach(var entry in value.Windows)
                quotaCards.Children.Add(QuotaRow(value.Provider.DisplayName,entry.DurationMinutes,entry.RemainingPercent,entry.Reset));
            FitQuotaColumns(ActualWidth);rows.Children.Add(quotaCards);
            if(value.Updated is { } time)status.Text=Ui.Pick("Обновлено ","Updated ")+time.ToString("HH:mm:ss");
            if(value.Status==AiUsageStatus.Unavailable)status.Text=Ui.Pick("Данные устарели. Проверьте подключение. ","Data is stale. Check connection. ")+status.Text;
        }
        else
        {
            string message=value.Status switch
            {
                AiUsageStatus.NotConfigured=>Ui.Pick("Поддержка ещё не подключена. Данные не собираются.","Integration is not configured. No data is collected."),
                AiUsageStatus.NotInstalled=>Ui.Pick("Codex CLI не найден. Установите его для получения лимитов.","Codex CLI not found. Install it to display limits."),
                AiUsageStatus.Detecting=>Ui.Pick("Проверяем доступность провайдера…","Checking provider availability…"),
                AiUsageStatus.Loading=>Ui.Pick("Получаем лимиты…","Checking limits…"),
                AiUsageStatus.Unavailable=>Ui.Pick("Не удалось получить лимиты. Проверьте вход в CLI.","Could not read limits. Check CLI sign-in."),
                _=>Ui.Pick("Нет показателей лимитов.","No limit data available.")
            };
            var empty=Oled.Text(message,13);empty.TextWrapping=TextWrapping.Wrap;empty.Margin=new(0,6,0,4);rows.Children.Add(empty);
        }
        status.Visibility=status.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        SectionHeightChanged?.Invoke();
    }
    FrameworkElement QuotaRow(string provider,int? minutes,int remaining,DateTimeOffset? reset)
    {
        var info=new StackPanel();var line=new DockPanel();
        var percent=Oled.Label($"{remaining}%","LinearValue");percent.FontSize=18;percent.FontWeight=FontWeights.SemiBold;
        SetDock(percent,Dock.Right);line.Children.Add(percent);
        string duration=minutes switch{10080=>Ui.Pick("Неделя","Weekly"),int m when m%60==0=>m/60+Ui.Pick(" ч"," h"),int m=>m+Ui.Pick(" мин"," min"),_=>provider};
        var label=Oled.Text(duration+Ui.Pick(" · осталось"," · remaining"),11);label.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        label.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(label);info.Children.Add(line);
        var gauge=new Grid{Height=4,Margin=new(0,6,0,5)};
        gauge.ColumnDefinitions.Add(new ColumnDefinition{Width=new(Math.Clamp(remaining,0,100),GridUnitType.Star)});
        gauge.ColumnDefinitions.Add(new ColumnDefinition{Width=new(100-Math.Clamp(remaining,0,100),GridUnitType.Star)});
        var rail=new Border{CornerRadius=new(2)};rail.SetResourceReference(Border.BackgroundProperty,"LinearBorder");Grid.SetColumnSpan(rail,2);gauge.Children.Add(rail);
        if(remaining>0){var bar=new Border{CornerRadius=new(2)};bar.Background=remaining<=15?Oled.BrushFrom("#F1AD72"):Oled.BrushFrom("#B9A2F0");gauge.Children.Add(bar);}
        info.Children.Add(gauge);
        if(reset is { } at)info.Children.Add(Oled.Label(Ui.Pick("Сброс ","Resets ")+at.ToLocalTime().ToString("dd.MM · HH:mm"),"LinearCaption"));
        var card=new Border{Tag="quota-window",Padding=new(8,4,8,6),Margin=new(0,0,4,4),BorderThickness=new(0,0,0,1),Child=info};
        card.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");return card;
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
