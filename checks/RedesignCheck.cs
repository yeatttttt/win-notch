using ModifierKeys = System.Windows.Input.ModifierKeys;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;

internal static class RedesignCheck
{
    static void Check(bool ok,string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("OK " + label);
    }

    internal static void Storage()
    {
        var temp = Directory.CreateTempSubdirectory("WinNotch-check-");
        try
        {
            string legacy = Path.Combine(temp.FullName,"note.txt");
            string notes = Path.Combine(temp.FullName,"notes.json");
            File.WriteAllText(legacy,"old");
            NoteBook.Write(notes,[.. NoteBook.Read(notes,legacy),"new"]);
            Check(NoteBook.Read(notes,legacy).SequenceEqual(["old","new"]), "multi-note migration");
            string folder = Directory.CreateDirectory(Path.Combine(temp.FullName,"copies")).FullName;
            Check(FileShelf.CopyFiles(folder,[notes,legacy]).Saved == 2 && FileShelf.CopyFiles(folder,[notes]).Saved == 1, "batch storage without overwriting");
            FileShelf.RemoveCopies(folder,Directory.GetFiles(folder));
            Check(Directory.GetFiles(folder).Length == 0 && File.Exists(legacy) && File.Exists(notes),"delete copies only");
            var image = Toolbox.EncodeQr("https://example.org");
            var clip = ClipBoardPage.FromImage(image)!;
            var clips = new List<ClipBoardPage.Snippet>();
            ClipBoardPage.Remember(clips,clip with { Group = 5 });
            ClipBoardPage.Remember(clips,ClipBoardPage.FromImage(image)!);
            Check(clips.Count == 1 && clips[0].Group == 5 && clips[0].Image!.IsFrozen,"image deduplication retains group");
        }
        finally { temp.Delete(true); }
    }

