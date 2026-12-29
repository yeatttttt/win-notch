using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class InboxPage : DockPanel
{
    readonly NotificationInbox inbox;
    readonly StackPanel items = new();
    readonly TextBlock status = Oled.Label("", "LinearBody");
    readonly TextBlock connection = Oled.Label("", "LinearCaption");
    readonly Button connect = new() { Content = Ui.Pick("Подключить Windows", "Connect Windows"), Margin = new(0,3,6,0), MinHeight=30 };

    internal InboxPage(NotificationInbox inbox)
    {
        this.inbox = inbox;
        Margin = new(8);
        var controls = new StackPanel();
        SetDock(controls, Dock.Top);
        Children.Add(controls);
        controls.Children.Add(Oled.Label(Ui.Pick("Уведомления", "Notifications"), "LinearTitle"));
        status.Margin = new(0,4,0,4);
        status.TextWrapping = TextWrapping.Wrap;
        controls.Children.Add(connection);
        controls.Children.Add(status);
        var actions = new WrapPanel();
        actions.Children.Add(connect);
        connect.Click += async (_,_) =>
        {
            connect.IsEnabled = false;
            try { await inbox.Start(true); }
            finally { connect.IsEnabled = true; }
        };
        var test = new Button { Content = Ui.Pick("Тест WinNotch", "Test WinNotch"), Margin = new(0,3,6,0), MinHeight=30 };
        test.Click += (_,_) => inbox.Add(Ui.Pick("Лента WinNotch работает", "WinNotch feed is working"));
        actions.Children.Add(test);
        var settings = new Button { Content = Ui.Pick("Настройки Windows ↗", "Windows settings ↗"), Margin = new(0,3,0,0), MinHeight=30 };
        settings.Click += async (_,_) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        actions.Children.Add(settings);
        controls.Children.Add(actions);
        var divider = new Border { Height=1, Margin=new(0,10,0,6) };
        divider.SetResourceReference(Border.BackgroundProperty,"LinearBorder");
        controls.Children.Add(divider);
        var heading=Oled.Label(Ui.Pick("Последние уведомления", "Recent notifications"), "LinearCaption");
        heading.Margin=new(0,0,0,3);
        controls.Children.Add(heading);
        Children.Add(Oled.Scroll(items));
        Loaded += (_,_) => { inbox.Changed -= Render; inbox.Changed += Render; Render(); };
        Unloaded += (_,_) => inbox.Changed -= Render;
    }

    void Render()
    {
        connection.Text = inbox.Connected ? Ui.Pick("Windows + WinNotch", "Windows + WinNotch") : Ui.Pick("Только WinNotch", "WinNotch only");
        connection.Foreground = Oled.BrushFrom(inbox.Connected ? "#65D99A" : "#B6B6BA");
        status.Text = inbox.Status;
        connect.Visibility = inbox.Connected || !inbox.Supported ? Visibility.Collapsed : Visibility.Visible;
        items.Children.Clear();
        foreach (var entry in inbox.Entries)
        {
            var card = new StackPanel { Margin = new(4,0,0,0) };
            card.Children.Add(Oled.Label($"{entry.Source}  ·  {entry.Time.LocalDateTime:HH:mm}", "LinearCaption"));
            card.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (entry.Body.Length > 0) { var detail = Oled.Text(entry.Body, 12); detail.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted"); detail.Margin=new(0,3,0,0); card.Children.Add(detail); }
            var row = new Border { Child = card, BorderThickness = new(0,0,0,1), Padding = new(2,8,2,8) };
            row.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            items.Children.Add(row);
        }
        if (items.Children.Count == 0) items.Children.Add(Oled.Text(Ui.Pick("Новые уведомления появятся здесь. Тест WinNotch создаёт локальное уведомление.", "New notifications appear here. Test WinNotch creates a local notification.")));
    }
}
