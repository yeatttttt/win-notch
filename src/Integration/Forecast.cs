using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

internal record Forecast(string Place, double Temperature, int Code, double Wind, int Humidity, Forecast.Day[] Days)
{
    internal record Day(DateTime Date, int Code, double Low, double High);
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 512_000 };

    internal static async Task<Forecast> Read(string city, CancellationToken token)
    {
        string language = Ui.English ? "en" : "ru";
        var lookup = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=" + language + "&name=" + Uri.EscapeDataString(city);
        using var places = JsonDocument.Parse(await Client.GetStringAsync(lookup, token));
        var place = places.RootElement.GetProperty("results")[0];
        var lat = place.GetProperty("latitude").GetDouble();
        var lon = place.GetProperty("longitude").GetDouble();
        string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&timezone=auto&forecast_days=5&current=temperature_2m,weather_code,wind_speed_10m,relative_humidity_2m&daily=weather_code,temperature_2m_max,temperature_2m_min");
        using var json = JsonDocument.Parse(await Client.GetStringAsync(url, token));
        return Parse(place.GetProperty("name").GetString() + " · " + place.GetProperty("country_code").GetString(), json.RootElement);
    }

    internal static Forecast Parse(string place, JsonElement root)
    {
        var current = root.GetProperty("current");
        var daily = root.GetProperty("daily");
        var days = new Day[5];
        for (int i = 0; i < days.Length; i++)
            days[i] = new(DateTime.ParseExact(daily.GetProperty("time")[i].GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                daily.GetProperty("weather_code")[i].GetInt32(), daily.GetProperty("temperature_2m_min")[i].GetDouble(),
                daily.GetProperty("temperature_2m_max")[i].GetDouble());
        return new(place, current.GetProperty("temperature_2m").GetDouble(), current.GetProperty("weather_code").GetInt32(),
            current.GetProperty("wind_speed_10m").GetDouble(), current.GetProperty("relative_humidity_2m").GetInt32(), days);
    }
}
