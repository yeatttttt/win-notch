using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class MonthWidget : StackPanel
{
    readonly CultureInfo culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
    readonly TextBlock title;
    readonly UniformGrid calendar=new(){Columns=7,Rows=6};
    readonly bool sectionFirst,pickerOnly;
    readonly Func<DateTime> clock;
    readonly Button todayButton;
    DateTime month,selected;
    HashSet<DateTime> marked=[];
    Agenda.Entry[] entries=[];
    internal DateTime SelectedDate=>selected;
    internal event Action<DateTime>? Selected;
    internal event Action<DateTime>? DayActivated;

    internal sealed record RangeMark(DateOnly Day,bool LeftInset,bool RightInset,Agenda.EventColor Color=Agenda.EventColor.Default);

    // Per row merge overlapping day intervals, never merely adjacent intervals.
    // The true event edges survive clipping at the visible week/month boundary.
    // Work is bounded by the visible cells, not by an event's actual duration.
    internal static Dictionary<DateOnly,RangeMark> RangeMarks(IEnumerable<Agenda.Entry> source,DateOnly first,int count)
    {
        if(count is <1 or >42||count-1>DateOnly.MaxValue.DayNumber-first.DayNumber)
            throw new ArgumentOutOfRangeException(nameof(count));
        var last=first.AddDays(count-1);
        var spans=source.Where(x=>x.IsMultiDay&&x.FirstDay<=last&&x.LastDay>=first)
            .Select(x=>(Start:x.FirstDay.DayNumber,End:x.LastDay.DayNumber,Color:x.Color)).OrderBy(x=>x.Start).ThenBy(x=>x.End).ToArray();
        var result=new Dictionary<DateOnly,RangeMark>();
        for(int offset=0;offset<count;offset+=7)
        {
            int from=first.DayNumber+offset,to=Math.Min(first.DayNumber+count-1,from+6);
            var merged=new List<(int Start,int End,Agenda.EventColor Color)>();
            foreach(var interval in spans)
            {
                if(interval.End<from||interval.Start>to)continue;
                if(merged.Count>0&&merged[^1].End>=interval.Start)
                {
                    var previous=merged[^1];
                    merged[^1]=(previous.Start,Math.Max(previous.End,interval.End),previous.Color==interval.Color?previous.Color:Agenda.EventColor.Default);
                }
                else merged.Add(interval);
            }
            foreach(var span in merged)
                for(int d=Math.Max(from,span.Start);d<=Math.Min(to,span.End);d++)
                {
                    var day=DateOnly.FromDayNumber(d);
                    result[day]=new(day,d==span.Start,d==span.End,span.Color);
                }
        }
        return result;
    }

    internal void Mark(HashSet<DateTime> dates)
    {
        marked=dates;
        entries=[];
        RenderMonth();
    }

    internal void MarkEntries(Agenda.Entry[] source)
    {
        entries=source;
        marked=[];
        RenderMonth();
    }

    internal MonthWidget(bool sectionFirst=false,Func<DateTime>? clock=null,bool pickerOnly=false)
    {
        this.sectionFirst=sectionFirst;this.pickerOnly=pickerOnly;
        this.clock=clock??(()=>DateTime.Now);
        selected=this.clock().Date;month=new(selected.Year,selected.Month,1);
        Margin=sectionFirst?new(0,0,14,0):new(4,4,8,0);
        title=sectionFirst?Parallel.Text("",15):Oled.Label("","LinearTitle");
        title.VerticalAlignment=VerticalAlignment.Center;
        title.TextTrimming=TextTrimming.CharacterEllipsis;
        var header=new DockPanel{Height=sectionFirst?27:double.NaN};
        AddArrow(sectionFirst?"›":">",1,Ui.Pick("Следующий месяц","Next month"));
        AddArrow(sectionFirst?"‹":"<",-1,Ui.Pick("Предыдущий месяц","Previous month"));
        header.Children.Add(title);
        Children.Add(header);
        var week=new UniformGrid{Columns=7,Margin=sectionFirst?new(0,0,0,2):new(0,8,0,4)};
        foreach(string day in new[]{Ui.Pick("Пн","Mon"),Ui.Pick("Вт","Tue"),Ui.Pick("Ср","Wed"),Ui.Pick("Чт","Thu"),Ui.Pick("Пт","Fri"),Ui.Pick("Сб","Sat"),Ui.Pick("Вс","Sun")})
        {
            var weekday=sectionFirst?Parallel.Text(day,10,Parallel.Muted):Oled.Label(day,"LinearCaption");
            weekday.HorizontalAlignment=HorizontalAlignment.Center;weekday.VerticalAlignment=VerticalAlignment.Center;
            if(sectionFirst)weekday.Height=22;
            week.Children.Add(weekday);
        }
        Children.Add(week);Children.Add(calendar);
        todayButton=new Button{Content=Ui.Pick("Сегодня","Today"),Padding=new(6,2,6,2),
            Background=Brushes.Transparent,BorderThickness=new(0)};
        if(sectionFirst)
        {
            todayButton.SetResourceReference(StyleProperty,"LinearNav");todayButton.FontFamily=Parallel.Font;
            todayButton.SetResourceReference(Control.ForegroundProperty,"Accent");todayButton.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");todayButton.FontSize=10.5;todayButton.Height=20;
        }
        else todayButton.SetResourceReference(Control.ForegroundProperty,"Accent");
        AutomationProperties.SetName(todayButton,Ui.Pick("Перейти к сегодняшней дате","Go to today"));
        todayButton.Click+=(_,_)=>Choose(this.clock().Date,true);
        if(sectionFirst)
        {
            var footer=new DockPanel{Height=22,Margin=new(0,2,0,0)};
            DockPanel.SetDock(todayButton,Dock.Right);footer.Children.Add(todayButton);
            var legend=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            legend.Children.Add(new Border{Width=15,Height=2,CornerRadius=new(1),Background=Parallel.Cpu,
                VerticalAlignment=VerticalAlignment.Center,Margin=new(4,0,6,0)});
            legend.Children.Add(Parallel.Text(Ui.Pick("Многодневное событие","Multi-day event"),10,Parallel.Muted));
            if(!pickerOnly)footer.Children.Add(legend);Children.Add(footer);
        }
        else Children.Add(todayButton);
        Loaded+=(_,_)=>RenderMonth();
        if(sectionFirst)RenderMonth();

        void AddArrow(string glyph,int offset,string hint)
        {
            var button=new Button{Content=glyph,ToolTip=hint,Width=24,Height=24,FontSize=16,BorderThickness=new(0),Background=Brushes.Transparent,Padding=new(0)};
            if(sectionFirst){button.FontFamily=Parallel.Font;button.Foreground=Parallel.Muted;button.SetResourceReference(StyleProperty,"LinearNav");}
            AutomationProperties.SetName(button,hint);
            button.Click+=(_,_)=>Navigate(offset);
            DockPanel.SetDock(button,Dock.Right);header.Children.Add(button);
        }
    }

    void Navigate(int delta)
    {
        DateTime next;
        try{next=month.AddMonths(delta);}catch(ArgumentOutOfRangeException){return;}
        if(sectionFirst)
        {
            // Keep the selected day aligned with the visible month and agenda.
            Choose(new DateTime(next.Year,next.Month,Math.Min(selected.Day,DateTime.DaysInMonth(next.Year,next.Month))));
        }
        else{month=next;RenderMonth();}
    }

    void Choose(DateTime day,bool activate=false)
    {
        bool focus=calendar.IsKeyboardFocusWithin;
        selected=day.Date;month=new DateTime(day.Year,day.Month,1);
        RenderMonth();
        Selected?.Invoke(selected);if(activate)DayActivated?.Invoke(selected);
        if(focus&&sectionFirst&&calendar.Children.OfType<Button>().FirstOrDefault(x=>x.Tag is DateTime d&&d==selected) is {} selectedCell)
            Dispatcher.BeginInvoke(()=>{if(selectedCell.IsVisible)selectedCell.Focus();},DispatcherPriority.Input);
    }

    internal void SelectDate(DateTime day)
    {
        if(selected==day.Date&&month.Year==day.Year&&month.Month==day.Month)return;
        selected=day.Date;month=new DateTime(day.Year,day.Month,1);RenderMonth();
    }

    void RenderMonth()
    {
        var name=month.ToString("MMMM yyyy",culture);
        title.Text=char.ToUpper(name[0],culture)+name[1..];title.ToolTip=title.Text;
        calendar.Children.Clear();
        var today=clock().Date;
        if(sectionFirst)todayButton.Visibility=!pickerOnly&&selected==today&&month.Year==today.Year&&month.Month==today.Month?
            Visibility.Collapsed:Visibility.Visible;
        int offset=((int)month.DayOfWeek+6)%7;
        var first=DateOnly.FromDateTime(month.AddDays(-offset));
        int count=Math.Min(42,DateOnly.MaxValue.DayNumber-first.DayNumber+1);
        var projections=sectionFirst?Agenda.ProjectDays(entries,first,count):[];
        var ranges=sectionFirst?RangeMarks(entries,first,count):new Dictionary<DateOnly,RangeMark>();
        for(int index=0;index<42;index++)
        {
            if(index>=count){calendar.Children.Add(new Border{Height=sectionFirst?30:26});continue;}
            var civil=first.AddDays(index);var day=civil.ToDateTime(TimeOnly.MinValue);
            if(sectionFirst)
            {
                var segments=projections[index].Segments;
                var cell=CreateDayCell(day,selected,today,month.Month==day.Month,segments,marked.Contains(day),
                    ranges.TryGetValue(civil,out var mark)?mark:null,false,culture,()=>Choose(day,true));
                if(pickerOnly)cell.PreviewKeyDown+=(_,e)=>{if(MovePicker(day,e.Key))e.Handled=true;};
                calendar.Children.Add(cell);
            }
            else calendar.Children.Add(LegacyCell(day,today));
        }
    }

    internal bool MovePicker(DateTime focusedDay,Key key)
    {
        if(!pickerOnly)return false;
        int delta=key switch{Key.Left=>-1,Key.Right=>1,Key.Up=>-7,Key.Down=>7,_=>0};
        if(delta==0)return false;
        try{Choose(focusedDay.AddDays(delta));FocusSelection();}catch(ArgumentOutOfRangeException){}
        return true;
    }
    internal void FocusSelection()
    {
        if(calendar.Children.OfType<Button>().FirstOrDefault(x=>x.Tag is DateTime d&&d==selected) is {} cell)
            Dispatcher.BeginInvoke(()=>{if(cell.IsVisible&&cell.IsEnabled)cell.Focus();},DispatcherPriority.Input);
    }
    internal static Button CreateDayCell(DateTime day,DateTime selected,DateTime today,bool inMonth,
        Agenda.DaySegment[] segments,bool legacyMark,RangeMark? range,bool weekMode,CultureInfo culture,Action choose)
    {
        var grid=new Grid{Height=weekMode?45:30};
        if(weekMode)
        {
            var weekday=Parallel.Text(day.ToString("ddd",culture),10,Parallel.Muted);
            weekday.HorizontalAlignment=HorizontalAlignment.Center;weekday.VerticalAlignment=VerticalAlignment.Top;
            weekday.Margin=new(0,0,0,0);grid.Children.Add(weekday);
        }
        var chipContent=new Grid();
        var label=Parallel.Text(day.Day.ToString(culture),12,day==selected||day==today?Parallel.Cpu:inMonth?Parallel.Ink:Parallel.Subtle,
            day==today);
        label.HorizontalAlignment=HorizontalAlignment.Center;label.VerticalAlignment=VerticalAlignment.Center;
        chipContent.Children.Add(label);
        var chip=new Border{Child=chipContent,Width=28,Height=24,CornerRadius=new(6),VerticalAlignment=VerticalAlignment.Top,
            HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,weekMode?13:0,0,0),Background=day==selected?Parallel.Selected:Brushes.Transparent};
        grid.Children.Add(chip);
        bool hasSingle=legacyMark||segments.Any(x=>!x.Event.IsMultiDay);
        var singleColors=segments.Where(x=>!x.Event.IsMultiDay).Select(x=>x.Event.Color).Distinct().ToArray();
        if(hasSingle)grid.Children.Add(new Border{Background=AgendaPalette.Tone(!legacyMark&&singleColors.Length==1?singleColors[0]:Agenda.EventColor.Default),Width=4,Height=4,CornerRadius=new(2),
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,range!=null?5:3),IsHitTestVisible=false});
        if(range!=null)
        {
            var line=new Border{Background=AgendaPalette.Tone(range.Color),Height=2,CornerRadius=new(range.LeftInset?1:0,range.RightInset?1:0,range.RightInset?1:0,range.LeftInset?1:0),VerticalAlignment=VerticalAlignment.Bottom,
                HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new(range.LeftInset?9:0,0,range.RightInset?9:0,0),IsHitTestVisible=false};
            line.Tag=range;grid.Children.Add(line);
        }
        int count=segments.Length+(legacyMark&&segments.Length==0?1:0);
        string hint=day.ToString("D",culture)+", "+Ui.Pick($"Событий: {count}",$"Events: {count}");
        var b=new Button{Content=grid,Height=weekMode?45:30,MinHeight=0,Padding=new(0),Background=Brushes.Transparent,
            BorderThickness=new(0),ToolTip=hint,Tag=day,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        b.SetResourceReference(StyleProperty,"LinearNav");
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        // The range line must occupy the actual complete cell, not a centered
        // text-sized ContentPresenter; this makes adjacent span cells seamless.
        b.Template=DayTemplate;
        AutomationProperties.SetName(b,hint);
        AutomationProperties.SetItemStatus(b,(day==selected?Ui.Pick("Выбрано. ","Selected. "):"")+
            (day==today?Ui.Pick("Сегодня. ","Today. "):"")+Ui.Pick($"Событий: {count}",$"Events: {count}"));
        b.Click+=(_,_)=>choose();
        return b;
    }

    static readonly ControlTemplate DayTemplate=MakeDayTemplate();
    static ControlTemplate MakeDayTemplate()
    {
        var face=new FrameworkElementFactory(typeof(Border),"Face");
        face.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        face.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.ContentSourceProperty,"Content");
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Stretch);
        face.AppendChild(content);
        var template=new ControlTemplate(typeof(Button)){VisualTree=face};
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Fill,"Face"));
        template.Triggers.Add(hover);
        var pressed=new Trigger{Property=ButtonBase.IsPressedProperty,Value=true};pressed.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Selected,"Face"));
        template.Triggers.Add(pressed);return template;
    }

    Button LegacyCell(DateTime date,DateTime today)
    {
        var accent=TryFindResource("Accent") as Brush??Oled.Accent(0);
        var label=new TextBlock{Text=date.Day.ToString(culture),FontSize=12,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,Foreground=date==selected?Brushes.Black:date==today?accent:date.Month==month.Month?Brushes.White:Brushes.Gray};
        var content=new Grid();content.Children.Add(label);
        if(marked.Contains(date))content.Children.Add(new Border{Background=date==selected?Brushes.Black:accent,
            Height=3,Width=3,CornerRadius=new(2),VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,1)});
        var chip=new Border{Child=content,Width=24,Height=24,CornerRadius=new(12),Background=date==selected?accent:Brushes.Transparent};
        var button=new Button{Content=chip,Height=26,Background=Brushes.Transparent,BorderThickness=new(0),Padding=new(0),ToolTip=date.ToString("D",culture)};
        AutomationProperties.SetName(button,date.ToString("D",culture));button.Click+=(_,_)=>Choose(date,true);return button;
    }
}
