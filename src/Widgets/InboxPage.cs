using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class InboxPage : DockPanel
{
    readonly NotificationInbox inbox;
    readonly StackPanel items = new();
    readonly TextBlock status = Oled.Label("", "LinearCaption");
    readonly Button connect = new() { Content = Ui.Pick("Подключить Windows", "Connect Windows"), Margin = new(0,6,6,8) };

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
        controls.Children.Add(status);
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
        controls.Children.Add(actions);
        var hint = Oled.Text(Ui.Pick("Права администратора не нужны. «Не беспокоить» скрывает баннеры. Кнопка проверки создаёт только событие WinNotch. Для уведомлений приложений Windows должна разрешить доступ к центру уведомлений.",
            "No admin rights needed. The test only checks local alerts. Windows permission is required for Notification Center."), 12);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "LinearMuted");
        hint.Margin = new(0,0,0,12);
        controls.Children.Add(hint);
        Children.Add(Oled.Scroll(items));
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
            card.Children.Add(Oled.Label($"{entry.Source}  ·  {entry.Time.LocalDateTime:HH:mm}", "LinearCaption"));
            card.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (entry.Body.Length > 0) card.Children.Add(Oled.Text(entry.Body, 12));
            var row = new Border { Child = card, BorderThickness = new(0,0,0,1), Padding = new(2,8,2,8) };
            row.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            items.Children.Add(row);
        }
        if (items.Children.Count == 0) items.Children.Add(Oled.Text(Ui.Pick("Пока нет уведомлений.", "No notifications yet.")));
    }
}
