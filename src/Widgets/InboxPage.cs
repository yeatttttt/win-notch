using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class InboxPage : DockPanel
{
    readonly NotificationInbox inbox;
    readonly bool sectionFirst;
    readonly StackPanel items = new();
    readonly TextBlock status = Oled.Label("", "LinearCaption");
    readonly Button connect = new() { Content = Ui.Pick("Подключить Windows", "Connect Windows"), Margin = new(0,2,6,0), MinHeight=24 };
    readonly Button settings = new() { Content = Ui.Pick("Настройки Windows ↗", "Windows settings ↗"), Margin = new(0,2,0,0), MinHeight=24 };

    readonly WrapPanel permissionActions = new() { HorizontalAlignment=HorizontalAlignment.Right };
    readonly Grid panes = new();
    readonly DockPanel feed = new();
    readonly StackPanel details = new();
    readonly ScrollViewer detailScroll;
    readonly Border divider = new() { Background=Parallel.Hairline, IsHitTestVisible=false };
    readonly ListBox eventList = new() { Background=Brushes.Transparent, BorderThickness=new(0), Padding=new(0), SelectionMode=SelectionMode.Single };
    readonly TextBlock feedTitle = Parallel.Text("",15);
    readonly TextBlock feedCount = Parallel.Text("",10.5,Parallel.Muted);
    readonly StackPanel empty = new() { VerticalAlignment=VerticalAlignment.Center };
    readonly Border permissionRail = new() { Background=Parallel.Warning, Width=2, Height=14, CornerRadius=new(1), VerticalAlignment=VerticalAlignment.Center, Margin=new(0,0,7,0) };
    NotificationInbox.Entry[] displayed = [];
    NotificationInbox.Entry? selected;
    DateTimeOffset snapshotTime;
    bool rebuilding, stacked, arrangementReady, feedOnly, permissionSupported=true;
    TextBlock? detailTime;
    readonly DispatcherTimer ageTimer=new() { Interval=TimeSpan.FromMinutes(1) };
    internal NotificationInbox.Entry? SelectedEntry => selected;
    internal bool HasDetailBody=>!string.IsNullOrWhiteSpace(selected?.Body);
    internal bool HasVisibleDetail=>selected!=null&&(permissionSupported||HasDetailBody);
    internal event Action? SectionHeightChanged;
    int lastSizeState;
    void CheckSectionSize(){int state=HasDetailBody?2:HasVisibleDetail?1:0;if(state==lastSizeState)return;lastSizeState=state;SectionHeightChanged?.Invoke();}

    internal InboxPage(NotificationInbox inbox,bool sectionFirst=false)
    {
        this.inbox = inbox;
        this.sectionFirst=sectionFirst;
        detailScroll=Oled.Scroll(details);
        connect.Click += async (_,_) =>
        {
            connect.IsEnabled = false;
            try { await inbox.Start(true); }
            finally { connect.IsEnabled = true; }
        };
        settings.Click += async (_,_) =>
        {
            try
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")))
                    status.Text = Ui.Pick("Не удалось открыть настройки Windows.", "Could not open Windows settings.");
            }
            catch (Exception ex) { Trace.TraceWarning(ex.Message); status.Text = Ui.Pick("Не удалось открыть настройки Windows.", "Could not open Windows settings."); }
        };

        if(sectionFirst) BuildParallel();
        else BuildLegacy();
        ageTimer.Tick += (_,_) => { if(IsVisible) { snapshotTime=DateTimeOffset.Now; UpdateAges(); } };
        Loaded += (_,_) => { inbox.Changed -= Render; inbox.Changed += Render; Render(); if(sectionFirst)ageTimer.Start(); };
        Unloaded += (_,_) => { inbox.Changed -= Render; ageTimer.Stop(); };
    }

    void BuildLegacy()
    {
        Margin = new(8,5,8,4);
        var controls = new StackPanel();
        SetDock(controls, Dock.Top); Children.Add(controls);
        status.Margin = new(0,0,0,2);
        status.TextWrapping = TextWrapping.Wrap;
        controls.Children.Add(status);
        var actions = new WrapPanel();
        actions.Children.Add(connect);
        var test = new Button { Content = Ui.Pick("Тест WinNotch", "Test WinNotch"), Margin = new(0,2,6,0), MinHeight=24 };
        test.Click += (_,_) => inbox.Add(Ui.Pick("Лента WinNotch работает", "WinNotch feed is working"));
        actions.Children.Add(test); actions.Children.Add(settings);
        controls.Children.Add(actions);
        var rule = new Border { Height=1, Margin=new(0,5,0,2) };
        rule.SetResourceReference(Border.BackgroundProperty,"LinearBorder");
        controls.Children.Add(rule);
        Children.Add(Oled.Scroll(items));
    }

    void BuildParallel()
    {
        Parallel.ApplyHeader(Resources);
        Margin = new(0,4,0,0);
        // Keep permission information compact and honest. Connection and opening
        // Windows settings still require an explicit user click.
        var controls=new StackPanel();
        SetDock(controls,Dock.Top); Children.Add(controls);
        var permission=new DockPanel { Margin=new(0,0,0,6) };
        SetDock(permissionRail,Dock.Left);permission.Children.Add(permissionRail);
        status.FontFamily=Parallel.Font; status.FontSize=10.5;status.Foreground=Parallel.Muted;
        status.TextWrapping=TextWrapping.Wrap;status.VerticalAlignment=VerticalAlignment.Center;
        var actions=permissionActions;
        foreach(var button in new[]{connect,settings})
        {
            button.FontFamily=Parallel.Font;button.FontSize=10.5;button.Padding=new(6,1,6,1);button.MinHeight=24;
            button.Margin=new(4,0,0,0);
            AutomationProperties.SetName(button,button.Content.ToString());
            actions.Children.Add(button);
        }
        SetDock(actions,Dock.Right);permission.Children.Add(actions);permission.Children.Add(status);
        controls.Children.Add(permission);

        eventList.ItemContainerStyle=EventRowStyle();
        eventList.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(eventList,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(eventList,ScrollBarVisibility.Auto);
        AutomationProperties.SetName(eventList,Ui.Pick("Лента уведомлений","Notification feed"));
        var heading=new DockPanel{Margin=new(0,0,0,6)};
        feedCount.VerticalAlignment=VerticalAlignment.Center;feedCount.Margin=new(8,0,0,0);
        SetDock(feedCount,Dock.Right);heading.Children.Add(feedCount);heading.Children.Add(feedTitle);
        SetDock(heading,Dock.Top);feed.Children.Add(heading);feed.Children.Add(eventList);
        detailScroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        panes.Children.Add(detailScroll);panes.Children.Add(divider);panes.Children.Add(feed);
        panes.SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit(e.NewSize.Width);};
        var emptyTitle=Parallel.Text(Ui.Pick("Нет уведомлений","No events"),14,Parallel.Ink,true);
        empty.Children.Add(emptyTitle);
        var hint=Parallel.Text(Ui.Pick("Здесь появятся события таймера, устройств и утилит.","Timer, device and utility events appear here."),11,Parallel.Muted);
        hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new(0,6,0,0);empty.Children.Add(hint);
        var surface=new Grid();surface.Children.Add(panes);surface.Children.Add(empty);
        Children.Add(surface);
        eventList.SelectionChanged+=(_,_) =>
        {
            if(rebuilding)return;
            selected=(eventList.SelectedItem as ListBoxItem)?.Tag as NotificationInbox.Entry;
            RenderDetails();CheckSectionSize();
        };
        Fit(572);
    }

    static Style EventRowStyle()
    {
        var row=new Style(typeof(ListBoxItem));
        row.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,4,8,4)));
        row.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        row.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.Transparent));
        row.Setters.Add(new Setter(Control.BorderBrushProperty,Brushes.Transparent));
        row.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(1)));
        row.Setters.Add(new Setter(FrameworkElement.MinHeightProperty,34d));
        row.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(0,0,0,2)));
        var template=new ControlTemplate(typeof(ListBoxItem));
        var face=new FrameworkElementFactory(typeof(Border));
        face.Name="Face";face.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        face.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        face.SetValue(Border.BorderBrushProperty,new TemplateBindingExtension(Control.BorderBrushProperty));
        face.SetValue(Border.BorderThicknessProperty,new TemplateBindingExtension(Control.BorderThicknessProperty));
        face.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        face.AppendChild(presenter);template.VisualTree=face;
        void trigger(DependencyProperty property,Brush brush)
        {
            var t=new Trigger{Property=property,Value=true};t.Setters.Add(new Setter(Border.BackgroundProperty,brush,"Face"));template.Triggers.Add(t);
        }
        trigger(UIElement.IsMouseOverProperty,Parallel.Fill);
        trigger(ListBoxItem.IsSelectedProperty,Parallel.Selected);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusWithinProperty,Value=true};
        focus.Setters.Add(new Setter(Border.BorderBrushProperty,Parallel.Muted,"Face"));template.Triggers.Add(focus);
        row.Setters.Add(new Setter(Control.TemplateProperty,template));
        return row;
    }

    void Fit(double width)
    {
        bool narrow=width<430, single=!permissionSupported&&string.IsNullOrWhiteSpace(selected?.Body);
        if(arrangementReady&&narrow==stacked&&single==feedOnly)return;
        stacked=narrow;feedOnly=single;arrangementReady=true;
        SetDock(permissionActions,narrow?Dock.Bottom:Dock.Right);
        permissionActions.HorizontalAlignment=narrow?HorizontalAlignment.Left:HorizontalAlignment.Right;
        permissionActions.Margin=narrow?new(0,3,0,0):new(0);
        panes.RowDefinitions.Clear();panes.ColumnDefinitions.Clear();
        detailScroll.Visibility=single?Visibility.Collapsed:Visibility.Visible;
        divider.Visibility=single?Visibility.Collapsed:Visibility.Visible;
        if(single)
        {
            panes.RowDefinitions.Add(new RowDefinition());panes.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetRow(feed,0);Grid.SetColumn(feed,0);feed.Margin=new(0,0,0,0);
        }
        else if(narrow)
        {
            panes.ColumnDefinitions.Add(new ColumnDefinition());
            panes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            panes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
            panes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1.35,GridUnitType.Star)});
            Grid.SetColumn(detailScroll,0);Grid.SetColumn(divider,0);Grid.SetColumn(feed,0);
            Grid.SetRow(detailScroll,0);Grid.SetRow(divider,1);Grid.SetRow(feed,2);
            detailScroll.Margin=new(0,0,0,6);feed.Margin=new(0,6,0,0);
        }
        else
        {
            panes.RowDefinitions.Add(new RowDefinition());
            panes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.15,GridUnitType.Star)});
            panes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            panes.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetRow(detailScroll,0);Grid.SetRow(divider,0);Grid.SetRow(feed,0);
            Grid.SetColumn(detailScroll,0);Grid.SetColumn(divider,1);Grid.SetColumn(feed,2);
            detailScroll.Margin=new(0,0,14,0);feed.Margin=new(14,0,0,0);
        }
    }

    // One projection feeds both the production inbox and safe synthetic WPF
    // fixtures, without granting permissions or adding fabricated event data.
    internal void RenderSnapshot(IEnumerable<NotificationInbox.Entry> entries,bool supported,bool connected,string platformStatus,DateTimeOffset now)
    {
        if(!sectionFirst)return;
        snapshotTime=now;permissionSupported=supported;
        status.Text=!supported?Ui.Pick("Уведомления Windows недоступны · события WinNotch доступны","Windows notifications unavailable · local events remain"):
            connected?Ui.Pick("Windows + WinNotch","Windows + WinNotch"):!string.IsNullOrWhiteSpace(platformStatus)?platformStatus:Ui.Pick("Только события WinNotch","WinNotch alerts only");
        status.ToolTip=platformStatus;status.Foreground=connected?Parallel.Positive:!supported?Parallel.Warning:Parallel.Muted;
        permissionRail.Visibility=connected?Visibility.Collapsed:Visibility.Visible;
        connect.Visibility=supported&&!connected?Visibility.Visible:Visibility.Collapsed;
        settings.Visibility=supported?Visibility.Visible:Visibility.Collapsed;

        var next=entries.OrderByDescending(e=>e.Time).Take(100).ToArray();
        feedTitle.Text=connected?Ui.Pick("Уведомления","Notifications"):Ui.Pick("События WinNotch","WinNotch events");
        int today=next.Count(e=>e.Time.LocalDateTime.Date==now.LocalDateTime.Date);
        feedCount.Text=Ui.Pick($"За сегодня: {today}",$"{today} today");
        if(!next.SequenceEqual(displayed))
        {
            var keep=selected;displayed=next;
            selected=keep!=null&&next.Contains(keep)?keep:next.FirstOrDefault();
            rebuilding=true;
            try
            {
                eventList.Items.Clear();
                foreach(var entry in next)eventList.Items.Add(EventRow(entry,now));
                eventList.SelectedItem=eventList.Items.OfType<ListBoxItem>().FirstOrDefault(row=>Equals(row.Tag,selected));
            }
            finally{rebuilding=false;}
        }
        panes.Visibility=next.Length==0?Visibility.Collapsed:Visibility.Visible;
        empty.Visibility=next.Length==0?Visibility.Visible:Visibility.Collapsed;
        RenderDetails();
        UpdateAges();CheckSectionSize();
    }

    void UpdateAges()
    {
        foreach(var row in eventList.Items.OfType<ListBoxItem>())
        {
            if(row.Tag is not NotificationInbox.Entry entry||row.Content is not DockPanel layout||
                layout.Children[1] is not TextBlock time)continue;
            time.Text=When(entry.Time,snapshotTime);
            AutomationProperties.SetName(row,entry.Title+" · "+entry.Source+" · "+time.Text);
        }
        if(selected is {} chosen&&detailTime!=null)
            detailTime.Text=When(chosen.Time,snapshotTime);
        int today=displayed.Count(e=>e.Time.LocalDateTime.Date==snapshotTime.LocalDateTime.Date);
        feedCount.Text=Ui.Pick($"За сегодня: {today}",$"{today} today");
    }

    static string When(DateTimeOffset stamp,DateTimeOffset now)
    {
        var age=now-stamp;
        if(age>=TimeSpan.Zero&&age<TimeSpan.FromMinutes(1))return Ui.Pick("сейчас","now");
        if(age>=TimeSpan.FromMinutes(1)&&age<TimeSpan.FromHours(1))
        {
            int minutes=(int)age.TotalMinutes;
            return Ui.Pick($"{minutes} мин",$"{minutes} min");
        }
        if(stamp.LocalDateTime.Date==now.LocalDateTime.Date)return stamp.LocalDateTime.ToString("HH:mm");
        return stamp.LocalDateTime.ToString("d MMM HH:mm",CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"));
    }

    static TextBlock Bell(double size)
    {
        return new TextBlock{Text="\uEA8F",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=size,Foreground=Parallel.Muted,
            VerticalAlignment=VerticalAlignment.Center,Width=size+3,TextAlignment=TextAlignment.Center,IsHitTestVisible=false};
    }

    static ListBoxItem EventRow(NotificationInbox.Entry entry,DateTimeOffset now)
    {
        var layout=new DockPanel();
        var glyph=Bell(16);glyph.Margin=new(0,0,7,0);SetDock(glyph,Dock.Left);layout.Children.Add(glyph);
        var time=Parallel.Text(When(entry.Time,now),10,Parallel.Muted);
        time.VerticalAlignment=VerticalAlignment.Center;time.Margin=new(6,0,0,0);time.MaxWidth=82;
        time.ToolTip=entry.Time.LocalDateTime.ToString("g",CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"));
        SetDock(time,Dock.Right);layout.Children.Add(time);
        var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var title=Parallel.Text(entry.Title,12,Parallel.Ink,true);title.ToolTip=entry.Title;labels.Children.Add(title);
        var source=Parallel.Text(entry.Source,10,Parallel.Muted);source.ToolTip=entry.Source;labels.Children.Add(source);
        layout.Children.Add(labels);
        var row=new ListBoxItem{Tag=entry,Content=layout,ToolTip=entry.Title+" · "+entry.Source};
        AutomationProperties.SetName(row,entry.Title+" · "+entry.Source+" · "+time.Text);
        return row;
    }

    void RenderDetails()
    {
        Fit(panes.ActualWidth>0?panes.ActualWidth:572);
        details.Children.Clear();detailTime=null;
        if(selected is not {} entry)return;
        var heading=new DockPanel{Margin=new(0,0,0,12)};
        var time=Parallel.Text(When(entry.Time,snapshotTime),10.5,Parallel.Muted);detailTime=time;
        time.VerticalAlignment=VerticalAlignment.Center;time.Margin=new(6,0,0,0);
        SetDock(time,Dock.Right);heading.Children.Add(time);
        heading.Children.Add(Parallel.Text(Ui.Pick("Выбранное событие","Selected event"),15));
        details.Children.Add(heading);
        var hero=new DockPanel{Margin=new(0,0,0,8)};
        var glyph=Bell(24);glyph.Margin=new(0,0,12,0);SetDock(glyph,Dock.Left);hero.Children.Add(glyph);
        var labels=new StackPanel();
        var title=Parallel.Text(entry.Title,15,Parallel.Ink,true);title.TextWrapping=TextWrapping.Wrap;title.TextTrimming=TextTrimming.None;
        labels.Children.Add(title);
        var source=Parallel.Text(entry.Source,11,Parallel.Muted);source.Margin=new(0,3,0,0);source.TextWrapping=TextWrapping.Wrap;labels.Children.Add(source);
        hero.Children.Add(labels);details.Children.Add(hero);
        if(!string.IsNullOrEmpty(entry.Body))
        {
            var body=Parallel.Text(entry.Body,12,Parallel.Ink);
            body.TextWrapping=TextWrapping.Wrap;body.TextTrimming=TextTrimming.None;
            details.Children.Add(body);
        }
        // Entry contains no typed action or dismissal id. Never invent them
        // from translated titles, and never mark something read or launch it.
    }

    void Render()
    {
        if(sectionFirst)
        {
            RenderSnapshot(inbox.Entries,inbox.Supported,inbox.Connected,inbox.Status,DateTimeOffset.Now);
            return;
        }
        status.Text = !inbox.Supported
            ? Ui.Pick("Эта сборка не получает уведомления Windows. Доступны уведомления WinNotch.",
                "Windows notifications are unavailable in this build. WinNotch alerts still work.")
            : inbox.Status;
        status.ToolTip = inbox.Status;
        status.Foreground = Oled.BrushFrom(inbox.Connected ? "#65D99A" : "#B6B6BA");
        connect.Visibility = inbox.Connected || !inbox.Supported ? Visibility.Collapsed : Visibility.Visible;
        settings.Visibility = inbox.Supported ? Visibility.Visible : Visibility.Collapsed;
        items.Children.Clear();
        foreach (var entry in inbox.Entries)
        {
            var card = new StackPanel { Margin = new(4,0,0,0) };
            card.Children.Add(Oled.Label($"{entry.Source}  ·  {entry.Time.LocalDateTime:HH:mm}", "LinearCaption"));
            card.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (entry.Body.Length > 0) { var detail = Oled.Text(entry.Body, 12); detail.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted"); detail.Margin=new(0,3,0,0); card.Children.Add(detail); }
            var row = new Border { Child = card, BorderThickness = new(0,0,0,1), Padding = new(2,5,2,5) };
            row.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            items.Children.Add(row);
        }
        if (items.Children.Count == 0) items.Children.Add(Oled.Text(Ui.Pick("Новых уведомлений пока нет.", "No notifications yet."), 12));
    }
}
