using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace WinNotch.Audio;

internal static class AppMixer
{
    internal sealed record Row(string Key, string Name, int Percent, ImageSource? Icon = null, string? MasterEndpointId = null)
    {
        internal WriteTarget Target => new(Key, MasterEndpointId);
    }

    // Display key stays stable; the master setter must use the identity
    // observed with the reading, not resolve a new device from that key.
    internal readonly record struct WriteTarget(string Key, string? MasterEndpointId)
    {
        internal bool IsMaster => Key == Master;
    }
    internal readonly record struct WriteIntent(WriteTarget Target, int Percent);
    const string Master = "master";

    internal static List<Row> Read()
    {
        List<Row> rows = [];
        using var enumerator = new MMDeviceEnumerator();
        if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            using var output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            rows.Add(new(Master, Ui.Pick("Общая громкость", "Master volume"), Percent(output.AudioEndpointVolume.MasterVolumeLevelScalar), MasterEndpointId: output.ID));
        }
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        Visit(enumerator, (device, session, key, name) =>
        {
            if (seen.Add(key)) rows.Add(new(key, name, Percent(session.SimpleAudioVolume.Volume), IconOf(session.GetProcessID)));
        });
        return rows;
    }

    internal static bool Write(WriteTarget target, int percent)
    {
        float level = Math.Clamp(percent, 0, 100) / 100f;
        using var enumerator = new MMDeviceEnumerator();
        if (target.IsMaster)
        {
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return false;
            using var output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return TryWriteMaster(target, output.ID, value => output.AudioEndpointVolume.MasterVolumeLevelScalar = value, percent);
        }
        bool applied = false;
        Visit(enumerator, (_, session, key, _) =>
        {
            if (!MatchesSession(target, key)) return;
            session.SimpleAudioVolume.Volume = level;
            applied = true;
        });
        return applied;
    }

    // The same captured MMDevice supplies both actual ID and native setter;
    // a later default change cannot redirect this callback to another device.
    internal static bool TryWriteMaster(WriteTarget target, string? actualEndpointId, Action<float> set, int percent)
    {
        if (!target.IsMaster || string.IsNullOrWhiteSpace(target.MasterEndpointId) ||
            !string.Equals(target.MasterEndpointId, actualEndpointId, StringComparison.Ordinal)) return false;
        set(Math.Clamp(percent, 0, 100) / 100f);
        return true;
    }

    internal static bool MatchesSession(WriteTarget target, string key) =>
        !target.IsMaster && string.Equals(target.Key, key, StringComparison.OrdinalIgnoreCase);

    static ImageSource? IconOf(uint id)
    {
        try
        {
            if (id == 0) return null;
            var path = Windowing.Desktop.ImagePath(id);
            if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\")) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(20,20));
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    static int Percent(float level) => (int)Math.Round(level * 100);

    static void Visit(MMDeviceEnumerator enumerator, Action<MMDevice, AudioSessionControl, string, string> visit)
    {
        foreach (var output in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (output)
            {
                try
                {
                    var manager = output.AudioSessionManager;
                    manager.RefreshSessions();
                    var sessions = manager.Sessions;
                    for (int index = 0; index < sessions.Count; index++)
                    {
                        try
                        {
                            using var session = sessions[index];
                            if (session.State == AudioSessionState.AudioSessionStateExpired) continue;
                            if (session.IsSystemSoundsSession) { visit(output, session, "system", Ui.Pick("Системные звуки", "System sounds")); continue; }
                            using var process = Process.GetProcessById((int)session.GetProcessID);
                            string name = process.ProcessName;
                            visit(output, session, "app:" + name, string.IsNullOrWhiteSpace(session.DisplayName) ? name : session.DisplayName);
                        }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                        { Trace.TraceWarning(ex.Message); }
                    }
                }
                catch (System.Runtime.InteropServices.COMException ex) { Trace.TraceWarning(ex.Message); }
            }
        }
    }
}
