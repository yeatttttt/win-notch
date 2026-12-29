using System.IO;
using System.Threading;

namespace WinNotch.Voice;

// UI-independent native lifetime, one reservation and one process. A Stop
// drains capture to EOF; Cancel terminates recognition, never saves a preview.
internal sealed class VoiceCaptureRun
{
    readonly CancellationTokenSource cancellation=new();
    readonly TaskCompletionSource started=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource stop=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Started=>started.Task;
    internal Task<string> Completion {get;}
    internal VoiceCaptureRun(IProgress<VoiceSnapshot> preview)
    {
        Completion=Task.Run(async ()=>
        {
            try
            {
                using var prepare=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                prepare.CancelAfter(TimeSpan.FromMinutes(8));
                var models=await TinyAsr.Prepare(prepare.Token);
                await TinyAsr.PrepareLanguage(prepare.Token);
                return await TinyAsr.StreamRecognize(models,"auto",Capture,cancellation.Token,preview:preview);
            }
            catch(Exception ex) {started.TrySetException(ex);throw;}
            finally {started.TrySetCanceled();}
        });
        // A page closed before Started must still observe every terminal task.
        _=Completion.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
        _=Started.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
    }

    async Task Capture(Stream stream,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var recording=new Microphone(streaming:true);
        token.ThrowIfCancellationRequested();
        recording.Start();
        started.TrySetResult();
        using var drain=CancellationTokenSource.CreateLinkedTokenSource(token);
        var pump=recording.StreamTo(stream,drain.Token);
        try
        {
            var first=await Task.WhenAny(stop.Task,recording.Stopped,pump).WaitAsync(token);
            if(first==stop.Task && !recording.Stopped.IsCompleted) await recording.Finish().WaitAsync(TimeSpan.FromSeconds(5),token);
            else if(first==recording.Stopped) await recording.Stopped;
            else
            {
                await pump;
                await recording.Stopped.WaitAsync(TimeSpan.FromSeconds(5),token);
            }
            await pump.WaitAsync(token);
        }
        finally
        {
            // Cancellation/failure must interrupt a pipe-write before disposing
            // capture. StreamRecognize owns process termination and joins Feed.
            if(!pump.IsCompleted)
            {
                try {drain.Cancel();} catch(AggregateException) {}
                // Closing our pipe also unblocks an outstanding write.
                try {stream.Close();} catch(IOException) {}
            }
            try {await pump;} catch(Exception) {}
        }
    }

    internal void Stop()=>stop.TrySetResult();
    internal async Task CancelAsync()
    {
        try {cancellation.Cancel();} catch(AggregateException) {}
        try {await Completion;} catch(Exception) {}
    }
}
