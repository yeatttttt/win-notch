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
    internal static async Task<Window[]> Read(CancellationToken token, string? executable = null)
    {
        executable ??= FindExecutable() ?? throw new FileNotFoundException();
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
