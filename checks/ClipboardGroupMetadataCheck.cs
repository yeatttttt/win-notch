using System.IO;
using System.Linq;
using WinNotch.Widgets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using MenuItem=System.Windows.Controls.MenuItem;
using Size=System.Windows.Size;
using Color=System.Windows.Media.Color;
using Brushes=System.Windows.Media.Brushes;

internal static class ClipboardGroupMetadataCheck
{
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException(label);Console.WriteLine("OK clipboard metadata "+label);}
    static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    // Real detached WPF page with synthetic, deliberately retained bitmap
    // references. Never access the system clipboard or depend on forcing GC.
    internal static void RunRetention()
    {
        bool prior=WinNotch.Ui.English;
        try
        {
            foreach(bool parallel in new[]{true,false})
            {
                string mode=parallel?"Parallel":"legacy";
                BitmapSource Bitmap(byte color)
                {
                    const int width=128,height=128,stride=width*4;
                    var pixels=new byte[stride*height];
                    for(int i=0;i<pixels.Length;i+=4){pixels[i]=color;pixels[i+3]=255;}
                    var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,stride);
                    bitmap.Freeze();return bitmap;
                }
                var oldBitmap=Bitmap(32);
                var newBitmap=Bitmap(96);
                var previous=new ClipBoardPage.Snippet("synthetic-old-image",0,false,oldBitmap);
                var next=new ClipBoardPage.Snippet("synthetic-new-image",0,false,newBitmap);
                var favorite=new ClipBoardPage.Snippet("synthetic favorite",5,true);
                var grouped=new ClipBoardPage.Snippet("synthetic grouped",5,false);
                var catalog=ClipboardGroupCatalog.Memory(["Project"]);
                var clips=new List<ClipBoardPage.Snippet>{favorite,grouped};
                for(int i=0;i<47;i++)clips.Add(new("synthetic history "+i,0,false));
                clips.Add(previous); // oldest unprotected entry, evicted by normal 50-item budget
                var root=new System.Windows.Controls.Border{Background=Brushes.Black,UseLayoutRounding=true};
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                WinNotch.Ui.Apply(root.Resources,true);Oled.Apply(root.Resources,1);
                var page=new ClipBoardPage(clips,true,catalog,parallel:parallel);
                root.Child=page;
                void Layout(){root.Measure(new Size(620,260));root.Arrange(new Rect(0,0,620,260));root.UpdateLayout();}
                void Load()=>page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent,page));
                void Unload()=>page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent,page));
                Button Tab(int id)=>Find<Button>(page).Single(b=>Equals(b.Tag,id));
                void Select(int id){Tab(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();}
                bool Selected(int id)=>System.Windows.Automation.AutomationProperties.GetItemStatus(Tab(id))=="Selected";
                var rows=(StackPanel)typeof(ClipBoardPage).GetField("rows",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(page)!;
                bool HasBitmap(BitmapSource bitmap)=>LogicalImages(rows).Any(image=>ReferenceEquals(image.Source,bitmap));
                Load();Layout();Select(4);
                Check(HasBitmap(oldBitmap)&&Selected(4)&&clips.Count==50,mode+" visible image filter renders exact old payload without duplicate data");
                Find<Button>(page).Single(b=>Equals(b.Tag,"clear-category")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(clips.Contains(previous)&&clips.Count==50,mode+" clear confirmation does not alter history");
                Unload();
                Check(clips.Count==50&&clips.Contains(previous)&&rows.Children.Count==0&&!HasBitmap(oldBitmap),
                    mode+" detached cached view releases row visuals and bitmap references without deleting history");
                Check(ClipBoardPage.Remember(clips,next)&&clips.Count==50&&!clips.Contains(previous)&&clips.Contains(next)&&
                    clips.Contains(favorite)&&clips.Contains(grouped),mode+" normal auto-capture evicts old unprotected image; preserves favorites/group");
                page.Render(); // late notification/async metadata continuation while detached
                Check(rows.Children.Count==0&&!HasBitmap(oldBitmap)&&!HasBitmap(newBitmap),mode+" detached late Render cannot rebuild payload rows");
                Load();Layout();
                Check(Selected(4)&&HasBitmap(newBitmap)&&!HasBitmap(oldBitmap)&&rows.Children.Count==1,
                    mode+" reattach restores prior image filter and fresh snapshot only");
                Check(clips.Contains(favorite)&&favorite.Favorite&&favorite.Group==5&&clips.Contains(grouped)&&
                    grouped.Group==5&&catalog.Label(5)=="Project",mode+" lifecycle preserves underlying group IDs and favorites");
                Select(5);
                Check(Selected(5)&&rows.Children.Count==2&&!LogicalImages(rows).Any(),
                    mode+" custom group selection still works normally");
                Unload();
                Check(rows.Children.Count==0&&clips.Count==50,mode+" repeated detach releases rows and preserves store");
                root.Child=null;
            }
        }
        finally{WinNotch.Ui.Apply(new ResourceDictionary(),prior);}
    }

    static IEnumerable<System.Windows.Controls.Image> LogicalImages(DependencyObject root)
    {
        if(root is System.Windows.Controls.Image image)yield return image;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var item in LogicalImages(child))yield return item;
    }
    internal static void RunUi()
    {
        RunRetention();
        var folder=Directory.CreateTempSubdirectory("WinNotch-clip-group-ui-");
        try
        {
            string file=Path.Combine(folder.FullName,"groups.json");File.WriteAllText(file,"[\"Project\"]");
            var catalog=ClipboardGroupCatalog.Load(file);
            var favorite=new ClipBoardPage.Snippet("Keep starred",5,true);var ordinary=new ClipBoardPage.Snippet("Project task",5,false);
            var code=new ClipBoardPage.Snippet("const value = 42;",0,false);
            var clips=new System.Collections.Generic.List<ClipBoardPage.Snippet>{favorite,ordinary,code,new("Other note",0,false)};
            var page=new ClipBoardPage(clips,true,catalog,true);
            var root=new System.Windows.Controls.Border{Background=Brushes.Black,Child=page,UseLayoutRounding=true};
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            WinNotch.Ui.Apply(root.Resources,true);Oled.Apply(root.Resources,1);Oled.ApplyImpulse(root.Resources,true);
            double viewWidth=330,viewScale=1.5;const double viewHeight=260;
            void Layout(){VisualTreeHelper.SetRootDpi(root,new DpiScale(viewScale,viewScale));root.Measure(new Size(viewWidth,viewHeight));root.Arrange(new Rect(0,0,viewWidth,viewHeight));root.UpdateLayout();}
            void Save(string name)
            {
                Layout();var bmp=new RenderTargetBitmap((int)Math.Ceiling(viewWidth*viewScale),(int)Math.Ceiling(viewHeight*viewScale),96*viewScale,96*viewScale,PixelFormats.Pbgra32);bmp.Render(root);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using var outFile=File.Create("artifacts/clipboard-group-"+name+".png");png.Save(outFile);
            }
            Button B(string tag)=>Find<Button>(page).Single(b=>Equals(b.Tag,tag));
            Button Tab(int id)=>Find<Button>(page).Single(b=>Equals(b.Tag,id));
            MenuItem Command(int id,string tag)=>Tab(id).ContextMenu!.Items.OfType<MenuItem>().Single(m=>Equals(m.Tag,tag));
            void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Menu(MenuItem m)=>m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            TextBox Editor()=>Find<TextBox>(page).Single(t=>Equals(t.Tag,"group-name-editor"));
            void Write(string name){Editor().Text=name;Click(B("commit-group"));page.GroupSaveCompletion.GetAwaiter().GetResult();Layout();}
            Layout();Click(B("new-group"));Layout();
            Check(Editor().Focusable&&Editor().ActualHeight>=24&&B("commit-group").Focusable&&B("cancel-group-edit").Focusable&&
                Find<StackPanel>(page).Any(p=>Equals(p.Tag,"inline-group-editor")&&p.Children.Contains(Editor())),"new name editor is inline and keyboard-accessible");
            Editor().Text="Build notes";Save("inline-new");Write("Build notes");
            Check(catalog.Label(6)=="Build notes"&&ClipboardGroupCatalog.Load(file).Label(6)=="Build notes"&&Tab(6).Focusable,"actual inline create saves a stable new group ID");
            Menu(Command(5,"group-rename"));Layout();Check(Editor().Text=="Project","right-click rename opens existing tab name inline");
            Editor().Text="Discard this draft";Click(B("cancel-group-edit"));Layout();Check(catalog.Label(5)=="Project","cancel rename does not modify metadata");
            Menu(Command(5,"group-rename"));Write("Long project release tasks");
            var renamed=Tab(5);var label=Find<TextBlock>(renamed).Single(t=>t.Text=="Long project release tasks");
            Check(catalog.Label(5)=="Long project release tasks"&&ordinary.Group==5&&renamed.ActualWidth<=125&&label.TextTrimming==TextTrimming.CharacterEllipsis&&
                Equals(renamed.ToolTip,catalog.Label(5)),"long rename retains group ID and bounded ellipsis with full tooltip");
            // Real WPF names remain bounded and keyboard-reachable on narrow/wide
            // clipboard content at all supported test scales. The full name remains in its tooltip.
            foreach(double width in new[]{330d,420d})foreach(double scale in new[]{1d,1.25,1.5})
            {
                viewWidth=width;viewScale=scale;Layout();Click(Tab(5));Layout();
                var longTab=Tab(5);var text=Find<TextBlock>(longTab).Single(t=>t.Text==catalog.Label(5));
                Check(longTab.ActualWidth<=125.5&&longTab.Focusable&&text.TextTrimming==TextTrimming.CharacterEllipsis&&Equals(longTab.ToolTip,catalog.Label(5)),
                    "long group name remains bounded and keyboard-reachable at "+width+"/"+scale);
                Save("long-name-"+(width<400?"narrow":"wide")+"-"+(int)(scale*100));
            }
            viewWidth=330;viewScale=1.5;Layout();
            Menu(Command(ClipboardGroupCatalog.Code,"group-rename"));Write("Source code");
            Check(catalog.Label(ClipboardGroupCatalog.Code)=="Source code"&&ClipBoardPage.MatchesFilter(code,ClipboardGroupCatalog.Code),"built-in alias is display-only, classifier remains stable");
            var picker=Command(5,"group-color");Menu(picker.Items.OfType<MenuItem>().Single(m=>Equals(m.Tag,"group-color-#3BDF72")));page.GroupSaveCompletion.GetAwaiter().GetResult();
            Click(Tab(ClipboardGroupCatalog.All));Layout();
            var dot=Find<System.Windows.Shapes.Ellipse>(Tab(5)).Single(d=>Equals(d.Tag,"filter-category-marker"));
            var rails=Find<System.Windows.Controls.Border>(page).Where(b=>Equals(b.Tag,"category-marker")&&System.Windows.Automation.AutomationProperties.GetName(b).Contains(catalog.Label(5))).ToArray();
            Check(catalog.Color(5,true)=="#3BDF72"&&rails.Length==2&&dot.Fill is SolidColorBrush brush&&brush.Color==Color.FromRgb(59,223,114)&&
                rails.All(rail=>rail.Background is SolidColorBrush ink&&ink.Color==brush.Color)&&dot.ToolTip!=null,
                "color picker updates filter dot and matching real All markers; favorite star is independent");
            Save("color-rails");
            Menu(Command(5,"group-clear"));Layout();
            Check(clips.Contains(favorite)&&clips.Contains(ordinary)&&B("cancel-clear").Visibility==Visibility.Visible,"context clear requests explicit confirmation only");
            var late=new ClipBoardPage.Snippet("New group entry",5,false);clips.Insert(0,late);page.Render();
            Click(B("clear-category"));Check(clips.Contains(favorite)&&clips.Contains(late)&&!clips.Contains(ordinary)&&clips.Contains(code),"category confirmation removes only captured unstarred matching records");
            Menu(Command(ClipboardGroupCatalog.Favorites,"group-clear"));Layout();Save("favorites-confirm");
            Check(clips.Count==4&&favorite.Favorite&&B("cancel-clear").Visibility==Visibility.Visible,"clear favorites begins explicit unstar-only confirmation");
            var newest=new ClipBoardPage.Snippet("New favorite",0,true);clips.Add(newest);page.Render();Click(B("clear-category"));
            Check(clips.Count==5&&clips.Any(c=>c.Text==favorite.Text&&!c.Favorite&&c.Group==5)&&newest.Favorite,"favorite clear preserves history, group and newest star");
            Menu(Command(ClipboardGroupCatalog.All,"group-clear"));Click(B("clear-category"));
            Check(clips.Count==1&&clips[0]==newest&&newest.Favorite,"global clear deletes only intended unstarred history entries");
            root.Child=null;
        }
        finally{folder.Delete(true);}
    }
    internal static void RunModel()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-clip-groups-");
        try
        {
            string file=Path.Combine(folder.FullName,"groups.json");
            var old=System.Text.Encoding.UTF8.GetBytes("[\"Project\",\"Archive\"]");File.WriteAllBytes(file,old);
            string previousBinary=Path.Combine(folder.FullName,"clipboard-groups.json"),metadata=Path.Combine(folder.FullName,"clipboard-group-metadata.json");
            File.WriteAllBytes(previousBinary,old);
            var interoperable=ClipboardGroupCatalog.LoadMigrated(previousBinary,metadata);
            Check(interoperable.Label(5)=="Project"&&!File.Exists(metadata),"new metadata file is not written until explicit edit");
            interoperable.Rename(5,"Migrated project");interoperable.SaveAsync().GetAwaiter().GetResult();
            Check(File.ReadAllBytes(previousBinary).SequenceEqual(old)&&ClipboardGroupCatalog.LoadMigrated(previousBinary,metadata).Label(5)=="Migrated project",
                "legacy string-array bytes retained for rollback, new stable metadata authoritative");
            File.WriteAllText(previousBinary,"[\"Old binary edit\"]");byte[] rollbackBytes=File.ReadAllBytes(previousBinary);
            var returned=ClipboardGroupCatalog.LoadMigrated(previousBinary,metadata);returned.SetColor(5,"#19D8DE");returned.SaveAsync().GetAwaiter().GetResult();
            Check(File.ReadAllBytes(previousBinary).SequenceEqual(rollbackBytes)&&ClipboardGroupCatalog.LoadMigrated(previousBinary,metadata).Label(5)=="Migrated project", "old binary changes cannot overwrite the new metadata file");
            var catalog=ClipboardGroupCatalog.Load(file);
            Check(catalog.Label(5)=="Project"&&catalog.Label(6)=="Archive"&&catalog.FilterIds.TakeLast(2).SequenceEqual(new[]{5,6})&&
                File.ReadAllBytes(file).SequenceEqual(old),"legacy names migrate in memory without changing file or IDs");
            var used=catalog.FilterIds.Select(group=>catalog.Color(group,true)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var proposed=ClipboardGroupCatalog.ColorChoices.First(color=>!used.Contains(color));int id=catalog.Add("New group",true);
            Check(id==7&&catalog.Color(id,true)==proposed&&catalog.Color(id,false)==proposed,"new group gets first free stable explicit color independent of theme");
            var saturated=ClipboardGroupCatalog.Memory();
            for(int i=0;i<ClipboardGroupCatalog.ColorChoices.Length;i++)
            {int group=saturated.Add("Group "+i,true);saturated.SetColor(group,ClipboardGroupCatalog.ColorChoices[i]);}
            int fallbackId=saturated.Add("Fallback",true);
            Check(saturated.Color(fallbackId,true)==ClipboardGroupCatalog.ColorChoices[fallbackId%ClipboardGroupCatalog.ColorChoices.Length],"exhausted palette uses stable deterministic fallback");
            catalog.Rename(ClipboardGroupCatalog.Code,"Commands");catalog.SetColor(ClipboardGroupCatalog.Code,"#189fff");
            catalog.Rename(5,"Renamed");
            Check(catalog.Label(5)=="Renamed"&&catalog.Label(ClipboardGroupCatalog.Code)=="Commands"&&catalog.Color(ClipboardGroupCatalog.Code,true)=="#189FFF",
                "custom and built-in aliases preserve stable IDs and custom color");
            var clip=new ClipBoardPage.Snippet("const value=42;",5,true);
            Check(ClipBoardPage.MatchesFilter(clip,5)&&ClipBoardPage.MatchesFilter(clip,ClipboardGroupCatalog.Code)&&clip.Favorite,
                "alias and color do not change automatic classifier or favorites");
            bool duplicate=false;try{catalog.Add("Renamed",true);}catch(InvalidOperationException){duplicate=true;}
            Check(duplicate,"duplicate group name rejected without creating metadata");
            bool malformedColor=false;try{catalog.SetColor(id,"#oops");}catch(ArgumentException){malformedColor=true;}
            Check(malformedColor&&catalog.Color(id,true)==proposed,"invalid color leaves prior choice intact");
            var save1=catalog.SaveAsync();catalog.Rename(id,"Newest");catalog.SetColor(id,"#FF63B0");var save2=catalog.SaveAsync();
            Task.WhenAll(save1,save2).GetAwaiter().GetResult();
            var loaded=ClipboardGroupCatalog.Load(file);
            Check(loaded.Label(id)=="Newest"&&loaded.Color(id,false)=="#FF63B0"&&loaded.Label(5)=="Renamed"&&loaded.Label(6)=="Archive"&&
                loaded.Label(ClipboardGroupCatalog.Code)=="Commands"&&Directory.GetFiles(folder.FullName,"*.tmp-*").Length==0,
                "ordered atomic writes persist latest alias/color and all migrated groups");
            bool changed=false;File.WriteAllText(file,"[\"External edit\"]");byte[] external=File.ReadAllBytes(file);
            try{loaded.Rename(5,"Local edit");loaded.SaveAsync().GetAwaiter().GetResult();}catch(IOException){changed=true;}
            Check(changed&&File.ReadAllBytes(file).SequenceEqual(external),"external data change blocks overwrite");
            foreach(string malformed in new[]{"{broken","null","{\"Version\":99,\"Groups\":[]}"})
            {
                File.WriteAllText(file,malformed);var bytes=File.ReadAllBytes(file);var blocked=ClipboardGroupCatalog.Load(file);blocked.Add("Session only",true);
                bool denied=false;try{blocked.SaveAsync().GetAwaiter().GetResult();}catch(IOException){denied=true;}
                Check(denied&&blocked.PersistenceBlocked&&File.ReadAllBytes(file).SequenceEqual(bytes),"malformed or unsupported metadata is never overwritten");
            }
        }
        finally{folder.Delete(true);}
    }
}
