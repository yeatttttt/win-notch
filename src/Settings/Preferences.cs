using Microsoft.Win32;
using System.IO;
using System.Text.Json;

namespace WinNotch.Settings;

internal enum CapsuleStyle { Island, Notch }

internal sealed record Preferences(string Monitor = "", bool Fullscreen = true, bool Visualizer = true, bool Alerts = true,
    bool HoverToOpen = true, CapsuleStyle Style = CapsuleStyle.Island)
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
        return new();
    }

    internal static bool Startup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue("WinNotch") as string, Launch, StringComparison.OrdinalIgnoreCase);
    }

    internal void Save(bool startup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        if (startup != Startup())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (startup) key.SetValue("WinNotch", Launch);
            else key.DeleteValue("WinNotch", false);
        }
        File.Move(FileName + ".tmp", FileName, true);
    }
}
