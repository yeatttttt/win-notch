using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WinNotch.Voice;

internal static class TinyAsr
{
    const string ModelUrl = "https://huggingface.co/TelegramMessenger/TinyASR/resolve/7a22af6ecb5b28aab96afb92be6b528b079a4d7d/models/";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    // Process-wide exclusive lease includes model staging and actual process
    // termination, independently of WPF page lifetime.
    static readonly SemaphoreSlim WorkerGate = new(1,1);
    static string Cache => Path.Combine(ObsidianNotes.DataFolder, "Voice");

    internal static async Task<(string Model, string Vad)> Prepare(CancellationToken token, string? cache = null, bool allowDownload = true)
    {
        cache ??= Cache;
        Directory.CreateDirectory(cache);
        var model = await EnsureModel(cache, "en-ru-uk.tzf.gz", 33400935,
            "5215d4e6c90b9c119f1267862d83833ba5b6ea9c28c5df4ebefe4265e26f2f53", token,allowDownload);
        var vad = await EnsureModel(cache, "silero_vad.onnx.gz", 1936861,
            "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13", token,allowDownload);
        return (model, vad);
    }

    internal static Task<string> PrepareLanguage(CancellationToken token, string? cache = null, bool allowDownload = true) =>
        EnsureModel(cache ?? Cache, "tinylid.bin.gz", 3877996, "40237963d6012b31ac8a62a3efe887f0a1a1a07ed6dd99bf0b3e48b739029876", token,allowDownload);

