using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;

namespace WinNotch.Widgets;

// Stable persisted values. The preference owner controls saving; this view
// never changes settings or invokes a utility merely because it was pinned.
internal enum PinnedUtility { Timer=0, Notes=1, Dictation=2, Recording=3, Qr=4, Ocr=5, Color=6, CleanLink=7, Screenshot=8 }

public partial class ToolsPanel
{
    static readonly PinnedUtility[] ToolOrder=[PinnedUtility.Notes,PinnedUtility.Dictation,PinnedUtility.Recording,PinnedUtility.Qr,
        PinnedUtility.Ocr,PinnedUtility.Color,PinnedUtility.CleanLink,PinnedUtility.Screenshot];
    Grid? parallelPanes;
    ScrollViewer? parallelScroll;
    UniformGrid? parallelShortcuts;
    StackPanel? shortcutSide,pinSide,pinnedContent,parallelTimer,otherPinned;
    Border? toolDivider;
    TextBlock? shortcutTitle,pinTitle,parallelClock,parallelTimerState,otherTitle,actionError,pinError,miniClock;
    Button? pinChange,parallelToggle,parallelReset,parallelMore,parallelLess,parallelTimerMode,parallelStopwatchMode,otherOpen,miniToggle,miniReset;
    StackPanel? miniTimer;
    StackPanel? durationEditor;
    TextBox? durationInput;
    Button? thirtyPreset;
    TextBlock? durationHint;
    bool durationSyncing,durationDirty;
    string? durationError;
    System.Windows.Shapes.Path? otherIcon;
    readonly Dictionary<PinnedUtility,Button> routeButtons=new();
    readonly Dictionary<PinnedUtility,TextBlock> routeLabels=new();
    readonly Dictionary<int,Button> presetButtons=new();
    readonly Action<PinnedUtility>? routeOverride;
    PinnedUtility pinnedUtility=PinnedUtility.Timer;
    bool? splitTools;
    bool parallelPresentation,pinBusy,miniTimerShown,pinRestoreFocus;
    Func<PinnedUtility,Task<bool>>? pinRequested;
    internal event Action? SectionHeightChanged;
    internal event Func<PinnedUtility,Task<bool>>? PinRequested
    {
        add { pinRequested+=value; RefreshPinAvailability(); }
        remove { pinRequested-=value; RefreshPinAvailability(); }
    }

    // Only the detached synthetic fixture supplies this route boundary. The
    // normal constructor continues through the real Toolbox/Capsule actions.
    internal ToolsPanel(Action<PinnedUtility> routeForFixture,Action? timerFinishedSound=null):this(timerFinishedSound??(()=>{}))=>routeOverride=routeForFixture;

    internal PinnedUtility CurrentPin=>pinnedUtility;
    internal bool ParallelToolsSplit=>splitTools==true;

    static readonly Style ToolButtonStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Setter Property="Background" Value="Transparent"/><Setter Property="Foreground" Value="#F5F5F7"/>
          <Setter Property="BorderBrush" Value="Transparent"/><Setter Property="BorderThickness" Value="1"/>
          <Setter Property="Padding" Value="7,3"/><Setter Property="Margin" Value="0"/>
          <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/><Setter Property="FontSize" Value="12"/>
          <Setter Property="Cursor" Value="Hand"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
            <Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#323232"/><Setter TargetName="Face" Property="Opacity" Value=".88"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".72"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#0A84FF"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
    static readonly Style PinMenuStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="MenuItem">
          <Setter Property="Foreground" Value="#F5F5F7"/><Setter Property="Background" Value="Transparent"/>
          <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/><Setter Property="FontSize" Value="12"/>
          <Setter Property="Padding" Value="9,5"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="MenuItem">
            <Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="Transparent" BorderThickness="1" CornerRadius="5" Padding="{TemplateBinding Padding}">
              <DockPanel><TextBlock x:Name="Check" DockPanel.Dock="Right" Text="&#x2713;" Visibility="Hidden" Foreground="#0A84FF" Margin="10,0,0,0"/>
                <ContentPresenter ContentSource="Header" RecognizesAccessKey="True"/></DockPanel>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True"><Setter TargetName="Check" Property="Visibility" Value="Visible"/></Trigger>
              <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Face" Property="Background" Value="#242424"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#0A84FF"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    static string UtilityName(PinnedUtility tool)=>tool switch
    {
        PinnedUtility.Timer=>Ui.Pick("Таймер","Timer"), PinnedUtility.Notes=>Ui.Pick("Заметки","Notes"),
        PinnedUtility.Dictation=>Ui.Pick("Диктовка","Dictation"), PinnedUtility.Recording=>Ui.Pick("Запись экрана","Recording"),
        PinnedUtility.Qr=>Ui.Pick("QR-код","QR code"), PinnedUtility.Ocr=>Ui.Pick("Текст с фото","OCR"),
        PinnedUtility.Color=>Ui.Pick("Пипетка","Color picker"), PinnedUtility.CleanLink=>Ui.Pick("Очистить ссылку","Clean link"),
        PinnedUtility.Screenshot=>Ui.Pick("Снимок экрана","Screenshot"), _=>Ui.Pick("Таймер","Timer")
    };

