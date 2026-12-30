using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using WinNotch.Windowing;

namespace WinNotch.Widgets;

// UI for the process-wide safe display transaction. The only native boundary
// is an injected controller. The diagram and all edits are pure preview data.
internal sealed partial class ParallelMonitorLayout : UserControl, IDisposable
{
    readonly MonitorLayoutController controller;
    readonly Grid host=new(), panes=new();
    readonly StackPanel diagramSide=new(), detailsSide=new();
    readonly Canvas diagram=new(){ClipToBounds=true,Background=Brushes.Transparent};
    readonly Border diagramFrame=new(){Background=Parallel.Fill,BorderBrush=Parallel.Hairline,BorderThickness=new(1),CornerRadius=new(8),Padding=new(8)};
    readonly Border divider=new(){Background=Parallel.Hairline};
    readonly TextBlock countLabel=Parallel.Text("",11,Parallel.Muted), selectedName=Parallel.Text("",14,Parallel.Ink,true),
        resolution=Parallel.Text("—",15,Parallel.Ink,true), orientation=Parallel.Text("—",12,Parallel.Muted),
        status=Parallel.Text("",11,Parallel.Muted), sizeLabel=Parallel.Text("",11,Parallel.Muted), diagramHint=Parallel.Text("",11,Parallel.Muted);
    readonly ComboBox displayChoice=new(), rotationChoice=new();
    readonly Button refresh,reset,apply,keep,revert,closeNotice;
    readonly Grid overlay=new(){Background=Oled.BrushFrom("#B2000000"),Visibility=Visibility.Collapsed};
    readonly Border modal=new(){Background=Oled.BrushFrom("#1A1A1D"),BorderBrush=Parallel.Track,BorderThickness=new(1),CornerRadius=new(10),Padding=new(14)};
    readonly TextBlock modalTitle=Parallel.Text("",14,Parallel.Ink,true),modalBody=Parallel.Text("",12,Parallel.Muted);
    readonly ProgressBar countdown=new(){Height=4,Maximum=15,Background=Parallel.Track,Foreground=Parallel.Cpu,BorderThickness=new(0)};
    readonly DispatcherTimer pulse=new(){Interval=TimeSpan.FromMilliseconds(250)};
    readonly Dictionary<MonitorId,FrameworkElement> tileViews=new();
    readonly Dictionary<MonitorId,Button> tileButtons=new();
    MonitorLayoutDraft? draft;
    MonitorId? selected;
    Guid? readForToken; // exact pending transaction whose actual geometry this page read
    MonitorApplyResult? observed, dismissedNotice;
    MonitorApplyResult? transientResult;
    string? readError,previewError;
    bool attached,disposed,operating,queuedRead,updatingChoices,split=true;
    int reads;
    long readTicket;
    double fitScale=1,fitOriginX,fitOriginY,fittedWidth=570;
    MonitorLayoutDraft? dragBase;
    MonitorId? dragId;
    Point dragPoint;
    double dragScale,dragOriginX,dragOriginY;
    bool dragging;
    readonly ScrollViewer scroll;
    internal event Action? SectionHeightChanged;
    internal Button? BackAction {get;private set;}
    internal void AttachBack(Action close)
    {
        if(BackAction!=null||diagramSide.Children[0] is not DockPanel heading)return;
        var back=BackAction=ActionButton("‹",()=>{if(!BlocksNavigation)close();});
        back.Width=24;back.MinHeight=24;back.Padding=new(0);back.Margin=new(0,0,4,0);back.FontSize=16;
        AutomationProperties.SetName(back,Ui.Pick("Назад к яркости","Back to brightness"));back.ToolTip=Ui.Pick("Назад к яркости","Back to brightness");
        DockPanel.SetDock(back,Dock.Left);heading.Children.Insert(1,back);
    }

