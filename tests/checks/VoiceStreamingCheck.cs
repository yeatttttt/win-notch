using System.IO;
using NAudio.Wave;
using WinNotch.Voice;

internal static class VoiceStreamingCheck
{
    static void Check(bool ok,string label)
    {
        if(!ok)throw new Exception("Dictation stream: "+label);
        Console.WriteLine("OK dictation "+label);
    }

    internal static void TestProtocolAndLease()
    {
        var p=new VoiceProtocol();
        Check(p.Accept("READY")==null && p.Ready,"explicit worker ready");
        var first=p.Accept("P\t1\t\tпроверка\tсло")!;
        var second=p.Accept("P\t2\tпроверка\tслово\t")!;
        Check(first.Text=="проверка сло" && second.Text=="проверка слово","snapshot replaces unstable words");
        bool rejected=false;
        try {p.Finish();} catch(InvalidDataException){rejected=true;}
        Check(rejected,"EOF without final cannot save partial");
        rejected=false;
        try {p.Accept("P\t2\t\tduplicate\t");}catch(InvalidDataException){rejected=true;}
        Check(rejected,"duplicate/out of order sequence rejected");
        Check(p.Accept("F\t3\tпроверка слово.\t\t")!.Final && p.Finish()=="проверка слово.","explicit final only");
        rejected=false;
        try {p.Accept("F\t4\tbad\t\t");}catch(InvalidDataException){rejected=true;}
        Check(rejected,"duplicate final rejected");
        var queued=new Queue<Action>();
        var displays=new List<VoiceSnapshot>();
        var preview=new VoicePreview(queued.Enqueue,displays.Add);
        preview.Report(first);preview.Report(second);preview.Report(first);
        Check(queued.Count==1,"one queued dispatcher update");
        queued.Dequeue()();
        Check(displays.SequenceEqual([second]),"newest nonfinal wins");
        preview.Report(new(3,false,"committed","open","tail"));preview.Close();
        queued.Dequeue()();
        preview.Report(new(4,true,"final","",""));
        Check(displays.Count==1 && queued.Count==0,"closing discards pending updates; final not animated");

        var staging=Directory.CreateTempSubdirectory("WinNotch-voice-cleanup-test-");
        try
        {
            foreach(var file in new[]{"asr.tzf","vad.onnx","lid.bin","untouched"})
                File.WriteAllText(Path.Combine(staging.FullName,file),"synthetic");
            string Outcome()
            {
                try {return "terminal recognition";}
                finally
                {
                    TinyAsr.CleanupStaging(staging,path=>
                    {
                        if(Path.GetFileName(path)=="asr.tzf")throw new IOException("fixture lock");
                        File.Delete(path);
                    },()=>throw new UnauthorizedAccessException("fixture denied"));
                }
            }
            Check(Outcome()=="terminal recognition" && staging.GetFiles().Select(f=>f.Name).Order().SequenceEqual(new[]{"asr.tzf","untouched"}),
                "staging cleanup failure cannot mask final and only owned model files are attempted");
        }
        finally {staging.Delete(true);}
        var session=new DictationSession();
        var id=session.Begin()!.Value;
        Check(session.Current.State==DictationSession.Phase.Preparing && session.Begin()==null,
            "preparing has exclusive reservation");
        Check(session.Finish(id,Task.FromResult("not ready"),default)==null && session.Recording(id),
            "cannot save before actual recording starts");
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancel=session.CancelAfter(id,release.Task);
        using(var reopened=new VoiceNote(session))
            Check(session.Current.State==DictationSession.Phase.Cancelling && session.Begin()==null &&
                !reopened.Record.IsEnabled,"closing/reopen waits for capture and worker cleanup");
        release.SetResult();cancel.GetAwaiter().GetResult();
        var next=session.Begin()!.Value;
        Check(next!=id && !session.Recording(id),"stale session cannot claim recording");
        session.Cancel(next);
    }

