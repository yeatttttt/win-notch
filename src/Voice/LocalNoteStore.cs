using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WinNotch.Voice;

// One FIFO for Notes editor snapshots and dictation. Queue the whole commit
// (including a vault attempt), so opening Notes while a stopped recording is
// finishing cannot load an older snapshot and later overwrite the append.
internal static class LocalNoteStore
{
    static readonly object gate = new();
    static Task tail = Task.CompletedTask;
    internal static string FilePath => Path.Combine(ObsidianNotes.DataFolder, "notes.json");
    internal static string LegacyPath => Path.Combine(ObsidianNotes.DataFolder, "note.txt");

    internal static Task<T> QueueAsync<T>(Func<Task<T>> work)
    {
        lock (gate)
        {
            var next = tail.ContinueWith(_ => work(), System.Threading.CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            tail = next;
            return next;
        }
    }

    internal static Task<T> Queue<T>(Func<T> work) => QueueAsync(() => Task.FromResult(work()));
    internal static Task Flush() { lock (gate) return tail; }

    internal static string[] Read(string file, string legacy)
    {
        string json;
        try { json = System.IO.File.ReadAllText(file); }
        catch (FileNotFoundException) { return ReadLegacy(legacy); }
        catch (DirectoryNotFoundException) { return ReadLegacy(legacy); }
        var values = JsonSerializer.Deserialize<string[]>(json);
        if (values == null || values.Any(value => value == null))
            throw new InvalidDataException(Ui.Pick("Некорректный файл заметок.", "Invalid notes file."));
        return values;
    }

    static string[] ReadLegacy(string file)
    {
        try { return [System.IO.File.ReadAllText(file)]; }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    internal static void Write(string file, string[] items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        AtomicText(file, JsonSerializer.Serialize(items), overwrite: true);
    }

    // Only called inside the storage queue. Preserve the legacy note and every
    // existing string (including deliberate blank notes); no destructive repair.
    internal static void Append(string file, string legacy, string transcript)
    {
        ManualNoteDrafts.BeforeAppend(file);
        Write(file, [.. Read(file, legacy), transcript]);
    }

    internal static void AtomicText(string path, string content, bool overwrite)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        bool committed = false, owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write(content);
            }
            System.IO.File.Move(temp, path, overwrite);
            committed = true;
        }
        finally
        {
            // Cleanup failure must never turn a successful move into a retry.
            if (owned && !committed)
            {
                try { System.IO.File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
