using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WinNotch.Widgets;

internal static class PeripheralCharge
{
    internal readonly record struct Reading(string Id,string Name,int Level,int Kind);
    internal readonly record struct Summary(string Label, string Details, Reading[] Devices);
    internal static Reading[] Known(IReadOnlyDictionary<string,(string Name,int? Level)> devices,IReadOnlyDictionary<string,int> types)
        => devices.Where(p=>p.Value.Level is >=0 and <=100)
            .Select(p=>new Reading(p.Key,p.Value.Name,p.Value.Level!.Value,DeviceCard.Kind(p.Key,p.Value.Name,types)))
            .OrderBy(p=>p.Level).ThenBy(p=>p.Id,StringComparer.Ordinal).ToArray();
    internal static Reading[] Low(IEnumerable<Reading> devices,int threshold)
        => devices.Where(d=>d.Level<Math.Clamp(threshold,0,100)).OrderBy(d=>d.Level).ThenBy(d=>d.Id,StringComparer.Ordinal).ToArray();

    internal static Task<Summary> Read() => ReadSnapshot(null, Controllers, DeviceCard.Load);

    // Same production summary route for the shared collectors; dependencies
    // may be synthetic in the deterministic checks (no XInput or settings).
    internal static async Task<Summary> ReadSnapshot(Integration.BatterySnapshotCache? source,
        Func<List<(int Slot,string Level)>> controllers, Func<Dictionary<string,int>> types)
    {
        var devices = await Batteries.Collect(source:source);
        var levels = devices.Where(pair => pair.Key != "pc" && pair.Value.Level.HasValue)
            .Select(pair => pair.Value).OrderBy(entry => entry.Level).ToArray();
        var controllerLevels = controllers();
        var details = devices.Values.Select(entry => entry.Name + (entry.Level.HasValue ? $" · {entry.Level}%" : " · —"))
            .Concat(controllerLevels.Select(entry => Ui.Pick($"Геймпад {entry.Slot} · {entry.Level}", $"Controller {entry.Slot} · {entry.Level}"))).ToArray();
        string label = levels.Length > 0 ? (levels[0].Name.Contains("≈") ? "≈" : "") + $"{levels[0].Level}%"
            : controllerLevels.Count > 0 ? controllerLevels[0].Level : devices.TryGetValue("pc", out var pc) ? $"{pc.Level}%" : "—";
        return new(label, details.Length > 0 ? string.Join(Environment.NewLine, details)
            : Ui.Pick("Подключённые устройства не сообщили уровень заряда.", "No battery data from connected devices."),
            Known(devices,types()));
    }

    static List<(int Slot, string Level)> Controllers()
    {
        var levels = new List<(int Slot, string Level)>();
        for (uint index = 0; index < 4; index++)
        {
            if (XInputGetBatteryInformation(index, 0, out var battery) != 0 || battery.Type is not (2 or 3)) continue;
            string? label = battery.Level switch
            {
                0 => Ui.Pick("разряжен", "empty"), 1 => Ui.Pick("низкий", "low"), 2 => Ui.Pick("средний", "medium"), 3 => Ui.Pick("полный", "full"), _ => null
            };
            if (label != null) levels.Add(((int)index + 1, label));
        }
        return levels;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Battery { public byte Type, Level; }

    [DllImport("xinput1_4.dll")]
    static extern uint XInputGetBatteryInformation(uint index, byte deviceType, out Battery battery);
}
