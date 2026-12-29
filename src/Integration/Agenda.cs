using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace WinNotch.Integration;

internal sealed class AgendaConflictException(string message):InvalidOperationException(message);

internal sealed class Agenda(string? file = null)
{
    internal enum EventStatus { Future, Ongoing, Ended }
    internal enum EventColor { Default, Teal, Green, Amber, Pink, Purple }

    // Floating local calendar times, not UTC instants. Old entries with no
    // duration remain points (End == null), not invented 30/60-minute events.
    // End is exclusive. For all-day spans Start/End are civil midnights.
    internal record Entry(Guid Id, DateTime Start, string Title, DateTime? End = null, bool AllDay = false, EventColor Color = EventColor.Default)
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

    // A small write-ahead journal is needed only for a stable-ID edit that
    // changes BOTH files. The legacy base row is the durable commit point.
    // The title fingerprint avoids a second plaintext copy of the title.
    sealed record RowKey(
        [property:JsonRequired] Guid Id,
        [property:JsonRequired] DateTime Start,
        [property:JsonRequired] string TitleHash);
    sealed record UpdateJournal(
        [property:JsonRequired] int Version,
        [property:JsonRequired] RowKey Before,
        [property:JsonRequired] RowKey After,
        [property:JsonRequired] SpanMetadata? BeforeSpan,
        [property:JsonRequired] SpanMetadata? AfterSpan);

    // Appearance has its own rollback-safe, additive sidecar. A pending
    // old/new decoration is chosen ONLY by the exact logical core event
    // (including span-journal recovery). Stage it before a core transaction;
    // a failed core commit still displays the old color. Legacy writers never
    // touch this file and unmatched states cannot create or recolor events.
    sealed record AppearanceState(
        [property:JsonRequired] string Fingerprint,
        [property:JsonRequired] EventColor Color);
    sealed record AppearanceMetadata(
        [property:JsonRequired] Guid Id,
        [property:JsonRequired] AppearanceState Current,
        AppearanceState? Next=null);
    readonly string path = Path.GetFullPath(file ?? DefaultFile());
    string SpansPath => Path.ChangeExtension(path, ".spans.json");
    string JournalPath => Path.ChangeExtension(path, ".spans.pending.json");
    string AppearancePath => Path.ChangeExtension(path, ".appearance.json");
    // All Agenda instances in this process share one FIFO gate. The production
    // app already has a single-process mutex; concurrent independent binaries
    // modifying the same storage are not supported.
    static readonly SemaphoreSlim gate = new(1,1);
    const int JournalLimit=8192;

