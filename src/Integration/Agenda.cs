using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace WinNotch.Integration;

internal sealed class Agenda(string? file = null)
{
    internal enum EventStatus { Future, Ongoing, Ended }

    // Floating local calendar times, not UTC instants. Old entries with no
    // duration remain points (End == null), not invented 30/60-minute events.
    // End is exclusive. For all-day spans Start/End are civil midnights.
    internal record Entry(Guid Id, DateTime Start, string Title, DateTime? End = null, bool AllDay = false)
    {
        internal DateOnly FirstDay => DateOnly.FromDateTime(Start);
        internal DateOnly LastDay => DateOnly.FromDateTime(End?.AddTicks(-1) ?? Start);
        internal int DayCount => LastDay.DayNumber - FirstDay.DayNumber + 1;
        internal bool IsMultiDay => DayCount > 1;
        internal TimeSpan? Duration => AllDay ? null : End - Start;

        internal bool Covers(DateOnly day) => day >= FirstDay && day <= LastDay;

        // A point has no ongoing interval. All-day deliberately has no status
        // label. Comparing civil wall clocks keeps date-only events independent
        // of a machine's UTC offset, travel and DST day length.
        internal EventStatus? StatusAt(DateTime localNow)
        {
            if (AllDay) return null;
            if (localNow.Kind == DateTimeKind.Utc)
                throw new ArgumentException("Expected a local calendar time.", nameof(localNow));
            if (localNow < Start) return EventStatus.Future;
            return End is DateTime end && localNow < end ? EventStatus.Ongoing : EventStatus.Ended;
        }

        internal EventStatus? StatusAt(DateTimeOffset now, TimeZoneInfo zone) =>
            StatusAt(TimeZoneInfo.ConvertTime(now, zone).DateTime);

        internal DaySegment? SegmentOn(DateOnly day) => Covers(day) ?
            new(this, day, day == FirstDay, day == LastDay, day.DayNumber - FirstDay.DayNumber + 1) : null;
    }

    // Both flags reflect the real event boundaries, even at the edge of a
    // displayed month/week. Id stays stable across all visible day segments.
    internal record DaySegment(Entry Event, DateOnly Day, bool StartsHere, bool EndsHere, int DayNumber);
    internal record DayProjection(DateOnly Day, DaySegment[] Segments);

    internal static DaySegment[] ProjectDay(IEnumerable<Entry> entries, DateOnly day) =>
        ProjectDays(entries, day, 1)[0].Segments;

    // Project only the visible grid, never enumerate all days of long events.
    internal static DayProjection[] ProjectDays(IEnumerable<Entry> entries, DateOnly first, int dayCount)
    {
        if (dayCount is < 1 or > 42 || dayCount - 1 > DateOnly.MaxValue.DayNumber - first.DayNumber)
            throw new ArgumentOutOfRangeException(nameof(dayCount));
        var last = first.AddDays(dayCount - 1);
        var visible = entries.Where(e => e.FirstDay <= last && e.LastDay >= first)
            .OrderBy(e => !e.AllDay).ThenBy(e => e.Start).ThenBy(e => e.Id).ToArray();
        var result = new DayProjection[dayCount];
        for (int i = 0; i < dayCount; i++)
        {
            var day = first.AddDays(i);
            result[i] = new(day, visible.Select(e => e.SegmentOn(day)).OfType<DaySegment>().ToArray());
        }
        return result;
    }

    // Keep calendar.json in the original three-property format. A rollback to a
    // previous binary may add/delete point entries without erasing span metadata.
    // The companion contains no titles; it is joined by Id AND original Start.
    // An unmatched metadata record can never create an event by itself.
    sealed record StoredEntry(
        [property: JsonRequired] Guid Id,
        [property: JsonRequired] DateTime Start,
        [property: JsonRequired] string Title);
    sealed record SpanMetadata(
        [property: JsonRequired] Guid Id,
        [property: JsonRequired] DateTime Start,
        [property: JsonRequired] DateTime End,
        [property: JsonRequired] bool AllDay);

    readonly string path = Path.GetFullPath(file ?? DefaultFile());
    string SpansPath => Path.ChangeExtension(path, ".spans.json");
    readonly SemaphoreSlim gate = new(1,1);

