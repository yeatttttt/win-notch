using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using WinNotch.Widgets;
using Parallel=WinNotch.Widgets.Parallel;

namespace WinNotch.Settings;

public partial class Options
{
    internal enum Category { Appearance,Collapsed,Sections,Behavior,Game,Language,Updates,Help }
    readonly Dictionary<Category,StackPanel> categories=[];
    readonly Dictionary<Category,(Button Button,Border Rail)> categoryButtons=[];
    Grid? settingsBody,collapsedGroups;
    Border? categoryRule,collapsedRule;
    ScrollViewer? categorySidebar,categoryScroll;
    ComboBox? categorySelector;
    Border? categoryContent;
    StackPanel? collapsedLeft,collapsedRight;
    TextBlock? footerState;
    bool settingsNarrow,settingsLayoutReady,collapsedStacked,syncCategory;
    Category category;
    internal bool ParallelPresentation=>previous.SectionFirst;
    internal Category CurrentCategory=>category;
    internal double SettingsWidth=>category==Category.Collapsed?760:620;
    internal event Action? SectionHeightChanged;

    string CategoryLabel(Category value)=>value switch
    {
        Category.Appearance=>Ui.Pick("Внешний вид","Appearance"),Category.Collapsed=>Ui.Pick("Капсула","Collapsed"),
        Category.Sections=>Ui.Pick("Разделы","Sections"),Category.Behavior=>Ui.Pick("Поведение","Behavior"),
        Category.Game=>Ui.Pick("Игровой оверлей","Game overlay"),Category.Language=>Ui.Pick("Язык и данные","Language & data"),
        Category.Help=>Ui.Pick("Справка","Help"),
        _=>Ui.Pick("Обновления","Updates")
    };
    static void Detach(FrameworkElement element)
    {
        if(element.Parent is Panel old)old.Children.Remove(element);
        else if(element.Parent is Decorator host)host.Child=null;
        else if(element.Parent is ContentControl owner)owner.Content=null;
    }
    static void Move(Panel target,FrameworkElement element,Thickness? margin=null)
    {
        Detach(element);if(margin is Thickness m)element.Margin=m;target.Children.Add(element);
    }
    static TextBlock Caption(string text)=>Parallel.Text(text,11,Parallel.Muted);
    static TextBlock Heading(string text)=>Parallel.Text(text,15,Parallel.Ink,true);
    StackPanel CategoryPanel(Category value,string? title=null)
    {
        var panel=new StackPanel{Margin=new(0,0,0,4)};
        panel.Children.Add(Heading(title??CategoryLabel(value)));
        ((FrameworkElement)panel.Children[0]).Margin=new(0,0,0,10);
        categories[value]=panel;return panel;
    }
    void AddRow(Panel panel,FrameworkElement label,FrameworkElement value)
    {
        Detach(label);Detach(value);label.Margin=new(0);value.Margin=new(0);
        panel.Children.Add(new SettingsRow(label,value){Margin=new(0,0,0,7)});
    }
    void AddRow(Panel panel,string title,FrameworkElement value)=>AddRow(panel,Parallel.Text(title,12),value);
    static Style ToggleStyle()
    {
        return (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
          <Setter Property="Foreground" Value="#F5F5F7"/>
          <Setter Property="FontSize" Value="12"/>
          <Setter Property="MinHeight" Value="27"/><Setter Property="FocusVisualStyle" Value="{DynamicResource SectionNavFocus}"/><Setter Property="HorizontalAlignment" Value="Stretch"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
           <Grid Background="Transparent">
            <TextBlock Text="{TemplateBinding Content}" TextWrapping="Wrap" Foreground="{TemplateBinding Foreground}" Margin="0,3,40,3" VerticalAlignment="Center"/>
            <Border x:Name="Track" Background="#323232" Width="28" Height="16" CornerRadius="8" HorizontalAlignment="Right" VerticalAlignment="Center" BorderThickness="1" BorderBrush="Transparent">
             <Ellipse x:Name="Thumb" Height="12" Width="12" Fill="#BFC0C6" Margin="2,0" HorizontalAlignment="Left"/>
            </Border>
           </Grid>
           <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True"><Setter TargetName="Track" Property="Background" Value="{DynamicResource Accent}"/><Setter TargetName="Thumb" Property="HorizontalAlignment" Value="Right"/><Setter TargetName="Thumb" Property="Fill" Value="White"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".48"/></Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Track" Property="BorderBrush" Value="#929298"/></Trigger>
           </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
    }
    // Dedicated overlay metric checkbox, matching the approved 12 DIP sample.
    // The full label remains the hit target; the vector check never touches
    // the rounded square perimeter, at either integer or fractional DPI.
    static Style GameMetricCheckStyle()=>(Style)XamlReader.Parse("""
       <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
        <Setter Property="Foreground" Value="#F5F5F7"/><Setter Property="FontSize" Value="12"/>
        <Setter Property="MinHeight" Value="24"/><Setter Property="HorizontalAlignment" Value="Stretch"/>
        <Setter Property="Cursor" Value="Hand"/><Setter Property="FocusVisualStyle" Value="{DynamicResource SectionNavFocus}"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
         <Grid Background="Transparent">
          <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
          <Border x:Name="Box" Width="12" Height="12" CornerRadius="3" Background="#121212" BorderThickness="1" BorderBrush="#484950" VerticalAlignment="Center" Margin="0,0,6,0">
           <Path x:Name="Tick" Visibility="Hidden" Width="10" Height="10" Data="M2,5 L4,7 L8,3" Stroke="#101010" StrokeThickness="1.5" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <TextBlock Grid.Column="1" Text="{TemplateBinding Content}" TextWrapping="Wrap" VerticalAlignment="Center" Foreground="{TemplateBinding Foreground}"/>
         </Grid>
         <ControlTemplate.Triggers>
          <Trigger Property="IsChecked" Value="True"><Setter TargetName="Box" Property="Background" Value="{DynamicResource Accent}"/><Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource Accent}"/><Setter TargetName="Tick" Property="Visibility" Value="Visible"/></Trigger>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource LinearMuted}"/></Trigger>
          <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".48"/></Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate></Setter.Value></Setter>
       </Style>
       """);
    static ControlTemplate CategoryTemplate()=>(ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
         <Border x:Name="Face" Background="{TemplateBinding Background}" CornerRadius="5" Padding="{TemplateBinding Padding}">
          <ContentPresenter VerticalAlignment="Center" HorizontalAlignment="Stretch"/>
         </Border>
         <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Background" Value="{DynamicResource LinearHover}"/></Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    Style? parallelToggle;
    void Toggle(Panel panel,CheckBox box)
    {
        box.Style=parallelToggle??=ToggleStyle();box.MinWidth=0;box.Width=double.NaN;box.HorizontalAlignment=HorizontalAlignment.Stretch;box.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        Move(panel,box,new Thickness(0,1,0,2));
    }

    void BuildParallelSettings()
    {
        var root=(DockPanel)Content;
        var source=(StackPanel)root.Children.OfType<ScrollViewer>().Single().Content;
        var batteryRow=(FrameworkElement)BatteryThreshold.Parent;
        var footerActions=Footer.Children.OfType<StackPanel>().Single();
        source.Children.Clear();root.Children.Remove(Footer);
        Parallel.ApplyHeader(Resources);FontFamily=Parallel.Font;Foreground=Parallel.Ink;FontSize=12;
        Background=Brushes.Black;

        var appearance=CategoryPanel(Category.Appearance);
        var shape=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var value in new[]{CapsuleStyle.Notch,CapsuleStyle.Island})
        {
            var choice=new RadioButton{Content=value==CapsuleStyle.Notch?"Notch":"Island",GroupName="ShapeDraft",
                Tag=value,Style=(Style)FindResource("DensityRadio"),Width=64,Height=27,IsChecked=(Notch.IsChecked==true)==(value==CapsuleStyle.Notch)};
            choice.Checked+=(_,_)=>{Notch.IsChecked=value==CapsuleStyle.Notch;RefreshDirty();};
            shape.Children.Add(choice);
        }
        Notch.Checked+=(_,_)=>((RadioButton)shape.Children[0]).IsChecked=true;
        Notch.Unchecked+=(_,_)=>((RadioButton)shape.Children[1]).IsChecked=true;
        AddRow(appearance,Ui.Pick("Форма капсулы","Capsule shape"),shape);
        AddRow(appearance,ThemeTitle,Themes);
        AddRow(appearance,Ui.Pick("Цвет акцента","Accent color"),Palette);
        if(!canonicalUserMode)AddRow(appearance,VisualPaletteTitle,VisualPaletteChoices);
        appearance.Children.Add(Caption(Ui.Pick("Анимации учитывают настройки Windows","Animations respect Windows reduced motion")));
        if(!canonicalUserMode)
        {
            // Legacy source retained for detached compatibility fixtures /
            // rollback branch only; the normal Core route never exposes it.
            Toggle(appearance,SectionFirstMode);Toggle(appearance,Compact);
            void LegacyVisibility()=>Compact.Visibility=SectionUi?Visibility.Collapsed:Visibility.Visible;
            SectionFirstMode.Checked+=(_,_)=>LegacyVisibility();SectionFirstMode.Unchecked+=(_,_)=>LegacyVisibility();LegacyVisibility();
        }else{SectionFirstMode.Visibility=Compact.Visibility=Visibility.Collapsed;SectionFirstMode.IsEnabled=Compact.IsEnabled=false;}

        var collapsed=CategoryPanel(Category.Collapsed,Ui.Pick("Свёрнутая капсула","Collapsed capsule"));
        DensityTitle.Text=Ui.Pick("Детальность","Information density");
        DensityChoices.Width=122;
        AddRow(collapsed,DensityTitle,DensityChoices);
        collapsedGroups=new Grid();collapsedLeft=new StackPanel();collapsedRight=new StackPanel();collapsedRule=new Border{Background=Parallel.Hairline};
        collapsedGroups.Children.Add(collapsedLeft);collapsedGroups.Children.Add(collapsedRule);collapsedGroups.Children.Add(collapsedRight);
        collapsed.Children.Add(collapsedGroups);
        DetailHint.Visibility=Visibility.Collapsed;
        DetailChoices.Orientation=Orientation.Vertical;
        foreach(CheckBox detail in DetailChoices.Children)
        {detail.Style=parallelToggle??=ToggleStyle();detail.MinWidth=0;detail.Margin=new(0,1,0,2);detail.SetBinding(WidthProperty,new System.Windows.Data.Binding(nameof(ActualWidth)){Source=DetailChoices});}
        Move(collapsedLeft,CollapsedDetailControls,new Thickness(0,0,0,0));Toggle(collapsedLeft,CollapsedCodec);
        WidgetChoiceTitle.Text=Ui.Pick("Видимые виджеты","Visible modules");
        Move(collapsedRight,WidgetChoiceTitle,new Thickness(0,0,0,4));
        foreach(CheckBox widget in StripChoices.Children.OfType<CheckBox>())
        {
            if(Equals(widget.Tag,StripWidgets.Devices))widget.Content=Ui.Pick("Устройства","Devices");
            widget.Margin=new(0,2,0,2);
        }
        Move(collapsedRight,CodexInstall,new Thickness(0,0,0,3));MissingCodex.TextWrapping=TextWrapping.Wrap;
        Move(collapsedRight,StripChoices,new Thickness(0,0,0,5));
        Move(collapsedRight,BatteryThresholdTitle,new Thickness(0,4,0,3));Move(collapsedRight,batteryRow,new Thickness(0));
        BatteryThresholdHint.Text=Ui.Pick("0% — выкл.","0% — off");
        Move(collapsedRight,BatteryThresholdHint,new Thickness(0,2,0,0));

        var sections=CategoryPanel(Category.Sections);
        Move(sections,StartupSectionControls,new Thickness(0,0,0,4));Move(sections,TabChoices,new Thickness(0));

        var behavior=CategoryPanel(Category.Behavior);
        Toggle(behavior,Hover);Toggle(behavior,LockPosition);Toggle(behavior,Startup);Toggle(behavior,Fullscreen);Toggle(behavior,Alerts);Toggle(behavior,CodexRecoveryNotifications);Toggle(behavior,Visualizer);
        var dockCaption=Parallel.Text((position??new()).Edge switch{DockEdge.Top=>Ui.Pick("Сверху","Top"),DockEdge.Left=>Ui.Pick("Слева","Left"),DockEdge.Right=>Ui.Pick("Справа","Right"),_=>Ui.Pick("Снизу","Bottom")},12,Parallel.Muted);
        AddRow(behavior,Ui.Pick("Положение капсулы","Capsule position"),dockCaption);
        var dragHint=Caption(Ui.Pick("Разблокируйте положение, завершите изменения и закройте настройки. Затем перетащите капсулу за свободную область.","Unlock the position, finish any edits and close Settings. Then drag an empty area of the capsule."));
        dragHint.TextWrapping=TextWrapping.Wrap;dragHint.TextTrimming=TextTrimming.None;
        behavior.Children.Add(dragHint);

        var game=CategoryPanel(Category.Game);
        GameOverlay.Content=Ui.Pick("Показывать в играх","Show in games");Toggle(game,GameOverlay);
        var gameHint=Caption(Ui.Pick("Оверлей не перехватывает ввод. Изменения — через «Применить».","The overlay never captures input. Use Apply for changes."));
        gameHint.TextWrapping=TextWrapping.Wrap;gameHint.Margin=new(0,0,0,9);game.Children.Add(gameHint);
        game.Children.Add(Caption(Ui.Pick("Показатели","Metrics")));
        var flags=new UniformGrid{Columns=2,Margin=new(0,3,0,6)};
        var metricStyle=GameMetricCheckStyle();
        Clock.Content=Ui.Pick("Частота CPU","CPU clock");
        foreach(var metric in new[]{Cpu,Gpu,Ram,Vram,Clock,Battery})
        {
            metric.Style=metricStyle;metric.MinWidth=0;metric.Width=double.NaN;
            AutomationProperties.SetName(metric,metric.Content?.ToString()??"");
            Move(flags,metric,new Thickness(0,1,6,1));
        }
        game.Children.Add(flags);
        AddRow(game,GamePositionTitle,GameAnchorChoice);
        // The historical fixed-height single-line template clipped the text at high DPI.
        Shortcut.Width=154;Shortcut.Height=34;Shortcut.Padding=new(7,4,7,4);
        Shortcut.FontFamily=Parallel.Font;Shortcut.FontSize=12;Shortcut.VerticalContentAlignment=VerticalAlignment.Stretch;
        AddRow(game,Ui.Pick("Комбинация клавиш","Activation shortcut"),Shortcut);
        var shortcutHint=Caption(Ui.Pick("Alt или Ctrl + клавиша.","Alt or Ctrl + key."));shortcutHint.TextWrapping=TextWrapping.Wrap;game.Children.Add(shortcutHint);

        var language=CategoryPanel(Category.Language);
        AddRow(language,Ui.Pick("Язык интерфейса","Language"),Locale);
        Toggle(language,AutoClipboard);
        BuildDestinationSettings(language);

        var updates=CategoryPanel(Category.Updates);
        string version=typeof(Options).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]??"—";
        AddRow(updates,Ui.Pick("Установленная версия","Installed version"),Parallel.Text(version,12,Parallel.Muted));
        var updateHint=Caption(Ui.Pick("Проверка обновлений доступна в меню значка WinNotch в трее.","Check for updates from WinNotch’s tray menu."));updateHint.TextWrapping=TextWrapping.Wrap;updates.Children.Add(updateHint);

        BuildOnboardingHelp(CategoryPanel(Category.Help));

        var nav=new StackPanel();
        categorySelector=new ComboBox{Style=(Style)FindResource("OptionsLocaleSelect"),Margin=new(0,0,0,8)};
        AutomationProperties.SetName(categorySelector,Ui.Pick("Категория настроек","Settings category"));
        var categoryTemplate=CategoryTemplate();
        foreach(var value in Enum.GetValues<Category>())
        {
            var line=new DockPanel{LastChildFill=true};
            var rail=new Border{Width=2,Height=13,Margin=new(0,0,7,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Hidden};
            rail.SetResourceReference(Border.BackgroundProperty,"Accent");DockPanel.SetDock(rail,Dock.Left);line.Children.Add(rail);
            line.Children.Add(Parallel.Text(CategoryLabel(value),12));
            var button=new Button{Content=line,Template=categoryTemplate,Height=28,Margin=new(0,0,0,2),Padding=new(2,0,6,0),HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=Brushes.Transparent,BorderThickness=new(0)};
            AutomationProperties.SetName(button,CategoryLabel(value));button.Click+=(_,_)=>SelectCategory(value,userInitiated:true);
            categoryButtons[value]=(button,rail);nav.Children.Add(button);
            categorySelector.Items.Add(new ComboBoxItem{Content=CategoryLabel(value),Tag=value});
        }
        categorySelector.SelectionChanged+=(_,_)=>{if(!syncCategory&&categorySelector.SelectedItem is ComboBoxItem{Tag:Category selected})SelectCategory(selected,userInitiated:true);};
        categorySidebar=Oled.Scroll(nav);categorySidebar.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        categoryRule=new Border{Background=Parallel.Hairline,Margin=new(0,0,0,4)};
        categoryContent=new Border();
        categoryScroll=Oled.Scroll(categoryContent);
        settingsBody=new Grid();
        settingsBody.Children.Add(categorySidebar);settingsBody.Children.Add(categoryRule);settingsBody.Children.Add(categorySelector);settingsBody.Children.Add(categoryScroll);
        var outer=new DockPanel();
        Footer.Children.Clear();
        var footerRule=new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,6,0,5)};Footer.Children.Add(footerRule);
        var footerLine=new DockPanel();
        Detach(footerActions);footerActions.Margin=new(0);DockPanel.SetDock(footerActions,Dock.Right);
        Save.Background=Brushes.White;Save.Foreground=Brushes.Black;Save.MinWidth=64;
        footerLine.Children.Add(footerActions);
        var left=new Grid{Margin=new(0,0,6,0)};
        footerState=Caption("");footerState.VerticalAlignment=VerticalAlignment.Center;
        Error.FontSize=11;Error.VerticalAlignment=VerticalAlignment.Center;left.Children.Add(footerState);left.Children.Add(Error);
        footerLine.Children.Add(left);Footer.Children.Add(footerLine);DockPanel.SetDock(Footer,Dock.Bottom);outer.Children.Add(Footer);outer.Children.Add(settingsBody);
        Content=outer;DraftChanged+=SyncFooter;
        Error.TargetUpdated+=(_,_)=>SyncFooter();
        SizeChanged+=(_,e)=>{if(e.WidthChanged)PrepareLayout(e.NewSize.Width);};
        InitializeCategoryMotion();SyncFooter();PrepareLayout(572);SelectCategory(Category.Appearance);
    }

    void SyncFooter()
    {
        if(footerState==null)return;
        footerState.Text=AutoApplyEnabled?LiveFooterText:IsSaving?Ui.Pick("Сохранение…","Saving…"):HasChanges?Ui.Pick("Есть изменения","Changes pending"):Ui.Pick("Нет изменений","No changes");
        footerState.Visibility=Error.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    }

    internal void SelectCategory(Category value,bool userInitiated=false)
    {
        if(!ParallelPresentation||categoryContent==null||!categories.TryGetValue(value,out var content))return;
        CancelCategoryTransition();
        if(category==value&&ReferenceEquals(categoryContent.Child,content))
        {
            // Re-selecting a category is not navigation. Preserve the current
            // scroll/draft, but allow Help's existing explicit local refresh.
            SyncFooter();if(value==Category.Help)_=RefreshOnboardingHelpAsync();return;
        }
        bool replacing=categoryContent.Child!=null;
        category=value;categoryContent.Child=content;
        foreach(var (key,entry) in categoryButtons)
        {
            entry.Button.Background=key==value?Parallel.Fill:Brushes.Transparent;
            entry.Rail.Visibility=key==value?Visibility.Visible:Visibility.Hidden;
            AutomationProperties.SetItemStatus(entry.Button,key==value?Ui.Pick("Выбрано","Selected"):"");
        }
        syncCategory=true;
        try{categorySelector!.SelectedItem=categorySelector.Items.OfType<ComboBoxItem>().Single(i=>Equals(i.Tag,value));}
        finally{syncCategory=false;}
        categoryScroll!.ScrollToTop();SyncFooter();InvalidateMeasure();SectionHeightChanged?.Invoke();
        if(value==Category.Help)_=RefreshOnboardingHelpAsync();else onboardingHelpGeneration++;
        if(replacing&&userInitiated)StartCategoryTransition(content);
    }

    internal void PrepareLayout(double width)
    {
        if(settingsBody==null||collapsedGroups==null)return;
        bool narrow=width<530;
        if(!settingsLayoutReady||narrow!=settingsNarrow)
        {
            settingsLayoutReady=true;settingsNarrow=narrow;
            settingsBody.ColumnDefinitions.Clear();settingsBody.RowDefinitions.Clear();
            if(narrow)
            {
                settingsBody.ColumnDefinitions.Add(new());
                settingsBody.RowDefinitions.Add(new(){Height=GridLength.Auto});settingsBody.RowDefinitions.Add(new());
                Grid.SetColumn(categoryScroll!,0);Grid.SetRow(categoryScroll!,1);
                categorySidebar!.Visibility=categoryRule!.Visibility=Visibility.Collapsed;categorySelector!.Visibility=Visibility.Visible;
                Grid.SetColumn(categorySelector,0);Grid.SetRow(categorySelector,0);
                categoryContent!.Padding=new(0);
            }
            else
            {
                settingsBody.ColumnDefinitions.Add(new(){Width=new(142)});settingsBody.ColumnDefinitions.Add(new(){Width=new(1)});settingsBody.ColumnDefinitions.Add(new());
                settingsBody.RowDefinitions.Add(new());
                Grid.SetColumn(categorySidebar!,0);Grid.SetRow(categorySidebar!,0);Grid.SetColumn(categoryRule!,1);Grid.SetRow(categoryRule!,0);
                Grid.SetColumn(categoryScroll!,2);Grid.SetRow(categoryScroll!,0);
                categorySidebar!.Visibility=categoryRule!.Visibility=Visibility.Visible;categorySelector!.Visibility=Visibility.Collapsed;
                categoryContent!.Padding=new(13,0,0,0);
            }
        }
        double bodyWidth=Math.Max(90,width-(narrow?0:156)-4);
        bool stack=bodyWidth<470;
        if(collapsedGroups.ColumnDefinitions.Count==0||collapsedStacked!=stack)
        {
            collapsedStacked=stack;collapsedGroups.ColumnDefinitions.Clear();collapsedGroups.RowDefinitions.Clear();
            collapsedGroups.ColumnDefinitions.Add(new());
            collapsedGroups.RowDefinitions.Add(new(){Height=GridLength.Auto});
            if(stack)
            {
                collapsedGroups.RowDefinitions.Add(new(){Height=new(1)});collapsedGroups.RowDefinitions.Add(new(){Height=GridLength.Auto});
                Grid.SetRow(collapsedRule!,1);Grid.SetColumn(collapsedRule!,0);Grid.SetRow(collapsedRight!,2);Grid.SetColumn(collapsedRight!,0);
                collapsedLeft!.Margin=new(0,0,0,4);collapsedRight!.Margin=new(0,8,0,0);
            }
            else
            {
                collapsedGroups.ColumnDefinitions.Add(new(){Width=new(1)});collapsedGroups.ColumnDefinitions.Add(new());
                Grid.SetRow(collapsedRule!,0);Grid.SetColumn(collapsedRule!,1);Grid.SetRow(collapsedRight!,0);Grid.SetColumn(collapsedRight!,2);
                collapsedLeft!.Margin=new(0,0,12,0);collapsedRight!.Margin=new(12,0,0,0);
            }
        }
        var lane=stack?bodyWidth:Math.Max(90,(bodyWidth-25)/2);

        foreach(CheckBox widget in StripChoices.Children.OfType<CheckBox>())widget.Width=Math.Max(88,(lane-4)/2);
        foreach(CheckBox tab in TabChoices.Children.OfType<CheckBox>())tab.MinWidth=Math.Min(148,Math.Max(100,(bodyWidth-16)/2));
    }

    // An ordinary WPF panel: the label/control stay on one row when both
    // actually fit, otherwise stack without scaling or losing readable text.
    sealed class SettingsRow : Panel
    {
        readonly FrameworkElement label,value;bool stacked;
        internal SettingsRow(FrameworkElement label,FrameworkElement value){this.label=label;this.value=value;Children.Add(label);Children.Add(value);}
        protected override Size MeasureOverride(Size available)
        {
            double w=double.IsFinite(available.Width)?available.Width:600;
            label.Measure(new Size(w,double.PositiveInfinity));value.Measure(new Size(w,double.PositiveInfinity));
            stacked=label.DesiredSize.Width+value.DesiredSize.Width+10>w;
            if(stacked&&label is TextBlock text){text.TextWrapping=TextWrapping.Wrap;text.Measure(new Size(w,double.PositiveInfinity));}
            return new(w,stacked?label.DesiredSize.Height+4+value.DesiredSize.Height:Math.Max(label.DesiredSize.Height,value.DesiredSize.Height));
        }
        protected override Size ArrangeOverride(Size size)
        {
            double w=size.Width,v=Math.Min(w,value.DesiredSize.Width);
            label.Arrange(new Rect(0,stacked?0:Math.Max(0,(size.Height-label.DesiredSize.Height)/2),stacked?w:Math.Max(1,w-v-10),label.DesiredSize.Height));
            value.Arrange(new Rect(stacked?0:w-v,stacked?label.DesiredSize.Height+4:Math.Max(0,(size.Height-value.DesiredSize.Height)/2),v,value.DesiredSize.Height));
            return size;
        }
    }
}
