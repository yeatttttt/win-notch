using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace WinNotch.Widgets;

internal sealed partial class ClipBoardPage
{
    static readonly ControlTemplate ParallelFilterTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Grid Background="Transparent">
            <Border x:Name="Focus" BorderBrush="Transparent" BorderThickness="1" CornerRadius="3"/>
            <ContentPresenter Margin="{TemplateBinding Padding}" VerticalAlignment="Center"/>
            <Border x:Name="Underline" Height="2" Margin="4,0,4,0" VerticalAlignment="Bottom"
                    Background="{DynamicResource Accent}" Visibility="Collapsed"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter Property="Foreground" Value="{DynamicResource LinearText}"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Focus" Property="BorderBrush" Value="{DynamicResource LinearNavFocus}"/>
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter Property="Opacity" Value=".5"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    DockPanel? parallelHeader;
    Grid? parallelBody;
    ScrollViewer? parallelRows;
    Border? parallelOverlay;
    TextBlock? parallelPrompt,parallelExplanation;
    Button? parallelConfirm;
    internal event Action<bool>? ClearDialogChanged;
    bool lastDialogVisible;

    static void ApplyParallelFilterState(Button tab,bool selected)
    {
        tab.Foreground=selected?Parallel.Ink:Parallel.Muted;
        tab.Background=Brushes.Transparent;
        // A dedicated local template instance uses the actual selected state
        // via its underline; never set IsDefault for group navigation.
        tab.ApplyTemplate();
        if(tab.Template.FindName("Underline",tab) is Border line)line.Visibility=selected?Visibility.Visible:Visibility.Collapsed;
        tab.Loaded-=UpdateFilterOnLoad;
        tab.Loaded+=UpdateFilterOnLoad;
    }

    static void UpdateFilterOnLoad(object sender,RoutedEventArgs e)
    {
        if(sender is not Button button)return;
        button.ApplyTemplate();
        if(button.Template.FindName("Underline",button) is Border line)
            line.Visibility=string.IsNullOrEmpty(AutomationProperties.GetItemStatus(button))?Visibility.Collapsed:Visibility.Visible;
    }

    void AddParallelGroupOverflow(DockPanel header)
    {
        var more=new Button{Content="\uE712",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=12,Width=22,Height=24,Padding=new(0),Tag="group-overflow",ToolTip=Ui.Pick("Все группы","All groups")};
        more.SetResourceReference(StyleProperty,"LinearNav");AutomationProperties.SetName(more,(string)more.ToolTip);SetDock(more,Dock.Right);header.Children.Add(more);
        more.Click+=(_,_)=>
        {
            var menu=BuildParallelGroupOverflowMenu();menu.PlacementTarget=more;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;more.ContextMenu=menu;menu.IsOpen=true;
        };
    }

    internal ContextMenu BuildParallelGroupOverflowMenu()
    {
        var menu=StyledGroupMenu(trackGroupInput:true);
        foreach(var id in groupTabs.Keys){var item=GroupCommand(FilterLabel(id),"overflow-group-"+id,()=>SetGroup(id));item.IsCheckable=true;item.IsChecked=id==group;menu.Items.Add(item);}
        return menu;
    }

