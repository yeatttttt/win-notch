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
    readonly StackPanel cards = new();
    readonly Button reload = new() { Content = Ui.Pick("Обновить", "Refresh"), Margin = new(0,6,0,0) };
    bool closed, busy;
    internal bool Ready => !busy && cards.Children.Count > 0;
    internal int Reported { get; private set; }

    internal Batteries()
    {
        Margin = new(6);
        Children.Add(new TextBlock { Text = Ui.Pick("Заряд устройств", "Device batteries"), FontSize = 21,
            FontWeight = FontWeights.SemiBold, Margin = new(0,5,0,14) });
        Children.Add(cards);
        Children.Add(reload);
        reload.Click += async (_,_) => await Read();
        refresh.Tick += async (_,_) => await Read();
        IsVisibleChanged += async (_,_) =>
        {
            if (!IsVisible || closed) { refresh.Stop(); return; }
            refresh.Start();
            await Read();
        };
    }

    async Task Read()
    {
        if (busy || closed) return;
        busy = true;
        reload.IsEnabled = false;
        reload.Content = Ui.Pick("Обновление…", "Refreshing…");
        try
        {
            var levels = await Task.Run(Collect);
            if (closed) return;
            cards.Children.Clear();
            if (levels.Count == 0)
                cards.Children.Add(new TextBlock { Text = Ui.Pick("Нет данных о заряде. Подключите Bluetooth-устройство, которое сообщает уровень заряда Windows.", "Connect a Bluetooth device that reports battery levels to Windows."),
                    TextWrapping = TextWrapping.Wrap, Margin = new(8,16,8,16) });
            Reported = 0;
            foreach (var (name, level) in levels.Values)
            {
                if (level != null) Reported++;
                var row = new DockPanel();
                var value = new TextBlock { Text = level.HasValue ? $"{level}%" : Ui.Pick("Нет данных", "Unknown"),
                    Foreground = level switch { null => Brushes.Silver, <= 20 => Brushes.Orange, _ => Brushes.MediumSpringGreen },
                    FontSize = 17, FontWeight = FontWeights.SemiBold };
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                row.Children.Add(new TextBlock { Text = name, FontSize = 15, ToolTip = name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0,0,10,0) });
                var body = new StackPanel();
                body.Children.Add(row);
                if (level.HasValue)
                {
                    var rail = new Border { Height = 6, Background = Oled.BrushFrom("#33333B"), CornerRadius = new(3), Margin = new(0,12,0,0) };
                    var charge = new Border { Background = value.Foreground, CornerRadius = new(3), HorizontalAlignment = HorizontalAlignment.Left };
                    rail.SizeChanged += (_,_) => charge.Width = rail.ActualWidth * level.Value / 100;
                    rail.Child = charge;
                    body.Children.Add(rail);
                }
                cards.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(28,29,34)), Padding = new(14,11,14,11),
                    Margin = new(0,0,0,6), CornerRadius = new(13), Child = body });
            }
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); cards.Children.Clear(); cards.Children.Add(new TextBlock { Text = Ui.Pick("Не удалось получить данные Windows", "Could not read Windows data") }); }
        finally { busy = false; reload.IsEnabled = true; reload.Content = Ui.Pick("Обновить", "Refresh"); }
    }

    internal static async Task<Dictionary<string,(string Name, int? Level)>> Collect()
    {
        var result = new Dictionary<string,(string, int?)>();
        if (GetSystemPowerStatus(out var power) && power.Percent <= 100 && (power.Flags & 128) == 0)
            result["pc"] = (power.Ac == 1 ? Ui.Pick("Компьютер · от сети", "PC · plugged in") : Ui.Pick("Компьютер", "PC"), power.Percent);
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

    public void Dispose() { closed = true; refresh.Stop(); }
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Sequential)] struct Power { public byte Ac, Flags, Percent, Saver; public uint Life, Full; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power power);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint count, string bus, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string bus, [Out] char[] ids, uint count, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)] static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, out byte value, ref uint size, uint flags);
}
