using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class AgendaPage : Grid
{
    readonly MonthWidget month;
    readonly bool sectionFirst;
    readonly Func<DateTime> clock;
    readonly CultureInfo culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
    readonly StackPanel week=new(),rows=new();
    readonly Border detail;
    readonly Button add,todayAction;
    readonly TextBlock date,dayCaption;
    readonly FrameworkElement heading;
    readonly Agenda storage;
    readonly Action<string,FrameworkElement> open;
    readonly Action close;
    readonly DispatcherTimer statusTimer=new(){Interval=TimeSpan.FromSeconds(30)};
    readonly List<RowStatus> rowStatuses=[];
    Agenda.Entry[] data=[];
    DateTime selected;
    int version;
    bool narrow,loading=true,readUnavailable;
    Grid? overlay;
    Border? overlayCard;
    Button? overlayClose;
    IInputElement? restoreFocus;
    bool overlayBusy;
    double overlayMaxWidth=342;
    Action<double>? overlayReflow;
    Action? overlayBack;

    internal event Action? SectionHeightChanged;
    internal bool IsDialogOpen=>overlay!=null;
    internal bool IsDialogSource(DependencyObject? source)
    {
        if(overlay==null)return false;
        for(var node=source;node!=null;node=Windowing.InputTree.Parent(node))if(ReferenceEquals(node,overlay))return true;
        return false;
    }
    internal DateTime SelectedDate=>selected;
    internal bool CalendarUnavailable=>readUnavailable;
    internal Agenda.DaySegment[] VisibleSegments=>Agenda.ProjectDay(data,DateOnly.FromDateTime(selected));

    sealed record RowStatus(Agenda.DaySegment Segment,TextBlock Title,TextBlock Start,TextBlock End,TextBlock Status,Border Rail);

    internal AgendaPage(Agenda storage,Action<string,FrameworkElement> open,Action close,bool sectionFirst=false,Func<DateTime>? clock=null)
    {
        this.sectionFirst=sectionFirst;this.clock=clock??(()=>DateTime.Now);
        this.storage=storage;this.open=open;this.close=close;
        selected=this.clock().Date;
        month=new MonthWidget(sectionFirst,this.clock);month.Selected+=SelectDate;
        date=sectionFirst?Parallel.Text("",15):Oled.Label("","LinearTitle");
        date.VerticalAlignment=VerticalAlignment.Center;date.TextTrimming=TextTrimming.CharacterEllipsis;
        dayCaption=Parallel.Text("",10.5,Parallel.Muted);dayCaption.VerticalAlignment=VerticalAlignment.Center;
        ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(sectionFirst?252:226)});
        ColumnDefinitions.Add(new ColumnDefinition());
        Children.Add(month);
        var side=new DockPanel();
        detail=new Border{Child=side,BorderThickness=new(1,0,0,0),Padding=sectionFirst?new(14,0,0,0):new(12,0,4,0),
            Margin=sectionFirst?new(0):new(0,4,0,4)};
        detail.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");
        SetColumn(detail,1);Children.Add(detail);
        add=new Button{Content=Ui.Pick("+ Событие","+ Event")};
        AutomationProperties.SetName(add,Ui.Pick("Добавить событие на выбранный день","Add event on selected day"));
        add.Click+=(_,_)=>Edit();
        todayAction=TextAction(Ui.Pick("Сегодня","Today"),Ui.Pick("Перейти к сегодня","Go to today"),()=>SelectDate(this.clock().Date));
        if(sectionFirst)
        {
            // One quiet action in the date header, never a full-width footer.
            var header=new DockPanel{Height=28,Margin=new(0,0,0,4)};
            add.Height=24;add.MinHeight=0;add.Padding=new(7,0,6,0);add.FontSize=11;add.FontFamily=Parallel.Font;add.Foreground=Parallel.Muted;
            add.SetResourceReference(StyleProperty,"LinearNav");
            DockPanel.SetDock(add,Dock.Right);header.Children.Add(add);
            DockPanel.SetDock(todayAction,Dock.Right);header.Children.Add(todayAction);
            var dateLine=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            dayCaption.Margin=new(6,0,4,0);dateLine.Children.Add(date);dateLine.Children.Add(dayCaption);
            header.Children.Add(dateLine);heading=header;DockPanel.SetDock(header,Dock.Top);side.Children.Add(header);
        }
        else
        {
            heading=date;DockPanel.SetDock(date,Dock.Top);side.Children.Add(date);
            add.Margin=new(0,8,0,0);DockPanel.SetDock(add,Dock.Bottom);side.Children.Add(add);
        }
        var scroll=Oled.Scroll(rows);scroll.Focusable=false;
        side.Children.Add(scroll);
        if(sectionFirst)
        {
            week.Visibility=Visibility.Collapsed;Children.Add(week);
            RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new());
            SetRowSpan(month,2);SetRowSpan(detail,2);
            SizeChanged+=(_,e)=>{Reflow(e.NewSize.Width);ResizeOverlay(e.NewSize.Width);};
            statusTimer.Tick+=(_,_)=>UpdateStatuses();
            IsVisibleChanged+=(_,_)=>SyncStatusTimer();
            Unloaded+=(_,_)=>{statusTimer.Stop();if(Window.GetWindow(this) is Capsule owner)owner.ReleaseKeyboardInput(this,restorePrevious:false);};
        }
        Loaded+=async (_,_)=>{SyncStatusTimer();await Refresh();};
        Render();
    }

    internal void SelectDate(DateTime day)
    {
        selected=day.Date;
        if(sectionFirst)month.SelectDate(selected);
        Render();
    }

    void SyncStatusTimer()
    {
        if(sectionFirst&&IsLoaded&&IsVisible&&selected==clock().Date)statusTimer.Start();
        else statusTimer.Stop();
    }

    void Reflow(double width)
    {
        bool next=width<480;
        if(next==narrow)return;
        narrow=next;
        ColumnDefinitions[0].Width=next?new GridLength(0):new GridLength(252);
        week.Visibility=next?Visibility.Visible:Visibility.Collapsed;
        month.Visibility=next?Visibility.Collapsed:Visibility.Visible;
        SetColumn(week,0);SetColumnSpan(week,2);SetRow(week,0);SetRowSpan(week,1);
        SetColumn(detail,next?0:1);SetColumnSpan(detail,next?2:1);SetRow(detail,next?1:0);SetRowSpan(detail,next?1:2);
        detail.Margin=next?new(0,0,0,2):new(0);
        detail.BorderThickness=next?new(0,1,0,0):new(1,0,0,0);
        detail.Padding=next?new(0,7,0,0):new(14,0,0,0);
        if(next)RenderWeek();
        if(rows.Children.OfType<FrameworkElement>().FirstOrDefault(x=>Equals(x.Tag,"CalendarEmpty")) is {} empty)empty.Margin=new(0,next?16:70,0,0);
    }

    internal double HeightAt(double width)
    {
        if(!sectionFirst)return 248;
        Reflow(width);ResizeOverlay(width);
        double h=282; // 330 DIP outer shell with 36 DIP header + 12 DIP chrome.
        if(narrow)
        {
            var room=new Size(Math.Max(1,width-detail.Padding.Left-detail.Padding.Right),double.PositiveInfinity);
            week.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));
            heading.Measure(room);rows.Measure(room);
            h=Math.Ceiling(week.DesiredSize.Height+detail.Padding.Top+detail.Margin.Bottom+
                heading.DesiredSize.Height+Math.Clamp(rows.DesiredSize.Height,65,215)+8);
        }
        if(overlayCard!=null)
        {
            // Recompute the modal's natural height after a real editor state
            // change; the native ScrollViewer may still cache its old viewport.
            if(overlayCard.Child is ScrollViewer cardScroll&&cardScroll.Content is UIElement cardBody)
            {cardBody.InvalidateMeasure();cardScroll.InvalidateMeasure();}
            overlayCard.InvalidateMeasure();
            overlayCard.Measure(new Size(Math.Max(1,width-20),double.PositiveInfinity));
            double natural=Math.Ceiling(overlayCard.DesiredSize.Height)+16;
            // A bounded add/edit form should grow to its measured content
            // when the work area permits it. FitCompact owns the actual
            // screen-height clamp; scroll is only a real small-screen fallback.
            h=Math.Max(h,overlayReflow!=null?natural:Math.Min(420,natural));
        }
        return h;
    }

    void RenderWeek()
    {
        if(!narrow)return;
        bool retain=week.IsKeyboardFocusWithin&&Keyboard.FocusedElement is Button focused&&focused.Tag is DateTime;
        week.Children.Clear();
        var header=new DockPanel{Height=28};
        var full=TextAction(Ui.Pick("Месяц ›","Month ›"),Ui.Pick("Открыть полный месяц","Open full month"),()=>OpenFullMonth());
        full.Name="OpenFullMonth";DockPanel.SetDock(full,Dock.Right);header.Children.Add(full);
        var next=TextAction("›",Ui.Pick("Следующая неделя","Next week"),()=>MoveWeek(7));
        var prev=TextAction("‹",Ui.Pick("Предыдущая неделя","Previous week"),()=>MoveWeek(-7));
        foreach(var b in new[]{next,prev}){b.Width=24;DockPanel.SetDock(b,Dock.Right);header.Children.Add(b);}
        var caption=Parallel.Text(selected.ToString("MMM yyyy",culture),12);caption.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(caption);week.Children.Add(header);
        var days=new UniformGrid{Columns=7,Rows=1,Margin=new(0,0,0,6)};
        int delta=((int)selected.DayOfWeek+6)%7;
        var first=DateOnly.FromDateTime(selected.AddDays(-delta));
        int count=Math.Min(7,DateOnly.MaxValue.DayNumber-first.DayNumber+1);
        var source=readUnavailable||loading?Array.Empty<Agenda.Entry>():data;
        var projection=Agenda.ProjectDays(source,first,count);
        var ranges=MonthWidget.RangeMarks(source,first,count);
        Button? focus=null;
        for(int i=0;i<7;i++)
        {
            if(i>=count){days.Children.Add(new Border{Height=45});continue;}
            var civil=first.AddDays(i);var day=civil.ToDateTime(TimeOnly.MinValue);
            var b=MonthWidget.CreateDayCell(day,selected,clock().Date,true,projection[i].Segments,false,
                ranges.TryGetValue(civil,out var mark)?mark:null,true,culture,()=>SelectDate(day));
            days.Children.Add(b);if(day==selected)focus=b;
        }
        week.Children.Add(days);
        if(retain&&focus!=null)Dispatcher.BeginInvoke(()=>{if(focus.IsVisible)focus.Focus();},DispatcherPriority.Input);
    }

    void MoveWeek(int delta)
    {
        try{SelectDate(selected.AddDays(delta));}catch(ArgumentOutOfRangeException){}
    }
    void OpenFullMonth()
    {
        var full=new MonthWidget(true,clock){Margin=new(0)};
        full.SelectDate(selected);full.MarkEntries(readUnavailable||loading?[]:data);
        full.Selected+=SelectDate;full.DayActivated+=_=>CloseOverlay();
        ShowOverlay(Ui.Pick("Календарь","Calendar"),full,full,284);
    }

    internal void RenderEntries(Agenda.Entry[] entries)
    {
        data=entries;loading=false;readUnavailable=false;
        if(sectionFirst)month.MarkEntries(data);else month.Mark(entries.Select(x=>x.Start.Date).ToHashSet());
        Render();
    }

    async Task Refresh()
    {
        int request=++version;
        loading=true;readUnavailable=false;month.Mark([]);Render();
        try
        {
            var entries=await storage.Read();
            if(request!=version)return;
            RenderEntries(entries);
        }
        catch
        {
            if(request!=version)return;
            loading=false;readUnavailable=true;Render();
        }
    }

    void Render()
    {
        date.Text=selected.ToString(sectionFirst?Ui.Pick("ddd, d MMM","ddd, MMM d"):Ui.Pick("d MMMM","MMMM d"),culture);
        date.ToolTip=selected.ToString("D",culture);
        bool canMutate=!loading&&!readUnavailable;
        var segments=canMutate?Agenda.ProjectDay(data,DateOnly.FromDateTime(selected)):Array.Empty<Agenda.DaySegment>();
        add.IsEnabled=canMutate&&!IsDialogOpen;
        if(sectionFirst)
        {
            bool isToday=selected==clock().Date;

            dayCaption.Text=isToday?Ui.Pick("Сегодня","Today"):"";dayCaption.Visibility=isToday?Visibility.Visible:Visibility.Collapsed;
            todayAction.Visibility=isToday?Visibility.Collapsed:Visibility.Visible;
            AutomationProperties.SetName(date,date.ToolTip+", "+Ui.Pick($"Событий: {segments.Length}",$"Events: {segments.Length}"));
            RenderWeek();SyncStatusTimer();
        }
        rowStatuses.Clear();rows.Children.Clear();
        if(loading||readUnavailable)
        {
            var text=sectionFirst?Parallel.Text(loading?Ui.Pick("Загрузка календаря…","Loading calendar…"):Ui.Pick("Календарь недоступен","Calendar unavailable"),13):
                Oled.Text(loading?Ui.Pick("Загрузка…","Loading…"):Ui.Pick("Календарь недоступен.","Calendar unavailable."));
            text.Margin=new(0,12,0,6);rows.Children.Add(text);
            if(readUnavailable)
            {
                var desc=Parallel.Text(Ui.Pick("Не удалось прочитать локальный календарь.","Could not read the local calendar."),11,Parallel.Muted);
                desc.TextWrapping=TextWrapping.Wrap;rows.Children.Add(desc);
                var retry=TextAction(Ui.Pick("Повторить","Retry"),Ui.Pick("Повторить чтение календаря","Retry reading calendar"),async()=>await Refresh());
                retry.HorizontalAlignment=HorizontalAlignment.Left;retry.Margin=new(0,6,0,0);rows.Children.Add(retry);
            }
        }
        else if(sectionFirst)
        {
            foreach(var segment in segments)AddParallelRow(segment);
            if(segments.Length==0)
            {
                var empty=new StackPanel{Tag="CalendarEmpty",Margin=new(0,narrow?16:70,0,0)};
                empty.Children.Add(Parallel.Text(Ui.Pick("Нет событий","No events"),13));
                var desc=Parallel.Text(Ui.Pick("На этот день ничего не запланировано","Nothing planned for this day"),11,Parallel.Muted);
                desc.TextWrapping=TextWrapping.Wrap;desc.Margin=new(0,5,0,0);empty.Children.Add(desc);
                rows.Children.Add(empty);
            }
            UpdateStatuses();
        }
        else RenderLegacy();
        if(sectionFirst)SectionHeightChanged?.Invoke();
    }

    // One stable time column for every row, including all-day/continuations.
    // End exclusive at 00:00 retains the event on the preceding day only.
    internal static (string Start,string End) SegmentTimes(Agenda.DaySegment segment)
    {
        var e=segment.Event;
        if(e.AllDay)return ("","");
        string start=segment.StartsHere?e.Start.ToString("HH:mm",CultureInfo.InvariantCulture):"00:00";
        if(e.End is not DateTime end)return (start,"");
        int offset=DateOnly.FromDateTime(end).DayNumber-segment.Day.DayNumber;
        if(!segment.EndsHere&&!segment.StartsHere)return (start,Ui.Pick("00:00 +1д","00:00 +1d"));
        return (start,end.ToString("HH:mm",CultureInfo.InvariantCulture)+(offset>0?" +"+offset.ToString(CultureInfo.InvariantCulture)+Ui.Pick("д","d"):""));
    }

    string RangeLabel(Agenda.Entry e)=>e.IsMultiDay?
        e.FirstDay.ToString("d MMM",culture)+"–"+e.LastDay.ToString("d MMM",culture):e.FirstDay.ToString("d MMM",culture);

    static string Relative(TimeSpan remaining)
    {
        var minutes=Math.Max(1,(long)Math.Ceiling(remaining.TotalMinutes));
        if(minutes>=1440)return Ui.Pick($"через {minutes/1440} д {minutes%1440/60} ч",$"in {minutes/1440}d {minutes%1440/60}h");
        if(minutes>=60)return Ui.Pick($"через {minutes/60} ч {minutes%60} мин",$"in {minutes/60}h {minutes%60}m");
        return Ui.Pick($"через {minutes} мин",$"in {minutes}m");
    }

    void AddParallelRow(Agenda.DaySegment segment)
    {
        var e=segment.Event;var times=SegmentTimes(segment);
        var cell=new Grid{MinHeight=38,Margin=new(0,1,0,1)};
        cell.ColumnDefinitions.Add(new ColumnDefinition());cell.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(26)});
        var body=new Grid{Margin=new(0,0,0,0)};
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(70)});
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(12)});
        body.ColumnDefinitions.Add(new ColumnDefinition());
        var timeBox=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new(0,0,6,0)};
        var start=Parallel.Text(e.AllDay?Ui.Pick("Весь день","All day"):times.Start,11,e.AllDay?Parallel.Muted:Parallel.Ink);
        var end=Parallel.Text(times.End,10.5,Parallel.Muted);
        start.TextAlignment=TextAlignment.Right;end.TextAlignment=TextAlignment.Right;
        timeBox.Children.Add(start);if(!e.AllDay&&!string.IsNullOrEmpty(times.End))timeBox.Children.Add(end);
        body.Children.Add(timeBox);
        var rail=new Border{Width=2,CornerRadius=new(1),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Stretch,
            Margin=new(0,4,0,4),Background=AgendaPalette.Tone(e.Color),ToolTip=AgendaPalette.Name(e.Color)};
        SetColumn(rail,1);body.Children.Add(rail);
        var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,2,0)};
        var name=Parallel.Text(e.Title,13);name.ToolTip=e.Title;
        var status=Parallel.Text("",10.5,Parallel.Muted);
        status.TextTrimming=TextTrimming.CharacterEllipsis;
        stack.Children.Add(name);stack.Children.Add(status);SetColumn(stack,2);body.Children.Add(stack);
        var info=new Button{Content=body,Padding=new(0),Background=Brushes.Transparent,BorderThickness=new(0),ToolTip=EventDescription(e),Tag=e.Id,
            HorizontalContentAlignment=HorizontalAlignment.Stretch};
        info.Template=RowTemplate;info.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(info,e.Title+". "+EventDescription(e)+". "+Ui.Pick("Цвет: ","Color: ")+AgendaPalette.Name(e.Color));
        info.Click+=(_,_)=>ShowDetails(e);
        cell.Children.Add(info);
        var remove=TextAction("\uE74D",Ui.Pick("Удалить событие","Delete event")+": "+e.Title,()=>ShowDelete(e));
        remove.Width=24;remove.Height=24;remove.MinHeight=0;remove.VerticalAlignment=VerticalAlignment.Center;remove.FontSize=12;remove.FontFamily=new FontFamily("Segoe MDL2 Assets");remove.Tag=e.Id;
        remove.Opacity=0;cell.MouseEnter+=(_,_)=>remove.Opacity=1;
        cell.MouseLeave+=(_,_)=>{if(!remove.IsKeyboardFocusWithin)remove.Opacity=0;};
        remove.GotKeyboardFocus+=(_,_)=>remove.Opacity=1;
        remove.LostKeyboardFocus+=(_,_)=>{if(!cell.IsMouseOver)remove.Opacity=0;};
        SetColumn(remove,1);cell.Children.Add(remove);
        rows.Children.Add(cell);rowStatuses.Add(new(segment,name,start,end,status,rail));
    }

    void UpdateStatuses()
    {
        if(!sectionFirst)return;
        var now=clock();
        foreach(var row in rowStatuses)
        {
            var seg=row.Segment;var e=seg.Event;
            var state=selected==now.Date?e.StatusAt(now):null;
            bool ended=state==Agenda.EventStatus.Ended;
            row.Title.Foreground=ended?Parallel.Muted:Parallel.Ink;
            row.Start.Foreground=e.AllDay||ended?Parallel.Muted:Parallel.Ink;
            row.End.Foreground=Parallel.Muted;
            row.Rail.Background=ended&&e.Color==Agenda.EventColor.Default?Parallel.Subtle:AgendaPalette.Tone(e.Color);
            row.Rail.Opacity=ended&&e.Color!=Agenda.EventColor.Default?.55:1;
            string label=e.AllDay&&e.IsMultiDay?RangeLabel(e):state switch
            {
                Agenda.EventStatus.Ended=>Ui.Pick("Завершено","Ended"),
                Agenda.EventStatus.Ongoing=>Ui.Pick("Идёт сейчас","Happening now"),
                Agenda.EventStatus.Future=>Relative(e.Start-now),
                _=>""
            };
            if(!e.AllDay&&!seg.StartsHere)
            {
                var continued=Ui.Pick("Продолжение","Continued");
                label=string.IsNullOrEmpty(label)?continued:label+" · "+continued;
            }
            row.Status.Text=label;row.Status.ToolTip=label;
            row.Status.Foreground=state==Agenda.EventStatus.Ongoing?Parallel.Cpu:Parallel.Muted;
            row.Status.Visibility=string.IsNullOrEmpty(label)?Visibility.Collapsed:Visibility.Visible;
        }
    }

    string EventDescription(Agenda.Entry entry)
    {
        if(entry.AllDay)return Ui.Pick("Весь день","All day")+" · "+entry.FirstDay.ToString("d MMM yyyy",culture)+(entry.IsMultiDay?" – "+entry.LastDay.ToString("d MMM yyyy",culture):"");
        string start=entry.Start.ToString("d MMM yyyy HH:mm",culture);
        return entry.End is DateTime end?start+" — "+end.ToString("d MMM yyyy HH:mm",culture):start;
    }

    void RenderLegacy()
    {
        foreach(var entry in data.Where(e=>e.Start.Date==selected).OrderBy(e=>e.Start))
        {
            var row=new DockPanel{Margin=new(0,8,0,0)};
            var remove=new Button{Content="×",ToolTip=Ui.Pick("Удалить","Delete"),VerticalAlignment=VerticalAlignment.Top};
            remove.Click+=async(_,_)=>{if(remove.Content as string=="×"){remove.Content=remove.ToolTip;return;}try{RenderEntries(await storage.Remove(entry.Id));}catch{readUnavailable=true;Render();}};
            DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);
            var text=new StackPanel();text.Children.Add(Oled.Label(entry.Start.ToString("HH:mm"),"LinearCaption"));text.Children.Add(Oled.Text(entry.Title,14));
            row.Children.Add(text);rows.Children.Add(row);
        }
        if(rows.Children.Count==0)rows.Children.Add(Oled.Label(Ui.Pick("Нет событий","No events"),"LinearBody"));
    }

    internal void Edit()
    {
        if(sectionFirst&&(loading||readUnavailable||overlayBusy))return;
        if(sectionFirst){OpenEditor();return;}
        EditLegacy();
    }

    void EditLegacy()
    {
        var day=selected;var panel=new StackPanel{Margin=new(0,4,0,4)};
        panel.Children.Add(Oled.Text(Ui.Pick("Название","Title")));
        var title=Editor(100,Ui.Pick("Название события","Event title"),parallel:false);panel.Children.Add(title);
        panel.Children.Add(Oled.Text(Ui.Pick("Время","Time")));
        var time=Editor(5,Ui.Pick("Время (ЧЧ:ММ)","Time (HH:mm)"),parallel:false);time.Text=clock().ToString("HH:mm",CultureInfo.InvariantCulture);panel.Children.Add(time);
        var save=new Button{Content=Ui.Pick("Добавить","Add"),MinHeight=32,IsDefault=true};var status=Oled.Text("");status.Margin=new(0,6,0,0);panel.Children.Add(save);panel.Children.Add(status);
        save.Click+=async(_,_)=>{if(string.IsNullOrWhiteSpace(title.Text)||!TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var value))
            {status.Text=Ui.Pick("Введите название и время ЧЧ:ММ.","Enter a title and time in HH:mm format.");return;}
            save.IsEnabled=false;try{RenderEntries(await storage.Add(day+value.ToTimeSpan(),title.Text.Trim()));if(panel.IsVisible)close();}
            catch{save.IsEnabled=true;status.Text=Ui.Pick("Не удалось сохранить.","Could not save.");}};
        open(day.ToString("D",culture),panel);
    }
    void ResizeOverlay(double width)
    {
        if(overlayCard==null||width<=0||double.IsNaN(width))return;
        overlayCard.Width=Math.Min(overlayMaxWidth,Math.Max(1,width-20));
        overlayReflow?.Invoke(Math.Max(1,overlayCard.Width-22));
    }


    void ShowOverlay(string title,FrameworkElement content,IInputElement? focus=null,double maxWidth=342,Action<double>? reflow=null)
    {
        if(overlayBusy)return;
        if(overlay!=null)Children.Remove(overlay);
        else restoreFocus=Keyboard.FocusedElement;
        overlayMaxWidth=maxWidth;overlayReflow=reflow;overlayBack=null;
        overlay=new Grid{Background=Oled.BrushFrom("#B6000000"),ClipToBounds=true,Focusable=true};
        Panel.SetZIndex(overlay,10);SetColumnSpan(overlay,2);SetRowSpan(overlay,2);
        KeyboardNavigation.SetTabNavigation(overlay,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(overlay,KeyboardNavigationMode.Cycle);
        overlay.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;if(!overlayBusy)CloseOverlay();}};
        var inner=new StackPanel{Margin=reflow!=null?new(10,8,10,8):new(12,10,12,10)};
        var header=new DockPanel{Height=26,Margin=new(0,0,0,reflow!=null?4:6)};
        overlayClose=TextAction("×",Ui.Pick("Закрыть","Close"),CloseOverlay);
        overlayClose.Width=24;overlayClose.FontSize=17;DockPanel.SetDock(overlayClose,Dock.Right);header.Children.Add(overlayClose);
        var name=Parallel.Text(title,15);name.VerticalAlignment=VerticalAlignment.Center;name.ToolTip=title;
        header.Children.Add(name);inner.Children.Add(header);inner.Children.Add(content);
        // Scrolling only if this actual work area cannot fit the form.
        var scroll=Oled.Scroll(inner);scroll.Focusable=false;
        overlayCard=new Border{Child=scroll,Background=Oled.BrushFrom("#19191B"),BorderBrush=Oled.BrushFrom("#34343A"),
            BorderThickness=new(1),CornerRadius=new(10),Margin=new(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,MaxWidth=maxWidth};
        overlay.Children.Add(overlayCard);Children.Add(overlay);
        month.IsEnabled=false;week.IsEnabled=false;detail.IsEnabled=false;
        ResizeOverlay(ActualWidth);
        SectionHeightChanged?.Invoke();
        // Calendar's dialog is in the passive workspace, not OpenContent.
        // Explicit Add/Edit/Details commands must activate its actual HWND
        // before WPF editor focus; the frame is not an implicit Load request.
        if(focus==null){content.Focusable=true;focus=content;}
        if(Window.GetWindow(this) is Capsule owner)
            _=owner.RequestKeyboardInput(this,focus);
        else
        {
            var opened=overlay;
            Dispatcher.BeginInvoke(()=>
            {
                if(!ReferenceEquals(overlay,opened))return;
                if(focus is UIElement{Focusable:true} element)element.Focus();
            },DispatcherPriority.Input);
        }
    }

    internal bool TryCloseDialog()
    {
        if(overlay==null||overlayBusy)return false;
        CloseOverlay();return true;
    }

    void CloseOverlay()
    {
        if(overlayBusy||overlay==null)return;
        if(overlayBack is {} back){overlayBack=null;back();return;}
        Children.Remove(overlay);overlay=null;overlayCard=null;overlayClose=null;overlayReflow=null;
        month.IsEnabled=true;week.IsEnabled=true;detail.IsEnabled=true;add.IsEnabled=!loading&&!readUnavailable;
        var focus=restoreFocus;restoreFocus=null;SectionHeightChanged?.Invoke();
        if(Window.GetWindow(this) is Capsule owner){owner.ReleaseKeyboardInput(this);return;}
        Dispatcher.BeginInvoke(()=>
        {
            if(focus is UIElement element&&element.IsVisible&&element.IsEnabled)element.Focus();
            else if(add.IsEnabled&&add.IsVisible)add.Focus();
            else if(IsVisible){Focusable=true;Focus();}
        },DispatcherPriority.Input);
    }

    void Busy(bool busy)
    {
        overlayBusy=busy;
        if(overlayClose!=null)overlayClose.IsEnabled=!busy;
    }

    void ShowDetails(Agenda.Entry entry)
    {
        if(readUnavailable||loading)return;
        var panel=new StackPanel();
        if(entry.Title.Length>34)
        {
            var title=Parallel.Text(entry.Title,13,Parallel.Ink,true);
            title.TextWrapping=TextWrapping.Wrap;title.TextTrimming=TextTrimming.None;title.Margin=new(0,0,0,6);panel.Children.Add(title);
        }
        var range=new DockPanel{Margin=new(0,2,0,0)};
        var kind=Parallel.Text(entry.AllDay?Ui.Pick("Весь день","All day"):entry.End==null?Ui.Pick("Без длительности","Point"):"",10.5,Parallel.Muted);
        kind.Margin=new(6,0,0,0);kind.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(kind,Dock.Right);range.Children.Add(kind);
        var rail=new Border{Width=2,CornerRadius=new(1),Background=AgendaPalette.Tone(entry.Color),Margin=new(0,2,8,2),ToolTip=AgendaPalette.Name(entry.Color)};
        DockPanel.SetDock(rail,Dock.Left);range.Children.Add(rail);
        var dateText=entry.AllDay?(entry.IsMultiDay?entry.FirstDay.ToString("d MMM yyyy",culture)+" – "+entry.LastDay.ToString("d MMM yyyy",culture):
            entry.FirstDay.ToString("d MMM yyyy",culture)):EventDescription(entry);
        var info=Parallel.Text(dateText,12);info.TextWrapping=TextWrapping.Wrap;info.TextTrimming=TextTrimming.None;range.Children.Add(info);
        panel.Children.Add(range);
        string label=entry.AllDay?Ui.Pick($"{entry.DayCount} календ. дн.",$"{entry.DayCount} calendar days"):
            entry.Duration is TimeSpan dur?DurationLabel(dur):Ui.Pick("Событие без длительности","Event has no duration");
        if(entry.AllDay&&entry.Covers(DateOnly.FromDateTime(clock().Date)))label+=" · "+Ui.Pick("включая сегодня","includes today");
        var summary=Parallel.Text(label,11,Parallel.Muted);summary.Margin=new(0,5,0,0);summary.TextWrapping=TextWrapping.Wrap;panel.Children.Add(summary);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,8,0,0)};
        var done=ActionButton(Ui.Pick("Закрыть","Close"));done.Click+=(_,_)=>CloseOverlay();buttons.Children.Add(done);
        var edit=ActionButton(Ui.Pick("Редактировать","Edit event"),solid:true);edit.Margin=new(7,0,0,0);
        AutomationProperties.SetName(edit,Ui.Pick("Редактировать событие","Edit event"));edit.Click+=(_,_)=>OpenEditor(entry);buttons.Children.Add(edit);
        panel.Children.Add(buttons);ShowOverlay(entry.Title,panel,done);
    }

    void ShowDelete(Agenda.Entry entry)
    {
        if(readUnavailable||loading||overlayBusy)return;
        var panel=new StackPanel();
        var name=Parallel.Text(entry.Title,13,Parallel.Ink,true);name.TextWrapping=TextWrapping.Wrap;name.TextTrimming=TextTrimming.None;panel.Children.Add(name);
        var range=Parallel.Text(EventDescription(entry),11,Parallel.Muted);range.TextWrapping=TextWrapping.Wrap;range.Margin=new(0,5,0,0);panel.Children.Add(range);
        var desc=Parallel.Text(Ui.Pick("Событие будет удалено из всех дат.","This event will be removed from every day."),12,Parallel.Muted);
        desc.TextWrapping=TextWrapping.Wrap;desc.Margin=new(0,8,0,0);panel.Children.Add(desc);
        var status=Parallel.Text("",11,Parallel.Danger);status.TextWrapping=TextWrapping.Wrap;status.Margin=new(0,5,0,0);panel.Children.Add(status);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,8,0,0)};
        var cancel=ActionButton(Ui.Pick("Отмена","Cancel"));cancel.Click+=(_,_)=>CloseOverlay();actions.Children.Add(cancel);
        var delete=ActionButton(Ui.Pick("Удалить","Delete"),danger:true);delete.Margin=new(7,0,0,0);actions.Children.Add(delete);
        panel.Children.Add(actions);
        delete.Click+=async(_,_)=>
        {
            if(overlayBusy||readUnavailable)return;
            Busy(true);delete.IsEnabled=false;cancel.IsEnabled=false;++version;
            status.Foreground=Parallel.Muted;status.Text=Ui.Pick("Удаление…","Deleting…");
            try
            {
                var entries=await storage.Remove(entry.Id);
                Busy(false);RenderEntries(entries);CloseOverlay();
            }
            catch
            {
                Busy(false);delete.IsEnabled=true;cancel.IsEnabled=true;
                status.Foreground=Parallel.Danger;status.Text=Ui.Pick("Не удалось удалить. Повторите попытку.","Could not delete. Try again.");
            }
        };
        ShowOverlay(Ui.Pick("Удалить событие?","Delete event?"),panel,cancel);
    }

    static string DurationLabel(TimeSpan duration)
    {
        if(duration>TimeSpan.Zero&&duration<TimeSpan.FromMinutes(1))return Ui.Pick("<1 мин","<1 min");
        long minutes=Math.Max(0,(long)Math.Round(duration.TotalMinutes));
        return minutes>=60?Ui.Pick($"{minutes/60} ч {minutes%60} мин",$"{minutes/60}h {minutes%60}m"):
            Ui.Pick($"{minutes} мин",$"{minutes} min");
    }


    void OpenEditor(Agenda.Entry? expected=null)
    {
        var day=selected.Date;
        bool editing=expected!=null,legacy=expected is {End:null,AllDay:false};
        var initial=expected?.Start??day.AddMinutes(clock().Hour*60+clock().Minute);
        if(!editing&&initial>DateTime.MaxValue.AddHours(-1))initial=day;
        var fallback=initial<=DateTime.MaxValue.AddHours(-1)?initial.AddHours(1):initial;
        bool allDay=expected?.AllDay??false,pointMode=legacy,syncing=false,timeChanged=false,conflict=false;
        string conflictMessage="";
        Agenda.EventColor selectedColor=expected?.Color??Agenda.EventColor.Default;
        long? minutes=expected?.Duration is TimeSpan dur?Math.Max(1L,(long)Math.Round(dur.TotalMinutes)):60;
        bool customMode=!allDay&&!pointMode&&minutes is not (30 or 60 or 120);
        var initialEnd=allDay&&expected!=null?expected.LastDay.ToDateTime(TimeOnly.MinValue):expected?.End??fallback;
        TimeSpan priorStartTime=initial.TimeOfDay,priorEndTime=fallback.TimeOfDay;
        if(!allDay&&expected?.End is DateTime originalEnd)priorEndTime=originalEnd.TimeOfDay;
        var panel=new StackPanel();
        var pickerPanel=new StackPanel{Visibility=Visibility.Collapsed};
        var editorHost=new Grid();editorHost.Children.Add(panel);editorHost.Children.Add(pickerPanel);
        var title=Editor(100,Ui.Pick("Название события","Event title"));
        title.ToolTip=Ui.Pick("Название события","Event title");title.Height=34;title.Margin=new(0,0,0,6);title.Text=expected?.Title??"";
        InputField.SetPlaceholder(title,Ui.Pick("Название события","Event title"));panel.Children.Add(title);
        var allRow=new DockPanel{Height=24,Margin=new(0,0,0,3)};
        var track=new Border{Width=28,Height=16,CornerRadius=new(8),Background=Oled.BrushFrom("#343438"),Padding=new(2)};
        var thumb=new Border{Width=12,Height=12,CornerRadius=new(6),Background=Parallel.Muted,HorizontalAlignment=HorizontalAlignment.Left};
        track.Child=thumb;
        var allToggle=new Button{Content=track,Width=36,Height=24,Padding=new(0),Background=Brushes.Transparent,BorderThickness=new(0)};
        allToggle.SetResourceReference(StyleProperty,"LinearNav");allToggle.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(allToggle,Ui.Pick("Событие на весь день","All-day event"));
        DockPanel.SetDock(allToggle,Dock.Right);allRow.Children.Add(allToggle);
        var allLabel=Parallel.Text(Ui.Pick("Весь день","All day"),12);allLabel.VerticalAlignment=VerticalAlignment.Center;
        allRow.Children.Add(allLabel);panel.Children.Add(allRow);

        var fields=new Grid{Margin=new(0,0,0,4)};
        fields.ColumnDefinitions.Add(new ColumnDefinition());fields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});fields.ColumnDefinitions.Add(new ColumnDefinition());
        var left=new StackPanel();var right=new StackPanel();
        var start=new AgendaPickerField(initial,true){Margin=new(0,3,0,0)};
        var end=new AgendaPickerField(initialEnd,false){Margin=new(0,3,0,0)};
        var startLabel=Parallel.Text(Ui.Pick("Начало","Start"),10.5,Parallel.Muted);
        var endLabel=Parallel.Text(Ui.Pick("Окончание","End"),10.5,Parallel.Muted);
        left.Children.Add(startLabel);left.Children.Add(start);right.Children.Add(endLabel);right.Children.Add(end);SetColumn(right,2);fields.Children.Add(left);fields.Children.Add(right);panel.Children.Add(fields);

        // Show one bounded selector in the same modal; editor draft remains
        // alive but noninteractive until the picker commits or returns.
        void ClosePicker(Button source)
        {
            overlayBack=null;pickerPanel.Visibility=Visibility.Collapsed;pickerPanel.Children.Clear();panel.Visibility=Visibility.Visible;
            SectionHeightChanged?.Invoke();Dispatcher.BeginInvoke(()=>{if(source.IsVisible&&source.IsEnabled)source.Focus();},DispatcherPriority.Input);
        }
        void OpenPicker(Button source,FrameworkElement chooser,string label)
        {
            if(overlayBusy||conflict)return;
            pickerPanel.Children.Clear();var bar=new DockPanel{Height=26,Margin=new(0,0,0,4)};
            var back=TextAction(Ui.Pick("‹ Назад","‹ Back"),Ui.Pick("Вернуться к событию","Back to event"),()=>ClosePicker(source));
            DockPanel.SetDock(back,Dock.Right);bar.Children.Add(back);
            var heading=Parallel.Text(label,12,Parallel.Ink,true);heading.VerticalAlignment=VerticalAlignment.Center;bar.Children.Add(heading);
            pickerPanel.Children.Add(bar);pickerPanel.Children.Add(chooser);
            panel.Visibility=Visibility.Collapsed;pickerPanel.Visibility=Visibility.Visible;overlayBack=()=>ClosePicker(source);SectionHeightChanged?.Invoke();
        }
        void OpenDate(AgendaPickerField field)
        {
            if(overlayBusy||conflict)return;
            var chooser=new MonthWidget(true,clock,pickerOnly:true){Margin=new(0)};chooser.SelectDate(field.Value);
            chooser.DayActivated+=date=>{field.PickDate(date);ClosePicker(field.DateAction);};
            OpenPicker(field.DateAction,chooser,AutomationProperties.GetName(field.DateAction));chooser.FocusSelection();
        }
        void OpenTime(AgendaPickerField field)
        {
            if(overlayBusy||conflict||allDay)return;
            var chooser=new AgendaTimeChooser(TimeOnly.FromDateTime(field.Value),time=>{field.PickTime(time);ClosePicker(field.TimeAction);});
            OpenPicker(field.TimeAction,chooser,AutomationProperties.GetName(field.TimeAction));
        }
        start.DateRequested+=()=>OpenDate(start);end.DateRequested+=()=>OpenDate(end);
        start.TimeRequested+=()=>OpenTime(start);end.TimeRequested+=()=>OpenTime(end);

        var colorRow=new DockPanel{Height=27,Margin=new(0,0,0,3)};
        var colorCaption=Parallel.Text(Ui.Pick("Цвет","Color"),10.5,Parallel.Muted);colorCaption.VerticalAlignment=VerticalAlignment.Center;colorCaption.Margin=new(0,0,6,0);
        DockPanel.SetDock(colorCaption,Dock.Left);colorRow.Children.Add(colorCaption);
        var palette=new UniformGrid{Columns=6,Rows=1,VerticalAlignment=VerticalAlignment.Center};
        var swatches=new List<(Agenda.EventColor Color,Button Button)>();
        void RefreshColor()
        {
            foreach(var pair in swatches)
            {
                bool active=pair.Color==selectedColor;
                pair.Button.Background=active?Parallel.Selected:Brushes.Transparent;pair.Button.BorderBrush=active?Parallel.Muted:Brushes.Transparent;
                AutomationProperties.SetItemStatus(pair.Button,active?Ui.Pick("Выбрано","Selected"):"");
            }
        }
        foreach(var color in Enum.GetValues<Agenda.EventColor>())
        {
            var swatch=ActionButton("");swatch.Height=24;swatch.Padding=new(0);swatch.Margin=new(1,1,1,1);swatch.Tag=color;
            swatch.Content=new Border{Width=12,Height=12,CornerRadius=new(3),Background=AgendaPalette.Tone(color)};
            string name=Ui.Pick("Цвет события: ","Event color: ")+AgendaPalette.Name(color);swatch.ToolTip=name;AutomationProperties.SetName(swatch,name);
            swatch.Click+=(_,_)=>{if(overlayBusy||conflict)return;selectedColor=color;RefreshColor();};
            swatches.Add((color,swatch));palette.Children.Add(swatch);
        }
        colorRow.Children.Add(palette);panel.Children.Add(colorRow);RefreshColor();

        Action togglePoint=()=>{};
        var pointRow=new DockPanel{Height=26,Margin=new(0,0,0,4)};
        var pointAction=TextAction("",Ui.Pick("Изменить тип длительности","Change duration mode"),()=>togglePoint());
        DockPanel.SetDock(pointAction,Dock.Right);pointRow.Children.Add(pointAction);
        var pointHint=Parallel.Text(Ui.Pick("Точечное событие","Point event"),11,Parallel.Muted);pointHint.VerticalAlignment=VerticalAlignment.Center;
        pointRow.Children.Add(pointHint);panel.Children.Add(pointRow);
        var durationRow=new DockPanel{Height=26,Margin=new(0,0,0,3)};
        var durationLabel=Parallel.Text(Ui.Pick("Длительность","Duration"),10.5,Parallel.Muted);durationLabel.Margin=new(0,0,6,0);durationLabel.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(durationLabel,Dock.Left);durationRow.Children.Add(durationLabel);
        var presets=new UniformGrid{Columns=4,Rows=1,VerticalAlignment=VerticalAlignment.Center};
        var presetButtons=new List<(long Value,Button Button)>();
        Action<long,bool> chooseDuration=(_,_)=>{};
        foreach(int n in new[]{30,60,120})
        {
            var b=TextAction(n.ToString(CultureInfo.InvariantCulture)+Ui.Pick(" мин"," min"),

                Ui.Pick($"Длительность {n} минут",$"{n} minute duration"),()=>chooseDuration(n,false));
            b.FontSize=10.5;b.Height=24;presetButtons.Add((n,b));presets.Children.Add(b);
        }
        var customButton=TextAction(Ui.Pick("Своя","Custom"),Ui.Pick("Произвольная длительность","Custom duration"),()=>chooseDuration(minutes??60,true));
        customButton.FontSize=10.5;customButton.Height=24;presets.Children.Add(customButton);
        durationRow.Children.Add(presets);panel.Children.Add(durationRow);
        bool? stackedEditor=null;
        void FitEditor(double available)
        {
            bool stacked=available<300;
            if(stackedEditor==stacked)return;stackedEditor=stacked;
            fields.ColumnDefinitions.Clear();fields.RowDefinitions.Clear();fields.ColumnDefinitions.Add(new ColumnDefinition());
            fields.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            if(stacked){fields.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});SetColumn(right,0);SetRow(right,1);right.Margin=new(0,4,0,0);}
            else{fields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});fields.ColumnDefinitions.Add(new ColumnDefinition());SetColumn(right,2);SetRow(right,0);right.Margin=new(0);}
            start.Reflow(stacked||pointMode);end.Reflow(stacked);
            durationRow.Height=stacked?40:26;DockPanel.SetDock(durationLabel,stacked?Dock.Top:Dock.Left);durationLabel.Margin=stacked?new(0,0,0,2):new(0,0,6,0);
        }
        var customRow=new DockPanel{Margin=new(0,0,0,4),Visibility=Visibility.Collapsed};
        var custom=Editor(10,Ui.Pick("Длительность в минутах","Duration in minutes"));
        custom.Height=29;custom.FontSize=12;custom.Margin=new(8,0,0,0);custom.Width=95;custom.Text=minutes?.ToString(CultureInfo.InvariantCulture)??"";
        DockPanel.SetDock(custom,Dock.Right);customRow.Children.Add(custom);
        var customLabel=Parallel.Text(Ui.Pick("Минуты","Minutes"),11,Parallel.Muted);customLabel.VerticalAlignment=VerticalAlignment.Center;customRow.Children.Add(customLabel);panel.Children.Add(customRow);
        var hint=Parallel.Text("",10.5,Parallel.Muted);hint.TextWrapping=TextWrapping.Wrap;panel.Children.Add(hint);
        var status=Parallel.Text("",10.5,Parallel.Danger);status.TextWrapping=TextWrapping.Wrap;status.Visibility=Visibility.Collapsed;panel.Children.Add(status);

        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,6,0,0)};
        var cancel=ActionButton(Ui.Pick("Отмена","Cancel"));cancel.Click+=(_,_)=>CloseOverlay();actions.Children.Add(cancel);
        var save=ActionButton(editing?Ui.Pick("Сохранить","Save"):Ui.Pick("Добавить","Add event"),solid:true);save.Margin=new(8,0,0,0);save.IsDefault=true;actions.Children.Add(save);
        panel.Children.Add(actions);

        void RefreshPreset()
        {
            foreach(var pair in presetButtons)
            {
                bool active=!customMode&&minutes==pair.Value;
                pair.Button.Background=active?Parallel.Selected:Brushes.Transparent;
                pair.Button.Foreground=active?Parallel.Ink:Parallel.Muted;
                AutomationProperties.SetItemStatus(pair.Button,active?Ui.Pick("Выбрано","Selected"):"");
            }
            customButton.Background=customMode?Parallel.Selected:Brushes.Transparent;
            customButton.Foreground=customMode?Parallel.Ink:Parallel.Muted;
            AutomationProperties.SetItemStatus(customButton,customMode?Ui.Pick("Выбрано","Selected"):"");
            var visibility=!allDay&&!pointMode&&customMode?Visibility.Visible:Visibility.Collapsed;
            bool layoutChanged=customRow.Visibility!=visibility;
            customRow.Visibility=visibility;
            if(layoutChanged)SectionHeightChanged?.Invoke();
        }

        bool SetEndFromDuration()
        {
            if(allDay||pointMode||minutes is not long value||value<=0)return false;
            var t=start.Value;
            DateTime adjusted;
            try{adjusted=t.AddMinutes(value);}catch(ArgumentOutOfRangeException){return false;}
            syncing=true;end.SetValue(adjusted);syncing=false;return true;
        }

        void SetDuration(long value,bool isCustom)
        {
            if(allDay||pointMode||overlayBusy||conflict)return;
            timeChanged=true;minutes=value;customMode=isCustom;
            syncing=true;custom.Text=value.ToString(CultureInfo.InvariantCulture);syncing=false;
            if(!SetEndFromDuration())minutes=null;RefreshPreset();Validate(true);
            if(isCustom)custom.Focus();
        }

        void SetEditorStatus(string value,Brush tone)
        {
            bool changed=status.Text!=value;status.Foreground=tone;status.Text=value;
            status.Visibility=string.IsNullOrEmpty(value)?Visibility.Collapsed:Visibility.Visible;
            hint.Visibility=status.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            if(changed)SectionHeightChanged?.Invoke();
        }

        // Preserve exact original civil timestamps for title-only editing. A legacy
        // point never gains an End just because this UI works at minute precision.
        bool ReadDraft(out DateTime first,out DateTime last)
        {
            if(expected!=null&&!timeChanged)
            {
                first=expected.Start;
                last=expected.AllDay?expected.LastDay.ToDateTime(TimeOnly.MinValue):expected.End??first;
                return true;
            }
            first=allDay?start.Value.Date:start.Value;
            last=pointMode?first:allDay?end.Value.Date:end.Value;
            return true;
        }
        bool Validate(bool show=true)
        {
            if(overlayBusy)return false;
            if(conflict){save.IsEnabled=false;if(show)SetEditorStatus(conflictMessage,Parallel.Danger);return false;}

            string error="";
            bool validDraft=ReadDraft(out var first,out var last);
            if(string.IsNullOrWhiteSpace(title.Text))error=Ui.Pick("Введите название события.","Enter an event title.");

            else if(allDay&&last.Date<first.Date)
                error=Ui.Pick("Последний день не может быть раньше первого.","Last day cannot precede first day.");
            else if(allDay&&last.Date==DateTime.MaxValue.Date)error=Ui.Pick("Последний день вне поддерживаемого диапазона.","Last day is outside the supported range.");
            else if(!allDay&&!pointMode&&last<=first)error=Ui.Pick("Окончание должно быть позже начала.","End must be after start.");
            else if(!allDay&&!pointMode&&minutes==null)error=Ui.Pick("Выберите допустимое окончание или длительность.","Choose a valid end or duration.");
            else if(!allDay&&!pointMode&&customMode&&(expected==null||timeChanged)&&(minutes is null||!long.TryParse(custom.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var m)||m<=0||
                m!=minutes.Value||(last-first).TotalMinutes!=m))
                error=Ui.Pick("Введите допустимую длительность в минутах.","Enter a valid duration in minutes.");
            save.IsEnabled=error.Length==0;
            if(show)SetEditorStatus(error,Parallel.Danger);
            string oldHint=hint.Text;hint.Text=validDraft?
                pointMode?Ui.Pick("Событие без длительности","Event has no duration"):
                allDay&&last.Date>=first.Date?Ui.Pick($"{(last.Date-first.Date).Days+1} дн. · даты включительно",$"{(last.Date-first.Date).Days+1} days · inclusive dates"):
                !allDay&&last>first?DurationLabel(last-first)+" · "+Ui.Pick("окончание синхронизируется","end adjusts with duration"):""
                :"";
            if(oldHint!=hint.Text)SectionHeightChanged?.Invoke();
            return save.IsEnabled;
        }

        void RefreshMode()
        {
            right.Visibility=pointMode?Visibility.Collapsed:Visibility.Visible;
            SetColumnSpan(left,pointMode?3:1);
            pointRow.Visibility=legacy&&!allDay?Visibility.Visible:Visibility.Collapsed;
            pointAction.Content=pointMode?Ui.Pick("+ Длительность","+ Duration"):Ui.Pick("Без длительности","No duration");
            pointHint.Text=pointMode?Ui.Pick("Точечное событие","Point event"):Ui.Pick("Событие с длительностью","Timed event");
            AutomationProperties.SetName(pointAction,pointMode?Ui.Pick("Добавить длительность","Add duration"):Ui.Pick("Убрать длительность","Remove duration"));
            track.Background=allDay?Parallel.Cpu:Oled.BrushFrom("#343438");
            thumb.Background=allDay?Parallel.Ink:Parallel.Muted;
            thumb.HorizontalAlignment=allDay?HorizontalAlignment.Right:HorizontalAlignment.Left;
            AutomationProperties.SetItemStatus(allToggle,allDay?Ui.Pick("Включено","On"):Ui.Pick("Выключено","Off"));
            start.SetAllDay(allDay);end.SetAllDay(allDay);
            start.Reflow(stackedEditor==true||pointMode);end.Reflow(stackedEditor==true);
            durationRow.Visibility=allDay||pointMode?Visibility.Collapsed:Visibility.Visible;
            RefreshPreset();SectionHeightChanged?.Invoke();
        }

        chooseDuration=SetDuration;
        togglePoint=()=>
        {
            if(!legacy||allDay||overlayBusy||conflict)return;
            timeChanged=true;pointMode=!pointMode;
            if(!pointMode){minutes=60;customMode=false;syncing=true;custom.Text="60";syncing=false;SetEndFromDuration();}
            RefreshMode();Validate(true);
        };
        title.TextChanged+=(_,_)=>{if(!syncing)Validate(true);};
        start.Changed+=()=>{if(syncing||overlayBusy)return;timeChanged=true;if(!allDay&&!pointMode&&minutes.HasValue&&!SetEndFromDuration())minutes=null;Validate(true);};
        end.Changed+=()=>
        {
            if(syncing||overlayBusy||pointMode)return;timeChanged=true;
            var t=start.Value;var e=end.Value;
            if(!allDay&&e>t)
            {
                minutes=(long)(e-t).TotalMinutes;customMode=minutes is not (30 or 60 or 120);
                syncing=true;custom.Text=minutes.Value.ToString(CultureInfo.InvariantCulture);syncing=false;RefreshPreset();
            }
            else if(!allDay)minutes=null;
            Validate(true);
        };
        custom.TextChanged+=(_,_)=>
        {
            if(syncing||allDay||pointMode||!customMode||overlayBusy)return;timeChanged=true;
            if(long.TryParse(custom.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&n>0){minutes=n;if(!SetEndFromDuration())minutes=null;}
            else minutes=null;
            Validate(true);
        };
        allToggle.Click+=(_,_)=>
        {
            if(overlayBusy||conflict)return;
            bool wasPoint=pointMode;
            timeChanged=true;
            DateTime firstDate=start.Value,lastDate=end.Value;
            bool validEnd=!wasPoint;
            allDay=!allDay;pointMode=false;syncing=true;
            if(allDay)
            {
                priorStartTime=firstDate.TimeOfDay;if(validEnd)priorEndTime=lastDate.TimeOfDay;
                var first=firstDate.Date;
                var last=validEnd?(lastDate.TimeOfDay==TimeSpan.Zero&&lastDate.Date>first?lastDate.Date.AddDays(-1):lastDate.Date):first;
                start.SetValue(first);end.SetValue(last<first?first:last);
            }
            else
            {
                var first=firstDate.Date;
                var last=validEnd?lastDate.Date:first;
                var t=first.Add(priorStartTime);
                DateTime finish;
                try{finish=last.Date.Add(priorEndTime);if(finish<=t)finish=t.AddMinutes(minutes??60);}catch(ArgumentOutOfRangeException){finish=t;}
                start.SetValue(t);end.SetValue(finish);
                if(finish>t)minutes=(long)(finish-t).TotalMinutes;else minutes=null;
                customMode=minutes is not (30 or 60 or 120);
                custom.Text=minutes?.ToString(CultureInfo.InvariantCulture)??"";
            }
            syncing=false;
            RefreshMode();Validate(true);
        };

        save.Click+=async(_,_)=>
        {
            if(overlayBusy||readUnavailable||conflict||!Validate(true)||!ReadDraft(out var first,out var last))return;
            Busy(true);save.IsEnabled=false;cancel.IsEnabled=false;title.IsEnabled=false;fields.IsEnabled=false;allToggle.IsEnabled=false;
            durationRow.IsEnabled=false;customRow.IsEnabled=false;pointRow.IsEnabled=false;colorRow.IsEnabled=false;++version;
            SetEditorStatus(Ui.Pick("Сохранение…","Saving…"),Parallel.Muted);
            try
            {
                string name=expected?.Title is string oldTitle&&title.Text==oldTitle?oldTitle:title.Text.Trim();
                Agenda.Entry[] result;
                if(expected==null)
                    result=allDay?await storage.AddAllDay(DateOnly.FromDateTime(first),DateOnly.FromDateTime(last),name,selectedColor):
                        await storage.AddTimed(first,last,name,selectedColor);
                else if(allDay)result=await storage.UpdateAllDay(expected,DateOnly.FromDateTime(first),DateOnly.FromDateTime(last),name,selectedColor);
                else if(pointMode)result=await storage.UpdatePoint(expected,first,name,selectedColor);
                else result=await storage.UpdateTimed(expected,first,last,name,selectedColor);
                Busy(false);RenderEntries(result);CloseOverlay();
            }
            catch(AgendaConflictException)
            {
                // Keep the user's edited input, but never silently overwrite the
                // concurrent change by refreshing the expected revision and retrying.
                conflict=true;SetEditorStatus(Ui.Pick("Событие изменилось. Обновление календаря…","Event changed. Refreshing calendar…"),Parallel.Muted);
                await Refresh();
                conflictMessage=readUnavailable?Ui.Pick("Событие изменилось или удалено. Не удалось обновить календарь. Закройте форму и повторите чтение.","Event changed or was removed. Could not refresh. Close and retry reading the calendar."):
                    Ui.Pick("Событие изменилось или удалено. Календарь обновлён. Закройте форму и откройте событие заново.","Event changed or was removed. Calendar refreshed. Close and reopen the event.");
                ReleaseEditor();save.IsEnabled=false;SetEditorStatus(conflictMessage,Parallel.Danger);
            }
            catch
            {
                ReleaseEditor();Validate(false);SetEditorStatus(Ui.Pick("Не удалось сохранить. Данные не потеряны.","Could not save. Your input is retained."),Parallel.Danger);
            }
            void ReleaseEditor()
            {
                Busy(false);title.IsEnabled=true;fields.IsEnabled=true;allToggle.IsEnabled=true;durationRow.IsEnabled=true;
                customRow.IsEnabled=true;pointRow.IsEnabled=true;colorRow.IsEnabled=true;cancel.IsEnabled=true;
            }
        };
        RefreshMode();Validate(false);
        ShowOverlay(editing?Ui.Pick("Редактировать событие","Edit event"):Ui.Pick("Добавить событие","Add event"),editorHost,title,reflow:FitEditor);
    }

    static TextBox Editor(int maxLength,string name,bool parallel=true)
    {
        var box=new TextBox{MaxLength=maxLength,Height=parallel?34:38,Padding=new(8,3,8,3),FontSize=parallel?13:14,
            Margin=new(0,4,0,10),VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden};
        if(parallel)box.FontFamily=Parallel.Font;AutomationProperties.SetName(box,name);box.GotKeyboardFocus+=(_,_)=>box.BringIntoView();return box;
    }

    static Button TextAction(string text,string hint,Action run)
    {
        var b=new Button{Content=text,ToolTip=hint,Height=24,MinHeight=0,Padding=new(5,0,5,0),FontSize=11,
            FontFamily=Parallel.Font,Foreground=Parallel.Muted,Background=Brushes.Transparent,BorderThickness=new(0)};
        b.SetResourceReference(StyleProperty,"LinearNav");b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");

        AutomationProperties.SetName(b,hint);b.Click+=(_,_)=>run();return b;
    }

    static readonly ControlTemplate RowTemplate=MakeTemplate(false,false,true);
    static ControlTemplate MakeTemplate(bool solid,bool danger,bool stretch)
    {
        var border=new FrameworkElementFactory(typeof(Border),"Face");
        border.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
        border.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding("Background"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        border.SetBinding(Border.BorderBrushProperty,new System.Windows.Data.Binding("BorderBrush"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        border.SetBinding(Border.BorderThicknessProperty,new System.Windows.Data.Binding("BorderThickness"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        border.SetBinding(Border.PaddingProperty,new System.Windows.Data.Binding("Padding"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentSourceProperty,"Content");
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,stretch?HorizontalAlignment.Stretch:HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template=new ControlTemplate(typeof(Button)){VisualTree=border};
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Border.BackgroundProperty,solid?Oled.BrushFrom("#D8D8E0"):danger?Oled.BrushFrom("#3C2025"):Parallel.Fill,"Face"));template.Triggers.Add(hover);
        var pressed=new Trigger{Property=ButtonBase.IsPressedProperty,Value=true};
        pressed.Setters.Add(new Setter(Border.BackgroundProperty,solid?Oled.BrushFrom("#BFC0CA"):Parallel.Selected,"Face"));template.Triggers.Add(pressed);
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45,"Face"));template.Triggers.Add(disabled);
        return template;
    }
    static Button ActionButton(string label,bool solid=false,bool danger=false)
    {
        var b=new Button{Content=label,Height=28,MinHeight=0,Padding=new(9,0,9,0),FontFamily=Parallel.Font,FontSize=11.5,
            Background=solid?Parallel.Ink:danger?Oled.BrushFrom("#2A1619"):Parallel.Fill,Foreground=solid?Brushes.Black:danger?Parallel.Danger:Parallel.Ink,
            BorderBrush=danger?Parallel.Danger:solid?Brushes.Transparent:Oled.BrushFrom("#34343A"),BorderThickness=new(1),
            Template=MakeTemplate(solid,danger,false)};
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");return b;
    }
}
