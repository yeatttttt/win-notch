using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class UsagePage : StackPanel
{
    readonly StackPanel rows = new();
    readonly TextBlock status = Oled.Text("", 14);
    readonly LiveData source;

    internal UsagePage(LiveData data)
    {
        source = data;
        Margin = new(8,18,8,0);
        Children.Add(Oled.Text("Codex", 23));
        Children.Add(rows);
        status.Margin = new(0,20,0,0);
        status.Foreground = Brushes.Silver;
        Children.Add(status);
        Loaded += (_,_) => { source.LimitsChanged += Render; Render(); };
        Unloaded += (_,_) => source.LimitsChanged -= Render;
    }

    void Render()
    {
        rows.Children.Clear();
        var data = source.Limits;
        foreach (var entry in data)
        {
            var title = entry.Minutes switch
            {
                10080 => Ui.Pick("Неделя", "Weekly"),
                int m when m % 60 == 0 => m / 60 + Ui.Pick(" ч", " h"),
                int m => m + Ui.Pick(" мин", " min"),
                _ => "Codex"
            };
            var line = new DockPanel { Margin = new(0,20,0,6) };
            var percent = Oled.Text($"{entry.Remaining}%" + Ui.Pick(" осталось", " left"), 17);
            percent.FontWeight = FontWeights.SemiBold;
            DockPanel.SetDock(percent, Dock.Right);
            line.Children.Add(percent);
            line.Children.Add(Oled.Text(title, 16));
            rows.Children.Add(line);
            var rail = new Border { Height = 7, CornerRadius = new(4), Background = Oled.BrushFrom("#27272C") };
            var fill = new Border { CornerRadius = new(4), HorizontalAlignment = HorizontalAlignment.Left };
            if (entry.Remaining <= 15) fill.Background = Brushes.Orange;
            else fill.SetResourceReference(BackgroundProperty, "Accent");
            rail.SizeChanged += (_,_) => fill.Width = rail.ActualWidth * entry.Remaining / 100;
            rail.Child = fill;
            rows.Children.Add(rail);
            if (entry.Reset is { } reset) rows.Children.Add(new TextBlock { Foreground = Brushes.Silver,
                Margin = new(0,5,0,0), Text = Ui.Pick("Сброс ", "Resets ") + reset.ToString("dd.MM · HH:mm") });
        }
        status.Text = source.LimitsFailed ? Ui.Pick("Проверьте вход в Codex CLI. Повторим через минуту.", "Check Codex CLI sign-in. Retrying in a minute.")
            : source.Updated is { } at ? Ui.Pick("Обновлено ", "Updated ") + at.ToString("HH:mm")
            : Ui.Pick("Получаем лимиты…", "Checking limits…");
    }
}
