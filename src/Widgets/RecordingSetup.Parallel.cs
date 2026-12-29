using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WinNotch.Settings;

namespace WinNotch.Widgets;

internal sealed partial class RecordingSetup
{
    Grid? parallelGrid;
    Border? parallelOptions;
    StackPanel? optionControls;
    SourceChooser? sourceChooser;
    Button? startParallel;
    Slider? bitrateParallel;
    CheckBox? systemParallel,micParallel;
    int resolutionParallel,fpsParallel;
    bool narrowParallel,confirming,disposed;
    internal bool ParallelPresentation=>sourceChooser!=null;
    internal bool NarrowParallel=>narrowParallel;
    internal SourceChooser? SourcePicker=>sourceChooser;
    internal Button? BackAction=>sourceChooser?.BackAction;
    internal void AttachBack(Action close)=>sourceChooser?.AttachBack(close);
    internal event Action? SectionHeightChanged;
    internal RecordingPlan CurrentPlan=>new(systemParallel?.IsChecked==true,micParallel?.IsChecked==true,
        resolutionParallel,fpsParallel,(int)(bitrateParallel?.Value??0));

    static TextBlock RecordLabel(string text,double size=11.5,Brush? color=null,bool semibold=false)
        =>Parallel.Text(text,size,color??Parallel.Ink,semibold);

