using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using WinNotch.Integration;

internal static class WeatherDetailCheck
{
    static int checks;
    static void Check(bool state,string name)
    {if(!state)throw new InvalidOperationException("Weather detail: "+name);checks++;Console.WriteLine("OK Weather detail "+name);}
    static DateTimeOffset Utc(int year,int month,int day,int hour=0,int minute=0)=>
        new(year,month,day,hour,minute,0,TimeSpan.Zero);
    static Forecast Parse(Dictionary<string,object?> root)
    {using var doc=JsonDocument.Parse(JsonSerializer.Serialize(root));return Forecast.Parse("Synthetic forecast",doc.RootElement);}
    static Dictionary<string,object?> Response(DateTimeOffset first,int offsetSeconds,string? zone,object[]? times=null)
    {
        int count=times?.Length??120;
        var offset=TimeSpan.FromSeconds(offsetSeconds);
        var day=first.ToOffset(offset).Date;
        var dayTimes=Enumerable.Range(0,5).Select(i=>new DateTimeOffset(day.AddDays(i),offset).ToUnixTimeSeconds()).ToArray();
        return new()
        {
            ["timezone"]=zone,["utc_offset_seconds"]=offsetSeconds,
            ["current"]=new Dictionary<string,object?>
            {
                ["time"]=first.AddMinutes(15).ToUnixTimeSeconds(),["temperature_2m"]=-3.5,["weather_code"]=2,
                ["wind_speed_10m"]=18,["relative_humidity_2m"]=67
            },
            ["daily"]=new Dictionary<string,object?>
            {
                ["time"]=dayTimes,["temperature_2m_min"]=new[]{-5,-4,-3,-2,-1},
                ["temperature_2m_max"]=new[]{1,2,3,4,5},["weather_code"]=new[]{1,2,3,4,5}
            },
            ["hourly"]=new Dictionary<string,object?>
            {
                ["time"]=times??Enumerable.Range(0,count).Select(i=>(object)first.AddHours(i).ToUnixTimeSeconds()).ToArray(),
                ["temperature_2m"]=Enumerable.Range(0,count).Select(i=>-8d+i/10d).ToArray(),
                ["weather_code"]=Enumerable.Repeat(2,count).ToArray(),
                ["wind_speed_10m"]=Enumerable.Repeat(18d,count).ToArray(),
                ["relative_humidity_2m"]=Enumerable.Repeat(70,count).ToArray(),
                ["precipitation_probability"]=Enumerable.Repeat(25,count).ToArray()
            },
            ["hourly_units"]=new Dictionary<string,object?>
            {
                ["temperature_2m"]="°C",["weather_code"]="wmo code",["wind_speed_10m"]="km/h",
                ["relative_humidity_2m"]="%",["precipitation_probability"]="%"
            }
        };
    }
    static Dictionary<string,object?> Fields(Dictionary<string,object?> root)=>(Dictionary<string,object?>)root["hourly"]!;
    static Dictionary<string,object?> Daily(Dictionary<string,object?> root)=>(Dictionary<string,object?>)root["daily"]!;
    static Dictionary<string,object?> Current(Dictionary<string,object?> root)=>(Dictionary<string,object?>)root["current"]!;

