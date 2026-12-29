using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed partial class NoteBook
{
    internal enum NoteVisualState { Loading, Ready, Editing, Saved, SaveFailed, OpenFailed }
    bool loadInProgress, narrowParallel;
    NoteVisualState visualState;
    Grid? parallelList, parallelEditor, parallelTextHost;
    Border? parallelDivider;
    TextBlock? noteTitle, emptyList;
    Button? retry, cancelDelete, confirmDelete;
    StackPanel? deletePrompt, parallelFooter;
    int? deleteIndex;
    internal bool ParallelPresentation=>parallel;
    internal bool NarrowParallel=>narrowParallel;
    internal event Action? SectionHeightChanged;
    internal NoteVisualState PresentationState=>visualState;
    internal bool DeleteConfirmationOpen=>deleteIndex.HasValue;
    internal Button? BackAction {get;private set;}
    internal void AttachBack(Action back)
    {
        if(!parallel||BackAction!=null||parallelList==null)return;
        var header=parallelList.Children.OfType<DockPanel>().Single();
        var button=BackAction=new Button();NoteAction(button,"‹",Ui.Pick("Назад к утилитам","Back to utilities"),quiet:true);button.FontSize=17;button.Width=25;button.Margin=new(0,0,4,0);
        button.Click+=(_,_)=>back();DockPanel.SetDock(button,Dock.Left);header.Children.Insert(0,button);
    }
    internal void CancelDeleteConfirmation()=>CancelParallelDelete(true);

    // Legacy storage has only ordered strings. The first line is an index
    // label, not a separately editable title. Neither dates nor groups exist.
    sealed class ParallelNoteRow : StackPanel
    {
        readonly TextBlock title=Parallel.Text("",12,Parallel.Ink,true);
        readonly TextBlock preview=Parallel.Text("",10.5,Parallel.Muted);
        internal ParallelNoteRow(string text)
        {
            ClipToBounds=true;
            Children.Add(title);
            preview.Margin=new(0,2,0,0);Children.Add(preview);
            Update(text);
        }
        internal void Update(string text)
        {
            title.Text=LabelTitle(text);
            title.ToolTip=title.Text;
            var trimmed=text.TrimStart();
            int split=trimmed.IndexOf('\n');
            var rest=split<0?"":trimmed[(split+1)..].Trim();
            preview.Text=ClipLabel(rest.Replace("\r"," ").Replace("\n"," "),180);
            preview.Visibility=string.IsNullOrEmpty(preview.Text)?Visibility.Collapsed:Visibility.Visible;
            AutomationProperties.SetName(this,title.Text);
        }
    }

    static string ClipLabel(string text,int limit)=>text.Length<=limit?text:text[..limit]+"…";
    static string LabelTitle(string text)=>ClipLabel(Title(text),320);

    static void DetachNoteElement(FrameworkElement child)
    {
        if(child.Parent is Panel panel)panel.Children.Remove(child);
    }

    static TextBlock NoteLabel(string text,double size,Brush ink,bool semibold=false)
    {
        var label=Parallel.Text(text,size,ink,semibold);
        return label;
    }

    static void NoteAction(Button button,string caption,string accessible,bool danger=false,bool quiet=false)
    {
        button.Content=caption;button.FontFamily=Parallel.Font;button.FontSize=11;button.Height=double.NaN;
        button.MinHeight=25;button.MinWidth=25;button.Width=double.NaN;
        button.Background=quiet?Brushes.Transparent:danger?Oled.BrushFrom("#25171A"):Parallel.Fill;
        button.Foreground=danger?Parallel.Danger:Parallel.Ink;
        button.BorderBrush=quiet?Brushes.Transparent:danger?Oled.BrushFrom("#402328"):Parallel.Hairline;
        button.BorderThickness=quiet?new(0):new(1);button.Margin=new(0);button.Padding=quiet?new(4,2,4,2):new(7,3,7,3);
        button.HorizontalContentAlignment=HorizontalAlignment.Center;button.VerticalContentAlignment=VerticalAlignment.Center;
        button.ToolTip=accessible;AutomationProperties.SetName(button,accessible);
    }

    static Style NoteIndexStyle()
    {
        var style=new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,5,8,5)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(0,0,0,2)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty,30d));
        var template=new ControlTemplate(typeof(ListBoxItem));
        var face=new FrameworkElementFactory(typeof(Border),"Face");
        face.SetValue(Border.BackgroundProperty,Brushes.Transparent);face.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
        face.SetValue(Border.BorderBrushProperty,Brushes.Transparent);face.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        face.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);face.AppendChild(content);
        template.VisualTree=face;
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Fill,"Face"));template.Triggers.Add(hover);
        var selected=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};
        selected.Setters.Add(new Setter(Border.BackgroundProperty,Parallel.Selected,"Face"));template.Triggers.Add(selected);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusWithinProperty,Value=true};
        focus.Setters.Add(new Setter(Border.BorderBrushProperty,Parallel.Cpu,"Face"));template.Triggers.Add(focus);
        style.Setters.Add(new Setter(Control.TemplateProperty,template));return style;
    }

    void BuildParallel()
    {
        foreach(var element in new FrameworkElement[]{index,editor,state,remove,add})DetachNoteElement(element);
        Children.Clear();ColumnDefinitions.Clear();RowDefinitions.Clear();Parallel.ApplyHeader(Resources);
        ColumnDefinitions.Add(new ColumnDefinition{Width=new(36,GridUnitType.Star)});
        ColumnDefinitions.Add(new ColumnDefinition{Width=new(64,GridUnitType.Star)});
        RowDefinitions.Add(new RowDefinition{Height=new(1,GridUnitType.Star)});
        RowDefinitions.Add(new RowDefinition{Height=new(0)});

        parallelList=new Grid{Margin=new(0,0,12,0)};
        parallelList.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        parallelList.RowDefinitions.Add(new RowDefinition{Height=new(1,GridUnitType.Star)});
        var listHeader=new DockPanel{Margin=new(0,0,0,6)};
        NoteAction(add,"＋",Ui.Pick("Новая заметка","New note"),quiet:true);
        add.FontSize=16;add.Width=26;add.MinHeight=26;
        DockPanel.SetDock(add,Dock.Right);listHeader.Children.Add(add);
        var heading=NoteLabel(Ui.Pick("Заметки","Notes"),15,Parallel.Ink,true);
        heading.VerticalAlignment=VerticalAlignment.Center;listHeader.Children.Add(heading);parallelList.Children.Add(listHeader);
        var listBody=new Grid();SetRow(listBody,1);
        index.ItemContainerStyle=NoteIndexStyle();index.Padding=new(0);index.BorderThickness=new(0);
        index.Background=Brushes.Transparent;index.Foreground=Parallel.Ink;index.FontFamily=Parallel.Font;
        ScrollViewer.SetCanContentScroll(index,true);
        ScrollViewer.SetVerticalScrollBarVisibility(index,ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(index,ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(index,Ui.Pick("Список заметок","Notes list"));
        // A visible row click must change selection even when the host has
        // not yet obtained native keyboard focus. WPF's default ListBoxItem
        // mouse selection can depend on Focus() succeeding. Leave the event
        // unhandled so normal keyboard/focus behavior still works.
        index.PreviewMouseDown+=(_,e)=>
        {
            if(e.ChangedButton!=MouseButton.Left||disposed||document==null||e.OriginalSource is not DependencyObject source)return;
            if(ItemsControl.ContainerFromElement(index,source) is not ListBoxItem row)return;
            int target=index.ItemContainerGenerator.IndexFromContainer(row);
            if(target>=0&&target<notes.Count&&target!=index.SelectedIndex)index.SelectedIndex=target;
        };
        listBody.Children.Add(index);
        emptyList=NoteLabel("",11.5,Parallel.Muted);emptyList.TextWrapping=TextWrapping.Wrap;
        emptyList.TextTrimming=TextTrimming.None;emptyList.Margin=new(8,0,8,0);
        emptyList.HorizontalAlignment=HorizontalAlignment.Center;emptyList.VerticalAlignment=VerticalAlignment.Center;
        emptyList.TextAlignment=TextAlignment.Center;emptyList.IsHitTestVisible=false;listBody.Children.Add(emptyList);
        parallelList.Children.Add(listBody);Children.Add(parallelList);

        parallelEditor=new Grid();
        parallelEditor.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        parallelEditor.RowDefinitions.Add(new RowDefinition{Height=new(1,GridUnitType.Star)});
        parallelEditor.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var editHeader=new DockPanel{Margin=new(0,0,0,7)};
        NoteAction(remove,Ui.Pick("Удалить","Delete"),Ui.Pick("Удалить выбранную заметку","Delete selected note"),quiet:true);
        remove.Foreground=Parallel.Muted;remove.Margin=new(6,0,0,0);DockPanel.SetDock(remove,Dock.Right);editHeader.Children.Add(remove);
        noteTitle=NoteLabel(Ui.Pick("Редактор","Editor"),15,Parallel.Ink,true);
        noteTitle.VerticalAlignment=VerticalAlignment.Center;editHeader.Children.Add(noteTitle);parallelEditor.Children.Add(editHeader);

        var textHost=parallelTextHost=new Grid{ClipToBounds=true};SetRow(textHost,1);
        editor.Background=Brushes.Transparent;editor.Foreground=Parallel.Ink;editor.CaretBrush=Parallel.Ink;
        editor.FontFamily=Parallel.Font;editor.FontSize=12;editor.Padding=new(1,2,1,2);
        editor.Margin=new(0);editor.BorderThickness=new(1);editor.MinHeight=0;
        editor.Resources["LinearBorder"]=Brushes.Transparent;
        editor.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        textHost.Children.Add(editor);
        // The shared TextBox template aligns the note placeholder with the
        // actual content host and caret instead of an independent overlay.
        parallelEditor.Children.Add(textHost);

        var footer=parallelFooter=new StackPanel{Margin=new(0,6,0,0)};SetRow(footer,2);
        var statusLine=new DockPanel();
        retry=new Button();NoteAction(retry,Ui.Pick("Повторить","Retry"),Ui.Pick("Повторить","Retry"));
        retry.Margin=new(6,0,0,0);retry.Visibility=Visibility.Collapsed;DockPanel.SetDock(retry,Dock.Right);
        statusLine.Children.Add(retry);
        state.FontFamily=Parallel.Font;state.FontSize=10.5;state.Foreground=Parallel.Muted;
        state.FontWeight=FontWeights.Normal;state.Margin=new(0);state.VerticalAlignment=VerticalAlignment.Center;
        state.TextWrapping=TextWrapping.Wrap;state.TextTrimming=TextTrimming.None;
        AutomationProperties.SetLiveSetting(state,AutomationLiveSetting.Polite);
        statusLine.Children.Add(state);footer.Children.Add(statusLine);
        retry.Click+=async (_,_)=>{
            if(disposed||Voice.ManualNoteDrafts.InputBlocked)return;
            if(visualState==NoteVisualState.OpenFailed)await LoadBookAsync(true);
            else if(visualState==NoteVisualState.SaveFailed)Save();
        };

        deletePrompt=new StackPanel{Margin=new(0,5,0,0),Visibility=Visibility.Collapsed};
        var warning=NoteLabel(Ui.Pick("Удалить выбранную заметку? Отменить нельзя.","Delete this note? This cannot be undone."),11.5,Parallel.Ink,true);
        warning.TextWrapping=TextWrapping.Wrap;warning.TextTrimming=TextTrimming.None;deletePrompt.Children.Add(warning);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,5,0,0)};
        cancelDelete=new Button();NoteAction(cancelDelete,Ui.Pick("Отмена","Cancel"),Ui.Pick("Отменить удаление","Cancel deletion"));
        cancelDelete.Margin=new(0,0,6,0);actions.Children.Add(cancelDelete);
        confirmDelete=new Button();NoteAction(confirmDelete,Ui.Pick("Удалить","Delete"),Ui.Pick("Подтвердить удаление заметки","Confirm note deletion"),danger:true);
        actions.Children.Add(confirmDelete);deletePrompt.Children.Add(actions);footer.Children.Add(deletePrompt);
        cancelDelete.Click+=(_,_)=>CancelParallelDelete(true);
        confirmDelete.Click+=(_,_)=>ConfirmParallelDelete();
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&deleteIndex.HasValue){e.Handled=true;CancelParallelDelete(true);}};
        parallelEditor.Children.Add(footer);
        parallelDivider=new Border{Child=parallelEditor,BorderBrush=Parallel.Hairline,BorderThickness=new(1,0,0,0),
            Padding=new(12,0,0,0)};
        SetColumn(parallelDivider,1);Children.Add(parallelDivider);
        SizeChanged+=(_,e)=>{if(e.WidthChanged)ConfigureParallelWidth(e.NewSize.Width);};
    }

    // One instance of the index and editor survives responsive reflow. No
    // re-binding, text reset or draft reload as the user turns a monitor.
    internal void ConfigureParallelWidth(double width)
    {
        if(!parallel||parallelList==null||parallelDivider==null||width<=0||!double.IsFinite(width))return;
        bool narrow=width<420;
        if(narrow==narrowParallel)return;
        narrowParallel=narrow;
        if(narrow)
        {
            ColumnDefinitions[0].Width=new(1,GridUnitType.Star);ColumnDefinitions[1].Width=new(0);
            RowDefinitions[0].Height=new(134);RowDefinitions[1].Height=new(1,GridUnitType.Star);
            SetRow(parallelList,0);SetColumn(parallelList,0);SetRow(parallelDivider,1);SetColumn(parallelDivider,0);
            parallelList.Margin=new(0,0,0,8);parallelDivider.BorderThickness=new(0,1,0,0);parallelDivider.Padding=new(0,8,0,0);
            Height=342;
        }
        else
        {
            ColumnDefinitions[0].Width=new(36,GridUnitType.Star);ColumnDefinitions[1].Width=new(64,GridUnitType.Star);
            RowDefinitions[0].Height=new(1,GridUnitType.Star);RowDefinitions[1].Height=new(0);
            SetRow(parallelList,0);SetColumn(parallelList,0);SetRow(parallelDivider,0);SetColumn(parallelDivider,1);
            parallelList.Margin=new(0,0,12,0);parallelDivider.BorderThickness=new(1,0,0,0);parallelDivider.Padding=new(12,0,0,0);
            Height=238;
        }
        RevealParallelSelection();SectionHeightChanged?.Invoke();
    }

    void RevealParallelSelection()
    {
        if(!parallel||index.SelectedItem is not object selected)return;
        index.ScrollIntoView(selected);
        _=Dispatcher.BeginInvoke(new Action(()=>
        {
            if(disposed||!ReferenceEquals(index.SelectedItem,selected))return;
            index.ScrollIntoView(selected);
            if(index.ItemContainerGenerator.ContainerFromItem(selected) is not FrameworkElement row)return;
            row.BringIntoView();
            // The Oled ScrollViewer has a custom template; a logical index
            // scroll also works when its ordinary BringIntoView route has not
            // yet been connected to a presentation source.
            if(FindIndexScroll(index) is not ScrollViewer scroll||row.ActualHeight<=0)return;
            double top=row.TranslatePoint(new Point(),scroll).Y;
            if(top>=0&&top+row.ActualHeight<=scroll.ActualHeight+1)return;
            if(scroll.CanContentScroll&&VirtualizingPanel.GetScrollUnit(index)==ScrollUnit.Item)
                scroll.ScrollToVerticalOffset(index.SelectedIndex);
            else scroll.ScrollToVerticalOffset(scroll.VerticalOffset+
                (top<0?top:Math.Max(0,top+row.ActualHeight-scroll.ViewportHeight)));
        }),DispatcherPriority.Loaded);
    }

    static ScrollViewer? FindIndexScroll(DependencyObject parent)
    {
        if(parent is ScrollViewer scroll)return scroll;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            if(FindIndexScroll(VisualTreeHelper.GetChild(parent,i)) is ScrollViewer child)return child;
        return null;
    }

    void SetNoteState(NoteVisualState next,string message)
    {
        visualState=next;state.Text=message;
        if(!parallel)return;
        state.Foreground=next is NoteVisualState.SaveFailed or NoteVisualState.OpenFailed?Parallel.Danger:
            next==NoteVisualState.Saved?Parallel.Positive:Parallel.Muted;
        if(retry!=null)
        {
            bool isFailure=next is NoteVisualState.SaveFailed or NoteVisualState.OpenFailed;
            retry.Visibility=isFailure?Visibility.Visible:Visibility.Collapsed;
            retry.IsEnabled=isFailure&&!Voice.ManualNoteDrafts.InputBlocked;
            AutomationProperties.SetName(retry,next==NoteVisualState.OpenFailed?Ui.Pick("Повторить чтение заметок","Retry opening notes"):
                Ui.Pick("Повторить сохранение","Retry save"));
        }
        RefreshParallelSelection();
    }

    void RefreshParallelSelection()
    {
        if(!parallel||disposed||noteTitle==null||emptyList==null)return;
        int selected=index.SelectedIndex;
        bool hasNote=selected>=0&&selected<notes.Count&&document!=null;
        bool blocked=Voice.ManualNoteDrafts.InputBlocked;
        // The entire original first line remains editable; don't render it as
        // a second fake title field. The selected list row owns the note label.
        noteTitle.Text=Ui.Pick("Редактор","Editor");
        noteTitle.ToolTip=hasNote?LabelTitle(notes[selected]):null;
        AutomationProperties.SetName(noteTitle,hasNote?noteTitle.Text+" · "+LabelTitle(notes[selected]):noteTitle.Text);
        editor.IsEnabled=hasNote;editor.IsReadOnly=blocked;
        add.IsEnabled=document!=null&&!blocked;
        remove.IsEnabled=hasNote&&!blocked&&!deleteIndex.HasValue;
        remove.Visibility=hasNote?Visibility.Visible:Visibility.Collapsed;
        emptyList.Visibility=notes.Count==0&&document!=null?Visibility.Visible:Visibility.Collapsed;
        emptyList.Text=Ui.Pick("Нет заметок","No notes");
        InputField.SetPlaceholder(editor,document==null?"":hasNote?Ui.Pick("Напишите заметку…","Write a note…"):
            Ui.Pick("Создайте заметку, чтобы начать.","Create a note to start."));
        if(retry!=null)retry.IsEnabled=!blocked&&(visualState is NoteVisualState.SaveFailed or NoteVisualState.OpenFailed);
        bool unresolved=visualState is NoteVisualState.Loading or NoteVisualState.OpenFailed;
        if(parallelFooter!=null&&parallelTextHost!=null)
        {
            SetRow(parallelFooter,unresolved?1:2);
            parallelFooter.VerticalAlignment=unresolved?VerticalAlignment.Top:VerticalAlignment.Stretch;
            parallelTextHost.Visibility=unresolved?Visibility.Collapsed:Visibility.Visible;
        }
        state.Visibility=hasNote||unresolved||visualState is NoteVisualState.SaveFailed or NoteVisualState.Editing
            ?Visibility.Visible:Visibility.Collapsed;
        if(confirmDelete!=null)confirmDelete.IsEnabled=hasNote&&!blocked&&deleteIndex==selected;
    }

    void BeginParallelDelete(int current)
    {
        if(!parallel||disposed||document==null||Voice.ManualNoteDrafts.InputBlocked||index.SelectedIndex!=current||current<0||current>=notes.Count)return;
        deleteIndex=current;deletePrompt!.Visibility=Visibility.Visible;RefreshParallelSelection();cancelDelete?.Focus();
    }

    void CancelParallelDelete(bool focus)
    {
        if(!parallel||!deleteIndex.HasValue)return;
        deleteIndex=null;deletePrompt!.Visibility=Visibility.Collapsed;
        RefreshParallelSelection();if(focus)remove.Focus();
    }

    void ConfirmParallelDelete()
    {
        if(deleteIndex is not int current)return;
        // Changing selection, editing or shutdown cancels the exact request.
        if(disposed||document==null||Voice.ManualNoteDrafts.InputBlocked||index.SelectedIndex!=current)
        {CancelParallelDelete(false);return;}
        CancelParallelDelete(false);
        DeleteSelected(current);
        if(index.SelectedIndex>=0)index.Focus();else add.Focus();
    }
}
