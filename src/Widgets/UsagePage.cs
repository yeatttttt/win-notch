using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class UsagePage : DockPanel
{
    readonly StackPanel rows = new();
    readonly TextBlock status = Oled.Label("", "LinearCaption");
    readonly TextBlock name = Oled.Label("", "LinearBody");
    readonly LiveData source;

    internal UsagePage(LiveData data)
    {
        source = data;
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

    void Rename() => name.Text = source.Pets.Current.Name;

    void Render() => RenderLimits(source.Limits,source.Updated,source.LimitsFailed);

    internal void RenderLimits(CodexLimits.Window[] limits, DateTime? updated, bool failed)
    {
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
