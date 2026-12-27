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
        public int Bytes => Image == null ? 0 : Image.PixelWidth * Image.PixelHeight * 4;
    }
    const int Budget = 64 * 1024 * 1024;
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
    readonly ComboBox filters = new() { MinWidth = 103, MaxWidth = 180 };
    readonly TextBlock status = Oled.Text("", 12);
    readonly List<string> labels = [Ui.Pick("Все","All"), Ui.Pick("Избранное","Favorites"), Ui.Pick("Работа","Work"), Ui.Pick("Код","Code"), Ui.Pick("Картинки","Images")];
    int group;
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

    readonly bool automatic;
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

    internal ClipBoardPage(List<Snippet> storage, bool automatic, List<string> custom)
    {
        clips = storage;
        this.automatic = automatic;
        labels.AddRange(custom);
        Margin = new(6,7,6,6);
        var top = new DockPanel { Margin = new(0,0,0,7) };
        SetDock(top,Dock.Top);
        Children.Add(top);
        var create = new Button { Content = Ui.Pick("＋ Группа","＋ Group"), Margin = new(5,0,0,0) };
        var pictures = new Button { Content = labels[4], ToolTip = labels[4], Margin = new(5,0,0,0) };
        var add = new Button { Content = Ui.Pick("Из буфера","Paste"), Margin = new(5,0,0,0) };
        foreach (var b in new[] { add,create,pictures }) { SetDock(b,Dock.Right); top.Children.Add(b); }
        top.Children.Add(filters);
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
        Unloaded += (_,_) => { if (form.Visibility == Visibility.Visible) Edit(false); };
        async void Submit()
        {
            string label = name.Text.Trim();
            if (!ok.IsEnabled || label.Length == 0) return;
            if (labels.Contains(label,StringComparer.CurrentCultureIgnoreCase))
            {
                status.Text = Ui.Pick("Группа уже существует","Group already exists");
                return;
            }
            custom.Add(label); labels.Add(label); filters.Items.Add(label);
            filters.SelectedIndex = labels.Count - 1;
            name.Clear(); Edit(false);
            ok.IsEnabled = false;
            var names = custom.ToArray();
            try { await Task.Run(() => SaveGroups(names)); }
            catch { status.Text = Ui.Pick("Группа доступна только до выхода","Group available until exit only"); }
            finally { ok.IsEnabled = true; }
        }
        name.KeyDown += (_,e) => { if (e.Key == Key.Enter) Submit(); if (e.Key == Key.Escape) Edit(false); };
        ok.Click += (_,_) => Submit();
        pictures.Click += (_,_) => filters.SelectedIndex = 4;
        foreach (var label in labels) filters.Items.Add(label);
        filters.SelectedIndex = 0;
        filters.SelectionChanged += (_,_) => { group = filters.SelectedIndex; Render(); };
        status.Foreground = Brushes.Silver;
        SetDock(status,Dock.Bottom); Children.Add(status);
        Children.Add(Oled.Scroll(rows));
        add.Click += async (_,_) =>
        {
            add.IsEnabled = false;
            int destination = group;
            try
            {
                var clip = await OnSta(ClipListener.Read);
                if (clip == null || destination == 4 && clip.Image == null || !Remember(clips,clip))
                {
                    status.Text = Ui.Pick("Нужен доступный текст или изображение до 64 МБ.","Copy available text or an image up to 64 MB.");
                    return;
                }
                clips[0] = clips[0] with { Group = destination >= 2 && destination != 4 ? destination : clips[0].Group,
                    Favorite = destination == 1 || clips[0].Favorite };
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
        foreach (var clip in clips.Where(c => group == 0 || (group == 1 ? c.Favorite : group == 4 ? c.Image != null : c.Group == group)))
        {
            var row = new DockPanel { Margin = new(0,3,0,3) };
            var remove = new Button { Content = "×", ToolTip = Ui.Pick("Удалить", "Remove") };
            remove.Click += (_,_) => { clips.Remove(clip); Render(); };
            SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var star = new Button { Content = clip.Favorite ? "★" : "☆", ToolTip = labels[1], Margin = new(4,0,4,0) };
            star.Click += (_,_) =>
            {
                int index = clips.IndexOf(clip);
                if (index >= 0) clips[index] = clip with { Favorite = !clip.Favorite };
                Render();
            };
            SetDock(star, Dock.Right);
            row.Children.Add(star);
            var groupButton = new ComboBox { Width = 104, Margin = new(4,0,0,0), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = Ui.Pick("Переместить в группу","Move to group") };
            for (int i = 0; i < labels.Count; i++)
            {
                if (i is 1 or 4) continue;
                var option = new ComboBoxItem { Tag = i, Content = i == 0 ? Ui.Pick("Без группы","Ungrouped") : labels[i] };
                groupButton.Items.Add(option);
                if (i == clip.Group) groupButton.SelectedItem = option;
            }
            groupButton.SelectionChanged += (_,_) =>
            {
                int index = clips.IndexOf(clip);
                if (index < 0 || groupButton.SelectedItem is not ComboBoxItem selected) return;
                clips[index] = clip with { Group = (int)selected.Tag };
                Render();
            };
            SetDock(groupButton, Dock.Right);
            row.Children.Add(groupButton);
            var copy = new Button { Content = clip.Image != null ? new Image { Source = clip.Image, Height = 62, Stretch = Stretch.Uniform } : new TextBlock { Text = clip.Text[..Math.Min(120,clip.Text.Length)].ReplaceLineEndings(" "),
                TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = Ui.Pick("Скопировать", "Copy") };
            copy.Click += async (_,_) =>
            {
                try { status.Text = await OnSta(() => { if (clip.Image != null) Clipboard.SetImage(clip.Image); else Clipboard.SetText(clip.Text); return Ui.Pick("Скопировано", "Copied"); }); }
                catch { status.Text = Ui.Pick("Буфер недоступен.", "Clipboard unavailable."); }
            };
            row.Children.Add(copy);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0)
        {
            var empty = Oled.Text(automatic && group == 0 ? Ui.Pick("Текст и изображения появятся здесь автоматически.", "Copied text and images appear here automatically.") : Ui.Pick("Выберите группу у записи во вкладке «Все» или добавьте её в избранное кнопкой ☆.",
                "In All, choose a group or ☆ to add a favorite."), 15);
            empty.Margin = new(8,38,12,10);
            rows.Children.Add(empty);
        }
    }
}
