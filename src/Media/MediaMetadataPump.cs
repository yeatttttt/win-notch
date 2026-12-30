using System.Threading;
using ImageSource=System.Windows.Media.ImageSource;

namespace WinNotch.Media;

// GSMTC exposes presentation fields, not a guaranteed stable media item ID.
// Compare all reported identifying fields, never title alone.
internal sealed record MediaIdentity(string Title="",string Artist="",string Subtitle="",string Album="",string AlbumArtist="",
    long TrackNumber=0,long AlbumTrackCount=0,string PlaybackType="",string Genres="",bool ConfirmedEmpty=false)
{
    internal bool Identified=>Title.Length!=0||Artist.Length!=0||Subtitle.Length!=0||Album.Length!=0||AlbumArtist.Length!=0||TrackNumber!=0;
    static bool Different(string a,string b)=>a.Length!=0&&b.Length!=0&&!string.Equals(a,b,StringComparison.Ordinal);
    static bool Different(long a,long b)=>a!=0&&b!=0&&a!=b;
    static string Known(string old,string next)=>next.Length!=0?next:old;
    // A provider dropping an optional field is not evidence of a replacement.
    // Contradictory reported facts are. This is a presentation revision only,
    // never a claim of identity when fields are absent/equal across two items.
    internal bool Contradicts(MediaIdentity next)=>ConfirmedEmpty!=next.ConfirmedEmpty||
        Different(Title,next.Title)||Different(Artist,next.Artist)||Different(Subtitle,next.Subtitle)||
        Different(Album,next.Album)||Different(AlbumArtist,next.AlbumArtist)||Different(TrackNumber,next.TrackNumber)||
        Different(AlbumTrackCount,next.AlbumTrackCount)||Different(PlaybackType,next.PlaybackType)||Different(Genres,next.Genres);
    internal MediaIdentity MergeKnown(MediaIdentity next)=>new(Known(Title,next.Title),Known(Artist,next.Artist),Known(Subtitle,next.Subtitle),
        Known(Album,next.Album),Known(AlbumArtist,next.AlbumArtist),next.TrackNumber!=0?next.TrackNumber:TrackNumber,
        next.AlbumTrackCount!=0?next.AlbumTrackCount:AlbumTrackCount,Known(PlaybackType,next.PlaybackType),Known(Genres,next.Genres),next.ConfirmedEmpty);
}
internal sealed record MediaMetadata(MediaIdentity Identity,Func<CancellationToken,Task<ImageSource?>>? ReadCover=null);

// Used by the actual service under its state lock and by detached fixtures.
internal sealed class MediaMetadataProjection
{
    MediaIdentity? identity,observed;
    long revision;
    internal void Reset(){identity=observed=null;revision=0;}
    internal Track Observe(Track track,MediaIdentity next)
    {
        observed=next;
        if(identity!=null&&!identity.Contradicts(next))
        {
            identity=identity.MergeKnown(next);
            // Preserve the last verified information when the provider omits
            // optional fields, not invent a new presentation or blank its art.
            return track with{Title=identity.Title,Artist=identity.Artist};
        }
        identity=next;
        return track with{Title=next.Title,Artist=next.Artist,Art=null,ContentRevision=++revision};
    }
    internal Track Finish(Track track,MediaIdentity expected,ImageSource? art)=>
        observed==expected&&!ReferenceEquals(track.Art,art)?track with{Art=art}:track;
}

