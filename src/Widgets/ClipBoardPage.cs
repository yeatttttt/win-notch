using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using WinNotch.Integration;
using System.Threading;
using System.Windows.Controls;

namespace WinNotch.Widgets;

internal sealed partial class ClipBoardPage : DockPanel
{
    internal sealed record Snippet(string Text, int Group, bool Favorite, BitmapSource? Image = null, DateTimeOffset? CapturedAt=null)
    {
        public ClipKind Kind { get; } = ClipClassification.Identify(Text, Image != null);
        public DateTimeOffset? CapturedAt {get;set;}=CapturedAt;
        internal long CaptureRevision {get;set;}
        readonly ClipboardCloudRestriction cloudRestriction=new();
        internal bool CloudRestricted=>cloudRestriction.Blocked;
        internal void BlockCloud()=>cloudRestriction.Block();
        public int Bytes => Image == null ? 0 : Image.PixelWidth * Image.PixelHeight * 4;
    }
    const int Budget = 64 * 1024 * 1024;
    static readonly ControlTemplate PreviewTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Row" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="5"
              Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Stretch" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Row" Property="Background" Value="{DynamicResource LinearHover}"/>
            </Trigger>
            <Trigger Property="IsPressed" Value="True">
              <Setter TargetName="Row" Property="Background" Value="{DynamicResource LinearPressed}"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Row" Property="BorderBrush" Value="{DynamicResource LinearFocus}"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal static Snippet? FromImage(BitmapSource image)
    {
        int stride = image.PixelWidth * 4;
        if ((long)stride * image.PixelHeight > Budget) return null;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels,stride,0);
        string key = $"{image.PixelWidth}×{image.PixelHeight}:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels));
        var copy = BitmapSource.Create(image.PixelWidth,image.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);
        copy.Freeze();
        return new(key,0,false,copy);
    }
    readonly List<Snippet> clips;
    readonly StackPanel rows = new();
    readonly StackPanel filters = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock status = Oled.Text("", 12);
    readonly ClipboardGroupCatalog groups;
    readonly Dictionary<int,Button> groupTabs=new();
    readonly ScrollViewer categories;
    StackPanel? inlineEditor;
    TextBox? nameEditor;
    Button? hiddenTab;
    int? editedId;
    internal Task GroupSaveCompletion {get;private set;}=Task.CompletedTask;
    string? metadataError;
    Capsule? groupInputOwner;
    int openGroupMenus;
    internal const int Links=ClipboardGroupCatalog.Links,Colors=ClipboardGroupCatalog.Colors,PlainText=ClipboardGroupCatalog.PlainText;
    int group;
    readonly Button clearCategory = new() { Height = 22, FontSize = 11, Padding = new(7,0,7,0), Tag = "clear-category" };
    readonly Button cancelClear = new() { Height = 22, FontSize = 11, Padding = new(7,0,7,0), Tag = "cancel-clear",
        Margin = new(3,0,0,0), Visibility = Visibility.Collapsed };
    Dictionary<Snippet,long>? pendingClear;
    bool Captured(Snippet clip)=>pendingClear?.TryGetValue(clip,out long revision)==true&&revision==clip.CaptureRevision;

    internal static Snippet[] ClearCandidates(IEnumerable<Snippet> clips, int filter) =>
        filter == ClipboardGroupCatalog.Favorites ? clips.Where(c=>c.Favorite).ToArray() : clips.Where(c => !c.Favorite && MatchesFilter(c,filter)).ToArray();

    void RefreshClear()
    {
        var current = ClearCandidates(clips,group);
        if (pendingClear != null && !current.Any(Captured)){pendingClear = null;ReleaseGroupInput();}
        clearCategory.IsEnabled = current.Length > 0&&!SearchBlocksBulkClear;
        cancelClear.Visibility = pendingClear == null ? Visibility.Collapsed : Visibility.Visible;
        bool favorites=group==ClipboardGroupCatalog.Favorites;
        if (pendingClear != null)
        {
            int count = current.Count(Captured);
            clearCategory.Content=favorites?Ui.Pick($"Снять {count} ★",$"Unstar {count}"):Ui.Pick($"Удалить {count}",$"Delete {count}");
            status.Text=favorites?Ui.Pick("Снимутся только звёздочки. История сохранится.","Only removes stars. History stays."):Ui.Pick("Избранное останется.","Favorites stay.");
        }
        else clearCategory.Content=favorites?Ui.Pick("Очистить избранное","Clear favorites"):Ui.Pick("Очистить","Clear");
        if(parallel){clearCategory.Content="\uE74D";clearCategory.IsEnabled=pendingClear==null&&current.Length>0&&!SearchBlocksBulkClear&&!searchRetired;if(pendingClear!=null)status.Text="";}
        if(impulse)clearCategory.SetResourceReference(Control.ForegroundProperty,pendingClear!=null?"LinearError":"LinearText");
        clearCategory.ToolTip=favorites?Ui.Pick("Снять отметки избранного, не удаляя историю","Unstar favorites without deleting history"):
            Ui.Pick($"Очистить «{FilterLabel(group)}», кроме избранных",$"Clear {FilterLabel(group)}, except favorites");
        if(SearchBlocksBulkClear)clearCategory.ToolTip=Ui.Pick("Сначала очистите поиск","Clear the search before clearing history");
        System.Windows.Automation.AutomationProperties.SetName(clearCategory,(string)clearCategory.ToolTip);
        if(parallel)RefreshParallelConfirmation();
    }
    void BeginClear(int id)
    {
        // A search result is never permission to clear the underlying group.
        // Check before switching group, which would otherwise reset the query.
        if(parallel&&(SearchBlocksBulkClear||!SearchRouteCurrent))return;
        if(group!=id)SetGroup(id);
        if(SearchBlocksBulkClear)return;
        CancelGroupEdit();
        var candidates=ClearCandidates(clips,group);
        if(candidates.Length==0)return;
        pendingClear=new Dictionary<Snippet,long>(ReferenceEqualityComparer.Instance);foreach(var candidate in candidates)pendingClear[candidate]=candidate.CaptureRevision;if(parallel)AcquireGroupInput();Render();
        if(IsVisible&&!cancelClear.Focus())Dispatcher.BeginInvoke(()=>{if(ClearDialogOpen||!parallel&&pendingClear!=null)cancelClear.Focus();},DispatcherPriority.Input);
    }
    void ConfirmClear()
    {
        if(pendingClear==null)return;
        if(parallel&&(SearchBlocksBulkClear||!SearchRouteCurrent)){CancelClear();return;}
        if(group==ClipboardGroupCatalog.Favorites)
        {
            for(int i=0;i<clips.Count;i++)if(clips[i].Favorite&&Captured(clips[i]))clips[i]=clips[i] with{Favorite=false};
        }
        else clips.RemoveAll(c=>!c.Favorite&&MatchesFilter(c,group)&&Captured(c));
        pendingClear=null;Render();RestoreClearFocus();ReleaseGroupInput();
    }
    internal bool ClearDialogOpen=>parallel&&pendingClear!=null;
    internal void CancelClear(){if(pendingClear==null)return;pendingClear=null;Render();RestoreClearFocus();ReleaseGroupInput();}
    void RestoreClearFocus(){if(parallel&&IsVisible&&groupTabs.TryGetValue(group,out var tab))tab.Focus();}
    static readonly ResourceDictionary MenuStyles = new()
        { Source = new Uri("/WinNotch;component/Widgets/ClipboardMenu.xaml",UriKind.Relative) };
    string FilterLabel(int filter)=>groups.Label(filter);
    Brush GroupInk(int id)=>Oled.BrushFrom(groups.Color(id,impulse,parallel&&!impulse));
    int EffectiveCategory(Snippet clip)=>groups.Contains(PrimaryCategory(clip))?PrimaryCategory(clip):AutomaticCategory(clip);

    // Manual grouping remains independent of automatic type detection. The row marker
    // favors an explicit group, while the tooltip/accessible name exposes both identities.
    internal static int AutomaticCategory(Snippet clip) => clip.Kind switch
    {
        ClipKind.Code=>3, ClipKind.Link=>Links, ClipKind.Color=>Colors, ClipKind.Image=>4, _=>PlainText
    };
    internal static int PrimaryCategory(Snippet clip) => clip.Group>1?clip.Group:AutomaticCategory(clip);
    internal static Brush CategoryColor(int category,string label,bool impulse=false)=>Oled.BrushFrom(ClipboardGroupCatalog.DefaultColor(category,impulse));
    internal static bool MatchesFilter(Snippet clip, int filter) => filter switch
    {
        0 => true,
        1 => clip.Favorite,
        3 => clip.Group == 3 || clip.Kind == ClipKind.Code,
        4 => clip.Kind == ClipKind.Image,
        Links => clip.Kind == ClipKind.Link,
        Colors => clip.Kind == ClipKind.Color,
        PlainText => clip.Kind == ClipKind.Text,
        _ => clip.Group == filter
    };
    internal static ClipboardGroupCatalog LoadGroups()=>ClipboardGroupCatalog.LoadDefault();

    readonly bool automatic,impulse,parallel;
    bool detached;
    internal static bool Remember(List<Snippet> clips, string text) => Remember(clips, new Snippet(text,0,false));
    internal static bool Remember(List<Snippet> clips, Snippet incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.Text) || incoming.Text.Length > 32000) return false;
        var item = clips.Find(c => (c.Image == null) == (incoming.Image == null) && c.Text == incoming.Text);
        // Keep restrictive source policy even if a duplicate is later copied
        // without the marker, or the row was cloned to edit group/favorite.
        if(incoming.CloudRestricted)item?.BlockCloud();
        var next = new List<Snippet>(clips);
        if (item != null) next.Remove(item);
        while (next.Count >= 50 || next.Sum(c => c.Bytes) + incoming.Bytes > Budget)
        {
            int index = next.FindLastIndex(c => !c.Favorite && c.Group == 0 && (next.Count >= 50 || c.Image != null));
            if (index < 0) return false;
            next.RemoveAt(index);
        }
        clips.Clear();
        // Keep a recopy's original UI identity, group and favorite. A new
        // capture revision protects it from any earlier clear confirmation.
        var entry=item??incoming;entry.CapturedAt=DateTimeOffset.UtcNow;entry.CaptureRevision++;clips.Add(entry);
        clips.AddRange(next);
        return true;
    }

    // Old fixture construction remains isolated in-memory. The running app
    // passes the single catalog loaded from its authorized metadata location.
    internal ClipBoardPage(List<Snippet> storage,bool automatic,List<string> custom,bool impulse=false)
        :this(storage,automatic,ClipboardGroupCatalog.Memory(custom),impulse){}
    internal ClipBoardPage(List<Snippet> storage,bool automatic,ClipboardGroupCatalog catalog,bool impulse=false,bool parallel=false,ClipboardTemplateSession? templates=null)
    {
        clips = storage;
        groups=catalog;templateSession=templates??new();
        this.automatic = automatic;this.impulse=impulse;this.parallel=parallel;
        if(parallel){Parallel.ApplySystem(Resources);if(impulse)Oled.ApplyImpulse(Resources,true);System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);}
        Margin = new(0);
        var top = new DockPanel { Margin = new(0,0,0,parallel?2:4) };
        if(parallel){parallelHeader=top;var heading=Parallel.Text(Ui.Pick("Буфер","Clipboard"),14,Parallel.Ink,true);heading.Margin=new(0,0,8,0);heading.VerticalAlignment=VerticalAlignment.Center;SetDock(heading,Dock.Left);top.Children.Add(heading);}
        SetDock(top,Dock.Top);
        Children.Add(top);
        Button Action(string icon, string label)
        {
            var button = new Button { Content = icon, ToolTip = label, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14, Width = 25, Height = 25, Padding = new(0), Margin = new(3,0,0,0) };
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            return button;
        }
        var create = Action("\uE710",Ui.Pick("Новая группа","New group"));create.Tag="new-group";
        var add = Action("\uE77F",Ui.Pick("Добавить из буфера","Add from clipboard"));
        foreach (var b in new[] { add,create }) { SetDock(b,Dock.Right); top.Children.Add(b);if(parallel)b.SetResourceReference(StyleProperty,"LinearNav"); }
        if(parallel){clearCategory.SetResourceReference(StyleProperty,"LinearNav");clearCategory.Width=24;clearCategory.Height=24;clearCategory.Padding=new(0);clearCategory.FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets");clearCategory.FontSize=13;SetDock(clearCategory,Dock.Right);top.Children.Add(clearCategory);}
        if(parallel)AddSearchAction(top);
        categories = Oled.Scroll(filters);
        categories.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        categories.HorizontalScrollBarVisibility = parallel?ScrollBarVisibility.Hidden:ScrollBarVisibility.Auto;
        if(parallel)AddParallelGroupOverflow(top);
        categories.PreviewMouseWheel += (_,e) =>
        {
            if (categories.ScrollableWidth <= 0) return;
            categories.ScrollToHorizontalOffset(categories.HorizontalOffset - Math.Sign(e.Delta) * 55);
            e.Handled = true;
        };
        top.Children.Add(categories);if(parallel)BuildSearchLane();
        create.Click+=(_,_)=>{if(inlineEditor!=null&&editedId==null)CancelGroupEdit(true);else BeginGroupEdit(null);};
        Loaded+=(_,_)=>{detached=false;if(searchRetired)EnterSearchSurface();else Render();};
        Unloaded+=(_,_)=>
        {
            // The transfer page is cached after leaving its section. Drop
            // old row/menu closures and full bitmap references, not history.
            detached=true;RetireSearchSurface();
            foreach(var row in rows.Children.OfType<FrameworkElement>())CloseDetachedRowMenus(row);
            rows.Children.Clear();
            CancelClear();
            foreach(var tab in groupTabs.Values)if(tab.ContextMenu?.IsOpen==true)tab.ContextMenu.IsOpen=false;
            CancelGroupEdit();openGroupMenus=0;ReleaseGroupInput();
        };
        foreach(int id in parallel?groups.FilterIds.OrderBy(id=>id switch{0=>0,1=>1,2=>2,3=>3,_=>4}).ToArray():groups.FilterIds)AddFilter(id);
        SetGroup(ClipboardGroupCatalog.All);
        status.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        var footer = new DockPanel { LastChildFill = true, Margin = new(0,4,0,0) };
        clearCategory.Click+=(_,_)=>{if(pendingClear==null)BeginClear(group);else if(!parallel)ConfirmClear();};
        cancelClear.Content = Ui.Pick("Отмена","Cancel");
        cancelClear.Click += (_,_) => CancelClear();
        status.FontSize = 11;
        status.VerticalAlignment = VerticalAlignment.Center;
        if(!parallel){SetDock(cancelClear,Dock.Right); footer.Children.Add(cancelClear);SetDock(clearCategory,Dock.Right); footer.Children.Add(clearCategory);}
        footer.Children.Add(status);
        SetDock(footer,Dock.Bottom); Children.Add(footer);
        if(parallel){BuildParallelBody(footer);BuildTemplateSurface(footer);}else Children.Add(Oled.Scroll(rows));
        add.Click += async (_,_) =>
        {
            add.IsEnabled = false;
            int destination = group;
            try
            {
                var clip = await OnSta(ClipListener.Read);
                if (clip == null || !Remember(clips,clip))
                {
                    status.Text = Ui.Pick("Нужен доступный текст или изображение до 64 МБ.","Copy available text or an image up to 64 MB.");
                    return;
                }
                if (destination == 1) clips[0] = clips[0] with { Favorite = true };
                if (!MatchesFilter(clips[0],group)) SetGroup(0);
                Render();
            }
            catch { status.Text = Ui.Pick("Буфер недоступен.", "Clipboard unavailable."); }
            finally { add.IsEnabled = true; }
        };
        Render();
    }

    void SetGroup(int id)
    {
        if(!groups.Contains(id))return;
        if(group!=id)CloseSearch(render:false);
        CancelGroupEdit();CancelClear();group=id;RefreshSelection();Render();
        if(groupTabs.TryGetValue(id,out var tab))tab.BringIntoView();
    }
    void RefreshSelection()
    {
        foreach(var (id,tab) in groupTabs)
        {
            bool selected=id==group;
            if(parallel){ApplyParallelFilterState(tab,selected);}
            else if(impulse)
            {
                tab.SetResourceReference(Control.ForegroundProperty,selected?"LinearText":"LinearMuted");
                if(selected)tab.SetResourceReference(Control.BackgroundProperty,"LinearPressed");else tab.Background=Brushes.Transparent;
            }
            else
            {
                tab.Foreground=GroupInk(id);tab.SetResourceReference(Control.BackgroundProperty,selected?"LinearPressed":"LinearSurface");
            }
            System.Windows.Automation.AutomationProperties.SetItemStatus(tab,selected?Ui.Pick("Выбрано","Selected"):"");
        }
    }
    void AddFilter(int id)
    {
        var tab=new Button{Tag=id,Height=24,Padding=new(4,0,4,0),Margin=new(0,0,2,0),MaxWidth=125,FontSize=11};
        if(impulse)tab.BorderThickness=new(0);if(parallel){tab.Height=24;tab.Template=ParallelFilterTemplate;tab.BorderThickness=new(0);tab.FontFamily=Parallel.Font;tab.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");}
        tab.Click+=(_,_)=>SetGroup(id);groupTabs.Add(id,tab);filters.Children.Add(tab);UpdateTab(id);
    }
    void UpdateTab(int id)
    {
        var tab=groupTabs[id];string label=FilterLabel(id);
        tab.ToolTip=label;System.Windows.Automation.AutomationProperties.SetName(tab,label);
        if(id==ClipboardGroupCatalog.All)tab.Content=label;
        else
        {
            var face=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            FrameworkElement marker=id==ClipboardGroupCatalog.Favorites?new TextBlock{Text="★",FontSize=10,Foreground=GroupInk(id),VerticalAlignment=VerticalAlignment.Center,Tag="favorite-group-marker"}:
                new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=GroupInk(id),VerticalAlignment=VerticalAlignment.Center,Tag="filter-category-marker"};
            marker.Margin=new(0,0,4,0);marker.Cursor=Cursors.Hand;marker.ToolTip=Ui.Pick("Изменить цвет группы","Change group color");
            System.Windows.Automation.AutomationProperties.SetName(marker,(string)marker.ToolTip);
            // Commit the dot action on release (not on press). Capturing only this
            // marker prevents the containing filter button from also selecting a tab.
            marker.PreviewMouseLeftButtonDown+=(_,e)=>{e.Handled=true;marker.CaptureMouse();};
            marker.PreviewMouseLeftButtonUp+=(_,e)=>
            {
                if(!marker.IsMouseCaptured)return;
                bool inside=marker.IsMouseOver;marker.ReleaseMouseCapture();e.Handled=true;
                if(inside)OpenColorPicker(id,tab);
            };
            face.Children.Add(marker);
            face.Children.Add(new TextBlock{Text=label,MaxWidth=96,TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center});
            tab.Content=face;
        }
        tab.ContextMenu=GroupMenu(id,tab);RefreshSelection();
    }
    void BeginGroupEdit(int? id)
    {
        if(id is int chosen&&!groups.CanEdit(chosen))return;
        CancelGroupEdit();pendingClear=null;editedId=id;
        var editor=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,2,0),Tag="inline-group-editor"};
        var name=new TextBox{Tag="group-name-editor",MaxLength=28,Width=114,Height=24,MinHeight=0,Padding=new(5,1,5,1),FontSize=12,
            Text=id is int existing?FilterLabel(existing):""};
        System.Windows.Automation.AutomationProperties.SetName(name,Ui.Pick("Название группы","Group name"));
        editor.Children.Add(name);nameEditor=name;inlineEditor=editor;
        Button Cmd(string glyph,string label,string tag,Action action)
        {
            var button=new Button{Content=glyph,ToolTip=label,Tag=tag,Width=24,Height=24,Padding=new(0),Margin=new(2,0,0,0)};
            button.SetResourceReference(StyleProperty,"LinearNav");System.Windows.Automation.AutomationProperties.SetName(button,label);
            button.Click+=(_,_)=>action();return button;
        }
        editor.Children.Add(Cmd("✓",id==null?Ui.Pick("Создать группу","Create group"):Ui.Pick("Сохранить имя","Save name"),"commit-group",CommitGroupEdit));
        editor.Children.Add(Cmd("×",Ui.Pick("Отмена","Cancel"),"cancel-group-edit",()=>CancelGroupEdit(true)));
        if(id is int rename)
        {
            hiddenTab=groupTabs[rename];int position=filters.Children.IndexOf(hiddenTab);hiddenTab.Visibility=Visibility.Collapsed;
            filters.Children.Insert(position,editor);
        }
        else filters.Children.Add(editor);
        name.PreviewKeyDown+=(_,e)=>
        {if(e.Key==Key.Enter){e.Handled=true;CommitGroupEdit();}else if(e.Key==Key.Escape){e.Handled=true;CancelGroupEdit(true);}};
        AcquireGroupInput();
        editor.BringIntoView();name.Focus();name.SelectAll();
        Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(nameEditor,name)){name.BringIntoView();name.Focus();}},DispatcherPriority.Input);
    }
    void CancelGroupEdit(bool focus=false)
    {
        if(inlineEditor==null)return;
        filters.Children.Remove(inlineEditor);inlineEditor=null;nameEditor=null;editedId=null;
        var tab=hiddenTab;hiddenTab=null;if(tab!=null){tab.Visibility=Visibility.Visible;if(focus)tab.Focus();}
        ReleaseGroupInput();
    }
    void AcquireGroupInput()
    {
        if(groupInputOwner==null&&Window.GetWindow(this) is Capsule {IsVisible:true,IsActive:false} owner)
        {groupInputOwner=owner;Windowing.Host.Input(owner,true,this);}
    }
    void ReleaseGroupInput()
    {
        if(inlineEditor!=null||openGroupMenus>0||ClearDialogOpen)return;
        var owner=groupInputOwner;groupInputOwner=null;
        if(owner is {IsVisible:true,PageOpen:false})Windowing.Host.Input(owner,false,this);
    }
    void CommitGroupEdit()
    {
        if(nameEditor==null)return;
        string name=nameEditor.Text;int? id=editedId;
        bool changed;
        try
        {
            if(id is int existing){changed=groups.Rename(existing,name);CancelGroupEdit();UpdateTab(existing);Render();}
            else
            {
                int created=groups.Add(name,impulse,parallel&&!impulse);changed=true;CancelGroupEdit();AddFilter(created);SetGroup(created);groupTabs[created].BringIntoView();
            }
        }
        catch(InvalidOperationException){status.Text=Ui.Pick("Группа уже существует","Group already exists");return;}
        catch(ArgumentException){status.Text=Ui.Pick("Введите название до 28 символов","Enter a name up to 28 characters");return;}
        catch(OverflowException){status.Text=Ui.Pick("Невозможно создать ещё одну группу","Cannot create another group");return;}
        if(changed)PersistMetadata();
    }
    void ApplyGroupColor(int id,string? color)
    {
        if(!groups.SetColor(id,color))return;UpdateTab(id);Render();PersistMetadata();
    }
    void PersistMetadata()
    {
        var save=groups.SaveAsync();GroupSaveCompletion=save;
        async void Report()
        {
            try{await save;if(ReferenceEquals(GroupSaveCompletion,save)&&metadataError!=null){metadataError=null;Render();}}
            catch{if(ReferenceEquals(GroupSaveCompletion,save)){metadataError=Ui.Pick("Изменения только до выхода: существующие данные не перезаписаны.","Changes until exit only; existing data preserved.");status.Text=metadataError;}}
        }
        Report();
    }
    ContextMenu StyledGroupMenu(bool trackGroupInput=false)
    {
        var menu=new ContextMenu{Style=(Style)MenuStyles["ClipboardMenu"]};
        foreach(var (key,hex) in parallel?new[]{("ClipMenuSurface","#121212"),("ClipMenuInk","#F5F5F7"),("ClipMenuBorder","#242424"),("ClipMenuHighlight","#242424"),("ClipMenuMuted","#929298")}:impulse?new[]{("ClipMenuSurface","#15151A"),("ClipMenuInk","#FFFFFF"),("ClipMenuBorder","#2B2C32"),("ClipMenuHighlight","#1B1B22"),("ClipMenuMuted","#B9BEC8")}:
            new[]{("ClipMenuSurface","#17171A"),("ClipMenuInk","#F2F2F3"),("ClipMenuBorder","#343437"),("ClipMenuHighlight","#2A2A30"),("ClipMenuMuted","#ABACB4")})menu.Resources[key]=Oled.BrushFrom(hex);
        if(trackGroupInput)
        {
            bool opened=false;
            menu.Opened+=(_,_)=>{if(!opened){opened=true;openGroupMenus++;AcquireGroupInput();}};
            menu.Closed+=(_,_)=>{if(opened){opened=false;openGroupMenus=Math.Max(0,openGroupMenus-1);ReleaseGroupInput();}};
        }
        return menu;
    }
    MenuItem GroupCommand(string label,string tag,Action? action=null)
    {
        var item=new MenuItem{Header=label,Tag=tag,Style=(Style)MenuStyles["ClipboardMenuItem"]};
        System.Windows.Automation.AutomationProperties.SetName(item,label);
        long epoch=searchMenuEpoch;
        if(action!=null)item.Click+=(_,e)=>{e.Handled=true;if(CurrentSearchMenu(epoch))action();};return item;
    }
    IEnumerable<MenuItem> ColorCommands(int id)
    {
        var reset=GroupCommand(Ui.Pick("Цвет по умолчанию","Default color"),"group-color-default",()=>ApplyGroupColor(id,null));
        reset.IsCheckable=true;reset.IsChecked=groups.CustomColor(id)==null;yield return reset;
        foreach(string hex in (parallel&&!impulse?ClipboardGroupCatalog.ParallelColorChoices:ClipboardGroupCatalog.ColorChoices).Append(groups.Color(id,impulse,parallel)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var choice=GroupCommand(hex,"group-color-"+hex,()=>ApplyGroupColor(id,hex));choice.IsCheckable=true;
            choice.IsChecked=string.Equals(groups.CustomColor(id),hex,StringComparison.OrdinalIgnoreCase);
            var face=new StackPanel{Orientation=Orientation.Horizontal};
            face.Children.Add(new Border{Width=12,Height=12,CornerRadius=new(2),Background=Oled.BrushFrom(hex),Margin=new(0,0,8,0),VerticalAlignment=VerticalAlignment.Center});
            face.Children.Add(new TextBlock{Text=hex,VerticalAlignment=VerticalAlignment.Center});choice.Header=face;yield return choice;
        }
    }
    ContextMenu GroupMenu(int id,Button tab)
    {
        var menu=StyledGroupMenu(trackGroupInput:true);long builtEpoch=-1;MenuItem? clear=null;
        void Populate()
        {
            builtEpoch=searchMenuEpoch;menu.Items.Clear();
            if(groups.CanEdit(id))
            {
                menu.Items.Add(GroupCommand(Ui.Pick("Переименовать","Rename"),"group-rename",()=>BeginGroupEdit(id)));
                var colors=GroupCommand(Ui.Pick("Изменить цвет","Change color"),"group-color");
                foreach(var item in ColorCommands(id))colors.Items.Add(item);menu.Items.Add(colors);
            }
            string caption=id==ClipboardGroupCatalog.Favorites?Ui.Pick("Очистить избранное","Clear favorites"):
                id==ClipboardGroupCatalog.All?Ui.Pick("Очистить историю","Clear history"):Ui.Pick("Очистить группу","Clear group");
            clear=GroupCommand(caption,"group-clear",()=>BeginClear(id));
            clear.IsEnabled=!SearchBlocksBulkClear&&ClearCandidates(clips,id).Length>0;menu.Items.Add(clear);
        }
        Populate();
        menu.Opened+=(_,_) =>
        {
            // New explicit opening recreates only this menu after a text
            // edit; old MenuItem callbacks keep their retired epoch.
            if(parallel&&builtEpoch!=searchMenuEpoch&&ReferenceEquals(tab.ContextMenu,menu)&&SearchRouteCurrent)Populate();
            if(clear!=null)clear.IsEnabled=CurrentSearchMenu(builtEpoch)&&!SearchBlocksBulkClear&&ClearCandidates(clips,id).Length>0;
        };
        return menu;
    }

    void OpenColorPicker(int id,Button tab)
    {
        if(!groups.CanEdit(id))return;
        var picker=StyledGroupMenu(trackGroupInput:true);picker.PlacementTarget=tab;picker.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
        foreach(var item in ColorCommands(id))picker.Items.Add(item);
        picker.Closed+=(_,_)=>{if(ReferenceEquals(tab.ContextMenu,picker))tab.ContextMenu=GroupMenu(id,tab);};
        tab.ContextMenu=picker;picker.IsOpen=true;
    }

    internal static Task<T> OnSta<T>(Func<T> operation)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(operation()); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static void CloseDetachedRowMenus(DependencyObject node)
    {
        if(node is FrameworkElement {ContextMenu:{} menu})
        {
            if(menu.IsOpen)menu.IsOpen=false;
            menu.PlacementTarget=null;
        }
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().ToArray())
            CloseDetachedRowMenus(child);
    }
    internal void Render()
    {
        searchRowEpoch++;foreach(var old in rows.Children.OfType<FrameworkElement>())CloseDetachedRowMenus(old);rows.Children.Clear();
        status.Text = metadataError??(automatic ? Ui.Pick("Автосбор · до выхода", "Auto capture · until exit") : Ui.Pick("Только до выхода из WinNotch", "Kept until you quit WinNotch"));
        RefreshClear();
        // An asynchronous metadata/capture continuation may arrive after
        // Unloaded. Keep state, but do not rebuild hidden payload rows.
        if(TemplateOpen){UpdateTemplateFooter();return;}
        if(detached||parallel&&searchRetired)return;
        var projection=CurrentProjection();
        if(projection!=null&&metadataError==null)status.Text=projection.Status is ClipboardSearchStatus.Results or ClipboardSearchStatus.NoMatches?SearchStatus(projection):"";
        var visible=projection?.Rows??clips.Where(c=>MatchesFilter(c,group)).Select(c=>new ClipboardSearchMatch(c,-1)).ToArray();
        long epoch=searchRowEpoch;
        foreach(var match in visible)
        {
            var clip=match.Item;long captureRevision=clip.CaptureRevision;
            bool Current()=>CurrentSearchRow(clip,epoch,captureRevision);
            var row = new DockPanel { Margin = parallel?new(0):new(0,1,0,1), MinHeight = parallel?26:28 };
            var remove = new Button { Content = "×", ToolTip = Ui.Pick("Удалить", "Remove") };
            remove.Click += (_,_) => { if(!Current())return;RemoveRow(clip); Render(); };
            StyleRowAction(remove);
            SetDock(remove, Dock.Right);
            if(!parallel)row.Children.Add(remove);
            var star = new Button { Content = clip.Favorite ? "★" : "☆", ToolTip = FilterLabel(ClipboardGroupCatalog.Favorites), Margin = new(4,0,4,0) };
            star.Click += (_,_) =>
            {
                if(!Current())return;
                int index = RowIndex(clip);
                if (index >= 0) clips[index] = clip with { Favorite = !clip.Favorite };
                Render();
            };
            StyleRowAction(star);
            if(clip.Favorite)star.Foreground=GroupInk(ClipboardGroupCatalog.Favorites);
            SetDock(star, Dock.Right);
            if(!parallel)row.Children.Add(star);
            var groupAction = new Button { Content = "\uE8B7", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13, Tag = "group-action", ToolTip = clip.Group > 0 && groups.Contains(clip.Group)
                    ? Ui.Pick("Группа: ","Group: ") + FilterLabel(clip.Group) : Ui.Pick("Назначить группу","Assign group") };
            StyleRowAction(groupAction);
            if (clip.Group > 0&&!impulse) groupAction.SetResourceReference(Control.ForegroundProperty,"Accent");
            groupAction.ContextMenu = BuildMenu(clip,groupsOnly:true,current:Current);
            groupAction.Click += (_,_) =>
            {
                if(!Current())return;
                groupAction.ContextMenu.PlacementTarget = groupAction;
                groupAction.ContextMenu.IsOpen = true;
            };
            SetDock(groupAction,Dock.Right);
            if(!parallel)row.Children.Add(groupAction);
            FrameworkElement preview=match.MatchIndex>=0?Oled.Text(ClipboardTextSearch.Preview(match),12):Preview(clip);
            if(match.MatchIndex>=0&&preview is TextBlock excerpt){excerpt.TextTrimming=TextTrimming.CharacterEllipsis;excerpt.TextWrapping=TextWrapping.NoWrap;if(clip.Kind==ClipKind.Code)excerpt.FontFamily=new("Cascadia Mono, Consolas");}
            int categoryId=EffectiveCategory(clip);string category=FilterLabel(categoryId);
            if(categoryId!=AutomaticCategory(clip)) category+=" · "+FilterLabel(AutomaticCategory(clip));
            if(group==0&&!parallel)
            {
                var marked=new DockPanel();
                var ink=GroupInk(categoryId);
                FrameworkElement marker=impulse?new Border{Width=3,Height=15,CornerRadius=new(1.5),Background=ink,
                    VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0),ToolTip=category,Tag="category-marker"}:
                    new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=ink,VerticalAlignment=VerticalAlignment.Center,
                    Margin=new(0,0,6,0),ToolTip=category,Tag="category-marker"};
                System.Windows.Automation.AutomationProperties.SetName(marker,category);
                SetDock(marker,Dock.Left);marked.Children.Add(marker);marked.Children.Add(preview);preview=marked;
            }
            var copy = new Button { Tag = "clip-row", Content = preview, Template = PreviewTemplate, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new(5,2,3,2), ToolTip = Ui.Pick("Копировать", "Copy") };
            copy.ToolTip=copy.ToolTip+" · "+category;
            System.Windows.Automation.AutomationProperties.SetName(copy,(string)copy.ToolTip);
            copy.Background = Brushes.Transparent;
            copy.BorderThickness = new(0);
            copy.Click += (_,_) => {if(Current())LastCopyCompletion=Copy(clip,epoch);};
            row.ContextMenu = copy.ContextMenu = BuildMenu(clip,current:Current);
            if(parallel)BuildParallelRow(row,copy,remove,star,groupAction,clip,categoryId,category);else row.Children.Add(copy);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0)
        {
            var emptyText = projection!=null?(projection.Status==ClipboardSearchStatus.NoMatches?Ui.Pick("Нет совпадений по тексту","No matching text"):SearchStatus(projection)):group != 0 ? Ui.Pick("В этой категории пока пусто.", "No items in this category yet.") :
                automatic ? Ui.Pick("Скопированные элементы появятся здесь.", "Copied items appear here automatically.") :
                Ui.Pick("Добавьте элемент из буфера кнопкой справа.", "Use the button on the right to add a clipboard item.");
            var empty = Oled.Text(emptyText,13);
            empty.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            empty.Margin = new(5,16,8,10);
            rows.Children.Add(empty);
        }
    }

    int RowIndex(Snippet clip)=>parallel?clips.FindIndex(c=>ReferenceEquals(c,clip)):clips.IndexOf(clip);
    void RemoveRow(Snippet clip){int index=RowIndex(clip);if(index>=0)clips.RemoveAt(index);}

    static void StyleRowAction(Button button)
    {
        button.SetResourceReference(StyleProperty,"LinearNav");
        button.Width = 26;
        button.Height = 26;
        button.Margin = new(0);
        System.Windows.Automation.AutomationProperties.SetName(button,(string)button.ToolTip);
    }

    async Task Copy(Snippet clip,long epoch)
    {
        try
        {
            var writer=ClipboardPublisherFixture??(data=>Clipboard.SetDataObject(data,true));
            string message=await OnSta(() =>
            {
                ClipboardHistoryPublication.Copy(clip,writer);
                return Ui.Pick("Скопировано","Copied");
            });
            if(epoch==searchRowEpoch&&!detached&&!searchRetired)status.Text=message;
        }
        catch { if(epoch==searchRowEpoch&&!detached&&!searchRetired)status.Text = Ui.Pick("Буфер недоступен.", "Clipboard unavailable."); }
    }

    ContextMenu BuildMenu(Snippet clip, bool groupsOnly = false,Func<bool>? current=null)
    {
        var menu = StyledGroupMenu();
        MenuItem Entry(string label, Action? action = null)
        {
            var item = new MenuItem { Header = label, Style = (Style)MenuStyles["ClipboardMenuItem"] };
            if (action != null) item.Click += (_,e) => { e.Handled = true; if(current?.Invoke()!=false)action(); };
            return item;
        }
        void Update(Func<Snippet,Snippet> change)
        {
            int index = RowIndex(clip);
            if (index < 0) return;
            clips[index] = change(clip);
            Render();
        }
        menu.Opened += (_,_) =>
        {
            if (menu.Items.Count > 0||current?.Invoke()==false) return;
            void CopyItem() => LastCopyCompletion=Copy(clip,searchRowEpoch);
            if (!groupsOnly)
            {
            menu.Items.Add(Entry(Ui.Pick("Копировать","Copy"), CopyItem));
            menu.Items.Add(Entry(clip.Favorite ? Ui.Pick("Убрать из избранного","Remove from favorites") :
                Ui.Pick("В избранное","Add to favorites"), () => Update(c => c with { Favorite = !c.Favorite })));
            }
            var assignments = Entry(Ui.Pick("Назначить группу","Assign group"));
            foreach(int g in groups.AssignableIds)
            {
                int destination = g;
                var choice = Entry(g == 0 ? Ui.Pick("Автоматически (без группы)","Automatic (no group)") : FilterLabel(g),
                    () => Update(c => c with { Group = destination }));
                choice.IsCheckable = true;
                choice.IsChecked = g == clip.Group;
                if (groupsOnly) menu.Items.Add(choice);
                else assignments.Items.Add(choice);
            }
            if (groupsOnly) return;
            menu.Items.Add(assignments);
            menu.Items.Add(Entry(Ui.Pick("Удалить","Remove"), () => { RemoveRow(clip); Render(); }));
        };
        return menu;
    }

    internal static FrameworkElement Preview(Snippet clip)
    {
        if (clip.Image is { } bitmap)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new Image { Source = bitmap, Width = 37, Height = 24, Stretch = Stretch.Uniform,
                Margin = new(0,0,7,0) });
            var dimensions = Oled.Text($"{bitmap.PixelWidth}×{bitmap.PixelHeight}",11);
            dimensions.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            panel.Children.Add(dimensions);
            return panel;
        }
        string raw = clip.Text.Trim();
        string first = raw[..Math.Min(120,raw.Length)].ReplaceLineEndings(" ");
        var text = Oled.Text(first,12);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextWrapping = TextWrapping.NoWrap;
        if (clip.Kind == ClipKind.Link && ClipClassification.Link(raw) is { } url)
        {
            text.Text = "";
            text.Inlines.Add(new System.Windows.Documents.Run(url.Host) { FontWeight = FontWeights.SemiBold });
            var detail = new System.Windows.Documents.Run(url.PathAndQuery == "/" && url.Fragment.Length == 0 ? "" : url.PathAndQuery + url.Fragment);
            detail.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"LinearMuted");
            text.Inlines.Add(detail);
        }
        else if (clip.Kind == ClipKind.Color)
        {
            var color = (Color)ColorConverter.ConvertFromString(raw);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var swatch = new Border { Width = 12, Height = 12, Margin = new(0,0,7,0), CornerRadius = new(2),
                Background = new SolidColorBrush(color), BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center };
            swatch.SetResourceReference(Border.BorderBrushProperty,"LinearBorder");
            row.Children.Add(swatch);
            row.Children.Add(text);
            return row;
        }
        else if (clip.Group == 3 || clip.Kind == ClipKind.Code)
            text.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        return text;
    }
}
