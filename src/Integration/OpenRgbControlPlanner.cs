using System;
using System.Collections.Generic;
using System.Linq;

namespace WinNotch.Integration;

// Synthetic-only intent evaluation. This does not encode, send, schedule or
// approve a hardware operation. Documented capability flags are necessary,
// never sufficient evidence of a safe physical device or a volatile mode.
internal enum OpenRgbPlanStatus
{
    Disabled, UnapprovedFixture, UnsupportedVersion, StaleTopology,
    UnsupportedDevice, UnsupportedMode, PersistenceRisk, UnsupportedGeometry,
    UnsupportedCapability, InvalidValue, Unchanged, FixturePreview
}
internal enum OpenRgbPreviewKind { Brightness, UniformPerLedColor }
internal readonly record struct OpenRgbPreviewRequest(OpenRgbPreviewKind Kind, int Mode,
    long Brightness = 0, int Red = 0, int Green = 0, int Blue = 0);
internal readonly record struct OpenRgbFixturePermit(bool Enabled, OpenRgbLocalTarget Target,
    bool SoleSyntheticWriter, bool VerifiedVolatileFixture);
internal sealed record OpenRgbPreview(OpenRgbPreviewKind Kind, uint Controller, int Mode,
    uint? Brightness, byte? Red, byte? Green, byte? Blue, int LedCount);
internal sealed record OpenRgbPlanResult(OpenRgbPlanStatus Status, OpenRgbPreview? Preview = null);

internal sealed class OpenRgbFixtureSelection
{
    readonly OpenRgbSnapshot snapshot;
    readonly OpenRgbDeviceObservation[] topology;
    readonly OpenRgbDeviceObservation device;
    readonly OpenRgbModeObservation[] modes;
    readonly OpenRgbZoneObservation[] zones;
    readonly ulong generation;
    readonly OpenRgbLocalTarget target;
    readonly int index;

    private OpenRgbFixtureSelection(OpenRgbSnapshot source, ulong generation,
        OpenRgbLocalTarget target, int index)
    {
        snapshot = source;
        topology = source.Devices.ToArray();
        device = topology[index];
        modes = device.Modes.ToArray();
        zones = device.Zones.ToArray();
        this.generation = generation;
        this.target = target;
        this.index = index;
    }

    internal static OpenRgbPlanStatus Select(OpenRgbSnapshot? source, ulong generation,
        OpenRgbFixturePermit permit, int index, out OpenRgbFixtureSelection? selection)
    {
        selection = null;
        var gate = CheckPermit(permit);
        if (gate != OpenRgbPlanStatus.FixturePreview) return gate;
        if (source is null || generation == 0) return OpenRgbPlanStatus.StaleTopology;
        if (source.Version.Selected != 5) return OpenRgbPlanStatus.UnsupportedVersion;
        if (source.Devices is null || source.Devices.Count > OpenRgbProtocol.MaxControllers ||
            index < 0 || index >= source.Devices.Count) return OpenRgbPlanStatus.UnsupportedDevice;
        for (int i = 0; i < source.Devices.Count; i++)
            if (source.Devices[i] is null || source.Devices[i].SessionController != (uint)i)
                return OpenRgbPlanStatus.StaleTopology;
        var d = source.Devices[index];
        if (!IsPhysicalLocal(d)) return OpenRgbPlanStatus.UnsupportedDevice;
        if (d.Modes is null || d.Modes.Count is < 1 or > OpenRgbProtocol.MaxModes ||
            d.ActiveMode is not int active || active < 0 || active >= d.Modes.Count || d.Modes[active] is null)
            return OpenRgbPlanStatus.UnsupportedMode;
        var m = CheckMode(d.Modes[active]);
        if (m != OpenRgbPlanStatus.FixturePreview) return m;
        if (!StableGeometry(d)) return OpenRgbPlanStatus.UnsupportedGeometry;
        selection = new(source, generation, permit.Target, index);
        return OpenRgbPlanStatus.FixturePreview;
    }

