using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class UsagePage : DockPanel
{
    readonly StackPanel rows = new();
    readonly TextBlock status = Oled.Text("",12);
    readonly TextBlock name = Oled.Text("",14);
    readonly LiveData source;

    internal UsagePage(LiveData data)
    {
        source = data;
        Margin = new(8,12,8,8);
        var title = Oled.Text("Codex",17);
        title.FontWeight = FontWeights.SemiBold;
        SetDock(title,Dock.Top);
        Children.Add(title);
        status.Margin = new(0,10,0,0);
        status.Foreground = Brushes.Silver;
        SetDock(status,Dock.Bottom);
        Children.Add(status);

        var portrait = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var pet = new PetView(data.Pets,130) { HorizontalAlignment = HorizontalAlignment.Center };
        portrait.Children.Add(pet);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = 124;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.Margin = new(0,8,0,0);
        name.FontWeight = FontWeights.SemiBold;
        portrait.Children.Add(name);
        var change = new Button
        {
            Width = 164, Margin = new(0,14,12,0), Content = portrait, Padding = new(0),
            BorderThickness = new(0),
            ToolTip = Ui.Pick("Нажмите, чтобы питомец подпрыгнул","Click to make your pet jump")
        };
        change.SetResourceReference(Control.BackgroundProperty, "LinearSurface");
        change.Click += async (_,_) =>
        {
            if (data.Pets.Current.Jump is { Length: > 0 }) pet.Jump();
            else await data.Pets.Load(true);
        };
        Children.Add(change);
        rows.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(rows);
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
            var line = new DockPanel();
            var gauge = new Gauge(46, entry.Remaining <= 15 ? "#FFA663" :
                entry.Minutes == 10080 ? "#64DCC1" : "#BD9AFF")
                { Margin = new(0,0,12,0), VerticalAlignment = VerticalAlignment.Center };
            gauge.Set(entry.Remaining);
            line.Children.Add(gauge);
            var info = new StackPanel();
            var label = Oled.Text(title,12);
            label.Foreground = Brushes.Silver;
            info.Children.Add(label);
            var percent = Oled.Text($"{entry.Remaining}%" + Ui.Pick(" осталось"," left"),16);
            percent.FontWeight = FontWeights.SemiBold;
            info.Children.Add(percent);
            if (entry.Reset is { } reset)
                info.Children.Add(new TextBlock { Foreground = Brushes.Silver, FontSize = 11,
                    Margin = new(0,4,0,0), Text = Ui.Pick("Сброс ", "Resets ") + reset.ToString("dd.MM · HH:mm") });
            line.Children.Add(info);
            var row = new Border { BorderThickness = new(0,0,0,1), Padding = new(2,10,2,10), Child = line };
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
