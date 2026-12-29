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

    internal InboxPage(NotificationInbox inbox,bool sectionFirst=false)
    {
        this.inbox = inbox;
        this.sectionFirst=sectionFirst;
        Margin = new(8,5,8,4);
        var controls = new StackPanel();
        SetDock(controls, Dock.Top);
        Children.Add(controls);
        status.Margin = new(0,0,0,2);
        status.TextWrapping = TextWrapping.Wrap;
        controls.Children.Add(status);
        var actions = new WrapPanel();
        actions.Children.Add(connect);
        connect.Click += async (_,_) =>
        {
            connect.IsEnabled = false;
            try { await inbox.Start(true); }
            finally { connect.IsEnabled = true; }
        };
        var test = new Button { Content = Ui.Pick("Тест WinNotch", "Test WinNotch"), Margin = new(0,2,6,0), MinHeight=24 };
        test.Click += (_,_) => inbox.Add(Ui.Pick("Лента WinNotch работает", "WinNotch feed is working"));
        actions.Children.Add(test);
        if(sectionFirst)test.Visibility=Visibility.Collapsed;
        settings.Click += async (_,_) =>
        {
            try
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")))
                    status.Text = Ui.Pick("Не удалось открыть настройки Windows.", "Could not open Windows settings.");
            }
            catch (Exception ex) { Trace.TraceWarning(ex.Message); status.Text = Ui.Pick("Не удалось открыть настройки Windows.", "Could not open Windows settings."); }
        };
        actions.Children.Add(settings);
        controls.Children.Add(actions);
        var divider = new Border { Height=1, Margin=new(0,5,0,2) };
        divider.SetResourceReference(Border.BackgroundProperty,"LinearBorder");
        controls.Children.Add(divider);
        Children.Add(Oled.Scroll(items));
        Loaded += (_,_) => { inbox.Changed -= Render; inbox.Changed += Render; Render(); };
        Unloaded += (_,_) => inbox.Changed -= Render;
    }

    void Render()
    {
        status.Text = !inbox.Supported
            ? Ui.Pick("Эта сборка не подключает уведомления Windows. Доступны уведомления WinNotch.",
                "Windows notifications are unavailable in this build. WinNotch alerts still work.")
            : inbox.Status;
        // Availability is a one-line fact in the optional section. Keep detailed
        // platform diagnostics in the tooltip and preserve actual WinNotch alerts.
        if(sectionFirst)status.Text=inbox.Connected?Ui.Pick("Windows и WinNotch","Windows + WinNotch"):
            Ui.Pick("Только уведомления WinNotch","WinNotch alerts only");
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
