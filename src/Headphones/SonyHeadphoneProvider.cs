using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace WinNotch.Headphones;

internal abstract class HeadphoneProvider : IDisposable
{
    internal abstract SonyState State { get; }
    internal abstract event Action? Changed;
    public abstract void Dispose();
}

// Connection policy: wait for Windows' paired/connected AEP events. A separate
// Sony control channel may be unavailable while Sound Connect owns it. Never
// pair, disconnect audio or repeatedly fight for the RFCOMM channel.
internal sealed class SonyHeadphoneProvider : HeadphoneProvider
{
    static string DefaultSeenMarker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinNotch","sony-seen");
    const string ConnectedProperty = "System.Devices.Aep.IsConnected";
    readonly Dispatcher dispatcher;
    readonly string seenMarker;
    readonly Dictionary<string, DeviceInformation> devices = new();
    readonly Func<string, CancellationToken, Task<IHeadphoneTransport>> connect;
    DeviceWatcher? watcher;
    CancellationTokenSource? connecting, routeRecovery;
    int deviceRevision;
    SonySession? session;
    string? selected;
    string? adapter;
    string output = "";
    bool disposed, startPending, busy, autoAttempted, lastPaired;
    // Live paired endpoint inventory, not the persisted ever-seen marker.
    internal bool HasPairedDevice => devices.Count>0;
    SonyState current = new();
    internal override SonyState State => current;
    internal override event Action? Changed;
    internal event Action? Discovered;

    internal SonyHeadphoneProvider(Dispatcher dispatcher,
        Func<string, CancellationToken, Task<IHeadphoneTransport>>? connect = null, string? seenMarker = null)
    {
        this.dispatcher = dispatcher;
        this.seenMarker = seenMarker ?? DefaultSeenMarker;
        this.connect = connect ?? SonyTransport.Connect;
    }