    static Geometry ToolGeometry(PinnedUtility tool)=>Geometry.Parse(tool switch
    {
        PinnedUtility.Notes=>"M6 3H18V21H6Z M9 8H15 M9 12H15 M9 16H13",
        PinnedUtility.Dictation=>"M9 5A3 3 0 0 1 15 5V11A3 3 0 0 1 9 11Z M6 10V11A6 6 0 0 0 18 11V10 M12 17V21 M9 21H15",
        PinnedUtility.Recording=>"M12 3A9 9 0 1 0 12 21A9 9 0 1 0 12 3 M12 8A4 4 0 1 0 12 16A4 4 0 1 0 12 8",
        PinnedUtility.Qr=>"M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H17V17H14Z M21 14V17 M17 21H21V18",
        PinnedUtility.Ocr=>"M3 8V3H8 M16 3H21V8 M21 16V21H16 M8 21H3V16 M7 9H17 M7 13H17 M7 17H13",
        PinnedUtility.Color=>"M14 4L20 10 M13 5L19 11 M15 7L4 18V21H7L18 10 M15 7L18 4A2 2 0 0 1 21 7L18 10",
        PinnedUtility.CleanLink=>"M10 15L14 11 M9 16L7 18A4 4 0 0 1 1 12L5 8A4 4 0 0 1 11 8 M15 8L17 6A4 4 0 0 1 23 12L19 16A4 4 0 0 1 13 16",
        PinnedUtility.Screenshot=>"M3 4H21V17H3Z M8 21H16 M12 17V21",
        _=>"M12 3A9 9 0 1 0 12 21A9 9 0 1 0 12 3 M12 7V12L15 14"
    });

    static System.Windows.Shapes.Path ToolGlyph(PinnedUtility tool,double size=21)=>new()
    {
        Data=ToolGeometry(tool),Width=size,Height=size,Stretch=Stretch.Uniform,Stroke=Parallel.Muted,StrokeThickness=1.5,
        StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false
    };

    static Button ToolButton(object content,Action click,double height=28,bool primary=false,bool border=false)
    {
        var b=new Button{Style=ToolButtonStyle,Content=content,MinHeight=height,HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center,Background=primary?Parallel.Ink:Brushes.Transparent,
            Foreground=primary?Brushes.Black:Parallel.Ink,BorderBrush=border?Parallel.Track:Brushes.Transparent};
        b.Click+=(_,_)=>click();
        return b;
    }
    static void ToolName(FrameworkElement control,string name)
    { AutomationProperties.SetName(control,name);control.ToolTip=name; }

    // The existing ScreenRecord tag is changed by the real capture lifecycle.
    // Label the idle shortcut explicitly as screen recording, not dictation.
    sealed class RecordingLabelConverter:IValueConverter
    {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>
            value is string tag&&tag=="\uE71A"?Ui.Pick("Стоп","Stop"):UtilityName(PinnedUtility.Recording);
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
    Binding RecordingLabel()=>new(nameof(Button.Tag)){Source=ScreenRecord,Converter=new RecordingLabelConverter()};
    static void StyleRecordingIcon(System.Windows.Shapes.Path icon,Button source)
    {
        var style=new Style(typeof(System.Windows.Shapes.Path));
        style.Setters.Add(new Setter(System.Windows.Shapes.Path.DataProperty,ToolGeometry(PinnedUtility.Recording)));
        style.Setters.Add(new Setter(System.Windows.Shapes.Path.StrokeProperty,Parallel.Muted));
        var active=new DataTrigger{Binding=new Binding(nameof(Button.Tag)){Source=source},Value="\uE71A"};
        active.Setters.Add(new Setter(System.Windows.Shapes.Path.DataProperty,Geometry.Parse("M5 5H19V19H5Z")));
        active.Setters.Add(new Setter(System.Windows.Shapes.Path.StrokeProperty,Parallel.Danger));
        style.Triggers.Add(active);icon.ClearValue(System.Windows.Shapes.Path.DataProperty);icon.ClearValue(System.Windows.Shapes.Path.StrokeProperty);icon.Style=style;
    }