    internal ParallelMonitorLayout(MonitorLayoutController controller,MonitorProfileStore? profileStore=null)
    {
        this.controller=controller??throw new ArgumentNullException(nameof(controller));
        this.profileStore=profileStore;
        FontFamily=Parallel.Font;Foreground=Parallel.Ink;
        refresh=ActionButton(Ui.Pick("Обновить","Refresh"),()=>_=RefreshAsync());
        reset=ActionButton(Ui.Pick("Сброс","Reset"),ResetPreview);
        apply=ActionButton(Ui.Pick("Применить","Apply"),()=>_=ApplyPreviewAsync(),true);
        revert=ActionButton(Ui.Pick("Вернуть","Revert"),()=>_=RevertAsync(),false,true);
        keep=ActionButton(Ui.Pick("Оставить","Keep changes"),()=>_=KeepAsync(),true);
        closeNotice=ActionButton(Ui.Pick("Закрыть","Close"),DismissNotice,false,true);
        Build();BuildProfiles();
        scroll=Oled.Scroll(panes);scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        host.Children.Add(scroll);host.Children.Add(overlay);Content=host;
        Loaded+=async (_,_)=>await InitializeAsync();
        Unloaded+=(_,_)=>Detach();
        SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit(e.NewSize.Width);};
        diagram.SizeChanged+=(_,_)=>DrawDiagram();
        pulse.Tick+=(_,_)=>{if(attached){if(!ReferenceEquals(observed,controller.LastResult))Observe();UpdateCountdown();UpdateActions();}};
        Fit(570);Render();
    }

    static readonly Style ButtonStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
      <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
        <Setter Property="Background" Value="Transparent"/><Setter Property="Foreground" Value="#F5F5F7"/>
        <Setter Property="BorderBrush" Value="Transparent"/><Setter Property="BorderThickness" Value="1"/>
        <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/><Setter Property="FontSize" Value="12"/>
        <Setter Property="Padding" Value="8,4"/><Setter Property="Cursor" Value="Hand"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
          <Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border><ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".86"/><Setter TargetName="Face" Property="BorderBrush" Value="#525259"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".72"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".4"/></Trigger>
          </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
      </Style>
      """);
    static Button ActionButton(string name,Action action,bool primary=false,bool border=false)
    {
        var b=new Button{Content=name,Style=ButtonStyle,MinHeight=28,Background=primary?Parallel.Ink:Brushes.Transparent,
            BorderBrush=border?Parallel.Track:Brushes.Transparent,Foreground=primary?Brushes.Black:Parallel.Ink};
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(b,name);b.Click+=(_,_)=>action();return b;
    }
    static TextBlock Wrap(string value,double font=12,Brush? color=null,bool bold=false)
    {
        var t=Parallel.Text(value,font,color,bold);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;return t;
    }

    void Build()
    {
        var heading=new DockPanel{Margin=new(0,0,0,7)};
        DockPanel.SetDock(refresh,Dock.Right);heading.Children.Add(refresh);
        var label=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        label.Children.Add(Parallel.Text(Ui.Pick("Мониторы","Displays"),15,Parallel.Ink,true));countLabel.Margin=new(6,0,0,0);countLabel.VerticalAlignment=VerticalAlignment.Center;label.Children.Add(countLabel);
        heading.Children.Add(label);diagramSide.Children.Add(heading);
        diagramFrame.Child=diagram;diagramFrame.Height=174;diagramSide.Children.Add(diagramFrame);
        diagramHint.TextWrapping=TextWrapping.Wrap;diagramHint.TextTrimming=TextTrimming.None;diagramHint.Margin=new(0,6,0,0);
        diagramSide.Children.Add(diagramHint);
        diagram.MouseMove+=OnDragMove;diagram.MouseLeftButtonUp+=OnDragEnd;diagram.LostMouseCapture+=(_,_)=>EndDrag(false);

        selectedName.Margin=new(0,2,0,6);selectedName.TextWrapping=TextWrapping.Wrap;selectedName.TextTrimming=TextTrimming.None;
        detailsSide.Children.Add(selectedName);
        ConfigurePicker(displayChoice,Ui.Pick("Выбрать монитор","Select display"));
        displayChoice.Margin=new(0,0,0,8);detailsSide.Children.Add(displayChoice);
        displayChoice.SelectionChanged+=(_,_)=>{if(!updatingChoices&&displayChoice.SelectedItem is ComboBoxItem {Tag:MonitorId id})Select(id);};
        detailsSide.Children.Add(Wrap(Ui.Pick("Разрешение","Resolution"),11,Parallel.Muted));resolution.Margin=new(0,4,0,7);detailsSide.Children.Add(resolution);
        sizeLabel.Margin=new(0,0,0,7);sizeLabel.Visibility=Visibility.Collapsed;detailsSide.Children.Add(sizeLabel);
        detailsSide.Children.Add(Wrap(Ui.Pick("Ориентация","Orientation"),11,Parallel.Muted));orientation.Margin=new(0,3,0,4);orientation.TextWrapping=TextWrapping.Wrap;detailsSide.Children.Add(orientation);
        ConfigurePicker(rotationChoice,Ui.Pick("Ориентация монитора","Display orientation"));rotationChoice.Margin=new(0,0,0,5);
        foreach(var value in Enum.GetValues<MonitorRotation>())
        {
            string full=OrientationName(value);
            var choice=new ComboBoxItem{Content=OrientationCaption(value),Tag=value,ToolTip=full};
            AutomationProperties.SetName(choice,full);rotationChoice.Items.Add(choice);
        }
        rotationChoice.SelectionChanged+=(_,_)=>{if(!updatingChoices&&rotationChoice.SelectedItem is ComboBoxItem{Tag:MonitorRotation value})RotateTo(value);};
        detailsSide.Children.Add(rotationChoice);
        var preview=Wrap(Ui.Pick("Изменения вступят в силу только после «Применить».","Changes take effect only after Apply."),11,Parallel.Muted);preview.Margin=new(0,4,0,0);detailsSide.Children.Add(preview);
        var content=new Grid();content.Children.Add(diagramSide);content.Children.Add(divider);content.Children.Add(detailsSide);
        content.Tag="arrangement";
        panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        panes.Children.Add(content);
        var footer=new DockPanel{Margin=new(0,8,0,0),LastChildFill=true};
        DockPanel.SetDock(apply,Dock.Right);DockPanel.SetDock(reset,Dock.Right);apply.VerticalAlignment=reset.VerticalAlignment=VerticalAlignment.Center;reset.Margin=new(6,0,6,0);footer.Children.Add(apply);footer.Children.Add(reset);
        status.TextWrapping=TextWrapping.Wrap;status.TextTrimming=TextTrimming.None;status.VerticalAlignment=VerticalAlignment.Center;footer.Children.Add(status);
        Grid.SetRow(footer,1);panes.Children.Add(footer);

        modal.HorizontalAlignment=HorizontalAlignment.Center;modal.VerticalAlignment=VerticalAlignment.Center;modal.Width=290;
        var card=new StackPanel();modalTitle.TextWrapping=TextWrapping.Wrap;modalTitle.TextTrimming=TextTrimming.None;
        modalBody.TextWrapping=TextWrapping.Wrap;modalBody.TextTrimming=TextTrimming.None;modalBody.Margin=new(0,9,0,8);
        card.Children.Add(modalTitle);card.Children.Add(modalBody);countdown.Margin=new(0,0,0,10);card.Children.Add(countdown);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var b in new[]{revert,keep,closeNotice}){b.Margin=new(3,0,0,3);actions.Children.Add(b);}card.Children.Add(actions);
        modal.Child=card;overlay.Children.Add(modal);
    }

    static void ConfigurePicker(ComboBox picker,string label)
    {
        // Same native compact Custom selector style as Settings if available.
        // SetResourceReference resolves the installed resource, no popup HWND
        // is opened by this control until explicit user action.
        picker.MinHeight=28;picker.FontFamily=Parallel.Font;picker.FontSize=12;picker.Foreground=Parallel.Ink;
        picker.Background=Parallel.Fill;picker.BorderBrush=Parallel.Track;picker.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        picker.ToolTip=label;AutomationProperties.SetName(picker,label);
        picker.Style=MonitorPickerStyle;picker.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
    }
    static readonly Style MonitorPickerStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
      <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ComboBox">
        <Setter Property="Foreground" Value="#F5F5F7"/><Setter Property="Background" Value="#121212"/><Setter Property="BorderBrush" Value="#323232"/><Setter Property="BorderThickness" Value="1"/>
        <Setter Property="ScrollViewer.VerticalScrollBarVisibility" Value="Auto"/><Setter Property="Padding" Value="8,4"/>
        <Setter Property="ItemContainerStyle"><Setter.Value><Style TargetType="ComboBoxItem"><Setter Property="Foreground" Value="#F5F5F7"/>
          <Setter Property="Padding" Value="8,5"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
            <Border x:Name="Item" Padding="{TemplateBinding Padding}" Background="Transparent" CornerRadius="4"><ContentPresenter/></Border>
            <ControlTemplate.Triggers><Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Item" Property="Background" Value="#242424"/></Trigger>
            <Trigger Property="IsSelected" Value="True"><Setter TargetName="Item" Property="Background" Value="#323232"/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter></Style></Setter.Value></Setter>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
          <Grid>
            <Border x:Name="Box" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6">
              <Grid ClipToBounds="True"><ContentPresenter Margin="9,4,24,4" Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" VerticalAlignment="Center" IsHitTestVisible="False"/>
              <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,10,0" Data="M0 0 L4 4 L8 0" Stroke="#929298" StrokeThickness="1" IsHitTestVisible="False"/>
              <ToggleButton Focusable="False" ClickMode="Press" IsChecked="{Binding IsDropDownOpen,RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}">
                <ToggleButton.Template><ControlTemplate TargetType="ToggleButton"><Border Background="Transparent"/></ControlTemplate></ToggleButton.Template>
              </ToggleButton></Grid>
            </Border>
            <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False" IsOpen="{TemplateBinding IsDropDownOpen}">
              <Border MinWidth="{TemplateBinding ActualWidth}" MaxHeight="240" Margin="0,3,0,0" Padding="4" Background="#1A1A1D" BorderBrush="#323232" BorderThickness="1" CornerRadius="6">
                <ScrollViewer><ItemsPresenter/></ScrollViewer></Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Box" Property="Opacity" Value=".45"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate></Setter.Value></Setter>
      </Style>
      """);

    void Fit(double width)
    {
        if(width<=0)width=570;fittedWidth=width;bool next=width>=500&&draft?.Tiles.Count>0;
        var content=(Grid)panes.Children[0];
        if(content.RowDefinitions.Count>0&&split==next)return;
        split=next;content.RowDefinitions.Clear();content.ColumnDefinitions.Clear();
        if(split)
        {
            content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2.1,GridUnitType.Star)});
            content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            Grid.SetRow(diagramSide,0);Grid.SetColumn(diagramSide,0);Grid.SetRow(divider,0);Grid.SetColumn(divider,1);Grid.SetRow(detailsSide,0);Grid.SetColumn(detailsSide,2);
            diagramSide.Margin=new(0,0,12,0);detailsSide.Margin=new(12,0,0,0);divider.Width=1;divider.Height=double.NaN;
        }
        else
        {
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});content.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(diagramSide,0);Grid.SetColumn(diagramSide,0);Grid.SetRow(divider,1);Grid.SetColumn(divider,0);Grid.SetRow(detailsSide,2);Grid.SetColumn(detailsSide,0);
            diagramSide.Margin=new(0,0,0,10);detailsSide.Margin=new(0,10,0,0);divider.Width=double.NaN;divider.Height=1;
        }
        modal.Width=Math.Max(180,Math.Min(290,width-16));DrawDiagram();
    }

    internal double HeightAt(double width)
    {
        Fit(width);diagramSide.InvalidateMeasure();detailsSide.InvalidateMeasure();panes.InvalidateMeasure();
        var available=new Size(Math.Max(1,width),double.PositiveInfinity);var arrangement=(Grid)panes.Children[0];var footer=(DockPanel)panes.Children[1];
        arrangement.InvalidateMeasure();footer.InvalidateMeasure();arrangement.Measure(available);footer.Measure(available);
        panes.Measure(available);double measured=Math.Max(panes.DesiredSize.Height,arrangement.DesiredSize.Height+footer.DesiredSize.Height);if(overlay.Visibility==Visibility.Visible){modal.Measure(available);measured=Math.Max(measured,modal.DesiredSize.Height+16);}return Math.Ceiling(measured)+8;
    }

    // Keep the numeric angle visible even in the compact selected item; the
    // complete semantic orientation remains exposed to tooltip and automation.
    static string OrientationCaption(MonitorRotation angle)=>angle switch
    {
        MonitorRotation.Landscape=>Ui.Pick("0° · Альбомная","0° · Landscape"),
        MonitorRotation.Portrait=>Ui.Pick("90° · Портретная","90° · Portrait"),
        MonitorRotation.InvertedLandscape=>Ui.Pick("180° · Альбомная","180° · Landscape"),
        MonitorRotation.InvertedPortrait=>Ui.Pick("270° · Портретная","270° · Portrait"),
        _=>OrientationName(angle)
    };

    static string OrientationName(MonitorRotation? angle)=>angle switch
    {
        MonitorRotation.Landscape=>Ui.Pick("Альбомная · 0°","Landscape · 0°"),
        MonitorRotation.Portrait=>Ui.Pick("Портретная · 90°","Portrait · 90°"),
        MonitorRotation.InvertedLandscape=>Ui.Pick("Альбомная (перевёрнутая) · 180°","Landscape (flipped) · 180°"),
        MonitorRotation.InvertedPortrait=>Ui.Pick("Портретная (перевёрнутая) · 270°","Portrait (flipped) · 270°"),
        _=>Ui.Pick("Ориентация неизвестна","Orientation unknown")
    };

    internal MonitorLayoutDraft? Draft=>draft;
    internal MonitorId? SelectedId=>selected;
    internal bool IsBusy=>operating||reads>0||profileBusy;
    internal bool BlocksNavigation=>operating||profileBusy||controller.LastResult.Pending;
    internal bool Split=>split;
    internal MonitorApplyResult? DisplayedResult=>observed;
    internal IReadOnlyDictionary<MonitorId,FrameworkElement> TileViews=>tileViews;
    internal Button ApplyButton=>apply;
    internal Button ResetButton=>reset;
    internal Button KeepButton=>keep;
    internal Button RevertButton=>revert;
    internal ComboBox RotationPicker=>rotationChoice;
    internal ComboBox DisplayPicker=>displayChoice;
    internal TextBlock StatusText=>status;
    internal bool PendingVisible=>overlay.Visibility==Visibility.Visible&&observed?.Pending==true;

    bool CanEdit=>attached&&!disposed&&!IsBusy&&!controller.ShutdownInProgress&&controller.LastResult.Pending==false&&draft is {Editable:true}&&readError==null;
    MonitorTile? Selection=>selected is {} id?draft?.Tiles.FirstOrDefault(t=>t.Id==id):null;
    void Select(MonitorId id,bool keyboard=false)
    {
        if(draft?.Tiles.Any(t=>t.Id==id)!=true||selected==id)return;
        selected=id;previewError=null;RefreshDetails();DrawDiagram(keyboard);UpdateActions();
    }

    void DrawDiagram(bool refocus=false)
    {
        double dw=diagram.ActualWidth,dh=diagram.ActualHeight;
        diagram.Children.Clear();tileViews.Clear();tileButtons.Clear();
        if(dw<10||dh<10)return; if(draft==null){var empty=Wrap(reads>0?Ui.Pick("Чтение мониторов…","Reading displays…"):Ui.Pick("Нет данных о мониторах","No display information"),12,Parallel.Muted);empty.TextAlignment=TextAlignment.Center;empty.Width=Math.Max(1,dw-16);Canvas.SetLeft(empty,8);Canvas.SetTop(empty,Math.Max(0,dh/2-9));diagram.Children.Add(empty);return;}
        var tiles=draft.Tiles.Where(t=>t.Bounds.Width>0&&t.Bounds.Height>0).ToArray();
        if(tiles.Length==0)return;
        double minX=tiles.Min(t=>(double)t.Bounds.Left),minY=tiles.Min(t=>(double)t.Bounds.Top);
        double maxX=tiles.Max(t=>(double)t.Bounds.X+t.Bounds.Width),maxY=tiles.Max(t=>(double)t.Bounds.Y+t.Bounds.Height);
        double mapW=Math.Max(1,maxX-minX),mapH=Math.Max(1,maxY-minY);
        fitScale=Math.Min((dw-12)/mapW,(dh-12)/mapH);if(!double.IsFinite(fitScale)||fitScale<=0)return;
        fitOriginX=(dw-mapW*fitScale)/2-minX*fitScale;fitOriginY=(dh-mapH*fitScale)/2-minY*fitScale;
        double scale=dragging?dragScale:fitScale,ox=dragging?dragOriginX:fitOriginX,oy=dragging?dragOriginY:fitOriginY;
        foreach(var t in tiles)
        {
            var id=t.Id;bool active=selected==id;
            double w=t.Bounds.Width*scale,h=t.Bounds.Height*scale;
            var tile=new Grid{Width=w,Height=h,ClipToBounds=true};
            Canvas.SetLeft(tile,ox+t.Bounds.X*scale);Canvas.SetTop(tile,oy+t.Bounds.Y*scale);
            var tileLabel=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
            int index=Array.IndexOf(tiles,t)+1;
            var num=Parallel.Text(index.ToString(),Math.Clamp(Math.Min(w,h)/4,11,20),active?Parallel.Ink:Parallel.Muted,true);
            num.HorizontalAlignment=HorizontalAlignment.Center;tileLabel.Children.Add(num);
            if(w>=38&&h>=38){var deg=Parallel.Text(t.Rotation is {} angle?(int)angle+"°":"—",10,Parallel.Muted);deg.HorizontalAlignment=HorizontalAlignment.Center;tileLabel.Children.Add(deg);}
            if(w<26||h<24)tileLabel.Visibility=Visibility.Collapsed;
            var b=ActionButton("",()=>Select(id,true));
            b.Content=tileLabel;b.Padding=new(0);b.MinHeight=0;b.Background=Oled.BrushFrom("#141416");b.BorderBrush=active?Parallel.Cpu:Parallel.Track;
            b.ToolTip=$"{t.Name} · {t.Bounds.Width} × {t.Bounds.Height} · {OrientationName(t.Rotation)}";
            AutomationProperties.SetName(b,b.ToolTip.ToString()!);AutomationProperties.SetItemStatus(b,active?Ui.Pick("Выбран","Selected"):"");
            b.PreviewMouseLeftButtonDown+=(_,e)=>{Select(id);if(CanEdit){BeginDrag(id,e.GetPosition(diagram));e.Handled=true;}};
            b.PreviewKeyDown+=(_,e)=>
            {
                if(!CanEdit)return;
                int dx=e.Key==Key.Left?-32:e.Key==Key.Right?32:0,dy=e.Key==Key.Up?-32:e.Key==Key.Down?32:0;
                if(dx==0&&dy==0)return;
                Select(id);var pos=Selection;if(pos!=null)MovePreview(id,pos.Bounds.X+dx,pos.Bounds.Y+dy,true);e.Handled=true;
            };
            tile.Children.Add(b);
            if(t.Bezel is {} edge)
            {
                var bezel=new Border{Background=Parallel.Muted,IsHitTestVisible=false,Tag=edge};
                double thickness=Math.Min(5,Math.Min(w,h)/5);
                switch(edge)
                {
                    case MonitorBezel.Bottom:bezel.Height=thickness;bezel.VerticalAlignment=VerticalAlignment.Bottom;break;
                    case MonitorBezel.Top:bezel.Height=thickness;bezel.VerticalAlignment=VerticalAlignment.Top;break;
                    case MonitorBezel.Left:bezel.Width=thickness;bezel.HorizontalAlignment=HorizontalAlignment.Left;break;
                    case MonitorBezel.Right:bezel.Width=thickness;bezel.HorizontalAlignment=HorizontalAlignment.Right;break;
                }
                tile.Children.Add(bezel);
            }
            if(active&&w>=48&&h>=38&&t.CanRotate&&t.Rotation.HasValue&&CanEdit)
            {
                var rotate=ActionButton("↻",()=>RotateNext());rotate.MinHeight=24;rotate.Width=26;rotate.Padding=new(0);
                rotate.Background=Parallel.Selected;rotate.HorizontalAlignment=HorizontalAlignment.Right;rotate.VerticalAlignment=VerticalAlignment.Top;rotate.Margin=new(0,3,3,0);
                rotate.ToolTip=Ui.Pick("Повернуть на 90°","Rotate 90° clockwise");AutomationProperties.SetName(rotate,rotate.ToolTip.ToString()!);
                tile.Children.Add(rotate);
            }
            diagram.Children.Add(tile);tileViews[id]=tile;tileButtons[id]=b;
        }
        if(refocus&&selected is {} chosen&&tileButtons.TryGetValue(chosen,out var button)&&IsVisible)button.Focus();
    }

    void BeginDrag(MonitorId id,Point point)
    {
        if(!CanEdit||draft==null)return;
        dragBase=draft;dragId=id;dragPoint=point;dragScale=fitScale;dragOriginX=fitOriginX;dragOriginY=fitOriginY;dragging=false;
        if(!diagram.CaptureMouse()){dragBase=null;dragId=null;}
    }
    void OnDragMove(object sender,MouseEventArgs e)
    {
        if(dragBase==null||dragId is not {} id||e.LeftButton!=MouseButtonState.Pressed||!CanEdit)return;
        var delta=e.GetPosition(diagram)-dragPoint;
        if(!dragging&&delta.Length<4)return;
        dragging=true;var t=dragBase.Tiles.First(x=>x.Id==id);
        try
        {
            int x=(int)Math.Clamp(Math.Round(t.Bounds.X+delta.X/dragScale),-MonitorLayout.CoordinateLimit,MonitorLayout.CoordinateLimit);
            int y=(int)Math.Clamp(Math.Round(t.Bounds.Y+delta.Y/dragScale),-MonitorLayout.CoordinateLimit,MonitorLayout.CoordinateLimit);
            var next=dragBase.Move(id,x,y);
            if(draft!=null&&draft.Preview.SameLayout(next.Preview))return;
            ManualProfileEdit();draft=next;previewError=null;RefreshDetails();DrawDiagram();UpdateActions();
        }
        catch(InvalidOperationException){previewError=Ui.Pick("Недопустимое расположение.","Invalid arrangement.");UpdateStatus();}
    }
    void OnDragEnd(object sender,MouseButtonEventArgs e){if(dragBase!=null){EndDrag(true);e.Handled=true;}}
    void EndDrag(bool release)
    {
        if(dragBase==null)return;
        dragBase=null;dragId=null;dragging=false;
        if(release&&diagram.IsMouseCaptured)diagram.ReleaseMouseCapture();
        DrawDiagram(release);UpdateActions();
    }

    internal void SelectDisplay(MonitorId id)=>Select(id);
    internal bool MovePreview(MonitorId id,int x,int y,bool refocus=false)
    {
        if(!CanEdit||draft==null)return false;
        try{var next=draft.Move(id,x,y);ManualProfileEdit();draft=next;previewError=null;Render(refocus);return true;}
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException){previewError=Ui.Pick("Недопустимое расположение.","Invalid arrangement.");UpdateStatus();return false;}
    }
    internal bool RotateNext()
    {
        if(!CanEdit||draft==null||Selection is not {CanRotate:true,Rotation:not null} tile)return false;
        try{var next=draft.Rotate(tile.Id);ManualProfileEdit();draft=next;previewError=null;Render();return true;}
        catch(InvalidOperationException){previewError=Ui.Pick("Поворот недоступен.","Rotation unavailable.");UpdateStatus();return false;}
    }
    void RotateTo(MonitorRotation angle)
    {
        if(!CanEdit||draft==null||Selection is not {CanRotate:true,Rotation:not null} tile)return;
        try
        {
            var next=draft;for(int i=0;i<4;i++){var t=next.Tiles.First(x=>x.Id==tile.Id);if(t.Rotation==angle)break;next=next.Rotate(tile.Id);}
            ManualProfileEdit();draft=next;previewError=null;Render();
        }
        catch(InvalidOperationException){previewError=Ui.Pick("Поворот недоступен.","Rotation unavailable.");Render();}
    }
    internal void ResetPreview()
    {
        if(!CanEdit||draft==null)return;ClearNamedStage(false);SetProfileStatus("");draft=draft.Reset();previewError=null;transientResult=null;Render();
    }

    void RefreshDetails()
    {
        var tiles=draft?.Tiles??Array.Empty<MonitorTile>();
        if(tiles.Count>0&&(selected is not {} id||!tiles.Any(t=>t.Id==id)))selected=tiles.FirstOrDefault(t=>t.Primary)?.Id??tiles.FirstOrDefault()?.Id;
        var tile=Selection;
        updatingChoices=true;
        try
        {
            var existing=displayChoice.Items.OfType<ComboBoxItem>().ToArray();
            if(existing.Length!=tiles.Count||!existing.Select(x=>x.Tag).SequenceEqual(tiles.Select(t=>(object)t.Id)))
            {
                displayChoice.Items.Clear();
                foreach(var t in tiles)
                    displayChoice.Items.Add(new ComboBoxItem{Content=t.Name,Tag=t.Id,ToolTip=t.Name});
            }
            displayChoice.SelectedItem=displayChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>x.Tag is MonitorId choice&&choice==selected);
            rotationChoice.SelectedItem=rotationChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>x.Tag is MonitorRotation angle&&angle==tile?.Rotation);
        }
        finally{updatingChoices=false;}
        countLabel.Text=tiles.Count==0?"":Ui.Pick("Подключено: ","Connected: ")+tiles.Count;
        diagramHint.Text=draft==null?Ui.Pick("Обновите список для предпросмотра.","Refresh the display list to preview."):observed?.Pending==true?Ui.Pick("Временная конфигурация.","Temporary arrangement."):draft.Editable?Ui.Pick("Перетащите выбранный монитор. Только предпросмотр.","Drag a selected display. Preview only."):Ui.Pick("Расположение доступно только для просмотра.","Read-only display arrangement.");
        selectedName.Text=tile==null?Ui.Pick("Монитор не выбран","No display selected"):
            Ui.Pick("Монитор ","Display ")+(tiles.ToList().IndexOf(tile)+1)+(tile.Primary?" · "+Ui.Pick("Основной","Primary"):"");
        selectedName.ToolTip=tile?.Name;
        resolution.Text=tile is {Bounds.Width:>0,Bounds.Height:>0}?$"{tile.Bounds.Width} × {tile.Bounds.Height}":"—";
        sizeLabel.Visibility=tile?.Inches is double inches&&double.IsFinite(inches)&&inches>0?Visibility.Visible:Visibility.Collapsed;
        sizeLabel.Text=tile?.Inches is double physical&&double.IsFinite(physical)&&physical>0?
            physical.ToString("0.#",System.Globalization.CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"))+"″":"";
        orientation.Text=OrientationName(tile?.Rotation);orientation.Visibility=tile is {CanRotate:true,Rotation:not null}?Visibility.Collapsed:Visibility.Visible;
        rotationChoice.ToolTip=orientation.Text;
        AutomationProperties.SetName(rotationChoice,Ui.Pick("Ориентация монитора","Display orientation")+": "+orientation.Text);
        rotationChoice.Visibility=tile is {CanRotate:true,Rotation:not null}?Visibility.Visible:Visibility.Collapsed;
        displayChoice.Visibility=tiles.Count>0?Visibility.Visible:Visibility.Collapsed;
    }

    string ResultMessage(MonitorApplyResult result)=>result.Status switch
    {
        MonitorApplyStatus.Confirmed=>Ui.Pick("Расположение сохранено.","Display arrangement saved."),
        MonitorApplyStatus.Reverted=>Ui.Pick("Прежнее расположение восстановлено.","Original arrangement restored."),
        MonitorApplyStatus.TimedOutReverted=>Ui.Pick("Время истекло. Прежнее расположение восстановлено.","Time expired. Original arrangement restored."),
        MonitorApplyStatus.Busy=>Ui.Pick("Другая операция с мониторами ещё не завершена.","Another display operation is in progress."),
        MonitorApplyStatus.Stale=>Ui.Pick("Мониторы изменились. Обновите предпросмотр.","Displays changed. Refresh the preview."),
        MonitorApplyStatus.Rejected=>Ui.Pick("Windows не приняла расположение.","Windows rejected the arrangement."),
        MonitorApplyStatus.ExternalChange=>Ui.Pick("Конфигурация изменилась вне WinNotch. Прежнее расположение не подтверждено; проверьте параметры дисплеев Windows.","Displays changed outside WinNotch. Previous arrangement could not be verified; review Windows display settings."),
        MonitorApplyStatus.ConfirmationFailed=>Ui.Pick("Не удалось подтвердить сохранение расположения.","Could not confirm the saved arrangement."),
        MonitorApplyStatus.RollbackPending=>Ui.Pick("Восстановление прежнего расположения ожидает завершения. Повторите отмену при необходимости.","Restoration is pending. Retry revert if necessary."),
        MonitorApplyStatus.RollbackFailed=>Ui.Pick("Не удалось безопасно восстановить прежнее расположение. Повторите отмену.","Could not safely restore the original layout. Retry revert."),
        _=>""
    };

    void UpdateStatus()
    {
        string message="";Brush ink=Parallel.Muted;
        var result=transientResult??observed;
        if(previewError!=null){message=previewError;ink=Parallel.Danger;}
        else if(readError!=null){message=readError;ink=Parallel.Danger;}
        else if(controller.ShutdownInProgress){message=Ui.Pick("Изменения недоступны при завершении WinNotch.","Display editing is paused during shutdown.");ink=Parallel.Warning;}
        else if(result?.Pending==true){message=result.CanConfirm?Ui.Pick("Временная конфигурация","Temporary arrangement"):Ui.Pick("Требуется восстановление","Restoration required");ink=Parallel.Warning;}
        else if(result is {PersistenceUncertain:true})
        {
            message=Ui.Pick("Сохранение в Windows не подтверждено. Проверьте расположение дисплеев.","Windows persistence is unverified. Review the display arrangement.");ink=Parallel.Warning;
        }
        else if(result is {Status:MonitorApplyStatus.ExternalChange or MonitorApplyStatus.Stale or MonitorApplyStatus.Rejected or MonitorApplyStatus.ConfirmationFailed or MonitorApplyStatus.RollbackFailed or MonitorApplyStatus.RollbackPending})
        {message=ResultMessage(result);ink=Parallel.Danger;}
        else if(reads>0){message=Ui.Pick("Чтение мониторов…","Reading displays…");}
        else if(operating){message=Ui.Pick("Проверка расположения…","Checking display arrangement…");}
        else if(draft==null){message=Ui.Pick("Мониторы недоступны. Обновите список.","Displays unavailable. Refresh to retry.");}
        else if(!draft.Editable){message=Ui.Pick("Расположение недоступно для редактирования.","This display arrangement is read-only.");ink=Parallel.Warning;}
        else if(draft.Dirty){message=Ui.Pick("Предпросмотр · не применено","Preview · not applied");}
        else if(result is {Status:MonitorApplyStatus.Confirmed or MonitorApplyStatus.Reverted or MonitorApplyStatus.TimedOutReverted})
        {message=ResultMessage(result);ink=Parallel.Positive;}
        else message=Ui.Pick("Относительные координаты рабочего стола","Relative desktop bounds");
        status.Text=message;status.Foreground=ink;
        status.ToolTip=result?.Detail??draft?.Original.ReadOnlyReason;
    }

    // Confirmation belongs to exactly the modal the user has seen, not the
    // latest controller token if a background notification is still queued.
    bool DisplayedTokenMatches(MonitorApplyResult latest)=>
        observed is {Pending:true,Token:Guid shown}&&latest.Pending&&latest.Token==shown;
    bool HasGeometryFor(MonitorApplyResult shown)=>
        shown.Token.HasValue&&readForToken==shown.Token&&draft is {Editable:true}&&readError==null;
    bool CanKeepDisplayed(MonitorApplyResult latest)=>
        attached&&!disposed&&!IsBusy&&!controller.ShutdownInProgress&&DisplayedTokenMatches(latest)&&
        observed!.CanConfirm&&latest.CanConfirm&&HasGeometryFor(observed)&&latest.DeadlineUtc>DateTimeOffset.UtcNow;
    void UpdateActions()
    {
        bool editing=CanEdit;
        if(BackAction!=null)BackAction.IsEnabled=!BlocksNavigation;
        reset.IsEnabled=editing&&draft?.Dirty==true;apply.IsEnabled=editing&&draft?.Dirty==true;
        refresh.IsEnabled=attached&&!disposed&&!IsBusy&&!controller.LastResult.Pending&&(draft?.Dirty!=true||readError!=null); refresh.ToolTip=draft?.Dirty==true?Ui.Pick("Сбросьте предпросмотр перед обновлением.","Reset the preview before refreshing."):Ui.Pick("Обновить список мониторов","Refresh display list");
        displayChoice.IsEnabled=draft?.Tiles.Count>0&&!controller.LastResult.Pending&&!operating;
        rotationChoice.IsEnabled=editing&&Selection is {CanRotate:true,Rotation:not null};
        var real=controller.LastResult;
        keep.IsEnabled=CanKeepDisplayed(real);
        revert.IsEnabled=attached&&!disposed&&!IsBusy&&DisplayedTokenMatches(real);
        UpdateStatus();UpdateProfileActions();
    }

    void UpdateCountdown()
    {
        var real=observed; if(real?.Pending!=true)return;
        if(real.CanConfirm&&real.DeadlineUtc is {} end)
        {
            double remaining=Math.Max(0,(end-DateTimeOffset.UtcNow).TotalSeconds);
            int seconds=(int)Math.Ceiling(remaining);
            modalBody.Text=seconds>0?Ui.Pick("Возврат через ","Reverting in ")+seconds+Ui.Pick(" сек."," seconds"):
                Ui.Pick("Время истекло. Ожидаем восстановления…","Time expired. Waiting for rollback…");
            if(!HasGeometryFor(real))modalBody.Text+="\n"+(reads>0||queuedRead?Ui.Pick("Чтение текущего расположения. Подтверждение недоступно.","Reading current arrangement. Keep unavailable."):Ui.Pick("Не удалось проверить расположение. Используйте возврат.","Could not verify arrangement. Use Revert."));
            countdown.Value=Math.Clamp(remaining,0,countdown.Maximum);
        }
        else modalBody.Text=ResultMessage(real)+(real.PersistenceUncertain?" "+Ui.Pick("Сохранение в Windows не подтверждено.","Windows persistence is unverified."):"");
    }

    void UpdateOverlay()
    {
        var real=observed??controller.LastResult;
        bool notice=!real.Pending&&!ReferenceEquals(dismissedNotice,real)&&real.Status is MonitorApplyStatus.ExternalChange or MonitorApplyStatus.ConfirmationFailed;
        bool shown=real.Pending||notice;
        bool wasVisible=overlay.Visibility==Visibility.Visible;
        overlay.Visibility=shown?Visibility.Visible:Visibility.Collapsed;panes.IsEnabled=!shown&&!operating;
        if(real.Pending)
        {
            modalTitle.Text=real.CanConfirm?Ui.Pick("Оставить изменения?","Keep display changes?"):
                Ui.Pick("Восстановление расположения","Restore display arrangement");
            keep.Tag=revert.Tag=real.Token;keep.Visibility=real.CanConfirm?Visibility.Visible:Visibility.Collapsed;
            revert.Visibility=Visibility.Visible;closeNotice.Visibility=Visibility.Collapsed;
            revert.Content=real.CanConfirm?Ui.Pick("Вернуть","Revert"):Ui.Pick("Повторить отмену","Retry revert");
            AutomationProperties.SetName(revert,revert.Content.ToString()!);
            countdown.Visibility=real.CanConfirm?Visibility.Visible:Visibility.Collapsed;
            UpdateCountdown();if(attached&&!pulse.IsEnabled)pulse.Start();
        }
        else
        {
            pulse.Stop();
            if(notice)
            {
                modalTitle.Text=real.Status==MonitorApplyStatus.ExternalChange?Ui.Pick("Конфигурация мониторов изменилась","Display topology changed"):
                    Ui.Pick("Сохранение не подтверждено","Confirmation failed");
                modalBody.Text=ResultMessage(real)+(real.PersistenceUncertain?" "+Ui.Pick("Состояние сохранения в Windows неизвестно.","Windows persistence is unverified."):"");
                keep.Visibility=revert.Visibility=countdown.Visibility=Visibility.Collapsed;closeNotice.Visibility=Visibility.Visible;
            }
        }
        if(shown&&!wasVisible&&IsLoaded&&IsVisible)
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(overlay.Visibility==Visibility.Visible&&IsVisible){if(closeNotice.Visibility==Visibility.Visible)closeNotice.Focus();else revert.Focus();}}));
    }

    void DismissNotice(){dismissedNotice=observed;UpdateOverlay();UpdateActions();SectionHeightChanged?.Invoke();}
    void Render(bool refocus=false)
    {
        bool hasTiles=draft?.Tiles.Count>0; detailsSide.Visibility=divider.Visibility=apply.Visibility=reset.Visibility=hasTiles?Visibility.Visible:Visibility.Collapsed; diagramFrame.Height=hasTiles||observed?.Pending==true?174:96; diagramHint.Visibility=hasTiles?Visibility.Visible:Visibility.Collapsed; Fit(fittedWidth);RefreshDetails();DrawDiagram(refocus);UpdateOverlay();UpdateActions();
        panes.InvalidateMeasure();InvalidateMeasure();SectionHeightChanged?.Invoke();
    }

    // Public to the synthetic fixture and Loaded only. A reopened page reads
    // current controller state, including any outstanding rollback token.
    internal async Task InitializeAsync()
    {
        if(disposed||attached)return;
        attached=true;controller.Changed+=ControllerChanged;observed=controller.LastResult;
        if(observed.Pending){draft=null;readForToken=null;}
        readError=null;previewError=null;transientResult=null;queuedRead=false;Render();
        await ReadCoreAsync();
    }
    void Detach()
    {
        if(!attached)return;
        attached=false;controller.Changed-=ControllerChanged;++readTicket;queuedRead=false;ProfilesDetached();pulse.Stop();EndDrag(true);
    }
    public void Dispose()
    {
        if(disposed)return;Detach();disposed=true;pulse.Stop();
    }

    void ControllerChanged(MonitorApplyResult _)
    {
        // Notifications can arrive out of order on background threads.
        // Never trust the event argument; read the authoritative shared result.
        if(Dispatcher.HasShutdownStarted||Dispatcher.HasShutdownFinished)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>{if(attached&&!disposed)Observe();}));
    }
    void Observe()
    {
        if(!attached||disposed)return;
        var latest=controller.LastResult;if(ReferenceEquals(observed,latest)){UpdateActions();return;}
        var prior=observed; observed=latest;transientResult=null;previewError=null;EndDrag(true);InvalidateProfileObservation();
        if(!latest.Pending&&latest.Status!=MonitorApplyStatus.Unchanged)
        {
            // Terminal outcome must use freshly read actual geometry, never
            // the candidate merely because Apply/Keep returned.
            draft=null;readForToken=null;readError=null;++readTicket;queuedRead=true;
        }
        else if(latest.Pending&&(prior?.Token!=latest.Token||prior?.Pending!=true))
        {
            // Even a verified apply gets an authoritative read. Do not expose
            // A geometry under B confirmation, or confirm on a failed read.
            draft=null;readForToken=null;readError=null;++readTicket;queuedRead=true;
        }
        else if(latest.Pending&&draft==null){queuedRead=true;}
        Render();KickRead();
    }

    void KickRead()
    {
        if(!attached||disposed||operating||reads>0||profileBusy||!queuedRead)return;
        queuedRead=false;_=ReadCoreAsync();
    }
    async Task ReadCoreAsync()
    {
        if(!attached||disposed)return;
        if(operating||reads>0||profileBusy){queuedRead=true;return;}
        long ticket=++readTicket;var resultAtStart=controller.LastResult;
        reads++;readError=null;Render();
        try
        {
            var loaded=await controller.ReadAsync();
            if(!attached||disposed||ticket!=readTicket)return;
            if(!ReferenceEquals(resultAtStart,controller.LastResult)){queuedRead=true;Observe();return;}
            draft=loaded;readForToken=resultAtStart.Pending?resultAtStart.Token:null;
        }
        catch(Exception ex)
        {
            if(!attached||disposed||ticket!=readTicket)return;
            if(!ReferenceEquals(resultAtStart,controller.LastResult)){queuedRead=true;Observe();return;}
            Trace.TraceWarning(ex.Message);draft=null;readForToken=null;selected=null;
            readError=Ui.Pick("Не удалось прочитать мониторы. Повторите обновление.","Could not read displays. Refresh to retry.");
        }
        finally
        {
            reads--;
            if(attached&&!disposed){Render();KickRead();}
        }
    }

    internal Task RefreshAsync()
    {
        if(!attached||disposed||IsBusy||controller.LastResult.Pending||draft?.Dirty==true&&readError==null)return Task.CompletedTask;
        transientResult=null;previewError=null;return ReadCoreAsync();
    }

    async Task OperateAsync(Func<Task<MonitorApplyResult>> operation)
    {
        if(!attached||disposed||operating||reads>0||profileBusy)return;
        operating=true;++readTicket;transientResult=null;previewError=null;EndDrag(true);Render();
        MonitorApplyResult? result=null;
        try{result=await operation();}
        catch(Exception ex){Trace.TraceWarning(ex.Message);previewError=Ui.Pick("Не удалось завершить операцию. Проверьте мониторы.","Could not complete the display operation. Review displays.");}
        finally{operating=false;}
        if(!attached||disposed)return;
        Observe();
        if(result!=null&&!ReferenceEquals(result,controller.LastResult)&&!controller.LastResult.Pending)
            transientResult=result; // Busy/stale response may be intentionally un-published.
        Render();KickRead();
    }

    internal Task ApplyPreviewAsync()
    {
        if(!CanEdit||draft is not {Dirty:true} current)return Task.CompletedTask;
        return profileStage is {} stage?ApplyNamedProfileAsync(stage,current):OperateAsync(()=>controller.ApplyAsync(current));
    }
    internal Task KeepAsync()
    {
        var result=controller.LastResult;
        if(!DisplayedTokenMatches(result)){Observe();return Task.CompletedTask;}
        if(!CanKeepDisplayed(result)||observed?.Token is not {} token)return Task.CompletedTask;
        return OperateAsync(()=>controller.ConfirmAsync(token));
    }
    internal Task RevertAsync()
    {
        var result=controller.LastResult;
        if(!DisplayedTokenMatches(result)){Observe();return Task.CompletedTask;}
        if(observed?.Token is not {} token)return Task.CompletedTask;
        return OperateAsync(()=>controller.RevertAsync(token));
    }
}
