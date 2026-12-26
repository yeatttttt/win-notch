using Microsoft.Win32.SafeHandles;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinNotch.Integration;

// Narrow HID allowlist. Protocol references in ARCHITECTURE.md.
internal static class RadioBattery
{
    static readonly SemaphoreSlim gate = new(1,1);
    static readonly Dictionary<string,(string Name, int? Level)> cache = [];
    static long expires;
    internal static Action<string>? Diagnostic;

    internal static async Task Collect(Dictionary<string,(string Name, int? Level)> result)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Environment.TickCount64 >= expires)
            {
                cache.Clear();
                HidD_GetHidGuid(out var guid);
                if (CM_Get_Device_Interface_List_SizeW(out int count, ref guid, null, 0) != 0 || count is < 2 or > 2000000) return;
                var buffer = new char[count];
                if (CM_Get_Device_Interface_ListW(ref guid, null, buffer, count, 0) != 0) return;
                foreach (string path in new string(buffer).Split('\0').OrderBy(p => p.Contains("f58f", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                {
                    bool headset = path.Contains("vid_046d&pid_0adf", StringComparison.OrdinalIgnoreCase);
                    bool cable = path.Contains("vid_3554&pid_f58f", StringComparison.OrdinalIgnoreCase);
                    if (!headset && !cable && !path.Contains("vid_373b&pid_1085", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!headset && !path.Contains("mi_01&col", StringComparison.OrdinalIgnoreCase)) continue;
                    string key = headset ? "g435" : "r1se";
                    if (cache.TryGetValue(key, out var previous) && previous.Level.HasValue && Diagnostic == null) continue;
                    try
                    {
                        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);
                        if (!HidD_GetPreparsedData(handle, out var descriptor)) continue;
                        var caps = new ushort[64];
                        try { if (HidP_GetCaps(descriptor, caps) != 0x110000) continue; }
                        finally { HidD_FreePreparsedData(descriptor); }
                        if (headset ? (caps[0],caps[1],caps[2],caps[3]) != (1,0xFF00,65,65)
                            : caps[1] != 0xFF02 || caps[0] != 2 || caps[2] is < 17 or > 128 || caps[3] is < 17 or > 128) continue;
                        string name = headset ? "Logitech G435 · LIGHTSPEED" : "VXE R1 SE+ · " + (cable ? "USB" : "2.4 GHz");
                        cache.TryAdd(key, (name, null));
                        using var stream = new FileStream(handle, FileAccess.ReadWrite, 1, true);
                        int? value = headset ? await Headset(stream) : await Mouse(stream, caps[2], caps[3], cable);
                        Diagnostic?.Invoke($"{name} · {value}");
                        if (value.HasValue && cache[key].Level == null) cache[key] = (headset ? name + " ≈" : name, value);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
                    { Diagnostic?.Invoke(key + " " + ex.GetType().Name); Trace.TraceWarning(ex.GetType().Name); }
                }
                expires = Environment.TickCount64 + 55000;
            }
            foreach (var pair in cache) result[pair.Key] = pair.Value;
        }
        finally { gate.Release(); }
    }

    static async Task<int?> Mouse(FileStream stream, int input, int output, bool cable)
    {
        async Task<int?> Query(byte op)
        {
            using var timeout = new CancellationTokenSource(450);
            var request = new byte[output];
            request[0] = 8;
            request[1] = op;
            request[16] = (byte)(0x55 - 8 - op);
            await stream.WriteAsync(request, timeout.Token);
            var reply = new byte[input];
            while (await stream.ReadAsync(reply, timeout.Token) >= 17)
                if (reply[0] == 8 && reply[1] == op && (reply.Take(17).Sum(b => b) & 255) == 0x55)
                    return reply[6];
            return null;
        }
        if (!cable && await Query(3) != 1) return null;
        return await Query(4) is int value && value <= 100 ? value : null;
    }

    static async Task<int?> Headset(FileStream stream)
    {
        async Task Send(byte command, byte[] payload, int wait)
        {
            var report = new byte[65];
            report[1] = command;
            report[2] = (byte)payload.Length;
            payload.CopyTo(report, 5);
            ushort crc = 0;
            foreach (byte value in report)
            {
                crc ^= (ushort)(value << 8);
                for (int bit = 0; bit < 8; bit++)
                    crc = (ushort)((crc << 1) ^ ((crc & 32768) == 0 ? 0 : 0x1021));
            }
            report[3] = (byte)crc;
            report[4] = (byte)(crc >> 8);
            using var timeout = new CancellationTokenSource(400);
            await stream.WriteAsync(report, timeout.Token);
            await Task.Delay(wait);
        }

        using var lifetime = new CancellationTokenSource(3000);
        var reading = Receive();
        try
        {
            await Send(0x84, [1], 50);
            await Send(0x85, [1], 50);
            await Send(0x80, [80,65,6,1,13,0,37,52,18,90,90,1,0,0,0,240,0,0,0], 450);
            await Send(0x80, [80,65,14,2,1,224], 120);
            await Send(0x80, [80,65,14,3,2,225,1], 120);
            await Send(0x80, [80,65,14,4,1,224], 120);
            await Send(0x80, [80,65,6,5,1,0,49], 0);
            lifetime.CancelAfter(550);
            return await reading;
        }
        finally
        {
            lifetime.Cancel();
            await Send(0x85, [2], 50);
        }

        async Task<int?> Receive()
        {
            int received = 0;
            try
            {
                var reply = new byte[65];
                while (await stream.ReadAsync(reply, lifetime.Token) == 65)
                {
                    received++;
                    if (ParseVoltage(reply) is int mv) return Estimate(mv);
                }
                return null;
            }
            catch (OperationCanceledException) { return null; }
            finally { Diagnostic?.Invoke($"G435 reports: {received}"); }
        }
    }

    internal static int? ParseVoltage(ReadOnlySpan<byte> report)
    {
        // G435 firmware may prefix the reply with 02 instead of 00. Match the
        // response to our GET_BATTERY sequence (05, high bit set on replies).
        for (int i = 1; i + 8 <= report.Length; i++)
        {
            if (report[i] is not (0 or 2) || report[i + 1] != 7 || report[i + 2] != 0 ||
                report[i + 3] != 6 || (report[i + 4] & 127) != 5 || report[i + 5] != 0) continue;
            int mv = report[i + 6] + 256 * report[i + 7];
            if (mv is >= 2500 and <= 4500) return mv;
        }
        return null;
    }

    internal static int Estimate(int mv) => Math.Clamp((int)Math.Round(mv switch
    {
        < 3600 => (mv - 3400) * .075,
        < 3800 => 15 + (mv - 3600) * .2,
        < 3900 => 55 + (mv - 3800) * .15,
        _ => 70 + (mv - 3900) * .1
    }), 0, 100);

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out nint data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(nint data, [Out] ushort[] caps);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int size, ref Guid guid, string? id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? id, [Out] char[] paths, int size, uint flags);
}
