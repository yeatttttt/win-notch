using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Animation;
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
    TextBlock? shortcutTitle,pinTitle,parallelTimerState,actionError,pinError;
    Button? pinChange,parallelToggle,parallelReset,parallelMore,parallelLess,parallelTimerMode,parallelStopwatchMode;


    TextBox? durationInput;
    Button? thirtyPreset;
    Border? timerPresets;
    bool durationSyncing,durationDirty;
    string? durationError;

    readonly Dictionary<PinnedUtility,Button> routeButtons=new();
    readonly Dictionary<PinnedUtility,TextBlock> routeLabels=new();
    readonly Dictionary<int,Button> presetButtons=new();
    readonly Action<PinnedUtility>? routeOverride;
    PinnedUtility pinnedUtility=PinnedUtility.Timer;
    bool? splitTools;
    bool parallelPresentation,pinBusy,pinRestoreFocus;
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
          <Setter Property="Cursor" Value="Hand"/><Setter Property="FocusVisualStyle" Value="{DynamicResource SectionNavFocus}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
            <Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#323232"/><Setter TargetName="Face" Property="Opacity" Value=".88"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".72"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
    // Shortcut tiles have their own borderless pointer feedback. Timer,
    // Pin and other action controls intentionally keep their existing style.
    static readonly Style ToolTileStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Setter Property="Background" Value="Transparent"/><Setter Property="Foreground" Value="#F5F5F7"/>
          <Setter Property="BorderBrush" Value="Transparent"/><Setter Property="BorderThickness" Value="1"/>
          <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/><Setter Property="FontSize" Value="12"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
            <Border x:Name="Face" Background="Transparent" BorderBrush="Transparent" BorderThickness="{TemplateBinding BorderThickness}" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
    // Coerce rather than overwrite the idle label so active Timer text/color
    // updates remain meaningful even when the pointer stays over its tile.
    sealed class ToolShortcutLabel:TextBlock
    {
        Brush? feedback;
        static ToolShortcutLabel()=>ForegroundProperty.OverrideMetadata(typeof(ToolShortcutLabel),
            new FrameworkPropertyMetadata(Brushes.Black,FrameworkPropertyMetadataOptions.Inherits,null,(d,value)=>((ToolShortcutLabel)d).feedback??value));
        internal void Feedback(Brush? brush){feedback=brush;CoerceValue(ForegroundProperty);}
    }
    internal sealed class ToolShortcutButton:Button
    {
        readonly StackPanel stack;
        readonly System.Windows.Shapes.Path icon;
        readonly ToolShortcutLabel label;
        readonly System.Windows.Shapes.Path hoverIcon;
        readonly ScaleTransform scale=new(1,1);
        internal Brush SemanticBrush{get;}
        internal ToolShortcutButton(PinnedUtility route,StackPanel content,System.Windows.Shapes.Path glyph,TextBlock text)
        {
            stack=content;icon=glyph;label=(ToolShortcutLabel)text;
            var tone=(Color)ColorConverter.ConvertFromString(route switch
            {
                PinnedUtility.Timer=>"#FFAE42",PinnedUtility.Notes=>"#E5C890",PinnedUtility.Dictation=>"#5BE0E2",
                PinnedUtility.Recording=>"#FF6379",PinnedUtility.Qr=>"#B9A2F0",PinnedUtility.Ocr=>"#9CB9FF",
                PinnedUtility.Color=>"#FF8FB6",PinnedUtility.CleanLink=>"#6CC892",_=>"#EFAB85"
            });
            var color=new SolidColorBrush(tone);color.Freeze();SemanticBrush=color;
            // Shape.Stroke affects WPF measure. Use a fixed-size layered glyph
            // and opacity instead, so even fractional DPI cannot move a row.
            var glyphLayer=new Grid{Width=glyph.Width,Height=glyph.Height,HorizontalAlignment=HorizontalAlignment.Center};
            stack.Children.Remove(glyph);glyphLayer.Children.Add(glyph);
            hoverIcon=ToolGlyph(route,glyph.Width);hoverIcon.Stroke=SemanticBrush;hoverIcon.Opacity=0;
            hoverIcon.SetBinding(System.Windows.Shapes.Path.DataProperty,new Binding(nameof(System.Windows.Shapes.Path.Data)){Source=glyph});
            glyphLayer.Children.Add(hoverIcon);stack.Children.Insert(0,glyphLayer);
            Style=ToolTileStyle;Content=stack;MinHeight=60;Padding=new(2,3,2,3);
            HorizontalContentAlignment=HorizontalAlignment.Center;VerticalContentAlignment=VerticalAlignment.Center;
            SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
            ToolTipService.SetIsEnabled(this,false); // UI Automation name remains available.
            stack.RenderTransformOrigin=new(.5,.5);stack.RenderTransform=scale;
            Unloaded+=(_,_)=>PresentFeedback(false,false,false);
            IsVisibleChanged+=(_,_)=>{if(!IsVisible)PresentFeedback(false,false,false);};
        }
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if(label!=null&&e.Property is {} property&&(property==IsMouseOverProperty||property==IsPressedProperty||property==IsEnabledProperty))
                PresentFeedback(IsMouseOver,IsPressed,SystemParameters.ClientAreaAnimation&&IsLoaded&&IsVisible);
        }
        internal void PresentFeedback(bool hovered,bool pressed,bool animate)
        {
            bool highlighted=IsEnabled&&(hovered||pressed);
            icon.Opacity=highlighted?0:1;hoverIcon.Opacity=highlighted?1:0;
            label.Feedback(highlighted?SemanticBrush:null);
            double target=!IsEnabled?1:pressed?.98:hovered?1.035:1;
            void SetScale(DependencyProperty property)
            {
                double from=(double)scale.GetValue(property);scale.BeginAnimation(property,null);scale.SetCurrentValue(property,target);
                if(animate&&Math.Abs(from-target)>.001)scale.BeginAnimation(property,new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(140))
                {FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
            }
            SetScale(ScaleTransform.ScaleXProperty);SetScale(ScaleTransform.ScaleYProperty);
        }
    }
    static readonly Style PinMenuStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="MenuItem">
          <Setter Property="Foreground" Value="#F5F5F7"/><Setter Property="Background" Value="Transparent"/>
          <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/><Setter Property="FontSize" Value="12"/>
          <Setter Property="Padding" Value="9,5"/><Setter Property="FocusVisualStyle" Value="{DynamicResource SectionNavFocus}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="MenuItem">
            <Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="Transparent" BorderThickness="1" CornerRadius="5" Padding="{TemplateBinding Padding}">
              <DockPanel><TextBlock x:Name="Check" DockPanel.Dock="Right" Text="&#x2713;" Visibility="Hidden" Foreground="{DynamicResource Accent}" Margin="10,0,0,0"/>
                <ContentPresenter ContentSource="Header" RecognizesAccessKey="True"/></DockPanel>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True"><Setter TargetName="Check" Property="Visibility" Value="Visible"/></Trigger>
              <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Face" Property="Background" Value="#242424"/></Trigger>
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
    sealed class RecordingLabelConverter:IMultiValueConverter
    {
        public object Convert(object[] values,Type type,object parameter,System.Globalization.CultureInfo culture)
        {
            if(values[0] is not string tag||tag!="\uE71A")return UtilityName(PinnedUtility.Recording);
            string stop=Ui.Pick("Стоп","Stop");
            return values[1] is string text&&text.StartsWith(stop+" ",StringComparison.Ordinal)
                ?stop+"\n"+text[(stop.Length+1)..]:stop;
        }
        public object[] ConvertBack(object value,Type[] types,object parameter,System.Globalization.CultureInfo culture)=>types.Select(_=>Binding.DoNothing).ToArray();
    }
    MultiBinding RecordingLabel()
    {
        var binding=new MultiBinding{Converter=new RecordingLabelConverter()};
        binding.Bindings.Add(new Binding(nameof(Button.Tag)){Source=ScreenRecord});
        binding.Bindings.Add(new Binding(nameof(Button.Content)){Source=ScreenRecord});return binding;
    }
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
        if(!enabled&&PinnedBlocksImplicitClose)return;
        parallelPresentation=enabled;
        if(!enabled)SuspendPinnedView();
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
        foreach(var route in new[]{PinnedUtility.Timer}.Concat(ToolOrder))
        {
            var icon=ToolGlyph(route);
            var label=new ToolShortcutLabel{Text=UtilityName(route),FontFamily=Parallel.Font,FontSize=11,Foreground=Parallel.Muted};
            label.TextWrapping=TextWrapping.Wrap;label.TextTrimming=TextTrimming.None;label.TextAlignment=TextAlignment.Center;label.MinHeight=28;label.LineHeight=14;label.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            label.Margin=new(0,5,0,0);
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            stack.Children.Add(icon);stack.Children.Add(label);
            var button=new ToolShortcutButton(route,stack,icon,label);button.Click+=(_,_)=>DispatchTool(route);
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
            routeButtons.Add(route,button);routeLabels.Add(route,label);
        }
        RebuildShortcutGrid();shortcutSide.Children.Add(parallelShortcuts);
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
        // One large native time field: editable while the countdown is idle,
        // read-only when showing an active countdown or stopwatch.
        durationInput=new TextBox{FontFamily=Parallel.Font,FontSize=37,Width=164,Height=54,TextAlignment=TextAlignment.Center,
            Padding=new(4,0,4,0),Text=FormatDuration(duration),MaxLength=6,VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,6,0,0),Background=Parallel.Fill,
            Foreground=Parallel.Ink,CaretBrush=Parallel.Ink,BorderThickness=new(1)};
        durationInput.Resources["LinearBorder"]=Parallel.Hairline;
        durationInput.PreviewTextInput+=(_,e)=>{if(!DurationEditAllowed(e.Text))e.Handled=true;};
        DataObject.AddPastingHandler(durationInput,(_,e)=>
        {
            try
            {
                if(e.DataObject.GetData(e.FormatToApply) is not string value||!DurationEditAllowed(value))e.CancelCommand();
            }
            catch(Exception){e.CancelCommand();}
        });
        durationInput.TextChanged+=(_,_)=>{if(!durationSyncing&&!durationInput.IsReadOnly){durationDirty=true;durationError=null;}};
        durationInput.LostKeyboardFocus+=(_,_)=>{if(!Active&&!countingUp)CommitDurationInput();};
        durationInput.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter&&!durationInput.IsReadOnly){e.Handled=true;CommitDurationInput();}};
        parallelTimer.Children.Add(durationInput);
        parallelTimerState=Parallel.Text("",11,Parallel.Muted);
        parallelTimerState.TextAlignment=TextAlignment.Center;parallelTimerState.TextWrapping=TextWrapping.Wrap;
        parallelTimerState.TextTrimming=TextTrimming.None;parallelTimerState.MinHeight=16;
        parallelTimerState.Margin=new(0,4,0,0);parallelTimer.Children.Add(parallelTimerState);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,8,0,6)};
        parallelLess=ToolButton("−",()=>Adjust(-1),28,false,true);parallelLess.Margin=new(0,0,4,2);parallelLess.Width=32;
        parallelMore=ToolButton("+",()=>Adjust(1),28,false,true);parallelMore.Margin=new(0,0,8,2);parallelMore.Width=32;
        parallelToggle=ToolButton("",()=>TimerClick(this,new RoutedEventArgs()),28,true);parallelToggle.Margin=new(0,0,4,2);parallelToggle.MinWidth=88;
        parallelReset=ToolButton("",()=>ResetClick(this,new RoutedEventArgs()),28,false,true);parallelReset.MinWidth=58;
        foreach(var b in new[]{parallelLess,parallelMore,parallelToggle,parallelReset})actions.Children.Add(b);
        parallelTimer.Children.Add(actions);
        var bottom=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var presets=timerPresets=new Border{CornerRadius=new(6),Background=Parallel.Fill,Padding=new(2),Margin=new(0,0,0,4),HorizontalAlignment=HorizontalAlignment.Center};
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
        var modes=new Border{CornerRadius=new(6),Background=Parallel.Fill,Padding=new(2),HorizontalAlignment=HorizontalAlignment.Center};
        var modeLine=new StackPanel{Orientation=Orientation.Horizontal};
        parallelTimerMode=ToolButton("",()=>{if(!Active&&countingUp)SwitchClock(this,new RoutedEventArgs());},26);
        parallelStopwatchMode=ToolButton("",()=>{if(!Active&&!countingUp)SwitchClock(this,new RoutedEventArgs());},26);
        parallelTimerMode.MinWidth=70;parallelStopwatchMode.MinWidth=86;
        foreach(var b in new[]{parallelTimerMode,parallelStopwatchMode}){b.FontSize=11;b.Padding=new(6,2,6,2);modeLine.Children.Add(b);}
        modes.Child=modeLine;bottom.Children.Add(modes);parallelTimer.Children.Add(bottom);
        parallelTimer.SizeChanged+=(_,e)=>{if(e.HeightChanged&&parallelPresentation)NotifyToolsHeight();};
    }


    void BuildOtherPane()
    {
        otherPinned=new StackPanel();
        otherPinned.SizeChanged+=(_,e)=>{if(e.HeightChanged&&parallelPresentation)NotifyToolsHeight();};
    }

    void FitParallelTools(double width)
    {
        if(parallelPanes==null||shortcutSide==null||pinSide==null||toolDivider==null||parallelShortcuts==null)return;
        if(width<=0)width=580;
        fittedToolsWidth=width;bool split=width>=530;
        bool timerPin=pinnedUtility==PinnedUtility.Timer;
        // A wide 32% shortcut rail can fit three readable columns; this
        // avoids a tall four-row rail overwhelming a short pinned control.
        parallelShortcuts.Columns=split&&!timerPin?(width>=640?3:2):width<272&&!split?2:4;
        parallelShortcuts.Rows=(shortcutOrder.Count+parallelShortcuts.Columns-1)/parallelShortcuts.Columns;
        if(splitTools==split&&fittedTimerPin==timerPin){PreparePinnedWidth();return;}
        splitTools=split;fittedTimerPin=timerPin;
        parallelPanes.ColumnDefinitions.Clear();parallelPanes.RowDefinitions.Clear();
        if(split)
        {
            parallelPanes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(timerPin?1:.32,GridUnitType.Star)});
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            parallelPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(timerPin?1:.68,GridUnitType.Star)});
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
        PreparePinnedWidth();
    }

    internal double HeightAt(double width)
    {
        if(parallelPanes==null||!parallelPresentation)return 0;
        FitParallelTools(width);EnsurePinnedView(false);PreparePinnedWidth();
        // A newly mounted UserControl must establish its actual template
        // desired size before the shell sizes the outer viewport.
        if(pinnedView is { } view)
        {
            double contentWidth=splitTools==true?Math.Max(1,width*.68-13):Math.Max(1,width);
            view.ApplyTemplate();view.InvalidateMeasure();view.Measure(new Size(contentWidth,double.PositiveInfinity));
            otherPinned?.InvalidateMeasure();pinnedContent?.InvalidateMeasure();
        }
        shortcutSide?.InvalidateMeasure();pinSide?.InvalidateMeasure();parallelPanes.InvalidateMeasure();parallelPanes.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));
        return Math.Ceiling(parallelPanes.DesiredSize.Height)+4;
    }

    internal void ConfigurePinnedUtility(PinnedUtility pin)
    {
        var next=IsPinnable(pin)?pin:PinnedUtility.Timer;
        if(pinnedUtility==next){RefreshPinAvailability();return;}
        if(PinnedBlocksImplicitClose)return;
        ReleasePinnedView();
        int slot=shortcutOrder.IndexOf(next);
        if(slot>=0)shortcutOrder[slot]=pinnedUtility;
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

    internal Func<PinnedUtility,long?>? KeyboardPinSelecting;
    internal Action<long>? KeyboardPinCompleted;
    internal ContextMenu CreatePinMenu()
    {
        var menu=new ContextMenu{Background=Oled.BrushFrom("#1A1A1D"),Foreground=Parallel.Ink,BorderBrush=Parallel.Track,
            BorderThickness=new(1),Padding=new(4),Placement=PlacementMode.Bottom,PlacementTarget=pinChange};
        // The popup has a separate visual root. Capture the current shared visual resources.
        if(TryFindResource("Accent") is Brush accent)menu.Resources["Accent"]=accent;
        if(TryFindResource("SectionNavFocus") is Style focus)menu.Resources["SectionNavFocus"]=focus;
        foreach(var route in new[]{PinnedUtility.Timer}.Concat(ToolOrder.Where(IsPinnable)))
        {
            var item=new MenuItem{Style=PinMenuStyle,Header=UtilityName(route),Tag=route,IsCheckable=true,IsChecked=route==pinnedUtility,
                IsEnabled=!pinBusy&&pinRequested!=null};
            AutomationProperties.SetName(item,UtilityName(route));item.Click+=async (_,_)=>
            {
                long? ticket=KeyboardPinSelecting?.Invoke(route);
                await RequestPinAsync(route);
                if(ticket.HasValue)KeyboardPinCompleted?.Invoke(ticket.Value);
            };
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
        if(!IsPinnable(pin)||pinRequested==null||pinBusy)return false;
        if(pin==pinnedUtility)return true;
        if(!TryLeavePinnedForNavigation(()=>_=RequestPinAsync(pin)))return false;
        var save=pinRequested;pinBusy=true;SetPinError("");RefreshPinAvailability();
        if(otherPinned!=null)otherPinned.IsEnabled=false;
        bool persisted=false,notesSaved=true;
        try
        {
            // Do not unmount a failed editor merely to change its pin.
            if(pinnedView is NoteBook book)notesSaved=await NoteBook.Flush(book);
            if(notesSaved)persisted=await save(pin);
        }
        catch(Exception ex){Trace.TraceWarning(ex.Message);}
        finally {pinBusy=false;if(otherPinned!=null)otherPinned.IsEnabled=true;RefreshPinAvailability();RestorePinFocusAfterSave();}
        if(!notesSaved){SetPinError(Ui.Pick("Не удалось сохранить заметку. Она остаётся открытой.","Could not save the note. It remains open."));return false;}
        if(!persisted){SetPinError(Ui.Pick("Не удалось сохранить выбор. Предыдущая утилита остаётся закреплённой.","Could not save your choice. The previous utility stays pinned."));return false;}
        ConfigurePinnedUtility(pin);return true;
    }

    void DispatchTool(PinnedUtility route)
    {
        if(routeOverride!=null){routeOverride(route);return;}
        if(route==PinnedUtility.Timer){OpenTimerDetail();return;}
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
        if(parallelTimer==null||otherPinned==null||pinTitle==null)return;
        bool isTimer=pinnedUtility==PinnedUtility.Timer;
        pinTitle.Text=isTimer?(countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer)):
            Ui.Pick("Закреплено","Pinned");
        if(ReferenceEquals(parallelTimer.Parent,pinnedContent))parallelTimer.Visibility=isTimer?Visibility.Visible:Visibility.Collapsed;
        otherPinned.Visibility=isTimer?Visibility.Collapsed:Visibility.Visible;
        if(isTimer)ReleasePinnedView();
        else if(IsLoaded&&IsVisible)EnsurePinnedView(false);
        RebuildShortcutGrid();FitParallelTools(fittedToolsWidth);
        RefreshParallelTimer();
    }

    void RefreshParallelLanguage()
    {
        if(shortcutTitle==null)return;
        shortcutTitle.Text=Ui.Pick("Утилиты","Utilities");
        foreach(var route in new[]{PinnedUtility.Timer}.Concat(ToolOrder))
        {
            if(route==PinnedUtility.Recording){BindingOperations.GetMultiBindingExpression(routeLabels[route],TextBlock.TextProperty)?.UpdateTarget();continue;}
            routeLabels[route].Text=UtilityName(route);ToolName(routeButtons[route],UtilityName(route));
        }
        RefreshPinAvailability();RefreshPinnedView();
    }

    void RefreshParallelTimer()
    {
        if(durationInput==null||parallelTimerState==null||parallelToggle==null||parallelReset==null||parallelMore==null||parallelLess==null||
            parallelTimerMode==null||parallelStopwatchMode==null||pinTitle==null)return;
        string time=TimeLabel.Text;
        string toggle=Running?Ui.Pick("Пауза","Pause"):Active?Ui.Pick("Продолжить","Resume"):Ui.Pick("Старт","Start");
        string reset=Ui.Pick("Сброс","Reset");
        parallelTimerState.Text=Running?Ui.Pick("Работает","Running"):Active?Ui.Pick("Пауза","Paused"):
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
        RefreshDurationEditor(time);
        if(pinnedUtility==PinnedUtility.Timer)pinTitle.Text=countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer);
        if(routeLabels.TryGetValue(PinnedUtility.Timer,out var timerLabel)&&routeButtons.TryGetValue(PinnedUtility.Timer,out var timerShortcut))
        {
            string mode=countingUp?Ui.Pick("Секундомер","Stopwatch"):UtilityName(PinnedUtility.Timer);
            timerLabel.Text=mode;timerLabel.Foreground=Active?Parallel.Warning:Parallel.Muted;
            ToolName(timerShortcut,timerLabel.Text);
        }
    }

    bool DurationEditAllowed(string replacement)
    {
        if(durationInput==null||durationInput.IsReadOnly)return false;
        string draft=durationInput.Text.Remove(durationInput.SelectionStart,durationInput.SelectionLength)
            .Insert(durationInput.SelectionStart,replacement);
        if(draft.Length>6||draft.Any(c=>c!=':'&&(c<'0'||c>'9')))return false;
        var parts=draft.Split(':');
        if(parts.Length>2||parts[0].Length>3||
            (parts[0].Length>0&&(!int.TryParse(parts[0],out int minutes)||minutes>180)))return false;
        return parts.Length==1||parts[1].Length<=2&&(parts[1].Length==0||
            int.TryParse(parts[1],out int seconds)&&seconds<=59);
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
            RefreshParallelTimer();NotifyToolsHeight();return false;
        }
        duration=remaining=TimeSpan.FromSeconds(minutes*60+seconds);
        ClearDurationDraft();RefreshTimer();NotifyToolsHeight();return true;
    }
    void RefreshDurationEditor(string time)
    {
        if(durationInput==null||thirtyPreset==null||timerPresets==null)return;
        bool locked=Active||countingUp;
        // A live display is readable and stable, not a second disabled input.
        durationInput.IsReadOnly=locked;durationInput.Focusable=durationInput.IsTabStop=!locked;
        durationInput.Cursor=locked?Cursors.Arrow:Cursors.IBeam;
        durationInput.Background=locked?Brushes.Transparent:Parallel.Fill;
        durationInput.BorderThickness=locked?new(0):new(1);
        durationInput.ToolTip=locked?null:Ui.Pick("Минуты:секунды, например 00:30","Minutes:seconds, for example 00:30");
        AutomationProperties.SetName(durationInput,locked?(countingUp?Ui.Pick("Время секундомера","Stopwatch time"):Ui.Pick("Время таймера","Timer time")):
            Ui.Pick("Длительность таймера, минуты:секунды","Timer duration minutes:seconds"));
        InputField.SetPlaceholder(durationInput,locked?"":"00:30");
        if(!durationDirty||locked)
        {
            durationSyncing=true;
            if(durationInput.Text!=time)durationInput.Text=time;
            durationSyncing=false;
        }
        timerPresets.Visibility=countingUp?Visibility.Collapsed:Visibility.Visible;
        thirtyPreset.Content=Ui.Pick("30 сек","30 sec");ToolName(thirtyPreset,thirtyPreset.Content.ToString()!);
        thirtyPreset.IsEnabled=!Active;thirtyPreset.Background=!countingUp&&duration.TotalSeconds==30?Parallel.Selected:Brushes.Transparent;
        if(durationError!=null&&parallelTimerState!=null)
        {
            parallelTimerState.Text=durationError;parallelTimerState.ToolTip=durationError;parallelTimerState.Foreground=Parallel.Danger;
        }
        else if(parallelTimerState!=null){parallelTimerState.Foreground=Parallel.Muted;parallelTimerState.ToolTip=null;}
    }
}