    static async Task<string> EnsureModel(string cache, string name, int length, string digest, CancellationToken token,bool allowDownload)
    {
        string path = Path.Combine(cache, name);
        async Task<bool> IsValid(string candidate)
        {
            var info = new FileInfo(candidate);
            if (!info.Exists || info.Length != length) return false;
            using var input = File.OpenRead(candidate);
            var hash = await SHA256.HashDataAsync(input, token);
            return Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase);
        }
        if (await IsValid(path)) return path;
        if(!allowDownload) throw new FileNotFoundException("Verified offline dictation model not available: "+name);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var response = await Http.GetAsync(ModelUrl + name, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            await using (var output = File.Create(temporary))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = await stream.ReadAsync(buffer, token)) > 0)
                {
                    if (output.Length + read > length) throw new InvalidDataException(Ui.Pick("Размер модели отличается от ожидаемого.", "Unexpected model size."));
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
            }
            if (!await IsValid(temporary)) throw new InvalidDataException(Ui.Pick("Контрольная сумма модели TinyASR не совпала.", "TinyASR model checksum mismatch."));
            File.Move(temporary, path, true);
            return path;
        }
        finally { File.Delete(temporary); }
    }

    // The byte-array entry point remains available to synthetic file checks.
    internal static Task<string> Transcribe(byte[] pcm, (string Model, string Vad) models,string language,
        CancellationToken token,string? cache=null,IProgress<string>? preview=null,bool allowDownload=true) =>
        StreamRecognize(models,language,async (stream,ct)=>await stream.WriteAsync(pcm,ct),token,cache,
            legacyPreview:preview,allowDownload:allowDownload);

    internal static async Task<string> StreamRecognize((string Model,string Vad) models,string language,
        Func<Stream,CancellationToken,Task> feed,CancellationToken token,string? cache=null,
        IProgress<VoiceSnapshot>? preview=null,IProgress<string>? legacyPreview=null,bool allowDownload=true)
    {
        await WorkerGate.WaitAsync(token);
        DirectoryInfo? staging=null;
        try
        {
            staging=Directory.CreateTempSubdirectory("WinNotch-voice-");
            string model=Path.Combine(staging.FullName,"asr.tzf"),vad=Path.Combine(staging.FullName,"vad.onnx");
            await Unpack(models.Model,model,token);
            await Unpack(models.Vad,vad,token);
            if(language=="auto")
            {
                language=Path.Combine(staging.FullName,"lid.bin");
                await Unpack(await PrepareLanguage(token,cache,allowDownload),language,token);
            }
            return await RunWorker((model,vad),language,cache??Cache,feed,token,preview,legacyPreview);
        }
        finally
        {
            try
            {
                if(staging!=null)CleanupStaging(staging);
            }
            finally {WorkerGate.Release();}
        }
    }

    // Model staging contains no audio/transcript. Cleanup must not mask
    // either a successful terminal recognition or its original failure.
    internal static void CleanupStaging(DirectoryInfo staging,Action<string>? removeFile=null,Action? removeDirectory=null)
    {
        removeFile??=File.Delete;
        removeDirectory??=()=>staging.Delete();
        static void BestEffort(Action remove)
        {
            try {remove();}
            catch(IOException) {Debug.WriteLine("Dictation model staging cleanup was incomplete.");}
            catch(UnauthorizedAccessException) {Debug.WriteLine("Dictation model staging cleanup was incomplete.");}
        }
        foreach(var name in new[]{"asr.tzf","vad.onnx","lid.bin"})
            BestEffort(()=>removeFile(Path.Combine(staging.FullName,name)));
        BestEffort(removeDirectory);
    }
    static async Task Unpack(string input,string output,CancellationToken token)
    {
        using var gzip=new GZipStream(File.OpenRead(input),CompressionMode.Decompress);
        await using var target=File.Create(output);
        await gzip.CopyToAsync(target,token);
    }

    static async Task<string> RunWorker((string Model,string Vad) models,string language,string cache,
        Func<Stream,CancellationToken,Task> feed,CancellationToken token,
        IProgress<VoiceSnapshot>? preview,IProgress<string>? legacyPreview)
    {
        string worker=await Worker(cache,token);
        token.ThrowIfCancellationRequested();
        using var process=Process.Start(new ProcessStartInfo(worker)
        {
            UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,
            ArgumentList={models.Model,models.Vad,language}
        })??throw new IOException(Ui.Pick("Не удалось запустить TinyASR.","Could not start TinyASR."));
        using var run=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> ReadProtocol()
        {
            var protocol=new VoiceProtocol();
            while(await process.StandardOutput.ReadLineAsync() is { } line)
            {
                var update=protocol.Accept(line);
                if(update==null) {ready.TrySetResult();continue;}
                preview?.Report(update);
                legacyPreview?.Report(update.Text);
            }
            return protocol.Finish();
        }
        async Task Feed()
        {
            // Real readiness handshake: no microphone may start while the native
            // model or language detector is still loading. No speculative text.
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(60),run.Token);
            var stream=process.StandardInput.BaseStream;
            await feed(stream,run.Token);
            run.Token.ThrowIfCancellationRequested();
            await stream.FlushAsync(run.Token);
            stream.Close();
        }
        var output=ReadProtocol();
        var errors=process.StandardError.ReadToEndAsync();
        var exit=process.WaitForExitAsync();
        var input=Feed();
        try
        {
            // Any failed reader/writer, process exit or cancellation must unblock
            // capture and reap this worker. Successful EOF is the only save path.
            var first=await Task.WhenAny(input,output,exit).WaitAsync(token);
            if(first==input)
            {
                await input;
                await exit.WaitAsync(TimeSpan.FromSeconds(60),token);
            }
            else if(first==output) await output;
            else await exit;
            // Exit first means a dead worker cannot keep capture open waiting for
            // Stop. Check the exit status before awaiting the input task.
            if(!process.HasExited) await exit.WaitAsync(TimeSpan.FromSeconds(60),token);
            if(process.ExitCode!=0)
                throw new InvalidOperationException(Ui.Pick("Ошибка TinyASR.","TinyASR error."));
            var final=await output.WaitAsync(TimeSpan.FromSeconds(10),token);
            await input.WaitAsync(TimeSpan.FromSeconds(10),token);
            token.ThrowIfCancellationRequested();
            return final;
        }
        finally
        {
            try {run.Cancel();} catch(AggregateException) {}
            // Cancel feed even when Ready never arrived or the pipe is broken.
            // Kill before joining read tasks; never release WorkerGate early.
            if(!process.HasExited)
            {
                try {process.Kill();}
                catch(InvalidOperationException) when(process.HasExited) {}
                catch(System.ComponentModel.Win32Exception)
                {
                    // In the rare case the OS refuses termination, keep the
                    // lease rather than starting a second native worker.
                    await exit;
                }
            }
            await exit;
            try {await input;} catch(Exception) {}
            try {await output;} catch(Exception) {}
            try {await errors;} catch(Exception) {}
        }
    }

    static async Task<string> Worker(string cache,CancellationToken token)
    {
        Directory.CreateDirectory(cache);
        using var resource=typeof(TinyAsr).Assembly.GetManifestResourceStream("WinNotch.Voice.Worker")
            ??throw new InvalidOperationException(Ui.Pick("В сборке отсутствует помощник TinyASR.","TinyASR helper missing from this build."));
        string fingerprint=Convert.ToHexString(await SHA256.HashDataAsync(resource,token));
        string path=Path.Combine(cache,$"tinyasr-{fingerprint}.exe");
        if(File.Exists(path))
        {
            using var existing=File.OpenRead(path);
            if(Convert.ToHexString(await SHA256.HashDataAsync(existing,token))==fingerprint)return path;
        }
        resource.Position=0;
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            await using(var output=File.Create(temporary))await resource.CopyToAsync(output,token);
            File.Move(temporary,path,true);
            return path;
        }
        finally {File.Delete(temporary);}
    }
}