    internal OpenRgbPlanResult Plan(OpenRgbSnapshot? current, ulong currentGeneration,
        bool topologyInvalidated, OpenRgbFixturePermit permit, OpenRgbPreviewRequest request)
    {
        var gate = CheckPermit(permit);
        if (gate != OpenRgbPlanStatus.FixturePreview) return Deny(gate);
        if (permit.Target != target) return Deny(OpenRgbPlanStatus.UnapprovedFixture);
        // A newly observed snapshot requires a new selection even if its names,
        // indices and values look identical. No replay across generations.
        if (topologyInvalidated || currentGeneration != generation || !ReferenceEquals(current, snapshot) ||
            current is null || !SameInstances(topology, current.Devices) ||
            !ReferenceEquals(current.Devices[index], device) ||
            !SameInstances(modes, device.Modes) || !SameInstances(zones, device.Zones))
            return Deny(OpenRgbPlanStatus.StaleTopology);
        if (!IsPhysicalLocal(device)) return Deny(OpenRgbPlanStatus.UnsupportedDevice);
        if (device.ActiveMode != request.Mode || request.Mode < 0 || request.Mode >= modes.Length)
            return Deny(OpenRgbPlanStatus.UnsupportedMode);
        var mode = modes[request.Mode];
        gate = CheckMode(mode);
        if (gate != OpenRgbPlanStatus.FixturePreview) return Deny(gate);
        if (!StableGeometry(device)) return Deny(OpenRgbPlanStatus.UnsupportedGeometry);
        switch (request.Kind)
        {
            case OpenRgbPreviewKind.Brightness:
                if (request.Red != 0 || request.Green != 0 || request.Blue != 0)
                    return Deny(OpenRgbPlanStatus.InvalidValue);
                if ((mode.KnownFlags & (1u << 4)) == 0 || !mode.CanVaryBrightness ||
                    mode.Brightness < mode.BrightnessMin || mode.Brightness > mode.BrightnessMax)
                    return Deny(OpenRgbPlanStatus.UnsupportedCapability);
                if (request.Brightness < mode.BrightnessMin!.Value || request.Brightness > mode.BrightnessMax!.Value)
                    return Deny(OpenRgbPlanStatus.InvalidValue);
                if (request.Brightness == mode.Brightness) return Deny(OpenRgbPlanStatus.Unchanged);
                return Preview(request, (uint)request.Brightness, null, null, null);
            case OpenRgbPreviewKind.UniformPerLedColor:
                // No mode-specific palette shape survives the reader. Never
                // guess a count, switch the active mode or derive a zone map.
                if (!mode.HasPerLedColors || mode.ColorMode != 1)
                    return Deny(OpenRgbPlanStatus.UnsupportedCapability);
                if (request.Brightness != 0 || !IsByte(request.Red) || !IsByte(request.Green) || !IsByte(request.Blue))
                    return Deny(OpenRgbPlanStatus.InvalidValue);
                return Preview(request, null, (byte)request.Red, (byte)request.Green, (byte)request.Blue);
            default:
                return Deny(OpenRgbPlanStatus.UnsupportedCapability);
        }
    }

    static OpenRgbPlanStatus CheckPermit(OpenRgbFixturePermit permit)
    {
        if (!permit.Enabled) return OpenRgbPlanStatus.Disabled;
        if (!permit.Target.IsValid || permit.Target.Port == OpenRgbLocalTarget.DocumentedDefaultPort ||
            !permit.SoleSyntheticWriter || !permit.VerifiedVolatileFixture)
            return OpenRgbPlanStatus.UnapprovedFixture;
        return OpenRgbPlanStatus.FixturePreview;
    }

    static bool IsPhysicalLocal(OpenRgbDeviceObservation d) =>
        d.ControllerFlags == 1 && d.Type is >= 0 and <= 20 && d.Type != 13 &&
        !string.IsNullOrWhiteSpace(d.Name) && !string.IsNullOrWhiteSpace(d.Vendor);

    static OpenRgbPlanStatus CheckMode(OpenRgbModeObservation m)
    {
        if ((m.KnownFlags & ~0x7FFu) != 0 || string.IsNullOrWhiteSpace(m.Name) || m.ColorMode > 3)
            return OpenRgbPlanStatus.UnsupportedMode;
        // Reject both manual-persistence and automatic-persistence modes.
        if ((m.KnownFlags & ((1u << 8) | (1u << 9))) != 0)
            return OpenRgbPlanStatus.PersistenceRisk;
        if ((m.ColorMode == 1 && !m.HasPerLedColors) || (m.ColorMode == 2 && !m.HasModeColors) ||
            (m.ColorMode == 3 && (m.KnownFlags & (1u << 7)) == 0))
            return OpenRgbPlanStatus.UnsupportedMode;
        bool advertisedBrightness = (m.KnownFlags & (1u << 4)) != 0;
        bool anyBrightness = m.BrightnessMin.HasValue || m.BrightnessMax.HasValue || m.Brightness.HasValue;
        if ((advertisedBrightness && (!m.HasBrightness || m.BrightnessMin > m.BrightnessMax ||
            m.Brightness < m.BrightnessMin || m.Brightness > m.BrightnessMax)) ||
            (!advertisedBrightness && anyBrightness)) return OpenRgbPlanStatus.UnsupportedMode;
        return OpenRgbPlanStatus.FixturePreview;
    }

    static bool StableGeometry(OpenRgbDeviceObservation d)
    {
        // Deliberately permit only simple, fixed geometry, never manually
        // configurable or potentially hot-plugged zones. No LEDs is not a target.
        if (d.LedCount is < 1 or > OpenRgbProtocol.MaxLeds || d.Zones is null ||
            d.Zones.Count is < 1 or > OpenRgbProtocol.MaxZones) return false;
        int total = 0;
        foreach (var zone in d.Zones)
        {
            if (zone is null || zone.Flags != 0 || zone.Type is < 0 or > 6 ||
                zone.LedCount is < 1 or > OpenRgbProtocol.MaxLeds ||
                zone.LedCount > d.LedCount - total) return false;
            total += zone.LedCount;
        }
        return total == d.LedCount;
    }

    static bool SameInstances<T>(IReadOnlyList<T> before, IReadOnlyList<T> after) where T : class
    {
        if (after is null || before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
            if (!ReferenceEquals(before[i], after[i])) return false;
        return true;
    }
    static bool IsByte(int value) => value is >= 0 and <= 255;
    static OpenRgbPlanResult Deny(OpenRgbPlanStatus status) => new(status);
    OpenRgbPlanResult Preview(OpenRgbPreviewRequest request, uint? brightness, byte? r, byte? g, byte? b) =>
        new(OpenRgbPlanStatus.FixturePreview, new(request.Kind, device.SessionController, request.Mode,
            brightness, r, g, b, device.LedCount));
}
