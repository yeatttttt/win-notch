using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WinNotch.Integration;

// Dormant orchestration for a SYNTHETIC SDK fixture only. No production
// socket factory, process discovery, port scan, UI, timer, subscriptions or
// hardware operations. The later real adapter requires a separately reviewed
// official-server attestation, user consent, licensing and device readback.
internal enum OpenRgbSnapshotStatus
{
    Disabled, TargetNotApproved, Busy, Cancelled, Unavailable,
    InvalidResponse, UnsupportedVersion, DeviceListChanged, BudgetExceeded, Observed
}
internal sealed record OpenRgbSnapshot(OpenRgbVersion Version, IReadOnlyList<OpenRgbDeviceObservation> Devices);
internal sealed record OpenRgbSnapshotResult(OpenRgbSnapshotStatus Status, OpenRgbSnapshot? Snapshot = null);

internal sealed class OpenRgbSnapshotReader
{
    internal static readonly TimeSpan MaximumDeadline = TimeSpan.FromSeconds(3);
    internal const int MaximumTotalRead = 8 * 1024 * 1024;
    internal const int MaximumFrames = (int)OpenRgbProtocol.MaxControllers + 2;
    readonly OpenRgbLocalTarget approvedFixture;
    readonly Func<OpenRgbLocalTarget, CancellationToken, Task<Stream>> openFixture;
    readonly TimeSpan deadline;
    readonly int maxTotalRead;
    int busy;

    // There is intentionally no default socket implementation. Only a
    // caller-supplied fixture stream and exact fixture endpoint can be used.
    internal OpenRgbSnapshotReader(OpenRgbLocalTarget approvedFixture,
        Func<OpenRgbLocalTarget, CancellationToken, Task<Stream>> openFixture,
        TimeSpan? deadline = null, int maxTotalRead = MaximumTotalRead)
    {
        if (!approvedFixture.IsValid || approvedFixture.Port == OpenRgbLocalTarget.DocumentedDefaultPort)
            throw new ArgumentException("Invalid synthetic fixture target", nameof(approvedFixture));
        this.approvedFixture = approvedFixture;
        this.openFixture = openFixture ?? throw new ArgumentNullException(nameof(openFixture));
        this.deadline = deadline ?? MaximumDeadline;
        if (this.deadline <= TimeSpan.Zero || this.deadline > MaximumDeadline)
            throw new ArgumentOutOfRangeException(nameof(deadline));
        if (maxTotalRead < OpenRgbProtocol.HeaderBytes || maxTotalRead > MaximumTotalRead)
            throw new ArgumentOutOfRangeException(nameof(maxTotalRead));
        this.maxTotalRead = maxTotalRead;
    }

    internal async Task<OpenRgbSnapshotResult> ReadOnceAsync(bool optedIn,
        string? explicitFixtureTarget, CancellationToken routeStop)
    {
        if (!optedIn) return new(OpenRgbSnapshotStatus.Disabled);
        if (!OpenRgbLocalTarget.TryParse(explicitFixtureTarget, out var target) || target != approvedFixture)
            return new(OpenRgbSnapshotStatus.TargetNotApproved);
        if (routeStop.IsCancellationRequested) return new(OpenRgbSnapshotStatus.Cancelled);
        if (Interlocked.Exchange(ref busy, 1) != 0) return new(OpenRgbSnapshotStatus.Busy);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(routeStop);
            timeout.CancelAfter(deadline);
            CancellationToken stop = timeout.Token;
            stop.ThrowIfCancellationRequested();
            await using Stream stream = await openFixture(target, stop).ConfigureAwait(false);
            if (!stream.CanRead || !stream.CanWrite) throw Failure(OpenRgbSnapshotStatus.Unavailable);
            stop.ThrowIfCancellationRequested();
            var exchange = new Exchange(stream, stop, maxTotalRead);
            OpenRgbVersion version = await exchange.ReadVersionAsync().ConfigureAwait(false);
            uint count = await exchange.ReadCountAsync(version).ConfigureAwait(false);
            var devices = new OpenRgbDeviceObservation[(int)count];
            for (uint index = 0; index < count; index++)
                devices[(int)index] = await exchange.ReadDeviceAsync(version, count, index).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            // A point-in-time read, not a durable identity or permission to write.
            return new(OpenRgbSnapshotStatus.Observed, new(version, Array.AsReadOnly(devices)));
        }
        catch (OperationCanceledException)
        {
            return new(routeStop.IsCancellationRequested ? OpenRgbSnapshotStatus.Cancelled : OpenRgbSnapshotStatus.Unavailable);
        }
        catch (ReadFailure failure)
        {
            return new(routeStop.IsCancellationRequested ? OpenRgbSnapshotStatus.Cancelled : failure.Status);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
            or System.Net.Sockets.SocketException)
        {
            return new(routeStop.IsCancellationRequested ? OpenRgbSnapshotStatus.Cancelled : OpenRgbSnapshotStatus.Unavailable);
        }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    sealed class ReadFailure(OpenRgbSnapshotStatus status) : Exception
    {
        internal OpenRgbSnapshotStatus Status => status;
    }
    static ReadFailure Failure(OpenRgbSnapshotStatus status) => new(status);

