using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Media;
using Brushes=System.Windows.Media.Brushes;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Color=System.Windows.Media.Color;

internal static class MediaMetadataCheck
{
    static int checks;
    static void Check(bool ok,string label)
    {if(!ok)throw new InvalidOperationException("Media metadata: "+label);checks++;Console.WriteLine("OK media metadata "+label);}
    static void Wait(Task task)=>task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    static ImageSource Cover(Color color)
    {
        var drawing=new GeometryDrawing(new SolidColorBrush(color),null,new RectangleGeometry(new Rect(0,0,48,48)));
        var art=new DrawingImage(drawing);art.Freeze();return art;
    }
    sealed class Fixture:IDisposable
    {
        readonly object gate=new();
        readonly MediaMetadataProjection projection=new();
        readonly MediaMetadataPump pump;
        Track track=new(Source:"Synthetic",SessionId:1,Playing:true,Seek:true,End:240);
        readonly MediaPublicationEpoch epoch=new();
        bool closed;
        internal bool SeekSettling;
        internal Func<CancellationToken,Task> Delay=_=>Task.CompletedTask;
        internal int Reads,ActiveReads,PeakReads;
        readonly List<Track> published=[];
        internal Fixture()=>pump=new(Observe,Finish,()=>SeekSettling,token=>Delay(token));
        internal Track Current{get{lock(gate)return track;}}
        internal Track[] Published{get{lock(gate)return published.ToArray();}}
        internal Task Idle=>pump.WhenIdle;
        void Publish(Track next){if(next==track)return;track=next;published.Add(next);}
        Task<bool?> Observe(int request,MediaIdentity metadata)
        {
            lock(gate)
            {
                return Task.FromResult(epoch.IfCurrent<bool?>(request,null,()=>
                {if(closed)return null;Publish(projection.Observe(track,metadata));return track.Art!=null;}));
            }
        }
        Task Finish(int request,MediaIdentity identity,ImageSource? art)
        {lock(gate){_=epoch.IfCurrent(request,false,()=>{if(closed)return false;Publish(projection.Finish(track,identity,art));return true;});}return Task.CompletedTask;}
        internal void Submit(Func<CancellationToken,Task<MediaMetadata?>> read)
        {
            epoch.Advance(request=>
            {
                pump.Queue(request,async token=>
                {
                    Interlocked.Increment(ref Reads);int active=Interlocked.Increment(ref ActiveReads);
                    lock(gate)PeakReads=Math.Max(active,PeakReads);
                    try{return await read(token).ConfigureAwait(false);}
                    finally{Interlocked.Decrement(ref ActiveReads);}
                });
            });
        }
        internal void Submit(MediaIdentity identity,ImageSource? cover)=>Submit(_=>Task.FromResult<MediaMetadata?>(new(identity,_=>Task.FromResult(cover))));
        internal void InvalidateEvent()=>epoch.Advance(_=>pump.Invalidate());
        internal void ResetSession()
        {lock(gate){epoch.Advance(_=>pump.Invalidate());projection.Reset();Publish(new Track(Source:"Next",SessionId:track.SessionId+1));}}
        public void Dispose()
        {lock(gate){if(closed)return;closed=true;epoch.Advance(_=>pump.Invalidate());}pump.Dispose();}
    }

