using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinNotch.Headphones;

// MDR v2 wire layouts: Rui Martins, xm6-control (MIT); SonyHeadphonesClient
// and Anderson Souza, sony-xm6-web. See NOTICE.txt and docs/sony-xm6.md.
internal enum NoiseMode { Off, Anc, Ambient }
internal sealed record NoiseState(NoiseMode? Mode, int Level, bool Focus, byte Subtype, bool WindByte = false);
internal sealed record Equalizer(byte Preset, byte Subtype, int[] Bands);
internal sealed record SourceDevice(string Address, string Name, bool Connected, bool Playing);
internal sealed record SonyState(
    bool Seen = false, bool Connected = false, bool Ready = false, bool Busy = false, string? Error = null,
    NoiseState? Noise = null, Equalizer? Eq = null, bool? Dsee = null, bool? Speak = null,
    byte? Sensitivity = null, byte? Timeout = null, byte? Power = null, bool? Wearing = null,
    bool? BackgroundMusic = null, byte? Room = null, bool? Cinema = null,
    SourceDevice[]? Sources = null, string? Codec = null, bool? SourceSwitchEnabled = null, byte? MaxConnections = null, string? Model = null, string? Firmware = null);

internal readonly record struct SonyFrame(byte Type, byte Sequence, byte[] Payload)
{
    internal const byte Ack = 1, Command = 0x0c, Peripheral = 0x0e;
    internal byte[] Encode()
    {
        if (Payload.Length > 4096 || Sequence > 1) throw new ArgumentOutOfRangeException();
        var body = new byte[7 + Payload.Length];
        body[0] = Type; body[1] = Sequence;
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(2), Payload.Length);
        Payload.CopyTo(body, 6);
        body[^1] = unchecked((byte)body.Take(body.Length - 1).Sum(b => (int)b));
        var result = new List<byte>(body.Length + 2) { 0x3e };
        foreach (byte value in body)
        {
            if (value is 0x3c or 0x3d or 0x3e) { result.Add(0x3d); result.Add((byte)(value & 0xef)); }
            else result.Add(value);
        }
        result.Add(0x3c);
        return result.ToArray();
    }
}

internal sealed class SonyFrameParser
{
    readonly List<byte> body = new();
    bool reading, escaped;
    internal IEnumerable<SonyFrame> Feed(byte[] chunk)
    {
        foreach (byte x in chunk)
        {
            if (x == 0x3e) { body.Clear(); reading = true; escaped = false; continue; }
            if (!reading) continue;
            if (x == 0x3c)
            {
                reading = false;
                if (!escaped && body.Count >= 7)
                {
                    byte[] data = body.ToArray();
                    int len = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(2, 4));
                    if (len >= 0 && len <= 4096 && len == data.Length - 7 &&
                        data[0] is SonyFrame.Ack or SonyFrame.Command or SonyFrame.Peripheral &&
                        data[1] <= 1 && (data[0] != SonyFrame.Ack || len == 0) &&
                        unchecked((byte)data.Take(data.Length - 1).Sum(b => (int)b)) == data[^1])
                        yield return new SonyFrame(data[0], data[1], data.AsSpan(6, len).ToArray());
                }
                body.Clear(); escaped = false; continue;
            }
            if (escaped)
            {
                if (x is not (0x2c or 0x2d or 0x2e)) { reading = escaped = false; body.Clear(); continue; }
                body.Add((byte)(x | 0x10)); escaped = false;
            }
            else if (x == 0x3d) escaped = true;
            else body.Add(x);
            if (body.Count > 4103) { reading = escaped = false; body.Clear(); }
        }
    }
}

