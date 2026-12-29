using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

// Forecast valid-time samples, not measured historical observations. The
// absolute UTC instant remains authoritative even if city timezone rules
// cannot be resolved on this Windows installation.
internal sealed record ForecastHour(DateTimeOffset ValidAtUtc,DateTimeOffset? LocalTime,double? Temperature,
    int? Code,double? WindKmh,int? Humidity,int? PrecipitationProbability);

internal sealed class ForecastDetail
{
    internal string? TimeZoneId {get;}
    internal TimeSpan? ProviderOffset {get;}
    internal bool HasTimeZoneRules {get;}
    internal DateOnly ProviderDate {get;}
    internal DateTimeOffset? CurrentValidAtUtc {get;}
    internal DateTimeOffset? CurrentLocalTime {get;}
    internal IReadOnlyList<ForecastHour> ForecastSamples {get;}

    internal ForecastDetail(string? timeZoneId,TimeSpan? providerOffset,bool hasTimeZoneRules,DateOnly providerDate,
        DateTimeOffset? currentValidAtUtc,DateTimeOffset? currentLocalTime,IEnumerable<ForecastHour> samples)
    {
        TimeZoneId=timeZoneId;ProviderOffset=providerOffset;HasTimeZoneRules=hasTimeZoneRules;
        ProviderDate=providerDate;CurrentValidAtUtc=currentValidAtUtc;CurrentLocalTime=currentLocalTime;
        // Exact UTC duplicates are ambiguous, not a second local DST hour.
        // Never silently choose arbitrary values or keep mutable caller arrays.
        ForecastSamples=Array.AsReadOnly(samples.GroupBy(h=>h.ValidAtUtc.UtcTicks).Where(group=>group.Count()==1)
            .Select(group=>group.Single()).OrderBy(h=>h.ValidAtUtc).ToArray());
    }

    // Real returned instants only, no interpolation, padding or past values.
    // UTC elapsed time, not 24 wall-clock hour labels on a DST transition.
    internal IReadOnlyList<ForecastHour> Next24Hours(DateTimeOffset now)=>
        Array.AsReadOnly(ForecastSamples.Where(hour=>
        {
            long delta=hour.ValidAtUtc.UtcTicks-now.UtcTicks;
            return delta>=0&&delta<TimeSpan.TicksPerDay;
        }).ToArray());
}

