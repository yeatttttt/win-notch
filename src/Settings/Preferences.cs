using Microsoft.Win32;
using System.IO;
using System.Text.Json;

namespace WinNotch.Settings;

internal enum DockEdge { Top, Right, Bottom, Left }
internal sealed record DockPosition(string Monitor = "", DockEdge Edge = DockEdge.Top, bool Locked = false);

internal enum CapsuleStyle { Island, Notch }
internal enum CollapsedDensity { Compact, Standard, Detailed }

[Flags]
internal enum GameMetrics { Cpu = 1, Gpu = 2, Ram = 4, Clock = 8, Battery = 16, All = Cpu | Gpu | Ram | Clock | Battery }

[Flags]
internal enum HomeWidgets { None=0, Music=1, Volume=2, Brightness=4, Sony=8, Codex=16, Timer=32, Weather=64, System=128, Devices=256, Default=Music|Volume|Brightness|Sony|Codex|Timer|Weather, All=Default|Devices }
[Flags]
internal enum StripWidgets
{
    None = 0, Codex = 1, Cpu = 2, Gpu = 4, Ram = 8, Player = 16, Timer = 32, Devices = 64, Weather = 128, Clock = 256,
    Performance = Cpu | Gpu | Ram,
    All = Codex | Performance | Player | Timer | Devices | Weather | Clock
}

internal sealed record Preferences(bool Fullscreen = true, bool Visualizer = true, bool Alerts = true,
    bool HoverToOpen = true, CapsuleStyle Style = CapsuleStyle.Island, bool Compact = false, int Accent = 0,
    bool GameOverlay = false, GameMetrics Metrics = GameMetrics.All, string Games = "", string GameShortcut = "Alt+=",
    bool English = false, int Theme = 0, string City = "", int HiddenTabs = 0, bool AutoClipboard = true, DockPosition? Position = null,
    StripWidgets Strip = StripWidgets.All, bool RecordSystem = true, bool RecordMic = false,
    int VideoHeight = 1080, int VideoFps = 60, int VideoMbps = 14, bool ShowCollapsedCodec = true, int LowBatteryThreshold = 20, bool ShowPlayerTab = false, bool ShowCodexTab = false, HomeWidgets PinnedHome = HomeWidgets.Default,
    bool SectionFirst = true, int? SectionHiddenTabs = null, Capsule.CompactTab? StartupSection = null,
    Capsule.CompactTab? LastSection = null, CollapsedDensity Density = CollapsedDensity.Standard,
    bool CollapsedMediaTitle = true, bool CollapsedQuotaReset = true, bool CollapsedWeatherTemperature = true, bool CollapsedBatteryPercent = true)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "settings.json");
    static string Launch => $"\"{Environment.ProcessPath}\"";

    internal static Preferences Load()
    {
        try
        {
            if (File.Exists(FileName)) { var saved=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new(); return saved.Normalized(); }
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        return new(Style: CapsuleStyle.Notch, Compact: true, Accent: 1);
    }

    internal Preferences Normalized() => this with
    {
        PinnedHome=PinnedHome & HomeWidgets.All,
        StartupSection=StartupSection is Capsule.CompactTab startup && SectionNavigation.IsRoute(startup)? startup : null,
        LastSection=LastSection is Capsule.CompactTab last && SectionNavigation.IsRoute(last)? last : null,
        Density=Enum.IsDefined(Density)?Density:CollapsedDensity.Standard
    };

    internal static bool Startup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue("WinNotch") as string, Launch, StringComparison.OrdinalIgnoreCase);
    }

    static readonly object SaveLock = new();

    internal void Save(bool startup)
    {
        lock (SaveLock) SaveCore(startup);
    }

    internal static void SavePosition(DockPosition position)
    {
        lock (SaveLock) (Load() with { Position = position }).SaveCore(null);
    }

    internal static void SaveLastSection(Capsule.CompactTab tab)
    {
        if(!SectionNavigation.IsRoute(tab))return;
        lock (SaveLock) (Load() with { LastSection = tab }).SaveCore(null);
    }

    internal static void SaveHomePins(HomeWidgets pins)
    {
        lock (SaveLock) (Load() with { PinnedHome = pins & HomeWidgets.All }).SaveCore(null);
    }

    internal void SaveOnly()
    {
        lock (SaveLock) SaveCore(null);
    }

    void SaveCore(bool? startup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(Normalized()));
        if (startup.HasValue && startup != Startup())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (startup == true) key.SetValue("WinNotch", Launch);
            else key.DeleteValue("WinNotch", false);
        }
        File.Move(FileName + ".tmp", FileName, true);
    }
}
