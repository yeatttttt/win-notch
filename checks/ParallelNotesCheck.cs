using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Voice;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using ListBox=System.Windows.Controls.ListBox;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelNotesCheck
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel notes: "+label);
        checks++;Console.WriteLine("OK Parallel notes "+label);
    }
    static void Await(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));
        var dispatcher=Dispatcher.CurrentDispatcher;
        var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);
        bounded.GetAwaiter().GetResult();
    }
    static T Await<T>(Task<T> task){Await((Task)task);return task.GetAwaiter().GetResult();}
    static void Idle()=>Await(Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task);
    static T Field<T>(NoteBook page,string name)=>(T)typeof(NoteBook).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(page)!;
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static bool Shown(DependencyObject node)
    {
        for(DependencyObject? n=node;n!=null;n=VisualTreeHelper.GetParent(n))
            if(n is UIElement element&&element.Visibility!=Visibility.Visible)return false;
        return true;
    }
    static void Load(NoteBook book)
    {
        book.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Await(LocalNoteStore.Flush());Idle();
    }

    internal static void Run()
    {
        checks=0;
        var folder=Directory.CreateTempSubdirectory("WinNotch-parallel-notes-fixture-");
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            foreach(bool english in new[]{false,true})
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                string key=$"{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
                string file=Path.Combine(folder.FullName,key+".json"),legacy=file+".legacy";
                string first=english?"Project ideas\nReview the capsule.\n\n• Keep data visible\n• Check keyboard focus\n• Test both monitor orientations":
                    "Идеи проекта\nПроверить капсулу.\n\n• Сохранить видимость данных\n• Проверить фокус\n• Проверить обе ориентации монитора";
                string second=english?"Daily note\nPlan tomorrow's work.":"Заметка дня\nЗапланировать работу на завтра.";
                string longTitle=english?"Very long title for a personal note that does not take over the editor and toolbar":
                    "Очень длинное название личной заметки, которое не должно перекрывать редактор и панель действий";
                string longNote=longTitle+"\n"+string.Join("\n",Enumerable.Repeat(english?"Review the actual native visual hierarchy and preserve the original note.":
                    "Проверить визуальную иерархию и сохранить исходный текст заметки.",60));
                NoteBook.Write(file,[first,second,longNote,""]);
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                var frame=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
                double width=narrow?320:600,height=narrow?370:265;
                void Layout(NoteBook book,string phase,bool capture=true,double? w=null,double? h=null)
                {
                    if(root.Child!=book)root.Child=book;
                    book.ConfigureParallelWidth((w??width)-20);
                    VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                    frame.Measure(new Size(w??width,h??height));frame.Arrange(new Rect(0,0,w??width,h??height));frame.UpdateLayout();
                    frame.Measure(new Size(w??width,h??height));frame.Arrange(new Rect(0,0,w??width,h??height));frame.UpdateLayout();
                    if(capture&&Directory.Exists("artifacts"))
                    {
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling((w??width)*dpi),(int)Math.Ceiling((h??height)*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                        bitmap.Render(frame);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create($"artifacts/parallel-notes-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                    }
                }
                using(var book=new NoteBook(file,true))
                {
                    var editor=Field<TextBox>(book,"editor");
                    var index=Field<ListBox>(book,"index");
                    var add=Field<Button>(book,"add");
                    var delete=Field<Button>(book,"remove");
                    var retry=Field<Button>(book,"retry");
                    var cancel=Field<Button>(book,"cancelDelete");
                    var confirm=Field<Button>(book,"confirmDelete");
                    var title=Field<TextBlock>(book,"noteTitle");
                    var status=Field<TextBlock>(book,"state");
                    Layout(book,"loading");
                    Check(book.ParallelPresentation&&book.PresentationState==NoteBook.NoteVisualState.Loading&&!add.IsEnabled&&!editor.IsEnabled&&index.Items.Count==0,"loading does not pretend notes are present");
                    Load(book);Layout(book,"normal");
                    Check(book.NarrowParallel==narrow&&index.Items.Count==4&&index.SelectedIndex==0&&editor.Text==first&&add.IsEnabled&&delete.IsEnabled,"actual ordered legacy notes and selected string loaded exactly");
                    Check(NoteBook.Read(file,legacy).SequenceEqual([first,second,longNote,""]),"opening native view does not migrate or rewrite legacy strings");
                    Check(title.Text==(english?"Editor":"Редактор")&&Equals(title.ToolTip,first.Split('\n')[0])&&Field<TextBlock>(book,"emptyList").Visibility==Visibility.Collapsed&&Find<Button>(book).Where(Shown).All(b=>!((b.Content as string)??"").Contains("Group",StringComparison.OrdinalIgnoreCase)),"real first-line index title; no fabricated group or date fields");
                    var listBounds=index.TranslatePoint(new Point(),book);
                    var editorBounds=editor.TranslatePoint(new Point(),book);
                    Check(narrow?editorBounds.Y>=listBounds.Y+index.ActualHeight:editorBounds.X>=listBounds.X+index.ActualWidth,
                        "responsive split separates real index and editor");
                    Check(editor.ActualHeight>=100&&editor.ActualWidth>=100&&index.ActualHeight>=50&&frame.HorizontalOffset==0,"bounded native editor and list remain usable at real DPI");

                    index.SelectedIndex=2;Layout(book,"long");Idle();Layout(book,"long");
                    var selectedContainer=(System.Windows.Controls.ListBoxItem?)index.ItemContainerGenerator.ContainerFromIndex(2);
                    var selectedPosition=selectedContainer?.TranslatePoint(new Point(),index);
                    Check(selectedContainer!=null&&selectedPosition.HasValue&&selectedPosition.Value.Y>=-1&&
                        selectedPosition.Value.Y+selectedContainer.ActualHeight<=index.ActualHeight+1,$"selected long note remains visible inside the index after navigation ({selectedPosition?.Y:F1}/{selectedContainer?.ActualHeight:F1}/{index.ActualHeight:F1})");
                    Check(editor.Text==longNote&&Equals(title.ToolTip,longTitle)&&title.Text==(english?"Editor":"Редактор")&&index.SelectedIndex==2,
                        "long original note is unchanged; index title stays separate from generic editor header");
                    editor.Select(11,8);editor.ScrollToLine(22);Layout(book,"long-scroll");
                    double previousOffset=editor.VerticalOffset;
                    Check(editor.SelectionStart==11&&editor.SelectionLength==8&&editor.ExtentHeight>editor.ViewportHeight,"long editor has actual inner scroll without growing capsule");
                    // Reflow only adjusts Grid rows/columns, preserving instances and selected text.
                    Layout(book,"reflow",false,narrow?600:320,narrow?265:370);
                    Check(editor.SelectionStart==11&&editor.SelectionLength==8&&index.SelectedIndex==2&&editor.Text==longNote&&ReferenceEquals(editor,Field<TextBox>(book,"editor")),"responsive reflow preserves actual editor, selection and text");
                    Layout(book,"long-scroll",false);
                    Check(editor.Height!=double.PositiveInfinity&&editor.ExtentHeight>editor.ViewportHeight&&previousOffset>=0,"bounded inner scrolling after responsive reflow");
                    index.SelectedIndex=0;
                    string edited=first+"\n"+(english?"Unsaved local draft.":"Несохранённый локальный черновик.");
                    using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        editor.Text=edited;
                        Check(!Await(NoteBook.Flush(book))&&book.PresentationState==NoteBook.NoteVisualState.SaveFailed&&status.Foreground==Parallel.Danger&&retry.IsEnabled&&Shown(retry),
                            "real blocked atomic replacement exposes retry, never falsely saved");
                        Layout(book,"save-failed");
                        Check(NoteBook.Read(file,legacy).SequenceEqual([first,second,longNote,""])&&editor.Text==edited,"failed save retains exact typed draft and durable old contents");
                    }
                    Click(retry);Await(LocalNoteStore.Flush());Idle();Layout(book,"saved");
                    Check(book.PresentationState==NoteBook.NoteVisualState.Saved&&retry.Visibility==Visibility.Collapsed&&
                        NoteBook.Read(file,legacy).SequenceEqual([edited,second,longNote,""])&&editor.Text==edited,"actual Retry commits exact retained text and hides failure only on verified success");

                    Click(delete);Layout(book,"delete-confirm");
                    Check(book.DeleteConfirmationOpen&&index.Items.Count==4&&editor.Text==edited&&Shown(cancel)&&Shown(confirm)&&NoteBook.Read(file,legacy).Length==4,
                        "initial Delete opens custom in-pane confirm, no write");
                    Click(cancel);
                    Check(!book.DeleteConfirmationOpen&&index.Items.Count==4&&editor.Text==edited,"cancel preserves original selected note");
                    Click(delete);index.SelectedIndex=1;Click(confirm);
                    Check(!book.DeleteConfirmationOpen&&index.Items.Count==4&&editor.Text==second,"changing selection invalidates old confirmation");
                    Click(delete);
                    using(NoteBook.BlockEditingForShutdown())
                    {
                        Layout(book,"blocked");
                        Check(!book.DeleteConfirmationOpen&&editor.IsReadOnly&&!add.IsEnabled&&!delete.IsEnabled&&!confirm.IsEnabled,
                            "shutdown admission blocks editor actions and cancels pending confirmation");
                        Click(confirm);Click(add);
                        Check(index.Items.Count==4&&editor.Text==second,"even stale synthetic action cannot bypass shutdown block");
                    }
                    Check(!editor.IsReadOnly&&add.IsEnabled&&delete.IsEnabled,"shutdown rollback allows editing again");
                    Click(delete);Click(confirm);Await(LocalNoteStore.Flush());Idle();Layout(book,"deleted");
                    Check(index.Items.Count==3&&NoteBook.Read(file,legacy).SequenceEqual([edited,longNote,""])&&index.SelectedIndex==1&&editor.Text==longNote,
                        "explicit confirm removes only selected real entry and retains original long/blank notes");

                    Click(add);Await(LocalNoteStore.Flush());Idle();Layout(book,"new-note");
                    Check(index.Items.Count==4&&editor.Text==""&&index.SelectedIndex==3&&NoteBook.Read(file,legacy).SequenceEqual([edited,longNote,"",""]),
                        "real Add creates and selects new blank entry without discarding existing blank");
                    string added=english?"New note content\nSecond line":"Новая заметка\nВторая строка";
                    editor.Text=added;editor.Select(3,2);
                    Check(Await(NoteBook.Flush(book))&&editor.SelectionStart==3&&editor.SelectionLength==2&&NoteBook.Read(file,legacy).SequenceEqual([edited,longNote,"",added]),
                        "actual save preserves selection and exact all strings");
                    root.Child=null;
                }
                Await(LocalNoteStore.Flush());Idle();

                string emptyFile=Path.Combine(folder.FullName,key+"-empty.json");
                NoteBook.Write(emptyFile,[]);
                using(var empty=new NoteBook(emptyFile,true))
                {
                    var index=Field<ListBox>(empty,"index");var editor=Field<TextBox>(empty,"editor");var add=Field<Button>(empty,"add");
                    var remove=Field<Button>(empty,"remove");var confirm=Field<Button>(empty,"confirmDelete");
                    Load(empty);Layout(empty,"empty");
                    Check(index.Items.Count==0&&!editor.IsEnabled&&add.IsEnabled&&remove.Visibility==Visibility.Collapsed&&NoteBook.Read(emptyFile,emptyFile+".legacy").Length==0,
                        "actual empty store shows no synthetic untitled entry or fake saved content");
                    Click(add);Await(LocalNoteStore.Flush());Idle();
                    Check(index.Items.Count==1&&editor.IsEnabled&&NoteBook.Read(emptyFile,emptyFile+".legacy").SequenceEqual([""]),"explicit creation is the only action that adds the empty note");
                    Click(remove);Click(confirm);Await(LocalNoteStore.Flush());Idle();Layout(empty,"empty-after-delete");
                    Check(index.Items.Count==0&&editor.Text==""&&!editor.IsEnabled&&NoteBook.Read(emptyFile,emptyFile+".legacy").Length==0,
                        "explicit deletion of last entry leaves truly empty store");
                    root.Child=null;
                }
                Await(LocalNoteStore.Flush());Idle();

                string corruptFile=Path.Combine(folder.FullName,key+"-corrupt.json");
                File.WriteAllText(corruptFile,"synthetic invalid JSON");
                using(var broken=new NoteBook(corruptFile,true))
                {
                    var retry=Field<Button>(broken,"retry");var add=Field<Button>(broken,"add");var editor=Field<TextBox>(broken,"editor");
                    try{Load(broken);}catch(System.Text.Json.JsonException){Idle();}
                    Layout(broken,"open-failed");
                    Check(broken.PresentationState==NoteBook.NoteVisualState.OpenFailed&&retry.IsEnabled&&!add.IsEnabled&&!editor.IsEnabled&&
                        File.ReadAllText(corruptFile)=="synthetic invalid JSON","actual invalid file fails closed, no destructive recovery or fabricated notes");
                    NoteBook.Write(corruptFile,[first]);
                    Click(retry);Await(LocalNoteStore.Flush());Idle();
                    Check(broken.PresentationState==NoteBook.NoteVisualState.Ready&&editor.Text==first&&add.IsEnabled&&retry.Visibility==Visibility.Collapsed,
                        "explicit retry open succeeds after isolated source is repaired");
                    root.Child=null;
                }
                Await(LocalNoteStore.Flush());Idle();
            }
            Check(Await(ManualNoteDrafts.FlushAsync()),"all fixture drafts durable and no dirty storage remains");
            Console.WriteLine($"OK {checks} Parallel notes checks (isolated synthetic files, no actual notes)");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prior);
            foreach(var file in folder.GetFiles())file.Delete();
            folder.Delete();
        }
        ParallelPinnedNotesCheck.Run();
    }
}