    static string DefaultFile()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local))
            throw new IOException("Local calendar directory is unavailable.");
        return Path.Combine(local, "WinNotch", "calendar.json");
    }

    internal Task<Entry[]> Read() => Change(null, null);
    internal Task<Entry[]> Add(DateTime time, string title) => Change(
        new Entry(Guid.NewGuid(), time, Title(title)), null);
    internal Task<Entry[]> Remove(Guid id) => Change(null, id);

    internal Task<Entry[]> AddTimed(DateTime start, DateTime end, string title)
    {
        start = Civil(start);
        end = Civil(end);
        if (end <= start) throw new ArgumentOutOfRangeException(nameof(end), "End must be after start.");
        return Change(new Entry(Guid.NewGuid(), start, Title(title), end), null);
    }

    internal Task<Entry[]> AddDuration(DateTime start, TimeSpan duration, string title)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        start = Civil(start);
        return AddTimed(start, start.Add(duration), title);
    }

    // UI dates are inclusive. Persist the next civil midnight as exclusive End.
    internal Task<Entry[]> AddAllDay(DateOnly first, DateOnly lastInclusive, string title)
    {
        if (lastInclusive < first || lastInclusive == DateOnly.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(lastInclusive));
        return Change(new Entry(Guid.NewGuid(), first.ToDateTime(TimeOnly.MinValue), Title(title),
            lastInclusive.AddDays(1).ToDateTime(TimeOnly.MinValue), AllDay: true), null);
    }

    static DateTime Civil(DateTime value) => value.Kind == DateTimeKind.Utc
        ? throw new ArgumentException("Expected a local calendar time.", nameof(value))
        : DateTime.SpecifyKind(value, DateTimeKind.Unspecified);

    static string Title(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Title is required.", nameof(value));
        return value;
    }

    static List<T> Load<T>(string file)
    {
        // Permission/transient I/O/invalid JSON are not a missing file. Never
        // silently replace a recoverable calendar with an empty list.
        string json;
        try { json = File.ReadAllText(file); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        return JsonSerializer.Deserialize<List<T>>(json) ?? throw new InvalidDataException("Invalid calendar.");
    }

    static void Save<T>(string file, List<T> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(values));
            File.Move(temporary, file, true);
        }
        finally
        {
            // Cleanup can never mask the actual save outcome.
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static void Validate(List<StoredEntry> entries, List<SpanMetadata> spans)
    {
        var ids = new HashSet<Guid>();
        foreach (var e in entries)
            if (e == null || e.Id == Guid.Empty || e.Title == null || !ids.Add(e.Id))
                throw new InvalidDataException("Invalid calendar entries.");
        ids.Clear();
        foreach (var s in spans)
            if (s == null || s.Id == Guid.Empty || !ids.Add(s.Id) || s.End <= s.Start ||
                s.Start.Kind != DateTimeKind.Unspecified || s.End.Kind != DateTimeKind.Unspecified ||
                (s.AllDay && (s.Start.TimeOfDay != TimeSpan.Zero || s.End.TimeOfDay != TimeSpan.Zero)))
                throw new InvalidDataException("Invalid calendar spans.");
    }

    static Entry Merge(StoredEntry row, Dictionary<Guid, SpanMetadata> metadata) =>
        metadata.TryGetValue(row.Id, out var span) && row.Start == span.Start
            ? new(row.Id, row.Start, row.Title, span.End, span.AllDay)
            : new(row.Id, row.Start, row.Title);

    async Task<Entry[]> Change(Entry? item, Guid? remove)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var entries = Load<StoredEntry>(path);
                var spans = Load<SpanMetadata>(SpansPath);
                Validate(entries, spans);
                if (item != null)
                {
                    if (item.End is DateTime end)
                    {
                        // Metadata first, base row last: a failed/interrupted
                        // base commit leaves an invisible orphan, never a fake
                        // point event or a partially written visible interval.
                        spans.Add(new(item.Id, item.Start, end, item.AllDay));
                        Save(SpansPath, spans);
                    }
                    entries.Add(new(item.Id, item.Start, item.Title));
                    Save(path, entries);
                }
                if (remove != null)
                {
                    if (entries.RemoveAll(e => e.Id == remove) > 0) Save(path, entries);
                    if (spans.RemoveAll(s => s.Id == remove) > 0)
                    {
                        // Base removal is the commit. If sidecar cleanup is
                        // interrupted, the unmatched id is harmless; a repeated
                        // Remove can retry cleanup without restoring anything.
                        try { Save(SpansPath, spans); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                var byId = spans.ToDictionary(s => s.Id);
                return entries.OrderBy(e => e.Start).ThenBy(e => e.Id).Select(e => Merge(e, byId)).ToArray();
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
