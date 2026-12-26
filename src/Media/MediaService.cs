using Windows.Media.Control;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace WinNotch.Media;

internal enum Command { Previous, Toggle, Next, Seek }

internal sealed record Track(string Source = "", string Title = "", string Artist = "", ImageSource? Art = null,
    bool Playing = false, bool Toggle = false, bool Previous = false, bool Next = false, bool Seek = false,
    double Start = 0, double End = 0, double Position = 0, double Rate = 1, long Stamp = 0, int SessionId = 0)
{
    internal double Length => Math.Max(0, End - Start);
    internal double Current => Math.Clamp(Position - Start +
        (Playing ? Stopwatch.GetElapsedTime(Stamp).TotalSeconds * Rate : 0), 0, Length);
}

internal sealed class MediaService(Dispatcher dispatcher) : IDisposable
{
    Manager? manager;
    Session? session;
    Track track = new();
    readonly SemaphoreSlim mutex = new(1,1);
    volatile bool stopped;
    int version, sessionId;
    [Flags] enum Change { Timeline = 1, Metadata = 2, Select = 4, Reset = 8 }
    int pending, failures;
    internal event Action<Track>? Changed;
    internal event Action? CommandFailed;

    internal void Start() => Queue(Change.Reset);
    void Sessions(Manager sender, SessionsChangedEventArgs args) => Queue(Change.Select);
    void Current(Manager sender, CurrentSessionChangedEventArgs args) => Queue(Change.Select);
    void Properties(Session sender, MediaPropertiesChangedEventArgs args) => Queue(Change.Metadata);
    void Timeline(Session sender, TimelinePropertiesChangedEventArgs args) => Queue(Change.Timeline);
    void Playback(Session sender, PlaybackInfoChangedEventArgs args) => Queue(Change.Select);

    void Queue(Change flags)
    {
        if (stopped || Interlocked.Or(ref pending, (int)flags) != 0) return;
        _ = Task.Run(async () =>
        {
            await mutex.WaitAsync();
            try
            {
                var changes = (Change)Interlocked.Exchange(ref pending, 0);
                if (stopped) return;
                await Refresh(changes);
                failures = 0;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning(ex.Message);
                Select(null);
                Publish(new());
                if (failures++ < 2)
                    _ = Task.Delay(1500).ContinueWith(_ => Queue(Change.Reset));
            }
            finally { mutex.Release(); }
        });
    }

    async Task Refresh(Change changes)
    {
        if ((changes & Change.Reset) != 0 || manager == null)
        {
            Disconnect();
            manager = await Manager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            manager.SessionsChanged += Sessions;
            manager.CurrentSessionChanged += Current;
            changes |= Change.Select;
        }
        if ((changes & Change.Select) != 0)
        {
            var next = manager.GetCurrentSession();
            if (next?.GetPlaybackInfo()?.PlaybackStatus != Status.Playing)
                next = manager.GetSessions().FirstOrDefault(s => s.GetPlaybackInfo()?.PlaybackStatus == Status.Playing) ?? next;
            if (next != session)
            {
                Select(next);
                changes |= Change.Metadata;
            }
        }
        if (session == null) { Publish(new()); return; }
        var state = session.GetPlaybackInfo();
        var c = state?.Controls;
        var playing = state?.PlaybackStatus == Status.Playing;
        var t = session.GetTimelineProperties();
        var start = t?.StartTime.TotalSeconds ?? 0;
        var end = t?.EndTime.TotalSeconds ?? 0;
        var pos = t?.Position.TotalSeconds ?? 0;
        var rate = state?.PlaybackRate ?? 1;
        if (playing && t != null && t.LastUpdatedTime.Year > 2000)
            pos += Math.Max(0, (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds) * rate;

        Publish(track with {
            SessionId = sessionId, Source = FriendlyName(session.SourceAppUserModelId),
            Playing = playing, Toggle = c != null && (c.IsPlayPauseToggleEnabled || (playing ? c.IsPauseEnabled : c.IsPlayEnabled)),
            Next = c?.IsNextEnabled == true, Previous = c?.IsPreviousEnabled == true,
            Seek = c?.IsPlaybackPositionEnabled == true && end > start,
            Start = start, End = end, Position = pos, Rate = rate, Stamp = Stopwatch.GetTimestamp()
        });
        if ((changes & Change.Metadata) != 0) _ = ReadMetadata(session, ++version);
    }

    static string FriendlyName(string id)
    {
        var name = id.Split('!')[0].Split('_')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name);
        return name.Split('.').Last();
    }

