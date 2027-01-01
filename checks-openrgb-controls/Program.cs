using WinNotch.Integration;

int checks = 0;
void Check(bool ok, string name)
{
    checks++;
    if (!ok) throw new Exception(name);
}
OpenRgbVersion.Negotiate(5, out var version);
OpenRgbVersion.Negotiate(4, out var older);
OpenRgbLocalTarget.TryParse("127.0.0.1:17421", out var target);
OpenRgbLocalTarget.TryParse("127.0.0.1:17422", out var different);
OpenRgbLocalTarget.TryParse("127.0.0.1:6742", out var live);
var permit = new OpenRgbFixturePermit(true, target, true, true);
var mode = new OpenRgbModeObservation("Fixture", 48, 1, 10, 90, 50);
var zone = new OpenRgbZoneObservation("Fixture zone", 1, 12, 0);
var device = new OpenRgbDeviceObservation(0, 4, "Synthetic fixture", "Synthetic", 0,
    new[] { mode }, new[] { zone }, 12, 1);
OpenRgbSnapshot Snapshot(OpenRgbDeviceObservation d) => new(version, new[] { d });
var snapshot = Snapshot(device);
OpenRgbPlanStatus Select(OpenRgbSnapshot? s, ulong g, OpenRgbFixturePermit p, int i = 0) =>
    OpenRgbFixtureSelection.Select(s, g, p, i, out _);
OpenRgbPreviewRequest Bright(long raw, int active = 0) => new(OpenRgbPreviewKind.Brightness, active, raw);
OpenRgbPreviewRequest Color(int r, int g, int b, int active = 0) => new(OpenRgbPreviewKind.UniformPerLedColor, active, 0, r, g, b);
void Rejected(OpenRgbPlanResult result, OpenRgbPlanStatus expected, string title) =>
    Check(result.Status == expected && result.Preview is null, title);
Check(OpenRgbFixtureSelection.Select(snapshot, 1, permit, 0, out var chosen) == OpenRgbPlanStatus.FixturePreview && chosen is not null, "valid exact selection");
var selection = chosen!;
OpenRgbPlanResult Plan(OpenRgbPreviewRequest request) => selection.Plan(snapshot, 1, false, permit, request);
var brightness = Plan(Bright(75));
Check(brightness.Status == OpenRgbPlanStatus.FixturePreview && brightness.Preview == new OpenRgbPreview(OpenRgbPreviewKind.Brightness, 0, 0, 75, null, null, null, 12), "raw brightness preview");
var color = Plan(Color(0, 127, 255));
Check(color.Status == OpenRgbPlanStatus.FixturePreview && color.Preview == new OpenRgbPreview(OpenRgbPreviewKind.UniformPerLedColor, 0, 0, null, 0, 127, 255, 12), "uniform fixture RGB preview");
foreach (long n in new long[] { long.MinValue, -1, 0, 9, 91, uint.MaxValue, long.MaxValue }) Rejected(Plan(Bright(n)), OpenRgbPlanStatus.InvalidValue, $"brightness bound {n}");
foreach (long n in new long[] { 10, 90 }) Check(Plan(Bright(n)).Status == OpenRgbPlanStatus.FixturePreview, $"inclusive brightness {n}");
Rejected(Plan(Bright(50)), OpenRgbPlanStatus.Unchanged, "same brightness no op");
foreach (int n in new[] { int.MinValue, -1, 256, int.MaxValue })
{
    Rejected(Plan(Color(n,0,0)), OpenRgbPlanStatus.InvalidValue, "red bound");
    Rejected(Plan(Color(0,n,0)), OpenRgbPlanStatus.InvalidValue, "green bound");
    Rejected(Plan(Color(0,0,n)), OpenRgbPlanStatus.InvalidValue, "blue bound");
}
Rejected(Plan(new(OpenRgbPreviewKind.Brightness,0,75,1,0,0)), OpenRgbPlanStatus.InvalidValue, "ambiguous brightness payload");
Rejected(Plan(new(OpenRgbPreviewKind.UniformPerLedColor,0,1,0,0,0)), OpenRgbPlanStatus.InvalidValue, "ambiguous RGB payload");
Rejected(Plan(new((OpenRgbPreviewKind)999,0)), OpenRgbPlanStatus.UnsupportedCapability, "unknown intent kind");
Rejected(Plan(Bright(75,1)), OpenRgbPlanStatus.UnsupportedMode, "no mode change");
Rejected(Plan(Color(1,2,3,-1)), OpenRgbPlanStatus.UnsupportedMode, "negative mode");
Rejected(selection.Plan(snapshot, 2, false, permit, Bright(75)), OpenRgbPlanStatus.StaleTopology, "generation changed");
Rejected(selection.Plan(snapshot, 1, true, permit, Bright(75)), OpenRgbPlanStatus.StaleTopology, "invalidated topology");
Rejected(selection.Plan(Snapshot(device), 1, false, permit, Bright(75)), OpenRgbPlanStatus.StaleTopology, "same labels new snapshot");
Rejected(selection.Plan(snapshot, 1, false, permit with { Target = different }, Bright(75)), OpenRgbPlanStatus.UnapprovedFixture, "different fixture target");
Rejected(selection.Plan(snapshot, 1, false, permit with { Enabled = false }, Bright(75)), OpenRgbPlanStatus.Disabled, "revoked consent");
Rejected(selection.Plan(snapshot, 1, false, permit with { VerifiedVolatileFixture = false }, Bright(75)), OpenRgbPlanStatus.UnapprovedFixture, "revoked volatility");
Check(Select(snapshot, 1, permit with { SoleSyntheticWriter = false }) == OpenRgbPlanStatus.UnapprovedFixture, "sole writer required");
Check(Select(snapshot, 1, permit with { Target = live }) == OpenRgbPlanStatus.UnapprovedFixture, "live port refused");
Check(Select(snapshot, 1, permit with { Target = default }) == OpenRgbPlanStatus.UnapprovedFixture, "invalid endpoint refused");
Check(Select(snapshot, 0, permit) == OpenRgbPlanStatus.StaleTopology, "zero generation");
Check(Select(new(older, snapshot.Devices), 1, permit) == OpenRgbPlanStatus.UnsupportedVersion, "v4 unknown local flags");
Check(Select(snapshot, 1, permit, 1) == OpenRgbPlanStatus.UnsupportedDevice, "invalid device index");
foreach (uint? flags in new uint?[] { null, 0, 2, 3, 5, 9, 257, 0x80000001 })
    Check(Select(Snapshot(device with { ControllerFlags = flags }), 1, permit) == OpenRgbPlanStatus.UnsupportedDevice, "local flags fail closed");