    internal static void Run()
    {
        checks=0;
        var a=new MediaIdentity("Same title","Artist","Subtitle","Album A","Album artist",1,12,"Music","Genre");
        var b=a with{Album="Album B",TrackNumber=2};
        var artA=Cover(Colors.SteelBlue);var artB=Cover(Colors.DarkOrange);var icon=Cover(Colors.Purple);
        Track sameDuringRead,changedDuringRead,ready;
        using(var f=new Fixture())
        {
            f.Submit(a,artA);Wait(f.Idle);
            ready=f.Current;
            Check(ReferenceEquals(ready.Art,artA)&&ready.ContentRevision==1,"first actual presentation produces frozen cover");
            int initial=f.Published.Length;
            var entered=Signal();var hold=new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Submit(_=>Task.FromResult<MediaMetadata?>(new(a,async token=>{entered.TrySetResult();return await hold.Task.WaitAsync(token);})));
            Wait(entered.Task);sameDuringRead=f.Current;
            Check(ReferenceEquals(sameDuringRead.Art,artA)&&f.Published.Skip(initial).All(t=>t.Art!=null),
                "same presentation keeps visible cover while native metadata thumbnail is pending (no null publication)");
            hold.SetResult(artA);Wait(f.Idle);
            Check(f.Current.ContentRevision==ready.ContentRevision&&ReferenceEquals(f.Current.Art,artA),"identical metadata refresh preserves content revision and cover");
            var partial=a with{Album="",AlbumArtist="",TrackNumber=0,AlbumTrackCount=0,Genres=""};
            f.Submit(partial,artA);Wait(f.Idle);
            Check(f.Current.ContentRevision==ready.ContentRevision&&ReferenceEquals(f.Current.Art,artA)&&f.Current.Title==a.Title,
                "missing optional identity fields do not fabricate new content generation or blank known art");

            var changed=Signal();var changedHold=new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Submit(_=>Task.FromResult<MediaMetadata?>(new(b,async token=>{changed.TrySetResult();return await changedHold.Task.WaitAsync(token);})));
            Wait(changed.Task);changedDuringRead=f.Current;
            Check(changedDuringRead.Title==a.Title&&changedDuringRead.Art==null&&!changedDuringRead.MatchesPresentation(ready.SessionId,ready.ContentRevision),
                "same title but changed album/track clears previous cover and advances content generation before art arrives");
            changedHold.SetResult(artB);Wait(f.Idle);Check(ReferenceEquals(f.Current.Art,artB),"new identity receives only its own art");

            int reads=f.Reads;int calls=0;int beforeRetry=f.Published.Length;f.Submit(_=>Task.FromResult<MediaMetadata?>(
                new(b, _=>Task.FromResult<ImageSource?>(Interlocked.Increment(ref calls)==1?null:artB))));
            Wait(f.Idle);
            Check(f.Reads==reads+2&&ReferenceEquals(f.Current.Art,artB)&&calls==2&&f.Published.Skip(beforeRetry).All(t=>t.Art!=null),"temporary missing thumbnail gets exactly one retry without blanking known cover");
            reads=f.Reads;f.Submit(b,null);Wait(f.Idle);
            Check(f.Reads==reads+2&&f.Current.Art==null&&f.Current.Title==b.Title,"confirmed unavailable thumbnail eventually renders honest fallback, bounded retry");
            f.Submit(b,artB);Wait(f.Idle);
            reads=f.Reads;int retryFailure=0;f.Submit(_=>Interlocked.Increment(ref retryFailure)==1
                ?Task.FromResult<MediaMetadata?>(new(b)) :Task.FromException<MediaMetadata?>(new IOException("fixture read unavailable")));
            Wait(f.Idle);Check(f.Reads==reads+2&&f.Current.Art==null&&f.Current.Title==b.Title,"missing cover followed by failed retry does not retain stale image indefinitely");
            f.Submit(b,artB);Wait(f.Idle);
            reads=f.Reads;int nullReplies=0;f.Submit(_=>Task.FromResult<MediaMetadata?>(
                Interlocked.Increment(ref nullReplies)==1?null:new(b,_=>Task.FromResult<ImageSource?>(artB))));
            Wait(f.Idle);Check(f.Reads==reads+2&&ReferenceEquals(f.Current.Art,artB),"transient null provider metadata retries without replacing same presentation");
            f.Submit(_=>Task.FromResult<MediaMetadata?>(null));Wait(f.Idle);
            Check(f.Current.Title==""&&f.Current.Art==null,"confirmed absent metadata clears old title and art");
        }

        using(var f=new Fixture())
        {
            f.Submit(a,artA);Wait(f.Idle);
            var settling=Signal();var go=Signal();f.SeekSettling=true;
            f.Delay=async token=>{settling.TrySetResult();await go.Task.WaitAsync(token);};
            int read=0,transientDecodes=0;f.Submit(_=>{int attempt=Interlocked.Increment(ref read);return Task.FromResult<MediaMetadata?>(new(a,_=>{if(attempt==1)Interlocked.Increment(ref transientDecodes);return Task.FromResult<ImageSource?>(attempt==1?icon:artA);}));});
            Wait(settling.Task);
            Check(ReferenceEquals(f.Current.Art,artA),"same identity seek guard keeps previous artwork through settle interval");
            // First payload was never decoded, the explicit readback is current.
            go.SetResult();Wait(f.Idle);Check(ReferenceEquals(f.Current.Art,artA)&&read==2&&transientDecodes==0&&f.Published.All(t=>!ReferenceEquals(t.Art,icon)),"transient seek artwork is not decoded or published before settled same-identity readback");
            // Real subsequent seek, same presentation, provider changed transiently.
            var before=f.Published.Length;f.Delay=_=>Task.CompletedTask;
            f.Submit(a,icon);Wait(f.Idle);
            Check(f.Published.Skip(before).All(t=>t.Art!=null)&&f.Current.ContentRevision==1&&ReferenceEquals(f.Current.Art,icon),"settled same-presentation art replacement is real, never emits empty artwork or changes content revision");
            f.SeekSettling=false;f.Submit(a,artA);Wait(f.Idle);
            var decodeStarted=Signal();var decode=new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);int lateReads=0;
            f.Submit(_=>{int attempt=Interlocked.Increment(ref lateReads);return Task.FromResult<MediaMetadata?>(new(a,async token=>{if(attempt!=1)return artA;decodeStarted.TrySetResult();return await decode.Task.WaitAsync(token);}));});
            Wait(decodeStarted.Task);f.SeekSettling=true;int beforeLate=f.Published.Length;decode.SetResult(icon);Wait(f.Idle);
            Check(lateReads==2&&ReferenceEquals(f.Current.Art,artA)&&f.Published.Skip(beforeLate).All(t=>!ReferenceEquals(t.Art,icon)),
                "seek beginning during cover decode also retains current cover until bounded readback");
        }

