using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using WinNotch;
using WinNotch.Integration;

internal static class UpdateCheck
{
    static readonly string[] Notices =
    [
        "NOTICE.txt", "DOTNET-LICENSE.txt", "DOTNET-NOTICES.txt",
        "ZXING-LICENSE.txt", "TINYASR-LICENSE.txt", "MONTSERRAT-OFL.txt"
    ];

    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Release update: " + label);
        Console.WriteLine("OK release update " + label);
    }

    internal static void Run()
    {
        UpdateRestartSafetyCheck.Run();
        UpdateStagingSafetyCheck.Run();
        Check(Updates.ParseTag("v0.1.2") == new Version(0, 1, 2, 0) &&
            Updates.ParseTag("v0.1.3-beta") == null && Updates.ParseTag("v0.1") == null, "strict release tag");

        var digest = new string('a', 64);
        Check(Convert.ToHexString(Updates.ReadHash([$"{digest}  WinNotch-x64.zip"], "WinNotch-x64.zip"))
            == digest.ToUpperInvariant(), "parse SHA-256 manifest");

        // Synthetic files only; never invoke Apply, a real updater, an installer,
        // registry detection, networking or the current user's application folder.
        var dir = Directory.CreateTempSubdirectory("WinNotch-update-");
        try
        {
            var current = dir.CreateSubdirectory("current-portable");
            var staging = dir.CreateSubdirectory("staging");
            var target = Path.Combine(current.FullName, "WinNotch.exe");
            File.WriteAllBytes(target, [1, 2, 3]);
            foreach (string name in Notices)
                File.WriteAllText(Path.Combine(current.FullName, name), "previous license notice " + name);
            File.WriteAllText(Path.Combine(current.FullName, "unrelated.txt"), "preserve user file");
            var original = Directory.GetFiles(current.FullName)
                .ToDictionary(file => Path.GetFileName(file), File.ReadAllBytes, StringComparer.Ordinal);
            var expected = typeof(Capsule).Assembly.GetName().Version!;
            var binary = Path.Combine(AppContext.BaseDirectory, "WinNotch.exe");
            var bytes = File.ReadAllBytes(binary);
            var full = new List<(string Name, byte[] Bytes, uint Attributes)> { ("WinNotch.exe", bytes, 0) };
            full.AddRange(Notices.Select(name => (name, Encoding.UTF8.GetBytes("updated license notice " + name), 0u)));

            void AssertUntouched()
            {
                if (Directory.GetFiles(current.FullName).Length != original.Count ||
                    original.Any(pair => !File.ReadAllBytes(Path.Combine(current.FullName, pair.Key)).SequenceEqual(pair.Value)))
                    throw new Exception("Existing portable files were modified");
                if (Directory.EnumerateFiles(staging.FullName, ".verify-*.exe").Any())
                    throw new Exception("Package verification left executable probe behind");
            }
            string Create(IEnumerable<(string Name, byte[] Bytes, uint Attributes)> entries)
            {
                string archive = Path.Combine(staging.FullName, Guid.NewGuid().ToString("N") + ".zip");
                using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
                foreach (var item in entries)
                {
                    var entry = zip.CreateEntry(item.Name);
                    entry.ExternalAttributes = unchecked((int)item.Attributes);
                    using var output = entry.Open();
                    output.Write(item.Bytes);
                }
                return archive;
            }
            void Reject(string name, IEnumerable<(string Name, byte[] Bytes, uint Attributes)> entries,
                Version? requested = null)
            {
                string archive = Create(entries);
                try
                {
                    Updates.VerifyPortablePackage(archive, requested ?? expected);
                }
                catch (InvalidDataException)
                {
                    AssertUntouched();
                    Check(true, name);
                    return;
                }
                throw new Exception("Invalid portable ZIP accepted: " + name);
            }

            string complete = Create(full);
            byte[] hash = SHA256.HashData(File.ReadAllBytes(complete));
            Updates.VerifyHash(complete, hash);
            Updates.VerifyPortablePackage(complete, expected);
            AssertUntouched();
            Check(true, "complete ZIP validated; old EXE, notices and unrelated file remain unchanged");
            Check(SHA256.HashData(File.ReadAllBytes(complete)).AsSpan().SequenceEqual(hash), "verified ZIP remains byte-for-byte unchanged");
            // File-backed ZIP creation supplies platform-generated entry
            // attributes, unlike the hostile metadata fixtures above.
            var source = dir.CreateSubdirectory("package-source");
            foreach (var item in full) File.WriteAllBytes(Path.Combine(source.FullName, item.Name), item.Bytes);
            var fileBacked = Path.Combine(staging.FullName,"file-backed.zip");
            ZipFile.CreateFromDirectory(source.FullName,fileBacked,CompressionLevel.Optimal,includeBaseDirectory:false);
            Updates.VerifyPortablePackage(fileBacked,expected);
            AssertUntouched();
            Check(true, "file-backed package root entries and normal platform attributes accepted");
            try
            {
                Updates.VerifyHash(complete, new byte[32]);
                throw new Exception("Invalid archive hash accepted");
            }
            catch (InvalidDataException)
            {
                AssertUntouched();
                Check(true, "archive checksum mismatch rejected");
            }

            Reject("old executable-only update refused", full.Take(1));
            foreach (string missing in Notices)
                Reject("missing companion " + missing, full.Where(entry => entry.Name != missing));
            Reject("missing executable", full.Skip(1));
            Reject("wrong executable version", full, new Version(999, 0, 0, 0));
            Reject("DLL renamed to executable", full.Select(e => e.Name == "WinNotch.exe" ? (e.Name, File.ReadAllBytes(typeof(Capsule).Assembly.Location), e.Attributes) : e));
            Reject("non-PE executable", full.Select(e => e.Name == "WinNotch.exe" ? (e.Name, new byte[]{1,2,3}, e.Attributes) : e));
            Reject("empty companion", full.Select(e => e.Name == "NOTICE.txt" ? (e.Name, Array.Empty<byte>(), e.Attributes) : e));
            Reject("oversized companion", full.Select(e => e.Name == "NOTICE.txt" ? (e.Name, new byte[4_000_001], e.Attributes) : e));
            Reject("unexpected executable", [..full, ("extra.exe", new byte[]{1}, 0u)]);
            Reject("unexpected directory", [..full, ("folder/", new byte[]{1}, 0u)]);
            Reject("path traversal", full.Select(e => e.Name == "NOTICE.txt" ? ("../NOTICE.txt", e.Bytes, e.Attributes) : e));
            Reject("absolute Windows path", full.Select(e => e.Name == "NOTICE.txt" ? (@"C:\NOTICE.txt", e.Bytes, e.Attributes) : e));
            Reject("alternate data stream", full.Select(e => e.Name == "NOTICE.txt" ? ("NOTICE.txt:stream", e.Bytes, e.Attributes) : e));
            Reject("case alias", full.Select(e => e.Name == "NOTICE.txt" ? ("notice.txt", e.Bytes, e.Attributes) : e));
            Reject("duplicate entry replacing mandatory companion", full.Select(e => e.Name == "NOTICE.txt" ? ("DOTNET-LICENSE.txt", e.Bytes, e.Attributes) : e));
            Reject("symbolic link attributes", full.Select(e => e.Name == "NOTICE.txt" ? (e.Name, e.Bytes, 0xA0000000u) : e));
            Reject("reparse point attributes", full.Select(e => e.Name == "NOTICE.txt" ? (e.Name, e.Bytes, (uint)FileAttributes.ReparsePoint) : e));
            Reject("directory attributes", full.Select(e => e.Name == "NOTICE.txt" ? (e.Name, e.Bytes, (uint)FileAttributes.Directory) : e));
            string malformed = Path.Combine(staging.FullName,"broken.zip");
            File.WriteAllBytes(malformed, [1,2,3]);
            try
            {
                Updates.VerifyPortablePackage(malformed, expected);
                throw new Exception("Malformed ZIP accepted");
            }
            catch (InvalidDataException)
            {
                AssertUntouched();
                Check(true, "malformed ZIP rejected");
            }

            // The same early guard called by the worker must stop the legacy
            // portable apply path before touching any package/installation files.
            bool denied = false;
            try { Updates.RequireInstalledUpdate(false); }
            catch (InvalidOperationException) { denied = true; }
            Updates.RequireInstalledUpdate(true);
            AssertUntouched();
            Check(denied, "legacy worker refuses portable mutation; MSI route admitted");
        }
        finally { dir.Delete(true); }
    }
}
