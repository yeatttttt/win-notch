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
    double Start = 0, double End = 0, double Position = 0, double Rate = 1, long Stamp = 0, int SessionId = 0, long ContentRevision = 0)
{
    internal bool MatchesPresentation(int session,long revision)=>SessionId==session&&ContentRevision==revision;
    internal double Length => Math.Max(0, End - Start);
    internal double Current => Math.Clamp(Position - Start +
        (Playing ? Stopwatch.GetElapsedTime(Stamp).TotalSeconds * Rate : 0), 0, Length);
}

internal sealed class MediaService : IDisposable
{
    readonly Dispatcher dispatcher;
    readonly MediaMetadataProjection presentation=new();
    readonly MediaMetadataPump metadata;
    readonly MediaPublicationEpoch epoch=new();
    readonly LatestMediaDelivery<(int Generation,Track Snapshot)> delivery;
    long lastSeek;
    internal MediaService(Dispatcher dispatcher)
    {
        this.dispatcher=dispatcher;
        metadata=new(ObserveMetadata,FinishMetadata,SeekSettling);
        delivery=new(action=>dispatcher.InvokeAsync(action),value=>
        {
            // Reject a queued old-generation delivery; never run WPF/user
            // callbacks under the short epoch admission lock.
            if(!stopped&&epoch.IsCurrent(value.Generation))Changed?.Invoke(value.Snapshot);
        });
    }
    bool SeekSettling()
    {long stamp=Volatile.Read(ref lastSeek);return stamp!=0&&Stopwatch.GetElapsedTime(stamp)<TimeSpan.FromMilliseconds(450);}
    Manager? manager;
    Session? session;
    Track track = new();
    readonly SemaphoreSlim mutex = new(1,1);
    volatile bool stopped;
    int sessionId;
    [Flags] enum Change { Timeline = 1, Metadata = 2, Select = 4, Reset = 8 }
    int pending, failures;
    internal event Action<Track>? Changed;
    internal event Action? CommandFailed;

    internal void Start() => Queue(Change.Reset);
    void Sessions(Manager sender, SessionsChangedEventArgs args) => Queue(Change.Select);
    void Current(Manager sender, CurrentSessionChangedEventArgs args) => Queue(Change.Select);
    void Properties(Session sender, MediaPropertiesChangedEventArgs args)
    {
        if(stopped)return;
        // Invalidate immediately on provider event, before a queued Refresh
        // can acquire the transport mutex. An older cover completion must not
        // win the mutex race and publish ahead of this newer observation.
        epoch.Advance(_=>metadata.Invalidate());Queue(Change.Metadata);
    }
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

        // Establish the requested generation before publishing timeline.
        // If a newer event wins before the job is queued, its own Refresh
        // will enqueue it. Playback-only updates retain the current epoch.
        int? requested=(changes&Change.Metadata)!=0?epoch.Advance(_=>metadata.Invalidate()):null;
        Publish(track with {
            SessionId = sessionId, Source = FriendlyName(session.SourceAppUserModelId),
            Playing = playing, Toggle = c != null && (c.IsPlayPauseToggleEnabled || (playing ? c.IsPauseEnabled : c.IsPlayEnabled)),
            Next = c?.IsNextEnabled == true, Previous = c?.IsPreviousEnabled == true,
            Seek = c?.IsPlaybackPositionEnabled == true && end > start,
            Start = start, End = end, Position = pos, Rate = rate, Stamp = Stopwatch.GetTimestamp()
        });
        if(requested.HasValue)
        {
            var owner=session;int request=requested.Value;
            _=epoch.IfCurrent(request,false,()=>{metadata.Queue(request,token=>ReadMetadata(owner,token));return true;});
        }
    }

    static string FriendlyName(string id)
    {
        var name = id.Split('!')[0].Split('_')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name);
        return name.Split('.').Last();
    }

    // Provider operations are individually bounded. Cancellation also asks
    // WinRT to cancel native work; a badly behaved external provider may not
    // honor it. No provider work is awaited under the transport state mutex.
    static async Task<MediaMetadata?> ReadMetadata(Session owner,CancellationToken token)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(TimeSpan.FromSeconds(5));
        var data=await owner.TryGetMediaPropertiesAsync().AsTask(limit.Token);
        if(data==null)return null;
        var identity=new MediaIdentity(data.Title??"",data.Artist??"",data.Subtitle??"",data.AlbumTitle??"",data.AlbumArtist??"",
            data.TrackNumber,data.AlbumTrackCount,data.PlaybackType?.ToString()??"",string.Join("\u001f",data.Genres??[]));
        var thumbnail=data.Thumbnail;
        if(thumbnail==null)return new(identity);
        return new(identity,async cancellation=>
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var stream=await thumbnail.OpenReadAsync().AsTask(timeout.Token);
            if(stream.Size is 0 or >8388608)return null;
            using var input=stream.AsStreamForRead();
            var art=new BitmapImage();
            art.BeginInit();art.CacheOption=BitmapCacheOption.OnLoad;art.DecodePixelWidth=160;art.StreamSource=input;art.EndInit();
            cancellation.ThrowIfCancellationRequested();art.Freeze();return art;
        });
    }

    async Task<bool?> ObserveMetadata(int request,MediaIdentity identity)
    {
        await mutex.WaitAsync();
        try
        {
            return epoch.IfCurrent<bool?>(request,null,()=>
            {
                if(stopped)return null;
                var next=presentation.Observe(track,identity);
                if(next!=track)Publish(next);
                return next.Art!=null;
            });
        }
        finally{mutex.Release();}
    }
    async Task FinishMetadata(int request,MediaIdentity identity,ImageSource? art)
    {
        await mutex.WaitAsync();
        try
        {
            _=epoch.IfCurrent(request,false,()=>
            {
                if(stopped)return false;
                var next=presentation.Finish(track,identity,art);
                if(next!=track)Publish(next);
                return true;
            });
        }
        finally{mutex.Release();}
    }

    void Publish(Track value)
    {epoch.Current(generation=>{track=value;delivery.Offer((generation,value));});}

    // A queued scrub for proven old presentation cannot seek its replacement
    // inside the same GSMTC session. No claim of a provider-level track ID.
    internal Task<bool> Send(Command command, int expected, double fraction = 0,long? expectedContentRevision=null) => Task.Run(async () =>
    {
        await mutex.WaitAsync();
        try
        {
            if (stopped || session == null || sessionId != expected ||
                (command==Command.Seek&&expectedContentRevision.HasValue&&!track.MatchesPresentation(expected,expectedContentRevision.Value)))return false;
            if(command==Command.Seek&&track.Seek)Volatile.Write(ref lastSeek,Stopwatch.GetTimestamp());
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
        if(!stopped)_ = dispatcher.InvokeAsync(() => {if(!stopped)CommandFailed?.Invoke();});
        return false;
    });

    void Select(Session? next)
    {
        epoch.Advance(_=>metadata.Invalidate());presentation.Reset();Volatile.Write(ref lastSeek,0);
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
        stopped = true;metadata.Dispose();delivery.Close();
        _ = Task.Run(async () =>
        {
            await mutex.WaitAsync();
            try { Disconnect(); }
            finally { mutex.Release(); }
        });
    }
}