    void ConfigureParallelPresentation(bool enabled)
    {
        parallelPresentation=enabled;
        if(enabled&&parallelPanes==null)BuildParallelTools();
        LegacyScroll.Visibility=enabled?Visibility.Collapsed:Visibility.Visible;
        if(parallelScroll!=null)parallelScroll.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
        MinHeight=enabled?0:192;
        if(enabled){RefreshParallelLanguage();RefreshParallelTimer();RefreshPinAvailability();}
    }

    void BuildParallelTools()
    {
        parallelPanes=new Grid{Margin=new(0,0,0,2)};
        shortcutSide=new StackPanel();
        shortcutTitle=Parallel.Text(Ui.Pick("Утилиты","Utilities"),15,Parallel.Ink,true);
        shortcutTitle.Margin=new(0,0,0,8);shortcutSide.Children.Add(shortcutTitle);
        parallelShortcuts=new UniformGrid{Columns=4,Rows=2};
        foreach(var route in ToolOrder)
        {
            var icon=ToolGlyph(route);
            var label=Parallel.Text(UtilityName(route),11,Parallel.Muted);
            label.TextWrapping=TextWrapping.Wrap;label.TextTrimming=TextTrimming.None;label.TextAlignment=TextAlignment.Center;label.MinHeight=28;label.LineHeight=14;label.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            label.Margin=new(0,5,0,0);
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            stack.Children.Add(icon);stack.Children.Add(label);
            var button=ToolButton(stack,()=>DispatchTool(route),60);
            button.Tag=route;button.Padding=new(2,3,2,3);
            if(route==PinnedUtility.Recording)
            {
                label.SetBinding(TextBlock.TextProperty,RecordingLabel());
                StyleRecordingIcon(icon,ScreenRecord);
                button.SetBinding(IsEnabledProperty,new Binding(nameof(Button.IsEnabled)){Source=ScreenRecord});
                button.SetBinding(ToolTipProperty,new Binding(nameof(Button.ToolTip)){Source=ScreenRecord});
                button.SetBinding(AutomationProperties.NameProperty,new Binding(nameof(TextBlock.Text)){Source=label});
            }
            else ToolName(button,UtilityName(route));
            routeButtons.Add(route,button);routeLabels.Add(route,label);parallelShortcuts.Children.Add(button);
        }
        shortcutSide.Children.Add(parallelShortcuts);
        actionError=Parallel.Text("",11,Parallel.Danger);
        actionError.TextWrapping=TextWrapping.Wrap;actionError.TextTrimming=TextTrimming.None;actionError.Margin=new(0,6,0,0);
        actionError.SetBinding(TextBlock.TextProperty,new Binding(nameof(TextBlock.Text)){Source=Status});
        var errorStyle=new Style(typeof(TextBlock));errorStyle.Setters.Add(new Setter(VisibilityProperty,Visibility.Visible));
        errorStyle.Triggers.Add(new DataTrigger{Binding=new Binding(nameof(TextBlock.Text)){Source=Status},Value="",Setters={new Setter(VisibilityProperty,Visibility.Collapsed)}});
        actionError.Style=errorStyle;shortcutSide.Children.Add(actionError);

        toolDivider=new Border{Background=Parallel.Hairline};
        pinSide=new StackPanel();
        var header=new DockPanel{Margin=new(0,0,0,5),LastChildFill=true};
        pinChange=ToolButton("",ShowPinMenu,25);pinChange.Foreground=Parallel.Muted;pinChange.FontSize=10.5;pinChange.Padding=new(3,2,3,2);pinChange.MinWidth=84;
        DockPanel.SetDock(pinChange,Dock.Right);header.Children.Add(pinChange);
        pinTitle=Parallel.Text("",15,Parallel.Ink,true);pinTitle.VerticalAlignment=VerticalAlignment.Center;
        header.Children.Add(pinTitle);pinSide.Children.Add(header);
        pinnedContent=new StackPanel();pinSide.Children.Add(pinnedContent);
        pinError=Parallel.Text("",11,Parallel.Danger);pinError.TextWrapping=TextWrapping.Wrap;pinError.TextTrimming=TextTrimming.None;
        pinError.Margin=new(0,6,0,0);pinError.Visibility=Visibility.Collapsed;pinSide.Children.Add(pinError);
        BuildTimerPane();BuildOtherPane();
        pinnedContent.Children.Add(parallelTimer!);pinnedContent.Children.Add(otherPinned!);
        parallelPanes.Children.Add(shortcutSide);parallelPanes.Children.Add(toolDivider);parallelPanes.Children.Add(pinSide);
        parallelScroll=Oled.Scroll(parallelPanes);parallelScroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        PresentationRoot.Children.Add(parallelScroll);
        parallelPanes.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitParallelTools(e.NewSize.Width);};
        FitParallelTools(580);RefreshPinnedView();
    }