    // Only an explicitly supplied synthetic fixture and verified local models.
    // No microphone, network or user notes; test cache is a new temp folder.
    internal static async Task<int> Paced(string wav,string modelCache)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var input=new WaveFileReader(wav);
        if(input.WaveFormat.SampleRate!=16000 || input.WaveFormat.Channels!=1 || input.WaveFormat.BitsPerSample!=16)
            throw new Exception("Expected PCM16LE 16 kHz mono");
        using var samples=new MemoryStream();await input.CopyToAsync(samples,limit.Token);
        var pcm=samples.ToArray();
        var cache=Directory.CreateTempSubdirectory("WinNotch-voice-stream-check-");
        try
        {
            foreach(var name in new[]{"en-ru-uk.tzf.gz","silero_vad.onnx.gz","tinylid.bin.gz"})
                File.Copy(Path.Combine(modelCache,name),Path.Combine(cache.FullName,name));
            var models=await TinyAsr.Prepare(limit.Token,cache.FullName,allowDownload:false);
            var events=new SnapshotLog();
            var timer=System.Diagnostics.Stopwatch.StartNew();
            long readyMs=-1,firstMs=-1,eofMs=-1;
            var firstSeen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            events.Received=update=>
            {
                if(!update.Final && update.Text.Length>0 && Interlocked.CompareExchange(ref firstMs,timer.ElapsedMilliseconds,-1)==-1)
                    firstSeen.TrySetResult();
            };
            var stream=TinyAsr.StreamRecognize(models,"auto",async (destination,token)=>
            {
                readyMs=timer.ElapsedMilliseconds;
                for(int offset=0;offset<pcm.Length;offset+=6400)
                {
                    await destination.WriteAsync(pcm.AsMemory(offset,Math.Min(6400,pcm.Length-offset)),token);
                    await Task.Delay(200,token);
                }
                // A true partial must arrive while stdin remains open.
                await firstSeen.Task.WaitAsync(TimeSpan.FromSeconds(10),token);
                eofMs=timer.ElapsedMilliseconds;
            },limit.Token,cache.FullName,preview:events,allowDownload:false);
            string final=await stream;
            Check(readyMs>=0 && firstMs>=readyMs && firstMs<=eofMs &&
                events.Items.Count>=2 && events.Items.Last().Final,
                $"real pre-EOF partial at {firstMs-readyMs}ms from Ready; native readiness {readyMs}ms");
            Check(events.Items.Select(e=>e.Sequence).SequenceEqual(Enumerable.Range(1,events.Items.Count).Select(n=>(long)n)) &&
                events.Items.Count(e=>e.Final)==1 && final==events.Items.Last().Text &&
                final.Contains("note",StringComparison.OrdinalIgnoreCase) && final.Contains("tomorrow",StringComparison.OrdinalIgnoreCase),
                "paced synthetic English fixture final equals sole terminal snapshot");
            Console.WriteLine($"OK stop-to-final {timer.ElapsedMilliseconds-eofMs}ms");
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var never=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var prior=TinyAsr.StreamRecognize(models,"en",async (_,token)=>
            {
                entered.SetResult();await never.Task.WaitAsync(token);
            },cancel.Token,cache.FullName,allowDownload:false);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15),limit.Token);
            var secondStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var following=TinyAsr.StreamRecognize(models,"auto",async (destination,token)=>
            {
                secondStarted.SetResult();await destination.WriteAsync(new byte[16000],token);
            },limit.Token,cache.FullName,allowDownload:false);
            await Task.Delay(300,limit.Token);
            Check(!secondStarted.Task.IsCompleted,"second native feed blocked during first recording");
            cancel.Cancel();
            bool cancelled=false;
            try {await prior;}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled && await following=="","cancel reaps old process; next silence produces explicit empty final");
            bool feedCalled=false,workerFailed=false;
            try
            {
                await TinyAsr.StreamRecognize(models,Path.Combine(cache.FullName,"missing-lid"),
                    (_,_)=>{feedCalled=true;return Task.CompletedTask;},limit.Token,cache.FullName,allowDownload:false);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException){workerFailed=true;}
            Check(workerFailed && !feedCalled,"worker failure before Ready never starts capture/accepts partial");
            Check(await TinyAsr.StreamRecognize(models,"auto",(_,_)=>Task.CompletedTask,limit.Token,
                cache.FullName,allowDownload:false)=="","exclusive worker gate recovers after failure");
            return 0;
        }
        finally {cache.Delete(true);}
    }

    sealed class SnapshotLog:IProgress<VoiceSnapshot>
    {
        internal readonly List<VoiceSnapshot> Items=[];
        internal Action<VoiceSnapshot>? Received;
        public void Report(VoiceSnapshot value) {Items.Add(value);Received?.Invoke(value);}
    }
}
