using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class InboxPage : StackPanel
{
    readonly NotificationInbox inbox;
    readonly StackPanel items = new();
    readonly TextBlock status = Oled.Text("", 12);
    readonly Button connect = new() { Content = Ui.Pick("Подключить Windows", "Connect Windows"), Margin = new(0,6,6,8) };

    internal InboxPage(NotificationInbox inbox)
    {
        this.inbox = inbox;
        Margin = new(10);
        Children.Add(new TextBlock { Text = Ui.Pick("Уведомления", "Notifications"), FontSize = 19, FontWeight = FontWeights.SemiBold });
        status.Margin = new(0,6,0,4);
        Children.Add(status);
        var actions = new WrapPanel();
        actions.Children.Add(connect);
        connect.Click += async (_,_) =>
        {
            connect.IsEnabled = false;
            try { await inbox.Start(true); }
            finally { connect.IsEnabled = true; }
        };
        var test = new Button { Content = Ui.Pick("Проверить ленту", "Test feed"), Margin = new(0,6,0,8) };
        test.Click += (_,_) => inbox.Add(Ui.Pick("Лента WinNotch работает", "WinNotch feed is working"));
        actions.Children.Add(test);
        var settings = new Button { Content = Ui.Pick("Настройки Windows ↗", "Windows settings ↗"), Margin = new(6,6,0,8) };
        settings.Click += async (_,_) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        actions.Children.Add(settings);
        Children.Add(actions);
        var hint = Oled.Text(Ui.Pick("Права администратора не нужны. «Не беспокоить» скрывает баннеры. Кнопка проверки создаёт только событие WinNotch. Для уведомлений приложений Windows должна разрешить доступ к центру уведомлений.",
            "No admin rights needed. The test only checks local alerts. Windows permission is required for Notification Center."), 12);
        hint.Foreground = Brushes.DarkGray;
        hint.Margin = new(0,0,0,12);
        Children.Add(hint);
        Children.Add(items);
        Loaded += (_,_) => { inbox.Changed -= Render; inbox.Changed += Render; Render(); };
        Unloaded += (_,_) => inbox.Changed -= Render;
    }

    void Render()
    {
        status.Text = inbox.Status;
        connect.Visibility = inbox.Connected || !inbox.Supported ? Visibility.Collapsed : Visibility.Visible;
        items.Children.Clear();
        foreach (var entry in inbox.Entries)
        {
            var card = new StackPanel();
            card.Children.Add(new TextBlock { Text = $"{entry.Source}  ·  {entry.Time.LocalDateTime:HH:mm}",
                Foreground = Brushes.Silver, FontSize = 11 });
            card.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (entry.Body.Length > 0) card.Children.Add(Oled.Text(entry.Body, 12));
            var row = new Border { Child = card, BorderThickness = new(0,0,0,1), Padding = new(2,8,2,8) };
            row.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            items.Children.Add(row);
        }
        if (items.Children.Count == 0) items.Children.Add(Oled.Text(Ui.Pick("Пока нет уведомлений.", "No notifications yet.")));
    }
}
