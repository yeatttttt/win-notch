using System.IO;
using System.Threading;

namespace WinNotch.Headphones;

// Single in-flight command; transport ACK is not state confirmation.
internal sealed class SonySession : IDisposable
{
    readonly IHeadphoneTransport transport;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim wire = new(1, 1);
    readonly SemaphoreSlim commands = new(1, 1);
    readonly object gate = new();
    readonly SonyFrameParser parser = new();
    TaskCompletionSource<bool>? ack, init;
    TaskCompletionSource<string>? model;
    byte sequence;
    SonyState state = new(Seen: true, Connected: true);
    int disposed;
    internal event Action<SonyState>? Changed;
    internal event Action<SonyFrame,SonyState>? Reported;
    internal event Action? Ended;
    internal SonyState State { get { lock (gate) return state; } }
    internal SonySession(IHeadphoneTransport transport) { this.transport = transport; }

    async Task SendFrame(SonyFrame frame, CancellationToken token)
    {
        await wire.WaitAsync(token).ConfigureAwait(false);
        try { await transport.Write(frame.Encode(), token).ConfigureAwait(false); }
        finally { wire.Release(); }
    }
    internal async Task Start()
    {
        init = new(TaskCreationOptions.RunContinuationsAsynchronously);
        model = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(ReadLoop);
        await Send(SonyFrame.Command, [0, 0]).ConfigureAwait(false);
        if (!await init.Task.WaitAsync(TimeSpan.FromSeconds(4), stop.Token).ConfigureAwait(false))
            throw new IOException("MDR v2 handshake was not confirmed");
        await Send(SonyFrame.Command,[4,1]).ConfigureAwait(false);
        var name = await model.Task.WaitAsync(TimeSpan.FromSeconds(4),stop.Token).ConfigureAwait(false);
        if (!SonyProtocol.IsXm6(name)) throw new IOException("MDR device is not WH-1000XM6");
        await Send(SonyFrame.Command,[4,2]).ConfigureAwait(false);
        foreach (var query in SonyProtocol.Queries)
            await Send(query.Type, query.Data).ConfigureAwait(false);
        Publish(s => s with { Ready = true });
    }
    internal async Task Send(byte type, byte[] payload)
    {
        var token = stop.Token;
        await commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            TaskCompletionSource<bool> pending;
            byte seq;
            lock (gate) { seq = sequence; ack = pending = new(TaskCreationOptions.RunContinuationsAsynchronously); }
            await SendFrame(new(type, seq, payload), timeout.Token).ConfigureAwait(false);
            await pending.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch { Dispose(); throw; }
        finally { lock (gate) ack = null; commands.Release(); }
    }
    async Task ReadLoop()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var chunk = await transport.Read(stop.Token).ConfigureAwait(false);
                foreach (var frame in parser.Feed(chunk))
                {
                    if (frame.Type == SonyFrame.Ack)
                    {
                        lock (gate)
                        {
                            if (ack != null && frame.Sequence == (sequence ^ 1))
                            { sequence = frame.Sequence; ack.TrySetResult(true); }
                        }
                        continue;
                    }
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        await SendFrame(new(SonyFrame.Ack, (byte)(frame.Sequence ^ 1), []), timeout.Token).ConfigureAwait(false);
                    }
                    if (frame.Type == SonyFrame.Command && frame.Payload is [1, ..])
                        init?.TrySetResult(SonyProtocol.V2Init(frame.Payload));
                    var before = State;
                    Publish(s => SonyProtocol.Apply(s, frame));
                    var after = State;
                    if (after.Model != null) model?.TrySetResult(after.Model);
                    if (!ReferenceEquals(before,after)) Reported?.Invoke(frame, after);
                }
            }
        }
        catch (Exception ex) { if (!stop.IsCancellationRequested) Trace.TraceWarning("Sony control disconnected: " + ex.GetType().Name); }
        finally { Dispose(); }
    }
    void Publish(Func<SonyState,SonyState> update)
    {
        SonyState next;
        lock (gate)
        {
            next = update(state);
            if (ReferenceEquals(state, next)) return;
            state = next;
        }
        Changed?.Invoke(next);
    }
    // A write is successful only when a fresh report confirms the requested state.
    internal async Task<bool> Change(byte type, byte[] payload, Func<SonyState,bool> matches, byte[]? query)
    {
        var confirmed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(SonyFrame frame, SonyState s)
        {
            // Do not mistake unrelated notifications or ACKs for confirmation.
            if (frame.Type != type || frame.Payload.Length < 2) return;
            var p = frame.Payload;
            bool relevant = type == SonyFrame.Peripheral
                ? p[0] is 0x37 or 0x39 && p[1] is 0 or 2
                : (p[0] == payload[0] + 1 || query != null && p[0] == query[0] + 1) &&
                  (payload[0] == 0x68 ? p[1] is 0x15 or 0x17 or 0x19 or 0x22 : p[1] == payload[1]);
            if (relevant && matches(s)) confirmed.TrySetResult(true);
        }
        Reported += Observe;
        try
        {
            await Send(type, payload).ConfigureAwait(false);
            if (!confirmed.Task.IsCompleted && query != null) await Send(type, query).ConfigureAwait(false);
            return await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(type == SonyFrame.Peripheral ? 10 : 4), stop.Token).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        finally { Reported -= Observe; }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        transport.Dispose();
        Ended?.Invoke();
    }
}
