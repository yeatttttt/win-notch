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
    readonly bool showClipboard;
    internal bool SplitColumns { get; private set; }

    internal TransferPage(ClipBoardPage clipboard, FileShelf files, bool showClipboard,bool impulse=false)
    {
        Clipboard = clipboard;
        Files = files;
        this.showClipboard = showClipboard;
        Margin = new(0,2,0,2);
        foreach (var (label, chooseFiles) in new[] { (Ui.Pick("Буфер","Clipboard"),false), (Ui.Pick("Файлы","Files"),true) })
        {
            var button = new Button { Content = label, Height = 26, Margin = new(0,0,5,4) };
            button.Click += (_,_) => SelectFiles(chooseFiles);
            options.Children.Add(button);
        }
        SetDock(options,Dock.Top);
        Children.Add(options);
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
        Pane(clipboardPane, Ui.Pick("Буфер обмена","Clipboard"),clipboard);
        Pane(filePane, Ui.Pick("Полка файлов","File shelf"),files);
        Files.SetCompactList(true,impulse);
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
        filesSelected = show;
        LayoutPanes();
    }

    internal void DetachShelf()
    {
        Files.ResetSelectionOnLeave();
        if (filePane.Children.Contains(Files)) filePane.Children.Remove(Files);
        Files.SetCompactList(false);
    }

    void LayoutPanes()
    {
        SplitColumns = showClipboard && ActualWidth >= 476;
        bool clipboardVisible = showClipboard && (SplitColumns || !filesSelected);
        bool filesVisible = SplitColumns || !clipboardVisible;
        options.Visibility = showClipboard && !SplitColumns ? Visibility.Visible : Visibility.Collapsed;
        var active = (Button)options.Children[filesVisible ? 1 : 0];
        var inactive = (Button)options.Children[filesVisible ? 0 : 1];
        active.SetResourceReference(Control.ForegroundProperty,"Accent");
        inactive.SetResourceReference(Control.ForegroundProperty,"LinearMuted");
        System.Windows.Automation.AutomationProperties.SetItemStatus(active, Ui.Pick("Выбрано","Selected"));
        System.Windows.Automation.AutomationProperties.SetItemStatus(inactive, "");
        clipboardPane.Visibility = clipboardVisible ? Visibility.Visible : Visibility.Collapsed;
        if(!filesVisible&&filePane.Visibility==Visibility.Visible)Files.ResetSelectionOnLeave();
        filePane.Visibility = filesVisible ? Visibility.Visible : Visibility.Collapsed;
        divider.Visibility = SplitColumns ? Visibility.Visible : Visibility.Collapsed;
        columns.ColumnDefinitions[0].Width = clipboardVisible ? new(2,GridUnitType.Star) : new(0);
        columns.ColumnDefinitions[1].Width = new(SplitColumns ? 1 : 0);
        columns.ColumnDefinitions[2].Width = filesVisible ? new(1,GridUnitType.Star) : new(0);
        clipboardPane.Margin = new(0,0,SplitColumns ? 9 : 0,0);
        filePane.Margin = new(SplitColumns ? 9 : 0,0,0,0);
    }
}