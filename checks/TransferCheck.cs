using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WinNotch.Widgets;
using Border = System.Windows.Controls.Border;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using Size = System.Windows.Size;

internal static class TransferCheck
{
    internal static void Scrollbars()
    {
        foreach (var scale in new[] { 1d, 1.25, 1.5 })
        {
            var content = new Border { Width = 400, Height = 450 };
            var scrolling = Oled.Scroll(content);
            scrolling.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            var root = Root(scrolling, scale);
            Layout(root, 220, 140);
            var vertical = (ScrollBar)scrolling.Template.FindName("PART_VerticalScrollBar", scrolling);
            var horizontal = (ScrollBar)scrolling.Template.FindName("PART_HorizontalScrollBar", scrolling);
            CheckBar(vertical, true);
            CheckBar(horizontal, false);
            scrolling.ScrollToVerticalOffset(32);
            scrolling.ScrollToHorizontalOffset(42);
            root.UpdateLayout();
            Check(scrolling.VerticalOffset == 32 && scrolling.HorizontalOffset == 42 &&
                vertical.Value == 32 && horizontal.Value == 42, "both axes track the live viewport offset");
            content.Width = content.Height = 40;
            root.UpdateLayout();
            Check(vertical.Visibility == Visibility.Collapsed && horizontal.Visibility == Visibility.Collapsed,
                "both scrollbar tracks are removed when the content fits");
            Console.WriteLine($"OK slim dual-axis WPF scrollbars @ {scale*100:0}%");
        }
    }

    internal static void FileMetadata(string destination)
    {
        var source = System.IO.Directory.CreateTempSubdirectory("WinNotch-Transfer-");
        try
        {
            var file = System.IO.Path.Combine(source.FullName,"dated.txt");
            System.IO.File.WriteAllBytes(file, new byte[1536]);
            var created = new DateTime(2021,7,9,12,0,0,DateTimeKind.Utc);
            System.IO.File.SetCreationTimeUtc(file,created);
            Check(FileShelf.CopyFiles(destination, [file]) == (1,0), "shelf stores its own copy");
            var target = new System.IO.FileInfo(System.IO.Path.Combine(destination,"dated.txt"));
            var tile = FileShelf.Tile.From(target);
            Check(tile?.CreatedAt == created && tile.Metadata == $"{tile.Size} · {created.ToLocalTime():d}" &&
                tile.Size.EndsWith(" KB",StringComparison.Ordinal), "shelf presents file size and real creation date");
            var unknown = new FileShelf.Tile("C:/Preview/unknown.txt","unknown.txt","\uE8A5","#CED5E1","TXT") { Size = "12 B" };
            Check(unknown.Metadata == "12 B", "unknown timestamp does not invent a date or delimiter");
            System.IO.File.Delete(target.FullName);
            Check(FileShelf.Tile.From(target) == null, "removed files do not break shelf enumeration");
            Console.WriteLine("OK file metadata, timestamp preservation, missing-file handling");
        }
        finally { source.Delete(true); }
    }
    static void CheckBar(ScrollBar bar, bool vertical)
    {
        Check(bar.Visibility == Visibility.Visible, "overflow makes its scrollbar visible");
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        var thumb = track.Thumb;
        var ink = (Border)thumb.Template.FindName("Ink", thumb);
        double laneWidth = vertical ? thumb.ActualWidth : thumb.ActualHeight;
        double inkWidth = vertical ? ink.ActualWidth : ink.ActualHeight;
        Check(laneWidth >= 11 && inkWidth is >= 3 and <= 5 && laneWidth > inkWidth * 2,
            "thumb is thin but the pointer can grab the wider transparent lane");
        Check(track.IsDirectionReversed == vertical && track.Orientation == bar.Orientation &&
            track.DecreaseRepeatButton.Command == (vertical ? ScrollBar.PageUpCommand : ScrollBar.PageLeftCommand),
            "scrollbar track direction and page commands follow the active axis");
    }

    static Border Root(FrameworkElement child, double scale = 1)
    {
        var root = new Border { Background = System.Windows.Media.Brushes.Black, Child = child,
            UseLayoutRounding = true, SnapsToDevicePixels = true };
        root.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/WinNotch;component/Widgets/Oled.xaml", UriKind.Relative) });
        System.Windows.Documents.TextElement.SetForeground(root, System.Windows.Media.Brushes.White);
        VisualTreeHelper.SetRootDpi(root, new DpiScale(scale,scale));
        return root;
    }

    static void Layout(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width,height));
        root.Arrange(new Rect(0,0,width,height));
        root.UpdateLayout();
    }

    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
    }
}
