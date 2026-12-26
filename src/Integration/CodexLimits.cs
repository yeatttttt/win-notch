using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

internal static class CodexLimits
{
    internal record Window(int Remaining, int? Minutes, DateTimeOffset? Reset);

    internal static Window[] Parse(JsonElement result)
    {
        var limits = result.GetProperty("rateLimits");
        if (result.TryGetProperty("rateLimitsByLimitId", out var all) && all.ValueKind == JsonValueKind.Object &&
            all.TryGetProperty("codex", out var codex)) limits = codex;
        var rows = new List<Window>();
        foreach (string key in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Object) continue;
            var used = item.GetProperty("usedPercent").GetInt32();
            int? minutes = item.TryGetProperty("windowDurationMins", out var duration) && duration.ValueKind == JsonValueKind.Number
                ? duration.GetInt32() : null;
            DateTimeOffset? reset = item.TryGetProperty("resetsAt", out var time) && time.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeSeconds(time.GetInt64()).ToLocalTime() : null;
            rows.Add(new(100 - Math.Clamp(used, 0, 100), minutes, reset));
        }
        return rows.ToArray();
    }

    // Only the installed CLI handles sign-in. Never read credentials, session logs or conversations.
    internal static async Task<Window[]> Read(CancellationToken token)
    {
        string? executable = null;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var folder = directory.Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            var path = Path.Combine(folder, "codex.exe");
            if (File.Exists(path)) { executable = path; break; }
        }
        if (executable == null)
        {
            var bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
            if (Directory.Exists(bin))
                executable = Directory.EnumerateDirectories(bin).Select(folder => Path.Combine(folder, "codex.exe"))
                    .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        if (executable == null) throw new FileNotFoundException();
        using var process = new Process { StartInfo = new(executable, "app-server --listen stdio://")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            RedirectStandardError = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        }};
        process.Start();
        try
        {
            process.BeginErrorReadLine();
            await process.StandardInput.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"winnotch","version":"1.0"}}}""");
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) continue;
                if (root.TryGetProperty("error", out _)) throw new InvalidOperationException();
                if (id.GetInt32() == 2) return Parse(root.GetProperty("result"));
                if (id.GetInt32() != 1) continue;
                await process.StandardInput.WriteLineAsync("""{"method":"initialized"}""");
                await process.StandardInput.WriteLineAsync("""{"id":2,"method":"account/rateLimits/read","params":{"excludeResetCreditDetails":true}}""");
            }
            throw new EndOfStreamException();
        }
        finally
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(500)) process.Kill();
        }
    }
}
