using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Voice;
using WinNotch.Widgets;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using ListBox=System.Windows.Controls.ListBox;
using Point=System.Windows.Point;

// The actual Tools tab mounts its own NoteBook, with a temporary synthetic
// store. No HWND, activation, real keyboard or user clipboard is used. A
// routed pointer-down checks the list selection path even when OS keyboard
// focus cannot be obtained; native focus admission is a separate shell gate.
internal static class ParallelPinnedNotesCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks,geometryChecks;
    static T Field<T>(NoteBook book,string name)=>(T)typeof(NoteBook).GetField(name,Hidden)!.GetValue(book)!;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Pinned Notes: "+label);checks++;Console.WriteLine("OK pinned Notes "+label);}
    static void CheckGeometry(bool success,string label)
    {if(!success)throw new InvalidOperationException("Pinned Notes viewport: "+label);geometryChecks++;Console.WriteLine("OK pinned Notes viewport "+label);}
    static void Wait(Task task)
    {
        var bounded=task.WaitAsync(TimeSpan.FromSeconds(15));var dispatcher=Dispatcher.CurrentDispatcher;
        var frame=new DispatcherFrame();
        _=bounded.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        if(!bounded.IsCompleted)Dispatcher.PushFrame(frame);
        bounded.GetAwaiter().GetResult();
    }
    static void Idle()=>Wait(Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task);
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    static T? Descendant<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(Descendant<T>(VisualTreeHelper.GetChild(root,i)) is {} result)return result;
        return null;
    }
    static void CheckSelectionVisible(ListBox index,string label)
    {
        // Check the real content viewport once the actual deferred reveal and
        // layout have settled. Selection alone is not evidence that the new
        // row was scrolled into the visible region.
        Idle();index.UpdateLayout();Idle();index.UpdateLayout();
        var viewport=Descendant<ScrollContentPresenter>(index)??throw new InvalidOperationException("Missing note viewport");
        var row=index.ItemContainerGenerator.ContainerFromIndex(index.SelectedIndex) as FrameworkElement;
        CheckGeometry(row!=null,"selected row container generated "+label);
        var bounds=row!.TransformToAncestor(viewport).TransformBounds(new Rect(row.RenderSize));
        CheckGeometry(bounds.Top>=-1&&bounds.Bottom<=viewport.ActualHeight+1,
            $"selected row completely inside actual list viewport {label}: {bounds.Top:0.##}/{bounds.Bottom:0.##} of {viewport.ActualHeight:0.##}");
    }
    static void Render(Capsule shell,string phase,bool portrait,double dpi)
    {
        typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(
            null,[shell,"pinned-notes-"+phase,portrait,dpi,null]);
    }
    static void Capture(Capsule shell,string phase,bool portrait,double dpi)
    {
        // The first pass arranges the detached shell at the actual DPI.
        // Selection reveal is intentionally queued until layout; preserve only
        // a second image after the dispatcher has completed that request.
        Render(shell,phase,portrait,dpi);Idle();Render(shell,phase,portrait,dpi);
        Idle();
    }
    static void PointerSelect(ListBox list,int target,Capsule shell,string phase,bool portrait,double dpi)
    {
        // Generate the real row at the desired scroll position. The
        // actual routed preview pointer event originates at its content.
        list.ScrollIntoView(list.Items[target]);Render(shell,phase,portrait,dpi);Idle();
        list.UpdateLayout();
        var row=(ListBoxItem)(list.ItemContainerGenerator.ContainerFromIndex(target)??throw new InvalidOperationException("Missing native note row"));
        var content=(UIElement)row.Content;
        content.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent,Source=content});
        Idle();Capture(shell,phase,portrait,dpi);
    }
    static void Load(NoteBook book)
    {
        book.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent,book));
        Wait(LocalNoteStore.Flush());Idle();
    }
    internal static void Run()
    {
        checks=geometryChecks=0;bool oldLanguage=Ui.English;
        var application=System.Windows.Application.Current;
        var oldShutdown=application?.ShutdownMode;
        if(application!=null)application.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder=Directory.CreateTempSubdirectory("WinNotch-pinned-notes-fixture-");
        try
        {
            foreach(bool en in new[]{true,false})
            foreach(bool portrait in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                string key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
                string file=Path.Combine(folder.FullName,key+".json");
                string first="Fixture first\nText", second="Fixture second\nText", inserted="New note\nNonempty unsaved body";
                NoteBook.Write(file,[first,second]);
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    shell.CapsuleMode=CapsuleStyle.Notch;
                    shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,StartupSection:Capsule.CompactTab.Tools));
                    shell.Toggle();var tools=shell.Tools;
                    shell.PersistUtilityPin=_=>Task.FromResult(true);
                    tools.PinnedViewFactory=pin=>pin==PinnedUtility.Notes?new NoteBook(file,true):throw new InvalidOperationException("unexpected fixture pin");
                    Wait(tools.RequestPinAsync(PinnedUtility.Notes));tools.EnsurePinnedView();
                    var book=(NoteBook)shell.ActiveUtilityView!;Load(book);Capture(shell,key+"-loaded",portrait,dpi);
                    var editor=Field<TextBox>(book,"editor");var index=Field<ListBox>(book,"index");
                    var add=Field<Button>(book,"add");var delete=Field<Button>(book,"remove");var confirm=Field<Button>(book,"confirmDelete");
                    Check(index.Items.Count==2&&index.SelectedIndex==0&&editor.Text==first&&editor.IsEnabled&&!editor.IsReadOnly,
                        $"native Tools pin opens genuine editable temporary Notes {key}; count={index.Items.Count}, sel={index.SelectedIndex}, enabled={editor.IsEnabled}, state={book.PresentationState}, mounted={ReferenceEquals(shell.ActiveUtilityView,book)}");
                    Click(add);Capture(shell,key+"-new-empty",portrait,dpi);
                    Check(index.Items.Count==3&&index.SelectedIndex==2&&editor.Text==""&&editor.IsEnabled&&!editor.IsReadOnly,
                        "New note selects empty editable row without changing earlier content "+key);
                    CheckSelectionVisible(index,key+"-new-empty");
                    var watermark=(TextBlock)editor.Template.FindName("Watermark",editor);
                    Check(watermark.Visibility==Visibility.Visible&&watermark.Text==InputField.GetPlaceholder(editor)&&watermark.Text.Length>0,
                        "native shared watermark is visible for new note "+key);
                    var watermarkOrigin=watermark.TranslatePoint(new Point(),editor);
                    PointerSelect(index,0,shell,key+"-select-old",portrait,dpi);
                    Check(index.SelectedIndex==0&&editor.Text==first,
                        "pointer selection after an empty new note works without a keyboard-focus lease "+key);
                    CheckSelectionVisible(index,key+"-select-old");
                    PointerSelect(index,2,shell,key+"-return-empty",portrait,dpi);
                    Check(index.SelectedIndex==2&&editor.Text=="","empty note can be revisited rather than forcing deletion "+key);
                    CheckSelectionVisible(index,key+"-return-empty");
                    editor.AppendText(inserted);Capture(shell,key+"-draft-text",portrait,dpi);
                    var firstCaret=editor.GetRectFromCharacterIndex(0);
                    Check(watermark.Visibility==Visibility.Collapsed&&!firstCaret.IsEmpty&&
                          Math.Abs(watermarkOrigin.X-firstCaret.Left)<3&&Math.Abs(watermarkOrigin.Y-firstCaret.Top)<3,
                        "shared watermark and typed caret use matching native text lane "+key);
                    PointerSelect(index,1,shell,key+"-leave-new-text",portrait,dpi);
                    Check(index.SelectedIndex==1&&editor.Text==second,"switch preserves selected prior text + staged new draft "+key);
                    PointerSelect(index,2,shell,key+"-return-draft",portrait,dpi);
                    Check(editor.Text==inserted,"nonempty unsaved draft restored exactly after selection change "+key);
                    CheckSelectionVisible(index,key+"-return-draft");
                    Click(delete);Check(book.DeleteConfirmationOpen,"real delete requires confirmation "+key);
                    PointerSelect(index,0,shell,key+"-cancel-delete-select",portrait,dpi);
                    Check(!book.DeleteConfirmationOpen&&index.SelectedIndex==0&&index.Items.Count==3&&editor.Text==first,
                        "selecting another row cancels previous delete; no unintended deletion "+key);
                    PointerSelect(index,1,shell,key+"-delete-second",portrait,dpi);Click(delete);Click(confirm);
                    Check(index.Items.Count==2&&index.SelectedIndex==1&&editor.Text==inserted,"confirmed delete picks valid surviving row "+key);
                    CheckSelectionVisible(index,key+"-after-delete");
                    PointerSelect(index,0,shell,key+"-after-delete",portrait,dpi);
                    Check(index.SelectedIndex==0&&editor.Text==first,"selection still works immediately after delete "+key);
                    Wait(NoteBook.Flush(book));Wait(LocalNoteStore.Flush());
                    Check(NoteBook.Read(file,file+".legacy").SequenceEqual(new[]{first,inserted}),"durable synthetic file contains exactly preserved drafts "+key);
                    shell.Toggle();Check(!shell.Expanded&&tools.ActivePinnedView==null,"collapse retires Notes editor "+key);
                    shell.OpenCollapsedSection(Capsule.CompactTab.Tools);
                    var reopened=(NoteBook)shell.ActiveUtilityView!;Load(reopened);Capture(shell,key+"-reopen",portrait,dpi);
                    Check(!ReferenceEquals(reopened,book)&&Field<ListBox>(reopened,"index").Items.Count==2,
                        "reopened actual pinned Notes restores stored rows "+key);
                    Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual desktop HWND or input hook "+key);
                }
                finally{shell.Close();Wait(LocalNoteStore.Flush());}
            }
        }
        finally
        {
            Ui.Apply(new ResourceDictionary(),oldLanguage);Wait(LocalNoteStore.Flush());
            foreach(var file in folder.GetFiles())file.Delete();folder.Delete();SynchronizationContext.SetSynchronizationContext(prior);
            if(application!=null&&oldShutdown.HasValue)application.ShutdownMode=oldShutdown.Value;
        }
        Console.WriteLine($"OK {checks} pinned Notes actual route checks (synthetic WPF event, not native keyboard focus)");
        Console.WriteLine($"OK {geometryChecks} pinned Notes selected viewport checks (synthetic WPF after dispatcher layout)");
    }
}
