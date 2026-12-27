using System.Threading;
using WinNotch.Widgets;

namespace WinNotch.Integration;

// One source per window. UI consumers never initiate their own periodic requests.
internal sealed class LiveData : IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource lifetime = new();
    readonly PerformanceSample metrics = new();
    long nextPet, nextLimits, nextWeather, nextCharge, nextSample;
    bool checking, forecasting, sampling, collecting, disposed;
    public CodexLimits.Window[] Limits { get; private set; } = [];
    internal PetLibrary Pets { get; } = new();
    internal bool? CodexInstalled { get; private set; }
    internal CodexLimits.Window? DisplayLimit => CodexLimits.DisplayWindow(Limits);
    internal event Action? CodexInstallationChanged;
    public DateTime? Updated { get; private set; }
    internal string QuotaHint => Limits.Length == 0 ? Ui.Pick("Лимиты Codex недоступны", "Codex limits unavailable")
        : "Codex · " + string.Join(" / ", Array.ConvertAll(Limits, w => $"{w.Remaining}%")) + Ui.Pick(" осталось", " left") +
          (DisplayLimit?.Reset is { } reset ? Ui.Pick(" · сброс ", " · resets ") + reset.ToString("dd.MM HH:mm") : "");
    public bool LimitsFailed { get; private set; }
    public Forecast? Weather { get; private set; }
    public string City { get; private set; } = "";
    public DateTime ForecastTime { get; private set; }
    public bool WeatherFailed { get; private set; }
    public PerformanceSample.Values Load { get; private set; }
    public string Charge { get; private set; } = "—";
    internal int? Headset { get; private set; }
    internal int? Mouse { get; private set; }
    public string Details { get; private set; } = "";
    internal event Action? Changed, ForecastChanged, LimitsChanged;
    internal Func<bool>? NeedMetrics;
    internal LiveData() => timer.Tick += Tick;

    internal void SetActive(bool visible)
    {
        if (disposed || visible == timer.IsEnabled) return;
        timer.IsEnabled = visible;
        if (visible) Tick(null, EventArgs.Empty);
    }

    internal void SetCity(string city)
    {
        if (City == city) return;
        City = city;
        Weather = null;
        WeatherFailed = false;
        nextWeather = 0;
        ForecastChanged?.Invoke();
        if (timer.IsEnabled) Tick(null, EventArgs.Empty);
    }

    void Tick(object? sender, EventArgs args)
    {
        long now = Environment.TickCount64;
        if (CodexInstalled == true && now >= nextPet)
        {
            nextPet = now + 30000;
            _ = Pets.Load(checkOnly:true);
        }
        if (!checking && now >= nextLimits) _ = FetchLimits();
        if (!forecasting && City.Length > 0 && now >= nextWeather) _ = FetchWeather();
        if (!collecting && now >= nextCharge) _ = FetchCharge();
        if (!sampling && now >= nextSample && NeedMetrics?.Invoke() == true) _ = Sample();
        Changed?.Invoke();
    }

    internal void SetCodexInstalled(bool installed)
    {
        if (CodexInstalled == installed) return;
        CodexInstalled = installed;
        if (installed) _ = Pets.Load();
        if (!installed)
        {
            Limits = [];
            Updated = null;
            LimitsFailed = false;
        }
        CodexInstallationChanged?.Invoke();
    }

    async Task FetchLimits()
    {
        checking = true;
        using var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        token.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var executable = await Task.Run(CodexLimits.FindExecutable);
            if (disposed) return;
            SetCodexInstalled(executable != null);
            if (executable == null)
            {
                nextLimits = Environment.TickCount64 + 60000;
                return;
            }
            Limits = await Task.Run(() => CodexLimits.Read(token.Token, executable));
            Updated = DateTime.Now;
            LimitsFailed = Limits.Length == 0;
        }
        catch { LimitsFailed = true; }
        finally { checking = false; }
        long delay = LimitsFailed ? 60000 : 300000;
        if (DisplayLimit?.Reset is { } reset)
        {
            double ms = (reset - DateTimeOffset.Now).TotalMilliseconds;
            delay = ms > 0 ? Math.Min(delay, (long)ms + 1000) : 60000;
        }
        nextLimits = Environment.TickCount64 + delay;
        if (!disposed)
        {
            LimitsChanged?.Invoke();
            Changed?.Invoke();
        }
    }

    async Task FetchWeather()
    {
        forecasting = true;
        string city = City;
        try
        {
            var forecast = await Task.Run(() => Forecast.Read(city, lifetime.Token));
            if (city != City || disposed) return;
            Weather = forecast;
            ForecastTime = DateTime.Now;
            WeatherFailed = false;
        }
        catch { if (city == City) WeatherFailed = true; }
        finally { forecasting = false; }
        if (disposed || city != City) return;
        nextWeather = Environment.TickCount64 + (WeatherFailed ? 120000 : 1200000);
        ForecastChanged?.Invoke();
    }

    async Task FetchCharge()
    {
        collecting = true;
        try
        {
            var summary = await Task.Run(PeripheralCharge.Read);
            Charge = summary.Label;
            Details = summary.Details;
            Headset = summary.Headset;
            Mouse = summary.Mouse;
        }
        catch { Charge = "—"; Details = ""; Headset = Mouse = null; }
        finally { collecting = false; nextCharge = Environment.TickCount64 + 60000; }
    }

    async Task Sample()
    {
        sampling = true;
        nextSample = Environment.TickCount64 + 950;
        try { Load = await Task.Run(() => metrics.Read(Settings.GameMetrics.Cpu | Settings.GameMetrics.Gpu | Settings.GameMetrics.Ram)); }
        catch { Load = default; }
        finally { sampling = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        lifetime.Cancel();
        _ = Task.Run(metrics.Dispose);
    }
}