    void BuildTimerPane()
    {
        parallelTimer=new StackPanel();
        parallelClock=Parallel.Text("25:00",40,Parallel.Ink);
        parallelClock.TextAlignment=TextAlignment.Center;parallelClock.Margin=new(0,6,0,0);
        AutomationProperties.SetName(parallelClock,Ui.Pick("Время таймера","Timer time"));
        parallelTimer.Children.Add(parallelClock);
        parallelTimerState=Parallel.Text("",11,Parallel.Muted);
        parallelTimerState.TextAlignment=TextAlignment.Center;parallelTimer.Children.Add(parallelTimerState);
        durationEditor=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,6,0,0)};
        durationHint=Parallel.Text(Ui.Pick("Мин:сек","mm:ss"),10.5,Parallel.Muted);durationHint.Margin=new(0,0,5,0);durationHint.VerticalAlignment=VerticalAlignment.Center;
        durationEditor.Children.Add(durationHint);
        durationInput=new TextBox{FontFamily=Parallel.Font,FontSize=12,Width=68,MinHeight=26,TextAlignment=TextAlignment.Center,
            Padding=new(3,2,3,2),Text=FormatDuration(duration),MaxLength=7,VerticalContentAlignment=VerticalAlignment.Center};
        durationInput.ToolTip=Ui.Pick("Минуты:секунды, например 00:30","Minutes:seconds, for example 00:30");
        AutomationProperties.SetName(durationInput,Ui.Pick("Длительность таймера, минуты:секунды","Timer duration minutes:seconds"));
        durationInput.TextChanged+=(_,_)=>{if(!durationSyncing){durationDirty=true;durationError=null;}};
        durationInput.LostKeyboardFocus+=(_,_)=>{if(!Active&&!countingUp)CommitDurationInput();};
        durationInput.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;CommitDurationInput();}};
        durationEditor.Children.Add(durationInput);parallelTimer.Children.Add(durationEditor);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,10,0,6)};
        parallelLess=ToolButton("−",()=>Adjust(-1),27,true);parallelLess.Background=Brushes.Transparent;
        parallelLess.Foreground=Parallel.Ink;parallelLess.BorderBrush=Parallel.Track;parallelLess.Margin=new(0,0,4,2);parallelLess.MinWidth=28;
        parallelToggle=ToolButton("",()=>TimerClick(this,new RoutedEventArgs()),27,true);parallelToggle.Margin=new(0,0,4,2);parallelToggle.MinWidth=64;
        parallelMore=ToolButton("+",()=>Adjust(1),27,false,true);parallelMore.Margin=new(0,0,4,2);parallelMore.MinWidth=28;
        parallelReset=ToolButton("",()=>ResetClick(this,new RoutedEventArgs()),27);parallelReset.Foreground=Parallel.Muted;
        foreach(var b in new[]{parallelLess,parallelToggle,parallelMore,parallelReset})actions.Children.Add(b);
        parallelTimer.Children.Add(actions);
        var bottom=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var presets=new Border{CornerRadius=new(6),Background=Parallel.Fill,Padding=new(2),Margin=new(0,0,4,3)};
        var presetLine=new WrapPanel{Orientation=Orientation.Horizontal};
        thirtyPreset=ToolButton("",()=>{
            if(Active)return;if(countingUp)SwitchClock(this,new RoutedEventArgs());
            duration=remaining=TimeSpan.FromSeconds(30);ClearDurationDraft();TimerClick(this,new RoutedEventArgs());
        },24);
        thirtyPreset.FontSize=10.5;thirtyPreset.Padding=new(5,2,5,2);thirtyPreset.Margin=new(0,0,1,0);presetLine.Children.Add(thirtyPreset);
        foreach(var minute in new[]{5,15,25})
        {
            var b=ToolButton("",()=>{if(!Active){var sender=new Button{CommandParameter=minute.ToString(System.Globalization.CultureInfo.InvariantCulture)};Preset(sender,new RoutedEventArgs());}},24);
            b.CommandParameter=minute.ToString(System.Globalization.CultureInfo.InvariantCulture);b.FontSize=10.5;b.Padding=new(5,2,5,2);b.Margin=new(0,0,1,0);
            presetButtons.Add(minute,b);presetLine.Children.Add(b);
        }
        presets.Child=presetLine;bottom.Children.Add(presets);
        var modes=new Border{CornerRadius=new(6),Background=Parallel.Fill,Padding=new(2),Margin=new(0,0,0,3)};
        var modeLine=new StackPanel{Orientation=Orientation.Horizontal};
        parallelTimerMode=ToolButton("",()=>{if(!Active&&countingUp)SwitchClock(this,new RoutedEventArgs());},24);
        parallelStopwatchMode=ToolButton("",()=>{if(!Active&&!countingUp)SwitchClock(this,new RoutedEventArgs());},24);
        foreach(var b in new[]{parallelTimerMode,parallelStopwatchMode}){b.FontSize=10.5;b.Padding=new(5,2,5,2);modeLine.Children.Add(b);}
        modes.Child=modeLine;bottom.Children.Add(modes);parallelTimer.Children.Add(bottom);
    }

    void BuildOtherPane()
    {
        otherPinned=new StackPanel();
        var main=new StackPanel{MinHeight=117,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,15,0,5)};
        otherIcon=ToolGlyph(PinnedUtility.Notes,30);main.Children.Add(otherIcon);
        otherTitle=Parallel.Text("",15,Parallel.Ink,true);otherTitle.TextAlignment=TextAlignment.Center;otherTitle.TextWrapping=TextWrapping.Wrap;
        otherTitle.TextTrimming=TextTrimming.None;otherTitle.Margin=new(0,7,0,5);main.Children.Add(otherTitle);
        otherOpen=ToolButton("",()=>DispatchTool(pinnedUtility),28,true);otherOpen.HorizontalAlignment=HorizontalAlignment.Center;
        otherOpen.Padding=new(10,4,10,4);main.Children.Add(otherOpen);otherPinned.Children.Add(main);
        miniTimer=new StackPanel{Visibility=Visibility.Collapsed,Margin=new(0,8,0,0)};
        miniTimer.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,0,0,6)});
        var line=new DockPanel{LastChildFill=true};
        miniReset=ToolButton("",()=>ResetClick(this,new RoutedEventArgs()),26);DockPanel.SetDock(miniReset,Dock.Right);
        miniToggle=ToolButton("",()=>TimerClick(this,new RoutedEventArgs()),26,false,true);DockPanel.SetDock(miniToggle,Dock.Right);
        line.Children.Add(miniReset);line.Children.Add(miniToggle);
        miniClock=Parallel.Text("",12,Parallel.Warning);miniClock.VerticalAlignment=VerticalAlignment.Center;miniClock.TextWrapping=TextWrapping.Wrap;
        line.Children.Add(miniClock);miniTimer.Children.Add(line);otherPinned.Children.Add(miniTimer);
    }

    void FitParallelTools(double width)
    {
        if(parallelPanes==null||shortcutSide==null||pinSide==null||toolDivider==null||parallelShortcuts==null)return;
        if(width<=0)width=580;
        bool split=width>=530;
        parallelShortcuts.Columns=width<272&&!split?2:4;parallelShortcuts.Rows=ToolOrder.Length/parallelShortcuts.Columns;
        if(splitTools==split)return;
        splitTools=split;
        parallelPanes.ColumnDefinitions.Clear();parallelPanes.RowDefinitions.Clear();
        if(split)
        {
            parallelPanes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            Grid.SetRow(shortcutSide,0);Grid.SetColumn(shortcutSide,0);Grid.SetRow(toolDivider,0);Grid.SetColumn(toolDivider,1);
            Grid.SetRow(pinSide,0);Grid.SetColumn(pinSide,2);
            shortcutSide.Margin=new(0,0,12,0);pinSide.Margin=new(12,0,0,0);
            toolDivider.Width=1;toolDivider.Height=double.NaN;toolDivider.Margin=new(0,0,0,0);
        }
        else
        {
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition());
            parallelPanes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});parallelPanes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
            parallelPanes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(shortcutSide,0);Grid.SetColumn(shortcutSide,0);Grid.SetRow(toolDivider,1);Grid.SetColumn(toolDivider,0);
            Grid.SetRow(pinSide,2);Grid.SetColumn(pinSide,0);
            shortcutSide.Margin=new(0,0,0,8);pinSide.Margin=new(0,8,0,0);
            toolDivider.Width=double.NaN;toolDivider.Height=1;toolDivider.Margin=new(0,0,0,0);
        }
    }

    internal double HeightAt(double width)
    {
        if(parallelPanes==null||!parallelPresentation)return 0;
        FitParallelTools(width);shortcutSide?.InvalidateMeasure();pinSide?.InvalidateMeasure();parallelPanes.InvalidateMeasure();parallelPanes.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));
        return Math.Ceiling(parallelPanes.DesiredSize.Height)+4;
    }

    internal void ConfigurePinnedUtility(PinnedUtility pin)
    {
        var next=Enum.IsDefined(pin)?pin:PinnedUtility.Timer;
        if(pinnedUtility==next){RefreshPinAvailability();return;}
        pinnedUtility=next;RefreshPinnedView();NotifyToolsHeight();
    }

    void RefreshPinAvailability()
    {
        if(pinChange==null)return;
        pinChange.Visibility=pinRequested==null?Visibility.Collapsed:Visibility.Visible;pinChange.IsEnabled=pinRequested!=null&&!pinBusy;
        pinChange.Content=pinBusy?Ui.Pick("Сохраняем…","Saving…"):Ui.Pick("Сменить","Pin / change");
        ToolName(pinChange,Ui.Pick("Выбрать закреплённую утилиту","Change pinned utility"));
    }

    void SetPinError(string text)
    {
        if(pinError==null)return;
        bool changed=pinError.Text!=text;pinError.Text=text;pinError.Visibility=text.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(changed)NotifyToolsHeight();
    }

    void NotifyToolsHeight(){pinSide?.InvalidateMeasure();parallelPanes?.InvalidateMeasure();parallelScroll?.InvalidateMeasure();InvalidateMeasure();if(parallelPresentation)SectionHeightChanged?.Invoke();}

    internal ContextMenu CreatePinMenu()
    {
        var menu=new ContextMenu{Background=Oled.BrushFrom("#1A1A1D"),Foreground=Parallel.Ink,BorderBrush=Parallel.Track,
            BorderThickness=new(1),Padding=new(4),Placement=PlacementMode.Bottom,PlacementTarget=pinChange};
        foreach(var route in new[]{PinnedUtility.Timer}.Concat(ToolOrder))
        {
            var item=new MenuItem{Style=PinMenuStyle,Header=UtilityName(route),Tag=route,IsCheckable=true,IsChecked=route==pinnedUtility,
                IsEnabled=!pinBusy&&pinRequested!=null};
            AutomationProperties.SetName(item,UtilityName(route));item.Click+=async (_,_)=>await RequestPinAsync(route);
            menu.Items.Add(item);
        }
        menu.Closed+=(_,_)=>{if(!pinBusy){pinRestoreFocus=false;if(pinChange is {IsVisible:true,IsEnabled:true})pinChange.Focus();}};
        return menu;
    }

    void ShowPinMenu()
    {
        if(pinChange==null||pinRequested==null||pinBusy)return;
        var menu=CreatePinMenu();pinRestoreFocus=true;pinChange.ContextMenu=menu;menu.IsOpen=true;
    }

    void RestorePinFocusAfterSave()
    {
        if(!pinRestoreFocus)return;pinRestoreFocus=false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
        {
            if(pinChange is not {IsVisible:true,IsEnabled:true}||!parallelPresentation)return;
            var current=Keyboard.FocusedElement;
            if(current==null||current==pinChange||current is MenuItem||current is ContextMenu)pinChange.Focus();
        }));
    }
    internal async Task<bool> RequestPinAsync(PinnedUtility pin)
    {
        if(!Enum.IsDefined(pin)||pinRequested==null||pinBusy)return false;
        if(pin==pinnedUtility)return true;
        var save=pinRequested;pinBusy=true;SetPinError("");RefreshPinAvailability();
        bool persisted=false;
        try { persisted=await save(pin); }
        catch(Exception ex){Trace.TraceWarning(ex.Message);}
        finally {pinBusy=false;RefreshPinAvailability();RestorePinFocusAfterSave();}
        if(!persisted){SetPinError(Ui.Pick("Не удалось сохранить выбор. Предыдущая утилита остаётся закреплённой.","Could not save your choice. The previous utility stays pinned."));return false;}
        ConfigurePinnedUtility(pin);return true;
    }

    void DispatchTool(PinnedUtility route)
    {
        if(route==PinnedUtility.Timer)return;
        if(routeOverride!=null){routeOverride(route);return;}
        var e=new RoutedEventArgs();
        switch(route)
        {
            case PinnedUtility.Notes: NotesClick(this,e);break;
            case PinnedUtility.Dictation: VoiceClick(this,e);break;
            case PinnedUtility.Recording: ScreenRecord.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,ScreenRecord));break;
            case PinnedUtility.Qr: QrClick(this,e);break;
            case PinnedUtility.Ocr: OcrClick(this,e);break;
            case PinnedUtility.Color: ColorClick(this,e);break;
            case PinnedUtility.CleanLink: LinkClick(this,e);break;
            case PinnedUtility.Screenshot: SnipClick(this,e);break;
        }
    }

    void RefreshPinnedView()
    {
        if(parallelTimer==null||otherPinned==null||pinTitle==null||otherTitle==null||otherIcon==null||otherOpen==null)return;
        bool isTimer=pinnedUtility==PinnedUtility.Timer;
        pinTitle.Text=isTimer?(countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer)):UtilityName(pinnedUtility);
        parallelTimer.Visibility=isTimer?Visibility.Visible:Visibility.Collapsed;
        otherPinned.Visibility=isTimer?Visibility.Collapsed:Visibility.Visible;
        otherTitle.Text=pinnedUtility==PinnedUtility.Dictation?Ui.Pick("Голосовая заметка","Voice note"):""; otherTitle.Visibility=otherTitle.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        otherIcon.Style=null;otherIcon.Data=ToolGeometry(pinnedUtility);otherIcon.Stroke=Parallel.Muted;
        otherOpen.ClearValue(ContentControl.ContentProperty);otherOpen.ClearValue(AutomationProperties.NameProperty);
        otherOpen.ClearValue(IsEnabledProperty);otherOpen.ClearValue(ToolTipProperty);
        if(pinnedUtility==PinnedUtility.Recording)
        {
            StyleRecordingIcon(otherIcon,ScreenRecord);
            otherOpen.SetBinding(ContentControl.ContentProperty,RecordingLabel());
            otherOpen.SetBinding(AutomationProperties.NameProperty,new Binding(nameof(Button.Content)){Source=otherOpen});
            otherOpen.SetBinding(IsEnabledProperty,new Binding(nameof(Button.IsEnabled)){Source=ScreenRecord});
            otherOpen.SetBinding(ToolTipProperty,new Binding(nameof(Button.ToolTip)){Source=ScreenRecord});
        }
        else
        {
            string label=pinnedUtility==PinnedUtility.Screenshot?Ui.Pick("Открыть Ножницы","Open Snipping Tool"):Ui.Pick("Открыть","Open");
            otherOpen.Content=label;ToolName(otherOpen,label+" · "+UtilityName(pinnedUtility));
        }
        RefreshParallelTimer();
    }

    void RefreshParallelLanguage()
    {
        if(shortcutTitle==null)return;
        shortcutTitle.Text=Ui.Pick("Утилиты","Utilities");
        foreach(var route in ToolOrder)
        {
            if(route==PinnedUtility.Recording){routeLabels[route].GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();continue;}
            routeLabels[route].Text=UtilityName(route);ToolName(routeButtons[route],UtilityName(route));
        }
        RefreshPinAvailability();RefreshPinnedView();
    }

    void RefreshParallelTimer()
    {
        if(parallelClock==null||parallelTimerState==null||parallelToggle==null||parallelReset==null||parallelMore==null||parallelLess==null||
            parallelTimerMode==null||parallelStopwatchMode==null||pinTitle==null||miniTimer==null||miniClock==null||miniToggle==null||miniReset==null)return;
        string time=TimeLabel.Text;
        string toggle=Running?Ui.Pick("Пауза","Pause"):Active?Ui.Pick("Продолжить","Resume"):Ui.Pick("Старт","Start");
        string reset=Ui.Pick("Сброс","Reset");
        parallelClock.Text=time;AutomationProperties.SetName(parallelClock,countingUp?Ui.Pick("Время секундомера","Stopwatch time"):Ui.Pick("Время таймера","Timer time"));parallelTimerState.Text=Running?Ui.Pick("Работает","Running"):Active?Ui.Pick("Пауза","Paused"):
            !countingUp&&remaining==TimeSpan.Zero?Ui.Pick("Время вышло","Time's up"):Ui.Pick("Готов","Ready");
        parallelToggle.Content=toggle;ToolName(parallelToggle,toggle);parallelReset.Content=reset;ToolName(parallelReset,reset);
        parallelMore.IsEnabled=parallelLess.IsEnabled=!countingUp;parallelMore.Visibility=parallelLess.Visibility=countingUp?Visibility.Collapsed:Visibility.Visible;ToolName(parallelMore,Ui.Pick("Добавить минуту","Add minute"));ToolName(parallelLess,Ui.Pick("Убрать минуту","Subtract minute"));
        parallelTimerMode.Content=Ui.Pick("Таймер","Timer");parallelStopwatchMode.Content=Ui.Pick("Секундомер","Stopwatch");
        ToolName(parallelTimerMode,parallelTimerMode.Content.ToString()!);ToolName(parallelStopwatchMode,parallelStopwatchMode.Content.ToString()!);
        parallelTimerMode.Background=countingUp?Brushes.Transparent:Parallel.Selected;parallelStopwatchMode.Background=countingUp?Parallel.Selected:Brushes.Transparent;
        parallelTimerMode.IsEnabled=parallelStopwatchMode.IsEnabled=!Active;
        foreach(var (minutes,b) in presetButtons)
        {
            string label=minutes+Ui.Pick(" мин"," min");b.Content=label;ToolName(b,label);
            b.IsEnabled=!Active;b.Background=!countingUp&&duration.TotalMinutes==minutes?Parallel.Selected:Brushes.Transparent;
        }
        RefreshDurationEditor();
        if(pinnedUtility==PinnedUtility.Timer)pinTitle.Text=countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer);
        bool showMini=pinnedUtility!=PinnedUtility.Timer&&Active;
        miniTimer.Visibility=showMini?Visibility.Visible:Visibility.Collapsed;
        miniClock.Text=(countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer))+" · "+time;
        miniToggle.Content=toggle;ToolName(miniToggle,toggle);miniReset.Content=reset;ToolName(miniReset,reset);
        if(miniTimerShown!=showMini){miniTimerShown=showMini;NotifyToolsHeight();}
    }

    static string FormatDuration(TimeSpan value)=>$"{(int)value.TotalMinutes:00}:{value.Seconds:00}";
    void ClearDurationDraft(){durationDirty=false;durationError=null;}
    internal bool CommitDurationInput()
    {
        if(durationInput==null||countingUp||Active||!durationDirty)return true;
        var parts=durationInput.Text.Trim().Split(':');
        if(parts.Length!=2||!int.TryParse(parts[0],out int minutes)||!int.TryParse(parts[1],out int seconds)||
            minutes<0||minutes>180||seconds<0||seconds>59||minutes*60+seconds is <1 or >10800)
        {
            durationError=Ui.Pick("Введите мин:сек (00:01–180:00)","Use mm:ss (00:01–180:00)");
            RefreshParallelTimer();return false;
        }
        duration=remaining=TimeSpan.FromSeconds(minutes*60+seconds);
        ClearDurationDraft();RefreshTimer();return true;
    }
    void RefreshDurationEditor()
    {
        if(durationEditor==null||durationInput==null||durationHint==null||thirtyPreset==null)return;
        durationEditor.Visibility=countingUp?Visibility.Collapsed:Visibility.Visible;
        durationInput.IsEnabled=!Active;
        durationHint.Text=Ui.Pick("Мин:сек","mm:ss");
        durationInput.ToolTip=Ui.Pick("Минуты:секунды, например 00:30","Minutes:seconds, for example 00:30");
        AutomationProperties.SetName(durationInput,Ui.Pick("Длительность таймера, минуты:секунды","Timer duration minutes:seconds"));
        if(!durationDirty){durationSyncing=true;durationInput.Text=FormatDuration(duration);durationSyncing=false;}
        thirtyPreset.Content=Ui.Pick("30 сек","30 sec");ToolName(thirtyPreset,thirtyPreset.Content.ToString()!);
        thirtyPreset.IsEnabled=!Active;thirtyPreset.Background=!countingUp&&duration.TotalSeconds==30?Parallel.Selected:Brushes.Transparent;
        if(durationError!=null&&parallelTimerState!=null)
        {
            parallelTimerState.Text=durationError;parallelTimerState.ToolTip=durationError;parallelTimerState.Foreground=Parallel.Danger;
        }
        else if(parallelTimerState!=null){parallelTimerState.Foreground=Parallel.Muted;parallelTimerState.ToolTip=null;}
    }
}