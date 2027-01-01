using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WinNotch.Widgets;
using Border = System.Windows.Controls.Border;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;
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
            FileImportFeedback();
        }
        finally { source.Delete(true); }
    }
    // Exercise the real asynchronous shelf import entry point against owned
    // fixtures, without creating an HWND or using the user's shelf.
    static void AwaitImport(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));
        var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame=new System.Windows.Threading.DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),
            TaskScheduler.Default);
        if(!bounded.IsCompleted)System.Windows.Threading.Dispatcher.PushFrame(frame);
        bounded.GetAwaiter().GetResult();
    }

    static void FileImportFeedback()
    {
        var fixture=System.IO.Directory.CreateTempSubdirectory("WinNotch-ImportFeedback-");
        bool previousLanguage=WinNotch.Ui.English;
        var previousContext=System.Threading.SynchronizationContext.Current;
        try
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
            string source=System.IO.Path.Combine(fixture.FullName,"source");
            string target=System.IO.Path.Combine(fixture.FullName,"shelf");
            System.IO.Directory.CreateDirectory(source);
            string busy=System.IO.Path.Combine(source,"busy.txt"),good=System.IO.Path.Combine(source,"good.txt"),
                missing=System.IO.Path.Combine(source,"missing.txt");
            // Filename-only classifier fixture: no file/metadata operation on this string.
            string hostileLabel=FileShelf.CopyLabel("C:/fixture/first\u2028second\u2029third\u202E.txt");
            Check(hostileLabel=="firstsecondthird.txt"&&hostileLabel.IndexOfAny(['\u2028','\u2029','\u202E','\n','\r'])<0,
                "shelf failure basename strips Unicode line and paragraph separators as well as bidi formatting");
            Console.WriteLine("OK shelf failure basename strips Unicode line and paragraph separators as well as bidi formatting");
            System.IO.File.WriteAllText(busy,"owned fixture busy");
            System.IO.File.WriteAllText(good,"owned fixture good");
            var shelf=new FileShelf(target);
            var view=Root(shelf);
            WinNotch.Ui.Apply(view.Resources,true);
            shelf.SetCompactList(true,parallel:true);
            Layout(view,280,210);
            using(var locked=new System.IO.FileStream(busy,System.IO.FileMode.Open,
                System.IO.FileAccess.ReadWrite,System.IO.FileShare.None))
            {
                var import=shelf.SaveFiles([busy,missing,good]);
                AwaitImport(import);
                var receipt=import.Result;
                Check(receipt is {Saved:1,Failed:2}&&receipt.BatchId!=Guid.Empty&&
                    receipt.Items[0].SavedPath==null&&receipt.Items[1].SavedPath==null&&
                    receipt.Items[2].SavedPath==System.IO.Path.Combine(target,"good.txt"),
                    "actual asynchronous shelf receipt keeps only successful committed destination");
            }
            Layout(view,280,210);
            var feedback=shelf.Children.OfType<TextBlock>().First();
            Check(feedback.Text.Contains("File in use",StringComparison.Ordinal)
                &&feedback.Text.Contains("busy.txt",StringComparison.Ordinal)
                &&feedback.Text.Contains("Not found",StringComparison.Ordinal)
                &&feedback.Text.Contains("missing.txt",StringComparison.Ordinal)
                &&!feedback.Text.Contains(source,StringComparison.OrdinalIgnoreCase)
                &&feedback.ToolTip is string hint&&!hint.Contains(source,StringComparison.OrdinalIgnoreCase),
                "file import feedback identifies actual sharing conflict and missing item without absolute paths");
            Check(System.IO.File.ReadAllText(System.IO.Path.Combine(target,"good.txt"))=="owned fixture good"
                &&!System.IO.File.Exists(System.IO.Path.Combine(target,"busy.txt"))
                &&!System.IO.File.Exists(System.IO.Path.Combine(target,"missing.txt")),
                "failed item does not prevent remaining selected file from copying");
            Check(feedback.Text.StartsWith("Saved: 1 · Not imported: 2",StringComparison.Ordinal)
                &&System.IO.File.ReadAllText(busy)=="owned fixture busy"
                &&System.IO.File.ReadAllText(good)=="owned fixture good"
                &&!System.IO.Directory.EnumerateFiles(System.IO.Path.Combine(target,".incoming")).Any(),
                "partial import preserves both originals and clears only its owned staging files");
            AwaitImport(shelf.SaveFiles([busy]));
            Check(System.IO.File.ReadAllText(System.IO.Path.Combine(target,"busy.txt"))=="owned fixture busy"
                &&!feedback.Text.Contains("File in use",StringComparison.Ordinal)
                &&feedback.ToolTip==null,
                "explicit repeat after release succeeds and clears stale failure feedback");

            using(var locked=new System.IO.FileStream(busy,System.IO.FileMode.Open,
                System.IO.FileAccess.ReadWrite,System.IO.FileShare.None))
            {
                var longMissing=System.IO.Path.Combine(source,"\u202E"+new string('x',100)+".txt");
                var report=FileShelf.CopyFilesDetailed(target,[busy,missing,source,"relative.txt",
                    System.IO.Path.Combine(target,"good.txt"),longMissing,good]);
                Check(report.Items.Select(item=>item.Outcome).SequenceEqual(new[]{
                    FileShelf.CopyOutcome.InUse,FileShelf.CopyOutcome.Missing,FileShelf.CopyOutcome.Unsupported,
                    FileShelf.CopyOutcome.Unsupported,FileShelf.CopyOutcome.Unsupported,FileShelf.CopyOutcome.Missing,
                    FileShelf.CopyOutcome.Saved})&&report.Saved==1&&report.Failed==6,
                    "typed report preserves exact input order and separates real sharing/missing/unsupported failures");
                Check(report.Items.Take(6).All(item=>item.SavedPath==null)&&
                    report.Items[6].SavedPath==System.IO.Path.Combine(target,"good (2).txt"),
                    "receipt records exact collision-resolved destination, not guessed original basename");
                Check(report.Items[5].Label.Length<=65&&!report.Items[5].Label.Contains('\u202E')
                    &&!report.Items.Any(item=>item.Label.Contains(source,StringComparison.OrdinalIgnoreCase)),
                    "selected file labels are bounded, basename-only and stripped of directional formatting controls");
            }
            Check(System.IO.File.ReadAllText(System.IO.Path.Combine(target,"good.txt"))=="owned fixture good"
                &&System.IO.File.ReadAllText(System.IO.Path.Combine(target,"good (2).txt"))=="owned fixture good"
                &&System.IO.File.ReadAllText(busy)=="owned fixture busy"
                &&!System.IO.Directory.EnumerateFiles(System.IO.Path.Combine(target,".incoming")).Any(),
                "partial retry and same-name collision keep prior copies, originals and staging cleanup");

            var unowned=System.IO.Path.Combine(target,".incoming","fixture-unrelated.tmp");
            System.IO.File.WriteAllText(unowned,"foreign fixture");
            var unavailableTarget=System.IO.Path.Combine(fixture.FullName,"not-a-directory");
            System.IO.File.WriteAllText(unavailableTarget,"preserve");
            var unavailable=FileShelf.CopyFilesDetailed(unavailableTarget,[good,busy]);
            Check(unavailable.Saved==0&&unavailable.Failed==2&&unavailable.Items.All(item=>item.SavedPath==null)&&unavailable.Items.All(item=>
                item.Outcome is FileShelf.CopyOutcome.Failed or FileShelf.CopyOutcome.AccessDenied)
                &&System.IO.File.ReadAllText(unavailableTarget)=="preserve"
                &&System.IO.File.ReadAllText(unowned)=="foreign fixture",
                "staging failure reports every input without source diagnosis or touching unrelated files");
            Check(FileShelf.ClassifyCopyFailure(new UnauthorizedAccessException("private fixture"))==FileShelf.CopyOutcome.AccessDenied
                &&FileShelf.ClassifyCopyFailure(new System.IO.IOException("ignored localized message",unchecked((int)0x80070005)))==FileShelf.CopyOutcome.AccessDenied
                &&FileShelf.ClassifyCopyFailure(new System.IO.IOException("ignored localized message",unchecked((int)0x80070020)))==FileShelf.CopyOutcome.InUse
                &&FileShelf.ClassifyCopyFailure(new System.IO.IOException("ignored localized message",unchecked((int)0x80070021)))==FileShelf.CopyOutcome.InUse
                &&FileShelf.ClassifyCopyFailure(new System.IO.IOException("file is busy",unchecked((int)0x80070070)))==FileShelf.CopyOutcome.Failed
                &&FileShelf.ClassifyCopyFailure(new System.IO.FileNotFoundException(),true)==FileShelf.CopyOutcome.Missing
                &&FileShelf.ClassifyCopyFailure(new System.IO.DirectoryNotFoundException())==FileShelf.CopyOutcome.Failed,
                "failure classifier relies on Win32/type evidence, not wording or assumed source ownership");

            FileShelf.CopyItem[] mutable=[new("first.txt",FileShelf.CopyOutcome.Missing)];
            var immutable=new FileShelf.CopyReport(mutable);
            mutable[0]=new("changed.txt",FileShelf.CopyOutcome.Saved,"C:/synthetic/changed.txt");
            Check(immutable.Items[0].Label=="first.txt"&&immutable.Items[0].SavedPath==null&&
                immutable.BatchId!=new FileShelf.CopyReport(mutable).BatchId,
                "receipt snapshots mutable input and creates unique batch identity");
            var fake=new FileShelf.CopyReport([
                new("held.txt",FileShelf.CopyOutcome.InUse),
                new("denied.docx",FileShelf.CopyOutcome.AccessDenied),
                new(FileShelf.CopyLabel("C:/fixture/broken\u2028"+new string('x',48)+"\u2029.zip"),FileShelf.CopyOutcome.Failed),
                new("lost.txt",FileShelf.CopyOutcome.Missing),
                new("good.txt",FileShelf.CopyOutcome.Saved)]);
            foreach(bool english in new[]{false,true})
            foreach(double scale in new[]{1d,1.25,1.5})
            {
                string syntheticTarget=System.IO.Path.Combine(fixture.FullName,"synthetic");
                System.IO.Directory.CreateDirectory(syntheticTarget);
                System.IO.File.WriteAllText(System.IO.Path.Combine(syntheticTarget,"good.txt"),"owned fixture copied");
                var synthetic=new FileShelf(syntheticTarget,(_,_)=>fake);
                var root=Root(synthetic,scale);
                WinNotch.Ui.Apply(root.Resources,english);
                synthetic.SetCompactList(true,parallel:true);
                Layout(root,280,210);
                AwaitImport(synthetic.SaveFiles([]));
                Layout(root,280,210);
                var status=synthetic.Children.OfType<TextBlock>().First();
                var files=Find<System.Windows.Controls.ListBox>(synthetic).Single();
                Check(status.Text.Contains(english?"File in use":"Файл занят",StringComparison.Ordinal)
                    &&status.Text.Contains(english?"Access denied":"Нет доступа",StringComparison.Ordinal)
                    &&status.Text.Contains(english?"Copy failed":"Ошибка копирования",StringComparison.Ordinal)
                    &&status.Text.Contains(english?"+1 more":"ещё 1",StringComparison.Ordinal)
                    &&status.Text.Split('\n').Length==4
                    &&status.Text.IndexOfAny(['\u2028','\u2029','\u202E'])<0
                    &&status.TextTrimming==TextTrimming.CharacterEllipsis
                    &&status.ActualHeight<=85&&files.ActualHeight>=75&&files.Items.Count==1
                    &&System.Windows.Automation.AutomationProperties.GetName(status).Contains("held.txt",StringComparison.Ordinal),
                    $"bounded accessible shelf failure labels keep list reachable at {scale*100:0}% / {(english?"EN":"RU")}");
                SaveImportFeedback(root,english,scale);
                synthetic.ResetSelectionOnLeave();
                Check(!status.Text.Contains("held.txt",StringComparison.Ordinal)&&status.ToolTip==null
                    &&!System.Windows.Automation.AutomationProperties.GetName(status).Contains("held.txt",StringComparison.Ordinal),
                    "leaving shelf clears all transient failure labels and accessible details");
            }

            using var entered=new System.Threading.ManualResetEventSlim();
            using var release=new System.Threading.ManualResetEventSlim();
            var heldShelf=new FileShelf(System.IO.Path.Combine(fixture.FullName,"held"),(_,_)=>{
                entered.Set();
                if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("owned fixture worker was not released");
                return fake;
            });
            var heldRoot=Root(heldShelf);Layout(heldRoot,280,210);
            var heldTask=heldShelf.SaveFiles([]);
            try
            {
                Check(entered.Wait(TimeSpan.FromSeconds(5)),"held synthetic import enters owned worker");
                var rejected=heldShelf.SaveFiles(["C:/synthetic/unused.txt"]);
                Check(rejected.IsCompletedSuccessfully&&rejected.Result==null,"busy shelf refuses second batch without invented receipt");
                heldShelf.ResetSelectionOnLeave();
            }
            finally{release.Set();}
            AwaitImport(heldTask);
            Check(ReferenceEquals(heldTask.Result,fake),"completed batch receipt remains available after UI route left; no transfer is performed");
            var closedFeedback=heldShelf.Children.OfType<TextBlock>().First();
            Check(!closedFeedback.Text.Contains("held.txt",StringComparison.Ordinal)&&closedFeedback.ToolTip==null
                &&!heldShelf.DialogOpen,"late copy completion after leaving cannot republish failed-source labels");
            Console.WriteLine("OK file import typed outcomes, sharing failure, partial retry and detached locale/DPI feedback");

        }
        finally
        {
            WinNotch.Ui.Apply(new ResourceDictionary(),previousLanguage);
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            fixture.Delete(true);
        }
    }


    static void SaveImportFeedback(FrameworkElement root,bool english,double scale)
    {
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(280*scale),(int)Math.Ceiling(210*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output=System.IO.File.Create(System.IO.Path.Combine("artifacts",
            $"oled-shelf-import-{(english?"en":"ru")}-{scale*100:0}.png"));
        encoder.Save(output);
    }


    internal static void ClipboardAndPreview()
    {
        var code = new ClipBoardPage.Snippet("const count = 42;",0,true);
        var link = new ClipBoardPage.Snippet("https://example.org/project/releases",0,false);
        var color = new ClipBoardPage.Snippet("#86C9FF",0,false);
        var prose = new ClipBoardPage.Snippet("Import data from the new project",0,false);
        var image = System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{27,133,242,255},4);
        var bitmap = ClipBoardPage.FromImage(image)!;
        Check(code.Kind == ClipKind.Code && ClipBoardPage.MatchesFilter(code,3) && code.Group == 0 &&
            ClipBoardPage.MatchesFilter(code,1), "automatic code is not assigned a protected manual group");
        Check(link.Kind == ClipKind.Link && ClipBoardPage.MatchesFilter(link,ClipBoardPage.Links) &&
            color.Kind == ClipKind.Color && ClipBoardPage.MatchesFilter(color,ClipBoardPage.Colors) &&
            prose.Kind == ClipKind.Text && ClipBoardPage.MatchesFilter(prose,ClipBoardPage.PlainText) &&
            bitmap.Kind == ClipKind.Image && ClipBoardPage.MatchesFilter(bitmap,4), "automatic types match their tabs");
        Check(ClipClassification.Identify("def render(view):\n    return view",false) == ClipKind.Code &&
            ClipClassification.Identify("{\"title\":\"Release\"}",false) == ClipKind.Code &&
            ClipClassification.Identify("Use class labels in the report",false) == ClipKind.Text,
            "code recognition is conservative around prose");
        string[] samples = [
            "int count = 42;", "public async Task RunAsync() {", "using System.Text;", "$root = 'C:/Fixture'",
            "Get-ChildItem -Path . | Select-Object Name", "docker compose up -d", "git status", "kubectl get pods",
            "x = 42", "items.Where(x => x.Enabled).ToArray();", "if (opened) {", "if enabled:\n    print('yes')",
            "apiVersion: v1\nkind: Pod\nmetadata:\n  name: demo", "[package]\nname = \"demo\"", "PORT=8080",
            "SELECT name FROM inventory", "{\"status\":true}", "fn main() {", "echo 'hi'"
        ];
        foreach (var sample in samples) Check(ClipClassification.Identify(sample,false) == ClipKind.Code,"code fixture: " + sample);
        foreach (var sample in new[] { "Read the report today", "Import data from the new project", "git is useful for teams",
            "if this works, let me know", "Hello (there)", "Name: Alice\nTopic: Meeting", "3 + 4 = 7", "Meeting at 12:00" })
            Check(ClipClassification.Identify(sample,false) == ClipKind.Text,"prose fixture: " + sample);
        var clips = new List<ClipBoardPage.Snippet> { code,link,color,prose,bitmap };
        for (int i = 1; i <= 16; i++) clips.Add(new($"Release checklist item {i}",0,false));
        var page = new ClipBoardPage(clips,true,["Project"]);
        var root = Root(page);
        Layout(root,420,206);
        var allMarkers=Find<System.Windows.Shapes.Ellipse>(page).Where(dot=>Equals(dot.Tag,"category-marker")).ToArray();
        Check(allMarkers.Length==clips.Count&&System.Windows.Automation.AutomationProperties.GetName(allMarkers[0])==WinNotch.Ui.Pick("Код","Code")&&
            !Equals(allMarkers[0].Fill,allMarkers[1].Fill),"All has one labeled primary category marker per item");
        Check(ClipBoardPage.PrimaryCategory(new ClipBoardPage.Snippet("const work=1;",2,false))==2&&
            ClipBoardPage.AutomaticCategory(new ClipBoardPage.Snippet("const work=1;",2,false))==3,
            "explicit Work category and automatic Code retain separate meanings");
        var copyButton = Find<System.Windows.Controls.Button>(page).First(b => Equals(b.Tag,"clip-row") && b.ContextMenu != null);
        Check(copyButton.Focusable && !Find<System.Windows.Controls.ComboBox>(page).Any(), "no row selectors and the context menu has a focusable owner");
        var directGroup = Find<System.Windows.Controls.Button>(page).First(b => Equals(b.Tag,"group-action"));
        Check(directGroup.Focusable && directGroup.ContextMenu != null, "an explicit compact folder action exposes grouping without right-click");
        directGroup.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Check(directGroup.ContextMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header,"Project")), "folder menu lists groups directly");
        copyButton.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        var menu = copyButton.ContextMenu;
        var groups = (MenuItem)menu.Items[2];
        var project = (MenuItem)groups.Items[groups.Items.Count - 1];
        Check((string)project.Header == "Project" && menu.Items.Count == 4, "manual groups and existing actions are available from the row menu");
        project.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(clips[0].Group == 5 && clips[0].Favorite && ClipBoardPage.MatchesFilter(clips[0],3) &&
            ClipBoardPage.MatchesFilter(clips[0],5), "manual group and automatic type coexist without changing favorites");
        var assigned=clips[0];var revision=assigned.CaptureRevision;
        ClipBoardPage.Remember(clips,code);
        Check(ReferenceEquals(clips[0],assigned)&&clips[0].Group==5&&clips[0].CaptureRevision==revision+1&&clips[0].CapturedAt.HasValue,"recopy preserves explicitly assigned group and rendered row identity, records a new capture");
        copyButton = Find<System.Windows.Controls.Button>(page).First(b => Equals(b.Tag,"clip-row") && b.ContextMenu != null);
        copyButton.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        var clear = (MenuItem)((MenuItem)copyButton.ContextMenu.Items[2]).Items[0];
        clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(clips[0].Group == 0 && ClipBoardPage.MatchesFilter(clips[0],3) && clips[0].Favorite,
            "clearing a group keeps code classification and existing favorite");
        Layout(root,420,206);
        Save(root,"clipboard-populated",420,206);
        var codeTab = Find<System.Windows.Controls.Button>(page).First(b => Equals(b.Tag,3));
        codeTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Layout(root,420,206);
        Check(Find<System.Windows.Controls.Button>(page).Count(b => Equals(b.Tag,"clip-row") && b.ContextMenu != null) == 1,"Code displays only code in this fixture");
        Check(!Find<System.Windows.Shapes.Ellipse>(page).Any(dot=>Equals(dot.Tag,"category-marker")),"filtered rows do not repeat All markers");
        Save(root,"clipboard-code",420,206);
        var favorites = new ClipBoardPage.Snippet("const keep = 1;",5,true);
        var groupedCode = new ClipBoardPage.Snippet("var n = 2;",5,false);
        var plain = new ClipBoardPage.Snippet("Lunch tomorrow",0,false);
        var ungroupedCode = new ClipBoardPage.Snippet("const clear = 2;",0,false);
        var list = new List<ClipBoardPage.Snippet> { favorites,groupedCode,plain,color,ungroupedCode };
        Check(ClipBoardPage.ClearCandidates(list,0).Length == 4 && ClipBoardPage.ClearCandidates(list,1).SequenceEqual(new[]{favorites}) &&
            ClipBoardPage.ClearCandidates(list,5).SequenceEqual(new[]{groupedCode}) &&
            ClipBoardPage.ClearCandidates(list,ClipBoardPage.Colors).SequenceEqual(new[]{color}) &&
            ClipBoardPage.ClearCandidates(list,3).SequenceEqual(new[]{groupedCode,ungroupedCode}),
            "clear candidates respect favorite, type and manual grouping");
        var clearPage = new ClipBoardPage(list,true,["Project"]);
        var clearRoot = Root(clearPage);
        Layout(clearRoot,420,206);
        var clearButton = Find<System.Windows.Controls.Button>(clearPage).First(b => Equals(b.Tag,"clear-category"));
        var cancelButton = Find<System.Windows.Controls.Button>(clearPage).First(b => Equals(b.Tag,"cancel-clear"));
        var category = Find<System.Windows.Controls.Button>(clearPage).First(b => Equals(b.Tag,5));
        category.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(list.Count == 5 && cancelButton.Visibility == Visibility.Visible, "first clear click only requests confirmation");
        cancelButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(list.Count == 5 && cancelButton.Visibility == Visibility.Collapsed,"cancel preserves all entries");
        clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Layout(clearRoot,420,206);
        Save(clearRoot,"clipboard-confirm-clear",420,206);
        var newer = new ClipBoardPage.Snippet("New note",5,false);
        list.Insert(0,newer);
        clearPage.Render();
        clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(list.Count == 5 && list.Contains(favorites) && list.Contains(newer) && list.Contains(ungroupedCode) &&
            !list.Contains(groupedCode),"confirmed clear only deletes previously selected nonfavorite entries");
        var favTab = Find<System.Windows.Controls.Button>(clearPage).First(b => Equals(b.Tag,1));
        favTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(clearButton.IsEnabled,"Favorites can be cleared by unstar-only confirmation");
        clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(favorites.Favorite&&list.Contains(favorites)&&cancelButton.Visibility==Visibility.Visible,"favorites clear first requests confirmation");
        var laterFavorite=new ClipBoardPage.Snippet("New starred item",0,true);list.Insert(0,laterFavorite);clearPage.Render();
        clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(list.Count==6&&list.Any(item=>item.Text==favorites.Text&&!item.Favorite&&item.Group==favorites.Group)&&laterFavorite.Favorite,
            "favorites clear only unstars captured entries and preserves all history and new stars");
        var empty = Root(new ClipBoardPage([],true,[]));
        Layout(empty,420,190);
        Save(empty,"clipboard-empty",420,190);
        Console.WriteLine("OK clipboard classification, row context menu, assignment/clear, favorites and filtered empty states");
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Find<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }

    static void Save(FrameworkElement root, string name, int width, int height)
    {
        var target = new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        target.Render(root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(target));
        using var output = System.IO.File.Create(System.IO.Path.Combine("artifacts",$"oled-{name}.png"));
        encoder.Save(output);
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