internal record Forecast(string Place,double Temperature,int Code,double Wind,int Humidity,Forecast.Day[] Days)
{
    internal record Day(DateTime Date,int Code,double Low,double High);
    internal ForecastDetail? Detail {get;init;}
    static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=512_000};
    const int MaxHours=256;

    internal static async Task<Forecast> Read(string city,CancellationToken token)
    {
        // Existing personal-beta public Open-Meteo provider only. Not a
        // commercial-use entitlement; the same one forecast request includes
        // hourly fields, not another request on Today/detail navigation.
        string language=Ui.English?"en":"ru";
        var lookup="https://geocoding-api.open-meteo.com/v1/search?count=1&language="+language+"&name="+Uri.EscapeDataString(city);
        using var places=JsonDocument.Parse(await Client.GetStringAsync(lookup,token));
        var place=places.RootElement.GetProperty("results")[0];
        var lat=place.GetProperty("latitude").GetDouble();
        var lon=place.GetProperty("longitude").GetDouble();
        using var json=JsonDocument.Parse(await Client.GetStringAsync(ForecastUrl(lat,lon),token));
        return Parse(place.GetProperty("name").GetString()+" · "+place.GetProperty("country_code").GetString(),json.RootElement);
    }

    internal static string ForecastUrl(double lat,double lon)
    {
        if(!double.IsFinite(lat)||!double.IsFinite(lon)||lat is <-90 or >90||lon is <-180 or >180)
            throw new ArgumentOutOfRangeException("Invalid forecast coordinates.");
        return FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&timezone=auto&timeformat=unixtime&forecast_days=5&temperature_unit=celsius&wind_speed_unit=kmh&current=temperature_2m,weather_code,wind_speed_10m,relative_humidity_2m&daily=weather_code,temperature_2m_max,temperature_2m_min&hourly=temperature_2m,weather_code,wind_speed_10m,relative_humidity_2m,precipitation_probability");
    }

    internal static Forecast Parse(string place,JsonElement root)
    {
        var current=root.GetProperty("current");
        var daily=root.GetProperty("daily");
        var offset=ReadOffset(root);
        var zoneId=Text(root,"timezone");
        var zone=FindZone(zoneId);
        var days=new Day[5];
        for(int i=0;i<days.Length;i++)
            days[i]=new(DayDate(daily.GetProperty("time")[i],offset),
                daily.GetProperty("weather_code")[i].GetInt32(),daily.GetProperty("temperature_2m_min")[i].GetDouble(),
                daily.GetProperty("temperature_2m_max")[i].GetDouble());
        var result=new Forecast(place,current.GetProperty("temperature_2m").GetDouble(),current.GetProperty("weather_code").GetInt32(),
            current.GetProperty("wind_speed_10m").GetDouble(),current.GetProperty("relative_humidity_2m").GetInt32(),days);
        // Detail fields are optional; malformed hourly content must not hide
        // an otherwise valid current model reading and five daily forecasts.
        var currentAt=Property(current,"time") is {} time?Instant(time,offset):null;
        var samples=Hours(root,offset,zone);
        if(zoneId==null&&offset==null&&currentAt==null&&samples.Count==0)return result;
        return result with{Detail=new ForecastDetail(zoneId,offset,zone!=null,DateOnly.FromDateTime(days[0].Date),
            currentAt,Local(currentAt,zone),samples)};
    }

    static JsonElement? Property(JsonElement value,string name)=>
        value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(name,out var found)?found:null;
    static string? Text(JsonElement value,string name)=>
        Property(value,name) is {ValueKind:JsonValueKind.String} found&&found.GetString() is {Length:>0 and <=128} text&&!string.IsNullOrWhiteSpace(text)?text:null;

    static TimeSpan? ReadOffset(JsonElement root)
    {
        if(Property(root,"utc_offset_seconds") is {ValueKind:JsonValueKind.Number} item&&item.TryGetInt32(out int seconds)&&
            seconds is >=-14*3600 and <=14*3600&&seconds%60==0)return TimeSpan.FromSeconds(seconds);
        return null;
    }

    static TimeZoneInfo? FindZone(string? id)
    {
        if(string.IsNullOrWhiteSpace(id))return null;
        try
        {
            if(TimeZoneInfo.TryFindSystemTimeZoneById(id,out var zone))return zone;
            if(TimeZoneInfo.TryConvertIanaIdToWindowsId(id,out var windows)&&TimeZoneInfo.TryFindSystemTimeZoneById(windows,out zone))return zone;
        }
        catch(Exception ex) when(ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException){}
        return null;
    }

    static DateTimeOffset? Local(DateTimeOffset? utc,TimeZoneInfo? zone)
    {
        if(utc==null||zone==null)return null;
        try{return TimeZoneInfo.ConvertTime(utc.Value,zone);}
        catch(ArgumentException){return null;}
    }

    static DateTime DayDate(JsonElement value,TimeSpan? providerOffset)
    {
        // Existing ISO-date fixtures and prior JSON remain compatible.
        if(value.ValueKind==JsonValueKind.String&&DateTime.TryParseExact(value.GetString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var date))return date;
        // Open-Meteo daily epochs use the request's fixed UTC offset for the
        // provider's daily boundaries. Do not relabel min/max across DST using
        // a different timezone offset at midnight.
        if(providerOffset is {} offset&&Instant(value,null) is {} utc)return utc.ToOffset(offset).Date;
        throw new FormatException("Forecast daily date is unavailable.");
    }

    static DateTimeOffset? Instant(JsonElement value,TimeSpan? providerOffset)
    {
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out long seconds))
        {
            try{return DateTimeOffset.FromUnixTimeSeconds(seconds);}
            catch(ArgumentOutOfRangeException){return null;}
        }
        if(value.ValueKind!=JsonValueKind.String||value.GetString() is not {Length:>0 and <=35} text)return null;
        // Exact explicit offsets/UTC also work for older ISO responses.
        if(DateTimeOffset.TryParseExact(text,["yyyy-MM-dd'T'HH:mmzzz","yyyy-MM-dd'T'HH:mm:sszzz"],
            CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal,out var absolute))return absolute;
        if(DateTimeOffset.TryParseExact(text,["yyyy-MM-dd'T'HH:mm'Z'","yyyy-MM-dd'T'HH:mm:ss'Z'"],
            CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out absolute))return absolute;
        // Older provider ISO timestamps have a fixed response offset. Never
        // silently use the PC timezone or guess a repeated local DST label.
        if(providerOffset is {} offset&&DateTime.TryParseExact(text,["yyyy-MM-dd'T'HH:mm","yyyy-MM-dd'T'HH:mm:ss"],
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var wall))
        {
            try{return new DateTimeOffset(wall,offset).ToUniversalTime();}
            catch(ArgumentException){return null;}
        }
        return null;
    }

    static IReadOnlyList<ForecastHour> Hours(JsonElement root,TimeSpan? offset,TimeZoneInfo? zone)
    {
        if(Property(root,"hourly") is not {ValueKind:JsonValueKind.Object} hourly||
           Property(hourly,"time") is not {ValueKind:JsonValueKind.Array} times)return [];
        int count=times.GetArrayLength();
        if(count==0||count>MaxHours)return [];
        var units=Property(root,"hourly_units");
        JsonElement? Field(string key,string unit)
        {
            // The request specifies units. If a response supplies a
            // contradictory or malformed unit, suppress that entire field.
            if(units is {} metadata)
            {
                if(metadata.ValueKind!=JsonValueKind.Object)return null;
                if(Property(metadata,key) is {} actualUnit&&
                   (actualUnit.ValueKind!=JsonValueKind.String||!string.Equals(actualUnit.GetString(),unit,StringComparison.OrdinalIgnoreCase)))return null;
            }
            // Do not align a shortened or shifted array by guessing positions.
            return Property(hourly,key) is {ValueKind:JsonValueKind.Array} values&&values.GetArrayLength()==count?values:null;
        }
        var temperature=Field("temperature_2m","°C");
        var codes=Field("weather_code","wmo code");
        var wind=Field("wind_speed_10m","km/h");
        var humidity=Field("relative_humidity_2m","%");
        var precipitation=Field("precipitation_probability","%");
        List<ForecastHour> samples=[];
        for(int i=0;i<count;i++)
        {
            if(Instant(times[i],offset) is not {} utc)continue;
            double? t=Number(temperature,i,-150,100),w=Number(wind,i,0,1000);
            int? code=Integer(codes,i,0,99);
            if(code.HasValue&&!KnownCode(code.Value))code=null;
            samples.Add(new(utc,Local(utc,zone),t,code,w,Integer(humidity,i,0,100),Integer(precipitation,i,0,100)));
        }
        return samples;
    }

    static double? Number(JsonElement? values,int i,double min,double max)=>
        values is {} array&&array[i] is {ValueKind:JsonValueKind.Number} item&&item.TryGetDouble(out double n)&&
        double.IsFinite(n)&&n>=min&&n<=max?n:null;
    static int? Integer(JsonElement? values,int i,int min,int max)=>
        Number(values,i,min,max) is {} value&&Math.Truncate(value)==value?(int)value:null;
    static bool KnownCode(int code)=>code is 0 or 1 or 2 or 3 or 45 or 48 or 51 or 53 or 55 or 56 or 57 or
        61 or 63 or 65 or 66 or 67 or 71 or 73 or 75 or 77 or 80 or 81 or 82 or 85 or 86 or 95 or 96 or 99;
}