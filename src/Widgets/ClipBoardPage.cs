using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using WinNotch.Integration;
using System.Threading;
using System.Windows.Controls;

namespace WinNotch.Widgets;

internal sealed class ClipBoardPage : DockPanel
{
    internal sealed record Snippet(string Text, int Group, bool Favorite, BitmapSource? Image = null)
    {
        public ClipKind Kind { get; } = ClipClassification.Identify(Text, Image != null);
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
    readonly List<string> labels = [Ui.Pick("Все","All"), Ui.Pick("Избранное","Favorites"), Ui.Pick("Работа","Work"), Ui.Pick("Код","Code"), Ui.Pick("Картинки","Images")];
    internal const int Links = -1, Colors = -2, PlainText = -3;
    int group;
    readonly Button clearCategory = new() { Height = 22, FontSize = 11, Padding = new(7,0,7,0), Tag = "clear-category" };
    readonly Button cancelClear = new() { Height = 22, FontSize = 11, Padding = new(7,0,7,0), Tag = "cancel-clear",
        Margin = new(3,0,0,0), Visibility = Visibility.Collapsed };
    HashSet<Snippet>? pendingClear;

    internal static Snippet[] ClearCandidates(IEnumerable<Snippet> clips, int filter) =>
        filter == 1 ? [] : clips.Where(c => !c.Favorite && MatchesFilter(c,filter)).ToArray();

    void RefreshClear()
    {
        var current = ClearCandidates(clips,group);
        if (pendingClear != null && !current.Any(pendingClear.Contains)) pendingClear = null;
        clearCategory.IsEnabled = current.Length > 0;
        cancelClear.Visibility = pendingClear == null ? Visibility.Collapsed : Visibility.Visible;
        if (pendingClear != null)
        {
            int count = current.Count(pendingClear.Contains);
            clearCategory.Content = Ui.Pick($"Удалить {count}",$"Delete {count}");
            status.Text = Ui.Pick("Избранное останется.","Favorites stay.");
        }
        else clearCategory.Content = Ui.Pick("Очистить","Clear");
        if(impulse)clearCategory.SetResourceReference(Control.ForegroundProperty,pendingClear!=null?"LinearError":"LinearText");
        clearCategory.ToolTip = Ui.Pick($"Очистить «{FilterLabel(group)}», кроме избранного",
            $"Clear {FilterLabel(group)}, except favorites");
        System.Windows.Automation.AutomationProperties.SetName(clearCategory,(string)clearCategory.ToolTip);
    }
    static readonly ResourceDictionary MenuStyles = new()
        { Source = new Uri("/WinNotch;component/Widgets/ClipboardMenu.xaml",UriKind.Relative) };
    string FilterLabel(int filter) => filter switch
    {
        Links => Ui.Pick("Ссылки","Links"),
        Colors => Ui.Pick("Цвета","Colors"),
        PlainText => Ui.Pick("Текст","Text"),
        _ => labels[filter]
    };

    // Manual grouping remains independent of automatic type detection. The row marker
    // favors an explicit group, while the tooltip/accessible name exposes both identities.
    internal static int AutomaticCategory(Snippet clip) => clip.Kind switch
    {
        ClipKind.Code=>3, ClipKind.Link=>Links, ClipKind.Color=>Colors, ClipKind.Image=>4, _=>PlainText
    };
    internal static int PrimaryCategory(Snippet clip) => clip.Group>1?clip.Group:AutomaticCategory(clip);
    internal static Brush CategoryColor(int category, string label,bool impulse=false)
    {
        var slot=(int)(label.ToUpperInvariant().Aggregate(0u,(h,c)=>unchecked(h*31+c))%5);
        string color=impulse?category switch
        {
            0=>"#FFFFFF",1=>"#FFB32A",2=>"#FFB32A",3=>"#AC60FF",4=>"#19D8DE",
            Links=>"#189FFF",Colors=>"#FF63B0",PlainText=>"#B9BEC8",
            _=>new[]{"#FF63B0","#19D8DE","#FFB32A","#AC60FF","#3BDF72"}[slot]
        }:category switch
        {
            0=>"#B9BBC1",1=>"#F6D17B",2=>"#E4C16C",3=>"#C5ADFF",4=>"#82D6B0",
            Links=>"#85C6FF",Colors=>"#F4A8A0",PlainText=>"#ADB2BE",
            _=>new[]{"#E7A8CF","#8DD7DB","#F5B189","#B9C9F0","#A8D69B"}[slot]
        };
        return Oled.BrushFrom(color);
    }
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
    static string GroupsPath => System.IO.Path.Combine(Voice.ObsidianNotes.DataFolder,"clipboard-groups.json");
    internal static string[] LoadGroups()
    {
        try
        {
            var names = System.Text.Json.JsonSerializer.Deserialize<string[]>(System.IO.File.ReadAllText(GroupsPath)) ?? [];
            return names.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        catch { return []; }
    }
    static void SaveGroups(string[] names)
    {
        System.IO.Directory.CreateDirectory(Voice.ObsidianNotes.DataFolder);
        System.IO.File.WriteAllText(GroupsPath + ".tmp",System.Text.Json.JsonSerializer.Serialize(names));
        System.IO.File.Move(GroupsPath + ".tmp",GroupsPath,true);
    }

    readonly bool automatic,impulse;
    internal static bool Remember(List<Snippet> clips, string text) => Remember(clips, new Snippet(text,0,false));
    internal static bool Remember(List<Snippet> clips, Snippet incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.Text) || incoming.Text.Length > 32000) return false;
        var item = clips.Find(c => (c.Image == null) == (incoming.Image == null) && c.Text == incoming.Text);
        var next = new List<Snippet>(clips);
        if (item != null) next.Remove(item);
        while (next.Count >= 50 || next.Sum(c => c.Bytes) + incoming.Bytes > Budget)
        {
            int index = next.FindLastIndex(c => !c.Favorite && c.Group == 0 && (next.Count >= 50 || c.Image != null));
            if (index < 0) return false;
            next.RemoveAt(index);
        }
        clips.Clear();
        clips.Add(item ?? incoming);
        clips.AddRange(next);
        return true;
    }

