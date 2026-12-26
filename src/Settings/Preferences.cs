using Microsoft.Win32;
using System.IO;
using System.Text.Json;

namespace WinNotch.Settings;

internal enum CapsuleStyle { Island, Notch }

[Flags]
internal enum GameMetrics { Cpu = 1, Gpu = 2, Ram = 4, Clock = 8, Battery = 16, All = Cpu | Gpu | Ram | Clock | Battery }

internal sealed record Preferences(bool Fullscreen = true, bool Visualizer = true, bool Alerts = true,
    bool HoverToOpen = true, CapsuleStyle Style = CapsuleStyle.Island, bool Compact = false, int Accent = 0,
    bool GameOverlay = false, GameMetrics Metrics = GameMetrics.All, string Games = "", string GameShortcut = "Alt+=",
    bool English = false, int Theme = 0, string City = "", int HiddenTabs = 0, bool AutoClipboard = true)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "settings.json");
    static string Launch => $"\"{Environment.ProcessPath}\"";

    internal static Preferences Load()
    {
        try
        {
            if (File.Exists(FileName)) return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new();
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        return new(Compact: true);
    }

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

    internal void SaveOnly()
    {
        lock (SaveLock) SaveCore(null);
    }

    void SaveCore(bool? startup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        if (startup.HasValue && startup != Startup())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (startup == true) key.SetValue("WinNotch", Launch);
            else key.DeleteValue("WinNotch", false);
        }
        File.Move(FileName + ".tmp", FileName, true);
    }
}