    static string DefaultFile()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local))
            throw new IOException("Local calendar directory is unavailable.");
        return Path.Combine(local, "WinNotch", "calendar.json");
    }

    internal Task<Entry[]> Read() => Change(null, null);
    internal Task<Entry[]> Add(DateTime time, string title, EventColor color=EventColor.Default) => Change(
        new Entry(Guid.NewGuid(), time, Title(title),Color:CheckedColor(color)), null);
    internal Task<Entry[]> Remove(Guid id) => Change(null, id);

    internal Task<Entry[]> AddTimed(DateTime start, DateTime end, string title, EventColor color=EventColor.Default)
    {
        start = Civil(start);
        end = Civil(end);
        if (end <= start) throw new ArgumentOutOfRangeException(nameof(end), "End must be after start.");
        return Change(new Entry(Guid.NewGuid(), start, Title(title), end,Color:CheckedColor(color)), null);
    }

    internal Task<Entry[]> AddDuration(DateTime start, TimeSpan duration, string title, EventColor color=EventColor.Default)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        start = Civil(start);
        return AddTimed(start, start.Add(duration), title,color);
    }

    // UI dates are inclusive. Persist the next civil midnight as exclusive End.
    internal Task<Entry[]> AddAllDay(DateOnly first, DateOnly lastInclusive, string title, EventColor color=EventColor.Default)
    {
        if (lastInclusive < first || lastInclusive == DateOnly.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(lastInclusive));
        return Change(new Entry(Guid.NewGuid(), first.ToDateTime(TimeOnly.MinValue), Title(title),
            lastInclusive.AddDays(1).ToDateTime(TimeOnly.MinValue), AllDay: true,Color:CheckedColor(color)), null);
    }

    // CAS over the exact immutable event displayed in the editor. The original
    // Id is never replaced, and a point stays a point unless the UI supplies
    // an explicit duration/range.
    internal Task<Entry[]> Update(Entry expected,DateTime start,DateTime? end,string title,bool allDay=false,EventColor? color=null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        // A legacy point with unchanged clock time keeps its original DateTime
        // kind/offset serialization, not an incidental migration on title edit.
        start=end==null && expected.End==null && !allDay && start==expected.Start
            ?expected.Start:Civil(start);
        if(end is DateTime value)
        {
            end=Civil(value);
            if(end<=start)throw new ArgumentOutOfRangeException(nameof(end),"End must be after start.");
        }
        else if(allDay)throw new ArgumentException("All-day events require an exclusive end.",nameof(end));
        if(allDay && (start.TimeOfDay!=TimeSpan.Zero || end!.Value.TimeOfDay!=TimeSpan.Zero))
            throw new ArgumentException("All-day endpoints must be civil midnights.",nameof(start));

        return Change(new Entry(expected.Id,start,Title(title),end,allDay,CheckedColor(color??expected.Color)),null,expected);
    }
    internal Task<Entry[]> UpdatePoint(Entry expected,DateTime start,string title,EventColor? color=null)=>Update(expected,start,null,title,color:color);
    internal Task<Entry[]> UpdateTimed(Entry expected,DateTime start,DateTime end,string title,EventColor? color=null)=>Update(expected,start,end,title,color:color);
    internal Task<Entry[]> UpdateDuration(Entry expected,DateTime start,TimeSpan duration,string title,EventColor? color=null)
    {
        if(duration<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(duration));
        start=Civil(start);
        return UpdateTimed(expected,start,start.Add(duration),title,color);
    }
    internal Task<Entry[]> UpdateAllDay(Entry expected,DateOnly first,DateOnly lastInclusive,string title,EventColor? color=null)
    {
        if(lastInclusive<first || lastInclusive==DateOnly.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(lastInclusive));
        return Update(expected,first.ToDateTime(TimeOnly.MinValue),lastInclusive.AddDays(1).ToDateTime(TimeOnly.MinValue),
            title,allDay:true,color:color);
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

    static void Save<T>(string file, T values)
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
            if (s == null || !ValidSpan(s) || !ids.Add(s.Id))
                throw new InvalidDataException("Invalid calendar spans.");
    }

    static bool ValidSpan(SpanMetadata span)=>span.Id!=Guid.Empty && span.End>span.Start &&
        span.Start.Kind==DateTimeKind.Unspecified && span.End.Kind==DateTimeKind.Unspecified &&
        (!span.AllDay || span.Start.TimeOfDay==TimeSpan.Zero && span.End.TimeOfDay==TimeSpan.Zero);

    static bool SameClock(DateTime a,DateTime b)=>a.Ticks==b.Ticks && a.Kind==b.Kind;
    static bool SameStored(StoredEntry a,StoredEntry b)=>a.Id==b.Id && SameClock(a.Start,b.Start) &&
        string.Equals(a.Title,b.Title,StringComparison.Ordinal);
    static bool SameEntry(Entry a,Entry b)=>a.Id==b.Id && SameClock(a.Start,b.Start) &&
        string.Equals(a.Title,b.Title,StringComparison.Ordinal) && a.AllDay==b.AllDay && a.Color==b.Color &&
        (a.End==null && b.End==null || a.End is DateTime ae && b.End is DateTime be && SameClock(ae,be));

    static EventColor CheckedColor(EventColor color)=>Enum.IsDefined(color)?color:throw new ArgumentOutOfRangeException(nameof(color));
    static string AppearanceFingerprint(Entry x)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"{x.Id:D}|{x.Start.Ticks}|{(int)x.Start.Kind}|{x.End?.Ticks}|{(int?)x.End?.Kind}|{x.AllDay}|{TitleHash(x.Title)}"))));
    static AppearanceState AppearanceOf(Entry x)=>new(AppearanceFingerprint(x),x.Color);
    static bool ValidAppearanceState(AppearanceState? state)=>state!=null && state.Fingerprint is {Length:64} &&
        state.Fingerprint.All(Uri.IsHexDigit) && Enum.IsDefined(state.Color);
    static void ValidateAppearance(List<AppearanceMetadata> rows)
    {
        var ids=new HashSet<Guid>();
        foreach(var row in rows)
            if(row==null||row.Id==Guid.Empty||!ids.Add(row.Id)||!ValidAppearanceState(row.Current)||
                row.Next!=null&&(!ValidAppearanceState(row.Next)||string.Equals(row.Current.Fingerprint,row.Next.Fingerprint,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Invalid calendar appearance metadata.");
    }
    static Entry Decorate(Entry core,Dictionary<Guid,AppearanceMetadata> rows)
    {
        if(!rows.TryGetValue(core.Id,out var row))return core;
        string key=AppearanceFingerprint(core);
        if(row.Next is {} next && string.Equals(next.Fingerprint,key,StringComparison.OrdinalIgnoreCase))return core with{Color=next.Color};
        return string.Equals(row.Current.Fingerprint,key,StringComparison.OrdinalIgnoreCase)?core with{Color=row.Current.Color}:core;
    }
    List<AppearanceMetadata> StageAppearance(List<AppearanceMetadata> rows,Entry? before,Entry after)
    {
        var current=rows.SingleOrDefault(x=>x.Id==after.Id);
        var next=AppearanceOf(after);var prior=before==null?null:AppearanceOf(before);
        AppearanceMetadata? replacement=(prior?.Color??EventColor.Default)==EventColor.Default&&next.Color==EventColor.Default
            ?null:prior!=null&&prior.Fingerprint!=next.Fingerprint?new(after.Id,prior,next):next.Color==EventColor.Default?null:new(after.Id,next);
        // If both colors are default, a stale/unmatched record is unnecessary.
        // Color-only edits have identical fingerprints and replace one record
        // atomically; a core edit retains both choices until the next mutation.
        if(Equals(current,replacement))return rows;
        var staged=rows.Where(x=>x.Id!=after.Id).ToList();if(replacement!=null)staged.Add(replacement);
        Save(AppearancePath,staged);return staged;
    }
    static string TitleHash(string title)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title)));
    static RowKey Key(StoredEntry row)=>new(row.Id,row.Start,TitleHash(row.Title));
    static bool SameKey(RowKey a,RowKey b)=>a.Id==b.Id && SameClock(a.Start,b.Start) &&
        string.Equals(a.TitleHash,b.TitleHash,StringComparison.OrdinalIgnoreCase);
    static bool ValidKey(RowKey? key)=>key!=null && key.Id!=Guid.Empty &&
        key.TitleHash is {Length:64} && key.TitleHash.All(Uri.IsHexDigit);
    static bool SameSpan(SpanMetadata? a,SpanMetadata? b)=>Equals(a,b);

    UpdateJournal? LoadJournal()
    {
        FileStream stream;
        try{stream=File.OpenRead(JournalPath);}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        using(stream)
        {
            if(stream.Length is <=0 or >JournalLimit)
                throw new InvalidDataException("Invalid calendar edit recovery journal size.");
            var journal=JsonSerializer.Deserialize<UpdateJournal>(stream) ??
                throw new InvalidDataException("Invalid calendar edit recovery journal.");
            if(journal.Version!=1 || !ValidKey(journal.Before) || !ValidKey(journal.After) ||
                journal.Before.Id!=journal.After.Id || SameKey(journal.Before,journal.After) ||
                SameSpan(journal.BeforeSpan,journal.AfterSpan) ||
                (journal.BeforeSpan is { } before && (!ValidSpan(before) || before.Id!=journal.Before.Id)) ||
                (journal.AfterSpan is { } after && (!ValidSpan(after) || after.Id!=journal.After.Id ||
                    !SameClock(after.Start,journal.After.Start))))
                throw new InvalidDataException("Invalid calendar edit recovery journal.");
            // BeforeSpan may be a previously unmatched orphan from an older
            // binary's Start change. It must not be reattached by recovery.
            return journal;
        }
    }

    static List<SpanMetadata> WithSpan(List<SpanMetadata> spans,Guid id,SpanMetadata? replacement)
    {
        var existing=spans.SingleOrDefault(s=>s.Id==id);
        if(SameSpan(existing,replacement))return spans;
        var next=spans.Where(s=>s.Id!=id).ToList();
        if(replacement!=null)next.Add(replacement);
        return next;
    }

    // Pure read-time recovery. Never repair, write, or guess during Read.
    // A current base row exactly matching the old/new fingerprint chooses the
    // old/new metadata. Missing row means a later deletion, never resurrection.
    // An unmatched or externally modified state remains intact and fails closed.
    static List<SpanMetadata> ResolveJournal(List<StoredEntry> entries,List<SpanMetadata> spans,UpdateJournal? journal)
    {
        if(journal==null)return spans;
        var id=journal.Before.Id;
        var row=entries.SingleOrDefault(e=>e.Id==id);
        var observed=spans.SingleOrDefault(s=>s.Id==id);
        if(!SameSpan(observed,journal.BeforeSpan) && !SameSpan(observed,journal.AfterSpan) &&
            !(row==null && observed==null))
            throw new InvalidDataException("Calendar edit recovery conflicts with changed metadata.");
        if(row==null)return WithSpan(spans,id,null);
        var key=Key(row);
        if(SameKey(key,journal.Before))return WithSpan(spans,id,journal.BeforeSpan);
        if(SameKey(key,journal.After))return WithSpan(spans,id,journal.AfterSpan);
        throw new InvalidDataException("Calendar edit recovery conflicts with changed event.");
    }

    // A new mutation may occur only after a prior journal has been finalized.
    // A denied sidecar write or denied cleanup leaves the logical snapshot
    // readable, but does not permit a second overlapping edit transaction.
    void FinalizeJournal(UpdateJournal? journal,List<SpanMetadata> actual,List<SpanMetadata> logical)
    {
        if(journal==null)return;
        if(!ReferenceEquals(actual,logical))Save(SpansPath,logical);
        File.Delete(JournalPath);
    }

    static Entry[] Snapshot(List<StoredEntry> entries,List<SpanMetadata> spans,List<AppearanceMetadata> appearance)
    {
        var byId=spans.ToDictionary(s=>s.Id);
        var colors=appearance.ToDictionary(x=>x.Id);
        return entries.OrderBy(e=>e.Start).ThenBy(e=>e.Id).Select(e=>Decorate(Merge(e,byId),colors)).ToArray();
    }

    // Caller has already validated the expected Entry and finalized any prior
    // journal. Updating either file alone is a single atomic replacement.
    // When both change, a durable journal precedes the base commit; recovery can
    // expose the exact old/new span even if sidecar materialization is interrupted.
    Entry[] ReplaceEvent(List<StoredEntry> entries,List<SpanMetadata> spans,List<AppearanceMetadata> appearance,Entry replacement,int index)
    {
        var before=entries[index];
        var after=new StoredEntry(before.Id,replacement.Start,replacement.Title);
        var beforeSpan=spans.SingleOrDefault(s=>s.Id==before.Id);
        SpanMetadata? afterSpan=replacement.End is DateTime end?new(before.Id,replacement.Start,end,replacement.AllDay):null;
        bool baseChanged=!SameStored(before,after);
        var nextSpans=WithSpan(spans,before.Id,afterSpan);
        bool spanChanged=!ReferenceEquals(spans,nextSpans);
        var nextEntries=entries.ToList();
        nextEntries[index]=after;
        if(baseChanged && spanChanged)
        {
            // Bounded one-row journal contains title hashes, not titles.
            Save(JournalPath,new UpdateJournal(1,Key(before),Key(after),beforeSpan,afterSpan));
            Save(path,nextEntries); // durable logical commit point
            try
            {
                Save(SpansPath,nextSpans);
                File.Delete(JournalPath);
            }
            catch(IOException){} catch(UnauthorizedAccessException){}
            // If cleanup/materialization failed, the durable journal still
            // makes the new event authoritative for the current reader.
            // Further writes must first finalize it, or fail closed.
        }
        else if(baseChanged)Save(path,nextEntries);
        else if(spanChanged)Save(SpansPath,nextSpans);
        return Snapshot(nextEntries,nextSpans,appearance);
    }

    static Entry Merge(StoredEntry row, Dictionary<Guid, SpanMetadata> metadata) =>
        metadata.TryGetValue(row.Id, out var span) && row.Start == span.Start
            ? new(row.Id, row.Start, row.Title, span.End, span.AllDay)
            : new(row.Id, row.Start, row.Title);

    async Task<Entry[]> Change(Entry? item, Guid? remove,Entry? expected=null)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var entries = Load<StoredEntry>(path);
                var actualSpans = Load<SpanMetadata>(SpansPath);
                Validate(entries, actualSpans);
                var appearance=Load<AppearanceMetadata>(AppearancePath);ValidateAppearance(appearance);
                var journal=LoadJournal();
                var spans=ResolveJournal(entries,actualSpans,journal);
                if(item==null && remove==null)return Snapshot(entries,spans,appearance);
                int replaceIndex=-1;
                if(expected!=null)
                {
                    replaceIndex=entries.FindIndex(e=>e.Id==expected.Id);
                    if(replaceIndex<0 || !SameEntry(Decorate(Merge(entries[replaceIndex],spans.ToDictionary(s=>s.Id)),appearance.ToDictionary(s=>s.Id)),expected))
                        throw new AgendaConflictException("Calendar event changed or was removed. Refresh before editing.");
                    if(item!=null && SameEntry(expected,item))return Snapshot(entries,spans,appearance);
                }
                // Validate stale expectations before repair/write; read-only
                // and stale/no-op operations never change any files.
                FinalizeJournal(journal,actualSpans,spans);
                if(replaceIndex>=0 && item!=null)
                {
                    appearance=StageAppearance(appearance,expected,item);
                    return ReplaceEvent(entries,spans,appearance,item,replaceIndex);
                }
                if (item != null)
                {
                    appearance=StageAppearance(appearance,null,item);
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
                if(remove!=null&&appearance.RemoveAll(x=>x.Id==remove)>0)
                {
                    // The base deletion is the commit; an orphaned appearance
                    // record is invisible and can be cleaned on a repeated Remove.
                    try{Save(AppearancePath,appearance);}catch(IOException){}catch(UnauthorizedAccessException){}
                }
                return Snapshot(entries,spans,appearance);
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