    static ControlTemplate PrimaryRecordingButton()
    {
        var template=new ControlTemplate(typeof(Button));
        var face=new FrameworkElementFactory(typeof(Border),"Face");
        face.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        face.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
        face.SetValue(Border.BorderThicknessProperty,new Thickness(1));face.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
        face.SetValue(Border.PaddingProperty,new Thickness(6,5,6,5));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        face.AppendChild(presenter);template.VisualTree=face;
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Border.BackgroundProperty,Oled.BrushFrom("#E2E2E5"),"Face"));template.Triggers.Add(hover);
        var pressed=new Trigger{Property=Button.IsPressedProperty,Value=true};
        pressed.Setters.Add(new Setter(Border.BackgroundProperty,Oled.BrushFrom("#C9C9CD"),"Face"));template.Triggers.Add(pressed);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};
        focus.Setters.Add(new Setter(Border.BorderBrushProperty,Parallel.Cpu,"Face"));template.Triggers.Add(focus);
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45,"Face"));template.Triggers.Add(disabled);
        return template;
    }

    static ControlTemplate RecordingSwitch()
    {
        var template=new ControlTemplate(typeof(CheckBox));
        var root=new FrameworkElementFactory(typeof(DockPanel));
        root.SetValue(Panel.BackgroundProperty,Brushes.Transparent);
        var track=new FrameworkElementFactory(typeof(Border),"Track");
        track.SetValue(DockPanel.DockProperty,Dock.Right);
        track.SetValue(WidthProperty,28d);track.SetValue(HeightProperty,16d);
        track.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        track.SetValue(MarginProperty,new Thickness(8,0,0,0));
        track.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));track.SetValue(Border.BackgroundProperty,Parallel.Track);
        track.SetValue(Border.BorderThicknessProperty,new Thickness(1));track.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
        var thumb=new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse),"Thumb");
        thumb.SetValue(WidthProperty,11d);thumb.SetValue(HeightProperty,11d);
        thumb.SetValue(System.Windows.Shapes.Shape.FillProperty,Parallel.Muted);
        thumb.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        thumb.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        thumb.SetValue(MarginProperty,new Thickness(1,0,1,0));track.AppendChild(thumb);root.AppendChild(track);
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);root.AppendChild(presenter);
        template.VisualTree=root;
        var checkedTrigger=new Trigger{Property=ToggleButton.IsCheckedProperty,Value=true};
        checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Cpu,"Track"));
        checkedTrigger.Setters.Add(new Setter(System.Windows.Shapes.Shape.FillProperty,Parallel.Ink,"Thumb"));
        checkedTrigger.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Right,"Thumb"));
        template.Triggers.Add(checkedTrigger);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};
        focus.Setters.Add(new Setter(Border.BorderBrushProperty,Parallel.Ink,"Track"));template.Triggers.Add(focus);
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(disabled);
        return template;
    }

    static CheckBox AudioSwitch(string label,bool value)
    {
        var box=new CheckBox{Content=label,IsChecked=value,Foreground=Parallel.Ink,FontSize=11.5,FontFamily=Parallel.Font,
            MinHeight=24,Margin=new(0,0,0,1),Padding=new(0),Cursor=Cursors.Hand,Template=RecordingSwitch()};
        AutomationProperties.SetName(box,label);return box;
    }

    FrameworkElement Segments(string title,int[] values,int current,Func<int,string> format,Action<int> update)
    {
        var block=new StackPanel{Margin=new(0,0,0,7)};
        var caption=RecordLabel(title,11,Parallel.Muted);caption.Margin=new(0,0,0,3);block.Children.Add(caption);
        var choices=new UniformGrid{Rows=1};block.Children.Add(choices);
        foreach(int value in values)
        {
            var button=new Button{Content=format(value),Tag=value,FontSize=11,FontFamily=Parallel.Font,Height=25,MinWidth=0,
                Padding=new(3,2,3,2),Margin=new(0,0,value==values[^1]?0:3,0),BorderThickness=new(0)};
            AutomationProperties.SetName(button,title+" "+format(value));choices.Children.Add(button);
            void Select()
            {
                foreach(Button choice in choices.Children)
                {
                    bool active=ReferenceEquals(choice,button);
                    choice.Background=active?Parallel.Selected:Parallel.Fill;choice.Foreground=active?Parallel.Ink:Parallel.Muted;
                    AutomationProperties.SetItemStatus(choice,active?Ui.Pick("Выбрано","Selected"):"");
                }
                update(value);
            }
            button.Click+=(_,_)=>{if(!confirming)Select();};
            if(value==current)Select();
        }
        // Every segment must receive the idle palette; the selected one may
        // have been added before the remaining controls.
        foreach(Button button in choices.Children)
        {
            bool active=(int)button.Tag==current;button.Background=active?Parallel.Selected:Parallel.Fill;
            button.Foreground=active?Parallel.Ink:Parallel.Muted;
            AutomationProperties.SetItemStatus(button,active?Ui.Pick("Выбрано","Selected"):"");
        }
        return block;
    }

    void BuildParallel(Preferences current,RecordingSourceOperations operations)
    {
        Parallel.ApplyHeader(Resources);
        Margin=new(0);
        resolutionParallel=current.VideoHeight is 720 or 1080 or 1440 or 2160?current.VideoHeight:1080;
        fpsParallel=current.VideoFps is 24 or 30 or 60?current.VideoFps:60;
        parallelGrid=new Grid();
        parallelGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=new(57,GridUnitType.Star)});
        parallelGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=new(43,GridUnitType.Star)});
        parallelGrid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        parallelGrid.RowDefinitions.Add(new RowDefinition{Height=new(0)});
        sourceChooser=new SourceChooser(operations){Margin=new(0,0,12,0),VerticalAlignment=VerticalAlignment.Top};
        sourceChooser.SourceStateChanged+=RefreshParallelStart;
        parallelGrid.Children.Add(sourceChooser);

        var options=new StackPanel();
        var title=RecordLabel(Ui.Pick("Параметры записи","Recording options"),15,Parallel.Ink,true);
        title.Margin=new(0,4,0,8);options.Children.Add(title);
        optionControls=new StackPanel();
        optionControls.Children.Add(Segments(Ui.Pick("Разрешение","Resolution"),[720,1080,1440,2160],resolutionParallel,
            v=>v+"p",v=>resolutionParallel=v));
        optionControls.Children.Add(Segments(Ui.Pick("Кадров/с","Frame rate"),[24,30,60],fpsParallel,
            v=>v.ToString(),v=>fpsParallel=v));

        var rateHead=new DockPanel();
        var rateValue=RecordLabel("",11.5,Parallel.Ink,true);DockPanel.SetDock(rateValue,Dock.Right);rateHead.Children.Add(rateValue);
        var rateLabel=RecordLabel(Ui.Pick("Битрейт","Bitrate"),11,Parallel.Muted);
        rateHead.Children.Add(rateLabel);optionControls.Children.Add(rateHead);
        bitrateParallel=new Slider{Minimum=2,Maximum=60,TickFrequency=1,IsSnapToTickEnabled=true,Value=Math.Clamp(current.VideoMbps,2,60),
            Margin=new(0,1,0,5),Height=22,Cursor=Cursors.Hand};
        AutomationProperties.SetName(bitrateParallel,Ui.Pick("Битрейт записи","Recording bitrate"));
        void UpdateRate()=>rateValue.Text=$"{bitrateParallel.Value:0} "+Ui.Pick("Мбит/с","Mbps");
        bitrateParallel.ValueChanged+=(_,_)=>UpdateRate();UpdateRate();optionControls.Children.Add(bitrateParallel);

        systemParallel=AudioSwitch(Ui.Pick("Системный звук","System audio"),current.RecordSystem);
        micParallel=AudioSwitch(Ui.Pick("Микрофон","Microphone"),current.RecordMic);
        optionControls.Children.Add(systemParallel);optionControls.Children.Add(micParallel);
        var hint=RecordLabel(Ui.Pick("Системный звук включает все приложения, даже при записи одного окна.",
            "System audio includes all apps even when capturing one window."),10.5,Parallel.Muted);
        hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;hint.Margin=new(0,4,0,7);
        optionControls.Children.Add(hint);options.Children.Add(optionControls);
        startParallel=new Button{Content=Ui.Pick("Начать запись","Start recording"),Background=Parallel.Ink,Foreground=Brushes.Black,
            FontFamily=Parallel.Font,FontSize=11.5,MinHeight=28,Padding=new(5,3,5,3),Template=PrimaryRecordingButton(),
            IsEnabled=false};
        AutomationProperties.SetName(startParallel,Ui.Pick("Начать запись выбранного источника","Start recording selected source"));
        startParallel.Click+=async (_,_)=>await RequestParallelRecordingAsync();options.Children.Add(startParallel);
        parallelOptions=new Border{Child=options,BorderBrush=Parallel.Hairline,BorderThickness=new(1,0,0,0),Padding=new(12,0,0,0)};
        Grid.SetColumn(parallelOptions,1);parallelGrid.Children.Add(parallelOptions);
        Children.Add(parallelGrid);
        SizeChanged+=(_,e)=>{if(e.WidthChanged)ConfigureParallelWidth(e.NewSize.Width);};
        RefreshParallelStart();
    }

    internal void ConfigureParallelWidth(double width)
    {
        if(parallelGrid==null||parallelOptions==null||sourceChooser==null||width<=0||!double.IsFinite(width))return;
        bool narrow=width<530;
        if(narrow==narrowParallel)return;
        narrowParallel=narrow;
        if(narrow)
        {
            parallelGrid.ColumnDefinitions[0].Width=new(1,GridUnitType.Star);parallelGrid.ColumnDefinitions[1].Width=new(0);
            parallelGrid.RowDefinitions[1].Height=GridLength.Auto;
            Grid.SetRow(sourceChooser,0);Grid.SetColumn(sourceChooser,0);sourceChooser.Height=184;sourceChooser.Margin=new(0,0,0,10);
            Grid.SetRow(parallelOptions,1);Grid.SetColumn(parallelOptions,0);parallelOptions.BorderThickness=new(0,1,0,0);
            parallelOptions.Padding=new(0,7,0,0);
        }
        else
        {
            parallelGrid.ColumnDefinitions[0].Width=new(57,GridUnitType.Star);parallelGrid.ColumnDefinitions[1].Width=new(43,GridUnitType.Star);
            parallelGrid.RowDefinitions[1].Height=new(0);
            Grid.SetRow(sourceChooser,0);Grid.SetColumn(sourceChooser,0);sourceChooser.Height=258;sourceChooser.Margin=new(0,0,12,0);
            Grid.SetRow(parallelOptions,0);Grid.SetColumn(parallelOptions,1);parallelOptions.BorderThickness=new(1,0,0,0);
            parallelOptions.Padding=new(12,0,0,0);
        }
        SectionHeightChanged?.Invoke();
    }

    void RefreshParallelStart()
    {
        if(startParallel!=null)startParallel.IsEnabled=!confirming&&sourceChooser?.CanConfirm==true;
        if(optionControls!=null)optionControls.IsEnabled=!confirming;
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;sourceChooser?.RetireParallel();RefreshParallelStart();
    }

    internal async Task RequestParallelRecordingAsync()
    {
        if(disposed||confirming||sourceChooser?.CanConfirm!=true)return;
        // A single immutable snapshot is taken only on the explicit Start
        // action, before asynchronous source opening. A selection alone never
        // creates a capture item or changes preferences.
        var plan=CurrentPlan;
        confirming=true;RefreshParallelStart();
        try
        {
            var confirmed=await sourceChooser.ConfirmParallelAsync();
            if(!disposed)confirmed?.Deliver(plan,(item,options)=>Start?.Invoke(item,options.System,options.Microphone,
                options.Height,options.Fps,options.Mbps));
        }
        catch(Exception ex)
        {
            sourceChooser.ReportParallelStartFailure(ex);
        }
        finally {confirming=false;RefreshParallelStart();}
    }
}
