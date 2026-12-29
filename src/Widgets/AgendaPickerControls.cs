using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal static class AgendaPalette
{
    internal static Brush Tone(Agenda.EventColor color)=>color switch
    {
        Agenda.EventColor.Teal=>Parallel.Ram,Agenda.EventColor.Green=>Parallel.Positive,
        Agenda.EventColor.Amber=>Parallel.Claude,Agenda.EventColor.Pink=>Parallel.Gpu,
        Agenda.EventColor.Purple=>Parallel.Media,_=>Parallel.Cpu
    };
    internal static string Name(Agenda.EventColor color)=>color switch
    {
        Agenda.EventColor.Teal=>Ui.Pick("Бирюзовый","Teal"),Agenda.EventColor.Green=>Ui.Pick("Зелёный","Green"),
        Agenda.EventColor.Amber=>Ui.Pick("Янтарный","Amber"),Agenda.EventColor.Pink=>Ui.Pick("Розовый","Pink"),
        Agenda.EventColor.Purple=>Ui.Pick("Фиолетовый","Purple"),_=>Ui.Pick("Синий","Blue")
    };
}

// A date/time field is a pair of genuine keyboard-addressable selectors. No
// editable date text, parsing differences, default OS textbox or popup HWND.
internal sealed class AgendaPickerField : Grid
{
    readonly CultureInfo culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
    readonly TextBlock dateLabel=Parallel.Text("",11.5),timeLabel=Parallel.Text("",11.5);
    internal Button DateAction{get;} internal Button TimeAction{get;}
    internal DateTime Value{get;private set;}
    internal event Action? Changed,DateRequested,TimeRequested;
    bool horizontal,allDay;
    internal AgendaPickerField(DateTime value,bool start)
    {
        Value=Minute(value);
        var dateName=start?Ui.Pick("Дата начала","Start date"):Ui.Pick("Дата окончания","End date");
        var timeName=start?Ui.Pick("Время начала","Start time"):Ui.Pick("Время окончания","End time");
        DateAction=MakeSelector("\uE787",dateLabel,dateName);TimeAction=MakeSelector("\uE823",timeLabel,timeName);
        DateAction.Click+=(_,_)=>DateRequested?.Invoke();TimeAction.Click+=(_,_)=>TimeRequested?.Invoke();
        Children.Add(DateAction);Children.Add(TimeAction);Reflow(false);Render();
    }
    static DateTime Minute(DateTime value)=>new(value.Year,value.Month,value.Day,value.Hour,value.Minute,0,DateTimeKind.Unspecified);
    internal void SetValue(DateTime value,bool notify=false)
    {
        value=Minute(value);if(value==Value)return;
        Value=value;Render();if(notify)Changed?.Invoke();
    }
    internal void PickDate(DateTime day)=>SetValue(day.Date.Add(Value.TimeOfDay),true);
    internal void PickTime(TimeOnly time)=>SetValue(Value.Date.Add(time.ToTimeSpan()),true);
    internal void SetAllDay(bool value){allDay=value;Reflow(horizontal);}
    internal void Reflow(bool inline)
    {
        horizontal=inline;ColumnDefinitions.Clear();RowDefinitions.Clear();ColumnDefinitions.Add(new ColumnDefinition());
        RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        if(inline&&!allDay)
        {
            ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(76)});
            SetColumn(TimeAction,2);SetRow(TimeAction,0);TimeAction.Margin=new(0);
        }
        else
        {
            RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});SetColumn(TimeAction,0);SetRow(TimeAction,1);TimeAction.Margin=new(0,4,0,0);
        }
        TimeAction.Visibility=allDay?Visibility.Collapsed:Visibility.Visible;
    }
    void Render()
    {
        dateLabel.Text=Value.ToString("dd MMM yyyy",culture);dateLabel.ToolTip=Value.ToString("D",culture);
        timeLabel.Text=Value.ToString("HH:mm",CultureInfo.InvariantCulture);
        AutomationProperties.SetItemStatus(DateAction,Value.ToString("D",culture));
        AutomationProperties.SetItemStatus(TimeAction,timeLabel.Text);
    }
    static readonly ControlTemplate SelectorTemplate=MakeTemplate();
    static ControlTemplate MakeTemplate()
    {
        var face=new FrameworkElementFactory(typeof(Border),"Face");face.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        face.SetValue(Border.BorderThicknessProperty,new Thickness(1));face.SetValue(Border.BorderBrushProperty,Parallel.Track);
        face.SetValue(Border.BackgroundProperty,Parallel.Fill);face.SetValue(Border.PaddingProperty,new Thickness(6,0,6,0));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));presenter.SetValue(ContentPresenter.ContentSourceProperty,"Content");
        presenter.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);face.AppendChild(presenter);
        var t=new ControlTemplate(typeof(Button)){VisualTree=face};
        var hover=new Trigger{Property=IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Selected,"Face"));t.Triggers.Add(hover);
        var down=new Trigger{Property=ButtonBase.IsPressedProperty,Value=true};down.Setters.Add(new Setter(Border.BorderBrushProperty,Parallel.Muted,"Face"));t.Triggers.Add(down);
        var disabled=new Trigger{Property=IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(OpacityProperty,.45,"Face"));t.Triggers.Add(disabled);return t;
    }
    static Button MakeSelector(string glyph,TextBlock text,string name)
    {
        var row=new DockPanel();var icon=new TextBlock{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=11,
            Foreground=Parallel.Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,5,0)};
        DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);row.Children.Add(text);
        var b=new Button{Content=row,Height=27,MinHeight=0,Padding=new(0),Template=SelectorTemplate,ToolTip=name,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center};
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");AutomationProperties.SetName(b,name);return b;
    }
}