        using(var f=new Fixture())
        {
            f.Submit(a,artA);Wait(f.Idle);
            int reads=f.Reads;var started=Signal();var release=new TaskCompletionSource<MediaMetadata?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Submit(async token=>{started.TrySetResult();return await release.Task.WaitAsync(token);});Wait(started.Task);
            for(int i=0;i<500;i++)f.Submit(b,artB);
            f.Submit(a,artA);
            Check(f.Reads==reads+1&&f.PeakReads==1,"held provider read plus 500 events keeps one in-flight and one latest pending only");
            release.SetResult(new(b,_=>Task.FromResult<ImageSource?>(artB)));Wait(f.Idle);
            Check(f.Reads==reads+2&&f.PeakReads==1&&ReferenceEquals(f.Current.Art,artA)&&f.Current.ContentRevision==1,
                "latest A replaces all queued B metadata; stale delayed response never publishes");

            var oldArtStarted=Signal();var oldArt=new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Submit(_=>Task.FromResult<MediaMetadata?>(new(a,async token=>{oldArtStarted.TrySetResult();return await oldArt.Task.WaitAsync(token);})));
            Wait(oldArtStarted.Task);f.InvalidateEvent();oldArt.SetResult(icon);Wait(f.Idle);
            Check(ReferenceEquals(f.Current.Art,artA)&&f.Published.All(t=>!ReferenceEquals(t.Art,icon)),"provider event invalidates old cover before queued refresh starts");
            var startedArt=Signal();var releaseArt=new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Submit(_=>Task.FromResult<MediaMetadata?>(new(b,async token=>{startedArt.TrySetResult();return await releaseArt.Task.WaitAsync(token);})));
            Wait(startedArt.Task);Check(f.Current.Art==null&&f.Current.ContentRevision==2,"confirmed B clears A while B cover decode is pending");
            f.ResetSession();f.Submit(a,artA);
            releaseArt.SetResult(artB);Wait(f.Idle);
            Check(f.Current.SessionId==2&&f.Current.ContentRevision==1&&ReferenceEquals(f.Current.Art,artA)&&f.Published.All(t=>!ReferenceEquals(t.Art,artB)),
                "session A-B-A reset invalidates late prior cover before decode completion");
            f.ResetSession();Check(f.Current.Art==null&&f.Current.Title==""&&f.Current.ContentRevision==0,"session loss cannot retain old art or metadata");
        }

        using(var f=new Fixture())
        {
            var entered=Signal();f.Submit(async token=>{entered.TrySetResult();await Task.Delay(Timeout.Infinite,token);return null;});
            Wait(entered.Task);int published=f.Published.Length;f.Dispose();Wait(f.Idle);
            Check(f.Published.Length==published&&f.ActiveReads==0,"dispose cancels fake provider and suppresses late publication");
        }

        using(var f=new Fixture())
        {
            f.Submit(a,artA);Wait(f.Idle);int reads=f.Reads;
            f.Submit(new MediaIdentity(PlaybackType:"Music"),null);Wait(f.Idle);
            Check(f.Reads==reads+2&&f.Current.Title==""&&f.Current.Artist==""&&f.Current.Art==null,
                "two successful wholly unidentified metadata replies settle to honest unavailable title and art");
            f.Submit(a,artA);Wait(f.Idle);int initial=0;
            f.Submit(_=>Interlocked.Increment(ref initial)==1?Task.FromResult<MediaMetadata?>(new(new MediaIdentity())):
                Task.FromException<MediaMetadata?>(new IOException("fixture absent retry unavailable")));
            Wait(f.Idle);Check(f.Current.Title==""&&f.Current.Art==null&&initial==2,"unidentified response followed by failed retry does not retain prior title indefinitely");
            f.Submit(new MediaIdentity(PlaybackType:"Music"),icon);Wait(f.Idle);
            Check(f.Current.Title==""&&f.Current.Artist==""&&ReferenceEquals(f.Current.Art,icon),"anonymous verified thumbnail is usable without falsely inventing item title");
        }

