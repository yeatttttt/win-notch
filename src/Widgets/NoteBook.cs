using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed partial class NoteBook : Grid, IDisposable
{
    readonly List<string> notes = [];
    readonly ListBox index = new() { Background = Brushes.Transparent, BorderThickness = new(0), Foreground = Brushes.White };
    readonly TextBox editor = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 100000, MinHeight=120, VerticalContentAlignment=VerticalAlignment.Stretch };
    readonly TextBlock state = Oled.Label("", "LinearCaption");
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly string file;
    readonly string legacy;
    readonly bool parallel;
    readonly Button remove,add;
    Voice.ManualNoteDrafts.Document? document;
    bool switching, loaded, disposed;
    int version;

    internal NoteBook(string? storage = null, bool parallel = false)
    {
        this.parallel=parallel;
        file = storage ?? Voice.LocalNoteStore.FilePath;
        legacy = storage == null ? Voice.LocalNoteStore.LegacyPath : file + ".legacy";
        // A bounded work area keeps long notes inside their own editor scroll,
        // rather than growing the capsule on every typed line.
        Height = 238;
        System.Windows.Automation.AutomationProperties.SetName(editor,Ui.Pick("Текст заметки","Note text"));
        ColumnDefinitions.Add(new ColumnDefinition { Width = new(1,GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new(2,GridUnitType.Star) });
        var left = new DockPanel { Margin = new(0,0,8,0) };
        var heading = Oled.Label(Ui.Pick("Заметки", "Notes"), "LinearTitle");
        DockPanel.SetDock(heading, Dock.Top); left.Children.Add(heading);
        remove = new Button { Content = Ui.Pick("Удалить","Delete"), Margin = new(0,5,0,0) };
        DockPanel.SetDock(remove,Dock.Bottom); left.Children.Add(remove);
        add = new Button { Content = Ui.Pick("＋ Заметка","＋ Note"), Margin = new(0,6,0,6) };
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
        if(parallel)BuildParallel();
        editor.IsEnabled = add.IsEnabled = remove.IsEnabled = false;
        Voice.ManualNoteDrafts.AdmissionChanged+=AdmissionChanged;
        index.SelectionChanged += (_,_) =>
        {
            if(parallel)CancelParallelDelete(false);
            if (index.SelectedIndex < 0)
            {
                if(parallel){switching=true;editor.Clear();switching=false;RefreshParallelSelection();}
                return;
            }
            remove.Tag = null;
            remove.Content = Ui.Pick("Удалить","Delete");
            switching = true;
            editor.Text = notes[index.SelectedIndex];
            editor.CaretIndex = editor.Text.Length;
            switching = false;
            if(parallel){RefreshParallelSelection();RevealParallelSelection();}
        };

        remove.Click += (_,_) =>
        {
            if(disposed || document==null || Voice.ManualNoteDrafts.InputBlocked)return;
            int current = index.SelectedIndex;
            if (current < 0) return;
            if(parallel){BeginParallelDelete(current);return;}
            if (remove.Tag is not int pending || pending != current)
            {
                remove.Tag = current;
                remove.Content = Ui.Pick("Удалить?","Confirm?");
                return;
            }
            DeleteSelected(current);
        };
        add.Click += (_,_) =>
        {
            if(disposed || document==null || Voice.ManualNoteDrafts.InputBlocked)return;
            Append("");
            index.SelectedIndex = notes.Count - 1;
            index.ScrollIntoView(index.SelectedItem);
            editor.Focus();
            Stage();
            if(parallel)SetNoteState(NoteVisualState.Editing,Ui.Pick("Изменения…","Editing…"));
            Save();
        };
        debounce.Tick += (_,_) => Save();
        editor.TextChanged += (_,_) =>
        {
            if (disposed || document==null || switching || index.SelectedIndex < 0) return;
            if(parallel)CancelParallelDelete(false);
            remove.Tag = null;
            remove.Content = Ui.Pick("Удалить","Delete");
            notes[index.SelectedIndex] = editor.Text;
            if(parallel){((ParallelNoteRow)index.SelectedItem).Update(editor.Text);RefreshParallelSelection();}
            else ((TextBlock)index.SelectedItem).Text = Title(editor.Text);
            Stage();
            SetNoteState(NoteVisualState.Editing,Ui.Pick("Изменения…","Editing…"));
            debounce.Stop(); debounce.Start();
        };
        editor.PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Save(); }
        };
        Loaded += async (_,_) => await LoadBookAsync();
        if(parallel)SetNoteState(NoteVisualState.Loading,Ui.Pick("Чтение заметок…","Loading notes…"));
    }

    void Append(string text)
    {
        notes.Add(text);
        if(parallel)index.Items.Add(new ParallelNoteRow(text));
        else index.Items.Add(new TextBlock { Text = Title(text), TextTrimming = TextTrimming.CharacterEllipsis,
            Padding = new(4), Foreground = Brushes.White });
    }

    void DeleteSelected(int current)
    {
        if(disposed||document==null||Voice.ManualNoteDrafts.InputBlocked||index.SelectedIndex!=current||current<0||current>=notes.Count)return;
        index.SelectedIndex=-1;
        notes.RemoveAt(current);
        index.Items.RemoveAt(current);
        if(notes.Count==0&&!parallel)Append("");
        index.SelectedIndex=Math.Min(current,notes.Count-1);
        Stage();
        if(parallel){CancelParallelDelete(false);RefreshParallelSelection();SetNoteState(NoteVisualState.Editing,Ui.Pick("Изменения…","Editing…"));}
        Save();
    }

    async Task LoadBookAsync(bool retry=false)
    {
        if(disposed||document!=null||loadInProgress||loaded&&!retry)return;
        if(retry&&(!parallel||visualState!=NoteVisualState.OpenFailed||Voice.ManualNoteDrafts.InputBlocked))return;
        loaded=true;loadInProgress=true;
        if(parallel)SetNoteState(NoteVisualState.Loading,Ui.Pick("Чтение заметок…","Loading notes…"));
        try
        {
            var opened=await Voice.ManualNoteDrafts.OpenAsync(file,legacy);
            if(disposed){Voice.ManualNoteDrafts.Close(opened.Document);return;}
            document=opened.Document;
            foreach(string text in opened.Items)Append(text);
            if(notes.Count==0&&!parallel)Append("");
            index.SelectedIndex=notes.Count>0?0:-1;
            RefreshAdmission();
            SetNoteState(opened.Unsaved?NoteVisualState.SaveFailed:NoteVisualState.Ready,
                opened.Unsaved?NotSaved:Ui.Pick("Автосохранение","Auto-save"));
            if(IsVisible&&!Voice.ManualNoteDrafts.InputBlocked&&index.SelectedIndex>=0)editor.Focus();
        }
        catch(Exception)
        {
            if(!disposed)SetNoteState(NoteVisualState.OpenFailed,
                Ui.Pick("Не удалось открыть заметки. Повторите попытку.","Could not open notes. Try again."));
        }
        finally {loadInProgress=false;if(parallel&&!disposed)RefreshParallelSelection();}
    }

    static string Title(string text) => string.IsNullOrWhiteSpace(text) ? Ui.Pick("Без названия","Untitled") : text.TrimStart().Split('\n',2)[0].Trim();
    internal static string[] Read(string file, string legacy) => Voice.LocalNoteStore.Read(file,legacy);
    internal static void Write(string file, string[] items) => Voice.LocalNoteStore.Write(file,items);
    static string NotSaved=>Ui.Pick("Не сохранено · Ctrl+S повторить","Not saved · Ctrl+S to retry");

    void Stage()
    {
        if(document is not { } doc)return;
        Voice.ManualNoteDrafts.Stage(doc,notes.ToArray());
        version++;
    }

    void AdmissionChanged()
    {
        if(disposed || Dispatcher.HasShutdownStarted)return;
        if(Dispatcher.CheckAccess())RefreshAdmission();
        else try{Dispatcher.BeginInvoke(new Action(RefreshAdmission));}catch(InvalidOperationException){}
    }
    void RefreshAdmission()
    {
        if(disposed)return;
        bool blocked=Voice.ManualNoteDrafts.InputBlocked;
        editor.IsReadOnly=blocked;
        editor.IsEnabled=document!=null && (!parallel||index.SelectedIndex>=0);
        add.IsEnabled=remove.IsEnabled=document!=null && !blocked;
        if(blocked)debounce.Stop();
        else if(document is { } doc && Voice.ManualNoteDrafts.IsDirty(doc))SetNoteState(NoteVisualState.SaveFailed,NotSaved);
        if(parallel){if(blocked)CancelParallelDelete(false);RefreshParallelSelection();}
    }

    async void Save()
    {
        debounce.Stop();
        if(document is not { } doc || !Voice.ManualNoteDrafts.IsDirty(doc))return;
        int request=++version;
        try
        {
            bool saved=await Voice.ManualNoteDrafts.CommitAsync(doc);
            if(!disposed && version==request)SetNoteState(saved?NoteVisualState.Saved:NoteVisualState.Editing,
                saved?Ui.Pick("Сохранено","Saved"):Ui.Pick("Изменения…","Editing…"));
        }
        catch(Exception)
        {
            if(!disposed && version==request)SetNoteState(NoteVisualState.SaveFailed,NotSaved);
        }
    }

    internal static IDisposable BlockEditingForShutdown()=>Voice.ManualNoteDrafts.BlockInput();
    internal static async Task<bool> Flush(FrameworkElement? page)
    {
        var book=page as NoteBook;
        book?.debounce.Stop();
        bool saved;
        try{saved=await Voice.ManualNoteDrafts.FlushAsync();}
        catch(Exception){saved=false;}
        // The worker may have acknowledged its revision while a later actual
        // TextChanged was delivered on the UI dispatcher before continuation.
        saved=saved&&!Voice.ManualNoteDrafts.HasPendingDirty;
        if(book is {disposed:false} && book.document!=null)
            book.SetNoteState(saved?NoteVisualState.Saved:NoteVisualState.SaveFailed,saved?Ui.Pick("Сохранено","Saved"):NotSaved);
        return saved;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        Voice.ManualNoteDrafts.AdmissionChanged-=AdmissionChanged;
        Save();
        if(document is { } doc)Voice.ManualNoteDrafts.Close(doc);
    }
}
