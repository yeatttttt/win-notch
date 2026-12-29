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
    readonly bool sectionFirst;
    readonly Button todayButton;
    System.Collections.Generic.HashSet<DateTime> marked = [];
    internal event Action<DateTime>? Selected;

    internal void Mark(System.Collections.Generic.HashSet<DateTime> dates)
    {
        marked = dates;
        RenderMonth();
    }

    internal MonthWidget(bool sectionFirst=false)
    {
        this.sectionFirst=sectionFirst;
        Margin = sectionFirst?new(4,4,6,0):new(4,4,8,0);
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
        todayButton = new Button { Content = Ui.Pick("Сегодня", "Today"), Padding = new(6,2,6,2),
            Background = Brushes.Transparent, BorderThickness = new(0) };
        todayButton.SetResourceReference(Control.ForegroundProperty, "Accent");
        todayButton.Click += (_,_) =>
        {
            selected = DateTime.Today;
            Selected?.Invoke(selected);
            month = new DateTime(selected.Year, selected.Month, 1);
            RenderMonth();
        };
        Children.Add(todayButton);
        Loaded += (_,_) => RenderMonth();
        if(sectionFirst)RenderMonth();

        void AddArrow(string glyph, int offset, string hint)
        {
            var button = new Button { Content = glyph, ToolTip = hint, Width = 24, Height = 24, FontSize = 16, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0) };
            System.Windows.Automation.AutomationProperties.SetName(button, hint);
            button.Click += (_,_) => { month = month.AddMonths(offset); RenderMonth(); };
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Add(button);
        }
    }

    internal void SelectDate(DateTime day)
    {
        selected=day.Date;month=new DateTime(day.Year,day.Month,1);RenderMonth();
    }

    void RenderMonth()
    {
        string name = month.ToString("MMMM yyyy", culture);
        title.Text = char.ToUpper(name[0], culture) + name[1..];
        calendar.Children.Clear();
        if(sectionFirst)todayButton.Visibility=selected.Date==DateTime.Today&&month.Year==selected.Year&&month.Month==selected.Month?
            Visibility.Collapsed:Visibility.Visible;
        int start = ((int)month.DayOfWeek + 6) % 7;
        DateTime today = DateTime.Today;
        var accent = TryFindResource("Accent") as Brush ?? Oled.Accent(0);
        for (int index = 0; index < 42; index++)
        {
            var date = month.AddDays(index - start);
            var label = new TextBlock { Text = date.Day.ToString(culture), FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = date == selected ? (sectionFirst?accent:Brushes.Black) : date == today ? accent : date.Month == month.Month ? Brushes.White : Brushes.Gray,
                FontWeight=sectionFirst&&date==today?FontWeights.SemiBold:FontWeights.Normal };
            var content = new Grid();
            content.Children.Add(label);
            if (marked.Contains(date)) content.Children.Add(new Border { Background = date == selected&&!sectionFirst ? Brushes.Black : accent,
                Height = 3, Width = 3, CornerRadius = new(2), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0,0,0,1) });
            var chip = new Border { Child = content, Width = 24, Height = 24, CornerRadius = new(sectionFirst?7:12),
                Background = date == selected ? (sectionFirst?Oled.BrushFrom("#222225"):accent) : Brushes.Transparent,
                BorderThickness=sectionFirst&&date==selected?new(1):new(0),BorderBrush=accent };
            var button = new Button { Content = chip, Height = 26, Background = Brushes.Transparent, BorderThickness = new(0),
                Padding = new(0), ToolTip = date.ToString("D", culture) };
            System.Windows.Automation.AutomationProperties.SetName(button, date.ToString("D", culture));
            button.Click += (_,_) => { selected = date; Selected?.Invoke(date); month = new DateTime(date.Year,date.Month,1); RenderMonth(); };
            calendar.Children.Add(button);
        }
    }
}
