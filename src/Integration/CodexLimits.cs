using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

internal static class CodexLimits
{
    internal record Window(int Remaining, int? Minutes, DateTimeOffset? Reset, bool ResetEstimateTrusted=false);

    internal static Window[] Parse(JsonElement result)
    {
        var limits = result.GetProperty("rateLimits");
        bool mapped=false,validMap=false;
        bool mapDeclared=result.TryGetProperty("rateLimitsByLimitId",out var all)&&all.ValueKind!=JsonValueKind.Null;
        if (mapDeclared && all.ValueKind == JsonValueKind.Object &&
            all.TryGetProperty("codex", out var codex)) {limits=codex;mapped=true;validMap=UniqueObject(all);}
        bool trustedBucket=UniqueObject(result)&&UniqueObject(limits)&&(!mapDeclared||mapped&&validMap)&&
            (limits.TryGetProperty("limitId",out var id)&&id.ValueKind!=JsonValueKind.Null
                ?id.ValueKind==JsonValueKind.String&&id.GetString()=="codex":mapped);
        var rows = new List<Window>();
        foreach (string key in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Object) continue;
            var used = item.GetProperty("usedPercent").GetInt32();
            int? minutes = item.TryGetProperty("windowDurationMins", out var duration) && duration.ValueKind == JsonValueKind.Number
                ? duration.GetInt32() : null;
            DateTimeOffset? reset = item.TryGetProperty("resetsAt", out var time) && time.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeSeconds(time.GetInt64()).ToLocalTime() : null;
            rows.Add(new(100 - Math.Clamp(used, 0, 100), minutes, reset,
                trustedBucket&&UniqueObject(item)&&used is >=0 and <=100&&minutes is >0&&reset.HasValue));
        }
        return rows.ToArray();
    }

    static bool UniqueObject(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&
        value.EnumerateObject().GroupBy(p=>p.Name,StringComparer.Ordinal).All(group=>group.Count()==1);

    // Estimate, never a recovery claim. The ordinary percentage projection
    // remains unchanged even if bucket identity or reset metadata is unknown.
    internal static bool ResetImminent(DateTimeOffset? reset,bool trusted,DateTime? updated,bool ready,DateTimeOffset now)
    {
        if(!trusted||!ready||reset is not {} at||updated is not {} observed)return false;
        var age=now-new DateTimeOffset(observed);
        var remaining=at-now;
        return age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(2)&&remaining>TimeSpan.Zero&&remaining<=TimeSpan.FromMinutes(5);
    }

    internal static Window? DisplayWindow(Window[] limits)
    {
        var primary = Array.Find(limits, w => w.Minutes == 300) ?? limits.FirstOrDefault();
        Window? blocking = null;
        foreach (var window in limits)
            if (window.Remaining == 0 && (blocking?.Reset == null || window.Reset > blocking.Reset))
                blocking = window;
        return blocking ?? primary;
    }

    internal static string Countdown(DateTimeOffset? reset, DateTimeOffset now)
    {
        if (reset is not { } end || end <= now) return "";
        var left = TimeSpan.FromMinutes(Math.Ceiling((end - now).TotalMinutes));
        if (left.Days > 0) return $"{left.Days}{Ui.Pick("д", "d")} {left.Hours}{Ui.Pick("ч", "h")}";
        if (left.Hours > 0) return $"{left.Hours}{Ui.Pick("ч", "h")} {left.Minutes:00}{Ui.Pick("м", "m")}";
        return $"{left.Minutes}{Ui.Pick(" мин", " min")}";
    }

    internal static string? FindExecutable()
    {
        var bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Append(local).Append(bin);
        foreach (var directory in folders)
        {
            var folder = directory.Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            var path = Path.Combine(folder, "codex.exe");
            if (File.Exists(path)) return path;
            // npm places a .cmd shim on PATH. Use the actual x64 binary without running a shell.
            if (!File.Exists(Path.Combine(folder, "codex.cmd"))) continue;
            var package = Path.Combine(folder, "node_modules", "@openai", "codex");
            var native = Path.Combine("vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe");
            foreach (var root in new[] { package, Path.Combine(package, "node_modules", "@openai", "codex-win32-x64") })
            {
                var binary = Path.Combine(root, native);
                if (File.Exists(binary)) return binary;
            }
        }
        if (!Directory.Exists(bin)) return null;
        return Directory.EnumerateDirectories(bin).Select(folder => Path.Combine(folder, "codex.exe"))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    // Only the installed CLI handles sign-in. Never read credentials, session logs or conversations.
    internal static async Task<Window[]> Read(CancellationToken token, string? executable = null,
        IProgress<Window[]>? live = null,CodexRecoveryWatch? watch=null,IProgress<CodexRecoveryWatch.Notice?>? watchProgress=null)
    {
        executable ??= FindExecutable() ?? throw new FileNotFoundException();
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = new(executable, "app-server --listen stdio://")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            RedirectStandardError = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        }};
        process.Start();
        bool oneShot=live==null&&watch!=null,reported=false,exchangeCompleted=false,cleanExit=false;
        CodexRecoveryWatch.Notice? buffered=null;
        IProgress<CodexRecoveryWatch.Notice?>? progress=oneShot?new InlineProgress<CodexRecoveryWatch.Notice?>(notice=>{reported=true;buffered=notice;}):watchProgress;
        try
        {
            process.BeginErrorReadLine();
            var limits=await Exchange(process.StandardOutput,process.StandardInput,token,live,watch,progress);
            exchangeCompleted=true;return limits;
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
                // Preserve the existing teardown deadline. An abnormal or
                // forced exit cannot establish a clean watch rotation.
                if (!process.WaitForExit(500)) process.Kill();
                else cleanExit=process.ExitCode==0;
            }
            finally
            {
                if(oneShot)CompleteOneShotWatch(watch!,watchProgress,reported,buffered,exchangeCompleted&&cleanExit&&!token.IsCancellationRequested);
            }
        }
    }

    sealed class InlineProgress<T>(Action<T> report):IProgress<T>
    {public void Report(T value)=>report(value);}
    internal static void CompleteOneShotWatch(CodexRecoveryWatch watch,IProgress<CodexRecoveryWatch.Notice?>? progress,bool reported,CodexRecoveryWatch.Notice? notice,bool clean)
    {
        if(!clean){watch.Invalidate(unavailable:true);if(watch.Snapshot.Enabled)progress?.Report(null);}
        else if(reported)progress?.Report(notice);
    }

    // One outstanding read across timer and notification wake-ups. Only a full snapshot
    // replaces the current limits, since rateLimits/updated can omit one of the windows.
    internal static async Task<Window[]> Exchange(TextReader output,TextWriter input,CancellationToken token,IProgress<Window[]>? live,
        CodexRecoveryWatch? watch=null,IProgress<CodexRecoveryWatch.Notice?>? watchProgress=null,TimeSpan? optionalDeadlineFixture=null)
    {
        try{return await ExchangeCore(output,input,token,live,watch,watchProgress,optionalDeadlineFixture);}
        catch
        {
            if(watch?.Snapshot.Enabled==true){watch.Invalidate(unavailable:!token.IsCancellationRequested);watchProgress?.Report(null);}
            throw;
        }
    }
    static async Task<Window[]> ExchangeCore(TextReader output,TextWriter input,CancellationToken token,IProgress<Window[]>? live,
        CodexRecoveryWatch? watch,IProgress<CodexRecoveryWatch.Notice?>? watchProgress,TimeSpan? optionalDeadlineFixture)
    {
        using var watchCancellation=token.Register(()=>watch?.Invalidate());
        token.ThrowIfCancellationRequested();
        await input.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"winnotch","version":"1.0"}}}""");
        int id = 1;
        Task<string?>? pending = null;
        async Task<JsonElement> Receive(CancellationToken waitToken)
        {
            // Single outstanding pipe read. An optional wait deadline only
            // stops this wait, never cancels/replaces the parent-owned read.
            pending ??= output.ReadLineAsync(token).AsTask();
            var line = await pending.WaitAsync(waitToken);
            pending = null;
            if(line==null)throw new EndOfStreamException();
            using var json = JsonDocument.Parse(line);
            var message=json.RootElement.Clone();
            if(watch?.Snapshot.Enabled==true&&(message.ValueKind!=JsonValueKind.Object||message.EnumerateObject().GroupBy(property=>property.Name,StringComparer.Ordinal).Any(group=>group.Count()!=1)))
            {
                watch.Invalidate(unavailable:true);watchProgress?.Report(null);
                // An unrelated duplicate envelope cannot prove identity, but
                // must not erase a later valid ordinary quota response.
                // Response still rejects duplicates on the actual matching ID.
                if(message.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid watch message envelope");
            }
            // Sparse limit updates only wake the existing read. Account updates
            // invalidate an in-flight identity proof and any uncommitted notice.
            if(watch!=null&&message.TryGetProperty("method",out var notification)&&notification.ValueKind==JsonValueKind.String&&
                notification.GetString()=="account/updated")
            {watch.Invalidate(unavailable:true);watchProgress?.Report(null);}
            return message;
        }

        async Task<JsonElement?> Response(bool optionalAccountRead=false)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(optionalAccountRead?optionalDeadlineFixture??TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(15));
            try
            {
                while (true)
                {
                    var message = await Receive(timeout.Token);
                    // A notification is never a full RPC response, even if a
                    // malformed sender includes a matching numeric ID.
                    if(message.TryGetProperty("method",out _))continue;
                    if (!message.TryGetProperty("id",out var key) || key.ValueKind != JsonValueKind.Number ||
                        !key.TryGetInt32(out int received) || received != id) continue;
                    // Duplicate response envelope keys are not a valid identity proof.
                    if(message.EnumerateObject().GroupBy(property=>property.Name,StringComparer.Ordinal).Any(group=>group.Count()!=1))
                        throw new InvalidDataException("Invalid response envelope");
                    if (message.TryGetProperty("error",out _))
                    {if(optionalAccountRead)return null;throw new InvalidOperationException();}
                    if(message.TryGetProperty("result",out var result))return result;
                    if(optionalAccountRead)return null;
                    throw new InvalidDataException("Missing response result");
                }
            }
            // Optional identity failure is unknown, not ordinary quota failure.
            // Never swallow the real caller cancellation or a broken pipe.
            catch(OperationCanceledException) when(optionalAccountRead&&!token.IsCancellationRequested&&timeout.IsCancellationRequested){return null;}
            catch(Exception ex) when(optionalAccountRead&&!token.IsCancellationRequested&&ex is (JsonException or InvalidDataException or InvalidOperationException)&&ex is not ObjectDisposedException)
            {return null;}
        }

        async Task<CodexOrdinaryProtocol.AccountProof?> ReadWatchAccount()
        {
            token.ThrowIfCancellationRequested();id++;
            await input.WriteLineAsync($$$"""{"id":{{{id}}},"method":"account/read","params":{"refreshToken":false}}""");
            var account=await Response(optionalAccountRead:true);
            return account is {} value?CodexOrdinaryProtocol.Account(value):null;
        }
        await Response();
        await input.WriteLineAsync("""{"method":"initialized"}""");
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // No new timer or process. When notifications are enabled, sandwich this
            // already scheduled full read with two non-refreshing identity reads.
            long? ticket=watch?.Begin();
            CodexOrdinaryProtocol.AccountProof? before=null;
            if(ticket is long first&&watch!.IsCurrent(first))before=await ReadWatchAccount();
            token.ThrowIfCancellationRequested();id++;
            await input.WriteLineAsync($$$"""{"id":{{{id}}},"method":"account/rateLimits/read","params":{"excludeResetCreditDetails":true}}""");
            var result=await Response()??throw new InvalidDataException();
            var snapshot=Parse(result);
            if(ticket is long current&&watch!.IsCurrent(current))
            {
                CodexOrdinaryProtocol.AccountProof? after=null;
                try{if(before!=null&&snapshot.Length>0&&CodexOrdinaryProtocol.Rate(result,before,before)!=null)after=await ReadWatchAccount();}
                catch(Exception ex) when(!token.IsCancellationRequested&&ex is (IOException or ObjectDisposedException))
                {
                    // The ordinary snapshot was already parsed from the one
                    // full valid rate read. Keep it, retire the watch, and stop
                    // this broken pipe rather than issuing another request.
                    watch.Invalidate(unavailable:true);watchProgress?.Report(null);return snapshot;
                }
                token.ThrowIfCancellationRequested();
                var observation=snapshot.Length==0?null:CodexOrdinaryProtocol.Rate(result,before,after);
                var notice=watch.Observe(current,observation,DateTimeOffset.UtcNow);
                watchProgress?.Report(notice);
            }
            if (live == null) return snapshot;
            if (snapshot.Length == 0) throw new InvalidDataException();
            live.Report(snapshot);

            var interval = TimeSpan.FromSeconds(10);
            foreach (var window in snapshot)
            {
                if (window.Reset is not { } reset) continue;
                var until = reset - DateTimeOffset.Now;
                if (until > TimeSpan.Zero && until < interval) interval = until + TimeSpan.FromMilliseconds(250);
            }
            var started = Environment.TickCount64;
            var poll = Task.Delay(interval,token);
            while (!poll.IsCompleted)
            {
                pending ??= output.ReadLineAsync(token).AsTask();
                if (await Task.WhenAny(poll,pending) == poll) break;
                var message = await Receive(token);
                if (!message.TryGetProperty("method",out var method) ||
                    method.GetString() != "account/rateLimits/updated") continue;
                // Coalesce bursts rather than sending a request for every event.
                int wait = 2000 - (int)(Environment.TickCount64 - started);
                if (wait > 0) await Task.Delay(wait,token);
                break;
            }
        }
    }
}
