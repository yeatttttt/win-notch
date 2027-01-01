using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed class FileShelf : DockPanel
{
    readonly string directory;
    readonly Func<string,string[],CopyReport> importFiles;
    readonly ListBox list = new() { SelectionMode = SelectionMode.Extended };
    readonly TextBlock shelfHeading = Parallel.Text("",14,Parallel.Ink,true);
    readonly TextBlock shelfEmpty = Parallel.Text("",11.5,Parallel.Muted);
    readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Silver, Margin = new(0,0,0,8) };
    bool busy, compactList,parallelList;
    bool importFeedbackVisible;
    long importFeedbackGeneration;
    Style? baseShelfItemStyle;
    bool parallelShelfStyleActive;
    static readonly Style ParallelShelfItemStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ListBoxItem">
          <Setter Property="Padding" Value="3,0"/><Setter Property="Margin" Value="0"/><Setter Property="Height" Value="36"/>
          <Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="FocusVisualStyle" Value="{DynamicResource SectionNavFocus}"/><Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="ListBoxItem">
              <Border x:Name="Row" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="4" Padding="{TemplateBinding Padding}">
                <ContentPresenter VerticalAlignment="Center"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Row" Property="Background" Value="#242424"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Row" Property="Background" Value="#323232"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);
    readonly DockPanel bar = new() { Margin = new(0,0,0,7), LastChildFill = false };
    readonly Border confirmation = new() { Visibility=Visibility.Collapsed, Padding=new(10), CornerRadius=new(8), BorderThickness=new(1) };
    readonly TextBlock confirmationHeading = Oled.Label("", "LinearTitle"), explanation=Oled.Label("", "LinearBody");
    readonly Button cancelDelete = new(), confirmDelete = new();
    string[]? pendingDelete;
    internal bool DialogOpen => pendingDelete != null || busy;
    internal Task DeleteCompletion { get; private set; } = Task.CompletedTask;
    internal bool Exporting { get; private set; }
    string[] Selection() => list.SelectedItems.Cast<Tile>().Select(t => t.FullName).ToArray();

    void DeleteSelection()
    {
        if (DialogOpen) return;
        var paths = Selection();
        if (paths.Length == 0) return;
        ResetGesture();
        pendingDelete=paths;
        confirmationHeading.Text=Ui.Pick($"Удалить копии ({paths.Length})?", $"Remove copies ({paths.Length})?");
        explanation.Text=Ui.Pick("Только с полки. Исходные файлы останутся на месте.","Only from the shelf. Original files will remain.");
        cancelDelete.Content=Ui.Pick("Отмена","Cancel");
        confirmDelete.Content=Ui.Pick("Удалить","Remove");
        System.Windows.Automation.AutomationProperties.SetName(confirmation,Ui.Pick("Подтверждение удаления копий","Confirm shelf copy removal"));
        list.IsEnabled=bar.IsEnabled=false;
        confirmation.Visibility=Visibility.Visible;
        if (Window.GetWindow(this) is Capsule capsule && !capsule.IsActive) Windowing.Host.Input(capsule,true,this);
        if(!cancelDelete.Focus()) Dispatcher.BeginInvoke(()=>
        {
            if(pendingDelete!=null) cancelDelete.Focus();
        },DispatcherPriority.Input);
    }

    internal bool IsConfirmationSource(DependencyObject? source) => IsInside(source,confirmation);

    static bool IsInside(DependencyObject? source, DependencyObject target)
    {
        for(var node=source;node!=null;node=Windowing.InputTree.Parent(node))
            if(ReferenceEquals(node,target)) return true;
        return false;
    }

    internal void CancelDeletion(bool restoreFocus=true)
    {
        if (busy || pendingDelete == null) return;
        pendingDelete=null;
        CloseConfirmation(restoreFocus);
    }
    void CloseConfirmation(bool restoreFocus=true)
    {
        confirmation.Visibility=Visibility.Collapsed;
        list.IsEnabled=bar.IsEnabled=cancelDelete.IsEnabled=confirmDelete.IsEnabled=true;
        if(IsVisible&&restoreFocus) list.Focus();
    }
    async Task ConfirmDeletion()
    {
        if (busy || pendingDelete is not { } paths) return;
        pendingDelete=null;
        ClearImportFeedback();
        busy=true;
        cancelDelete.IsEnabled=confirmDelete.IsEnabled=false;
        try
        {
            await Task.Run(() => RemoveCopies(directory, paths));
            await Refresh();
        }
        catch (Exception ex) { await Refresh(); message.Text = ex.Message; }
        finally { busy=false; CloseConfirmation(); }
    }

    internal static void RemoveCopies(string directory, IEnumerable<string> paths)
    {
        // Validate the entire captured selection before removing any shelf copy.
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var copies=paths.Select(Path.GetFullPath).ToArray();
        if(copies.Any(path=>!string.Equals(Path.GetDirectoryName(path),root,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Outside shelf");
        foreach(var path in copies) File.Delete(path);
    }

    internal FileShelf(string? storage = null,Func<string,string[],CopyReport>? import=null)
    {
        directory = storage ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "Shelf");
        importFiles=import??CopyFilesDetailed;
        Margin = new(12,5,12,12);
        DockPanel.SetDock(message, Dock.Top);
        Children.Add(message);
        list.SetResourceReference(ItemsControl.ItemTemplateProperty, "FileTile");
        list.SetResourceReference(ItemsControl.ItemsPanelProperty, "FileGrid");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        var all = new Button { Content = Ui.Pick("Выбрать все","Select all"), Tag="select-all-files" };
        var delete = new Button { Content = "\uE74D", FontFamily = new("Segoe Fluent Icons"), ToolTip = Ui.Pick("Удалить с полки","Remove from shelf"), IsEnabled = false };
        shelfHeading.Visibility=Visibility.Collapsed;shelfHeading.VerticalAlignment=VerticalAlignment.Center;shelfHeading.Margin=new(0,0,9,0);bar.Children.Add(shelfHeading);
        bar.Children.Add(all);
        SetDock(delete,Dock.Right);
        bar.Children.Add(delete);
        var count = Oled.Text("",12);
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new(12,0,0,0);
        bar.Children.Add(count);
        all.Click += (_,_) => { Activate(); list.SelectAll(); };
        delete.Click += (_,_) => DeleteSelection();
        list.SelectionChanged += (_,_) =>
        {
            int n = list.SelectedItems.Count;
            delete.IsEnabled = n > 0;
            count.Text = n == 0 ? "" : Ui.Pick($"Выбрано {n} из {list.Items.Count}", $"Selected {n} of {list.Items.Count}");
        };
        var surface = new Grid { ClipToBounds = true };
        surface.Children.Add(list);
        shelfEmpty.Tag="shelf-empty";shelfEmpty.Visibility=Visibility.Collapsed;shelfEmpty.TextWrapping=TextWrapping.Wrap;shelfEmpty.Margin=new(3,10,3,0);shelfEmpty.VerticalAlignment=VerticalAlignment.Top;shelfEmpty.IsHitTestVisible=false;surface.Children.Add(shelfEmpty);
        ((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged+=(_,_)=>UpdateShelfEmpty();
        surface.Children.Add(box);
        confirmation.SetResourceReference(Border.BackgroundProperty,"LinearSurface");
        confirmation.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");
        KeyboardNavigation.SetTabNavigation(confirmation,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(confirmation,KeyboardNavigationMode.Cycle);
        confirmationHeading.TextWrapping=TextWrapping.Wrap;
        var dialog=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
        dialog.Children.Add(confirmationHeading);
        explanation.TextWrapping=TextWrapping.Wrap;
        explanation.Margin=new(0,6,0,8);
        dialog.Children.Add(explanation);
        var actions=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Center };
        cancelDelete.Margin=new(0,0,5,4);
        confirmDelete.Margin=new(0,0,0,4);
        confirmDelete.SetResourceReference(Control.ForegroundProperty,"LinearError");
        actions.Children.Add(cancelDelete);actions.Children.Add(confirmDelete);
        dialog.Children.Add(actions);
        confirmation.Child=Oled.Scroll(dialog);
        cancelDelete.Click+=(_,_)=>CancelDeletion();
        confirmDelete.Click+=(_,_)=> { if(pendingDelete!=null && !busy) DeleteCompletion=ConfirmDeletion(); };
        confirmation.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.Escape){ e.Handled=true;CancelDeletion(); }
        };
        surface.Children.Add(confirmation);
        Children.Add(surface);
        list.Padding = new(5);
        ScrollViewer.SetCanContentScroll(list,false);
        list.PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                list.SelectAll();
            }
            else if (e.Key == Key.Delete && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                DeleteSelection();
            }
        };
        list.PreviewMouseLeftButtonDown += Press;
        list.PreviewMouseMove += Move;
        list.PreviewMouseLeftButtonUp += Release;
        list.LostMouseCapture += (_,_) => { if (!list.IsMouseCaptured) ResetGesture(); };
        scrollTimer.Tick += (_,_) => UpdateBox(Mouse.GetPosition(list));
        IsVisibleChanged += (_,_) =>
        {
            if (IsVisible) return;
            ResetSelectionOnLeave();
        };
        Unloaded += (_,_) => ResetSelectionOnLeave();
        Loaded += async (_,_) =>
        {
            ApplyShelfItemStyle();
            anchor = -1;
            await Refresh();
        };
    }

    // Selection belongs to the currently visible shelf session, never to the
    // stored files. Cancel a pending confirmation; an already confirmed operation
    // continues only on its captured paths. No deletion occurs when leaving.
    internal void ResetSelectionOnLeave()
    {
        importFeedbackGeneration++;ClearImportFeedback();
        ResetGesture();CancelDeletion(restoreFocus:false);list.UnselectAll();anchor=-1;
        if(owner is { IsVisible:true, PageOpen:false }) Windowing.Host.Input(owner,false,this);
        owner=null;
    }

    void UpdateShelfEmpty()
    {
        shelfEmpty.Visibility=parallelList&&list.ItemsSource!=null&&list.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        shelfEmpty.Text=Ui.Pick("Перетащите файлы на капсулу.","Drop files here to keep a copy.");
        if(parallelList&&bar.Children.OfType<Button>().FirstOrDefault() is {} select)select.IsEnabled=list.Items.Count>0;
    }

    void ApplyShelfItemStyle()
    {
        if(parallelList)
        {
            if(!parallelShelfStyleActive){baseShelfItemStyle=list.ReadLocalValue(ItemsControl.ItemContainerStyleProperty) as Style;parallelShelfStyleActive=true;}
            list.ItemContainerStyle=ParallelShelfItemStyle;return;
        }
        if(parallelShelfStyleActive){list.ClearValue(ItemsControl.ItemContainerStyleProperty);if(baseShelfItemStyle!=null)list.ItemContainerStyle=baseShelfItemStyle;parallelShelfStyleActive=false;baseShelfItemStyle=null;}
        if(list.ReadLocalValue(ItemsControl.ItemContainerStyleProperty)==DependencyProperty.UnsetValue&&list.ItemContainerStyle is {} inherited)
        {var style=new Style(typeof(ListBoxItem),inherited);style.Setters.Add(new Setter(MarginProperty,new Thickness(3)));style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(7,4,7,4)));list.ItemContainerStyle=style;}
    }

    internal void SetCompactList(bool value,bool impulse=false,bool parallel=false)
    {
        compactList = value;parallelList=value&&parallel;
        shelfHeading.Text=Ui.Pick("Файлы","Files");shelfHeading.Visibility=parallelList?Visibility.Visible:Visibility.Collapsed;
        bar.Margin=parallelList?new(0,0,0,2):new(0,0,0,7);
        list.Padding=parallelList?new(0):new(5);
        var all=bar.Children.OfType<Button>().First();var delete=bar.Children.OfType<Button>().Skip(1).First();
        all.Content=Ui.Pick("Выбрать всё","Select all");
        all.Height=parallelList?24:28;all.FontSize=parallelList?10.5:12;all.Padding=parallelList?new(4,0,4,0):new(8,3,8,3);
        delete.Height=parallelList?24:28;delete.Width=parallelList?24:28;delete.Padding=new(0);
        if(parallelList){all.SetResourceReference(StyleProperty,"LinearNav");delete.SetResourceReference(StyleProperty,"LinearNav");}else{all.ClearValue(StyleProperty);delete.ClearValue(StyleProperty);}
        ApplyShelfItemStyle();UpdateShelfEmpty();
        if(!parallelList)all.IsEnabled=true;
        SetDock(message,parallelList?Dock.Bottom:Dock.Top);
        Margin = value ? new(0) : new(12,5,12,12);
        if (value) list.Background = Brushes.Transparent;
        else list.ClearValue(Control.BackgroundProperty);
        message.Margin = parallelList?new(0):value ? new(0,0,0,4) : new(0,0,0,8);
        if (!value)
        {
            list.SetResourceReference(ItemsControl.ItemTemplateProperty,"FileTile");
            list.SetResourceReference(ItemsControl.ItemsPanelProperty,"FileGrid");
            return;
        }
        var vertical = new FrameworkElementFactory(typeof(StackPanel));
        list.ItemsPanel = new ItemsPanelTemplate(vertical);
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(parallelList?nameof(Tile.ParallelDescription):nameof(Tile.Description)));
        row.SetValue(MinWidthProperty,80d);if(parallelList)row.SetValue(MinHeightProperty,34d);
        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(Tile.Glyph)));
        glyph.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding(impulse?nameof(Tile.ImpulseColor):parallelList?nameof(Tile.ParallelColor):nameof(Tile.Color)));
        glyph.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"));
        glyph.SetValue(TextBlock.FontSizeProperty,parallelList?18d:17d);
        glyph.SetValue(WidthProperty,26d);
        glyph.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        row.AppendChild(glyph);
        var text = new FrameworkElementFactory(typeof(StackPanel));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(Tile.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        name.SetValue(TextBlock.FontSizeProperty,parallelList?11.5d:12d);
        text.AppendChild(name);
        var size = new FrameworkElementFactory(typeof(TextBlock));
        size.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(parallelList?nameof(Tile.ParallelMetadata):nameof(Tile.Metadata)));
        size.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        size.SetValue(TextBlock.FontSizeProperty,10d);
        size.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        text.AppendChild(size);
        row.AppendChild(text);
        list.ItemTemplate = new DataTemplate { VisualTree = row };
    }

    readonly Border box = new() { Background = Oled.BrushFrom("#404E9BFF"), BorderBrush = Oled.BrushFrom("#91BFFF"),
        BorderThickness = new(1), CornerRadius = new(3), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly DispatcherTimer scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly HashSet<Tile> initial = [];
    ScrollViewer? scroll;
    Capsule? owner;
    Point start;
    double initialOffset;
    int anchor = -1;
    Tile? pressed;
    bool marquee, singleOnRelease;

    internal void Activate()
    {
        if (Window.GetWindow(this) is not Capsule w) return;
        owner = w;
        if (!w.IsActive) Windowing.Host.Input(w,true,this);
        list.Focus();
    }

    static T? Ancestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null && node is not T) node = Windowing.InputTree.Parent(node);
        return node as T;
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        if (DialogOpen || e.OriginalSource is not DependencyObject source ||
            Ancestor<System.Windows.Controls.Primitives.ScrollBar>(source) != null) return;
        e.Handled = true;
        Activate();
        start = e.GetPosition(list);
        scroll = Ancestor<ScrollViewer>(source) ?? FindScroll(list);
        initialOffset = scroll?.VerticalOffset ?? 0;
        var item = Ancestor<ListBoxItem>(source);
        if (item != null && ItemsControl.ItemsControlFromItemContainer(item) != list) item = null;
        BeginSelection(item?.Content as Tile,Keyboard.Modifiers);
        if (!list.CaptureMouse()) ResetGesture();
    }

    static ScrollViewer? FindScroll(DependencyObject node)
    {
        if (node is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindScroll(VisualTreeHelper.GetChild(node,i)) is { } result) return result;
        return null;
    }

    internal void BeginSelection(Tile? tile, ModifierKeys keys)
    {
        pressed = tile;
        bool ctrl = keys.HasFlag(ModifierKeys.Control);
        bool shift = keys.HasFlag(ModifierKeys.Shift);
        marquee = tile == null;
        singleOnRelease = false;
        initial.Clear();
        if (marquee)
        {
            if (ctrl || shift) initial.UnionWith(list.SelectedItems.Cast<Tile>());
            else list.UnselectAll();
            return;
        }
        int index = list.Items.IndexOf(tile);
        if (shift && anchor >= 0 && anchor < list.Items.Count)
        {
            if (!ctrl) list.UnselectAll();
            for (int i = Math.Min(index,anchor); i <= Math.Max(index,anchor); i++)
                if (!list.SelectedItems.Contains(list.Items[i])) list.SelectedItems.Add(list.Items[i]);
            return;
        }
        anchor = index;
        if (ctrl)
        {
            if (list.SelectedItems.Contains(tile)) { list.SelectedItems.Remove(tile); pressed = null; }
            else list.SelectedItems.Add(tile);
        }
        else if (list.SelectedItems.Contains(tile)) singleOnRelease = true;
        else { list.UnselectAll(); list.SelectedItems.Add(tile); }
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (!list.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        var current = e.GetPosition(list);
        if (marquee) { UpdateBox(current); return; }
        if (pressed == null || busy || list.SelectedItems.Count == 0) return;
        var delta = current - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var data = DragData();
        ResetGesture();
        Exporting = true;
        try { DragDrop.DoDragDrop(list,data,DragDropEffects.Copy); }
        finally { Exporting = false; }
    }

    internal DataObject DragData() => new(DataFormats.FileDrop,Selection());

    void UpdateBox(Point current)
    {
        if (!marquee || !list.IsMouseCaptured) { scrollTimer.Stop(); return; }
        var offset = scroll?.VerticalOffset ?? 0;
        var area = new Rect(new Point(start.X,start.Y + initialOffset - offset), current);
        var visible = Rect.Intersect(area,new Rect(list.RenderSize));
        if (!visible.IsEmpty)
        {
            box.Margin = new(visible.Left,visible.Top,0,0);
            box.Width = visible.Width; box.Height = visible.Height;
            box.Visibility = Visibility.Visible;
        }
        SelectArea(area);
        double speed = current.Y < 12 ? -12 : current.Y > list.ActualHeight - 12 ? 12 : 0;
        if (scroll != null && speed != 0 && Math.Clamp(offset+speed,0,scroll.ScrollableHeight) != offset)
        {
            scroll.ScrollToVerticalOffset(offset+speed);
            scrollTimer.Start();
        }
        else scrollTimer.Stop();
    }

    internal void SelectArea(Rect area)
    {
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row || row.Content is not Tile tile) continue;
            var bounds = new Rect(row.TranslatePoint(new Point(),list),row.RenderSize);
            bool inside = bounds.IntersectsWith(area);
            row.IsSelected = initial.Contains(tile) || inside;
            if (inside) anchor = i;
        }
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        if (!list.IsMouseCaptured) return;
        e.Handled = true;
        if (singleOnRelease && pressed != null)
        {
            list.UnselectAll();
            list.SelectedItems.Add(pressed);
        }
        ResetGesture();
    }

    void ResetGesture()
    {
        scrollTimer.Stop();
        marquee = singleOnRelease = false;
        box.Visibility = Visibility.Collapsed;
        pressed = null;
        initial.Clear();
        if (list.IsMouseCaptured) list.ReleaseMouseCapture();
    }

    internal sealed record Tile(string FullName, string Name, string Glyph, string Color, string Kind)
    {
        // Read-only UI mapping. Stored file metadata and the previous icon color remain intact.
        public string ImpulseColor=>Kind switch
        {
            "PDF"=>"#FF63B0","PNG" or "JPG" or "JPEG" or "WEBP" or "GIF" or "SVG" or "BMP"=>"#AC60FF",
            "XLS" or "XLSX" or "CSV" or "ODS"=>"#3BDF72","DOC" or "DOCX" or "RTF" or "ODT"=>"#189FFF",
            "PPT" or "PPTX" or "ZIP" or "RAR" or "7Z" or "GZ" or "TAR"=>"#FFB32A",
            "CS" or "JS" or "TS" or "PY" or "JSON" or "XML" or "HTML" or "CSS" or "CPP"=>"#19D8DE",
            "MP3" or "FLAC" or "WAV" or "OGG" or "M4A"=>"#FF63B0",
            "MP4" or "WEBM" or "MKV" or "AVI" or "MOV"=>"#189FFF",_=>"#B9BEC8"
        };
        public string ParallelColor=>Color;
        public string Size { get; init; } = "";
        public DateTime? CreatedAt { get; init; }
        public string Metadata => CreatedAt is { } time
            ? $"{Size} · {time.ToLocalTime():d}" : Size;
        public long? LengthBytes {get;init;}
        public string ParallelMetadata
        {
            get
            {
                var culture=System.Globalization.CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
                string size=LengthBytes is long bytes?(bytes<1024?bytes.ToString(culture)+" B":bytes<1048576?(bytes/1024d).ToString("0.#",culture)+" KB":bytes<1073741824?(bytes/1048576d).ToString("0.#",culture)+" MB":(bytes/1073741824d).ToString("0.#",culture)+" GB"):Size;
                return CreatedAt is {} time?size+" · "+time.ToLocalTime().ToString("d",culture):size;
            }
        }
        public string ParallelDescription=>Name+"\n"+ParallelMetadata;
        public string Description => string.IsNullOrEmpty(Metadata) ? Name : $"{Name}\n{Metadata}";

        static bool KnownCreationTime(DateTime utc) => utc > DateTime.FromFileTimeUtc(0);
        internal static Tile? From(FileInfo file)
        {
            try
            {
                file.Refresh();
                if (!file.Exists) return null;
                return FromExisting(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        static Tile FromExisting(FileInfo file)
        {
            string ext = file.Extension.TrimStart('.').ToUpperInvariant();
            var (glyph, color) = ext switch
            {
                "XLS" or "XLSX" or "CSV" or "ODS" => ("\uE80A", "#53DA98"),
                "PDF" => ("\uEA90", "#FF7979"),
                "DOC" or "DOCX" or "RTF" or "ODT" => ("\uE8A5", "#76AEFF"),
                "PPT" or "PPTX" => ("\uE7F4", "#FF946B"),
                "ZIP" or "RAR" or "7Z" or "GZ" or "TAR" => ("\uF012", "#FFD06C"),
                "PNG" or "JPG" or "JPEG" or "WEBP" or "GIF" or "SVG" or "BMP" => ("\uEB9F", "#BF98FF"),
                "MP3" or "FLAC" or "WAV" or "OGG" or "M4A" => ("\uE8D6", "#F28CC3"),
                "MP4" or "WEBM" or "MKV" or "AVI" or "MOV" => ("\uE714", "#88D1FF"),
                "CS" or "JS" or "TS" or "PY" or "JSON" or "XML" or "HTML" or "CSS" or "CPP" => ("\uE943", "#76E5DD"),
                "MD" or "TXT" or "LOG" => ("\uE8A5", "#CED5E1"),
                "EXE" or "MSI" => ("\uECAA", "#8DA4FF"),
                _ => ("\uE7C3", "#ADB1BE")
            };
            var bytes = file.Length;
            var size = bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024d:0.#} KB"
                : bytes < 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024):0.#} MB" : $"{bytes / (1024d * 1024 * 1024):0.#} GB";
            return new(file.FullName, file.Name, glyph, color, ext.Length is > 0 and <= 6 ? ext : "•") { Size = size,LengthBytes=bytes,
                CreatedAt = KnownCreationTime(file.CreationTimeUtc) ? file.CreationTimeUtc : null };
        }
    }

    async Task Refresh()
    {
        try
        {
            var entries = await Task.Run(() =>
                Directory.Exists(directory)
                    ? new DirectoryInfo(directory).GetFiles().OrderByDescending(file => file.LastWriteTimeUtc).Select(Tile.From).OfType<Tile>().ToArray()
                    : []);
            anchor = -1;
            list.ItemsSource = entries;
            if(!importFeedbackVisible)message.Text = entries.Length == 0 && parallelList?"" : entries.Length == 0 ? Ui.Pick("Полка пуста. Перетащите файлы на капсулу.", "Drop files on WinNotch to keep a copy here.") :
                compactList ? Ui.Pick($"Файлов: {entries.Length}", $"Files: {entries.Length}") :
                Ui.Pick($"Файлов: {entries.Length} · Выделите рамкой или Ctrl+A и перетащите.", $"Files: {entries.Length} · Drag to select or use Ctrl+A, then drag out.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if(!importFeedbackVisible)message.Text = Ui.Pick("Не удалось открыть полку файлов.", "Could not open files.");
        }
    }

    internal enum CopyOutcome { Saved, Missing, Unavailable, Unsupported, InUse, AccessDenied, Failed }
    // SavedPath is an exact internal shelf selection candidate, not proof of
    // a file's current identity and never a source path or transfer approval.
    internal readonly record struct CopyItem(string Label, CopyOutcome Outcome, string? SavedPath=null);
    internal sealed class CopyReport
    {
        internal Guid BatchId { get; } = Guid.NewGuid();
        internal IReadOnlyList<CopyItem> Items { get; }
        internal CopyReport(IReadOnlyList<CopyItem> items) => Items=Array.AsReadOnly(items.ToArray());
        internal int Saved => Items.Count(item=>item.Outcome==CopyOutcome.Saved);
        internal int Failed => Items.Count-Saved;
    }

    // Only the basename of an explicitly selected input is retained in the
    // transient feedback. In particular, never put raw exceptions/paths in UI
    // or copy diagnostics, and keep maliciously long/formatting labels bounded.
    internal static string CopyLabel(string? path)
    {
        try
        {
            string label=new((Path.GetFileName(path)??"").Where(c=>!char.IsControl(c)&&
                char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or
                    System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)).Take(65).ToArray());
            if(label.Length<=64)return label;
            int length=char.IsHighSurrogate(label[63])?63:64;
            return label[..length]+"…";
        }
        catch(ArgumentException){return "";}
    }

    static bool CopyError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;

    // Exact Win32 HRESULTs, not translated exception text. A sharing violation
    // identifies the failed operation, not a particular locking process or
    // whether the source or staging destination owns the conflicting handle.
    internal static CopyOutcome ClassifyCopyFailure(Exception ex,bool checkingSource=false)
    {
        if(ex is UnauthorizedAccessException or System.Security.SecurityException||
            ex.HResult==unchecked((int)0x80070005))return CopyOutcome.AccessDenied;
        if(ex is IOException&&(ex.HResult==unchecked((int)0x80070020)||ex.HResult==unchecked((int)0x80070021)))
            return CopyOutcome.InUse;
        if(checkingSource&&ex is (FileNotFoundException or DirectoryNotFoundException))return CopyOutcome.Missing;
        if(ex is ArgumentException or NotSupportedException)return CopyOutcome.Unsupported;
        return CopyOutcome.Failed;
    }

    static string CopyReason(CopyOutcome outcome)=>outcome switch
    {
        CopyOutcome.InUse=>Ui.Pick("Файл занят","File in use"),
        CopyOutcome.AccessDenied=>Ui.Pick("Нет доступа","Access denied"),
        CopyOutcome.Missing=>Ui.Pick("Не найден","Not found"),
        CopyOutcome.Unavailable=>Ui.Pick("Недоступен","Unavailable"),
        CopyOutcome.Unsupported=>Ui.Pick("Неподходящий файл","Unsupported input"),
        _=>Ui.Pick("Ошибка копирования","Copy failed")
    };

    // Keep only a handful of one-line details in the existing shelf status.
    // The full count remains truthful, and a user can select the file again
    // after resolving a sharing/access issue. No new dialog or persistent list.
    const int ShownFailures=3;
    void ShowImportFeedback(CopyReport report)
    {
        importFeedbackVisible=true;
        var failures=report.Items.Where(item=>item.Outcome!=CopyOutcome.Saved).Take(ShownFailures);
        string summary=Ui.Pick($"Сохранено: {report.Saved} · Не сохранено: {report.Failed}",
            $"Saved: {report.Saved} · Not imported: {report.Failed}");
        if(report.Failed>ShownFailures)summary+=Ui.Pick($" (ещё {report.Failed-ShownFailures})",$" (+{report.Failed-ShownFailures} more)");
        string details=string.Join("\n",failures.Select(item=>CopyReason(item.Outcome)+": "+
            (string.IsNullOrWhiteSpace(item.Label)?Ui.Pick("файл","file"):item.Label)));
        message.Text=summary+"\n"+details;
        message.TextWrapping=TextWrapping.NoWrap;message.TextTrimming=TextTrimming.CharacterEllipsis;
        string hint=report.Items.Any(item=>item.Outcome==CopyOutcome.InUse)
            ?Ui.Pick("Повторите после освобождения файла.","Try again when the file is released."): "";
        message.ToolTip=message.Text+(hint.Length>0?"\n"+hint:"");
        System.Windows.Automation.AutomationProperties.SetName(message,(string)message.ToolTip);
    }
    void ClearImportFeedback()
    {
        if(!importFeedbackVisible)return;
        importFeedbackVisible=false;message.Text="";
        message.TextWrapping=TextWrapping.Wrap;message.TextTrimming=TextTrimming.None;
        message.ToolTip=null;
        message.ClearValue(System.Windows.Automation.AutomationProperties.NameProperty);
    }

    internal async Task<CopyReport?> SaveFiles(string[] paths)
    {
        if (busy) { message.Text = Ui.Pick("Дождитесь окончания текущего копирования.", "Wait for copying to finish."); return null; }
        ClearImportFeedback();
        long generation=importFeedbackGeneration;
        busy = true;
        message.Text = Ui.Pick("Копирование файлов…", "Copying files…");
        try
        {
            var captured = paths.ToArray();
            var result = await Task.Run(() => importFiles(directory, captured));
            await Refresh();
            // The import owns only its originating visible shelf generation.
            // Copying may finish safely after close, but failure labels cannot
            // reappear on another route or a later shelf session.
            if (result.Failed > 0&&generation==importFeedbackGeneration)
                ShowImportFeedback(result);
            return result;
        }
        catch (Exception ex) when (CopyError(ex))
        {
            if(generation==importFeedbackGeneration)
                message.Text = Ui.Pick("Не удалось сохранить файлы.", "Could not save files.");
            return null;
        }
        finally { busy = false; }
    }

    // Preserve the aggregate contract of existing callers/tests.
    internal static (int Saved, int Failed) CopyFiles(string directory, IEnumerable<string> paths)
    {
        var report=CopyFilesDetailed(directory,paths);
        return (report.Saved,report.Failed);
    }

    internal static CopyReport CopyFilesDetailed(string directory, IEnumerable<string> paths)
    {
        string incoming;
        try
        {
            Directory.CreateDirectory(directory);
            incoming=Directory.CreateDirectory(Path.Combine(directory,".incoming")).FullName;
        }
        catch(Exception ex) when(CopyError(ex))
        {
            // If staging is unavailable, none of the captured inputs can be
            // copied. Report the same operation failure, never invent a
            // source-file diagnosis or inspect its contents.
            var outcome=ClassifyCopyFailure(ex);
            return new(paths.Select(path=>new CopyItem(CopyLabel(path),outcome)).ToArray());
        }
        List<CopyItem> items=[];
        foreach (var path in paths)
        {
            string label=CopyLabel(path);
            string? temporary=null,savedPath=null;
            bool checkingSource=true,copying=false;
            CopyOutcome outcome;
            try
            {
                if(!Path.IsPathFullyQualified(path)||
                    string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),directory,StringComparison.OrdinalIgnoreCase))
                    outcome=CopyOutcome.Unsupported;
                else if(!File.Exists(path))
                {
                    // File.Exists suppresses access/path errors. Look only at
                    // metadata of this same selected input to distinguish a
                    // known missing file or directory from unknown access.
                    var attributes=File.GetAttributes(path);
                    outcome=attributes.HasFlag(FileAttributes.Directory)?CopyOutcome.Unsupported:CopyOutcome.Unavailable;
                }
                else
                {
                    checkingSource=false;
                    string name=Path.GetFileName(path);
                    string destination=Path.Combine(directory,name);
                    temporary=Path.Combine(incoming,$"{Guid.NewGuid():N}.tmp");
                    copying=true;
                    File.Copy(path,temporary);
                    copying=false;
                    // Keep original creation metadata when both filesystems support it.
                    try
                    {
                        var created=File.GetCreationTimeUtc(path);
                        if(created>DateTime.FromFileTimeUtc(0))File.SetCreationTimeUtc(temporary,created);
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException)
                    {Trace.TraceWarning("Shelf copy metadata: "+ex.GetType().Name);}
                    for(int suffix=2;File.Exists(destination);suffix++)
                        destination=Path.Combine(directory,$"{Path.GetFileNameWithoutExtension(name)} ({suffix}){Path.GetExtension(name)}");
                    // Canonicalize before the atomic non-overwrite commit. Only
                    // record the destination after the exact move succeeded.
                    destination=Path.GetFullPath(destination);
                    File.Move(temporary,destination);
                    savedPath=destination;
                    outcome=CopyOutcome.Saved;
                }
            }
            catch(Exception ex) when(CopyError(ex))
            {
                // A missing destination at the staging/commit phase is not
                // evidence that the source disappeared. File.Copy documents
                // FileNotFoundException for its missing source.
                outcome=ClassifyCopyFailure(ex,checkingSource||copying&&ex is FileNotFoundException);
            }
            finally
            {
                if(temporary!=null)
                {
                    try{File.Delete(temporary);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                    {Trace.TraceWarning("Shelf copy cleanup: "+ex.GetType().Name);}
                }
            }
            items.Add(new(label,outcome,savedPath));
        }
        return new(items.ToArray());
    }

}
