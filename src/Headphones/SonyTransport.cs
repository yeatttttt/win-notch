using System.IO;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace WinNotch.Headphones;

internal interface IHeadphoneTransport : IDisposable
{
    Task<byte[]> Read(CancellationToken token);
    Task Write(byte[] data, CancellationToken token);
}

internal sealed class SonyTransport : IHeadphoneTransport
{
    readonly StreamSocket socket;
    readonly DataReader reader;
    readonly DataWriter writer;
    int disposed;
    SonyTransport(StreamSocket socket)
    {
        this.socket = socket;
        reader = new(socket.InputStream) { InputStreamOptions = InputStreamOptions.Partial };
        writer = new(socket.OutputStream);
    }

    internal static async Task<IHeadphoneTransport> Connect(string id, CancellationToken token)
    {
        using var device = await BluetoothDevice.FromIdAsync(id).AsTask(token);
        if (device == null || !SonyProtocol.IsXm6(device.Name) || device.ConnectionStatus != BluetoothConnectionStatus.Connected)
            throw new IOException("Sony audio device is not connected");
        var result = await device.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(SonyProtocol.Service), BluetoothCacheMode.Cached).AsTask(token);
        if (result.Services.Count == 0 && device.ConnectionStatus == BluetoothConnectionStatus.Connected)
            result = await device.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(SonyProtocol.Service), BluetoothCacheMode.Uncached).AsTask(token);
        try
        {
            if (result.Services.Count == 0) throw new IOException("Sony RFCOMM service is unavailable");
            var service = result.Services[0];
            var socket = new StreamSocket();
            try
            {
                await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName,
                    SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication).AsTask(token);
                return new SonyTransport(socket);
            }
            catch { socket.Dispose(); throw; }
        }
        finally { foreach (var service in result.Services) service.Dispose(); }
    }

    public async Task<byte[]> Read(CancellationToken token)
    {
        uint count = await reader.LoadAsync(1024).AsTask(token);
        if (count == 0) throw new EndOfStreamException();
        var data = new byte[count]; reader.ReadBytes(data); return data;
    }
    public async Task Write(byte[] data, CancellationToken token)
    {
        writer.WriteBytes(data);
        await writer.StoreAsync().AsTask(token);
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { socket.Dispose(); } catch { }
        try { reader.Dispose(); } catch { }
        try { writer.Dispose(); } catch { }
    }
}
