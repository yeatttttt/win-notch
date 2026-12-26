using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace WinNotch.Audio;

internal static class AppMixer
{
    internal sealed record Row(string Key, string Name, int Percent);
    const string Master = "master";

    internal static List<Row> Read()
    {
        List<Row> rows = [];
        using var enumerator = new MMDeviceEnumerator();
        if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            using var output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            rows.Add(new(Master, Ui.Pick("Общая громкость", "Master volume"), Percent(output.AudioEndpointVolume.MasterVolumeLevelScalar)));
        }
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        Visit(enumerator, (device, session, key, name) =>
        {
            if (seen.Add(key)) rows.Add(new(key, name, Percent(session.SimpleAudioVolume.Volume)));
        });
        return rows;
    }

    internal static bool Write(string target, int percent)
    {
        float level = Math.Clamp(percent, 0, 100) / 100f;
        using var enumerator = new MMDeviceEnumerator();
        if (target == Master)
        {
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return false;
            using var output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            output.AudioEndpointVolume.MasterVolumeLevelScalar = level;
            return true;
        }
        bool applied = false;
        Visit(enumerator, (_, session, key, _) =>
        {
            if (!string.Equals(target, key, StringComparison.OrdinalIgnoreCase)) return;
            session.SimpleAudioVolume.Volume = level;
            applied = true;
        });
        return applied;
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
