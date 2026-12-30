using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using WinNotch.Settings;

namespace WinNotch.Widgets;

// Detached presentation seam only. A future adapter translates the confirmed
// OnboardingStateStore Session/Result into these immutable view snapshots. The
// page has no preferences, persistence, hotkey, HWND or actual utility access.
internal enum GuideStep { Capsule, Personalize, QuickAccess }
internal enum GuideAction { Next, Back, Done, Skip, Close }
internal sealed record GuideCursor(Guid Id,long Sequence,GuideStep Step);
internal sealed record GuideReply(GuideCursor Cursor,bool Accepted,bool Closed=false);
internal sealed record GuideContext(DockEdge Edge,CollapsedDensity Density,bool HoverToOpen,
    bool PlayerAvailable=false,bool AiAvailable=false,string? GameShortcut=null,bool GameOverlayEnabled=false,
    bool ReplayAvailable=false);

internal sealed class ParallelOnboardingPage:Grid,IDisposable
{
    readonly Func<GuideCursor,GuideAction,Task<GuideReply>> transition;
    readonly Func<bool> ownsPresentation;
    readonly GuideContext context;
    readonly StackPanel body=new();
    readonly ScrollViewer scroller;
    readonly TextBlock counter=Parallel.Text("",11,Parallel.Muted),status=Parallel.Text("",11,Parallel.Danger);
    readonly StackPanel indicators=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Button skip,back,next;
    readonly HashSet<string> demoWidgets=new(StringComparer.Ordinal){"timer","weather"};
    readonly Dictionary<DockEdge,Button> edgeButtons=new();
    readonly Dictionary<CollapsedDensity,Button> densityButtons=new();
    readonly Dictionary<string,Button> widgetButtons=new(StringComparer.Ordinal);
    GuideCursor cursor;
    DockEdge sampleEdge;
    CollapsedDensity sampleDensity;
    Border? sampleCapsule;
    Grid? personalizeChoices;
    FrameworkElement? edgeArea,densityArea;
    bool narrow,busy,closed,dismissQueued,closeSent;
    internal GuideCursor ConfirmedCursor=>cursor;
    internal bool Busy=>busy;
    internal bool Closed=>closed;
    internal Button SkipButton=>skip;
    internal Button BackButton=>back;
    internal Button NextButton=>next;
    internal ScrollViewer ContentScroll=>scroller;
    internal TextBlock StatusText=>status;
    internal DockEdge SampleEdge=>sampleEdge;
    internal CollapsedDensity SampleDensity=>sampleDensity;
    internal IReadOnlyCollection<string> SampleWidgets=>demoWidgets;
    internal event Action? Dismissed,SectionHeightChanged;