    static void ParseTests()
    {
        string url=Forecast.ForecastUrl(12.5,-30.75);
        Check(url.StartsWith("https://api.open-meteo.com/v1/forecast?",StringComparison.Ordinal)&&
            url.Contains("latitude=12.5&longitude=-30.75")&&url.Contains("timeformat=unixtime")&&
            url.Contains("timezone=auto")&&url.Contains("forecast_days=5")&&
            url.Contains("current=temperature_2m,weather_code,wind_speed_10m,relative_humidity_2m")&&
            url.Contains("daily=weather_code,temperature_2m_max,temperature_2m_min")&&
            url.Contains("hourly=temperature_2m,weather_code,wind_speed_10m,relative_humidity_2m,precipitation_probability")&&
            url.Contains("temperature_unit=celsius&wind_speed_unit=kmh"),"same personal-beta forecast request contains existing current/daily plus hourly UTC fields and explicit units");

        // Spring DST: 01:00 -05 then 03:00 -04. Use actual UTC instants;
        // selected city local time must not depend on the machine's timezone.
        var start=Utc(2026,3,8,5);
        var spring=Parse(Response(start,-18000,"America/New_York"));
        var detail=spring.Detail!;
        Check(spring.Temperature==-3.5&&spring.Code==2&&spring.Wind==18&&spring.Humidity==67&&spring.Days.Length==5&&
            spring.Days[0].Date==new DateTime(2026,3,8)&&spring.Days[0].Low==-5&&spring.Days[4].High==5,
            "numeric provider daily dates use response offset; current/five-day readings unchanged");
        Check(detail.ProviderDate==new DateOnly(2026,3,8)&&detail.ProviderOffset==TimeSpan.FromHours(-5)&&
            detail.TimeZoneId=="America/New_York"&&detail.HasTimeZoneRules&&detail.CurrentValidAtUtc==start.AddMinutes(15)&&
            detail.CurrentLocalTime?.Hour==0,"model current valid instant and city/provider dates distinct from fetch time");
        Check(detail.ForecastSamples.Count==120&&detail.ForecastSamples[0] is {Temperature:-8,Code:2,WindKmh:18,Humidity:70,PrecipitationProbability:25},
            "actual hourly values including probability preserved without synthesis");
        Check(detail.ForecastSamples[1].LocalTime is {Hour:1} before&&before.Offset==TimeSpan.FromHours(-5)&&
            detail.ForecastSamples[2].LocalTime is {Hour:3} after&&after.Offset==TimeSpan.FromHours(-4),
            "spring-forward skipped city wall hour, both true UTC instants retained");
        var now=start.AddMinutes(30);
        var next=detail.Next24Hours(now);
        Check(next.Count==24&&next[0].ValidAtUtc==start.AddHours(1)&&next[^1].ValidAtUtc==start.AddHours(24)&&
            next.All(hour=>hour.ValidAtUtc>=now&&hour.ValidAtUtc<now.AddHours(24)),
            "rolling next 24 elapsed hours excludes all earlier forecast slots, no observed history");
        Check(detail.Next24Hours(now.ToOffset(TimeSpan.FromHours(9))).SequenceEqual(next),"same instant in another machine offset produces exactly same forecast set");
        Check(detail.Next24Hours(start).Count==24&&detail.Next24Hours(start)[^1].ValidAtUtc==start.AddHours(23),
            "inclusive now/exclusive 24h deadline");
        Check(detail.Next24Hours(start.AddDays(6)).Count==0,"expired forecast provides no fake hourly timeline");

        // Fall DST: 01:00 occurs at distinct offsets and UTC instants.
        start=Utc(2026,11,1,4);
        var fall=Parse(Response(start,-14400,"America/New_York"));
        detail=fall.Detail!;
        Check(detail.ForecastSamples[1].LocalTime is {Hour:1} repeated1&&detail.ForecastSamples[2].LocalTime is {Hour:1} repeated2&&
            repeated1.Offset==TimeSpan.FromHours(-4)&&repeated2.Offset==TimeSpan.FromHours(-5)&&
            detail.ForecastSamples[1].ValidAtUtc!=detail.ForecastSamples[2].ValidAtUtc,
            "fall-back repeated city wall hour is not a duplicate UTC instant");
        Check(fall.Days[1].Date==new DateTime(2026,11,2),
            "actual daily API fixed-offset date not moved to previous day by DST-aware conversion");
        Check(detail.Next24Hours(start.AddMinutes(30)).Count==24,"fall-back still 24 actual elapsed-hour samples");
        var half=Parse(Response(Utc(2026,4,1,18,30),19800,"Asia/Kolkata")).Detail!;
        Check(half.HasTimeZoneRules&&half.ForecastSamples[0].LocalTime is {Hour:0,Minute:0} local&&local.Offset==TimeSpan.FromMinutes(330),
            "non-whole-hour city timezone labels actual timestamp without PC timezone assumption");

        var unknown=Parse(Response(start,10800,"Synthetic/UnknownZone"));
        Check(unknown.Detail is {HasTimeZoneRules:false} u&&u.ProviderOffset==TimeSpan.FromHours(3)&&
            u.ForecastSamples.All(h=>h.LocalTime==null)&&u.Next24Hours(start).Count==24&&u.CurrentLocalTime==null,
            "unresolved timezone retains UTC forecast only, no fake local/DST labels");
        var legacy=Response(start,10800,null);
        Daily(legacy)["time"]=new[]{"2026-11-01","2026-11-02","2026-11-03","2026-11-04","2026-11-05"};
        legacy.Remove("utc_offset_seconds");legacy.Remove("timezone");legacy.Remove("hourly");
        Current(legacy).Remove("time");
        var old=Parse(legacy);
        Check(old.Detail==null&&old.Days.Length==5&&old.Days[0].Date==new DateTime(2026,11,1)&&old.Temperature==-3.5,
            "old ISO current+five-day response without hour/timezone stays fully compatible");
        legacy["hourly"]=Fields(Response(start,10800,null));
        Check(Parse(legacy).Detail is {HasTimeZoneRules:false} utcOnly&&utcOnly.ProviderOffset==null&&utcOnly.ForecastSamples.Count==120&&
            utcOnly.ForecastSamples.All(h=>h.LocalTime==null),"absolute epoch hours survive missing timezone metadata with UTC labels");
        var missingOffset=Response(start,-14400,"America/New_York");missingOffset.Remove("utc_offset_seconds");
        bool dateUnavailable=false;try{Parse(missingOffset);}catch(FormatException){dateUnavailable=true;}
        Check(dateUnavailable,"missing numeric daily offset not guessed; provider daily boundaries unavailable");

        // Exact timestamp parsing of older provider fixed offset + explicit offset.
        var older=Response(start,-14400,"America/New_York",
            ["2026-11-01T01:00-04:00","2026-11-01T01:00-05:00","2026-11-01T03:00","2026-11-01T10:00Z"]);
        var olderDetail=Parse(older).Detail!;
        Check(olderDetail.ForecastSamples.Select(h=>h.ValidAtUtc).SequenceEqual(
            [Utc(2026,11,1,5),Utc(2026,11,1,6),Utc(2026,11,1,7),Utc(2026,11,1,10)]),
            "older ISO hour timestamps use explicit or documented provider fixed offset, never PC zone");
        var isoNoOffset=Response(start,-14400,null,["2026-11-01T01:00"]);
        Daily(isoNoOffset)["time"]=new[]{"2026-11-01","2026-11-02","2026-11-03","2026-11-04","2026-11-05"};
        isoNoOffset.Remove("utc_offset_seconds");
        Check(Parse(isoNoOffset).Detail!.ForecastSamples.Count==0,"naive ISO hour without provider offset not fabricated as instant");

        // Divergent lengths/malformed arrays must never shift neighboring
        // samples. Duplicate timestamp retained neither first nor last.
        var dirty=Response(start,-14400,"America/New_York",
            [start.ToUnixTimeSeconds(),"not a timestamp",start.AddHours(2).ToUnixTimeSeconds(),
             start.AddHours(2).ToUnixTimeSeconds(),start.AddHours(5).ToUnixTimeSeconds(),long.MaxValue,start.AddHours(7).ToUnixTimeSeconds()]);
        Fields(dirty)["temperature_2m"]=new object?[]{-4,99,10,20,"bad",null,0};
        Fields(dirty)["weather_code"]=new object?[]{1,2,3,2,4,0,95};
        Fields(dirty)["relative_humidity_2m"]=new[]{30,31,32}; // length mismatch => entirely unknown
        Fields(dirty)["wind_speed_10m"]=new[]{10,20,30,40,50,60,70};
        ((Dictionary<string,object?>)dirty["hourly_units"]!)["wind_speed_10m"]="mph";
        Fields(dirty)["precipitation_probability"]=new object?[]{0,99,3,4,101,null,60};
        var partial=Parse(dirty);
        var hours=partial.Detail!.ForecastSamples;
        Check(hours.Select(h=>h.ValidAtUtc).SequenceEqual([start,start.AddHours(5),start.AddHours(7)]),
            "invalid and duplicate instants dropped, actual gap remains");
        Check(hours[0] is {Temperature:-4,Code:1,PrecipitationProbability:0,Humidity:null,WindKmh:null}&&
            hours[1] is {Temperature:null,Code:null,PrecipitationProbability:null,Humidity:null,WindKmh:null}&&
            hours[2] is {Temperature:0,Code:95,PrecipitationProbability:60,Humidity:null,WindKmh:null},
            "field nulls, invalid code/probability, genuine zeros, unit mismatch and lengths handled by same-index data only");
        Check(partial.Days.Length==5&&partial.Temperature==-3.5&&partial.Detail.Next24Hours(start).Count==3,"partial real hours retain current/five-day; no fixed 24-card padding");

        var nulls=Response(start,-14400,"America/New_York",[start.ToUnixTimeSeconds(),start.AddHours(1).ToUnixTimeSeconds()]);
        Fields(nulls)["temperature_2m"]=new object?[]{null,-999};
        Fields(nulls)["weather_code"]=null;
        Fields(nulls)["relative_humidity_2m"]=new object?[]{0,105};
        Fields(nulls)["wind_speed_10m"]=new object?[]{-1,36};
        Fields(nulls)["precipitation_probability"]=new object?[]{-5,0};
        hours=Parse(nulls).Detail!.ForecastSamples;
        Check(hours[0] is {Temperature:null,Code:null,Humidity:0,WindKmh:null,PrecipitationProbability:null}&&
            hours[1] is {Temperature:null,Humidity:null,WindKmh:36,PrecipitationProbability:0},"missing/invalid numerical readings remain unknown; valid zero distinct");
        var noHours=Response(start,-14400,"America/New_York");noHours["hourly"]="invalid";
        Check(Parse(noHours) is {Days.Length:5,Detail.ForecastSamples.Count:0},"malformed optional hourly object never hides current/daily");
        var oversized=Response(start,-14400,"America/New_York",Enumerable.Range(0,257).Select(i=>(object)start.AddHours(i).ToUnixTimeSeconds()).ToArray());
        Check(Parse(oversized) is {Days.Length:5,Detail.ForecastSamples.Count:0},"hour array length bounded without hiding five-day forecast");
        var malformedUnits=Response(start,-14400,"America/New_York");Fields(malformedUnits)["temperature_2m"]="wrong";
        Check(Parse(malformedUnits).Detail!.ForecastSamples.All(h=>h.Temperature==null),"malformed hourly field array not used");
        var invalidUnits=Response(start,-14400,"America/New_York");invalidUnits["hourly_units"]="broken";
        Check(Parse(invalidUnits).Detail!.ForecastSamples.All(h=>h.Temperature==null&&h.Code==null&&h.WindKmh==null&&
            h.Humidity==null&&h.PrecipitationProbability==null),"invalid supplied unit metadata suppresses readings but preserves real timestamps");
        var raw=new List<ForecastHour>{new(start,null,1,null,null,null,null)};
        var immutable=new ForecastDetail(null,null,false,DateOnly.FromDateTime(start.Date),null,null,raw);
        raw.Clear();Check(immutable.ForecastSamples.Count==1,"published detail owns immutable forecast sample collection");
    }

