using System.Collections.Generic;
using System.Linq;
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
    readonly DeviceRows cards = new();
    readonly Headphones.SonyHeadphoneProvider? sony;
    readonly Action? openSony;
    readonly Action? contentChanged;
    readonly bool parallel;
    internal bool HasSnapshot {get;private set;}
    internal int DisplayCount {get;private set;}
    internal sealed record DeviceReading(string Id,string Name,int? Level,bool? Charging=null,bool? Connected=null,bool? Powered=null);
    bool closed, busy;
    internal bool Ready => !busy && cards.Children.Count > 0;
    internal int Reported { get; private set; }

    internal Batteries(Headphones.SonyHeadphoneProvider? sony = null, Action? openSony = null, Action? contentChanged = null,bool parallel=false)
    {
        this.sony = sony;
        this.openSony = openSony;
        this.contentChanged = contentChanged;this.parallel=parallel;cards.ParallelLayout=parallel;
        // Match the eight-DIP content inset used by adjacent sections.
        Margin = parallel?new(0,12,0,0):new(2,8,2,0);
        if(parallel){Parallel.ApplySystem(Resources);System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);}
        Children.Add(new TextBlock { Text = Ui.Pick("Заряд устройств", "Device batteries"), FontSize = 13,
            FontWeight = FontWeights.SemiBold, Margin = new(0,0,0,4) });
        if(parallel)((TextBlock)Children[0]).Visibility=Visibility.Collapsed;
        Children.Add(cards);
        if(parallel)cards.Children.Add(Parallel.Text(Ui.Pick("Получение заряда…","Reading device batteries…"),12,Parallel.Muted));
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
        InvalidateCache();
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
            if(parallel)
            {
                RenderSnapshot(levels.Select(pair=>new DeviceReading(pair.Key,pair.Value.Name,pair.Value.Level,charging.Contains(pair.Key)?true:null,
                    Headphones.SonyProtocol.IsXm6(pair.Value.Name)&&sony!=null?sony.State.Connected||pair.Key!="sony-xm6":null)),types);
                return;
            }
            cards.Children.Clear();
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
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); HasSnapshot=false;DisplayCount=0;cards.Children.Clear(); cards.Children.Add(new TextBlock { Text = Ui.Pick("Не удалось получить данные Windows", "Could not read Windows data") }); }
        finally { busy = false; if (!closed) contentChanged?.Invoke(); }
    }


    internal void RenderSnapshot(IEnumerable<DeviceReading> readings,Dictionary<string,int> types)
    {
        if(!parallel)return;
        var entries=readings.ToArray();HasSnapshot=true;DisplayCount=entries.Length;
        Reported=entries.Count(device=>device.Level is>=0 and<=100&&device.Connected!=false);
        cards.Children.Clear();
        if(entries.Length==0)
        {
            var empty=new StackPanel{Margin=new(0,24,0,0)};
            empty.Children.Add(Parallel.Text(Ui.Pick("Нет устройств с зарядом","No battery devices"),14,Parallel.Ink,true));
            var hint=Parallel.Text(Ui.Pick("Подключите устройство, которое сообщает заряд Windows.","Connect a battery-powered device that reports its level to Windows."),11.5,Parallel.Muted);
            hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new(0,6,0,0);empty.Children.Add(hint);cards.Children.Add(empty);
            return;
        }
        foreach(var device in entries)
        {
            // Use the existing contextual Sony route only for an actually
            // supported XM6 reading. Disconnected details remain useful.
            bool supported=sony!=null&&openSony!=null&&Headphones.SonyProtocol.IsXm6(device.Name);
            cards.Children.Add(new DeviceCard(device.Id,device.Name,device.Level,types,open:supported?openSony:null,
                charging:device.Charging,connected:device.Connected,parallel:true,compact:entries.Length>5,powered:device.Powered));
        }
    }

    // Discovery mutates the card collection just before the shell requests a fit.
    // Measuring the card panel directly avoids reading its parent's cached previous pass.
    internal double HeightAt(double width)
    {
        var room=new Size(Math.Max(0,width-Margin.Left-Margin.Right),double.PositiveInfinity);
        double height=Margin.Top+Margin.Bottom;
        foreach(UIElement part in Children)
        {
            if (part==cards) height+=cards.ContentSize(room.Width).Height;
            else { part.Measure(room); height+=part.DesiredSize.Height; }
        }
        return height;
    }

    static readonly Integration.BatterySnapshotCache SharedScan = new(CollectCore);

    // Every existing caller retains its own mutable dictionary and charging
    // set. The physical WinRT/GATT/HID scan is shared across them.
    internal static async Task<Dictionary<string,(string Name, int? Level)>> Collect(
        ISet<string>? charging = null, Integration.BatterySnapshotCache? source = null)
    {
        var snapshot = await (source ?? SharedScan).ReadAsync().ConfigureAwait(false);
        charging?.UnionWith(snapshot.Charging);
        return new Dictionary<string,(string Name,int? Level)>(snapshot.Devices,StringComparer.Ordinal);
    }

    internal static void InvalidateCache() => SharedScan.Invalidate();

    static async Task<Integration.BatterySnapshot> CollectCore()
    {
        var charging = new HashSet<string>();
        var result = new Dictionary<string,(string, int?)>();
        if (GetSystemPowerStatus(out var power) && power.Percent <= 100 && (power.Flags & 128) == 0)
            result["pc"] = (power.Ac == 1 ? Ui.Pick("Компьютер · от сети", "PC · plugged in") : Ui.Pick("Компьютер", "PC"), power.Percent);
        if (result.ContainsKey("pc") && power.Flags != 255 && (power.Flags & 8) != 0) charging.Add("pc");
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
        return new Integration.BatterySnapshot(result,charging);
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

// Flow evenly at the current width. Each row uses only its own tallest card:
// a details action on the last row need not reserve space on every row.
internal sealed class DeviceRows : System.Windows.Controls.Panel
{
    internal int Columns { get; private set; } = 1;
    internal bool ParallelLayout {get;set;}
    const double MinCardWidth = 100, RowGap = 6;
    int ColumnsFor(int count, double width)
    {
        int capacity = Math.Min(Math.Max(1,count),double.IsFinite(width) ? Math.Clamp((int)(width/(ParallelLayout?92:MinCardWidth)),1,5) : 5);
        if(ParallelLayout)return capacity;
        int rows = Math.Max(1,(count + capacity - 1)/capacity);
        return Math.Max(1,(count + rows - 1)/rows);
    }
    protected override Size MeasureOverride(Size room)
    {
        Columns=ColumnsFor(InternalChildren.Count,room.Width);
        return ContentSize(room.Width);
    }
    internal Size ContentSize(double width)
    {
        int count=InternalChildren.Count, columns=ColumnsFor(count,width);
        double cell=width/columns, height=0, widest=0;
        for(int start=0; start<count; start+=columns)
        {
            double row=0;
            for(int i=start;i<Math.Min(start+columns,count);i++)
            {
                var child=InternalChildren[i];
                child.Measure(new Size(cell,double.PositiveInfinity));
                row=Math.Max(row,child.DesiredSize.Height);
                widest=Math.Max(widest,child.DesiredSize.Width);
            }
            height+=row+(start>0?ParallelLayout?12:RowGap:0);
        }
        return new Size(double.IsFinite(width)?width:widest*columns,height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        double cell=final.Width/Columns, top=0;
        for(int start=0; start<InternalChildren.Count; start+=Columns)
        {
            int length=Math.Min(Columns,InternalChildren.Count-start);
            double left=(final.Width-length*cell)/2, row=0;
            for(int n=0;n<length;n++)
            {
                var child=InternalChildren[start+n];
                child.Arrange(new Rect(left+n*cell,top,cell,child.DesiredSize.Height));
                row=Math.Max(row,child.DesiredSize.Height);
            }
            top+=row+(ParallelLayout?12:RowGap);
        }
        return final;
    }
}