    void BuildParallelBody(DockPanel footer)
    {
        parallelBody=new Grid{ClipToBounds=true};
        parallelRows=Oled.Scroll(rows);parallelBody.Children.Add(parallelRows);
        footer.Margin=new(0,2,0,0);status.FontSize=10.5;status.TextTrimming=TextTrimming.CharacterEllipsis;
        parallelOverlay=new Border{Background=Oled.BrushFrom("#B0000000"),Visibility=Visibility.Collapsed,Padding=new(4)};
        var panel=new Border{Background=Parallel.Fill,BorderBrush=Parallel.Selected,BorderThickness=new(1),
            CornerRadius=new(8),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Width=268,MaxWidth=268,Padding=new(11)};
        panel.SetBinding(MaxWidthProperty,new System.Windows.Data.Binding("ActualWidth"){Source=parallelOverlay});
        var dialog=new StackPanel();
        parallelPrompt=Parallel.Text("",14,Parallel.Ink,true);parallelPrompt.TextWrapping=TextWrapping.Wrap;
        parallelExplanation=Parallel.Text("",11,Parallel.Muted);parallelExplanation.Margin=new(0,6,0,8);parallelExplanation.TextWrapping=TextWrapping.Wrap;
        dialog.Children.Add(parallelPrompt);dialog.Children.Add(parallelExplanation);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        cancelClear.Width=74;cancelClear.Margin=new(0,0,6,0);cancelClear.Height=24;
        parallelConfirm=new Button{Tag="confirm-clear",Height=24,MinWidth=72,Padding=new(8,0,8,0),Foreground=Parallel.Danger};
        parallelConfirm.Click+=(_,_)=>ConfirmClear();
        actions.Children.Add(cancelClear);actions.Children.Add(parallelConfirm);dialog.Children.Add(actions);
        panel.Child=Oled.Scroll(dialog);parallelOverlay.Child=panel;
        panel.MaxHeight=146;
        KeyboardNavigation.SetTabNavigation(panel,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(panel,KeyboardNavigationMode.Cycle);
        parallelOverlay.PreviewMouseDown+=(_,e)=>{if(!Inside(e.OriginalSource as DependencyObject,panel)){e.Handled=true;CancelClear();}};
        parallelOverlay.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;CancelClear();}};
        AutomationProperties.SetName(panel,Ui.Pick("Подтверждение очистки","Confirm clipboard clear"));
        parallelBody.Children.Add(parallelOverlay);Children.Add(parallelBody);
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)CancelClear();};
        RefreshParallelConfirmation();
    }

    static bool Inside(DependencyObject? source,DependencyObject target)
    {
        for(var node=source;node!=null;node=Windowing.InputTree.Parent(node))if(ReferenceEquals(node,target))return true;
        return false;
    }

    internal bool IsClearConfirmationSource(DependencyObject? source)=>parallelOverlay?.Child is {} content&&Inside(source,content);

    void RefreshParallelConfirmation()
    {
        if(parallelOverlay==null||parallelPrompt==null||parallelExplanation==null||parallelConfirm==null)return;
        bool open=ClearDialogOpen;
        parallelOverlay.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        if(parallelHeader!=null)parallelHeader.IsEnabled=!open;
        if(parallelRows!=null)parallelRows.IsEnabled=!open;
        if(open)
        {
            int count=ClearCandidates(clips,group).Count(pendingClear!.Contains);
            bool favorites=group==ClipboardGroupCatalog.Favorites;
            parallelPrompt.Text=favorites?Ui.Pick("Очистить избранное?","Clear favorites?"):
                Ui.Pick($"Очистить «{FilterLabel(group)}»?",$"Clear {FilterLabel(group)}?");
            parallelExplanation.Text=favorites?Ui.Pick("Только снять звёздочки. История сохранится.","Only removes stars. History stays."):
                Ui.Pick("Удалятся только выбранные записи. Избранное останется.","Only entries in this filter are removed. Favorites stay.");
            parallelConfirm.Content=favorites?Ui.Pick($"Снять {count}",$"Unstar {count}"):Ui.Pick($"Удалить {count}",$"Clear {count}");
            AutomationProperties.SetName(parallelConfirm,parallelConfirm.Content.ToString());
        }
        if(lastDialogVisible!=open){lastDialogVisible=open;ClearDialogChanged?.Invoke(open);}
    }

    void BuildParallelRow(DockPanel row,Button copy,Button remove,Button star,Button groupAction,Snippet clip,int categoryId,string category)
    {
        row.Height=26;
        if(clip.CapturedAt is DateTimeOffset when)copy.ToolTip=copy.ToolTip+" · "+when.ToLocalTime().ToString("g",System.Globalization.CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"));
        row.ClipToBounds=true;
        copy.Padding=new(3,0,3,0);
        // Keep all action targets at constant geometry. They appear on hover or
        // keyboard focus; the idle lane displays only actual capture age/star.
        var suffix=new Grid{Width=68,ClipToBounds=true,VerticalAlignment=VerticalAlignment.Center};
        var idle=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        if(clip.Favorite)idle.Children.Add(Parallel.Text("★",11,GroupInk(ClipboardGroupCatalog.Favorites)));
        if(clip.CapturedAt is DateTimeOffset captured)
        {
            var age=Parallel.Text(CapturedAge(captured),10.5,Parallel.Muted);
            age.Margin=new(4,0,3,0);age.ToolTip=captured.ToLocalTime().ToString("g",System.Globalization.CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"));
            AutomationProperties.SetName(age,age.ToolTip.ToString());age.Tag="clip-age";idle.Children.Add(age);
        }
        suffix.Children.Add(idle);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Opacity=0};
        foreach(var action in new[]{groupAction,star,remove}){action.Width=22;action.Height=24;actions.Children.Add(action);}
        suffix.Children.Add(actions);
        void Active()
        {
            bool shown=row.IsMouseOver||row.IsKeyboardFocusWithin;
            idle.Opacity=shown?0:1;actions.Opacity=shown?1:0;actions.IsHitTestVisible=shown;
        }
        row.MouseEnter+=(_,_)=>Active();row.MouseLeave+=(_,_)=>Active();row.IsKeyboardFocusWithinChanged+=(_,_)=>Active();Active();
        SetDock(suffix,Dock.Right);row.Children.Add(suffix);
        if(group==ClipboardGroupCatalog.All)
        {
            FrameworkElement mark=impulse?new Border{Width=3,Height=15,Background=GroupInk(categoryId),CornerRadius=new(1.5),VerticalAlignment=VerticalAlignment.Center,Margin=new(3,0,5,0),ToolTip=category,Tag="category-marker"}:
                new Ellipse{Width=6,Height=6,Fill=GroupInk(categoryId),VerticalAlignment=VerticalAlignment.Center,Margin=new(3,0,5,0),ToolTip=category,Tag="category-marker"};
            AutomationProperties.SetName(mark,category);SetDock(mark,Dock.Right);row.Children.Add(mark);
        }
        row.Children.Add(copy);
    }

    internal static string CapturedAge(DateTimeOffset captured)
    {
        double seconds=Math.Max(0,(DateTimeOffset.UtcNow-captured).TotalSeconds);
        return seconds<60?Ui.Pick("сейчас","now"):seconds<3600?Ui.Pick($"{(int)(seconds/60)} мин",$"{(int)(seconds/60)} min"):
            seconds<86400?Ui.Pick($"{(int)(seconds/3600)} ч",$"{(int)(seconds/3600)} h"):Ui.Pick($"{(int)(seconds/86400)} д",$"{(int)(seconds/86400)} d");
    }
}