    internal void Start()
    {
        if (disposed || watcher != null || startPending) return;
        startPending = true;
        _ = Task.Run(async () =>
        {
            try
            {
                bool wasSeen = File.Exists(seenMarker);
                var radio = await BluetoothAdapter.GetDefaultAsync();
                var address = radio?.BluetoothAddress.ToString("X12");
                var newWatcher = DeviceInformation.CreateWatcher(
                    BluetoothDevice.GetDeviceSelectorFromPairingState(true), new[] { ConnectedProperty },
                    DeviceInformationKind.AssociationEndpoint);
                await dispatcher.InvokeAsync(() =>
                {
                    if (disposed) return;
                    adapter = address;
                    if (wasSeen) Set(current with { Seen = true });
                    watcher = newWatcher;
                    watcher.Added += Added;
                    watcher.Updated += Updated;
                    watcher.Removed += Removed;
                    watcher.Start();
                });
            }
            catch (Exception ex) { Trace.TraceWarning("Sony discovery: " + ex.GetType().Name); }
            finally { await dispatcher.InvokeAsync(() => startPending = false); }
        });
    }
    void Post(Action action)
    {
        if (dispatcher.HasShutdownStarted) return;
        _ = dispatcher.InvokeAsync(() => { if (!disposed) action(); });
    }
    void Added(DeviceWatcher _, DeviceInformation value) => Post(() =>
    {
        if (!SonyProtocol.IsXm6(value.Name)) return;
        deviceRevision++;
        devices[value.Id] = value; Reconcile();
    });
    void Updated(DeviceWatcher _, DeviceInformationUpdate value) => Post(() =>
    {
        if (devices.TryGetValue(value.Id, out var item)) { deviceRevision++; item.Update(value); Reconcile(); }
    });
    void Removed(DeviceWatcher _, DeviceInformationUpdate value) => Post(() =>
    {
        if (devices.Remove(value.Id)) { deviceRevision++; Reconcile(); }
    });
    static bool Connected(DeviceInformation d) => d.Properties.TryGetValue(ConnectedProperty, out var value) && value is true;
    void Reconcile()
    {
        var next = devices.Values.FirstOrDefault(d => d.Id == selected && Connected(d))
            ?? devices.Values.FirstOrDefault(Connected);
        bool pairedChanged=lastPaired!=HasPairedDevice; lastPaired=HasPairedDevice;
        bool seen = current.Seen || HasPairedDevice;
        bool first = seen && !current.Seen;
        if (next?.Id != selected)
        {
            CancelSession();
            selected = next?.Id;
            autoAttempted = false;
            Set(new(Seen: seen, Connected: next != null));
        }
        else if (current.Seen != seen) Set(current with { Seen = seen });
        else if(pairedChanged) Changed?.Invoke();
        if (first)
        {
            Discovered?.Invoke();
            _ = Task.Run(() =>
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(seenMarker)!); File.WriteAllText(seenMarker,"WH-1000XM6"); }
                catch (Exception ex) { Trace.TraceWarning("Sony marker: "+ex.GetType().Name); }
            });
        }
        if (next != null && !autoAttempted) { autoAttempted = true; _ = ConnectSelected(); }
    }

    internal async Task Retry()
    {
        if (selected == null || session != null || connecting != null || disposed) return;
        await ConnectSelected();
    }

    internal async Task Refresh()
    {
        if (disposed || busy || connecting != null || session is not { } active || !current.Ready) return;
        busy = true;
        Set(current with { Busy = true, Error = null });
        try
        {
            foreach(var q in SonyProtocol.Queries) await active.Send(q.Type,q.Data);
        }
        catch (Exception ex) { Trace.TraceWarning("Sony refresh: " + ex.GetType().Name); }
        finally
        {
            busy=false;
            if(session==active && !disposed)Set(active.State with { Busy=false });
        }
    }

    async Task ConnectSelected()
    {
        if (selected == null || disposed || connecting != null || session != null) return;
        string id = selected;
        var pending = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        connecting = pending;
        Set(current with { Busy = true, Error = null });
        SonySession? candidate = null;
        try
        {
            var transport = await Task.Run(() => connect(id, pending.Token));
            if (disposed || id != selected || connecting != pending || pending.IsCancellationRequested)
            { transport.Dispose(); return; }
            session = candidate = new SonySession(transport);
            var active = candidate;
            active.Changed += state => Post(() =>
            {
                if (session != active) return;
                var before = current.Sources?.FirstOrDefault(d => d.Playing)?.Address;
                var after = state.Sources?.FirstOrDefault(d => d.Playing)?.Address;
                Set(state with { Busy = connecting != null || busy, Error = current.Error });
                if (before != after && state.Ready && connecting == null) _ = RefreshCodec(active);
            });
            active.Ended += () => Post(() =>
            {
                if (session != active) return;
                session = null;
                Set(new(Seen: true, Connected: selected != null, Error: "control"));
            });
            await active.Start().WaitAsync(pending.Token);
            if (session == active) Set(active.State with { Busy = false });
        }
        catch (Exception ex)
        {
            candidate?.Dispose();
            if (id == selected && connecting == pending && !disposed)
            {
                if (session == candidate) session = null;
                Set(new(Seen: true, Connected: true, Error: "control"));
            }
            Trace.TraceWarning("Sony connection: " + ex.GetType().Name);
        }
        finally
        {
            if (connecting == pending) { connecting = null; Set(current with { Busy = false }); }
            pending.Dispose();
        }
    }

    async Task RefreshCodec(SonySession active)
    {
        try { await active.Send(SonyFrame.Command, [0x12, 2]); }
        catch { }
    }
    void Set(SonyState state)
    {
        if (disposed) return;
        current = state;
        Changed?.Invoke();
    }
    internal void SetOutput(string name)
    {
        if (output == name) return;
        output = name;
        Changed?.Invoke();
        routeRecovery?.Cancel();
        if (IsXm6Output(name) && !disposed)
        {
            var recovery = new CancellationTokenSource();
            routeRecovery = recovery;
            _ = RecoverOutput(recovery);
        }
    }
    internal static bool IsXm6Output(string name) => name.Contains("WH-1000XM6",StringComparison.OrdinalIgnoreCase);

    // Windows may announce the default endpoint before the paired AEP changes,
    // or the first RFCOMM handshake may lose a race with the A2DP connection.
    // Recover only on an explicit XM6 route transition, with a bounded backoff.
    internal static async Task RecoverRoute(Func<Task<bool>> attempt,CancellationToken token,params int[] delays)
    {
        foreach(int delay in delays)
        {
            await Task.Delay(delay,token);
            token.ThrowIfCancellationRequested();
            try{if(await attempt())return;}
            catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
            catch(Exception ex){Trace.TraceWarning("Sony route attempt: "+ex.GetType().Name);}
        }
    }
    async Task RecoverOutput(CancellationTokenSource recovery)
    {
        var token=recovery.Token;
        try
        {
            await RecoverRoute(async ()=>
            {
                if(disposed||!IsXm6Output(output))return true;
                if(selected==null)
                {
                    int revision=deviceRevision;
                    using var scan=CancellationTokenSource.CreateLinkedTokenSource(token);
                    scan.CancelAfter(TimeSpan.FromSeconds(5));
                    var found=await Task.Run(async()=>await DeviceInformation.FindAllAsync(
                        BluetoothDevice.GetDeviceSelectorFromPairingState(true),new[]{ConnectedProperty},
                        DeviceInformationKind.AssociationEndpoint).AsTask(scan.Token),scan.Token);
                    token.ThrowIfCancellationRequested();
                    if(revision==deviceRevision)
                    {
                        foreach(var item in found.Where(d=>SonyProtocol.IsXm6(d.Name)))devices[item.Id]=item;
                        Reconcile();
                    }
                }
                while(connecting!=null&&!current.Ready)await Task.Delay(250,token);
                token.ThrowIfCancellationRequested();
                if(!current.Ready&&selected!=null)
                {
                    autoAttempted=true;
                    await ConnectSelected();
                }
                token.ThrowIfCancellationRequested();
                if(session is not { } active||!current.Ready)return false;
                // The active multipoint source/negotiation can change after the route.
                await active.Send(SonyFrame.Peripheral,[0x36,2]);
                token.ThrowIfCancellationRequested();
                await active.Send(SonyFrame.Command,[0x12,2]);
                return session==active&&current.Ready;
            },token,750,2500,6000);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex){Trace.TraceWarning("Sony route recovery: "+ex.GetType().Name);}
        finally
        {
            if(routeRecovery==recovery)routeRecovery=null;
            recovery.Dispose();
        }
    }
    // A headset capability is not its negotiated codec. Only display the
    // reported current codec when its active multipoint source is this PC
    // and Windows' multimedia endpoint is the actual XM6.
    internal string? OutputCodec => current.Ready && !string.IsNullOrEmpty(adapter) &&
        IsXm6Output(output) &&
        current.Sources?.Any(d => d.Playing && SonyProtocol.Normalize(d.Address) == adapter) == true
        ? current.Codec : null;

    internal async Task<bool> Change(byte type, byte[] payload, Func<SonyState,bool> matches, byte[]? query)
    {
        if (disposed || busy || connecting != null || session is not { } active || !current.Ready) return false;
        busy = true;
        Set(current with { Busy = true, Error = null });
        bool ok = false;
        try { ok = await active.Change(type, payload, matches, query); }
        catch (Exception ex) { Trace.TraceWarning("Sony command: " + ex.GetType().Name); }
        finally
        {
            busy = false;
            if (session == active && !disposed) Set(active.State with { Busy = false, Error = ok ? null : "confirm" });
        }
        return ok;
    }
    internal Task<bool> Noise(NoiseMode mode, int level, bool focus)
    {
        if (current.Noise is not { } noise) return Task.FromResult(false);
        return Change(SonyFrame.Command, SonyProtocol.NoiseSet(noise, mode, level, focus),
            s => s.Noise is { } n && n.Mode == mode &&
                (mode != NoiseMode.Ambient || n.Level == level && n.Focus == focus), [0x66, 0x19]);
    }
    internal Task<bool> Preset(byte value)
    {
        if (current.Eq is not { } eq || value is not (0 or 0x30 or 0x31 or 0x32 or 0x33)) return Task.FromResult(false);
        return Change(SonyFrame.Command, [0x58, eq.Subtype, value, 0],
            s => s.Eq?.Preset == value, [0x56, eq.Subtype]);
    }
    internal Task<bool> Bands(int[] values)
    {
        if (current.Eq is not { } eq) return Task.FromResult(false);
        return Change(SonyFrame.Command, SonyProtocol.EqSet(eq, values),
            s => s.Eq is { Preset: 0xa0 } next && next.Bands.SequenceEqual(values), [0x56, eq.Subtype]);
    }
    internal Task<bool> Source(SourceDevice device)
    {
        if (current.SourceSwitchEnabled != true || current.Sources?.Any(d => d.Address == device.Address && d.Connected) != true) return Task.FromResult(false);
        return Change(SonyFrame.Peripheral, SonyProtocol.SwitchSource(device.Address),
            s => s.Sources?.Any(d => d.Address == device.Address && d.Playing) == true, [0x36, 2]);
    }
    bool LocalSourceKnown => adapter != null && current.Sources?.Any(d => d.Connected && SonyProtocol.Normalize(d.Address) == adapter) == true;
    internal bool CanConnect(SourceDevice device) => current.Ready && LocalSourceKnown &&
        current.MaxConnections is byte capacity && current.Sources is { } list &&
        list.Count(d=>d.Connected) < capacity && list.Any(d=>d.Address==device.Address&&!d.Connected);
    internal bool CanDisconnect(SourceDevice device) => current.Ready && LocalSourceKnown &&
        current.MaxConnections != null && SonyProtocol.Normalize(device.Address) != adapter &&
        current.Sources?.Any(d=>d.Address==device.Address&&d.Connected)==true;
    internal Task<bool> ManageLink(SourceDevice device, bool connect)
    {
        if (connect ? !CanConnect(device) : !CanDisconnect(device)) return Task.FromResult(false);
        return Change(SonyFrame.Peripheral,SonyProtocol.LinkAction(device.Address,connect),
            s=>s.Sources?.Any(d=>d.Address==device.Address&&d.Connected==connect)==true,[0x36,2]);
    }
    void CancelSession()
    {
        connecting?.Cancel(); connecting = null;
        var old = session; session = null; old?.Dispose();
        busy = false;
    }
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        routeRecovery?.Cancel(); routeRecovery=null;
        CancelSession();
        if (watcher != null)
        {
            watcher.Added -= Added; watcher.Updated -= Updated; watcher.Removed -= Removed;
            try { watcher.Stop(); } catch { }
            watcher = null;
        }
    }
}
