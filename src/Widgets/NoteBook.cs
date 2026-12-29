using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed class NoteBook : Grid, IDisposable
{
    readonly List<string> notes = [];
    readonly ListBox index = new() { Background = Brushes.Transparent, BorderThickness = new(0), Foreground = Brushes.White };
    readonly TextBox editor = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 100000, MinHeight=120, VerticalContentAlignment=VerticalAlignment.Stretch };
    readonly TextBlock state = Oled.Label("", "LinearCaption");
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly string file;
    static readonly object gate = new();
    static Task writes = Task.CompletedTask;
    bool switching, loaded, dirty;
    int version;

    internal NoteBook(string? storage = null)
    {
        file = storage ?? Path.Combine(Voice.ObsidianNotes.DataFolder, "notes.json");
        // A bounded work area keeps long notes inside their own editor scroll,
        // rather than growing the capsule on every typed line.
        Height = 238;
        System.Windows.Automation.AutomationProperties.SetName(editor,Ui.Pick("Текст заметки","Note text"));
        ColumnDefinitions.Add(new ColumnDefinition { Width = new(1,GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new(2,GridUnitType.Star) });
        var left = new DockPanel { Margin = new(0,0,8,0) };
        var heading = Oled.Label(Ui.Pick("Заметки", "Notes"), "LinearTitle");
        DockPanel.SetDock(heading, Dock.Top); left.Children.Add(heading);
        var remove = new Button { Content = Ui.Pick("Удалить","Delete"), Margin = new(0,5,0,0) };
        DockPanel.SetDock(remove,Dock.Bottom); left.Children.Add(remove);
        var add = new Button { Content = Ui.Pick("＋ Заметка","＋ Note"), Margin = new(0,6,0,6) };
        DockPanel.SetDock(add,Dock.Top);
        left.Children.Add(add);
        ScrollViewer.SetHorizontalScrollBarVisibility(index,ScrollBarVisibility.Disabled);
        left.Children.Add(index);
        Children.Add(left);
        var right = new DockPanel();
        var divider = new Border { Child = right, BorderThickness = new(1,0,0,0), Padding = new(8,0,0,0) };
        divider.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        SetColumn(divider,1);
        Children.Add(divider);
        var editing = Oled.Label(Ui.Pick("Редактор", "Editor"), "LinearTitle");
        editing.Margin = new(0,0,0,6);
        DockPanel.SetDock(editing, Dock.Top); right.Children.Add(editing);
        state.Margin = new(2,4,0,0);
        DockPanel.SetDock(state,Dock.Bottom);
        right.Children.Add(state);
        right.Children.Add(editor);
        editor.IsEnabled = add.IsEnabled = false;
        index.SelectionChanged += (_,_) =>
        {
            if (index.SelectedIndex < 0) return;
            remove.Tag = null;
            remove.Content = Ui.Pick("Удалить","Delete");
            switching = true;
            editor.Text = notes[index.SelectedIndex];
            editor.CaretIndex = editor.Text.Length;
            switching = false;
        };
        void Append(string text)
        {
            notes.Add(text);
            index.Items.Add(new TextBlock { Text = Title(text), TextTrimming = TextTrimming.CharacterEllipsis,
                Padding = new(4), Foreground = Brushes.White });
        }
        remove.Click += (_,_) =>
        {
            int current = index.SelectedIndex;
            if (current < 0) return;
            if (remove.Tag is not int pending || pending != current)
            {
                remove.Tag = current;
                remove.Content = Ui.Pick("Удалить?","Confirm?");
                return;
            }
            index.SelectedIndex = -1;
            notes.RemoveAt(current);
            index.Items.RemoveAt(current);
            if (notes.Count == 0) Append("");
            index.SelectedIndex = Math.Min(current,notes.Count-1);
            dirty = true;
            Save();
        };
        add.Click += (_,_) =>
        {
            Append("");
            index.SelectedIndex = notes.Count - 1;
            index.ScrollIntoView(index.SelectedItem);
            editor.Focus();
            dirty = true;
            Save();
        };
        debounce.Tick += (_,_) => Save();
        editor.TextChanged += (_,_) =>
        {
            if (switching || index.SelectedIndex < 0) return;
            remove.Tag = null;
            remove.Content = Ui.Pick("Удалить","Delete");
            notes[index.SelectedIndex] = editor.Text;
            ((TextBlock)index.SelectedItem).Text = Title(editor.Text);
            dirty = true;
            state.Text = Ui.Pick("Изменения…","Editing…");
            debounce.Stop(); debounce.Start();
        };
        editor.PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Save(); }
        };
        Loaded += async (_,_) =>
        {
            if (loaded) return;
            loaded = true;
            try
            {
                try { await writes; } catch (Exception ex) { Trace.TraceWarning(ex.Message); }
                var items = await Task.Run(() => Read(file,storage == null ? Toolbox.Note : file + ".legacy"));
                foreach (string text in items) Append(text);
                if (notes.Count == 0) Append("");
                index.SelectedIndex = 0;
                add.IsEnabled = editor.IsEnabled = true;
                state.Text = Ui.Pick("Автосохранение","Auto-save");
                if (IsVisible) editor.Focus();
            }
            catch (Exception ex) { state.Text = ex.Message; }
        };
    }

    static string Title(string text) => string.IsNullOrWhiteSpace(text) ? Ui.Pick("Без названия","Untitled") : text.TrimStart().Split('\n',2)[0].Trim();
    internal static string[] Read(string file, string legacy) => File.Exists(file)
        ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) ?? []
        : File.Exists(legacy) ? [File.ReadAllText(legacy)] : [];
    internal static void Write(string file, string[] items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp",JsonSerializer.Serialize(items));
        File.Move(file + ".tmp",file,true);
    }
    async void Save()
    {
        debounce.Stop();
        if (!dirty) return;
        dirty = false;
        int request = ++version;
        var snapshot = notes.ToArray();
        Task job;
        lock (gate) writes = job = writes.ContinueWith(_ => Write(file,snapshot),TaskScheduler.Default);
        try
        {
            await job;
            if (version == request && !dirty) state.Text = Ui.Pick("Сохранено","Saved");
        }
        catch (Exception ex) { dirty = true; state.Text = ex.Message; }
    }
    internal static async Task Flush(FrameworkElement? page)
    {
        if (page is NoteBook book) book.Save();
        try { await writes; } catch (Exception ex) { Trace.TraceWarning(ex.Message); }
    }

    public void Dispose() => Save();
}