// Compact 24-hour time selector: real WPF list selection is mouse, wheel,
// arrow/Home/End and automation accessible. A single Done applies both lanes;
// Back/Escape leaves the form's previous value intact.
internal sealed class AgendaTimeChooser : StackPanel
{
    internal ListBox Hours{get;} internal ListBox Minutes{get;}
    internal Button Done{get;}
    internal TimeOnly Value=>new(Math.Max(0,Hours.SelectedIndex),Math.Max(0,Minutes.SelectedIndex));
    internal AgendaTimeChooser(TimeOnly value,Action<TimeOnly> picked)
    {
        var lanes=new Grid{Margin=new(0,0,0,8)};
        lanes.ColumnDefinitions.Add(new ColumnDefinition());lanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});lanes.ColumnDefinitions.Add(new ColumnDefinition());
        Hours=MakeLane(24,value.Hour,Ui.Pick("Часы","Hours"));Minutes=MakeLane(60,value.Minute,Ui.Pick("Минуты","Minutes"));
        var hourBox=new StackPanel();hourBox.Children.Add(Parallel.Text(Ui.Pick("Часы","Hours"),11,Parallel.Muted));hourBox.Children.Add(Hours);
        var minuteBox=new StackPanel();minuteBox.Children.Add(Parallel.Text(Ui.Pick("Минуты","Minutes"),11,Parallel.Muted));minuteBox.Children.Add(Minutes);
        Grid.SetColumn(minuteBox,2);lanes.Children.Add(hourBox);lanes.Children.Add(minuteBox);Children.Add(lanes);
        var footer=new DockPanel();var chosen=Parallel.Text(value.ToString("HH:mm",CultureInfo.InvariantCulture),15,Parallel.Ink,true);
        chosen.VerticalAlignment=VerticalAlignment.Center;
        Done=new Button{Content=Ui.Pick("Готово","Done"),Height=28,MinHeight=0,Padding=new(10,0,10,0),FontFamily=Parallel.Font,
            Background=Parallel.Selected,Foreground=Parallel.Ink,FontSize=12};Done.SetResourceReference(StyleProperty,"LinearNav");Done.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(Done,Ui.Pick("Выбрать время","Choose time"));DockPanel.SetDock(Done,Dock.Right);footer.Children.Add(Done);footer.Children.Add(chosen);Children.Add(footer);
        Hours.SelectionChanged+=(_,_)=>{Update();Reveal(Hours);};Minutes.SelectionChanged+=(_,_)=>{Update();Reveal(Minutes);};
        Done.Click+=(_,_)=>{if(Hours.SelectedIndex>=0&&Minutes.SelectedIndex>=0)picked(Value);};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter&&(Hours.IsKeyboardFocusWithin||Minutes.IsKeyboardFocusWithin))
            {e.Handled=true;if(Done.IsEnabled)picked(Value);}};
        void Update(){Done.IsEnabled=Hours.SelectedIndex>=0&&Minutes.SelectedIndex>=0;chosen.Text=Value.ToString("HH:mm",CultureInfo.InvariantCulture);}
        // Native list selection can be changed before its virtualized row is
        // realized (initial value, Home/End, accessibility selection). Reveal
        // the current item after layout, never leave the selected value offscreen.
        void Reveal(ListBox lane,bool focus=false)
        {
            int index=lane.SelectedIndex;if(index<0)return;
            lane.Dispatcher.BeginInvoke(()=>
            {
                if(lane.SelectedIndex!=index)return;
                lane.ApplyTemplate();lane.UpdateLayout();
                // The lanes contain at most 60 tiny fixed rows. Pixel scroll
                // works even in detached WPF/layout before the view is Loaded.
                if(ScrollHost(lane) is {} scroll&&lane.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem selected)
                {
                    var bounds=selected.TransformToAncestor(scroll).TransformBounds(new Rect(0,0,selected.ActualWidth,selected.ActualHeight));
                    if(bounds.Top<0||bounds.Bottom>scroll.ViewportHeight+.5)
                        scroll.ScrollToVerticalOffset(Math.Clamp(index*25d-(scroll.ViewportHeight-25d)/2,0,scroll.ScrollableHeight));
                    scroll.UpdateLayout();
                }
                else lane.ScrollIntoView(lane.SelectedItem);
                if(focus&&lane.IsVisible)
                {
                    if(lane.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row)row.Focus();else lane.Focus();
                }
            },DispatcherPriority.Loaded);
        }
        Loaded+=(_,_)=>{Reveal(Hours,true);Reveal(Minutes);};
        Reveal(Hours,true);Reveal(Minutes);
    }
    static ScrollViewer? ScrollHost(DependencyObject node)
    {
        if(node is ScrollViewer scroll)return scroll;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(ScrollHost(VisualTreeHelper.GetChild(node,i)) is {} child)return child;
        return null;
    }
    static ListBox MakeLane(int count,int index,string name)
    {
        var item=new Style(typeof(ListBoxItem));item.Setters.Add(new Setter(Control.FontFamilyProperty,Parallel.Font));
        item.Setters.Add(new Setter(Control.FontSizeProperty,13d));item.Setters.Add(new Setter(Control.ForegroundProperty,Parallel.Ink));
        item.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.Transparent));item.Setters.Add(new Setter(HeightProperty,25d));
        item.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        item.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));item.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0)));
        var face=new FrameworkElementFactory(typeof(Border),"Face");face.SetValue(Border.CornerRadiusProperty,new CornerRadius(4));
        face.SetValue(Border.BackgroundProperty,Brushes.Transparent);var cp=new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);cp.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);face.AppendChild(cp);
        var template=new ControlTemplate(typeof(ListBoxItem)){VisualTree=face};
        var hover=new Trigger{Property=IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Fill,"Face"));template.Triggers.Add(hover);
        var selected=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};selected.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Selected,"Face"));template.Triggers.Add(selected);
        var keyboard=new Trigger{Property=IsKeyboardFocusedProperty,Value=true};keyboard.Setters.Add(new Setter(Border.BorderBrushProperty,Parallel.Muted,"Face"));keyboard.Setters.Add(new Setter(Border.BorderThicknessProperty,new Thickness(1),"Face"));template.Triggers.Add(keyboard);
        item.Setters.Add(new Setter(Control.TemplateProperty,template));
        var lane=new ListBox{ItemsSource=Enumerable.Range(0,count).Select(n=>n.ToString("00",CultureInfo.InvariantCulture)),SelectedIndex=index,Height=146,
            FontFamily=Parallel.Font,Background=Parallel.Fill,Foreground=Parallel.Ink,BorderBrush=Parallel.Track,BorderThickness=new(1),
            ItemContainerStyle=item,SelectionMode=SelectionMode.Single,Margin=new(0,4,0,0)};
        lane.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)));
        ScrollViewer.SetCanContentScroll(lane,false);
        ScrollViewer.SetHorizontalScrollBarVisibility(lane,ScrollBarVisibility.Disabled);ScrollViewer.SetVerticalScrollBarVisibility(lane,ScrollBarVisibility.Auto);
        AutomationProperties.SetName(lane,name);return lane;
    }
}
