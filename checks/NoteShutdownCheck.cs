using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WinNotch.Voice;
using WinNotch.Widgets;
using WinNotch.Windowing;
using TextBox=System.Windows.Controls.TextBox;

internal static class NoteShutdownCheck
{
    static int checks;
    static void Check(bool state,string label)
    {
        if(!state)throw new InvalidOperationException(label);
        checks++;Console.WriteLine("OK notes shutdown "+label);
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
    static T Field<T>(NoteBook book,string name)=> (T)typeof(NoteBook).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(book)!;
    static NoteBook Open(string file)
    {
        var book=new NoteBook(file);
        book.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Await(LocalNoteStore.Flush());Idle();
        Check(Field<TextBox>(book,"editor").IsEnabled,"detached actual editor loaded isolated data");
        return book;
    }
    static void Drop(NoteBook book)
    {
        book.Dispose();
        // Full pending FIFO may fail; prove the next successful job is not
        // evidence that the earlier draft was saved.
        try{Await(LocalNoteStore.Flush());}catch(IOException){}catch(UnauthorizedAccessException){}
        Await(LocalNoteStore.Queue(()=>true));Idle();
    }

    sealed class NoDisplays:IMonitorLayoutAdapter
    {
        public MonitorTopology Read()=>throw new InvalidOperationException("No monitor query in this fixture.");
        public void Validate(MonitorTopology expected,MonitorTopology desired)=>throw new InvalidOperationException("No display validation.");
        public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist)=>throw new InvalidOperationException("No display write.");
    }

    internal static void Run()
    {
        checks=0;
        var folder=Directory.CreateTempSubdirectory("WinNotch-note-shutdown-check-");
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            string file=Path.Combine(folder.FullName,"notes.json"),legacy=file+".legacy";
            File.WriteAllText(file,"[\"durable old\"]");
            using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                using(var book=Open(file))
                {
                    var editor=Field<TextBox>(book,"editor");
                    Check(editor.Text=="durable old","initial durable fixture note");
                    editor.Text="unsaved synthetic draft";
                    // Original 47b7703 returned successful void Flush here
                    // despite failed atomic replacement and UI-only dirty=true.
                    Check(!Await(NoteBook.Flush(book)) && editor.Text=="unsaved synthetic draft" &&
                        LocalNoteStore.Read(file,legacy).SequenceEqual(["durable old"]),
                        "failed write refuses Flush success and retains exact edit");
                    Drop(book);
                }
                Check(!Await(NoteBook.Flush(null)) && LocalNoteStore.Read(file,legacy).SequenceEqual(["durable old"]),
                    "closed failed draft survives later successful FIFO task; exit still refused");
                using(var reopened=Open(file))
                {
                    Check(Field<TextBox>(reopened,"editor").Text=="unsaved synthetic draft" &&
                        Field<System.Windows.Controls.TextBlock>(reopened,"state").Text.Contains("Ctrl+S"),
                        "reopening after failed close exposes exact pending text and retry action");
                    Field<TextBox>(reopened,"editor").Text="latest synthetic draft";
                    Drop(reopened);
                }
                Check(!Await(NoteBook.Flush(null)),"newer closed revision remains pending while destination is locked");
            }
            using(var reopened=Open(file))
            {
                Check(Field<TextBox>(reopened,"editor").Text=="latest synthetic draft",
                    "reopen retains latest dirty revision, not old saved or stale earlier draft");
                Check(Await(NoteBook.Flush(reopened)) && LocalNoteStore.Read(file,legacy).SequenceEqual(["latest synthetic draft"]),
                    "retry writes latest pending revision exactly once after path recovers");
                Drop(reopened);
            }
            Check(Await(NoteBook.Flush(null)),"closed successfully committed draft no longer blocks exit");

            // The real store serializes old queued writes and later edits.
            var opened=Await(ManualNoteDrafts.OpenAsync(file,legacy));
            ManualNoteDrafts.Stage(opened.Document,["queued older"]);
            var unblock=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var barrier=LocalNoteStore.QueueAsync(()=>unblock.Task);
            var queuedOld=ManualNoteDrafts.CommitAsync(opened.Document);
            ManualNoteDrafts.Stage(opened.Document,["queued latest"]);
            ManualNoteDrafts.Close(opened.Document);
            Check(!queuedOld.IsCompleted,"queued older save held behind deterministic FIFO barrier");
            unblock.SetResult(true);Await(barrier);
            Check(Await(queuedOld) && Await(ManualNoteDrafts.FlushAsync()) &&
                LocalNoteStore.Read(file,legacy).SequenceEqual(["queued latest"]),
                "older queued job cannot overwrite newer staged snapshot");