    static async Task PetFiles(string directory)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory,"pets","test")).FullName;
        var settings = Path.Combine(directory,"selection.txt");
        var manifest = Path.Combine(folder,"pet.json");
        var source = new WinNotch.Integration.PetLibrary(Path.GetDirectoryName(folder),settings);
        File.WriteAllText(manifest,"{}");
        await source.Load();
        Check(source.Current.Name == "Pixel","malformed pet falls back");
        const int width = 1536, height = 3536;
        var data = new byte[width*height*4];
        for (int i = 0; i < 4; i++) data[i*192*4+3] = 255;
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,data,width*4)));
        using (var file = File.Create(Path.Combine(folder,"sheet.png"))) png.Save(file);
        File.WriteAllText(manifest, """{"displayName":"Test","spritesheetPath":"sheet.png"}""");
        await source.Load(true);
        Check(source.Current.Name == "Test" && source.Current.Frames.Length == 4 &&
            source.Current.Frames.All(frame => frame.IsFrozen),"local idle frames");
        var restored = new WinNotch.Integration.PetLibrary(Path.GetDirectoryName(folder),settings);
        await restored.Load();
        Check(restored.Current.Name == "Test","saved pet selection");
        await restored.Load(true);
        Check(restored.Current.Name == "Pixel","switch to built-in pet");
        var config = Path.Combine(directory,"config.toml");
        File.WriteAllText(config,"[desktop]\nselected-avatar-id = \"custom:test\"");
        await restored.Load(checkOnly:true);
        Check(restored.Current.Name == "Test","follow local avatar change");
        File.WriteAllText(config,"[desktop]\nselected-avatar-id = \"bsod\"");
        await restored.Load(checkOnly:true);
        Check(restored.Current.Name == "Blue · WinNotch","built-in avatar fallback");
    }

    static void Shot(Capsule window,string name)
    {
        var area = window.Body.TransformToAncestor(window).TransformBounds(window.Body.Clip.Bounds);
        area.Inflate(3,3);
        var target = new RenderTargetBitmap((int)window.Width,(int)window.Height,96,96,PixelFormats.Pbgra32);
        target.Render(window);
        area.Intersect(new Rect(0,0,window.Width,window.Height));
        var bitmap = new CroppedBitmap(target,new Int32Rect((int)area.X,(int)area.Y,(int)area.Width,(int)area.Height));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        var prefix = Ui.English ? "ui-en" : "ui";
        using var output = File.Create($"artifacts/{prefix}-{name}.png");
        png.Save(output);
    }
    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static async Task Run(Capsule w,string directory,bool english)
    {
        await PetFiles(Directory.CreateDirectory(Path.Combine(directory,"test-pets")).FullName);
        var screen = WinNotch.Windowing.Display.All().Last();
        w.HoverToOpen = false;
        var prefs = new Preferences(Compact:true,AutoClipboard:false,English:english);
        w.Configure(prefs);
        w.StartFeeds();
        w.SetDock(new(screen.DeviceName,DockEdge.Left));
        w.PlaceDock(screen);
        await Task.Delay(2400);
        Shot(w,"side");
        Check(w.Body.Clip.Bounds.Width < 450 && w.Body.Clip.Bounds.Height <= 40,"side strip");
        w.SetDock(new(screen.DeviceName));
        w.PlaceDock(screen);
        await Task.Delay(800);
        w.Configure(prefs with { Style = CapsuleStyle.Notch, Strip = StripWidgets.Codex | StripWidgets.Devices | StripWidgets.Weather | StripWidgets.Clock });
        await Task.Delay(900);
        Shot(w,"pet-strip");
        var bar = w.Body.Children.OfType<Readings>().Single();
        var left = (StackPanel)bar.Children[0];
        var right = (StackPanel)bar.Children[1];
        if (w.Feeds.DisplayLimit != null)
        {
            var gap = right.TranslatePoint(new Point(),bar).X - left.TranslatePoint(new Point(left.ActualWidth,0),bar).X;
            Check(Math.Abs(gap-12) <= 1,"strip groups separated by 12 DIP");
        }
        int revealed = 0;
        w.RecordingSaved(() => revealed++);
        await Task.Delay(500);
        Check(w.SavedClip.IsVisible && !w.Expanded,"recording saved action visible");
        Shot(w,"recording-saved");
        Click(w.SavedClip);
        Check(revealed == 1 && !w.SavedClip.IsVisible && !w.Expanded,"reveal once without expansion");
        w.Configure(prefs);
        await Task.Delay(800);
        foreach (var target in WinNotch.Windowing.Display.All())
        {
        w.SetDock(new(target.DeviceName));
        w.PlaceDock(target);
        await Task.Delay(350);
            var point = w.Body.PointToScreen(new(476,24));
            Check(w.BeginDock(point),"drag test");
            var timer = Stopwatch.StartNew();
            var times = new List<double>();
            var last = TimeSpan.MinValue;
            double previous = 0;
            void Follow(object? sender,EventArgs args)
            {
                var stamp = ((RenderingEventArgs)args).RenderingTime;
                if (stamp == last) return;
                last = stamp;
                double ms = timer.Elapsed.TotalMilliseconds;
                if (previous != 0) times.Add(ms-previous);
                previous = ms;
                w.PreviewDock(new Point(point.X + 280*Math.Sin(ms*.005),point.Y + 150));
            }
            CompositionTarget.Rendering += Follow;
            try { await Task.Delay(1350); }
            finally { CompositionTarget.Rendering -= Follow; }
            w.FinishDock(point);
            times.Sort();
            Console.WriteLine($"Drag {target.DeviceName} WPF n={times.Count} median={times[times.Count/2]:F2}ms p95={times[times.Count*95/100]:F2}ms");
            await Task.Delay(700);
        }
        w.Toggle();
        await Task.Delay(850);
        var home = (Home)w.CurrentWidget!;
        Shot(w,"home");
        if (w.Feeds.CodexInstalled == true)
        {
            Click(home.Quota);
            await Task.Delay(550);
            Check(home.Quota.Content is PetView { IsVisible:true },"flip to pet");
            Shot(w,"pet-home");
            Click(home.Quota);
            await Task.Delay(550);
            Check(home.Quota.Content == home.LimitFace,"flip back to limits");
            w.ShowCompactTab(Capsule.CompactTab.Codex);
            await Task.Delay(450);
            var page = (UsagePage)w.CurrentWidget!;
            void CaptureLimits(string name)
            {
                // Only example values appear in the published screenshots.
                var at = new DateTime(2026,12,27,14,30,0);
                page.RenderLimits([new(82,300,at.AddHours(3)),new(54,10080,at.AddDays(4))],at,false);
                w.UpdateLayout();
                Shot(w,name);
            }
            CaptureLimits("pet-page");
            if (w.Feeds.Pets.Current.Jump is { Length: > 0 })
            {
                Click(page.Children.OfType<Button>().Single());
                await Task.Delay(360);
                CaptureLimits("pet-jump");
            }
            w.ShowCompactTab(Capsule.CompactTab.Home);
            await Task.Delay(450);
        }
        Click(home.Apps);
        await Task.Delay(500);
        Check(home.Inline.Child is SoundAndDisplay && w.SelectedTab == Capsule.CompactTab.Home,"inline mixer");
        Click(home.Displays);
        await Task.Delay(700);
        Check(home.Inline.Child != null && w.SelectedTab == Capsule.CompactTab.Home,"inline brightness");
        w.ShowCompactTab(Capsule.CompactTab.Tools);
        await Task.Delay(450);
        var tools = (ToolsPanel)w.CurrentWidget!;
        Shot(w,"tools");
        tools.Toolbox.ShowImageTool();
        await Task.Delay(450);
        w.CloseFromOutside();
        Check(w.PageOpen && w.Expanded && w.Panel.IsVisible && w.PageScroll.Content is ImageReader,"OCR pinned with sidebar");
        Shot(w,"ocr");
        var back = w.Page.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single();
        Click(back);
        await Task.Delay(350);
        Check(!w.PageOpen && w.CurrentWidget == tools,"reverse transition restores tools");
        var setup = new RecordingSetup(prefs);
        w.OpenTool(Ui.Pick("Запись экрана","Screen recording"),setup);
        await Task.Delay(500);
        Shot(w,"record");
        Click((Button)setup.Children[setup.Children.Count - 1]);
        await Task.Delay(500);
        Check(setup.Children[0] is SourceChooser,"inline source picker");
        Shot(w,"sources");
        w.ClosePage();
        tools.Toolbox.ShowLink();
        await Task.Delay(450);
        var body = (StackPanel)w.PageScroll.Content;
        var input = (System.Windows.Controls.TextBox)((DockPanel)body.Children[1]).Children[1];
        input.Text = "https://example.org/post?id=42&utm_source=mail#top";
        Check(((System.Windows.Controls.TextBox)body.Children[2]).Text == "https://example.org/post?id=42#top","live tracking preview");
        await Task.Delay(150);
        Shot(w,"link");
        w.ShowCompactTab(Capsule.CompactTab.Clipboard);
        await Task.Delay(450);
        Check(!w.PageOpen && w.CurrentWidget is TransferPage,"navigation closes tool");
        Shot(w,"clipboard");
        w.ShowCompactTab(Capsule.CompactTab.Tools);
        w.OpenTool(Ui.Pick("Заметки","Notes"),new NoteBook(Path.Combine(directory,"notes.json")));
        await Task.Delay(450);
        Check(w.PageOpen,"notes embedded");
        Shot(w,"notes");
        w.ClosePage();
        tools.Toolbox.ShowQr();
        await Task.Delay(450);
        Shot(w,"qr");
        w.ClosePage();
        w.OpenTool(Ui.Pick("Диктовка","Dictation"),new WinNotch.Voice.VoiceNote());
        await Task.Delay(450);
        Check(w.PageOpen,"voice embedded");
        w.ClosePage();
        Directory.CreateDirectory(directory);
        string[] names = english
            ? ["Plan.md", "Photo.png", "Archive.zip", "Budget.xlsx", "Report.pdf", "Video.mp4", "Audio.wav", "Code.cs"]
            : ["План.md", "Снимок.png", "Архив.zip", "Смета.xlsx", "Доклад.pdf", "Видео.mp4", "Звук.wav", "Код.cs"];
        foreach (var name in names)
            File.WriteAllText(Path.Combine(directory,name),"test");
        w.ShowCompactTab(Capsule.CompactTab.Files);
        await Task.Delay(450);
        var shelf = ((TransferPage)w.CurrentWidget!).Files;
        var list = (System.Windows.Controls.ListBox)((Grid)shelf.Children[shelf.Children.Count - 1]).Children[0];
        shelf.BeginSelection((FileShelf.Tile)list.Items[0],ModifierKeys.None);
        shelf.BeginSelection((FileShelf.Tile)list.Items[2],ModifierKeys.Control);
        Check(((string[])shelf.DragData().GetData(System.Windows.DataFormats.FileDrop)!).Length == 2,"ctrl multi-file drag");
        shelf.BeginSelection((FileShelf.Tile)list.Items[4],ModifierKeys.Shift);
        Check(list.SelectedItems.Count == 3,"shift range");
        shelf.BeginSelection(null,ModifierKeys.None);
        Point Center(int index)
        {
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
            return row.TranslatePoint(new Point(row.ActualWidth/2,row.ActualHeight/2),list);
        }
        shelf.SelectArea(new Rect(Center(0),Center(1)));
        Check(list.SelectedItems.Count == 2,"marquee bounds");
        await Task.Delay(150);
        Shot(w,"files");
        w.ShowCompactTab(Capsule.CompactTab.Devices);
        await Task.Delay(3200);
        Shot(w,"devices");
        var devices = (Batteries)((ScrollViewer)w.CurrentWidget!).Content;
        var cards = (System.Windows.Controls.Primitives.UniformGrid)devices.Children[1];
        if (cards.Children.Count > 0 && cards.Children[0] is DeviceCard card)
        {
            Check(cards.Columns >= 1 && cards.Columns <= Math.Min(cards.Children.Count,5),"adaptive device columns");
            var editor = ((Grid)card.Child).Children.OfType<System.Windows.Controls.Primitives.Popup>().Single();
            Check(!editor.IsOpen && card.Background == System.Windows.Media.Brushes.Transparent &&
                ((StackPanel)((Border)editor.Child).Child).Children.Count == 8,
                "device type override is a secondary action, not an always-visible editor");
        }
        w.StopFeeds();
    }
}
