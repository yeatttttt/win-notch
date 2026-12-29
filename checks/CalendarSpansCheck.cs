using System.Globalization;
using System.IO;
using System.Text.Json;
using WinNotch.Integration;

internal static class CalendarSpansCheck
{
    sealed record LegacyEntry(Guid Id, DateTime Start, string Title);
    static int checks;
    static void Check(bool state, string description)
    {
        if (!state) throw new InvalidOperationException(description);
        Console.WriteLine("OK " + description);
        checks++;
    }

    static DateTime At(int day, int hour = 0, int minute = 0) => new(2026, 12, day, hour, minute, 0);
    static DateOnly Day(int day) => new(2026, 12, day);
    static void Throws(Action run, string label)
    {
        bool threw = false;
        try { run(); }
        catch (ArgumentException) { threw = true; }
        Check(threw, label);
    }

    static async Task Failure(Func<Task> run, string label)
    {
        bool failed = false;
        try { await run(); }
        catch (IOException) { failed = true; }
        catch (UnauthorizedAccessException) { failed = true; }
        catch (JsonException) { failed = true; }
        Check(failed, label);
    }

    internal static void Run() => RunAsync().GetAwaiter().GetResult();

    static async Task RunAsync()
    {
        checks = 0;
        var temporary = Directory.CreateTempSubdirectory("winnotch-calendar-check-");
        try
        {
            string file = Path.Combine(temporary.FullName, "calendar.json");
            string companion = Path.Combine(temporary.FullName, "calendar.spans.json");
            var storage = new Agenda(file);
            Check((await storage.Read()).Length == 0 && !File.Exists(file) && !File.Exists(companion),
                "missing files are empty without creating storage");
            var legacy = new LegacyEntry(Guid.NewGuid(), At(22, 9), "Старое событие / old point");
            var oldOffset = new LegacyEntry(Guid.NewGuid(), DateTime.SpecifyKind(At(20, 13), DateTimeKind.Local), "existing offset");
            File.WriteAllText(file, JsonSerializer.Serialize(new[]{legacy, oldOffset}));
            string before = File.ReadAllText(file);
            var prior = await storage.Read();
            var point = prior.Single(e => e.Id == legacy.Id);
            Check(point.Start == legacy.Start && point.Title == legacy.Title && point.End == null && !point.AllDay &&
                prior.Single(e => e.Id == oldOffset.Id).Start == oldOffset.Start, "legacy IDs/title/start preserved without invented duration");
            Check(File.ReadAllText(file) == before && !File.Exists(companion), "reading legacy calendar does not migrate/write");
            Check(point.StatusAt(At(22,8,59)) == Agenda.EventStatus.Future &&
                point.StatusAt(At(22,9)) == Agenda.EventStatus.Ended &&
                point.StatusAt(At(22,10)) == Agenda.EventStatus.Ended, "point never pretends to be ongoing");

            var half = (await storage.AddDuration(At(22,10),TimeSpan.FromMinutes(30),"30 min")).Single(e=>e.Title=="30 min");
            var hour = (await storage.AddDuration(At(22,11),TimeSpan.FromHours(1),"1 hour")).Single(e=>e.Title=="1 hour");
            var two = (await storage.AddDuration(At(22,12),TimeSpan.FromHours(2),"2 hours")).Single(e=>e.Title=="2 hours");
            Check(half.End==At(22,10,30) && half.Duration==TimeSpan.FromMinutes(30) &&
                hour.End==At(22,12) && hour.Duration==TimeSpan.FromHours(1) &&
                two.End==At(22,14) && two.Duration==TimeSpan.FromHours(2), "duration presets produce exact civil end times");
            Check(half.StatusAt(At(22,9,59)) == Agenda.EventStatus.Future &&
                half.StatusAt(At(22,10)) == Agenda.EventStatus.Ongoing &&
                half.StatusAt(At(22,10,29)) == Agenda.EventStatus.Ongoing &&
                half.StatusAt(At(22,10,30)) == Agenda.EventStatus.Ended, "timed statuses use half-open interval");
            var overnight = (await storage.AddTimed(At(22,23,45),At(23,1,7),"Overnight")).Single(e=>e.Title=="Overnight");
            var midnight = (await storage.AddTimed(At(22,23),At(23),"Midnight exclusive")).Single(e=>e.Title=="Midnight exclusive");
            Check(overnight.Duration==TimeSpan.FromMinutes(82) && overnight.DayCount==2 && overnight.Covers(Day(22)) &&
                overnight.Covers(Day(23)) && !overnight.Covers(Day(24)) && overnight.StatusAt(At(23,0,45)) == Agenda.EventStatus.Ongoing,
                "arbitrary timed range across midnight covers both dates");
            Check(midnight.LastDay==Day(22) && midnight.DayCount==1 && !midnight.Covers(Day(23)) &&
                midnight.StatusAt(At(23))==Agenda.EventStatus.Ended, "midnight exclusive never paints following day");

            var all = (await storage.AddAllDay(Day(22),Day(24),"All day range")).Single(e=>e.Title=="All day range");
            var single = (await storage.AddAllDay(Day(23),Day(23),"Single day")).Single(e=>e.Title=="Single day");
            Check(all.AllDay && all.Start==At(22) && all.End==At(25) && all.DayCount==3 &&
                all.StatusAt(At(23,14))==null && all.StatusAt(At(25))==null && all.Duration==null, "all-day inclusive dates and no status/time label");
            Check(single.DayCount==1 && !single.IsMultiDay && single.LastDay==Day(23) && single.End==At(24) &&
                single.StatusAt(At(23))==null, "single all-day date occupies one cell");
            Check(all.SegmentOn(Day(22)) is {StartsHere:true, EndsHere:false, DayNumber:1} &&
                all.SegmentOn(Day(23)) is {StartsHere:false, EndsHere:false, DayNumber:2} &&
                all.SegmentOn(Day(24)) is {StartsHere:false, EndsHere:true, DayNumber:3} &&
                all.SegmentOn(Day(25))==null, "span edges and continuation flags");

            var boundary = (await storage.AddTimed(At(30,22),new DateTime(2027,1,3,5,0,0),"Month boundary")).Single(e=>e.Title=="Month boundary");
            var grid = Agenda.ProjectDays(await storage.Read(),Day(22),7);
            Check(grid.Length==7 && grid[0].Day==Day(22) && grid[6].Day==Day(28) && grid[6].Segments.Length==0,
                "week projection includes empty cells");
            Check(grid[0].Segments.Count(s=>s.Event.Id==overnight.Id)==1 &&
                grid[1].Segments.Count(s=>s.Event.Id==overnight.Id)==1 &&
                grid[1].Segments.Count(s=>s.Event.Id==single.Id)==1 &&
                grid[1].Segments.Count(s=>s.Event.Id==all.Id)==1 &&
                !grid[1].Segments.Any(s=>s.Event.Id==midnight.Id), "overlapping spans have one segment per event per day");
            Check(grid[0].Segments[0].Event.AllDay && grid[1].Segments[0].Event.Id==all.Id,
                "stable all-day first ordering across overlap");
            var nextMonth = Agenda.ProjectDays([boundary],new DateOnly(2027,1,1),42);
            Check(nextMonth.Length==42 && nextMonth[0].Segments.Single() is {StartsHere:false,EndsHere:false,DayNumber:3} &&
                nextMonth[2].Segments.Single() is {StartsHere:false,EndsHere:true,DayNumber:5} &&
                nextMonth[3].Segments.Length==0, "month-grid clipping retains true edges beyond visible boundary");
            var oneDay = Agenda.ProjectDay([boundary],Day(30));
            Check(oneDay.Single().StartsHere && !oneDay.Single().EndsHere, "day agenda shares grid projection");
            var decades = new Agenda.Entry(Guid.NewGuid(),new DateTime(1900,1,1),"long fixture",new DateTime(2200,1,1),true);
            Check(Agenda.ProjectDays([decades],new DateOnly(2026,12,1),42).All(d=>d.Segments.Length==1),
                "very long event clipped to visible grid");
            Throws(()=>Agenda.ProjectDays([],Day(1),43),"reject unbounded projection");
            Throws(()=>Agenda.ProjectDays([],DateOnly.MaxValue,2),"grid date overflow rejected");

            Throws(()=>storage.AddTimed(At(22,10),At(22,10),"zero"),"zero-length timed rejected");
            Throws(()=>storage.AddTimed(At(23),At(22),"reverse"),"reversed timed rejected");
            Throws(()=>storage.AddDuration(At(22),TimeSpan.Zero,"zero"),"zero duration rejected");
            Throws(()=>storage.AddDuration(At(22),TimeSpan.FromMinutes(-1),"negative"),"negative duration rejected");
            Throws(()=>storage.AddAllDay(Day(24),Day(22),"reverse"),"reversed all-day dates rejected");
            Throws(()=>storage.AddAllDay(DateOnly.MaxValue,DateOnly.MaxValue,"overflow"),"all-day exclusive end overflow rejected");
            Throws(()=>storage.AddTimed(DateTime.SpecifyKind(At(22),DateTimeKind.Utc),At(23),"UTC"),"UTC is not a local input");
            Throws(()=>storage.AddTimed(At(22),At(23)," "),"blank title rejected");

            // Explicit injected instant and zone. These are FLOATING civil
            // calendar values, not offset-fixed meetings/elapsed UTC timers.
            var east=TimeZoneInfo.CreateCustomTimeZone("synthetic-east",TimeSpan.FromHours(3),"east","east");
            var west=TimeZoneInfo.CreateCustomTimeZone("synthetic-west",TimeSpan.FromHours(-5),"west","west");
            var now = new DateTimeOffset(2026,12,22,7,10,0,TimeSpan.Zero);
            Check(half.StatusAt(now,east)==Agenda.EventStatus.Ongoing && half.StatusAt(now,west)==Agenda.EventStatus.Future,
                "same instant projected into injected local zones, not machine zone");
            var daylight=TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026,1,1),new DateTime(2026,12,31),
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1,1,1,2,0,0),3,29),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1,1,1,3,0,0),10,25));
            var dst=TimeZoneInfo.CreateCustomTimeZone("synthetic-dst",TimeSpan.FromHours(1),"dst","base","saving",[daylight]);
            var spring = new Agenda.Entry(Guid.NewGuid(),new DateTime(2026,3,29,1,30,0),"spring",new DateTime(2026,3,29,3,30,0));
            Check(spring.StatusAt(new DateTimeOffset(2026,3,29,0,45,0,TimeSpan.Zero),dst)==Agenda.EventStatus.Ongoing &&
                spring.StatusAt(new DateTimeOffset(2026,3,29,1,30,0,TimeSpan.Zero),dst)==Agenda.EventStatus.Ended &&
                spring.Duration==TimeSpan.FromHours(2) && spring.DayCount==1, "DST spring gap follows local civil endpoints; date unaffected");
            var fold = new Agenda.Entry(Guid.NewGuid(),new DateTime(2026,10,25,2,0,0),"fold",new DateTime(2026,10,25,2,45,0));
            Check(fold.StatusAt(new DateTimeOffset(2026,10,25,0,20,0,TimeSpan.Zero),dst)==Agenda.EventStatus.Ongoing &&
                fold.StatusAt(new DateTimeOffset(2026,10,25,1,20,0,TimeSpan.Zero),dst)==Agenda.EventStatus.Ongoing,
                "DST repeated local hour is intentionally the same civil schedule");
            var allDst = new Agenda.Entry(Guid.NewGuid(),new DateTime(2026,3,29), "day",new DateTime(2026,3,30),true);
            Check(allDst.DayCount==1 && allDst.StatusAt(new DateTimeOffset(2026,3,29,1,30,0,TimeSpan.Zero),dst)==null,
                "all-day is one calendar date on DST transition");

            var expected = await storage.Read();
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
                var ru=await new Agenda(file).Read();
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("en-US");
                var en=await new Agenda(file).Read();
                Check(ru.SequenceEqual(en) && en.SequenceEqual(expected),"RU/EN invariant persistence and reopen");
            }
            finally { CultureInfo.CurrentCulture=culture; }
            using (var json = JsonDocument.Parse(File.ReadAllText(file)))
                Check(json.RootElement.EnumerateArray().All(e=>e.EnumerateObject().Count()==3 && e.TryGetProperty("Id",out _) &&
                    e.TryGetProperty("Start",out _) && e.TryGetProperty("Title",out _)), "base remains exact old three-property schema");
            Check(!File.ReadAllText(companion).Contains("Overnight", StringComparison.Ordinal), "companion stores times and IDs only");

            // Simulate previous WinNotch binary reading/writing original JSON.
            var oldWriter=JsonSerializer.Deserialize<List<LegacyEntry>>(File.ReadAllText(file))!;
            var oldAdd = new LegacyEntry(Guid.NewGuid(),At(25,18),"From old binary");
            oldWriter.Add(oldAdd);
            oldWriter.RemoveAll(e=>e.Id==midnight.Id);
            int i=oldWriter.FindIndex(e=>e.Id==two.Id);
            oldWriter[i]=oldWriter[i] with {Start=At(28)};
            File.WriteAllText(file,JsonSerializer.Serialize(oldWriter));
            var afterRollback=await new Agenda(file).Read();
            Check(afterRollback.Single(e=>e.Id==all.Id)==all && afterRollback.Single(e=>e.Id==overnight.Id)==overnight &&
                afterRollback.Single(e=>e.Id==half.Id)==half,"old binary write cannot erase unchanged spans");
            Check(afterRollback.Single(e=>e.Id==oldAdd.Id).End==null && !afterRollback.Any(e=>e.Id==midnight.Id) &&
                afterRollback.Single(e=>e.Id==two.Id).Start==At(28) && afterRollback.Single(e=>e.Id==two.Id).End==null,
                "new point, deletion and mismatched Start from rollback respected; no orphan resurrection");
            var result=await storage.Remove(all.Id);
            Check(!result.Any(e=>e.Id==all.Id) && !(await new Agenda(file).Read()).Any(e=>e.Id==all.Id) &&
                !File.ReadAllText(companion).Contains(all.Id.ToString(),StringComparison.OrdinalIgnoreCase),
                "removal commits base and removes companion metadata");

            // Crash/interruption analogue: metadata commit succeeds, base
            // replacement is refused by a synthetic open handle.
            string startingBase=File.ReadAllText(file);
            using (var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                await Failure(()=>storage.AddTimed(At(26,9),At(26,10),"Interrupted"),"locked base write fails after metadata");
            }
            Check(File.ReadAllText(file)==startingBase && !(await storage.Read()).Any(e=>e.Title=="Interrupted"),
                "interrupted two-phase add leaves no visible event");
            Check((await storage.AddTimed(At(26,9),At(26,10),"Recovered")).Any(e=>e.Title=="Recovered"),
                "subsequent add recovers without reattaching orphan");

            string goodSpans=File.ReadAllText(companion);
            File.WriteAllText(companion,"{broken");
            string goodBase=File.ReadAllText(file);
            await Failure(()=>storage.Read(),"malformed companion read fails");
            await Failure(()=>storage.Add(At(27),"Blocked"),"malformed companion blocks writes");
            Check(File.ReadAllText(companion)=="{broken" && File.ReadAllText(file)==goodBase,"corrupt companion untouched");
            File.WriteAllText(companion,goodSpans);
            File.WriteAllText(file,"[{\"Title\":\"missing required fields\"}]");
            string badBase=File.ReadAllText(file);
            await Failure(()=>storage.AddAllDay(Day(27),Day(27),"Blocked"),"incomplete base blocks writes");
            Check(File.ReadAllText(file)==badBase && File.ReadAllText(companion)==goodSpans,"corrupt base and good metadata untouched");
            File.WriteAllText(file,goodBase);

            var shared = new Agenda(Path.Combine(temporary.FullName,"concurrent.json"));
            await Task.WhenAll(Enumerable.Range(0,12).Select(n=>shared.AddTimed(At(29,n),At(29,n+1),"Parallel "+n)));
            var concurrent=await shared.Read();
            Check(concurrent.Length==12 && concurrent.All(e=>e.End.HasValue) && concurrent.Select(e=>e.Id).Distinct().Count()==12,
                "one store serializes concurrent adds without lost spans");
            Check(!Directory.EnumerateFiles(temporary.FullName,"*.tmp").Any(),"no leftover temporary files");
            Console.WriteLine($"PASS calendar-spans {checks}/{checks}");
        }
        finally
        {
            // Only the uniquely owned synthetic fixture directory.
            temporary.Delete(recursive:true);
        }
    }
}