        // Force both linearization orderings through the actual production
        // epoch lock, not through the shared fixture state lock.
        var ordering=new List<string>();var admission=new MediaPublicationEpoch();
        int old=admission.Advance();var publishEntered=Signal();var publishRelease=Signal();var eventAttempted=Signal();
        var publish=Task.Run(()=>admission.IfCurrent(old,false,()=>
        {publishEntered.TrySetResult();Wait(publishRelease.Task);ordering.Add("old publish");return true;}));
        Wait(publishEntered.Task);
        var invalidated=Task.Run(()=>{eventAttempted.TrySetResult();admission.Advance(_=>ordering.Add("event invalidated"));});
        Wait(eventAttempted.Task);publishRelease.SetResult();Wait(publish);Wait(invalidated);
        Check(publish.Result&&ordering.SequenceEqual(["old publish","event invalidated"]),
            "publication admitted before provider event linearizes entirely before event invalidation");
        ordering.Clear();old=admission.Advance();var eventEntered=Signal();var eventRelease=Signal();var oldAttempted=Signal();
        var eventFirst=Task.Run(()=>admission.Advance(_=>{eventEntered.TrySetResult();Wait(eventRelease.Task);ordering.Add("event invalidated");}));
        Wait(eventEntered.Task);
        var stalePublish=Task.Run(()=>{oldAttempted.TrySetResult();return admission.IfCurrent(old,false,()=>{ordering.Add("old publish");return true;});});
        Wait(oldAttempted.Task);eventRelease.SetResult();Wait(eventFirst);Wait(stalePublish);
        Check(!stalePublish.Result&&ordering.SequenceEqual(["event invalidated"]),
            "provider event admitted first rejects older projection and publication across forced interleave");

        var callbackQueue=new Queue<Action>();var accepted=new List<Track>();var publicationEpoch=new MediaPublicationEpoch();
        var stampedDelivery=new LatestMediaDelivery<(int Generation,Track Snapshot)>(callbackQueue.Enqueue,
            value=>{if(publicationEpoch.IsCurrent(value.Generation))accepted.Add(value.Snapshot);});
        int oldEpoch=publicationEpoch.Advance();stampedDelivery.Offer((oldEpoch,ready));
        int newEpoch=publicationEpoch.Advance();callbackQueue.Dequeue()();
        Check(accepted.Count==0,"queued old-generation UI delivery is rejected immediately after provider invalidation");
        stampedDelivery.Offer((newEpoch,ready with{Position=55}));callbackQueue.Dequeue()();
        Check(accepted.Count==1&&accepted.Single().Position==55,"current generation UI delivery remains reachable after invalidation");

        var callbacks=new Queue<Action>();var delivered=new List<Track>();var delivery=new LatestMediaDelivery<Track>(callbacks.Enqueue,delivered.Add);
        for(int i=0;i<1000;i++)delivery.Offer(ready with{Position=i,Art=(i%2==0?artA:artB)});
        Check(callbacks.Count==1&&delivered.Count==0,"blocked UI retains one dispatcher callback for 1000 updates");
        callbacks.Dequeue()();Check(delivered.Count==1&&delivered.Single().Position==999,"dispatch delivers only most recent playback snapshot");
        delivery.Offer(ready);delivery.Close();callbacks.Dequeue()();Check(delivered.Count==1,"closed dispatcher delivery suppresses queued callback");

        // Actual detached native Player, using the exact projection outputs,
        // never a fabricated browser playback. No Windows/media calls.
        Directory.CreateDirectory("artifacts");
        foreach(bool english in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
            var player=new Player();root.Child=player;player.ConfigureSectionFirst(true);player.Width=288;
            VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
            void Render(Track snapshot,string state)
            {
                player.Display(snapshot);root.Measure(new Size(player.Width+20,player.Height+20));root.Arrange(new Rect(0,0,player.Width+20,player.Height+20));root.UpdateLayout();
                var bitmap=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
                bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output=File.Create($"artifacts/parallel-media-metadata-{(english?"en":"ru")}-{state}-{dpi*100:0}.png");png.Save(output);
            }
            Render(sameDuringRead,"held-same");
            Check(ReferenceEquals(player.Cover.ImageSource,artA)&&player.ParallelCoverFallback.Visibility==Visibility.Collapsed,
                "actual WPF player retains cover while same presentation is pending "+dpi);
            Render(changedDuringRead,"changed");
            Check(player.Cover.ImageSource==null&&player.ParallelCoverFallback.Visibility==Visibility.Visible&&player.Title.Text==a.Title,
                "actual WPF player clears only proven different presentation before new cover "+dpi);
        }
        Console.WriteLine("OK "+checks+" media metadata checks (synthetic provider and detached WPF; no actual media/transport)");
        Console.WriteLine("Media metadata passed: "+checks+" (synthetic provider and detached WPF; no actual media/transport)");
    }
}