    internal ClipBoardPage(List<Snippet> storage, bool automatic, List<string> custom,bool impulse=false)
    {
        clips = storage;
        this.automatic = automatic;this.impulse=impulse;
        labels.AddRange(custom);
        Margin = new(0);
        var top = new DockPanel { Margin = new(0,0,0,4) };
        SetDock(top,Dock.Top);
        Children.Add(top);
        Button Action(string icon, string label)
        {
            var button = new Button { Content = icon, ToolTip = label, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14, Width = 25, Height = 25, Padding = new(0), Margin = new(3,0,0,0) };
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            return button;
        }
        var create = Action("\uE710",Ui.Pick("Новая группа","New group"));
        var add = Action("\uE77F",Ui.Pick("Добавить из буфера","Add from clipboard"));
        foreach (var b in new[] { add,create }) { SetDock(b,Dock.Right); top.Children.Add(b); }
        var categories = Oled.Scroll(filters);
        categories.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        categories.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        categories.PreviewMouseWheel += (_,e) =>
        {
            if (categories.ScrollableWidth <= 0) return;
            categories.ScrollToHorizontalOffset(categories.HorizontalOffset - Math.Sign(e.Delta) * 55);
            e.Handled = true;
        };
        top.Children.Add(categories);
        void SetGroup(int index)
        {
            pendingClear = null;
            group = index;
            for (int i = 0; i < filters.Children.Count; i++)
            {
                var tab = (Button)filters.Children[i];
                bool selected = (int)tab.Tag == group;
                // Preserve visible category identity in both selection states. Selection uses
                // a separate fill, and the localized name is always visible.
                if(impulse)
                {
                    tab.SetResourceReference(Control.ForegroundProperty,selected?"LinearText":"LinearMuted");
                    if(selected)tab.SetResourceReference(Control.BackgroundProperty,"LinearPressed");else tab.Background=Brushes.Transparent;
                }
                else
                {
                    tab.Foreground=CategoryColor((int)tab.Tag,FilterLabel((int)tab.Tag));
                    tab.SetResourceReference(Control.BackgroundProperty,selected ? "LinearPressed" : "LinearSurface");
                }
                System.Windows.Automation.AutomationProperties.SetItemStatus(tab,selected ? Ui.Pick("Выбрано","Selected") : "");
            }
            Render();
        }
        void AddFilter(int index)
        {
            string label = FilterLabel(index);
            var tab = new Button { Tag = index, Content = label, ToolTip = label, FontSize = 11, Height = 24,
                Padding = new(4,0,4,0), Margin = new(0,0,2,0), MaxWidth = 125 };
            if(impulse)
            {
                tab.BorderThickness=new(0);
                if(index!=0)
                {
                    var face=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                    FrameworkElement marker=index==1?new TextBlock{Text="★",FontSize=10,Foreground=CategoryColor(index,label,true),VerticalAlignment=VerticalAlignment.Center}:
                        new System.Windows.Shapes.Ellipse{Width=5,Height=5,Fill=CategoryColor(index,label,true),VerticalAlignment=VerticalAlignment.Center,Tag="filter-category-marker"};
                    marker.Margin=new(0,0,4,0);face.Children.Add(marker);
                    face.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});tab.Content=face;
                }
                System.Windows.Automation.AutomationProperties.SetName(tab,label);
            }
            tab.Click += (_,_) => SetGroup(index);
            filters.Children.Add(tab);
        }
        var form = new DockPanel { Visibility = Visibility.Collapsed, Margin = new(0,0,0,6) };
        var name = new TextBox { MaxLength = 28 };
        var ok = new Button { Content = Ui.Pick("Создать","Create"), Margin = new(5,0,0,0) };
        SetDock(ok,Dock.Right); form.Children.Add(ok); form.Children.Add(name);
        SetDock(form,Dock.Top); Children.Add(form);
        void Edit(bool active)
        {
            form.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (Window.GetWindow(this) is { } w) Windowing.Host.Input(w,active);
            if (active) name.Focus();
        }
        create.Click += (_,_) => Edit(!form.IsVisible);
        Unloaded += (_,_) => { pendingClear = null; if (form.Visibility == Visibility.Visible) Edit(false); };
        async void Submit()
        {
            string label = name.Text.Trim();
            if (!ok.IsEnabled || label.Length == 0) return;
            if (filters.Children.OfType<Button>().Any(b => StringComparer.CurrentCultureIgnoreCase.Equals(FilterLabel((int)b.Tag),label)))
            {
                status.Text = Ui.Pick("Группа уже существует","Group already exists");
                return;
            }
            custom.Add(label); labels.Add(label); AddFilter(labels.Count - 1);
            SetGroup(labels.Count - 1);
            name.Clear(); Edit(false);
            ok.IsEnabled = false;
            var names = custom.ToArray();
            try { await Task.Run(() => SaveGroups(names)); }
            catch { status.Text = Ui.Pick("Группа доступна только до выхода","Group available until exit only"); }
            finally { ok.IsEnabled = true; }
        }
        name.KeyDown += (_,e) => { if (e.Key == Key.Enter) Submit(); if (e.Key == Key.Escape) Edit(false); };
        ok.Click += (_,_) => Submit();
        foreach (int id in new[] { 0,1,3,Links,Colors,4,PlainText,2 }) AddFilter(id);
        for (int id = 5; id < labels.Count; id++) AddFilter(id);
        SetGroup(0);
        status.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        var footer = new DockPanel { LastChildFill = true, Margin = new(0,4,0,0) };
        clearCategory.Click += (_,_) =>
        {
            if (pendingClear == null)
            {
                var candidates = ClearCandidates(clips,group);
                if (candidates.Length == 0) return;
                pendingClear = new HashSet<Snippet>(candidates,ReferenceEqualityComparer.Instance);
            }
            else
            {
                // Remove only the confirmed snapshot; newer items and newly starred
                // items survive independently of automatic capture/reordering.
                clips.RemoveAll(c => !c.Favorite && MatchesFilter(c,group) && pendingClear.Contains(c));
                pendingClear = null;
            }
            Render();
        };
        cancelClear.Content = Ui.Pick("Отмена","Cancel");
        cancelClear.Click += (_,_) => { pendingClear = null; Render(); };
        status.FontSize = 11;
        status.VerticalAlignment = VerticalAlignment.Center;
        SetDock(cancelClear,Dock.Right); footer.Children.Add(cancelClear);
        SetDock(clearCategory,Dock.Right); footer.Children.Add(clearCategory);
        footer.Children.Add(status);
        SetDock(footer,Dock.Bottom); Children.Add(footer);
        Children.Add(Oled.Scroll(rows));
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

    internal void Render()
    {
        rows.Children.Clear();
        status.Text = automatic ? Ui.Pick("Автосбор · до выхода", "Auto capture · until exit") : Ui.Pick("Только до выхода из WinNotch", "Kept until you quit WinNotch");
        RefreshClear();
        foreach (var clip in clips.Where(c => MatchesFilter(c,group)))
        {
            var row = new DockPanel { Margin = new(0,1,0,1), MinHeight = 28 };
            var remove = new Button { Content = "×", ToolTip = Ui.Pick("Удалить", "Remove") };
            remove.Click += (_,_) => { clips.Remove(clip); Render(); };
            StyleRowAction(remove);
            SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var star = new Button { Content = clip.Favorite ? "★" : "☆", ToolTip = labels[1], Margin = new(4,0,4,0) };
            star.Click += (_,_) =>
            {
                int index = clips.IndexOf(clip);
                if (index >= 0) clips[index] = clip with { Favorite = !clip.Favorite };
                Render();
            };
            StyleRowAction(star);
            if(impulse&&clip.Favorite)star.Foreground=CategoryColor(1,labels[1],true);
            SetDock(star, Dock.Right);
            row.Children.Add(star);
            var groupAction = new Button { Content = "\uE8B7", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13, Tag = "group-action", ToolTip = clip.Group > 0 && clip.Group < labels.Count
                    ? Ui.Pick("Группа: ","Group: ") + labels[clip.Group] : Ui.Pick("Назначить группу","Assign group") };
            StyleRowAction(groupAction);
            if (clip.Group > 0&&!impulse) groupAction.SetResourceReference(Control.ForegroundProperty,"Accent");
            groupAction.ContextMenu = BuildMenu(clip,groupsOnly:true);
            groupAction.Click += (_,_) =>
            {
                groupAction.ContextMenu.PlacementTarget = groupAction;
                groupAction.ContextMenu.IsOpen = true;
            };
            SetDock(groupAction,Dock.Right);
            row.Children.Add(groupAction);
            FrameworkElement preview=Preview(clip);
            string category=FilterLabel(PrimaryCategory(clip));
            if(PrimaryCategory(clip)!=AutomaticCategory(clip)) category+=" · "+FilterLabel(AutomaticCategory(clip));
            if(group==0)
            {
                var marked=new DockPanel();
                var ink=CategoryColor(PrimaryCategory(clip),FilterLabel(PrimaryCategory(clip)),impulse);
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
            copy.Click += async (_,_) => await Copy(clip);
            row.ContextMenu = copy.ContextMenu = BuildMenu(clip);
            row.Children.Add(copy);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0)
        {
            var emptyText = group != 0 ? Ui.Pick("В этой категории пока пусто.", "No items in this category yet.") :
                automatic ? Ui.Pick("Скопированные элементы появятся здесь.", "Copied items appear here automatically.") :
                Ui.Pick("Добавьте элемент из буфера кнопкой справа.", "Use the button on the right to add a clipboard item.");
            var empty = Oled.Text(emptyText,13);
            empty.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            empty.Margin = new(5,16,8,10);
            rows.Children.Add(empty);
        }
    }

    static void StyleRowAction(Button button)
    {
        button.SetResourceReference(StyleProperty,"LinearNav");
        button.Width = 26;
        button.Height = 26;
        button.Margin = new(0);
        System.Windows.Automation.AutomationProperties.SetName(button,(string)button.ToolTip);
    }

    async Task Copy(Snippet clip)
    {
        try
        {
            status.Text = await OnSta(() =>
            {
                if (clip.Image != null) Clipboard.SetImage(clip.Image);
                else Clipboard.SetText(clip.Text);
                return Ui.Pick("Скопировано","Copied");
            });
        }
        catch { status.Text = Ui.Pick("Буфер недоступен.","Clipboard unavailable."); }
    }

    ContextMenu BuildMenu(Snippet clip, bool groupsOnly = false)
    {
        var menu = new ContextMenu { Style = (Style)MenuStyles["ClipboardMenu"] };
        MenuItem Entry(string label, Action? action = null)
        {
            var item = new MenuItem { Header = label, Style = (Style)MenuStyles["ClipboardMenuItem"] };
            if (action != null) item.Click += (_,e) => { e.Handled = true; action(); };
            return item;
        }
        void Update(Func<Snippet,Snippet> change)
        {
            int index = clips.IndexOf(clip);
            if (index < 0) return;
            clips[index] = change(clip);
            Render();
        }
        menu.Opened += (_,_) =>
        {
            if (menu.Items.Count > 0) return;
            async void CopyItem() => await Copy(clip);
            if (!groupsOnly)
            {
            menu.Items.Add(Entry(Ui.Pick("Копировать","Copy"), CopyItem));
            menu.Items.Add(Entry(clip.Favorite ? Ui.Pick("Убрать из избранного","Remove from favorites") :
                Ui.Pick("В избранное","Add to favorites"), () => Update(c => c with { Favorite = !c.Favorite })));
            }
            var groups = Entry(Ui.Pick("Назначить группу","Assign group"));
            for (int g = 0; g < labels.Count; g++)
            {
                if (g is 1 or 4) continue;
                int destination = g;
                var choice = Entry(g == 0 ? Ui.Pick("Автоматически (без группы)","Automatic (no group)") : labels[g],
                    () => Update(c => c with { Group = destination }));
                choice.IsCheckable = true;
                choice.IsChecked = g == clip.Group;
                if (groupsOnly) menu.Items.Add(choice);
                else groups.Items.Add(choice);
            }
            if (groupsOnly) return;
            menu.Items.Add(groups);
            menu.Items.Add(Entry(Ui.Pick("Удалить","Remove"), () => { clips.Remove(clip); Render(); }));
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
