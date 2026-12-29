using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace WinNotch.Widgets;

// Only query already connected devices while this page is in use.
internal sealed class Batteries : StackPanel, IDisposable
{
    readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMinutes(2) };
    readonly System.Windows.Controls.Primitives.UniformGrid cards = new() { Columns = 4 };
    readonly Headphones.SonyHeadphoneProvider? sony;
    readonly Action? openSony;
    bool closed, busy;
    internal bool Ready => !busy && cards.Children.Count > 0;
    internal int Reported { get; private set; }

    internal Batteries(Headphones.SonyHeadphoneProvider? sony = null, Action? openSony = null)
    {
        this.sony = sony;
        this.openSony = openSony;
        Margin = new(2,1,2,0);
        Children.Add(new TextBlock { Text = Ui.Pick("Заряд устройств", "Device batteries"), FontSize = 13,
            FontWeight = FontWeights.SemiBold, Margin = new(0,0,0,2) });
        Children.Add(cards);
        refresh.Tick += async (_,_) => await Read();
        IsVisibleChanged += async (_,_) =>
        {
            if (sony != null) sony.Changed -= SonyChanged;
            if (!IsVisible || closed) { refresh.Stop(); return; }
            if (sony != null) sony.Changed += SonyChanged;
            refresh.Start();
            await Read();
        };
    }

    (bool Seen,bool Connected,bool Ready) lastSony;
    void SonyChanged()
    {
        if (sony == null) return;
        var s = sony.State;
        var next = (s.Seen,s.Connected,s.Ready);
        if (lastSony == next) return;
        lastSony = next;
        if (IsVisible && !closed) _ = Read();
    }

    async Task Read()
    {
        if (busy || closed) return;
        busy = true;
        try
        {
            var charging = new HashSet<string>();
            var levels = await Task.Run(() => Collect(charging));
            var types = await Task.Run(DeviceCard.Load);
            if (closed) return;
            if (sony?.State.Seen == true && !System.Linq.Enumerable.Any(levels.Values, v => Headphones.SonyProtocol.IsXm6(v.Name)))
                levels["sony-xm6"] = ("WH-1000XM6", null);
            cards.Children.Clear();
            cards.Columns = 1;
            if (levels.Count == 0)
                cards.Children.Add(new TextBlock { Text = Ui.Pick("Нет данных о заряде. Подключите Bluetooth-устройство, которое сообщает уровень заряда Windows.", "Connect a Bluetooth device that reports battery levels to Windows."),
                    TextWrapping = TextWrapping.Wrap, Margin = new(8,16,8,16) });
            Reported = 0;
            foreach (var (id, info) in levels)
            {
                if (info.Level != null) Reported++;
                bool xm6 = Headphones.SonyProtocol.IsXm6(info.Name) && sony != null && openSony != null;
                cards.Children.Add(new DeviceCard(id,info.Name,info.Level,types,xm6 ? openSony : null,xm6 ? (sony!.State.Connected ? Ui.Pick("Подключены", "Connected") : Ui.Pick("Не подключены", "Disconnected")) : null,charging.Contains(id) ? true : null, xm6 ? sony!.State.Connected : null));
            }
            FitCards(ActualWidth);
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); cards.Children.Clear(); cards.Columns = 1; cards.Children.Add(new TextBlock { Text = Ui.Pick("Не удалось получить данные Windows", "Could not read Windows data") }); }
        finally { busy = false; }
    }

    // Decide the column count from this layout pass instead of the previous
    // ActualWidth; the scroll viewport can change width while measuring.
    protected override Size MeasureOverride(Size constraint)
    {
        FitCards(constraint.Width);
        return base.MeasureOverride(constraint);
    }

    void FitCards(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return;
        cards.Columns = Math.Max(1, Math.Min(cards.Children.Count, Math.Clamp((int)(width / 100), 1, 5)));
    }

    internal static async Task<Dictionary<string,(string Name, int? Level)>> Collect(ISet<string>? charging = null)
    {
        var result = new Dictionary<string,(string, int?)>();
        if (GetSystemPowerStatus(out var power) && power.Percent <= 100 && (power.Flags & 128) == 0)
            result["pc"] = (power.Ac == 1 ? Ui.Pick("Компьютер · от сети", "PC · plugged in") : Ui.Pick("Компьютер", "PC"), power.Percent);
        if (result.ContainsKey("pc") && power.Flags != 255 && (power.Flags & 8) != 0) charging?.Add("pc");
        foreach (bool le in new[] { false, true })
        {
            try
            {
                var selector = le ? BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)
                    : BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
                const string address = "System.Devices.Aep.DeviceAddress";
                var devices = await DeviceInformation.FindAllAsync(selector, new[] { address }, DeviceInformationKind.AssociationEndpoint);
                foreach (var info in devices)
                {
                    if (string.IsNullOrWhiteSpace(info.Name)) continue;
                    string id = info.Properties.TryGetValue(address, out var raw) && raw is string mac
                        ? mac.Replace(":", "").Replace("-", "").ToUpperInvariant() : info.Id;
                    if (result.TryGetValue(id, out var entry) && entry.Item2 != null) continue;
                    result[id] = (info.Name, null);
                    try
                    {
                        int? level = ReadProperty(id);
                        if (level == null && le) level = await ReadGatt(info.Id);
                        result[id] = (info.Name, level);
                    }
                    catch (Exception ex) { Trace.TraceWarning(ex.Message); }
                }
            }
            catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        }
        await Integration.RadioBattery.Collect(result);
        return result;
    }

    static async Task<int?> ReadGatt(string id)
    {
        using var device = await BluetoothLEDevice.FromIdAsync(id);
        if (device?.ConnectionStatus != BluetoothConnectionStatus.Connected) return null;
        var found = await device.GetGattServicesForUuidAsync(GattServiceUuids.Battery);
        try
        {
            foreach (var service in found.Services)
            {
                var chars = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel);
                foreach (var c in chars.Characteristics)
                {
                    var data = await c.ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (data.Status != GattCommunicationStatus.Success || data.Value.Length != 1) continue;
                    using var reader = DataReader.FromBuffer(data.Value);
                    byte percent = reader.ReadByte();
                    if (percent <= 100) return percent;
                }
            }
        }
        finally { foreach (var service in found.Services) service.Dispose(); }
        return null;
    }

    static int? ReadProperty(string address)
    {
        if (address.Length != 12) return null;
        foreach (string bus in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            const uint flags = 0x101; // enumerator, present
            if (CM_Get_Device_ID_List_SizeW(out uint count, bus, flags) != 0 || count < 2) continue;
            var ids = new char[count];
            if (CM_Get_Device_ID_ListW(bus, ids, count, flags) != 0) continue;
            foreach (string id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!id.Contains(address, StringComparison.OrdinalIgnoreCase) || CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
                var key = new PropertyKey { Format = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), Id = 2 };
                uint size = 1;
                if (CM_Get_DevNode_PropertyW(node, ref key, out uint type, out byte value, ref size, 0) == 0 && type == 3 && value <= 100)
                    return value;
            }
        }
        return null;
    }

    public void Dispose() { closed = true; refresh.Stop(); if (sony != null) sony.Changed -= SonyChanged; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Sequential)] struct Power { public byte Ac, Flags, Percent, Saver; public uint Life, Full; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power power);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint count, string bus, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string bus, [Out] char[] ids, uint count, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, out byte value, ref uint size, uint flags);
}
