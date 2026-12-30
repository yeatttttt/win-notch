using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WinNotch.Integration;

// Independently authored from the documented OpenRGB network protocol and
// RGBController API (not the GPL implementation):
// https://github.com/CalcProgrammer1/OpenRGB/blob/master/Documentation/OpenRGBSDK.md
// https://github.com/CalcProgrammer1/OpenRGB/blob/master/Documentation/RGBControllerAPI.md
// Dormant wire model only. No sockets, discovery, process start, settings or
// LED/device writes. A later adapter must establish vendor identity, consent,
// sole-writer control, current generation and real hardware compatibility.
internal readonly record struct OpenRgbLocalTarget
{
    internal const int DocumentedDefaultPort = 6742;
    internal const string Loopback = "127.0.0.1";
    internal string Host => Loopback;
    internal int Port { get; }
    internal bool IsValid => Port is >= 1024 and <= 65535 && Port != 38967;
    private OpenRgbLocalTarget(int port) => Port = port;

    // Require explicit input. No guessed defaults, names, URI, DNS, IPv6,
    // loopback aliases, remote address, userinfo, or SkyDimo control port.
    internal static bool TryParse(string? value, out OpenRgbLocalTarget target)
    {
        target = default;
        const string prefix = Loopback + ":";
        if (value is null || !value.StartsWith(prefix, StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> digits = value.AsSpan(prefix.Length);
        if (digits.Length is < 4 or > 5 || digits[0] == '0') return false;
        int port = 0;
        foreach (char c in digits)
        {
            if (c is < '0' or > '9') return false;
            port = port * 10 + c - '0';
        }
        var parsed = new OpenRgbLocalTarget(port);
        if (!parsed.IsValid) return false;
        target = parsed;
        return true;
    }
}

internal enum OpenRgbFrameStatus { Complete, NeedMore, Invalid }
internal enum OpenRgbReadStatus { Observed, Invalid, UnsupportedVersion }
internal readonly record struct OpenRgbHeader(uint Controller, uint Kind, int PayloadBytes);
internal readonly record struct OpenRgbVersion
{
    internal const uint Minimum = 3; // Brightness fields appeared in v3.
    internal const uint Maximum = 5; // Deliberately excludes v6 layout and ACK semantics.
    internal const uint LatestDocumentedPeer = 6;
    internal uint Selected { get; }
    internal bool IsSupported => Selected is >= Minimum and <= Maximum;
    private OpenRgbVersion(uint value) => Selected = value;

    internal static OpenRgbReadStatus Negotiate(uint peer, out OpenRgbVersion version)
    {
        version = default;
        if (peer < Minimum || peer > LatestDocumentedPeer) return OpenRgbReadStatus.UnsupportedVersion;
        version = new(Math.Min(peer, Maximum));
        return OpenRgbReadStatus.Observed;
    }
}

internal sealed record OpenRgbModeObservation(
    string Name, uint KnownFlags,
    uint ColorMode, uint? BrightnessMin, uint? BrightnessMax, uint? Brightness)
{
    internal bool HasPerLedColors => (KnownFlags & (1u << 5)) != 0;
    internal bool HasModeColors => (KnownFlags & (1u << 6)) != 0;
    internal bool HasBrightness => BrightnessMin.HasValue && BrightnessMax.HasValue && Brightness.HasValue;
    internal bool CanVaryBrightness => HasBrightness && BrightnessMin!.Value < BrightnessMax!.Value;
    internal bool AdvertisesAutomaticSave => (KnownFlags & (1u << 9)) != 0;
    // These are advertised capabilities, not verified support or permission to write.
}

internal sealed record OpenRgbZoneObservation(string Name, int Type, int LedCount, uint? Flags);
internal sealed record OpenRgbDeviceObservation(uint SessionController, int Type, string Name, string Vendor,
    int? ActiveMode, IReadOnlyList<OpenRgbModeObservation> Modes,
    IReadOnlyList<OpenRgbZoneObservation> Zones, int LedCount, uint? ControllerFlags)
{
    internal bool? IsLocal => ControllerFlags.HasValue ? (ControllerFlags.Value & 1) != 0 : null;
    internal bool? IsRemote => ControllerFlags.HasValue ? (ControllerFlags.Value & 2) != 0 : null;
    internal bool? IsVirtual => ControllerFlags.HasValue ? (ControllerFlags.Value & 4) != 0 : null;
    internal bool? IsHidden => ControllerFlags.HasValue ? (ControllerFlags.Value & 8) != 0 : null;
}

internal static class OpenRgbProtocol
{
    internal const int HeaderBytes = 16;
    internal const int MaxPayloadBytes = 1024 * 1024;
    internal const uint MaxControllers = 64;
    internal const int MaxModes = 64;
    internal const int MaxZones = 64;
    internal const int MaxSegmentsPerZone = 128;
    internal const int MaxLeds = 4096;
    internal const int MaxTextBytes = 512;
    const uint CountPacket = 0, DataPacket = 1, VersionPacket = 40, ListChangedPacket = 100;
    const uint KnownModeFlags = (1u << 11) - 1;
    const uint KnownControllerFlags = 0x0303010F;
    const uint KnownZoneFlags = 0x0103F07F;
    static readonly byte[] Magic = [(byte)'O', (byte)'R', (byte)'G', (byte)'B'];
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Network byte representation is pinned to little-endian Windows x64
    // fixtures. Interop is not claimed before an explicit real-server trial.
    internal static OpenRgbFrameStatus ReadFrame(ReadOnlySpan<byte> buffer,
        out OpenRgbHeader header, out int consumed)
    {
        header = default;
        consumed = 0;
        // Reject a bad magic prefix immediately even when fragmented.
        int prefix = Math.Min(buffer.Length, Magic.Length);
        if (!buffer[..prefix].SequenceEqual(Magic.AsSpan(0, prefix))) return OpenRgbFrameStatus.Invalid;
        if (buffer.Length < HeaderBytes) return OpenRgbFrameStatus.NeedMore;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(buffer[12..16]);
        if (length > MaxPayloadBytes) return OpenRgbFrameStatus.Invalid;
        int bytes = HeaderBytes + (int)length;
        if (buffer.Length < bytes) return OpenRgbFrameStatus.NeedMore;
        header = new(BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..8]),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..12]), (int)length);
        consumed = bytes;
        return OpenRgbFrameStatus.Complete;
    }

    static bool Exact(ReadOnlySpan<byte> packet, uint kind, uint controller, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (ReadFrame(packet, out var h, out int used) != OpenRgbFrameStatus.Complete ||
            used != packet.Length || h.Kind != kind || h.Controller != controller) return false;
        payload = packet.Slice(HeaderBytes, h.PayloadBytes);
        return true;
    }

    internal static OpenRgbReadStatus ParseVersion(ReadOnlySpan<byte> packet, out OpenRgbVersion version)
    {
        version = default;
        if (!Exact(packet, VersionPacket, 0, out var payload) || payload.Length != 4)
            return OpenRgbReadStatus.Invalid;
        return OpenRgbVersion.Negotiate(BinaryPrimitives.ReadUInt32LittleEndian(payload), out version);
    }
    internal static OpenRgbReadStatus ParseControllerCount(ReadOnlySpan<byte> packet,
        OpenRgbVersion version, out uint count)
    {
        count = 0;
        if (!version.IsSupported) return OpenRgbReadStatus.UnsupportedVersion;
        if (!Exact(packet, CountPacket, 0, out var payload) || payload.Length != 4)
            return OpenRgbReadStatus.Invalid;
        uint parsed = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        if (parsed > MaxControllers) return OpenRgbReadStatus.Invalid;
        count = parsed;
        return OpenRgbReadStatus.Observed;
    }

    // Only three non-mutating request encoders are exposed. A fixture test
    // cannot emit an arbitrary command, and no bytes are ever sent here.
    internal static byte[] VersionQuery() => Query(VersionPacket, 0, OpenRgbVersion.Maximum);
    internal static bool TryCountQuery(OpenRgbVersion version, out byte[]? packet)
    {
        packet = version.IsSupported ? Query(CountPacket, 0, null) : null;
        return packet is not null;
    }
    internal static bool TryDeviceQuery(OpenRgbVersion version, uint count, uint index, out byte[]? packet)
    {
        packet = version.IsSupported && count <= MaxControllers && index < count
            ? Query(DataPacket, index, version.Selected) : null;
        return packet is not null;
    }
    static byte[] Query(uint kind, uint controller, uint? value)
    {
        byte[] bytes = new byte[HeaderBytes + (value.HasValue ? 4 : 0)];
        Magic.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4,4), controller);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8,4), kind);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12,4), value.HasValue ? 4u : 0u);
        if (value.HasValue) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(HeaderBytes,4), value.Value);
        return bytes;
    }

    // v3–5 controller indices become stale after this notice. A future route
    // must discard the entire generation and reread it, never auto-replay.
    internal static bool IsControllerListChanged(ReadOnlySpan<byte> packet) =>
        ReadFrame(packet, out var header, out int used) == OpenRgbFrameStatus.Complete &&
        used == packet.Length && header.Kind == ListChangedPacket && header.PayloadBytes == 0;

    // No serial/location, per-LED colors or raw buffers survive this parser.
    // Index is explicitly session-scoped, never a hardware identity.
    internal static OpenRgbReadStatus ParseController(ReadOnlySpan<byte> packet, OpenRgbVersion version,
        uint observedCount, uint expectedIndex, out OpenRgbDeviceObservation? observation)
    {
        observation = null;
        if (!version.IsSupported) return OpenRgbReadStatus.UnsupportedVersion;
        if (observedCount > MaxControllers || expectedIndex >= observedCount ||
            !Exact(packet, DataPacket, expectedIndex, out var payload)) return OpenRgbReadStatus.Invalid;
        try
        {
            var r = new Reader(payload);
            if (r.U32() != (uint)payload.Length) throw Bad();
            int type = r.I32();
            if (type is < 0 or > 21) type = 21;
            string name = r.Label(false), vendor = r.Label(true);
            r.SkipText(); // description
            r.SkipText(); // version
            r.SkipText(); // serial (private)
            r.SkipText(); // location (private)
            int modeCount = r.Count(MaxModes);
            int rawActive = r.I32();
            int? active = rawActive == -1 || (modeCount == 0 && rawActive == 0) ? null :
                rawActive >= 0 && rawActive < modeCount ? rawActive : throw Bad();
            var modes = new OpenRgbModeObservation[modeCount];
            for (int i = 0; i < modeCount; i++) modes[i] = ReadMode(ref r);
            int zoneCount = r.Count(MaxZones);
            var zones = new OpenRgbZoneObservation[zoneCount];
            int zoneLeds = 0;
            for (int i = 0; i < zoneCount; i++)
            {
                zones[i] = ReadZone(ref r, version.Selected);
                zoneLeds += zones[i].LedCount;
                if (zoneLeds > MaxLeds) throw Bad();
            }
            int leds = r.Count(MaxLeds);
            if (leds != zoneLeds) throw Bad();
            for (int i = 0; i < leds; i++) { r.SkipText(); r.U32(); } // LED values present in v3–5.
            int colors = r.Count(MaxLeds);
            if (colors != leds) throw Bad();
            r.Skip(colors * 4);
            uint? flags = null;
            if (version.Selected >= 5)
            {
                int displayNames = r.Count(MaxLeds);
                if (displayNames != 0 && displayNames != leds) throw Bad();
                for (int i = 0; i < displayNames; i++) r.SkipText();
                uint bits = r.U32();
                if ((bits & ~KnownControllerFlags) != 0 || (bits & 3u) == 3u) throw Bad();
                flags = bits;
            }
            if (!r.End) throw Bad();
            observation = new(expectedIndex, type, name, vendor, active, Array.AsReadOnly(modes),
                Array.AsReadOnly(zones), leds, flags);
            return OpenRgbReadStatus.Observed;
        }
        catch (Malformed) { return OpenRgbReadStatus.Invalid; }
        catch (DecoderFallbackException) { return OpenRgbReadStatus.Invalid; }
    }

    static OpenRgbModeObservation ReadMode(ref Reader r)
    {
        string name = r.Label(false);
        r.I32(); // Internal hardware mode value intentionally not projected.
        uint flags = r.U32();
        if ((flags & ~KnownModeFlags) != 0) throw Bad();
        r.U32(); r.U32(); // Speed limits (may be inverted).
        uint bMin = r.U32(), bMax = r.U32();
        uint cMin = r.U32(), cMax = r.U32();
        r.U32(); // Current speed.
        uint brightness = r.U32();
        r.U32(); // Direction; unused here.
        uint colorMode = r.U32();
        int nColors = r.Count(MaxLeds);
        if (colorMode > 3) throw Bad();
        bool brightnessFlag = (flags & (1u << 4)) != 0;
        if (brightnessFlag && (bMin > bMax || brightness < bMin || brightness > bMax)) throw Bad();
        bool perLed = (flags & (1u << 5)) != 0, modeSpecific = (flags & (1u << 6)) != 0;
        bool random = (flags & (1u << 7)) != 0;
        if ((colorMode == 1 && !perLed) || (colorMode == 2 && !modeSpecific) || (colorMode == 3 && !random))
            throw Bad();
        if (modeSpecific && (cMin > cMax || cMax > MaxLeds ||
            (colorMode == 2 && ((uint)nColors < cMin || (uint)nColors > cMax)))) throw Bad();
        r.Skip(nColors * 4); // Don't retain color contents.
        return new(name, flags, colorMode,
            brightnessFlag ? bMin : null, brightnessFlag ? bMax : null, brightnessFlag ? brightness : null);
    }

    static OpenRgbZoneObservation ReadZone(ref Reader r, uint version)
    {
        string name = r.Label(false);
        int type = r.I32();
        if (type is < 0 or > 6) type = -1;
        uint min = r.U32(), max = r.U32(), count = r.U32();
        if (min > max || count > MaxLeds) throw Bad();
        int matrixLength = r.U16();
        if (matrixLength != 0)
        {
            var matrix = new Reader(r.Slice(matrixLength));
            uint height = matrix.U32(), width = matrix.U32();
            ulong cells = (ulong)height * width;
            if (height == 0 || width == 0 || cells > MaxLeds ||
                8UL + 4UL * cells != (ulong)matrixLength) throw Bad();
            for (ulong i = 0; i < cells; i++)
            {
                uint index = matrix.U32();
                if (index != uint.MaxValue && index >= count) throw Bad();
            }
            if (!matrix.End) throw Bad();
        }
        if (version >= 4)
        {
            int segments = r.Count(MaxSegmentsPerZone);
            for (int i = 0; i < segments; i++)
            {
                r.SkipText();
                r.I32();
                uint start = r.U32(), length = r.U32();
                if ((ulong)start + length > count) throw Bad();
            }
        }
        uint? flags = version >= 5 ? r.U32() : null;
        if (flags.HasValue && (flags.Value & ~KnownZoneFlags) != 0) throw Bad();
        return new(name, type, (int)count, flags);
    }

    sealed class Malformed : Exception { }
    static Malformed Bad() => new();
    ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        int offset;
        internal bool End => offset == data.Length;
        internal ReadOnlySpan<byte> Slice(int n)
        {
            if (n < 0 || n > data.Length - offset) throw Bad();
            var part = data.Slice(offset, n);
            offset += n;
            return part;
        }
        internal void Skip(int n) { Slice(n); }
        internal ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Slice(2));
        internal uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Slice(4));
        internal int I32() => BinaryPrimitives.ReadInt32LittleEndian(Slice(4));
        internal int Count(int max)
        {
            int n = U16();
            if (n > max) throw Bad();
            return n;
        }
        ReadOnlySpan<byte> TerminatedText()
        {
            int n = U16();
            if (n is < 1 or > MaxTextBytes) throw Bad();
            var value = Slice(n);
            if (value[^1] != 0 || value[..^1].IndexOf((byte)0) >= 0) throw Bad();
            return value[..^1];
        }
        internal void SkipText() { TerminatedText(); }
        internal string Label(bool emptyAllowed)
        {
            string value = StrictUtf8.GetString(TerminatedText());
            if (!emptyAllowed && string.IsNullOrWhiteSpace(value)) throw Bad();
            foreach (char c in value)
                if (char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) throw Bad();
            return value;
        }
    }
}
