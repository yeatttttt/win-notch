using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;

namespace WinNotch.Voice;

// One in-memory uncommitted manual editor document per local notes file.
// Editors and dictation share the existing FIFO. Closing a WPF view must not
// destroy the only copy of a dirty draft; only a verified write clears it.
// The state is intentionally not a new disk format or a hidden recovery file.
internal static class ManualNoteDrafts
{
    static readonly object gate=new();
    static readonly Dictionary<string,Document> documents=new(StringComparer.OrdinalIgnoreCase);
    static int inputBlocks;
    internal static bool InputBlocked { get { lock(gate)return inputBlocks!=0; } }
    internal static event Action? AdmissionChanged;
    static void NotifyAdmission()
    {
        if(AdmissionChanged is not { } subscribers)return;
        foreach(Action subscriber in subscribers.GetInvocationList())
            try{subscriber();}catch(Exception){}
    }

    internal static IDisposable BlockInput()
    {
        lock(gate)inputBlocks++;
        NotifyAdmission();
        return new InputLease(()=>{
            lock(gate)inputBlocks--;
            NotifyAdmission();
        });
    }
    sealed class InputLease(Action release):IDisposable
    {
        Action? onDispose=release;
        public void Dispose()=>Interlocked.Exchange(ref onDispose,null)?.Invoke();
    }

    internal sealed class Document(string file,string legacy,string[] items)
    {
        internal readonly string File=file;
        internal readonly string Legacy=legacy;
        internal string[] Saved=items.ToArray();
        internal string[] Items=items.ToArray();
        internal long Revision, SavedRevision;
        internal bool Open=true;
        internal bool Dirty=>Revision!=SavedRevision;
    }
    internal sealed record Opened(Document Document,string[] Items,bool Unsaved);

    static bool IsCurrent(Document doc)=>documents.TryGetValue(doc.File,out var current) && ReferenceEquals(current,doc);
    static void ReleaseClean(Document doc)
    {
        if(!doc.Open && !doc.Dirty && IsCurrent(doc))documents.Remove(doc.File);
    }

    internal static Task<Opened> OpenAsync(string file,string legacy)
    {
        file=Path.GetFullPath(file);legacy=Path.GetFullPath(legacy);
        return LocalNoteStore.Queue(()=>
        {
            lock(gate)
            {
                if(documents.TryGetValue(file,out var cached))
                {
                    if(cached.Open)throw new IOException("Notes editor is already open.");
                    if(cached.Dirty)
                    {
                        cached.Open=true;
                        return new Opened(cached,cached.Items.ToArray(),true);
                    }
                    documents.Remove(file);
                }
            }
            // Only on the FIFO worker; no I/O while the UI admission lock is held.
            var items=LocalNoteStore.Read(file,legacy);
            var doc=new Document(file,legacy,items);
            lock(gate)documents.Add(file,doc);
            return new Opened(doc,doc.Items.ToArray(),false);
        });
    }

    internal static bool IsDirty(Document doc){lock(gate)return doc.Dirty;}
    // Synchronous final handoff check. InputBlocked guards ordinary UI input,
    // but an already delivered TextChanged can still stage a newer revision.
    // Never equate an earlier successful FIFO completion with the current draft.
    internal static bool HasPendingDirty { get { lock(gate)return documents.Values.Any(d=>d.Dirty); } }

    // Staging is synchronous memory only (on each actual edit before debounce).
    // Input blocking is a UI admission control, not a reason to discard a
    // change already delivered by WPF. Any last delivered text is retained.
    internal static void Stage(Document doc,string[] snapshot)
    {
        lock(gate)
        {
            if(!doc.Open || !IsCurrent(doc))throw new InvalidOperationException("Notes editor has closed.");
            if(doc.Items.SequenceEqual(snapshot))return;
            doc.Items=snapshot.ToArray();
            doc.Revision++;
        }
    }

    internal static Task<bool> CommitAsync(Document doc)=>LocalNoteStore.Queue(()=>Commit(doc));
    static bool Commit(Document doc)
    {
        string[] expected, snapshot;
        long revision;
        lock(gate)
        {
            if(!doc.Dirty)return true;
            if(!IsCurrent(doc))throw new IOException("Notes editor state changed; draft not saved.");
            expected=doc.Saved; snapshot=doc.Items; revision=doc.Revision;
        }
        // Refuse to overwrite a changed, corrupted, inaccessible on-disk base.
        // Dictation also uses the FIFO and cannot race this read+atomic write.
        if(!LocalNoteStore.Read(doc.File,doc.Legacy).SequenceEqual(expected))
            throw new IOException("Notes changed on disk; draft not saved.");
        LocalNoteStore.Write(doc.File,snapshot);
        lock(gate)
        {
            // A newer edit may have arrived while this write was in progress.
            // Advance only the acknowledged revision, retaining the newest data.
            doc.Saved=snapshot;
            doc.SavedRevision=revision;
            ReleaseClean(doc);
            return !doc.Dirty;
        }
    }

    internal static void Close(Document doc)
    {
        lock(gate)
        {
            if(!IsCurrent(doc))return;
            doc.Open=false;
            ReleaseClean(doc);
        }
    }

    // Called at the end of the existing FIFO, including earlier failing jobs.
    // Retry every retained draft, even if the editor was closed and a newer
    // unrelated FIFO operation succeeded. A timeout/fault is never "saved".
    internal static Task<bool> FlushAsync()=>LocalNoteStore.Queue(()=>
    {
        Document[] pending;
        lock(gate)pending=documents.Values.Where(d=>d.Dirty).ToArray();
        bool success=true;
        foreach(var doc in pending)
        {
            try{if(!Commit(doc))success=false;}
            catch(Exception){success=false;}
        }
        lock(gate)return success && documents.Values.All(d=>!d.Dirty);
    });

    // Dormant v2 migration must not write an old pending draft or omit it.
    // Caller is on the existing FIFO; no change to ordinary editor behavior.
    internal static void AssertMigrationAvailable(string file)
    {
        lock(gate)
            if(documents.TryGetValue(Path.GetFullPath(file),out var doc) && (doc.Open || doc.Dirty))
                throw new IOException("Close and save the legacy Notes editor before migration.");
    }

    // Called exclusively inside the shared FIFO before a local voice append.
    // Finish a closed editor's pending commit first, or fail the voice append
    // so the existing dictation session retains its transcript for retry.
    // An open editor must not be changed behind its in-memory baseline.
    internal static void BeforeAppend(string file)
    {
        Document? doc;
        lock(gate)
        {
            documents.TryGetValue(Path.GetFullPath(file),out doc);
            if(doc is {Open:true})throw new IOException("Close Notes before saving dictation.");
        }
        if(doc!=null && !Commit(doc))throw new IOException("Manual notes are not saved yet.");
    }
}