internal static class SonyProtocol
{
    internal static readonly Guid Service = new("956c7b26-d49a-4ba8-b03f-b17d393cb6e2");
    internal static bool IsXm6(string name) => string.Equals(name.Trim(), "WH-1000XM6", StringComparison.OrdinalIgnoreCase);
    internal static bool V2Init(byte[] p) => p.Length == 8 && p[0] == 1;
    internal static (byte Type, byte[] Data)[] Queries =>
    [
        (SonyFrame.Command, [0x66, 0x19]), (SonyFrame.Command, [0x66, 0x17]),
        (SonyFrame.Command, [0x56, 0x04]), (SonyFrame.Command, [0xe6, 0x01]),
        (SonyFrame.Command, [0xf6, 0x0c]), (SonyFrame.Command, [0xfa, 0x0c]),
        (SonyFrame.Command, [0x26, 0x05]), (SonyFrame.Command, [0xf6, 0x01]),
        (SonyFrame.Command, [0xe6, 0x09]), (SonyFrame.Command, [0xe6, 0x04]),
        (SonyFrame.Peripheral, [0x30, 0x02]), (SonyFrame.Peripheral, [0x36, 0x01]), (SonyFrame.Peripheral, [0x36, 0x02]), (SonyFrame.Command, [0x12, 0x02])
    ];
    internal static byte[] NoiseSet(NoiseState state, NoiseMode mode, int level, bool focus)
    {
        // XM6 3.1.5 accepts 0x17 writes; report 0x19 is not interchangeable.
        var data = new List<byte> { 0x68, state.Subtype, 1, (byte)(mode == NoiseMode.Off ? 0 : 1), (byte)(mode == NoiseMode.Ambient ? 1 : 0) };
        if (state.WindByte) data.Add(2);
        data.Add((byte)(focus ? 1 : 0)); data.Add((byte)Math.Clamp(level, 0, 20));
        return data.ToArray();
    }
    internal static byte[] EqSet(Equalizer current, int[] bands)
    {
        if (bands.Length != 10 || current.Subtype != 4 || bands.Any(b => b is < -6 or > 6))
            throw new ArgumentException("Expected ten XM6 bands from -6 through 6");
        return new byte[] { 0x58, current.Subtype, 0xa0, 10 }.Concat(bands.Select(x => (byte)(x + 6))).ToArray();
    }
    internal static string? Codec(byte value) => value switch { 1 => "SBC", 2 => "AAC", 0x10 => "LDAC", 0x20 => "aptX", 0x21 => "aptX HD", 0x30 => "LC3", _ => null };
    internal static string Normalize(string address) => address.Replace(":", "").Replace("-", "").ToUpperInvariant();
    internal static bool Mac(string address) => address.Length == 17 && address.Split(':') is { Length: 6 } segments &&
        segments.All(s => s.Length == 2 && s.All(Uri.IsHexDigit));
    internal static byte[] SwitchSource(string address)
    {
        if (!Mac(address)) throw new ArgumentException("Invalid Bluetooth address");
        return new byte[] { 0x3c, 1 }.Concat(Encoding.ASCII.GetBytes(address)).ToArray();
    }
    // Only explicit connect/disconnect of known paired devices; no unpair or pairing-mode bytes.
    internal static byte[] LinkAction(string address, bool connect)
    {
        if (!Mac(address)) throw new ArgumentException("Invalid Bluetooth address");
        return new byte[] { 0x3c, 2, (byte)(connect ? 1 : 0) }.Concat(Encoding.ASCII.GetBytes(address)).ToArray();
    }
    internal static SourceDevice[]? SourceList(byte[] p)
    {
        if (p.Length < 4 || p[1] is not (0 or 2) || p[2] > 15) return null;
        int i = 3, end = p.Length - 1;
        var devices = new List<SourceDevice>();
        for (int n = 0; n < p[2]; n++)
        {
            if (i + 19 + (p[1] == 2 ? 3 : 0) > end) return null;
            string address = Encoding.ASCII.GetString(p, i, 17); i += 17;
            if (!Mac(address) || devices.Any(d => Normalize(d.Address) == Normalize(address))) return null;
            byte status = p[i++];
            if (p[1] == 2) i += 3;
            int len = p[i++];
            if (i + len > end) return null;
            string name;
            try { name = new UTF8Encoding(false, true).GetString(p, i, len); } catch { return null; }
            i += len;
            devices.Add(new(address, name, status != 0, status != 0 && status == p[^1]));
        }
        if (i != end || devices.Count(d => d.Playing) > 1) return null;
        return devices.ToArray();
    }
    internal static SonyState Apply(SonyState state, SonyFrame frame)
    {
        var p = frame.Payload;
        if (p.Length < 2) return state;
        if (frame.Type == SonyFrame.Peripheral)
        {
            if (p[0] == 0x31 && p[1] == 2 && p.Length == 5 && p[3] is 1 or 2)
                return state with { MaxConnections = p[3] };
            if (p[0] is 0x37 or 0x39 && p[1] == 1 && p.Length == 3 && p[2] <= 1)
                return state with { SourceSwitchEnabled = p[2] != 0 };
            if (p[0] is 0x37 or 0x39 && SourceList(p) is { } sources)
            {
                bool sourceChanged = state.Sources?.FirstOrDefault(d => d.Playing)?.Address != sources.FirstOrDefault(d => d.Playing)?.Address;
                return state with { Sources = sources, Codec = sourceChanged ? null : state.Codec };
            }
            return state;
        }
        if (frame.Type != SonyFrame.Command) return state;
        byte op = p[0], type = p[1];
        if (op == 5 && type is 1 or 2 && p.Length >= 4 && p[2] == p.Length-3)
        {
            string value;
            try { value = new UTF8Encoding(false,true).GetString(p,3,p[2]); } catch { return state; }
            if (value.Length>80 || value.Any(char.IsControl)) return state;
            return type==1 ? state with { Model=value } : state with { Firmware=value };
        }
        if (op is 0x67 or 0x69)
        {
            if (p.Length < 7 || p[3] > 1 || p[4] > 1 || (op == 0x67 && p.Skip(2).All(x => x == 0))) return state;
            bool report = type == 0x19;
            if (!report && type is not (0x15 or 0x17 or 0x22)) return state;
            if (!report && p.Length > 8) return state;
            int focus = report ? 5 : p.Length - 2, level = focus + 1;
            if (p[focus] > 1 || p[level] > 20) return state;
            // XM6 0x19 query cannot distinguish ANC and Off. Do not select either
            // unless a notification or another authoritative report confirms it.
            NoiseMode? mode = report && op == 0x67 && p[3] == 0 && p[4] == 0 ? null
                : p[3] == 0 ? NoiseMode.Off : p[4] == 1 ? NoiseMode.Ambient : NoiseMode.Anc;
            if (report && op == 0x67 && p[4] == 1) mode = NoiseMode.Ambient;
            // If a query cannot distinguish ANC/Off, it is not evidence against
            // the last authoritative notification in this same session.
            if (mode == null && state.Noise?.Mode is NoiseMode known && known != NoiseMode.Ambient) mode = known;
            return state with { Noise = new(mode, p[level], p[focus] == 1, report ? (byte)0x17 : type, !report && type == 0x17 && p.Length == 8) };
        }
        if (op is 0x57 or 0x59 && type == 4 && p.Length >= 4 &&
            (p[3] == 0 || p[3] == 10 && p.Length >= 14 && p.Skip(4).Take(10).All(x => x <= 12)))
            return state with { Eq = new(p[2], type, p.Skip(4).Take(p[3]).Select(x => (int)x - 6).ToArray()) };
        if (op is 0x13 or 0x15 && type == 2 && p.Length == 3)
            return state with { Codec = Codec(p[2]) };
        if (op is 0xe7 or 0xe9 && p.Length >= 3 && p[2] <= 1)
        {
            if (type == 1 && p.Length == 3) return state with { Dsee = p[2] == 1 };
            if (type == 4 && p.Length == 3) return state with { Cinema = p[2] == 0 };
            if (type == 9 && p.Length >= 4 && p[3] <= 2) return state with { BackgroundMusic = p[2] == 0, Room = p[3] };
        }
        if (op is 0xf7 or 0xf9 && p.Length >= 3 && p[2] <= 1)
        {
            if (type == 0x0c && p.Length == 4) return state with { Speak = p[2] == 0 };
            if (type == 1 && p.Length == 3) return state with { Wearing = p[2] == 0 };
        }
        if (op is 0xfb or 0xfd && type == 0x0c && p.Length == 4 && p[2] <= 2 && p[3] <= 3)
            return state with { Sensitivity = p[2], Timeout = p[3] };
        if (op is 0x27 or 0x29 && type == 5 && p.Length == 4 && p[2] is 0x10 or 0x11)
            return state with { Power = p[2] };
        return state;
    }
}