            // If disk was modified outside this editor, refuse destructive
            // replacement and preserve typed text in memory until retry.
            opened=Await(ManualNoteDrafts.OpenAsync(file,legacy));
            ManualNoteDrafts.Stage(opened.Document,["manual conflict draft"]);
            ManualNoteDrafts.Close(opened.Document);
            File.WriteAllText(file,"[\"external fixture change\"]");
            Check(!Await(ManualNoteDrafts.FlushAsync()) && LocalNoteStore.Read(file,legacy).SequenceEqual(["external fixture change"]),
                "changed durable base is not overwritten by stale editor draft");
            opened=Await(ManualNoteDrafts.OpenAsync(file,legacy));
            Check(opened.Unsaved && opened.Items.SequenceEqual(["manual conflict draft"]),"conflict preserves exact pending text");
            ManualNoteDrafts.Close(opened.Document);
            File.WriteAllText(file,"[\"queued latest\"]");
            Check(Await(ManualNoteDrafts.FlushAsync()) && LocalNoteStore.Read(file,legacy).SequenceEqual(["manual conflict draft"]),
                "conflict resolves safely after matching base recovered");

            // A local dictation append cannot erase a retained manual edit.
            opened=Await(ManualNoteDrafts.OpenAsync(file,legacy));
            ManualNoteDrafts.Stage(opened.Document,["manual before speech"]);
            ManualNoteDrafts.Close(opened.Document);
            VoiceNote.FinishedNote failed;
            using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                failed=Await(VoiceNote.Complete(Task.FromResult("synthetic voice"),default,file,legacy));
                Check(failed.SaveError!=null && failed.Text=="synthetic voice" &&
                    LocalNoteStore.Read(file,legacy).SequenceEqual(["manual conflict draft"]),
                    "failed pending manual commit also retains speech, no duplicate fallback or overwrite");
            }
            var saved=Await(VoiceNote.Complete(Task.FromResult(failed.Text),default,file,legacy));
            Check(saved.Saved is {InVault:false} && LocalNoteStore.Read(file,legacy).SequenceEqual(["manual before speech","synthetic voice"]),
                "retry commits pending editor first, single dictation append preserves both");
            Check(Await(ManualNoteDrafts.FlushAsync()),"dictation FIFO completion clears only acknowledged manual revision");

            // Real detached Notes view + ordinary shutdown coordinator with
            // no display/mic/process operations. A failed manual commit must
            // abort the permit so user can edit/retry again.
            using(var book=Open(file))
            {
                var editor=Field<TextBox>(book,"editor");
                editor.Text="exit draft";
                var layout=new MonitorLayoutController(new NoDisplays());
                var shutdown=new WinNotch.ShutdownCoordinator(layout,blockNoteEditing:NoteBook.BlockEditingForShutdown);
                using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var declined=Await(shutdown.PrepareAsync(()=>NoteBook.Flush(book),attempt=>attempt.Lease!=null));
                    Check(declined==null && !shutdown.InProgress && !layout.ShutdownInProgress &&
                        !ManualNoteDrafts.InputBlocked && !editor.IsReadOnly && editor.Text=="exit draft",
                        "failed note flush denies quit/update permit and releases editing gates for retry");
                }

                // Block the storage queue while starting exit. It must not
                // report success while a write is unconfirmed or admit edits.
                unblock=new(TaskCreationOptions.RunContinuationsAsynchronously);
                barrier=LocalNoteStore.QueueAsync(()=>unblock.Task);
                var prepare=shutdown.PrepareAsync(()=>NoteBook.Flush(book),attempt=>attempt.Lease!=null);
                Idle();
                Check(!prepare.IsCompleted && ManualNoteDrafts.InputBlocked && editor.IsReadOnly &&
                    !Field<System.Windows.Controls.Button>(book,"add").IsEnabled,
                    "exit waits for unconfirmed FIFO and blocks new editor input/actions");
                unblock.SetResult(true);Await(barrier);
                using(var permit=Await(prepare))
                {
                    Check(permit!=null && ManualNoteDrafts.InputBlocked && shutdown.InProgress &&
                        LocalNoteStore.Read(file,legacy).SequenceEqual(["exit draft","synthetic voice"]),
                        "retry succeeds before permit, gate held through actual handoff");
                }
                Check(!ManualNoteDrafts.InputBlocked && !editor.IsReadOnly && !shutdown.InProgress,
                    "aborted updater handoff releases note input gate");
                Drop(book);
            }
            Check(Await(ManualNoteDrafts.FlushAsync()) && !folder.GetFiles("*.tmp",SearchOption.AllDirectories).Any(),
                "all fixture edits committed, no new recovery or temporary files retained");
            Console.WriteLine($"OK {checks} notes shutdown checks (synthetic, no actual file/user data)");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prior);
            folder.Delete(true);
        }
    }
}