    sealed class Request(string city,CancellationToken token)
    {
        internal readonly string City=city;
        internal readonly CancellationToken Token=token;
        internal readonly TaskCompletionSource<Forecast> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    sealed class FakeProvider
    {
        readonly object gate=new();
        readonly List<Request> calls=[];
        internal int Calls{get{lock(gate)return calls.Count;}}
        internal Request At(int index){lock(gate)return calls[index];}
        internal Task<Forecast> Read(string city,CancellationToken token)
        {
            // Purposefully ignores cancellation until fixture resolves it.
            // No actual network, geocoder, account or process.
            var request=new Request(city,token);
            lock(gate)calls.Add(request);
            return request.Result.Task;
        }
    }
    static void Until(Func<bool> done,string reason)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var dispatcher=Dispatcher.CurrentDispatcher;
        while(!done()&&clock.ElapsedMilliseconds<8000)
        {
            var frame=new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(1);
        }
        if(!done())throw new TimeoutException(reason);
    }
    static void Wait(Task task){Until(()=>task.IsCompleted,"weather synthetic task did not settle");task.GetAwaiter().GetResult();}
    static Task Fetch(LiveData source)=>(Task)typeof(LiveData).GetMethod("FetchWeather",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(source,null)!;
    static Forecast Fixture(string city)=>Parse(Response(Utc(2026,3,8,5),-18000,"America/New_York")) with{Place=city};

    static void GenerationTests()
    {
        var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var fake=new FakeProvider();using var source=new LiveData(fake.Read);
            int changed=0;source.ForecastChanged+=()=>changed++;
            source.SetCity("Fixture A");source.RefreshWeather();
            Check(fake.Calls==0&&source.Weather==null&&!source.WeatherFetching,"inactive source never auto-fetches on city or refresh");
            var first=Fetch(source);Until(()=>fake.Calls==1,"first fake request not started");
            var old=fake.At(0);
            Check(source.WeatherFetching&&old.City=="Fixture A","actual weather worker captured first city and active request");
            var ignored=Fetch(source);Wait(ignored);
            Check(fake.Calls==1,"concurrent refresh cannot start duplicate provider call");

            // Prior implementation only compared string city and accepted
            // this old A after A→B→A despite distinct selection generations.
            source.SetCity("Fixture B");source.SetCity("Fixture A");
            Check(old.Token.IsCancellationRequested&&source.Weather==null&&source.ForecastTime==default&&source.WeatherFetching,
                "city generation invalidates request and clears old forecast timestamp while old worker settles");
            Wait(Fetch(source));Check(fake.Calls==1,"new city cannot overlap canceling old uncooperative provider");
            var obsolete=Fixture("obsolete A");old.Result.SetResult(obsolete);Wait(first);
            Check(source.Weather==null&&source.ForecastTime==default&&!source.WeatherFailed&&!source.WeatherFetching,
                "late A→B→A success cannot publish obsolete A");
            var second=Fetch(source);Until(()=>fake.Calls==2,"second fake request not started");
            var current=fake.At(1);var fresh=Fixture("new A");
            current.Result.SetResult(fresh);Wait(second);
            Check(ReferenceEquals(source.Weather,fresh)&&source.ForecastTime!=default&&!source.WeatherFailed&&
                !source.WeatherFetching,"only new generation actual forecast is published");
            var stamp=source.ForecastTime;
            int callsBefore=fake.Calls;
            _=source.Weather!.Detail!.Next24Hours(Utc(2026,3,8,6));
            _=source.Weather.Detail.Next24Hours(Utc(2026,3,8,7));
            Check(fake.Calls==callsBefore&&ReferenceEquals(source.Weather,fresh),"opening detail/projection is cache-only, zero additional provider requests");

            var retry=Fetch(source);Until(()=>fake.Calls==3,"same-city refresh not started");
            fake.At(2).Result.SetException(new IOException("Fake offline"));
            Wait(retry);
            Check(source.WeatherFailed&&ReferenceEquals(source.Weather,fresh)&&source.ForecastTime==stamp&&!source.WeatherFetching,
                "same-place refresh failure retains stamped snapshot, explicitly stale");
            var oldFailure=Fetch(source);Until(()=>fake.Calls==4,"old failure request");
            source.SetCity("Fixture B");
            Check(source.Weather==null&&source.ForecastTime==default&&!source.WeatherFailed&&fake.At(3).Token.IsCancellationRequested,
                "new city clears previous stale value rather than presenting it");
            fake.At(3).Result.SetException(new IOException("Canceled old A"));
            Wait(oldFailure);
            Check(source.Weather==null&&!source.WeatherFailed&&!source.WeatherFetching,"late old-city failure never marks new city unavailable");
            var third=Fetch(source);Until(()=>fake.Calls==5,"new city B request");
            var b=Fixture("new B");fake.At(4).Result.SetResult(b);Wait(third);
            Check(ReferenceEquals(source.Weather,b)&&source.City=="Fixture B","new city actual forecast replaces prior city");
            var clearing=Fetch(source);Until(()=>fake.Calls==6,"clear path request");
            source.SetCity("");fake.At(5).Result.SetResult(Fixture("obsolete B"));Wait(clearing);
            Wait(Fetch(source));
            Check(source.Weather==null&&source.ForecastTime==default&&!source.WeatherFailed&&fake.Calls==6,
                "explicit cleared city invalidates in-flight result and does not request unnamed location");
            source.SetCity("Fixture C");var disposing=Fetch(source);Until(()=>fake.Calls==7,"disposal request");
            int beforeDispose=changed;
            source.Dispose();fake.At(6).Result.SetResult(Fixture("after disposal"));Wait(disposing);
            Check(fake.At(6).Token.IsCancellationRequested&&source.Weather==null&&changed==beforeDispose&&!source.WeatherFetching,
                "disposed source cancels and ignores late result without UI event");
            source.SetCity("Fixture D");Wait(Fetch(source));
            Check(fake.Calls==7&&source.City=="Fixture C","disposed source never requests again");

            var failureProvider=new FakeProvider();using var failedSource=new LiveData(failureProvider.Read);
            failedSource.SetCity("Fixture A");var failedOld=Fetch(failedSource);
            Until(()=>failureProvider.Calls==1,"obsolete equal-city failure request not started");
            failedSource.SetCity("Fixture B");failedSource.SetCity("Fixture A");
            failureProvider.At(0).Result.SetException(new IOException("Fake obsolete equal city failure"));Wait(failedOld);
            Check(failedSource.City=="Fixture A"&&failedSource.Weather==null&&failedSource.ForecastTime==default&&
                !failedSource.WeatherFailed&&!failedSource.WeatherFetching,
                "late A→B→A failure cannot mark new A generation unavailable");
        }
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }

    internal static void Run()
    {
        checks=0;ParseTests();GenerationTests();
        Console.WriteLine($"Weather detail: {checks} checks passed (synthetic only)");
    }
}