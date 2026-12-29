using System.Globalization;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class AgendaPage : Grid
{
    readonly MonthWidget month;
    readonly bool sectionFirst;
    readonly StackPanel week=new();
    readonly Border detail;
    readonly Button add;
    internal event Action? SectionHeightChanged;
    readonly TextBlock count=Oled.Label("","LinearCaption");
    bool narrow;
    readonly StackPanel rows = new();
    readonly TextBlock date = Oled.Label("", "LinearTitle");
    readonly Agenda storage;
    readonly Action<string, FrameworkElement> open;
    readonly Action close;
    Agenda.Entry[] data = [];
    DateTime selected = DateTime.Today;
    int version;

    internal AgendaPage(Agenda storage, Action<string, FrameworkElement> open, Action close,bool sectionFirst=false)
    {
        this.sectionFirst=sectionFirst;
        month=new MonthWidget(sectionFirst);
        this.storage = storage;
        this.open = open;
        this.close = close;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(226) });
        ColumnDefinitions.Add(new ColumnDefinition());
        month.Selected += ChooseDay;
        Children.Add(month);
        var side = new DockPanel();
        detail = new Border { Child = side, BorderThickness = new(1,0,0,0), Padding = new(12,0,4,0), Margin = new(0,4,0,4) };
        detail.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        SetColumn(detail, 1);
        Children.Add(detail);
        if(sectionFirst)
        {
            var titleRow=new DockPanel { Margin=new(0,0,0,3) };
            count.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(count,Dock.Right);titleRow.Children.Add(count);
            date.FontSize=15;date.VerticalAlignment=VerticalAlignment.Center;titleRow.Children.Add(date);
            DockPanel.SetDock(titleRow,Dock.Top);side.Children.Add(titleRow);
        }
        else { DockPanel.SetDock(date,Dock.Top);side.Children.Add(date); }
        add = new Button { Content = Ui.Pick("+ Событие", "+ Event"), Margin = new(0,8,0,0) };
        if(sectionFirst){add.Height=28;add.MinHeight=0;add.Padding=new(8,0,8,0);}
        add.Click += (_,_) => Edit();
        DockPanel.SetDock(add, Dock.Bottom);
        side.Children.Add(add);
        side.Children.Add(Oled.Scroll(rows));
        if(sectionFirst)
        {
            week.Margin=new(4,4,4,4);week.Visibility=Visibility.Collapsed;Children.Add(week);
            RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new());
            // Wide remains one month/agenda row. Narrow high-DPI uses a compact
            // week selector and full-month route so dates and agenda remain readable.
            SetRowSpan(month,2);SetRowSpan(detail,2);
            SizeChanged+=(_,e)=>Reflow(e.NewSize.Width);
            Render();
        }
        Loaded += async (_,_) => await Refresh();
    }

    void ChooseDay(DateTime day)
    {
        selected=day.Date;
        if(sectionFirst)month.SelectDate(selected);
        Render();
    }

    void Reflow(double width)
    {
        bool next=width<480;
        if(next==narrow)return;
        narrow=next;
        ColumnDefinitions[0].Width=next?new GridLength(0):new GridLength(226);
        week.Visibility=next?Visibility.Visible:Visibility.Collapsed;
        month.Visibility=next?Visibility.Collapsed:Visibility.Visible;
        SetColumn(week,0);SetColumnSpan(week,2);SetRow(week,0);SetRowSpan(week,1);
        SetColumn(detail,next?0:1);SetColumnSpan(detail,next?2:1);SetRow(detail,next?1:0);SetRowSpan(detail,next?1:2);
        detail.Margin=next?new(4,0,4,4):new(0,4,0,4);
        detail.BorderThickness=next?new(0,1,0,0):new(1,0,0,0);
        detail.Padding=next?new(0,5,0,0):new(12,0,4,0);
        if(next)RenderWeek();
    }
    internal double HeightAt(double width)
    {
        if(!sectionFirst)return 248;
        Reflow(width);
        if(!narrow)return 248;
        var room=new Size(Math.Max(1,width-detail.Margin.Left-detail.Margin.Right),double.PositiveInfinity);
        week.Measure(new Size(width,double.PositiveInfinity));date.Measure(room);count.Measure(room);rows.Measure(room);add.Measure(room);
        // Fit a minimal useful agenda with zero/one events; multiple events grow
        // to four rows and beyond that retain the agenda's single scroll surface.
        return Math.Ceiling(week.DesiredSize.Height+detail.Margin.Top+detail.Margin.Bottom+detail.Padding.Top+detail.Padding.Bottom+
            Math.Max(date.DesiredSize.Height,count.DesiredSize.Height)+3+Math.Clamp(rows.DesiredSize.Height,28,132)+add.DesiredSize.Height+4);
    }
    void RenderWeek()
    {
        if(!narrow)return;
        week.Children.Clear();var culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
        var title=new DockPanel();
        Button Cmd(string text,string hint,Action run)
        {
            var button=new Button{Content=text,ToolTip=hint,Height=24,MinHeight=0,Padding=new(5,0,5,0),FontSize=11};
            button.SetResourceReference(StyleProperty,"LinearNav");System.Windows.Automation.AutomationProperties.SetName(button,hint);
            button.Click+=(_,_)=>run();return button;
        }
        var full=Cmd(Ui.Pick("Месяц ›","Month ›"),Ui.Pick("Открыть весь месяц","Open full month"),()=>
        {
            var fullMonth=new MonthWidget(true);fullMonth.SelectDate(selected);
            fullMonth.Mark(data.Select(e=>e.Start.Date).ToHashSet());
            fullMonth.Selected+=day=>{ChooseDay(day);close();};
            open(Ui.Pick("Календарь","Calendar"),fullMonth);
        });
        full.Name="OpenFullMonth";DockPanel.SetDock(full,Dock.Right);title.Children.Add(full);
        foreach(var b in new[]{Cmd("›",Ui.Pick("Следующая неделя","Next week"),()=>ChooseDay(selected.AddDays(7))),Cmd("‹",Ui.Pick("Предыдущая неделя","Previous week"),()=>ChooseDay(selected.AddDays(-7)))})
        {DockPanel.SetDock(b,Dock.Right);title.Children.Add(b);}
        var caption=Oled.Label(selected.ToString("MMM yyyy",culture),"LinearCaption");caption.VerticalAlignment=VerticalAlignment.Center;
        title.Children.Add(caption);week.Children.Add(title);
        var days=new UniformGrid { Columns=7,Rows=1 };
        DateTime first=selected.AddDays(-(((int)selected.DayOfWeek+6)%7));
        for(int i=0;i<7;i++)
        {
            var day=first.AddDays(i);var stack=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
            stack.Children.Add(Oled.Text(day.ToString("ddd",culture),10));
            var number=Oled.Text(day.Day.ToString(culture),12);number.FontWeight=day==DateTime.Today?FontWeights.SemiBold:FontWeights.Normal;
            if(day==DateTime.Today||day==selected)number.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            stack.Children.Add(number);
            var dot=new Border{Width=3,Height=3,CornerRadius=new(2),HorizontalAlignment=HorizontalAlignment.Center};dot.SetResourceReference(Border.BackgroundProperty,"Accent");
            dot.Visibility=data.Any(e=>e.Start.Date==day)?Visibility.Visible:Visibility.Hidden;stack.Children.Add(dot);
            var b=Cmd("",day.ToString("D",culture),()=>ChooseDay(day));b.Content=stack;b.Height=40;b.Margin=new(1,0,1,0);
            if(day==selected)b.SetResourceReference(Control.BackgroundProperty,"LinearPressed");
            System.Windows.Automation.AutomationProperties.SetItemStatus(b,day==selected?Ui.Pick("Выбрано","Selected"):"");
            days.Children.Add(b);
        }
        week.Children.Add(days);
    }

    internal void RenderEntries(Agenda.Entry[] entries)
    {
        data=entries;month.Mark(entries.Select(e=>e.Start.Date).ToHashSet());Render();
    }

    async Task Refresh()
    {
        int request = ++version;
        try
        {
            var entries = await storage.Read();
            if (request != version) return;
            RenderEntries(entries);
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
        var entries=data.Where(e=>e.Start.Date==selected).OrderBy(e=>e.Start).ToArray();
        if(sectionFirst){count.Text=Ui.Pick("Событий: ","Events: ")+entries.Length;RenderWeek();}
        foreach (var entry in entries)
        {
            var row = new DockPanel { Margin = new(0,8,0,0) };
            var remove = new Button { Content = "×", ToolTip = Ui.Pick("Удалить", "Delete"), VerticalAlignment = VerticalAlignment.Top };
            remove.Click += async (_,_) =>
            {
                if (remove.Content as string == "×")
                {
                    remove.Content = remove.ToolTip;
                    if(sectionFirst){remove.Width=double.NaN;remove.Padding=new(6,0,6,0);remove.Opacity=1;}
                    return;
                }
                try { await storage.Remove(entry.Id); await Refresh(); } catch { Error(); }
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            if(sectionFirst)
            {
                row.Margin=new(0,1,0,1);row.MinHeight=32;
                remove.Width=24;remove.Height=24;remove.MinHeight=0;remove.Padding=new(0);remove.FontSize=12;
                remove.SetResourceReference(StyleProperty,"LinearNav");
                // Keep Delete a real keyboard-accessible action, visible on hover or focus.
                remove.Opacity=0;row.MouseEnter+=(_,_)=>remove.Opacity=1;
                row.MouseLeave+=(_,_)=>{if(!remove.IsKeyboardFocusWithin&&remove.Content!=remove.ToolTip)remove.Opacity=0;};
                remove.GotKeyboardFocus+=(_,_)=>remove.Opacity=1;
                remove.LostKeyboardFocus+=(_,_)=>{if(!row.IsMouseOver&&remove.Content!=remove.ToolTip)remove.Opacity=0;};
                var clock=Oled.Label(entry.Start.ToString("HH:mm"),"LinearCaption");clock.Width=46;clock.VerticalAlignment=VerticalAlignment.Center;
                DockPanel.SetDock(clock,Dock.Left);row.Children.Add(clock);
                var marker=new Border{Width=2,Height=18,Margin=new(0,0,7,0),CornerRadius=new(1),VerticalAlignment=VerticalAlignment.Center};
                marker.SetResourceReference(Border.BackgroundProperty,"Accent");DockPanel.SetDock(marker,Dock.Left);row.Children.Add(marker);
                var label=Oled.Text(entry.Title,13);label.ToolTip=entry.Title;label.TextTrimming=TextTrimming.CharacterEllipsis;label.TextWrapping=TextWrapping.NoWrap;label.VerticalAlignment=VerticalAlignment.Center;
                row.Children.Add(label);rows.Children.Add(row);continue;
            }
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
        if(sectionFirst)SectionHeightChanged?.Invoke();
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
