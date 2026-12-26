using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

internal sealed class Agenda(string? file = null)
{
    internal record Entry(Guid Id, DateTime Start, string Title);
    readonly string path = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "calendar.json");
    readonly SemaphoreSlim gate = new(1,1);
    internal Task<Entry[]> Read() => Change(null, null);
    internal Task<Entry[]> Add(DateTime time, string title) => Change(new Entry(Guid.NewGuid(), time, title), null);
    internal Task<Entry[]> Remove(Guid id) => Change(null, id);

    async Task<Entry[]> Change(Entry? item, Guid? remove)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                List<Entry> entries = File.Exists(path) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path))
                    ?? throw new InvalidDataException() : [];
                if (item != null) entries.Add(item);
                if (remove != null) entries.RemoveAll(e => e.Id == remove);
                if (item != null || remove != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(entries));
                    File.Move(path + ".tmp", path, true);
                }
                return entries.OrderBy(e => e.Start).ToArray();
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
