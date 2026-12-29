using System.Globalization;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace WinNotch.Widgets;

internal sealed class MonthWidget : StackPanel
{
    readonly CultureInfo culture = CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU");
    readonly TextBlock title = Oled.Label("", "LinearTitle");
    readonly UniformGrid calendar = new() { Columns = 7 };
    DateTime month = DateTime.Today.AddDays(1 - DateTime.Today.Day);
    DateTime selected = DateTime.Today;
    System.Collections.Generic.HashSet<DateTime> marked = [];
    internal event Action<DateTime>? Selected;

    internal void Mark(System.Collections.Generic.HashSet<DateTime> dates)
    {
        marked = dates;
        RenderMonth();
    }

    internal MonthWidget()
    {
        Margin = new(4,4,8,0);
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel();
        AddArrow("›", 1, Ui.Pick("Следующий месяц", "Next month"));
        AddArrow("‹", -1, Ui.Pick("Предыдущий месяц", "Previous month"));
        header.Children.Add(title);
        Children.Add(header);

        var week = new UniformGrid { Columns = 7, Margin = new(0,8,0,4) };
        foreach (string day in new[] { Ui.Pick("ПН", "Mo"), Ui.Pick("ВТ", "Tu"), Ui.Pick("СР", "We"), Ui.Pick("ЧТ", "Th"), Ui.Pick("ПТ", "Fr"), Ui.Pick("СБ", "Sa"), Ui.Pick("ВС", "Su") })
            {
                var weekday = Oled.Label(day, "LinearCaption");
                weekday.HorizontalAlignment = HorizontalAlignment.Center;
                week.Children.Add(weekday);
            }
        Children.Add(week);
        Children.Add(calendar);
        var today = new Button { Content = Ui.Pick("Сегодня", "Today"), Padding = new(6,2,6,2),
            Background = Brushes.Transparent, BorderThickness = new(0) };
        today.SetResourceReference(Control.ForegroundProperty, "Accent");
        today.Click += (_,_) =>
        {
            selected = DateTime.Today;
            Selected?.Invoke(selected);
            month = new DateTime(selected.Year, selected.Month, 1);
            RenderMonth();
        };
        Children.Add(today);
        Loaded += (_,_) => RenderMonth();

        void AddArrow(string glyph, int offset, string hint)
        {
            var button = new Button { Content = glyph, ToolTip = hint, Width = 24, Height = 24, FontSize = 16, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0) };
            System.Windows.Automation.AutomationProperties.SetName(button, hint);
            button.Click += (_,_) => { month = month.AddMonths(offset); RenderMonth(); };
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Add(button);
        }
    }

    void RenderMonth()
    {
        string name = month.ToString("MMMM yyyy", culture);
        title.Text = char.ToUpper(name[0], culture) + name[1..];
        calendar.Children.Clear();
        int start = ((int)month.DayOfWeek + 6) % 7;
        DateTime today = DateTime.Today;
        var accent = TryFindResource("Accent") as Brush ?? Oled.Accent(0);
        for (int index = 0; index < 42; index++)
        {
            var date = month.AddDays(index - start);
            var label = new TextBlock { Text = date.Day.ToString(culture), FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = date == selected ? Brushes.Black : date == today ? accent : date.Month == month.Month ? Brushes.White : Brushes.Gray };
            var content = new Grid();
            content.Children.Add(label);
            if (marked.Contains(date)) content.Children.Add(new Border { Background = date == selected ? Brushes.Black : accent,
                Height = 3, Width = 3, CornerRadius = new(2), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0,0,0,1) });
            var chip = new Border { Child = content, Width = 24, Height = 24, CornerRadius = new(12),
                Background = date == selected ? accent : Brushes.Transparent };
            var button = new Button { Content = chip, Height = 26, Background = Brushes.Transparent, BorderThickness = new(0),
                Padding = new(0), ToolTip = date.ToString("D", culture) };
            System.Windows.Automation.AutomationProperties.SetName(button, date.ToString("D", culture));
            button.Click += (_,_) => { selected = date; Selected?.Invoke(date); month = new DateTime(date.Year,date.Month,1); RenderMonth(); };
            calendar.Children.Add(button);
        }
    }
}
