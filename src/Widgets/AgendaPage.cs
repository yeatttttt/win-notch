using System.Globalization;
using System.Linq;
using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class AgendaPage : Grid
{
    readonly MonthWidget month = new();
    readonly StackPanel rows = new();
    readonly TextBlock date = Oled.Label("", "LinearTitle");
    readonly Agenda storage;
    readonly Action<string, FrameworkElement> open;
    readonly Action close;
    Agenda.Entry[] data = [];
    DateTime selected = DateTime.Today;
    int version;

    internal AgendaPage(Agenda storage, Action<string, FrameworkElement> open, Action close)
    {
        this.storage = storage;
        this.open = open;
        this.close = close;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(226) });
        ColumnDefinitions.Add(new ColumnDefinition());
        month.Selected += day => { selected = day; Render(); };
        Children.Add(month);
        var side = new DockPanel();
        var detail = new Border { Child = side, BorderThickness = new(1,0,0,0), Padding = new(12,0,4,0), Margin = new(0,4,0,4) };
        detail.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        SetColumn(detail, 1);
        Children.Add(detail);
        DockPanel.SetDock(date, Dock.Top);
        side.Children.Add(date);
        var add = new Button { Content = Ui.Pick("+ Событие", "+ Event"), Margin = new(0,8,0,0) };
        add.Click += (_,_) => Edit();
        DockPanel.SetDock(add, Dock.Bottom);
        side.Children.Add(add);
        side.Children.Add(Oled.Scroll(rows));
        Loaded += async (_,_) => await Refresh();
    }

    async Task Refresh()
    {
        int request = ++version;
        try
        {
            var entries = await storage.Read();
            if (request != version) return;
            data = entries;
            month.Mark(entries.Select(e => e.Start.Date).ToHashSet());
            Render();
        }
        catch { Error(); }
    }

    void Error()
    {
        rows.Children.Clear();
        rows.Children.Add(Oled.Text(Ui.Pick("Календарь недоступен.", "Calendar unavailable.")));
    }

    void Render()
    {
        date.Text = selected.ToString(Ui.Pick("d MMMM", "MMMM d"), CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU"));
        rows.Children.Clear();
        foreach (var entry in data.Where(e => e.Start.Date == selected))
        {
            var row = new DockPanel { Margin = new(0,8,0,0) };
            var remove = new Button { Content = "×", ToolTip = Ui.Pick("Удалить", "Delete"), VerticalAlignment = VerticalAlignment.Top };
            remove.Click += async (_,_) =>
            {
                if (remove.Content as string == "×") { remove.Content = remove.ToolTip; return; }
                try { await storage.Remove(entry.Id); await Refresh(); } catch { Error(); }
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var text = new StackPanel();
            var time = Oled.Label(entry.Start.ToString("HH:mm"), "LinearCaption");
            text.Children.Add(time);
            text.Children.Add(Oled.Text(entry.Title, 14));
            row.Children.Add(text);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0)
        {
            var empty = Oled.Label(Ui.Pick("Нет событий", "No events"), "LinearBody");
            empty.SetResourceReference(TextBlock.ForegroundProperty, "LinearMuted");
            empty.Margin = new(0,8,0,0);
            rows.Children.Add(empty);
        }
    }

    internal void Edit()
    {
        var day = selected;
        var panel = new StackPanel { Margin = new(0,4,0,4) };
        panel.Children.Add(Oled.Text(Ui.Pick("Название", "Title")));
        var title = Editor(100, Ui.Pick("Название события", "Event title"));
        panel.Children.Add(title);
        panel.Children.Add(Oled.Text(Ui.Pick("Время", "Time")));
        var time = Editor(5, Ui.Pick("Время (ЧЧ:ММ)", "Time (HH:mm)"));
        time.Text = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        panel.Children.Add(time);
        var save = new Button { Content = Ui.Pick("Добавить", "Add"), MinHeight = 32, IsDefault = true };
        var status = Oled.Text("");
        status.Margin = new(0,6,0,0);
        panel.Children.Add(save);
        panel.Children.Add(status);
        save.Click += async (_,_) =>
        {
            if (string.IsNullOrWhiteSpace(title.Text) || !TimeOnly.TryParseExact(time.Text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            {
                status.Text = Ui.Pick("Укажите название и время в формате ЧЧ:ММ.", "Enter a title and time in HH:mm format.");
                return;
            }
            save.IsEnabled = false;
            try
            {
                await storage.Add(day + value.ToTimeSpan(), title.Text.Trim());
                await Refresh();
                if (panel.IsVisible) close();
            }
            catch { save.IsEnabled = true; status.Text = Ui.Pick("Не удалось сохранить.", "Could not save."); }
        };
        open(day.ToString("D", CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU")), panel);
    }
    static TextBox Editor(int maxLength,string name)
    {
        var box = new TextBox { MaxLength = maxLength, Height = 38, Padding = new(8,3,8,3),
            FontSize = 14, Margin = new(0,4,0,10), VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        System.Windows.Automation.AutomationProperties.SetName(box,name);
        box.GotKeyboardFocus += (_,_) => box.BringIntoView();
        return box;
    }
}
