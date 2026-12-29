using Microsoft.Win32;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace WinNotch.Integration;

internal sealed class Updates
{
    const string Releases = "https://github.com/yeatttttt/win-notch/releases/download/";
    const string Api = "https://api.github.com/repos/yeatttttt/win-notch/releases/latest";
    const string Worker = "WinNotch.Update.exe";
    const string Installer = "WinNotch-x64.msi";
    const string Archive = "WinNotch-x64.zip";
    const long MaxPayload = 300_000_000;
    static readonly Version Current = typeof(Updates).Assembly.GetName().Version!;
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };
    static string Staging => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "Updates");

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(45) };
    bool busy;
    Version? offered;

    internal Func<Task<ShutdownPermit?>>? BeforeShutdown { get; init; }

    internal Updates()
    {
        timer.Tick += async (_, _) =>
        {
            timer.Interval = TimeSpan.FromMinutes(15);
            await Check(false);
        };
        timer.Start();
        _ = Task.Run(CleanUp);
    }

    internal async Task Check(bool manual)
    {
        if (busy) return;
        busy = true;
        bool installing = false;
        try
        {
            var update = await Task.Run(FindLatest);
            if (update == null || update <= Current)
            {
                if (manual) Show(Ui.Pick($"Установлена актуальная версия WinNotch {Current.ToString(3)}.", $"WinNotch {Current.ToString(3)} is up to date."));
                return;
            }

            if (!manual && update == offered) return;
            if (MessageBox.Show(Ui.Pick($"Доступна версия {update.ToString(3)}. Скачать и установить её? WinNotch перезапустится после загрузки.", $"Download and install version {update.ToString(3)}? WinNotch will restart after the download."),
                Ui.Pick("Обновление WinNotch", "WinNotch update"), MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
            {
                offered = update;
                return;
            }

            installing = true;
            var target = Environment.ProcessPath!;
            var staging = await Task.Run(() => Download(update, target));
            ShutdownPermit? permit=null;
            try
            {
                // Retain monitor, recording and dictation admission gates until
                // updater start and the ordinary shutdown handoff succeed.
                // A declined/failed preparation must not launch the updater.
                permit=BeforeShutdown==null?null:await BeforeShutdown();
                if(permit==null)
                {
                    Directory.Delete(staging,true);
                    return;
                }
                using var process = Process.Start(new ProcessStartInfo(Path.Combine(staging, Worker))
                {
                    UseShellExecute = false,
                    ArgumentList = { "--apply-update", Environment.ProcessId.ToString(), target, update.ToString(3) }
                }) ?? throw new IOException(Ui.Pick("Не удалось запустить обновление.", "Could not start the update."));
            }
            catch
            {
                permit?.Dispose();
                Directory.Delete(staging, true);
                throw;
            }
            // Do not clean staging after a successful updater launch, even if
            // the subsequent application shutdown throws. The existing updater
            // owns that staged payload; a failed handoff still releases the gate.
            using(permit)
            {
                Application.Current.Shutdown();
                permit.Commit();
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(ex.ToString());
            if (manual || installing)
                Show(Ui.Pick("Не удалось обновить WinNotch. Проверьте подключение и повторите попытку через меню в трее.", "Could not update WinNotch. Check your connection and try again from the tray menu."));
        }
        finally { busy = false; }
    }

    internal static Version? ParseTag(string? tag)
    {
        if (tag == null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != "v" + version.ToString(3))
            return null;
        return new Version(version.Major, version.Minor, version.Build, 0);
    }

    static async Task<Version?> FindLatest()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api);
        request.Headers.UserAgent.ParseAdd($"WinNotch/{Current.ToString(3)}");
        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<JsonElement>();
        return release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()
            ? null : ParseTag(release.GetProperty("tag_name").GetString());
    }

    static bool IsInstalled(string target)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\WinNotch");
        return key?.GetValue("InstallDir") is string folder &&
            string.Equals(Path.GetFullPath(target), Path.GetFullPath(Path.Combine(folder, "WinNotch.exe")), StringComparison.OrdinalIgnoreCase);
    }

    static async Task<string> Download(Version version, string target)
    {
        var staging = Directory.CreateDirectory(Path.Combine(Staging, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var baseUrl = Releases + "v" + version.ToString(3) + "/";
            var name = IsInstalled(target) ? Installer : Archive;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var checksums = Path.Combine(staging, "SHA256SUMS.txt");
            await Fetch(baseUrl + "SHA256SUMS.txt", checksums, 4096, timeout.Token);
            var expected = ReadHash(File.ReadAllLines(checksums), name);
            var payload = Path.Combine(staging, name);
            await Fetch(baseUrl + name, payload, MaxPayload, timeout.Token);
            using (var file = File.OpenRead(payload))
                if (!SHA256.HashData(file).AsSpan().SequenceEqual(expected))
                    throw new InvalidDataException(Ui.Pick("Контрольная сумма пакета не совпадает.", "Package checksum mismatch."));
            File.Copy(target, Path.Combine(staging, Worker));
            return staging;
        }
        catch
        {
            Directory.Delete(staging, true);
            throw;
        }
    }

    internal static byte[] ReadHash(string[] lines, string name)
    {
        var line = Array.Find(lines, s => s.Length == 66 + name.Length && s.EndsWith("  " + name, StringComparison.Ordinal));
        return line == null ? throw new InvalidDataException(Ui.Pick("Контрольная сумма отсутствует.", "Missing checksum.")) : Convert.FromHexString(line[..64]);
    }

    static async Task Fetch(string url, string path, long limit, CancellationToken token)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException(Ui.Pick("Пакет слишком большой.", "The package is too large."));
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var output = File.Create(path);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException(Ui.Pick("Пакет слишком большой.", "The package is too large."));
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }

    internal static int Apply(string[] args)
    {
        if (args.Length != 4 || !int.TryParse(args[1], out var parentId) ||
            ParseTag("v" + args[3]) is not { } expected || expected <= Current ||
            !string.Equals(Path.GetFileName(Environment.ProcessPath), Worker, StringComparison.OrdinalIgnoreCase))
            return 1;

        var target = Path.GetFullPath(args[2]);
        var staging = AppContext.BaseDirectory;
        if (!string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(staging)), Staging, StringComparison.OrdinalIgnoreCase))
            return 1;

        bool canRestart = false;
        try
        {
            try
            {
                using var parent = Process.GetProcessById(parentId);
                if (!parent.WaitForExit(60_000)) throw new IOException(Ui.Pick("WinNotch не завершился.", "WinNotch did not exit."));
            }
            catch (ArgumentException) { } // The parent already exited.

            using var mutex = new Mutex(false, Program.InstanceName);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(15))) throw new IOException(Ui.Pick("WinNotch уже запущен.", "WinNotch is already running."));
            }
            catch (AbandonedMutexException) { }

            try
            {
                canRestart = true;
                var installed = IsInstalled(target);
                var name = installed ? Installer : Archive;
                var payload = Path.Combine(staging, name);
                var hash = ReadHash(File.ReadAllLines(Path.Combine(staging, "SHA256SUMS.txt")), name);
                using (var file = File.OpenRead(payload))
                    if (!SHA256.HashData(file).AsSpan().SequenceEqual(hash))
                        throw new InvalidDataException(Ui.Pick("Контрольная сумма пакета не совпадает.", "Package checksum mismatch."));

                if (installed)
                {
                    // Windows Installer runs outside this process's redirected filesystem.
                    string physicalPayload = PhysicalPath(payload);
                    string log = Path.Combine(Path.GetDirectoryName(physicalPayload)!, "install.log");
                    using var msi = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
                    {
                        UseShellExecute = false,
                        ArgumentList = { "/i", physicalPayload, "/qn", "/norestart", "/L*v", log }
                    }) ?? throw new IOException(Ui.Pick("Установщик недоступен.", "Installer unavailable."));
                    msi.WaitForExit();
                    if (msi.ExitCode != 0 && msi.ExitCode != 3010)
                        throw new IOException(Ui.Pick($"Windows Installer завершился с кодом {msi.ExitCode}. Журнал: {log}", $"Windows Installer exited with code {msi.ExitCode}. Log: {log}"));
                    if (msi.ExitCode == 3010)
                    {
                        canRestart = false;
                        Show(Ui.Pick("Чтобы завершить обновление WinNotch, перезагрузите Windows.", "Restart Windows to finish updating WinNotch."));
                        return 0;
                    }
                    VerifyVersion(target, expected);
                }
                else
                {
                    ReplacePortable(payload, target, expected);
                }
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Staging, "errors.log"), $"{DateTimeOffset.Now:O} {ex}{Environment.NewLine}"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Show(Ui.Pick($"Не удалось установить обновление. {ex.Message}", $"Update failed. {ex.Message}"));
            return 1;
        }
        finally
        {
            if (canRestart && File.Exists(target))
            {
                try { Process.Start(new ProcessStartInfo(target) { WorkingDirectory = Path.GetDirectoryName(target)! }); }
                catch (Exception ex) { Show(Ui.Pick($"Запустите WinNotch вручную. {ex.Message}", $"Start WinNotch manually. {ex.Message}")); }
            }
        }
        return 0;
    }

    static string PhysicalPath(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(file.SafeFileHandle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity)
            throw new IOException(Ui.Pick("Не удалось определить фактический путь к пакету MSI.", "Could not resolve the MSI package path."));
        string physical = buffer.ToString();
        return physical.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + physical[8..]
            : physical.StartsWith(@"\\?\", StringComparison.Ordinal) ? physical[4..] : physical;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file,
        StringBuilder path, uint capacity, uint flags);

    internal static void ReplacePortable(string archivePath, string target, Version expected)
    {
        var folder = Path.GetDirectoryName(target)!;
        var replacement = Path.Combine(folder, $".WinNotch-{Guid.NewGuid():N}.exe");
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            var exe = archive.GetEntry("WinNotch.exe") ?? throw new InvalidDataException(Ui.Pick("В архиве отсутствует WinNotch.exe.", "WinNotch.exe is missing from the archive."));
            if (exe.Length is <= 0 or > MaxPayload) throw new InvalidDataException(Ui.Pick("Недопустимый размер файла обновления.", "Invalid update file size."));
            exe.ExtractToFile(replacement);
            VerifyVersion(replacement, expected);
            File.Replace(replacement, target, null);
        }
        finally { File.Delete(replacement); }
    }

    static void VerifyVersion(string path, Version expected)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) != expected)
            throw new InvalidDataException(Ui.Pick($"Ожидалась версия {expected.ToString(3)}, на диске осталась {info.FileVersion}.", $"Expected version {expected.ToString(3)}, found {info.FileVersion}."));
    }

    static void CleanUp()
    {
        if (!Directory.Exists(Staging)) return;
        foreach (var dir in Directory.EnumerateDirectories(Staging))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) continue;
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromDays(1))
                    Directory.Delete(dir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static void Show(string text) => MessageBox.Show(text, "WinNotch", MessageBoxButton.OK, MessageBoxImage.Information);
}
