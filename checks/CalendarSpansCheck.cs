using System.Globalization;
using System.IO;
using System.Text.Json;
using WinNotch.Integration;

internal static class CalendarSpansCheck
{
    sealed record LegacyEntry(Guid Id, DateTime Start, string Title);
    sealed record MetadataEntry(Guid Id,DateTime Start,DateTime End,bool AllDay);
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
        catch (InvalidDataException) { failed = true; }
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
            await UpdateTests(temporary.FullName);
            await AppearanceTests(temporary.FullName);
            Check(!Directory.EnumerateFiles(temporary.FullName,"*.tmp").Any(),"all edit transaction temporary files cleaned");
            Console.WriteLine($"PASS calendar-spans {checks}/{checks}");
        }
        finally
        {
            // Only the uniquely owned synthetic fixture directory.
            temporary.Delete(recursive:true);
        }
    }

    static async Task Conflict(Func<Task> run,string label)
    {
        bool stale=false;
        try{await run();}
        catch(AgendaConflictException){stale=true;}
        Check(stale,label);
    }

    static async Task AppearanceTests(string directory)
    {
        string file=Path.Combine(directory,"appearance-calendar.json");
        string spans=Path.ChangeExtension(file,".spans.json"),appearance=Path.ChangeExtension(file,".appearance.json"),journal=Path.ChangeExtension(file,".spans.pending.json");
        var storage=new Agenda(file);
        var harmless=(await storage.Add(At(22,9).AddSeconds(37),"Старая точка 🌙")).Single();
        Check(harmless.Color==Agenda.EventColor.Default&&!File.Exists(appearance)&&!File.Exists(spans),"uncolored legacy/add never creates appearance or span files");
        string original=File.ReadAllText(file);
        var point=(await storage.UpdatePoint(harmless,harmless.Start,harmless.Title,Agenda.EventColor.Purple)).Single();
        Check(point.Id==harmless.Id&&point.Start==harmless.Start&&point.End==null&&point.Color==Agenda.EventColor.Purple&&File.ReadAllText(file)==original&&!File.Exists(spans),"color-only point edit retains exact seconds, old JSON and null End");
        Check((await new Agenda(file).Read()).Single()==point&&!File.ReadAllText(appearance).Contains("Старая точка"),"appearance reopens exact selected color without storing title plaintext");
        await Conflict(()=>storage.UpdatePoint(harmless,harmless.Start,"stale"),"stale pre-color editor cannot overwrite color");
        var timed=(await storage.AddTimed(At(22,23),At(23,1),"Цветной интервал / span",Agenda.EventColor.Teal)).Single(x=>x.Title.Contains("интервал"));
        var whole=(await storage.AddAllDay(Day(22),Day(24),"Весь день",Agenda.EventColor.Amber)).Single(x=>x.Title=="Весь день");
        Check(timed.Color==Agenda.EventColor.Teal&&whole.Color==Agenda.EventColor.Amber&&whole.DayCount==3&&whole.StatusAt(At(23))==null&&timed.DayCount==2,"timed and all-day color metadata independent of duration/status");
        using(var json=JsonDocument.Parse(File.ReadAllText(file)))Check(json.RootElement.EnumerateArray().All(x=>x.EnumerateObject().Count()==3),"colored events leave legacy three-property JSON exact");
        string spanBytes=File.ReadAllText(spans),baseBytes=File.ReadAllText(file),appearanceBytes=File.ReadAllText(appearance);
        using(var locked=new FileStream(appearance,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            await Failure(()=>storage.UpdateTimed(timed,At(23,8),At(23,9),"blocked color",Agenda.EventColor.Green),"locked appearance rejects full event update before base/span mutation");
            Check(File.ReadAllText(file)==baseBytes&&File.ReadAllText(spans)==spanBytes&&File.ReadAllText(appearance)==appearanceBytes,"failed appearance stage preserves all files exactly");
        }
        using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            await Failure(()=>storage.UpdateTimed(timed,At(23,8),At(24,9),"new range",Agenda.EventColor.Green),"failed core commit after staging appearance");
            var recovered=(await new Agenda(file).Read()).Single(x=>x.Id==timed.Id);
            Check(recovered==timed&&File.ReadAllText(file)==baseBytes&&File.ReadAllText(spans)==spanBytes,"pending new color never leaks onto old logical interval after base failure");
        }
        var changed=(await storage.UpdateTimed(timed,At(23,8),At(24,9),"new range",Agenda.EventColor.Green)).Single(x=>x.Id==timed.Id);
        Check(changed.Color==Agenda.EventColor.Green&&changed.Start==At(23,8)&&changed.End==At(24,9)&&changed.Id==timed.Id&&!File.Exists(journal),"retry commits color+range+title with one stable Id");
        using(var locked=new FileStream(spans,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var committed=(await storage.UpdateTimed(changed,At(24,8),At(25,9),"logical new",Agenda.EventColor.Pink)).Single(x=>x.Id==timed.Id);
            Check(File.Exists(journal)&&committed.Color==Agenda.EventColor.Pink&&(await new Agenda(file).Read()).Single(x=>x.Id==timed.Id)==committed,"committed base with pending span materialization exposes exact new color and interval");
            changed=committed;
        }
        var after=(await storage.Add(At(25,12),"finalize")).Single(x=>x.Id==changed.Id);
        Check(after==changed&&!File.Exists(journal),"span recovery materialization retains conditional appearance");
        var oldWriter=JsonSerializer.Deserialize<List<LegacyEntry>>(File.ReadAllText(file))!;
        oldWriter.Add(new(Guid.NewGuid(),At(26,12),"older binary"));
        File.WriteAllText(file,JsonSerializer.Serialize(oldWriter));
        Check((await new Agenda(file).Read()).Single(x=>x.Id==point.Id)==point&&(await storage.Read()).Single(x=>x.Id==changed.Id)==changed,"unrelated old writer preserves appearance for exact unchanged core");
        int index=oldWriter.FindIndex(x=>x.Id==point.Id);oldWriter[index]=oldWriter[index] with{Start=At(27,10)};
        File.WriteAllText(file,JsonSerializer.Serialize(oldWriter));
        var oldModified=(await storage.Read()).Single(x=>x.Id==point.Id);
        Check(oldModified.Start==At(27,10)&&oldModified.Color==Agenda.EventColor.Default,"unmatched rollback core never acquires old appearance by guess");
        var normal=(await storage.UpdateTimed(changed,changed.Start,changed.End!.Value,changed.Title,Agenda.EventColor.Default)).Single(x=>x.Id==changed.Id);
        Check(normal.Color==Agenda.EventColor.Default&&(await storage.Read()).Single(x=>x.Id==changed.Id)==normal,"explicit default color removes prior appearance without changing span");
        string valid=File.ReadAllText(appearance);File.WriteAllText(appearance,"{");
        await Failure(()=>storage.Read(),"corrupt appearance fails closed instead of silently clearing colors");
        string preserved=File.ReadAllText(file);
        await Failure(()=>storage.Add(At(23),"blocked"),"corrupt appearance prevents mutation");
        Check(File.ReadAllText(appearance)=="{"&&File.ReadAllText(file)==preserved,"bad appearance and valid calendar preserved");
        File.WriteAllText(appearance,valid);
        using(var locked=new FileStream(appearance,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            await storage.Remove(whole.Id);
            Check(!(await storage.Read()).Any(x=>x.Id==whole.Id),"appearance cleanup failure cannot resurrect removed event");
        }
        await storage.Remove(whole.Id);
        Check(!File.ReadAllText(appearance).Contains(whole.Id.ToString(),StringComparison.OrdinalIgnoreCase),"repeat delete prunes only orphan appearance");
    }
    static async Task UpdateTests(string directory)
    {
        string file=Path.Combine(directory,"edit-calendar.json");
        string companion=Path.ChangeExtension(file,".spans.json");
        string journal=Path.ChangeExtension(file,".spans.pending.json");
        var storage=new Agenda(file);
        var legacy=new LegacyEntry(Guid.NewGuid(),DateTime.SpecifyKind(At(20,9),DateTimeKind.Local),"Legacy editable");
        var unrelated=new LegacyEntry(Guid.NewGuid(),At(21,8),"Keep unrelated");
        var utcLegacy=new LegacyEntry(Guid.NewGuid(),DateTime.SpecifyKind(At(21,11),DateTimeKind.Utc),"Legacy UTC point");
        File.WriteAllText(file,JsonSerializer.Serialize(new[]{legacy,unrelated,utcLegacy}));
        var point=(await storage.Read()).Single(e=>e.Id==legacy.Id);
        var retitled=(await storage.UpdatePoint(point,DateTime.SpecifyKind(point.Start,DateTimeKind.Unspecified),"Legacy title updated")).Single(e=>e.Id==point.Id);
        Check(retitled.Id==point.Id && retitled.End==null && retitled.Start==point.Start &&
            retitled.Start.Kind==point.Start.Kind && retitled.Title=="Legacy title updated" &&
            !File.Exists(companion) && !File.Exists(journal),"legacy point/title edit retains ID and original local timestamp kind, no metadata invented");
        var utc=(await storage.Read()).Single(e=>e.Id==utcLegacy.Id);
        var utcRetitled=(await storage.UpdatePoint(utc,utc.Start,"Legacy UTC retitled")).Single(e=>e.Id==utc.Id);
        Check(utcRetitled.Start.Kind==DateTimeKind.Utc && utcRetitled.Start==utc.Start && utcRetitled.End==null,
            "unchanged legacy UTC point can be retitled without converting its stored time");
        using(var json=JsonDocument.Parse(File.ReadAllText(file)))
            Check(json.RootElement.EnumerateArray().All(e=>e.EnumerateObject().Count()==3),"edit keeps exact legacy base array schema");
        var timed=(await storage.UpdateDuration(retitled,At(22,9),TimeSpan.FromMinutes(30),"Converted to timed")).Single(e=>e.Id==point.Id);
        Check(timed.Id==point.Id && timed.End==At(22,9,30) && !timed.AllDay && !File.Exists(journal),
            "point converts to duration with stable ID and finalized journal");
        string baseBytes=File.ReadAllText(file),spanBytes=File.ReadAllText(companion);
        using(var locked=new FileStream(companion,FileMode.Open,FileAccess.Read,FileShare.Read))
            await Failure(()=>storage.UpdateDuration(timed,timed.Start,TimeSpan.FromHours(1),timed.Title),"metadata-only edit fails safely if companion is locked");
        Check(File.ReadAllText(file)==baseBytes && File.ReadAllText(companion)==spanBytes &&
            (await storage.Read()).Single(e=>e.Id==timed.Id)==timed && !File.Exists(journal),
            "metadata-only failure preserves exact prior event and creates no journal");
        var longer=(await storage.UpdateDuration(timed,timed.Start,TimeSpan.FromHours(1),timed.Title)).Single(e=>e.Id==point.Id);
        Check(longer.Duration==TimeSpan.FromHours(1) && File.ReadAllText(file)==baseBytes && !File.Exists(journal),
            "same start/title duration change replaces only sidecar atomically");
        spanBytes=File.ReadAllText(companion);
        var titled=(await storage.UpdateTimed(longer,longer.Start,longer.End!.Value,"Renamed timed")).Single(e=>e.Id==point.Id);
        Check(titled.Title=="Renamed timed" && titled.Duration==TimeSpan.FromHours(1) &&
            File.ReadAllText(companion)==spanBytes && !File.Exists(journal),"title-only timed edit replaces only base");
        baseBytes=File.ReadAllText(file);
        await Conflict(()=>storage.UpdateTimed(longer,longer.Start,longer.End!.Value,"stale form"),"stale expected title rejected");
        await Conflict(()=>storage.UpdatePoint(titled with{Id=Guid.NewGuid()},At(22),"missing row"),"missing ID rejected");
        Check(File.ReadAllText(file)==baseBytes && File.ReadAllText(companion)==spanBytes,"stale and missing edit do not write files");
        Throws(()=>storage.UpdateTimed(titled,At(22),At(23)," "),"blank edit title rejected");
        Throws(()=>storage.UpdateTimed(titled,At(23),At(22),"bad end"),"reversed edit interval rejected");
        Throws(()=>storage.UpdateAllDay(titled,Day(24),Day(22),"backwards days"),"reversed edit all-day dates rejected");
        Throws(()=>storage.Update(titled,At(22,1),At(23),"nonmidnight",true),"nonmidnight all-day update rejected");
        Throws(()=>storage.Update(titled,At(22),null,"missing all-day end",true),"all-day edit requires exclusive end");
        Throws(()=>storage.UpdateDuration(titled,At(22),TimeSpan.Zero,"zero"),"zero edit duration rejected");
        Check((await storage.UpdateTimed(titled,titled.Start,titled.End!.Value,titled.Title)).Single(e=>e.Id==titled.Id)==titled &&
            File.ReadAllText(file)==baseBytes && File.ReadAllText(companion)==spanBytes && !File.Exists(journal),
            "exact no-op update does not write or create journal");
        var multiday=(await storage.UpdateTimed(titled,At(30,23),new DateTime(2027,1,2,0,0,0),"Cross-month")).Single(e=>e.Id==point.Id);
        Check(multiday.DayCount==3 && multiday.LastDay==new DateOnly(2027,1,1) && multiday.StatusAt(At(31))==Agenda.EventStatus.Ongoing &&
            Agenda.ProjectDay([multiday],new DateOnly(2027,1,1)).Single().EndsHere,"timed update supports multi-day exclusive midnight and projection");
        var all=(await storage.UpdateAllDay(multiday,Day(23),Day(25),"All-day edit")).Single(e=>e.Id==point.Id);
        Check(all.AllDay && all.DayCount==3 && all.End==At(26) && all.StatusAt(At(24))==null,
            "timed to all-day update preserves ID, inclusive dates and no status");
        var back=(await storage.UpdateTimed(all,At(24,15),At(24,16),"Back to timed")).Single(e=>e.Id==point.Id);
        Check(!back.AllDay && back.Duration==TimeSpan.FromHours(1) && back.Id==point.Id,"all-day to timed with stable ID");
        var downgraded=(await storage.UpdatePoint(back,At(25,11),"Back to point")).Single(e=>e.Id==point.Id);
        Check(downgraded.End==null && !downgraded.AllDay && downgraded.StatusAt(At(25,11))==Agenda.EventStatus.Ended &&
            !File.ReadAllText(companion).Contains(point.Id.ToString(),StringComparison.OrdinalIgnoreCase),
            "span to point removes only its metadata, no invented duration");
        var independent=new Agenda(file);
        async Task<bool> TryEdit(Agenda target,string title)
        {
            try{await target.UpdatePoint(downgraded,downgraded.Start,title);return true;}
            catch(AgendaConflictException){return false;}
        }
        var competing=await Task.WhenAll(TryEdit(storage,"Concurrent A"),TryEdit(independent,"Concurrent B"));
        Check(competing.Count(x=>x)==1 && (await storage.Read()).Count(e=>e.Id==point.Id)==1 &&
            (await storage.Read()).Any(e=>e.Id==unrelated.Id),"two Agenda instances share same-process CAS, one winner and no lost unrelated row");

        // Install a fresh timed event for every real two-file interruption.
        var prior=(await storage.AddTimed(At(26,9),At(26,10),"Fixture old span")).Single(e=>e.Title=="Fixture old span");
        baseBytes=File.ReadAllText(file);spanBytes=File.ReadAllText(companion);
        Directory.CreateDirectory(journal);
        await Failure(()=>storage.UpdateTimed(prior,At(27,11),At(27,12),"Before journal failure"),"unavailable journal path blocks update before any write");
        Check(File.ReadAllText(file)==baseBytes && File.ReadAllText(companion)==spanBytes,"pre-journal failure leaves both files untouched");
        Directory.Delete(journal);
        using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            await Failure(()=>storage.UpdateTimed(prior,At(27,11),At(27,12),"Fixture new span"),"base lock after durable journal fails update");
            Check(File.Exists(journal) && File.ReadAllText(file)==baseBytes && File.ReadAllText(companion)==spanBytes,
                "after journal before base commit, old files remain exact");
            string journalBytes=File.ReadAllText(journal);
            Check(!journalBytes.Contains("Fixture old span",StringComparison.Ordinal) && !journalBytes.Contains("Fixture new span",StringComparison.Ordinal),
                "journal contains only title fingerprints, not duplicate plaintext titles");
            Check((await new Agenda(file).Read()).Single(e=>e.Id==prior.Id)==prior && File.ReadAllText(journal)==journalBytes,
                "reopen before base commit resolves exact old span without writing");
            await Conflict(()=>storage.UpdatePoint(prior with{Title="never committed"},At(28),"stale"),"stale CAS refuses to finalize or alter old pending journal");
            Check(File.ReadAllText(journal)==journalBytes && File.ReadAllText(file)==baseBytes,"stale operation does not mutate prior recovery");
        }
        var newSpan=(await storage.UpdateTimed(prior,At(27,11),At(27,12),"Fixture new span")).Single(e=>e.Id==prior.Id);
        Check(newSpan.Start==At(27,11) && newSpan.End==At(27,12) && !File.Exists(journal) &&
            (await new Agenda(file).Read()).Single(e=>e.Id==prior.Id)==newSpan,
            "retry after interrupted pre-base update finalizes old journal then commits one same-ID edit");

        spanBytes=File.ReadAllText(companion);
        Agenda.Entry committed;
        Guid oldAddition=Guid.NewGuid();
        using(var locked=new FileStream(companion,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            committed=(await storage.UpdateAllDay(newSpan,Day(28),Day(29),"Committed despite sidecar lock")).Single(e=>e.Id==newSpan.Id);
            Check(committed.AllDay && committed.End==At(30) && File.Exists(journal) &&
                File.ReadAllText(companion)==spanBytes,"base commits while sidecar materialization denied; journal durable");
            string committedBase=File.ReadAllText(file),journalBytes=File.ReadAllText(journal);
            Check((await new Agenda(file).Read()).Single(e=>e.Id==prior.Id)==committed &&
                File.ReadAllText(file)==committedBase && File.ReadAllText(companion)==spanBytes && File.ReadAllText(journal)==journalBytes,
                "reopen after base commit resolves exact new span without any repair write");
            var oldWriter=JsonSerializer.Deserialize<List<LegacyEntry>>(File.ReadAllText(file))!;
            Check(oldWriter.Single(e=>e.Id==prior.Id).Title==committed.Title && oldWriter.Single(e=>e.Id==prior.Id).Start==committed.Start,
                "older point-only reader sees committed stable ID/title/start");
            await Failure(()=>storage.Add(At(29,12),"Not while recovery blocked"),"another mutation refuses unfinalized sidecar lock");
            await Conflict(()=>storage.UpdateTimed(newSpan,At(29,10),At(29,11),"stale old editor"),"old expectation rejected after logical commit");
            Check(File.ReadAllText(file)==committedBase && File.ReadAllText(journal)==journalBytes,"blocked mutation leaves journal and base unchanged");
            oldWriter.Add(new LegacyEntry(oldAddition,At(30,18),"From previous binary"));
            File.WriteAllText(file,JsonSerializer.Serialize(oldWriter));
            Check((await new Agenda(file).Read()).Any(e=>e.Id==oldAddition) &&
                (await storage.Read()).Single(e=>e.Id==prior.Id)==committed,"unrelated old writer Add coexists with pending new span");
        }
        // Sidecar can be finalized but the old journal locked against delete.
        using(var locked=new FileStream(journal,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            string unchanged=File.ReadAllText(file);
            await Failure(()=>storage.Add(At(30,19),"Must wait for cleanup"),"journal deletion failure blocks next mutation");
            Check(File.Exists(journal) && File.ReadAllText(file)==unchanged &&
                (await storage.Read()).Single(e=>e.Id==prior.Id)==committed,"cleanup failure still exposes correct materialized span, no extra row");
        }
        var finalized=await storage.Add(At(31,8),"After cleanup");
        Check(!File.Exists(journal) && finalized.Any(e=>e.Id==oldAddition) &&
            finalized.Single(e=>e.Id==prior.Id)==committed && finalized.Any(e=>e.Title=="After cleanup"),
            "next mutation finalizes journal without dropping unrelated old writer changes");

        // Old binary can delete the edited row while materialization pending.
        var deleteTarget=(await storage.AddTimed(At(22,7),At(22,8),"Delete target")).Single(e=>e.Title=="Delete target");
        using(var locked=new FileStream(companion,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var changed=await storage.UpdateTimed(deleteTarget,At(23,7),At(23,8),"Delete new");
            Check(changed.Any(e=>e.Id==deleteTarget.Id) && File.Exists(journal),"fixture committed pending edit before older deletion");
            var older=JsonSerializer.Deserialize<List<LegacyEntry>>(File.ReadAllText(file))!;
            older.RemoveAll(e=>e.Id==deleteTarget.Id);
            File.WriteAllText(file,JsonSerializer.Serialize(older));
            Check(!(await storage.Read()).Any(e=>e.Id==deleteTarget.Id),"older binary deletion during recovery never resurrects event");
            await Failure(()=>storage.Add(At(23,9),"Blocked cleanup"),"deleted pending metadata remains fail-closed while locked");
        }
        var afterDelete=await storage.Add(At(23,10),"After deletion");
        Check(!afterDelete.Any(e=>e.Id==deleteTarget.Id) && !File.Exists(journal) &&
            !File.ReadAllText(companion).Contains(deleteTarget.Id.ToString(),StringComparison.OrdinalIgnoreCase),"recovery after deletion prunes only deleted ID metadata");

        // Third, unrelated value of edited row or corrupt journal cannot be
        // assigned the old/new span by guessing; preserve all bytes.
        var ambiguous=(await storage.AddTimed(At(22,17),At(22,18),"Ambiguous old")).Single(e=>e.Title=="Ambiguous old");
        string goodCommitted;
        using(var locked=new FileStream(companion,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            await storage.UpdateTimed(ambiguous,At(24,17),At(24,18),"Ambiguous new");
            goodCommitted=File.ReadAllText(file);
            var older=JsonSerializer.Deserialize<List<LegacyEntry>>(goodCommitted)!;
            int index=older.FindIndex(e=>e.Id==ambiguous.Id);
            older[index]=older[index] with {Start=At(25,17),Title="Third state"};
            File.WriteAllText(file,JsonSerializer.Serialize(older));
            string altered=File.ReadAllText(file),oldSpans=File.ReadAllText(companion),savedJournal=File.ReadAllText(journal);
            await Failure(()=>storage.Read(),"journal with third base fingerprint fails closed");
            await Failure(()=>storage.Add(At(25,18),"No overwrite"),"third base fingerprint blocks mutation");
            Check(File.ReadAllText(file)==altered && File.ReadAllText(companion)==oldSpans && File.ReadAllText(journal)==savedJournal,
                "unresolved fingerprint mismatch preserves base, sidecar and journal bytes");
            File.WriteAllText(file,goodCommitted);
        }
        var recovered=await storage.Add(At(25,19),"After exact recovery");
        Check(recovered.Single(e=>e.Id==ambiguous.Id).Title=="Ambiguous new" && !File.Exists(journal),
            "restoring exact committed fingerprint allows sidecar recovery");
        baseBytes=File.ReadAllText(file);spanBytes=File.ReadAllText(companion);
        File.WriteAllText(journal,"{bad");
        await Failure(()=>storage.Read(),"malformed edit journal read fails");
        await Failure(()=>storage.Add(At(25,20),"Cannot overwrite corrupt log"),"malformed journal blocks mutation");
        Check(File.ReadAllText(journal)=="{bad" && File.ReadAllText(file)==baseBytes && File.ReadAllText(companion)==spanBytes,
            "corrupt recovery journal and both valid files untouched");
        File.WriteAllText(journal,new string('x',8193));
        await Failure(()=>storage.Read(),"oversized recovery journal refused");
        File.Delete(journal);

        // A sidecar edit unrelated to either journal fingerprint is a conflict,
        // not permission to overwrite an older/newer writer's duration.
        var metaConflict=(await storage.AddTimed(At(23,13),At(23,14),"Metadata conflict old")).Single(e=>e.Title=="Metadata conflict old");
        string expectedSpans=File.ReadAllText(companion);
        using(var locked=new FileStream(companion,FileMode.Open,FileAccess.Read,FileShare.Read))
            await storage.UpdateTimed(metaConflict,At(24,13),At(24,14),"Metadata conflict new");
        var tampered=JsonSerializer.Deserialize<List<MetadataEntry>>(File.ReadAllText(companion))!;
        int metaIndex=tampered.FindIndex(e=>e.Id==metaConflict.Id);
        tampered[metaIndex]=tampered[metaIndex] with {End=At(23,15)};
        File.WriteAllText(companion,JsonSerializer.Serialize(tampered));
        string tamperedBytes=File.ReadAllText(companion),metaBase=File.ReadAllText(file),metaJournal=File.ReadAllText(journal);
        await Failure(()=>storage.Read(),"journal with a third metadata value fails closed");
        await Failure(()=>storage.Add(At(25,21),"Do not overwrite metadata"),"unexpected metadata blocks new mutations");
        Check(File.ReadAllText(companion)==tamperedBytes && File.ReadAllText(file)==metaBase && File.ReadAllText(journal)==metaJournal,
            "unexpected metadata recovery never overwrites any file");
        File.WriteAllText(companion,expectedSpans);
        var metaRecovered=await storage.Add(At(25,22),"After metadata restored");
        Check(metaRecovered.Single(e=>e.Id==metaConflict.Id).Title=="Metadata conflict new" && !File.Exists(journal),
            "matching old metadata allows exact committed recovery");
        // Prior old-binary Start changes can leave stale same-ID metadata.
        var staleMeta=(await storage.AddTimed(At(26,15),At(26,16),"Stale meta source")).Single(e=>e.Title=="Stale meta source");
        var rollbackWriter=JsonSerializer.Deserialize<List<LegacyEntry>>(File.ReadAllText(file))!;
        int staleIndex=rollbackWriter.FindIndex(e=>e.Id==staleMeta.Id);
        rollbackWriter[staleIndex]=rollbackWriter[staleIndex] with {Start=At(27,15)};
        File.WriteAllText(file,JsonSerializer.Serialize(rollbackWriter));
        var orphanPoint=(await storage.Read()).Single(e=>e.Id==staleMeta.Id);
        Check(orphanPoint.End==null,"old moved row has no stale duration");
        var editedOrphan=(await storage.UpdatePoint(orphanPoint,At(28,15),"Stale orphan edited")).Single(e=>e.Id==staleMeta.Id);
        Check(editedOrphan.End==null && editedOrphan.Id==staleMeta.Id &&
            !File.ReadAllText(companion).Contains(staleMeta.Id.ToString(),StringComparison.OrdinalIgnoreCase) && !File.Exists(journal),
            "point edit prunes stale same-ID metadata without reattaching it");
    }
}
