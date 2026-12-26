using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Controls;

namespace WinNotch.Widgets;

internal sealed class ClipBoardPage : DockPanel
{
    internal sealed record Snippet(string Text, int Group, bool Favorite);
    readonly List<Snippet> clips;
    readonly StackPanel rows = new();
    readonly StackPanel filters = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock status = Oled.Text("", 12);
    readonly string[] labels = [Ui.Pick("Все","All"), Ui.Pick("Избранное","Favorites"), Ui.Pick("Работа","Work"), Ui.Pick("Код","Code")];
    int group;

    readonly bool automatic;
    internal static bool Remember(List<Snippet> clips, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32000) return false;
        var item = clips.Find(c => c.Text == text);
        if (item != null) clips.Remove(item);
        else if (clips.Count >= 50)
        {
            int index = clips.FindLastIndex(c => !c.Favorite && c.Group == 0);
            if (index < 0) return false;
            clips.RemoveAt(index);
        }
        clips.Insert(0, item ?? new Snippet(text, 0, false));
        return true;
    }

    internal ClipBoardPage(List<Snippet> storage, bool automatic)
    {
        clips = storage;
        this.automatic = automatic;
        Margin = new(6,10,6,6);
        SetDock(filters, Dock.Top);
        Children.Add(filters);
        var bottom = new DockPanel { Margin = new(0,8,0,0) };
        SetDock(bottom, Dock.Bottom);
        Children.Add(bottom);
        var add = new Button { Content = Ui.Pick("+ Из буфера", "+ From clipboard") };
        SetDock(add, Dock.Right);
        bottom.Children.Add(add);
        status.Foreground = Brushes.Silver;
        status.VerticalAlignment = VerticalAlignment.Center;
        bottom.Children.Add(status);
        Children.Add(Oled.Scroll(rows));
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var tab = new Button { Content = labels[i], Margin = new(0,0,5,8), BorderThickness = new(0) };
            tab.Click += (_,_) => { group = index; Render(); };
            filters.Children.Add(tab);
        }
        add.Click += async (_,_) =>
        {
            add.IsEnabled = false;
            int destination = group;
            try
            {
                string text = await OnSta(Clipboard.GetText);
                if (string.IsNullOrWhiteSpace(text) || text.Length > 32000)
                {
                    status.Text = Ui.Pick("Нужен текст до 32 000 символов.", "Copy up to 32,000 characters.");
                    return;
                }
                var existing = clips.Find(c => c.Text == text);
                if (clips.Count >= 50 && existing == null)
                {
                    status.Text = Ui.Pick("Удалите один из 50 фрагментов.", "Remove one of the 50 clips.");
                    return;
                }
                if (existing != null) clips.Remove(existing);
                clips.Insert(0, new Snippet(text, destination >= 2 ? destination : existing?.Group ?? 0,
                    destination == 1 || existing?.Favorite == true));
                Render();
            }
            catch { status.Text = Ui.Pick("Буфер недоступен.", "Clipboard unavailable."); }
            finally { add.IsEnabled = true; }
        };
        Render();
    }

    static Task<string> OnSta(Func<string> operation)
    {
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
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
        for (int i = 0; i < filters.Children.Count; i++)
            ((Button)filters.Children[i]).Background = i == group ? Oled.BrushFrom("#33333E") : Brushes.Transparent;
        foreach (var clip in clips.Where(c => group == 0 || (group == 1 ? c.Favorite : c.Group == group)))
        {
            var row = new DockPanel { Margin = new(0,3,0,3) };
            var remove = new Button { Content = "×", ToolTip = Ui.Pick("Удалить", "Remove") };
            remove.Click += (_,_) => { clips.Remove(clip); Render(); };
            SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var star = new Button { Content = clip.Favorite ? "★" : "☆", ToolTip = labels[1], Margin = new(4,0,4,0) };
            star.Click += (_,_) => { clips[clips.IndexOf(clip)] = clip with { Favorite = !clip.Favorite }; Render(); };
            SetDock(star, Dock.Right);
            row.Children.Add(star);
            var groupButton = new Button { Content = clip.Group == 0 ? "＋" : labels[clip.Group],
                ToolTip = Ui.Pick("Переместить в группу", "Move to group"), Margin = new(3,0,0,0) };
            groupButton.Click += (_,_) =>
            {
                row.Children.Clear();
                foreach (int target in new[] { 0, 2, 3 })
                {
                    var choice = new Button { Content = labels[target], Margin = new(0,0,4,0) };
                    choice.Click += (_,_) =>
                    {
                        int index = clips.IndexOf(clip);
                        if (index >= 0) clips[index] = clip with { Group = target };
                        Render();
                    };
                    row.Children.Add(choice);
                }
            };
            SetDock(groupButton, Dock.Right);
            row.Children.Add(groupButton);
            var copy = new Button { Content = new TextBlock { Text = clip.Text[..Math.Min(120,clip.Text.Length)].ReplaceLineEndings(" "),
                TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = Ui.Pick("Скопировать", "Copy") };
            copy.Click += async (_,_) =>
            {
                try { status.Text = await OnSta(() => { Clipboard.SetText(clip.Text); return Ui.Pick("Скопировано", "Copied"); }); }
                catch { status.Text = Ui.Pick("Буфер недоступен.", "Clipboard unavailable."); }
            };
            row.Children.Add(copy);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0)
        {
            var empty = Oled.Text(automatic && group == 0 ? Ui.Pick("Скопированный текст появится здесь автоматически.", "Copied text appears here automatically.") : Ui.Pick("Во вкладке «Все» нажмите + у текста для выбора группы или ☆ для избранного.",
                "In All, click + to choose a group or ☆ to add a favorite."), 15);
            empty.Margin = new(8,38,12,10);
            rows.Children.Add(empty);
        }
    }
}