foreach (int type in new[] { -1, 13, 21, int.MaxValue })
    Check(Select(Snapshot(device with { Type = type }), 1, permit) == OpenRgbPlanStatus.UnsupportedDevice, "virtual or unknown device");
Check(Select(Snapshot(device with { SessionController = 5 }), 1, permit) == OpenRgbPlanStatus.StaleTopology, "mismatched index");
foreach (int? active in new int?[] { null, -1, 1 })
    Check(Select(Snapshot(device with { ActiveMode = active }), 1, permit) == OpenRgbPlanStatus.UnsupportedMode, "invalid active mode");
foreach (uint f in new[] { 1u << 8, 1u << 9, (1u << 8) | (1u << 9) })
    Check(Select(Snapshot(device with { Modes = new[] { mode with { KnownFlags = mode.KnownFlags | f } } }), 1, permit) == OpenRgbPlanStatus.PersistenceRisk, "persistence flags refused");
Check(Select(Snapshot(device with { Modes = new[] { mode with { KnownFlags = mode.KnownFlags | 0x80000000 } } }), 1, permit) == OpenRgbPlanStatus.UnsupportedMode, "unknown mode flag");
Check(Select(Snapshot(device with { Modes = new[] { mode with { Brightness = 91 } } }), 1, permit) == OpenRgbPlanStatus.UnsupportedMode, "invalid observed brightness");
Check(Select(Snapshot(device with { Modes = new[] { mode with { BrightnessMin = null } } }), 1, permit) == OpenRgbPlanStatus.UnsupportedMode, "partial brightness");
Check(Select(Snapshot(device with { Modes = new[] { mode with { BrightnessMin = 91 } } }), 1, permit) == OpenRgbPlanStatus.UnsupportedMode, "inverted brightness");
foreach (uint? f in new uint?[] { null, 1, 2, 1u << 24, uint.MaxValue })
    Check(Select(Snapshot(device with { Zones = new[] { zone with { Flags = f } } }), 1, permit) == OpenRgbPlanStatus.UnsupportedGeometry, "unknown/configurable geometry");
foreach (int count in new[] { 0, -1, 11, 13, 4097 })
    Check(Select(Snapshot(device with { Zones = new[] { zone with { LedCount = count } } }), 1, permit) == OpenRgbPlanStatus.UnsupportedGeometry, "malformed LED geometry");
var palette = Snapshot(device with { Modes = new[] { mode with { KnownFlags = 80, ColorMode = 2 } } });
Check(OpenRgbFixtureSelection.Select(palette, 2, permit, 0, out var pal) == OpenRgbPlanStatus.FixturePreview, "mode palette observed");
Rejected(pal!.Plan(palette, 2, false, permit, Color(0,0,0)), OpenRgbPlanStatus.UnsupportedCapability, "no guessed palette count");
var fixedMode = Snapshot(device with { Modes = new[] { mode with { BrightnessMin = 50, BrightnessMax = 50 } } });
Check(OpenRgbFixtureSelection.Select(fixedMode, 3, permit, 0, out var fix) == OpenRgbPlanStatus.FixturePreview, "fixed brightness observed");
Rejected(fix!.Plan(fixedMode, 3, false, permit, Bright(50)), OpenRgbPlanStatus.UnsupportedCapability, "fixed level not variable");
var mutableModes = new[] { mode };
var mutableZones = new[] { zone };
var mutableDevice = device with { Modes = mutableModes, Zones = mutableZones };
var mutable = Snapshot(mutableDevice);
Check(OpenRgbFixtureSelection.Select(mutable, 4, permit, 0, out var mut) == OpenRgbPlanStatus.FixturePreview, "mutable fixture initial selection");
mutableModes[0] = mode with { Brightness = 60 };
Rejected(mut!.Plan(mutable, 4, false, permit, Bright(75)), OpenRgbPlanStatus.StaleTopology, "mode replacement invalidation");
mutableModes[0] = mode;
mutableZones[0] = zone with { Name = "Replaced zone" };
Rejected(mut.Plan(mutable, 4, false, permit, Bright(75)), OpenRgbPlanStatus.StaleTopology, "zone replacement invalidation");
mutableZones[0] = zone;
var order = new[] { device, device with { SessionController = 1 } };
var ordered = new OpenRgbSnapshot(version, order);
Check(OpenRgbFixtureSelection.Select(ordered, 5, permit, 0, out var ord) == OpenRgbPlanStatus.FixturePreview, "two device topology");
order[1] = order[1] with { Name = "Different fixture" };
Rejected(ord!.Plan(ordered, 5, false, permit, Bright(75)), OpenRgbPlanStatus.StaleTopology, "other controller changed");
Console.WriteLine($"PASS {checks} OpenRGB fixture-only control planning checks");
