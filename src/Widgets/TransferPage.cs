using System.Windows.Controls;

namespace WinNotch.Widgets;

// Both stores retain their behavior. The wide view displays them side by side.
internal sealed class TransferPage : DockPanel
{
    internal ClipBoardPage Clipboard { get; }
    internal FileShelf Files { get; }
    readonly Grid columns = new();
    readonly DockPanel clipboardPane = new(), filePane = new();
    readonly StackPanel options = new() { Orientation = Orientation.Horizontal };
    readonly Border divider = new() { Width = 1, Margin = new(0,7,0,3) };
    bool filesSelected;
    readonly Button? connectButton;
    readonly bool showClipboard,parallel;
    internal bool SplitColumns { get; private set; }

    internal TransferPage(ClipBoardPage clipboard, FileShelf files, bool showClipboard,bool impulse=false,bool parallel=false,Action? openConnect=null,Action? openQueueStatus=null)
    {
        Clipboard = clipboard;
        Files = files;
        this.showClipboard = showClipboard;this.parallel=parallel;
        if(parallel){Parallel.ApplySystem(Resources);if(impulse)Oled.ApplyImpulse(Resources,true);System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);}
        Margin = parallel?new(0):new(0,2,0,2);
        foreach (var (label, chooseFiles) in new[] { (Ui.Pick("Буфер","Clipboard"),false), (Ui.Pick("Файлы","Files"),true) })
        {
            var button = new Button { Content = label, Height = 26, Margin = new(0,0,5,4) };
            button.Click += (_,_) => SelectFiles(chooseFiles);
            options.Children.Add(button);
        }
        SetDock(options,Dock.Top);
        Children.Add(options);
        // No route in shipped mode: only a local controller factory can
        // supply this explicit receive entry point.
        if(parallel&&openConnect!=null)
        {
            var connect=connectButton=new Button{Tag="connect-receive-route",Content=Ui.Pick("Получение с телефона","Receive from phone"),
                MinHeight=30,Margin=new(0,0,0,6),Padding=new(10,4,10,4),
                Background=Parallel.Fill,Foreground=Parallel.Ink,BorderBrush=Brushes.Transparent};
            connect.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
            System.Windows.Automation.AutomationProperties.SetName(connect,connect.Content.ToString());
            connect.Click+=(_,_)=>openConnect();SetDock(connect,Dock.Top);Children.Add(connect);
        }
        // Only a detached status fixture can expose this additional route.
        if(parallel&&openQueueStatus!=null)
        {
            var queue=new Button{Tag="connect-queue-status-route",Content=Ui.Pick("Передача на телефон","Phone transfers"),
                MinHeight=30,Margin=new(0,0,0,6),Padding=new(10,4,10,4),
                Background=Parallel.Fill,Foreground=Parallel.Ink,BorderBrush=Brushes.Transparent};
            queue.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
            System.Windows.Automation.AutomationProperties.SetName(queue,queue.Content.ToString());
            queue.Click+=(_,_)=>openQueueStatus();SetDock(queue,Dock.Top);Children.Add(queue);
        }
        Children.Add(columns);
        columns.ColumnDefinitions.Add(new());
        columns.ColumnDefinitions.Add(new());
        columns.ColumnDefinitions.Add(new());
        columns.Children.Add(clipboardPane);
        columns.Children.Add(divider);
        columns.Children.Add(filePane);
        Grid.SetColumn(divider,1);
        Grid.SetColumn(filePane,2);
        divider.SetResourceReference(Border.BackgroundProperty,"LinearBorder");
        if(!parallel){Pane(clipboardPane, Ui.Pick("Буфер обмена","Clipboard"),clipboard);
        Pane(filePane, Ui.Pick("Полка файлов","File shelf"),files);
        }
        else{clipboardPane.Children.Add(clipboard);filePane.Children.Add(files);divider.Margin=new(0,0,0,0);}
        Files.SetCompactList(true,impulse,parallel);
        if(parallel)clipboard.ClearDialogChanged+=open=>{options.IsEnabled=!open;filePane.IsEnabled=!open;};
        SizeChanged += (_,_) => LayoutPanes();
        LayoutPanes();
    }

    static void Pane(DockPanel panel, string title, FrameworkElement content)
    {
        var heading = Oled.Text(title, 14);
        heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new(0,2,0,6);
        SetDock(heading,Dock.Top);
        panel.Children.Add(heading);
        panel.Children.Add(content);
    }

    internal void SelectFiles(bool show)
    {
        if(filesSelected!=show){Clipboard.CancelClear();Clipboard.TryCloseSearch();}
        filesSelected = show;
        LayoutPanes();
    }

    internal void SetConnectAvailable(bool available)
    {
        if(connectButton==null)return;
        connectButton.IsEnabled=available;
        connectButton.ToolTip=available?null:Ui.Pick("Остановка предыдущего сеанса…","Stopping the previous receive session…");
    }

    internal void RestoreSearchAfterPage(){if(clipboardPane.Visibility==Visibility.Visible)Clipboard.EnterSearchSurface();}

    internal void DetachShelf()
    {
        Clipboard.CancelClear();Clipboard.RetireSearchSurface();Files.ResetSelectionOnLeave();
        if (filePane.Children.Contains(Files)) filePane.Children.Remove(Files);
        Files.SetCompactList(false);
    }

    void LayoutPanes()
    {
        SplitColumns = showClipboard && ActualWidth >= (parallel?620:476);
        bool clipboardVisible = showClipboard && (SplitColumns || !filesSelected);
        bool filesVisible = SplitColumns || !clipboardVisible;
        options.Visibility = showClipboard && !SplitColumns ? Visibility.Visible : Visibility.Collapsed;
        var active = (Button)options.Children[filesVisible ? 1 : 0];
        var inactive = (Button)options.Children[filesVisible ? 0 : 1];
        active.SetResourceReference(Control.ForegroundProperty,parallel?"LinearText":"Accent");
        if(parallel){active.Background=Parallel.Selected;inactive.Background=Brushes.Transparent;}
        inactive.SetResourceReference(Control.ForegroundProperty,"LinearMuted");
        System.Windows.Automation.AutomationProperties.SetItemStatus(active, Ui.Pick("Выбрано","Selected"));
        System.Windows.Automation.AutomationProperties.SetItemStatus(inactive, "");
        clipboardPane.Visibility = clipboardVisible ? Visibility.Visible : Visibility.Collapsed;
        if(clipboardVisible)Clipboard.EnterSearchSurface();else Clipboard.RetireSearchSurface();
        if(!filesVisible&&filePane.Visibility==Visibility.Visible)Files.ResetSelectionOnLeave();
        filePane.Visibility = filesVisible ? Visibility.Visible : Visibility.Collapsed;
        divider.Visibility = SplitColumns ? Visibility.Visible : Visibility.Collapsed;
        columns.ColumnDefinitions[0].Width = clipboardVisible ? new(parallel?1.5:2,GridUnitType.Star) : new(0);
        columns.ColumnDefinitions[1].Width = new(SplitColumns ? 1 : 0);
        columns.ColumnDefinitions[2].Width = filesVisible ? new(1,GridUnitType.Star) : new(0);
        clipboardPane.Margin = new(0,0,SplitColumns ? 9 : 0,0);
        filePane.Margin = new(SplitColumns ? 9 : 0,0,0,0);
    }
}