    internal ParallelOnboardingPage(GuideCursor initial,GuideContext sample,Func<GuideCursor,GuideAction,Task<GuideReply>> apply,Func<bool>? stillOwned=null)
    {
        if(initial.Id==Guid.Empty||initial.Sequence<0||!Enum.IsDefined(initial.Step))throw new ArgumentException("Confirmed guide state required",nameof(initial));
        cursor=initial;context=sample;transition=apply??throw new ArgumentNullException(nameof(apply));ownsPresentation=stillOwned??(()=>true);
        sampleEdge=sample.Edge is DockEdge.Top or DockEdge.Left or DockEdge.Right?sample.Edge:DockEdge.Top;
        sampleDensity=Enum.IsDefined(sample.Density)?sample.Density:CollapsedDensity.Standard;
        if(sample.PlayerAvailable)demoWidgets.Add("player");
        if(!sample.AiAvailable)demoWidgets.Add("clock");
        Parallel.ApplyHeader(Resources);Margin=new(0,0,0,0);MinWidth=0;
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new());
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new DockPanel{Margin=new(0,0,0,10)};
        counter.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(counter,Dock.Right);header.Children.Add(counter);
        var brand=new StackPanel{Orientation=Orientation.Horizontal};
        var badge=new Grid{Width=17,Height=13,Margin=new(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
        badge.Children.Add(new Border{Background=Parallel.Ink,Height=7,CornerRadius=new(0,0,4,4),VerticalAlignment=VerticalAlignment.Top,Margin=new(1,1,1,0)});
        var stripe=new Border{Width=7,Height=2,CornerRadius=new(1),VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Center};stripe.SetResourceReference(Border.BackgroundProperty,"Accent");badge.Children.Add(stripe);
        brand.Children.Add(badge);brand.Children.Add(Parallel.Text("WinNotch",12,Parallel.Ink,true));header.Children.Add(brand);Children.Add(header);
        scroller=Oled.Scroll(body);scroller.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        SetRow(scroller,1);Children.Add(scroller);
        status.TextWrapping=TextWrapping.Wrap;status.TextTrimming=TextTrimming.None;status.Margin=new(0,4,0,3);status.Visibility=Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);SetRow(status,2);Children.Add(status);
        var footer=new Grid{Margin=new(0,9,0,0)};
        footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});footer.ColumnDefinitions.Add(new());footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        skip=ActionButton(Ui.Pick("Пропустить","Skip"),GuideAction.Skip,false);skip.Background=Brushes.Transparent;skip.BorderBrush=Brushes.Transparent;skip.Padding=new(0,3,7,3);skip.HorizontalAlignment=HorizontalAlignment.Left;
        back=ActionButton(Ui.Pick("Назад","Back"),GuideAction.Back,false);back.MinWidth=56;back.Margin=new(0,0,6,0);
        next=ActionButton(Ui.Pick("Далее","Next"),GuideAction.Next,true);next.MinWidth=57;
        footer.Children.Add(skip);SetColumn(indicators,1);footer.Children.Add(indicators);
        var actions=new StackPanel{Orientation=Orientation.Horizontal};actions.Children.Add(back);actions.Children.Add(next);SetColumn(actions,2);footer.Children.Add(actions);
        SetRow(footer,3);Children.Add(footer);
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;_=DismissAsync();}};
        SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit(e.NewSize.Width);};
        RenderStep();Fit(492);
    }

    Button ActionButton(string caption,GuideAction action,bool primary)
    {
        var b=new Button{Content=caption,MinHeight=29,FontFamily=Parallel.Font,FontSize=12,Padding=new(9,3,9,3),
            Background=primary?Parallel.Ink:Parallel.Fill,Foreground=primary?Brushes.Black:Parallel.Ink,BorderBrush=primary?Brushes.Transparent:Parallel.Track,
            FontWeight=primary?FontWeights.SemiBold:FontWeights.Normal};
        b.Tag=action;b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");AutomationProperties.SetName(b,caption);
        b.Click+=async(_,_)=>await ActAsync((GuideAction)b.Tag);return b;
    }
    static TextBlock Wrap(string value,double size=11.5,bool strong=false,Brush? color=null)
    {
        var t=Parallel.Text(value,size,color??(strong?Parallel.Ink:Parallel.Muted),strong);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;
        return t;
    }
    void Intro(string title,string copy)
    {
        var heading=Wrap(title,21,true);heading.Tag="guide-heading";heading.Margin=new(0,0,0,4);
        body.Children.Add(heading);var lead=Wrap(copy,11.5);lead.Margin=new(0,0,0,12);body.Children.Add(lead);
    }
    static Border Screen(FrameworkElement child)=>new(){Child=child,Height=83,Background=Oled.BrushFrom("#1D242B"),BorderBrush=Parallel.Track,BorderThickness=new(1),CornerRadius=new(7),ClipToBounds=true};
    static Border Bar(Brush fill,double w,double h)=>new(){Background=fill,Width=w,Height=h,CornerRadius=new(1.5),VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,3,0)};
    static FrameworkElement DemoPreview(bool expanded,DockEdge edge)
    {
        var root=new Grid();bool side=edge is DockEdge.Left or DockEdge.Right,right=edge==DockEdge.Right;
        var frame=new Border{Background=Brushes.Black,CornerRadius=side?(right?new(9,0,0,9):new(0,9,9,0)):new(0,0,9,9),
            VerticalAlignment=side?VerticalAlignment.Center:VerticalAlignment.Top,
            HorizontalAlignment=side&&!expanded?(right?HorizontalAlignment.Right:HorizontalAlignment.Left):HorizontalAlignment.Stretch};
        if(expanded)
        {
            frame.Height=60;frame.Margin=side?(right?new(10,0,0,0):new(0,0,10,0)):new(7,0,7,0);
            var column=new StackPanel{Margin=new(8,4,8,4)};
            var nav=new StackPanel{Orientation=Orientation.Horizontal};
            foreach(var text in new[]{"▤","♫","⌁","▢"})
            {
                var cell=new Border{Margin=new(0,0,5,0),Padding=new(1,0,1,1),BorderThickness=new(0,0,0,1)};
                if(text=="⌁")cell.SetResourceReference(Border.BorderBrushProperty,"Accent");
                cell.Child=Parallel.Text(text,8,text=="⌁"?Parallel.Ink:Parallel.Muted);nav.Children.Add(cell);
            }
            column.Children.Add(nav);
            var summary=new DockPanel{Margin=new(0,4,0,0)};
            var bars=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            bars.Children.Add(Bar(Parallel.Cpu,5,6));bars.Children.Add(Bar(Parallel.Ram,5,10));bars.Children.Add(Bar(Parallel.Gpu,5,8));DockPanel.SetDock(bars,Dock.Right);summary.Children.Add(bars);
            summary.Children.Add(Parallel.Text(Ui.Pick("Система","System"),8.5,Parallel.Ink,true));column.Children.Add(summary);
            column.Children.Add(Parallel.Text("CPU · RAM",7.5,Parallel.Muted));frame.Child=column;
        }
        else if(side)
        {
            frame.Width=32;frame.Height=57;
            var sample=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            var metricBars=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};metricBars.Children.Add(Bar(Parallel.Cpu,2,7));metricBars.Children.Add(Bar(Parallel.Ram,2,4));sample.Children.Add(metricBars);
            sample.Children.Add(new TextBlock{Text="◷",FontSize=9,Foreground=Parallel.Warning,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,3,0,0)});
            sample.Children.Add(Parallel.Text("04:28",7,Parallel.Ink));frame.Child=sample;
        }
        else
        {
            frame.Height=27;frame.Margin=new(9,0,9,0);frame.Child=Parallel.Text("◷ 04:28   15:05",8.5,Parallel.Ink);
            ((TextBlock)frame.Child).TextAlignment=TextAlignment.Center;((TextBlock)frame.Child).VerticalAlignment=VerticalAlignment.Center;
        }
        root.Children.Add(frame);return Screen(root);
    }
    static StackPanel PreviewColumn(string caption,FrameworkElement preview)
    {
        var column=new StackPanel();var label=Parallel.Text(caption,10.5,Parallel.Muted);label.TextAlignment=TextAlignment.Center;label.Margin=new(0,0,0,4);
        column.Children.Add(label);column.Children.Add(preview);return column;
    }
    void BuildCapsule()
    {
        Intro(Ui.Pick("WinNotch рядом","WinNotch is right there"),context.HoverToOpen?
            Ui.Pick("Клик по капсуле открывает разделы, по виджету — его раздел. Можно также навести курсор.","Click the capsule for sections, a widget for its section. Hover to open is enabled."):
            Ui.Pick("Клик по капсуле открывает разделы, по виджету — его раздел. Наведение включается в настройках.","Click the capsule for sections, a widget for its section. Hover can be enabled in Settings."));
        var row=new Grid();row.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=new(36)});row.ColumnDefinitions.Add(new(){Width=new(1.2,GridUnitType.Star)});
        row.Children.Add(PreviewColumn(Ui.Pick("Свёрнутая","Collapsed"),DemoPreview(false,sampleEdge)));
        var arrow=Parallel.Text("→",19,Parallel.Ink);arrow.SetResourceReference(TextBlock.ForegroundProperty,"Accent");arrow.VerticalAlignment=VerticalAlignment.Center;arrow.HorizontalAlignment=HorizontalAlignment.Center;SetColumn(arrow,1);row.Children.Add(arrow);
        var opened=PreviewColumn(Ui.Pick("Развёрнутая","Expanded"),DemoPreview(true,sampleEdge));SetColumn(opened,2);row.Children.Add(opened);body.Children.Add(row);
        var hint=Wrap(Ui.Pick("Предпросмотр · пример интерфейса","Preview · example interface"),10.5);hint.HorizontalAlignment=HorizontalAlignment.Right;hint.Margin=new(0,4,0,0);body.Children.Add(hint);
    }
    static FrameworkElement MonitorGlyph(DockEdge edge)
    {
        var grid=new Grid{Width=31,Height=24,HorizontalAlignment=HorizontalAlignment.Center};
        grid.Children.Add(new Border{Height=18,VerticalAlignment=VerticalAlignment.Top,Margin=new(2,1,2,0),BorderBrush=Parallel.Muted,BorderThickness=new(1.3),CornerRadius=new(3)});
        grid.Children.Add(new Border{Width=12,Height=1.5,Background=Parallel.Muted,VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,0,0,1)});
        var line=new Border{Tag="demo-edge",Background=Parallel.Muted,Width=edge==DockEdge.Top?12:2.5,Height=edge==DockEdge.Top?2.5:10,CornerRadius=new(1),
            VerticalAlignment=edge==DockEdge.Top?VerticalAlignment.Top:VerticalAlignment.Center,
            HorizontalAlignment=edge==DockEdge.Top?HorizontalAlignment.Center:edge==DockEdge.Left?HorizontalAlignment.Left:HorizontalAlignment.Right,
            Margin=edge==DockEdge.Top?new(0,1,0,0):new(2,0,2,4)};grid.Children.Add(line);return grid;
    }
    Button SampleButton(FrameworkElement content,string name,Action click)
    {
        var button=new Button{Content=content,MinHeight=30,Padding=new(5,3,5,3),Background=Parallel.Fill,BorderThickness=new(0),FontFamily=Parallel.Font,FontSize=11};
        button.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");AutomationProperties.SetName(button,name);
        AutomationProperties.SetHelpText(button,Ui.Pick("Только пример, настройки не изменяются","Preview only; no settings changes"));
        button.Click+=(_,_)=>{if(!busy&&!closed){if(CanPresent())click();else _=DismissAsync();}};return button;
    }
    static FrameworkElement NamedChoice(FrameworkElement visual,string caption)
    {
        var col=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};col.Children.Add(visual);
        var text=Parallel.Text(caption,10.5,Parallel.Ink);text.TextAlignment=TextAlignment.Center;col.Children.Add(text);
        col.Children.Add(new Border{Tag="selection",Width=13,Height=2,CornerRadius=new(1),Visibility=Visibility.Hidden,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,2,0,0)});return col;
    }
    static void SetChoice(Button button,bool selected,string description)
    {
        button.Background=selected?Parallel.Selected:Parallel.Fill;
        if(button.Content is StackPanel column&&column.Children.OfType<Border>().LastOrDefault(x=>Equals(x.Tag,"selection")) is Border line)
        {line.SetResourceReference(Border.BackgroundProperty,"Accent");line.Visibility=selected?Visibility.Visible:Visibility.Hidden;}
        if(button.Content is StackPanel choice&&choice.Children.OfType<Grid>().SelectMany(g=>g.Children.OfType<Border>()).FirstOrDefault(b=>Equals(b.Tag,"demo-edge")) is Border edgeMark)
        {
            if(selected)edgeMark.SetResourceReference(Border.BackgroundProperty,"Accent");else edgeMark.Background=Parallel.Muted;
        }
        AutomationProperties.SetName(button,description+" · "+(selected?Ui.Pick("выбрано в примере","selected in preview"):Ui.Pick("не выбрано в примере","not selected in preview")));
    }
    static string EdgeName(DockEdge edge)=>edge switch{DockEdge.Left=>Ui.Pick("Слева","Left"),DockEdge.Right=>Ui.Pick("Справа","Right"),_=>Ui.Pick("Верх","Top")};
    static string DensityName(CollapsedDensity value)=>value switch{CollapsedDensity.Compact=>"S",CollapsedDensity.Standard=>"M",_=>"L"};
    static string DetailName(CollapsedDensity value)=>value switch{CollapsedDensity.Compact=>Ui.Pick("значки","icons"),CollapsedDensity.Standard=>Ui.Pick("значения","values"),_=>Ui.Pick("детали","details")};
    static string WidgetName(string id)=>id switch{"player"=>Ui.Pick("Плеер","Player"),"timer"=>Ui.Pick("Таймер","Timer"),"weather"=>Ui.Pick("Погода","Weather"),"ai"=>"AI Usage",_=>Ui.Pick("Часы","Clock")};
    void BuildPersonalize()
    {
        Intro(Ui.Pick("Настройте капсулу под себя","Make the capsule yours"),Ui.Pick("Расположение, размер, виджеты и блокировка — в настройках.","Location, size, widgets and position lock are in Settings."));
        edgeButtons.Clear();densityButtons.Clear();widgetButtons.Clear();
        personalizeChoices=new Grid();var edges=new StackPanel();var sizes=new StackPanel();edgeArea=edges;densityArea=sizes;
        var loc=Wrap(Ui.Pick("Расположение","Position"),10.5);loc.Margin=new(0,0,0,4);edges.Children.Add(loc);
        var edgeRow=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=3};
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        {
            var button=SampleButton(NamedChoice(MonitorGlyph(edge),EdgeName(edge)),EdgeName(edge),()=>{sampleEdge=edge;RefreshExample();});button.Margin=new(0,0,4,0);button.Tag=edge;edgeButtons[edge]=button;edgeRow.Children.Add(button);
        }
        edges.Children.Add(edgeRow);
        var size=Wrap(Ui.Pick("Размер","Size"),10.5);size.Margin=new(0,0,0,4);sizes.Children.Add(size);
        var sizeRow=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=3};
        foreach(var density in new[]{CollapsedDensity.Compact,CollapsedDensity.Standard,CollapsedDensity.Detailed})
        {
            var button=SampleButton(NamedChoice(Parallel.Text(DensityName(density),12,Parallel.Ink,true),DetailName(density)),DensityName(density)+" · "+DetailName(density),()=>{sampleDensity=density;RefreshExample();});button.Margin=new(0,0,3,0);button.Tag=density;densityButtons[density]=button;sizeRow.Children.Add(button);
        }
        sizes.Children.Add(sizeRow);sampleCapsule=new Border{CornerRadius=new(5),Height=26,BorderBrush=Parallel.Track,BorderThickness=new(1),Background=Brushes.Black,Margin=new(0,4,0,0),HorizontalAlignment=HorizontalAlignment.Left};sizes.Children.Add(sampleCapsule);
        personalizeChoices.Children.Add(edges);personalizeChoices.Children.Add(sizes);body.Children.Add(personalizeChoices);
        body.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,8,0,5)});
        var modules=new WrapPanel{Orientation=Orientation.Horizontal};var caption=Wrap(Ui.Pick("Виджеты","Widgets"),10.5);caption.VerticalAlignment=VerticalAlignment.Center;caption.Margin=new(0,0,6,0);modules.Children.Add(caption);
        var ids=new List<string>();if(context.PlayerAvailable)ids.Add("player");ids.Add("timer");ids.Add("weather");if(context.AiAvailable)ids.Add("ai");else ids.Add("clock");
        foreach(string id in ids)
        {
            var label=Parallel.Text(WidgetName(id),11,Parallel.Ink);var button=SampleButton(label,WidgetName(id),()=>{if(!demoWidgets.Add(id))demoWidgets.Remove(id);RefreshExample();});
            button.MinHeight=25;button.Margin=new(0,0,4,4);button.Tag=id;widgetButtons[id]=button;modules.Children.Add(button);
        }
        body.Children.Add(modules);
        var note=Wrap(Ui.Pick("Только пример. Виджеты капсулы и видимость разделов настраиваются отдельно.","Preview only. Capsule widgets and visible sections are configured separately."),10.5);note.Margin=new(0,2,0,0);body.Children.Add(note);
        RefreshExample();FitPersonalize();
    }
    void FitPersonalize()
    {
        if(personalizeChoices==null||edgeArea==null||densityArea==null)return;
        var grid=personalizeChoices;grid.RowDefinitions.Clear();grid.ColumnDefinitions.Clear();
        if(narrow)
        {
            grid.ColumnDefinitions.Add(new());grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            SetRow(edgeArea,0);SetColumn(edgeArea,0);SetRow(densityArea,1);SetColumn(densityArea,0);edgeArea.Margin=new(0,0,0,6);densityArea.Margin=new(0);
        }
        else
        {
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.ColumnDefinitions.Add(new(){Width=new(1.03,GridUnitType.Star)});grid.ColumnDefinitions.Add(new());
            SetRow(edgeArea,0);SetColumn(edgeArea,0);SetRow(densityArea,0);SetColumn(densityArea,1);edgeArea.Margin=new(0,0,10,0);densityArea.Margin=new(10,0,0,0);
        }
    }
    void RefreshExample()
    {
        foreach(var (edge,button) in edgeButtons)SetChoice(button,edge==sampleEdge,EdgeName(edge));
        foreach(var (density,button) in densityButtons)SetChoice(button,density==sampleDensity,DensityName(density)+" · "+DetailName(density));
        foreach(var (id,button) in widgetButtons)
        {
            bool selected=demoWidgets.Contains(id);button.Background=selected?Parallel.Selected:Parallel.Fill;
            if(button.Content is TextBlock label)label.Text=(selected?"✓ ":"+ ")+WidgetName(id);
            AutomationProperties.SetName(button,WidgetName(id)+" · "+(selected?Ui.Pick("в примере","in preview"):Ui.Pick("не в примере","not in preview")));
        }
        if(sampleCapsule!=null)
        {
            bool icons=sampleDensity==CollapsedDensity.Compact,details=sampleDensity==CollapsedDensity.Detailed;
            var parts=new List<string>();
            if(demoWidgets.Contains("player"))parts.Add(details?Ui.Pick("♫ Плеер","♫ Player"):"♫");
            if(demoWidgets.Contains("timer"))parts.Add(icons?"◷":details?Ui.Pick("Таймер 04:28","Timer 04:28"):"◷ 04:28");
            if(demoWidgets.Contains("weather"))parts.Add(icons?"☀":"☀ −9°");
            if(demoWidgets.Contains("ai"))parts.Add(icons?"Ⅱ":"AI"); // no invented provider quota
            if(demoWidgets.Contains("clock"))parts.Add(icons?"◇":"15:05");
            string text=parts.Count==0?"—":string.Join("  ",parts);
            var label=Parallel.Text(text,9,Parallel.Ink);label.VerticalAlignment=VerticalAlignment.Center;label.TextAlignment=TextAlignment.Center;label.TextWrapping=TextWrapping.Wrap;label.Margin=new(8,0,8,0);sampleCapsule.Child=label;
        }
    }
    static FrameworkElement GuideRow(string glyph,string heading,string desc,string? shortcut=null)
    {
        var row=new DockPanel{Margin=new(0,0,0,5)};
        var icon=Parallel.Text(glyph,14,Parallel.Ink);icon.Width=23;icon.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
        if(!string.IsNullOrWhiteSpace(shortcut))
        {
            var key=Wrap(shortcut,11,true);key.MaxWidth=104;key.TextAlignment=TextAlignment.Center;
            var chip=new Border{Background=Parallel.Fill,BorderBrush=Parallel.Track,BorderThickness=new(1),CornerRadius=new(5),Padding=new(5,3,5,3),Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center,Child=key};
            DockPanel.SetDock(chip,Dock.Right);row.Children.Add(chip);
        }
        var col=new StackPanel();col.Children.Add(Wrap(heading,12,true));col.Children.Add(Wrap(desc,10.5));row.Children.Add(col);return row;
    }
    void BuildQuickAccess()
    {
        Intro(Ui.Pick("Быстрый доступ","Quick access"),Ui.Pick("Шестерёнка открывает настройки. Быстрые действия находятся в своих разделах.","The gear opens Settings. Quick actions live in their own sections."));
        body.Children.Add(GuideRow("⚙",Ui.Pick("Настройки","Settings"),Ui.Pick("Внешний вид, виджеты и поведение","Appearance, widgets and behavior")));
        body.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,1,0,5)});
        var privacy=Wrap(Ui.Pick("Автосбор буфера обмена включён по умолчанию. Чувствительный текст без метки исключения может остаться в памяти до выхода из WinNotch. Отключить автосбор можно в разделе «Язык и данные» настроек.",
            "Clipboard auto-capture is on by default. Sensitive text without an exclusion flag may stay in memory until you quit WinNotch. Disable auto-capture in Settings → Language & data."),11.5);
        privacy.Tag="clipboard-privacy-disclosure";privacy.Margin=new(0,0,0,7);body.Children.Add(privacy);
        body.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,1,0,5)});
        if(!string.IsNullOrWhiteSpace(context.GameShortcut))
        {
            body.Children.Add(GuideRow("◷",Ui.Pick("Горячая клавиша в игре","Game overlay shortcut"),context.GameOverlayEnabled?
                Ui.Pick("Только для игрового виджета; комбинация из настроек.","Game overlay only; binding from Settings."):
                Ui.Pick("Игровой виджет выключен. Включается отдельно в настройках.","Game overlay is off. Enable separately in Settings."),context.GameShortcut));
        }
        else body.Children.Add(GuideRow("◷",Ui.Pick("Таймер","Timer"),Ui.Pick("Утилиты → Таймер. Запускается только по вашему действию.","Utilities → Timer. Starts only when you choose.")));
        body.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,1,0,5)});
        body.Children.Add(context.ReplayAvailable?GuideRow("↶",Ui.Pick("Повторить обучение","Show tutorial again"),Ui.Pick("Настройки → Справка → Обучение","Settings → Help → Tutorial")):
            GuideRow("ⓘ",Ui.Pick("Только знакомство","Just a preview"),Ui.Pick("Настройки остаются без изменений.","Your settings remain unchanged.")));
    }
    void Fit(double width)
    {
        bool small=width<405;if(narrow==small)return;narrow=small;
        if(body.Children.OfType<TextBlock>().FirstOrDefault(t=>Equals(t.Tag,"guide-heading")) is TextBlock heading)heading.FontSize=narrow?18:21;
        if(cursor.Step==GuideStep.Personalize)FitPersonalize();
    }
    void RenderStep()
    {
        body.Children.Clear();personalizeChoices=null;sampleCapsule=null;edgeArea=densityArea=null;
        switch(cursor.Step){case GuideStep.Capsule:BuildCapsule();break;case GuideStep.Personalize:BuildPersonalize();break;default:BuildQuickAccess();break;}
        if(body.Children.OfType<TextBlock>().FirstOrDefault(t=>Equals(t.Tag,"guide-heading")) is TextBlock heading)heading.FontSize=narrow?18:21;
        scroller.ScrollToTop();counter.Text=$"{(int)cursor.Step+1} / 3";AutomationProperties.SetName(counter,Ui.Pick($"Шаг {(int)cursor.Step+1} из 3",$"Step {(int)cursor.Step+1} of 3"));
        indicators.Children.Clear();for(int i=0;i<3;i++)
        {
            var line=new Border{Width=14,Height=2,CornerRadius=new(1),Background=Parallel.Track,Margin=new(2,0,2,0),IsHitTestVisible=false};if(i==(int)cursor.Step)line.SetResourceReference(Border.BackgroundProperty,"Accent");indicators.Children.Add(line);
        }
        UpdateActions();SectionHeightChanged?.Invoke();
    }
    void UpdateActions()
    {
        skip.IsEnabled=!busy&&!closed;back.Visibility=cursor.Step==GuideStep.Capsule?Visibility.Collapsed:Visibility.Visible;back.IsEnabled=!busy&&!closed;
        next.IsEnabled=!busy&&!closed;next.Tag=cursor.Step==GuideStep.QuickAccess?GuideAction.Done:GuideAction.Next;
        next.Content=cursor.Step==GuideStep.QuickAccess?Ui.Pick("Готово","Done"):Ui.Pick("Далее","Next");AutomationProperties.SetName(next,(string)next.Content);
        foreach(var b in edgeButtons.Values.Concat(densityButtons.Values).Concat(widgetButtons.Values))b.IsEnabled=!busy&&!closed;
    }
    void Feedback(bool error)
    {
        status.Text=error?Ui.Pick("Не удалось обновить обучение. Повторите или закройте.","Could not update tutorial. Retry or close."):"";
        status.Visibility=error?Visibility.Visible:Visibility.Collapsed;SectionHeightChanged?.Invoke();
    }
    static bool ValidChange(GuideCursor before,GuideAction action,GuideReply? result)
    {
        if(result is not{Accepted:true,Closed:false,Cursor:{}}||result.Cursor.Id!=before.Id||result.Cursor.Sequence!=before.Sequence+1)return false;
        return action switch{GuideAction.Next=>(int)result.Cursor.Step==(int)before.Step+1,GuideAction.Back=>(int)result.Cursor.Step==(int)before.Step-1,_=>false};
    }
    static bool ValidClose(GuideCursor before,GuideAction action,GuideReply? result)=>result is{Accepted:true,Closed:true,Cursor:{}}&&result.Cursor.Id==before.Id&&
        result.Cursor.Sequence>=before.Sequence&&action is GuideAction.Skip or GuideAction.Done;
    bool CanPresent(){try{return ownsPresentation();}catch{return false;}}
    internal async Task ActAsync(GuideAction action)
    {
        if(action==GuideAction.Close){await DismissAsync();return;}
        if(closed||busy||!Enum.IsDefined(action)||(action==GuideAction.Next&&cursor.Step==GuideStep.QuickAccess)||
            (action==GuideAction.Back&&cursor.Step==GuideStep.Capsule)||(action==GuideAction.Done&&cursor.Step!=GuideStep.QuickAccess))return;
        if(!CanPresent()){await DismissAsync();return;}
        busy=true;Feedback(false);UpdateActions();GuideCursor expected=cursor;GuideReply? reply=null;
        try{reply=await transition(expected,action);}catch{ /* no raw persistence/path errors in this view */ }
        bool changed=ValidChange(expected,action,reply),terminal=ValidClose(expected,action,reply);
        if(changed)cursor=reply!.Cursor;
        busy=false;
        // An adapter result can be queued on the Dispatcher just as its host
        // retires or changes route. Recheck immediately before publishing.
        if(!closed&&!CanPresent()){dismissQueued=true;Retire();}
        if(closed)
        {
            // Escape already retired the visible view. The only possible next
            // callback is Close on our latest confirmed cursor, never a new
            // view or an unrelated Session carried by a stale/conflict reply.
            if(dismissQueued&&!terminal)await SendCloseAsync();return;
        }
        if(terminal){closeSent=true;Retire();return;}
        if(changed)RenderStep();else{Feedback(true);UpdateActions();}
    }
    void Retire()
    {
        if(closed)return;closed=true;UpdateActions();Dismissed?.Invoke();
    }
    async Task SendCloseAsync()
    {
        if(closeSent)return;closeSent=true;
        try{await transition(cursor,GuideAction.Close);}catch{ /* dismissal remains safe */ }
    }
    internal async Task DismissAsync()
    {
        if(closed)return;dismissQueued=busy;Retire();if(!busy)await SendCloseAsync();
    }
    internal double HeightAt(double width)
    {
        Fit(width);Measure(new Size(Math.Max(1,width),double.PositiveInfinity));return Math.Max(narrow?270:250,Math.Ceiling(DesiredSize.Height));
    }
    public void Dispose()=>_=DismissAsync();
}