    static void RequireObserved(OpenRgbReadStatus status)
    {
        if (status == OpenRgbReadStatus.UnsupportedVersion) throw Failure(OpenRgbSnapshotStatus.UnsupportedVersion);
        if (status != OpenRgbReadStatus.Observed) throw Failure(OpenRgbSnapshotStatus.InvalidResponse);
    }

    sealed class Exchange(Stream stream, CancellationToken stop, int maxTotalRead)
    {
        int totalRead, frames;

        internal async Task<OpenRgbVersion> ReadVersionAsync()
        {
            byte[] response = await ReadReplyAsync(OpenRgbProtocol.VersionQuery()).ConfigureAwait(false);
            try
            {
                RequireObserved(OpenRgbProtocol.ParseVersion(response, out var version));
                return version;
            }
            finally { Array.Clear(response); }
        }
        internal async Task<uint> ReadCountAsync(OpenRgbVersion version)
        {
            if (!OpenRgbProtocol.TryCountQuery(version, out var query)) throw Failure(OpenRgbSnapshotStatus.UnsupportedVersion);
            byte[] response = await ReadReplyAsync(query!).ConfigureAwait(false);
            try
            {
                RequireObserved(OpenRgbProtocol.ParseControllerCount(response, version, out uint count));
                return count;
            }
            finally { Array.Clear(response); }
        }
        internal async Task<OpenRgbDeviceObservation> ReadDeviceAsync(OpenRgbVersion version, uint count, uint index)
        {
            if (!OpenRgbProtocol.TryDeviceQuery(version, count, index, out var query))
                throw Failure(OpenRgbSnapshotStatus.InvalidResponse);
            byte[] response = await ReadReplyAsync(query!).ConfigureAwait(false);
            try
            {
                RequireObserved(OpenRgbProtocol.ParseController(response, version, count, index, out var device));
                return device ?? throw Failure(OpenRgbSnapshotStatus.InvalidResponse);
            }
            finally { Array.Clear(response); }
        }

        // All outgoing vectors come from the three non-mutating core methods.
        // One expected reply at a time; no arbitrary command or retries. A
        // topology notice invalidates the entire in-progress observation.
        async Task<byte[]> ReadReplyAsync(byte[] query)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                await stream.WriteAsync(query.AsMemory(), stop).ConfigureAwait(false);
                await stream.FlushAsync(stop).ConfigureAwait(false);
            }
            finally { Array.Clear(query); }
            byte[] reply = await ReadFrameAsync().ConfigureAwait(false);
            if (OpenRgbProtocol.IsControllerListChanged(reply))
            {
                Array.Clear(reply);
                throw Failure(OpenRgbSnapshotStatus.DeviceListChanged);
            }
            return reply;
        }

        async Task<byte[]> ReadFrameAsync()
        {
            if (++frames > MaximumFrames || maxTotalRead - totalRead < OpenRgbProtocol.HeaderBytes)
                throw Failure(OpenRgbSnapshotStatus.BudgetExceeded);
            byte[] header = new byte[OpenRgbProtocol.HeaderBytes];
            byte[]? frame = null;
            bool handedOff = false;
            try
            {
                await ReadExactlyAsync(header).ConfigureAwait(false);
                // The exact core validates the prefix and payload cap even
                // if the body is not present yet.
                if (OpenRgbProtocol.ReadFrame(header, out _, out _) == OpenRgbFrameStatus.Invalid)
                    throw Failure(OpenRgbSnapshotStatus.InvalidResponse);
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
                // No allocation from an unchecked peer length.
                if (length > OpenRgbProtocol.MaxPayloadBytes)
                    throw Failure(OpenRgbSnapshotStatus.InvalidResponse);
                if (length > (uint)(maxTotalRead - totalRead))
                    throw Failure(OpenRgbSnapshotStatus.BudgetExceeded);
                frame = new byte[OpenRgbProtocol.HeaderBytes + (int)length];
                header.CopyTo(frame, 0);
                if (length != 0)
                    await ReadExactlyAsync(frame.AsMemory(OpenRgbProtocol.HeaderBytes)).ConfigureAwait(false);
                if (OpenRgbProtocol.ReadFrame(frame, out _, out int used) != OpenRgbFrameStatus.Complete || used != frame.Length)
                    throw Failure(OpenRgbSnapshotStatus.InvalidResponse);
                stop.ThrowIfCancellationRequested();
                handedOff = true;
                return frame;
            }
            finally
            {
                Array.Clear(header);
                if (!handedOff && frame is not null) Array.Clear(frame);
            }
        }

        async Task ReadExactlyAsync(Memory<byte> buffer)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                stop.ThrowIfCancellationRequested();
                int n = await stream.ReadAsync(buffer[read..], stop).ConfigureAwait(false);
                if (n <= 0 || n > buffer.Length - read) throw Failure(OpenRgbSnapshotStatus.Unavailable);
                read += n;
                totalRead += n;
                if (totalRead > maxTotalRead) throw Failure(OpenRgbSnapshotStatus.BudgetExceeded);
            }
        }
    }
}
