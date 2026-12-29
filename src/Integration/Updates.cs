using Microsoft.Win32;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Reflection.PortableExecutable;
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
    const long MaxNotice = 4_000_000;
    // Keep in sync with the ZIP manifest checked by build.ps1.
    static readonly string[] PortableFiles =
    [
        "WinNotch.exe", "NOTICE.txt", "DOTNET-LICENSE.txt", "DOTNET-NOTICES.txt",
        "ZXING-LICENSE.txt", "TINYASR-LICENSE.txt", "MONTSERRAT-OFL.txt"
    ];
    static readonly Version Current = typeof(Updates).Assembly.GetName().Version!;
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };
    static string? Staging=>ResolveStagingRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    internal static string? ResolveStagingRoot(string? localAppData)
    {
        var root=AbsolutePath(localAppData);
        return root==null?null:Path.Combine(root,"WinNotch","Updates");
    }

    internal static string? ResolveStagingChild(string? root,string? candidate)
    {
        var staging=AbsolutePath(root);
        var path=AbsolutePath(candidate);
        if(staging==null||path==null)return null;
        path=Path.TrimEndingDirectorySeparator(path);
        return string.Equals(Path.GetDirectoryName(path),Path.TrimEndingDirectorySeparator(staging),StringComparison.OrdinalIgnoreCase)&&
            Guid.TryParseExact(Path.GetFileName(path),"N",out _)?path:null;
    }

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
        bool portable = false;
        try
        {
            var update = await Task.Run(FindLatest);
            if (update == null || update <= Current)
            {
                if (manual) Show(Ui.Pick($"Установлена актуальная версия WinNotch {Current.ToString(3)}.", $"WinNotch {Current.ToString(3)} is up to date."));
                return;
            }

            if (!manual && update == offered) return;
            var target = Environment.ProcessPath!;
            portable = !IsInstalled(target);
            var prompt = portable
                ? Ui.Pick($"Доступна версия {update.ToString(3)}. Скачать и проверить полный портативный ZIP? Распаковка вручную; текущая версия останется запущенной.", $"Download and verify the complete portable ZIP for {update.ToString(3)}? Manual extraction is required; the current version stays running.")
                : Ui.Pick($"Доступна версия {update.ToString(3)}. Скачать и установить её? WinNotch перезапустится после загрузки.", $"Download and install version {update.ToString(3)}? WinNotch will restart after the download.");
            if (MessageBox.Show(prompt,
                Ui.Pick("Обновление WinNotch", "WinNotch update"), MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
            {
                offered = update;
                return;
            }

            installing = true;
            var staging = await Task.Run(() => Download(update, target, !portable));
            if (portable)
            {
                // A portable directory may also contain arbitrary user files.
                // No partial in-place replacement, updater process or shutdown.
                offered = update;
                ShowPortableReady(Path.Combine(staging, Archive));
                return;
            }
            ShutdownPermit? permit=null;
            try
            {
                // Retain monitor, recording and dictation admission gates until
                // updater start and the ordinary shutdown handoff succeed.
                // A declined/failed preparation must not launch the updater.
                permit=BeforeShutdown==null?null:await BeforeShutdown();
                if(permit==null||!permit.ReadyToHandoff())
                {
                    permit?.Dispose();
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
                if(!permit.ReadyToHandoff())return;
                Application.Current.Shutdown();
                permit.Commit();
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(ex.ToString());
            if (manual || installing)
                Show(portable
                    ? Ui.Pick("Не удалось скачать или проверить полный ZIP. Текущая версия не изменена. Повторите попытку через трей или скачайте полный ZIP и SHA256SUMS.txt из официального релиза WinNotch.", "Could not download or validate the complete ZIP. The current version was not changed. Retry from the tray or obtain the complete ZIP and SHA256SUMS.txt from the official WinNotch release.")
                    : Ui.Pick("Не удалось обновить WinNotch. Проверьте подключение и повторите попытку через меню в трее.", "Could not update WinNotch. Check your connection and try again from the tray menu."));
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
        return MatchesInstallDirectory(target,key?.GetValue("InstallDir") as string);
    }

    internal static string? AbsolutePath(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\.\",StringComparison.Ordinal))return null;
        try{return Path.GetFullPath(path);}
        catch(Exception ex) when(ex is ArgumentException or NotSupportedException or IOException){return null;}
    }

    internal static bool MatchesInstallDirectory(string target,string? folder)
    {
        var executable=AbsolutePath(target);
        var directory=AbsolutePath(folder);
        return executable!=null&&directory!=null&&string.Equals(executable,Path.Combine(directory,"WinNotch.exe"),StringComparison.OrdinalIgnoreCase);
    }

    static async Task<string> Download(Version version, string target, bool installed)
    {
        var root=Staging??throw new IOException(Ui.Pick("Локальная папка обновлений недоступна.","Local update folder unavailable."));
        var staging=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var baseUrl = Releases + "v" + version.ToString(3) + "/";
            var name = installed ? Installer : Archive;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var checksums = Path.Combine(staging, "SHA256SUMS.txt");
            await Fetch(baseUrl + "SHA256SUMS.txt", checksums, 4096, timeout.Token);
            var expected = ReadHash(File.ReadAllLines(checksums), name);
            var payload = Path.Combine(staging, name);
            await Fetch(baseUrl + name, payload, MaxPayload, timeout.Token);
            VerifyHash(payload, expected);
            if (installed)
                File.Copy(target, Path.Combine(staging, Worker));
            else
                VerifyPortablePackage(payload, version);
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

        var target=AbsolutePath(args[2]);
        if(target==null)return 1;
        var stagingRoot=Staging;
        var staging=ResolveStagingChild(stagingRoot,AppContext.BaseDirectory);
        if(stagingRoot==null||staging==null)
            return 1;

        var restart = new RestartAdmission();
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
                // A stale or directly invoked worker must also refuse portable
                // changes. Only the installed MSI path may mutate this target.
                restart.Authorize(target,IsInstalled);
                var payload = Path.Combine(staging, Installer);
                var hash = ReadHash(File.ReadAllLines(Path.Combine(staging, "SHA256SUMS.txt")), Installer);
                VerifyHash(payload, hash);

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
                        restart.Suppress();
                        Show(Ui.Pick("Чтобы завершить обновление WinNotch, перезагрузите Windows.", "Restart Windows to finish updating WinNotch."));
                        return 0;
                    }
                    VerifyVersion(target, expected);
                }
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(stagingRoot,"errors.log"), $"{DateTimeOffset.Now:O} {ex}{Environment.NewLine}"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Show(Ui.Pick($"Не удалось установить обновление. {ex.Message}", $"Update failed. {ex.Message}"));
            return 1;
        }
        finally
        {
            try { restart.LaunchIfAuthorized(IsInstalled,File.Exists,path=>Process.Start(new ProcessStartInfo(path) { WorkingDirectory=Path.GetDirectoryName(path)! })?.Dispose()); }
            catch(Exception ex){Show(Ui.Pick($"Запустите WinNotch вручную. {ex.Message}",$"Start WinNotch manually. {ex.Message}"));}
        }
        return 0;
    }

    static string PhysicalPath(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(file.SafeFileHandle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity)
            throw new IOException(Ui.Pick("Не удалось определить фактический путь к пакету.", "Could not resolve the package path."));
        string physical = buffer.ToString();
        return physical.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + physical[8..]
            : physical.StartsWith(@"\\?\", StringComparison.Ordinal) ? physical[4..] : physical;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file,
        StringBuilder path, uint capacity, uint flags);

    // Own a single candidate restart. The worker itself owns the parent/mutex
    // and installation lifecycle; these delegates permit deterministic tests
    // without process, registry, installer or filesystem operations.
    internal sealed class RestartAdmission
    {
        string? target;
        internal void Authorize(string path,Func<string,bool> registered)
        {
            target=null;
            var candidate=AbsolutePath(path);
            RequireInstalledUpdate(candidate!=null&&registered(candidate));
            // No restart capability exists until the MSI-target guard succeeds.
            target=candidate;
        }
        internal void Suppress()=>target=null;
        internal void LaunchIfAuthorized(Func<string,bool> registered,Func<string,bool> exists,Action<string> launch)
        {
            var path=target;
            target=null; // consume even if the recheck or launch fails
            if(path==null||!registered(path)||!exists(path))return;
            launch(path);
        }
    }

    internal static void RequireInstalledUpdate(bool installed)
    {
        if (!installed)
            throw new InvalidOperationException(Ui.Pick("Портативную версию нужно обновлять полной распаковкой проверенного ZIP в новую пустую папку. Текущие файлы не изменены.", "Portable updates require extracting a verified complete ZIP into a new empty folder. Existing files are unchanged."));
    }

    internal static void VerifyHash(string path, byte[] expected)
    {
        using var file = File.OpenRead(path);
        if (!SHA256.HashData(file).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException(Ui.Pick("Контрольная сумма пакета не совпадает.", "Package checksum mismatch."));
    }

    // Validate the full distribution, including notices. Read every entry in
    // bounded chunks; only a uniquely owned temporary EXE is extracted for
    // version inspection, never to the existing portable application folder.
    internal static void VerifyPortablePackage(string archivePath, Version expected)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(archivePath))!;
        var probe = Path.Combine(folder, $".verify-{Guid.NewGuid():N}.exe");
        bool owned = false;
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            if (archive.Entries.Count != PortableFiles.Length) throw InvalidPortable();
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                // Exact root names reject case variants, aliases, directory
                // entries, path traversal/ADS and duplicate files.
                uint attributes = unchecked((uint)entry.ExternalAttributes);
                uint unixType = (attributes >> 16) & 0xF000;
                var dos = (FileAttributes)(attributes & 0xFFFF);
                if (!PortableFiles.Contains(entry.FullName, StringComparer.Ordinal) ||
                    !entries.TryAdd(entry.FullName, entry) ||
                    (unixType != 0 && unixType != 0x8000) ||
                    (dos & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw InvalidPortable();
                long limit = entry.FullName == "WinNotch.exe" ? MaxPayload : MaxNotice;
                if (entry.Length <= 0 || entry.Length > limit || entry.Length > MaxPayload - total)
                    throw InvalidPortable();
                total += entry.Length;
            }
            if (PortableFiles.Any(name => !entries.ContainsKey(name))) throw InvalidPortable();

            using (var output = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                CopyEntry(entries["WinNotch.exe"], output);
            }
            try
            {
                using var image = File.OpenRead(probe);
                using var pe = new PEReader(image);
                var headers = pe.PEHeaders;
                // The distributed single-file apphost is native, not a
                // framework-dependent managed .dll with an entry point.
                if (headers.CorHeader != null || headers.PEHeader?.Magic != PEMagic.PE32Plus ||
                    headers.CoffHeader.Machine != Machine.Amd64 ||
                    !headers.CoffHeader.Characteristics.HasFlag(Characteristics.ExecutableImage) ||
                    headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll))
                    throw InvalidPortable();
            }
            catch (BadImageFormatException) { throw InvalidPortable(); }
            VerifyVersion(probe, expected);
            foreach (string name in PortableFiles.Skip(1))
                CopyEntry(entries[name], Stream.Null);
        }
        finally
        {
            if (owned) File.Delete(probe);
        }
    }

    static void CopyEntry(ZipArchiveEntry entry, Stream destination)
    {
        using var input = entry.Open();
        byte[] buffer = new byte[64 * 1024];
        long readTotal = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (read > entry.Length - readTotal) throw InvalidPortable();
            destination.Write(buffer, 0, read);
            readTotal += read;
        }
        if (readTotal != entry.Length) throw InvalidPortable();
    }

    static InvalidDataException InvalidPortable() => new(Ui.Pick(
        "ZIP не содержит полный и допустимый набор файлов WinNotch и лицензий.",
        "The ZIP does not contain the complete, valid WinNotch and license files."));

    static void ShowPortableReady(string archivePath)
    {
        // The archive remains in the existing update staging area. Only an
        // explicit user action opens its folder; no extraction or restart.
        string text = Ui.Pick(
            $"Полный ZIP проверен по SHA-256 и составу:\n{archivePath}\n\nСкопируйте ZIP в удобное место (старые загрузки очищаются при следующем запуске спустя сутки). Распакуйте ВСЕ файлы в новую пустую папку, завершите текущую версию через трей и запустите WinNotch.exe из новой папки. Для отката сохраните прежнюю папку.\n\nОткрыть папку загрузки?",
            $"The complete ZIP passed SHA-256 and package checks:\n{archivePath}\n\nCopy it to a permanent location (old downloads are cleaned on startup after one day). Extract ALL files into a new empty folder, quit the current version from the tray, and run WinNotch.exe from the new folder. Keep the old folder for rollback.\n\nOpen the download folder?");
        if (MessageBox.Show(text, "WinNotch", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(PhysicalPath(archivePath))!) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning(ex.ToString());
                Show(Ui.Pick($"Откройте папку вручную: {Path.GetDirectoryName(archivePath)}", $"Open the folder manually: {Path.GetDirectoryName(archivePath)}"));
            }
        }
    }

    static void VerifyVersion(string path, Version expected)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) != expected)
            throw new InvalidDataException(Ui.Pick($"Ожидалась версия {expected.ToString(3)}, на диске осталась {info.FileVersion}.", $"Expected version {expected.ToString(3)}, found {info.FileVersion}."));
    }

    static void CleanUp()=>CleanUpFromLocalAppData(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Directory.Exists,Directory.EnumerateDirectories,Directory.GetLastWriteTimeUtc,path=>Directory.Delete(path,true),DateTime.UtcNow);

    internal static void CleanUpFromLocalAppData(string? localAppData,Func<string,bool> exists,
        Func<string,IEnumerable<string>> directories,Func<string,DateTime> lastWrite,Action<string> delete,DateTime now)
    {
        var root=ResolveStagingRoot(localAppData);
        if(root==null||!exists(root))return;
        foreach(var entry in directories(root))
        {
            // Refuse a relative, out-of-root or nested candidate before any
            // metadata read or deletion callback. Only direct GUID children.
            var dir=ResolveStagingChild(root,entry);
            if(dir==null)continue;
            try
            {
                if(now-lastWrite(dir)>TimeSpan.FromDays(1))delete(dir);
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }

    static void Show(string text) => MessageBox.Show(text, "WinNotch", MessageBoxButton.OK, MessageBoxImage.Information);
}