// One metadata worker and only the latest pending request. Never hold the
// transport mutex while obtaining provider metadata or opening/decoding art.
internal sealed class MediaMetadataPump(Func<int,MediaIdentity,Task<bool?>> observe,
    Func<int,MediaIdentity,ImageSource?,Task> finish,Func<bool> seekSettling,Func<CancellationToken,Task>? waitForSettle=null):IDisposable
{
    sealed record Job(int Version,Func<CancellationToken,Task<MediaMetadata?>> Read);
    readonly object gate=new();
    readonly CancellationTokenSource stop=new();
    Job? pending,current;
    bool running,disposed;
    TaskCompletionSource? idle;
    internal Task WhenIdle{get{lock(gate)return idle?.Task??Task.CompletedTask;}}
    internal void Queue(int version,Func<CancellationToken,Task<MediaMetadata?>> read)
    {
        lock(gate)
        {
            if(disposed)return;
            current=pending=new Job(version,read);
            if(running)return;
            running=true;idle=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _=Task.Run(Drain);
    }
    internal void Invalidate(){lock(gate){current=null;pending=null;}}
    bool Current(Job job){lock(gate)return !disposed&&ReferenceEquals(current,job);}
    async Task Drain()
    {
        while(true)
        {
            Job job;
            lock(gate)
            {
                if(pending==null){current=null;running=false;idle!.TrySetResult();return;}
                job=pending;pending=null;
            }
            try{await Process(job,stop.Token).ConfigureAwait(false);}
            catch(OperationCanceledException) when(stop.IsCancellationRequested){}
            catch(Exception ex){Trace.TraceWarning("Media metadata: "+ex.GetType().Name);}
        }
    }
    static async Task<(bool Success,MediaMetadata? Value)> Read(Job job,CancellationToken token)
    {
        try{return (true,await job.Read(token).ConfigureAwait(false));}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception ex){Trace.TraceWarning("Media properties: "+ex.GetType().Name);return (false,null);}
    }
    static async Task<ImageSource?> Art(MediaMetadata metadata,CancellationToken token)
    {
        try{return metadata.ReadCover==null?null:await metadata.ReadCover(token).ConfigureAwait(false);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception ex){Trace.TraceWarning("Media art: "+ex.GetType().Name);return null;}
    }
    async Task Delay(CancellationToken token)=>await (waitForSettle?.Invoke(token)??Task.Delay(450,token)).ConfigureAwait(false);
    async Task Process(Job job,CancellationToken token)
    {
        if(!Current(job))return;
        var read=await Read(job,token).ConfigureAwait(false);
        if(!Current(job)||!read.Success)return;
        bool retried=false;
        if(read.Value==null||!read.Value.Identity.Identified)
        {
            // A null/unidentified response is not evidence of a replacement.
            // Re-read once. Persistent absence is reported unavailable, not
            // an indefinitely retained previous title. A real anonymous
            // thumbnail can still be displayed without inventing metadata.
            retried=true;await Delay(token).ConfigureAwait(false);
            if(!Current(job))return;
            read=await Read(job,token).ConfigureAwait(false);
            if(!Current(job))return;
        }
        var metadata=read.Value is { Identity.Identified:true } known?known:
            new MediaMetadata(new MediaIdentity(ConfirmedEmpty:true),read.Success?read.Value?.ReadCover:null);
        bool? retained=await observe(job.Version,metadata.Identity).ConfigureAwait(false);
        if(!retained.HasValue||!Current(job))return;
        ImageSource? art=null;
        if(!retried&&retained.Value&&seekSettling())
        {
            // Same presentation during a real seek: do not publish temporary
            // provider artwork until a short settle/readback. A different
            // identity already cleared old art above, independent of seeks.
            retried=true;await Delay(token).ConfigureAwait(false);
            if(!Current(job))return;
            read=await Read(job,token).ConfigureAwait(false);
            if(!Current(job)||!read.Success)return;
            if(read.Value is {Identity.Identified:true} identified)
            {
                metadata=identified;
                retained=await observe(job.Version,metadata.Identity).ConfigureAwait(false);
                if(!retained.HasValue||!Current(job))return;
            }
            else{await finish(job.Version,metadata.Identity,null).ConfigureAwait(false);return;}
        }
        art=await Art(metadata,token).ConfigureAwait(false);
        if(!Current(job))return;
        if(!retried&&retained.Value&&(art==null||seekSettling()))
        {
            // Same verified presentation with unavailable cover or a seek
            // which began DURING decoding. Retain the old cover through one
            // bounded readback, never publish a transient decode or retry forever.
            await Delay(token).ConfigureAwait(false);
            if(!Current(job))return;
            read=await Read(job,token).ConfigureAwait(false);
            if(!Current(job))return;
            if(!read.Success){await finish(job.Version,metadata.Identity,null).ConfigureAwait(false);return;}
            if(read.Value is {Identity.Identified:true} identified)
            {
                metadata=identified;
                retained=await observe(job.Version,metadata.Identity).ConfigureAwait(false);
                if(!retained.HasValue||!Current(job))return;
                art=await Art(metadata,token).ConfigureAwait(false);
                if(!Current(job))return;
            }
            else art=null;
        }
        await finish(job.Version,metadata.Identity,art).ConfigureAwait(false);
    }
    public void Dispose()
    {
        lock(gate){if(disposed)return;disposed=true;pending=current=null;}
        stop.Cancel();
        // Drain can still be unwinding cancellation; do not dispose its CTS
        // until the active worker conclusively releases it.
        _=WhenIdle.ContinueWith(_=>stop.Dispose(),TaskScheduler.Default);
    }
}

// Same short admission lock is used by provider event invalidation and
// metadata projection + publication. It never encloses provider or transport
// awaits, nor a user/dispatcher callback. The admission order is explicit.
internal sealed class MediaPublicationEpoch
{
    readonly object gate=new();
    int generation;
    internal int Advance(Action<int>? admit=null)
    {
        lock(gate){int next=++generation;admit?.Invoke(next);return next;}
    }
    internal T IfCurrent<T>(int expected,T rejected,Func<T> apply)
    {lock(gate)return generation==expected?apply():rejected;}
    internal void Current(Action<int> apply){lock(gate)apply(generation);}
    internal bool IsCurrent(int expected){lock(gate)return generation==expected;}
}

// One queued dispatcher callback, one latest snapshot. Busy UI cannot retain
// an unbounded sequence of playback snapshots/decoded artwork.
internal sealed class LatestMediaDelivery<T>(Action<Action> enqueue,Action<T> deliver)
{
    readonly object gate=new();
    T latest=default!;
    bool queued,closed;
    internal void Offer(T value)
    {
        lock(gate){if(closed)return;latest=value;if(queued)return;queued=true;}
        enqueue(Drain);
    }
    void Drain()
    {
        T value;
        lock(gate){if(closed)return;value=latest;latest=default!;queued=false;}
        deliver(value);
    }
    internal void Close(){lock(gate){closed=true;latest=default!;}}
}