    // Art retrieval can be much slower than playback commands.
    async Task ReadMetadata(Session owner, int request)
    {
        try
        {
            var data = await owner.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            if (data == null) { await ApplyMetadata(request, "", "", null); return; }
            await ApplyMetadata(request, data.Title, data.Artist, null);
            if (data.Thumbnail == null || request != Volatile.Read(ref version)) return;
            using var stream = await data.Thumbnail.OpenReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            if (stream.Size is 0 or > 8388608) return;
            using var input = stream.AsStreamForRead();
            var art = new BitmapImage();
            art.BeginInit();
            art.CacheOption = BitmapCacheOption.OnLoad;
            art.DecodePixelWidth = 160;
            art.StreamSource = input;
            art.EndInit();
            art.Freeze();
            await ApplyMetadata(request, data.Title, data.Artist, art);
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
    }

    async Task ApplyMetadata(int request, string title, string artist, ImageSource? art)
    {
        await mutex.WaitAsync();
        try
        {
            if (request == version && !stopped)
                Publish(track with { Title = title, Artist = artist, Art = art });
        }
        finally { mutex.Release(); }
    }

    void Publish(Track value)
    {
        track = value;
        dispatcher.InvokeAsync(() => { if (!stopped) Changed?.Invoke(value); });
    }

    internal Task<bool> Send(Command command, int expected, double fraction = 0) => Task.Run(async () =>
    {
        await mutex.WaitAsync();
        try
        {
            if (stopped || session == null || sessionId != expected) return false;
            var controls = session.GetPlaybackInfo()?.Controls;
            var op = command switch
            {
                Command.Previous when track.Previous => session.TrySkipPreviousAsync(),
                Command.Next when track.Next => session.TrySkipNextAsync(),
                Command.Toggle when track.Toggle && controls?.IsPlayPauseToggleEnabled == true => session.TryTogglePlayPauseAsync(),
                Command.Toggle when track.Toggle => track.Playing ? session.TryPauseAsync() : session.TryPlayAsync(),
                Command.Seek when track.Seek => session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(
                    track.Start + Math.Clamp(fraction, 0, 1) * track.Length).Ticks),
                _ => null
            };
            if (op != null && await op.AsTask().WaitAsync(TimeSpan.FromSeconds(3))) return true;
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        finally { mutex.Release(); Queue(Change.Select); }
        _ = dispatcher.InvokeAsync(() => CommandFailed?.Invoke());
        return false;
    });

    void Select(Session? next)
    {
        version++;
        sessionId++;
        if (session != null)
        {
            session.MediaPropertiesChanged -= Properties;
            session.PlaybackInfoChanged -= Playback;
            session.TimelinePropertiesChanged -= Timeline;
        }
        session = next;
        track = new();
        if (next == null) return;
        next.MediaPropertiesChanged += Properties;
        next.PlaybackInfoChanged += Playback;
        next.TimelinePropertiesChanged += Timeline;
    }

    void Disconnect()
    {
        Select(null);
        if (manager == null) return;
        manager.CurrentSessionChanged -= Current;
        manager.SessionsChanged -= Sessions;
        manager = null;
    }

    public void Dispose()
    {
        stopped = true;
        _ = Task.Run(async () =>
        {
            await mutex.WaitAsync();
            try { Disconnect(); }
            finally { mutex.Release(); }
        });
    }
}
