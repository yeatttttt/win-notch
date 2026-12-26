using System.IO;
using System.IO.Compression;
using WinNotch;
using WinNotch.Integration;

internal static class UpdateCheck
{
    internal static void Run()
    {
        if (Updates.ParseTag("v0.1.2") != new Version(0, 1, 2, 0) ||
            Updates.ParseTag("v0.1.3-beta") != null || Updates.ParseTag("v0.1") != null)
            throw new Exception("Invalid release version parsing");

        var digest = new string('a', 64);
        if (Convert.ToHexString(Updates.ReadHash([$"{digest}  WinNotch-x64.zip"], "WinNotch-x64.zip"))
            != digest.ToUpperInvariant())
            throw new Exception("Invalid checksum parsing");

        var dir = Directory.CreateTempSubdirectory("WinNotch-update-");
        try
        {
            var target = Path.Combine(dir.FullName, "WinNotch.exe");
            var archive = Path.Combine(dir.FullName, "package.zip");
            var original = new byte[] { 1, 2, 3 };
            File.WriteAllBytes(target, original);
            var binary = typeof(Capsule).Assembly.Location;
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                zip.CreateEntryFromFile(binary, "WinNotch.exe");

            try
            {
                Updates.ReplacePortable(archive, target, new Version(999, 0, 0, 0));
                throw new Exception("Incorrect payload version accepted");
            }
            catch (InvalidDataException)
            {
                if (!File.ReadAllBytes(target).SequenceEqual(original)) throw;
            }

            Updates.ReplacePortable(archive, target, typeof(Capsule).Assembly.GetName().Version!);
            if (!File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(binary)))
                throw new Exception("Portable update did not replace the target");
            Console.WriteLine("OK release version, checksum and portable replacement");
        }
        finally { dir.Delete(true); }
    }
}
