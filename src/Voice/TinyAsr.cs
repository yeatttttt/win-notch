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
    static string Cache => Path.Combine(ObsidianNotes.DataFolder, "Voice");

    internal static async Task<(string Model, string Vad)> Prepare(CancellationToken token, string? cache = null)
    {
        cache ??= Cache;
        Directory.CreateDirectory(cache);
        var model = await EnsureModel(cache, "en-ru-uk.tzf.gz", 33400935,
            "5215d4e6c90b9c119f1267862d83833ba5b6ea9c28c5df4ebefe4265e26f2f53", token);
        var vad = await EnsureModel(cache, "silero_vad.onnx.gz", 1936861,
            "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13", token);
        return (model, vad);
    }

    internal static Task<string> PrepareLanguage(CancellationToken token, string? cache = null) =>
        EnsureModel(cache ?? Cache, "tinylid.bin.gz", 3877996, "40237963d6012b31ac8a62a3efe887f0a1a1a07ed6dd99bf0b3e48b739029876", token);

    static async Task<string> EnsureModel(string cache, string name, int length, string digest, CancellationToken token)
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

    internal static async Task<string> Transcribe(byte[] pcm, (string Model, string Vad) models, string language,
        CancellationToken token, string? cache = null, Microphone? capture = null, IProgress<string>? preview = null)
    {
        var staging = Directory.CreateTempSubdirectory("WinNotch-voice-");
        try
        {
            string model = Path.Combine(staging.FullName, "asr.tzf"), vad = Path.Combine(staging.FullName, "vad.onnx");
            await Unpack(models.Model, model, token);
            await Unpack(models.Vad, vad, token);
            if (language == "auto")
            {
                language = Path.Combine(staging.FullName,"lid.bin");
                await Unpack(await PrepareLanguage(token,cache),language,token);
            }
            return await RunWorker(pcm, (model, vad), language, cache ?? Cache, token, capture, preview);
        }
        finally
        {
            File.Delete(Path.Combine(staging.FullName, "asr.tzf"));
            File.Delete(Path.Combine(staging.FullName, "vad.onnx"));
            File.Delete(Path.Combine(staging.FullName, "lid.bin"));
            staging.Delete();
        }
    }

    static async Task Unpack(string input, string output, CancellationToken token)
    {
        using var gzip = new GZipStream(File.OpenRead(input), CompressionMode.Decompress);
        await using var target = File.Create(output);
        await gzip.CopyToAsync(target, token);
    }

    static async Task<string> RunWorker(byte[] pcm, (string Model, string Vad) models, string language,
        string cache, CancellationToken token, Microphone? capture, IProgress<string>? preview)
    {
        string worker = await Worker(cache, token);
        using var process = Process.Start(new ProcessStartInfo(worker)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { models.Model, models.Vad, language }
        }) ?? throw new IOException(Ui.Pick("Не удалось запустить TinyASR.", "Could not start TinyASR."));
        async Task<string> ReadLines()
        {
            string last = "";
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                last = line;
                preview?.Report(line);
            }
            return last;
        }
        var text = ReadLines();
        var errors = process.StandardError.ReadToEndAsync(token);
        try
        {
            // Write directly to avoid adding the encoding preamble of a text writer.
            if (capture != null) await capture.StreamTo(process.StandardInput.BaseStream,token);
            else await process.StandardInput.BaseStream.WriteAsync(pcm, token);
            process.StandardInput.BaseStream.Close();
            await process.WaitForExitAsync(token);
        }
        catch (IOException) when (!token.IsCancellationRequested)
        {
            await process.WaitForExitAsync(token);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
        }

        string error = await errors;
        if (process.ExitCode != 0) throw new InvalidOperationException(Ui.Pick("Ошибка TinyASR. ", "TinyASR error. ") + error.Trim());
        return (await text).Trim();
    }

    static async Task<string> Worker(string cache, CancellationToken token)
    {
        Directory.CreateDirectory(cache);
        using var resource = typeof(TinyAsr).Assembly.GetManifestResourceStream("WinNotch.Voice.Worker")
            ?? throw new InvalidOperationException(Ui.Pick("В сборке отсутствует помощник TinyASR.", "TinyASR helper missing from this build."));
        string fingerprint = Convert.ToHexString(await SHA256.HashDataAsync(resource, token));
        string path = Path.Combine(cache, $"tinyasr-{fingerprint}.exe");
        if (File.Exists(path))
        {
            using var existing = File.OpenRead(path);
            if (Convert.ToHexString(await SHA256.HashDataAsync(existing, token)) == fingerprint) return path;
        }
        resource.Position = 0;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var output = File.Create(temporary)) await resource.CopyToAsync(output, token);
            File.Move(temporary, path, true);
            return path;
        }
        finally { File.Delete(temporary); }
    }
}
