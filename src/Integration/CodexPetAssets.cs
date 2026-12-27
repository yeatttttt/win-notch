using System.IO;
using System.Linq;
using System.Text.Json;
using Windows.Management.Deployment;

namespace WinNotch.Integration;

// Read only the ASAR file table and the selected WebP. Never unpack or execute the web client.
internal static class CodexPetAssets
{
    static string? Find()
    {
        var packages = new PackageManager().FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0");
        foreach (var package in packages)
        {
            var file = Path.Combine(package.InstalledLocation.Path,"app","resources","webview.asar");
            if (File.Exists(file)) return file;
        }
        return null;
    }

    internal static async Task<PetLibrary.Pet?> Open(string id)
    {
        var path = Find();
        if (path == null) return null;
        using var archive = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
        using var input = new BinaryReader(archive);
        if (input.ReadUInt32() != 4) return null;
        long payload = 8L + input.ReadUInt32();
        input.ReadUInt32();
        int length = input.ReadInt32();
        if (length is <= 0 or > 16*1024*1024 || payload < 16L+length || payload > archive.Length)
            throw new InvalidDataException();
        using var table = JsonDocument.Parse(input.ReadBytes(length));
        var assets = table.RootElement.GetProperty("files").GetProperty("webview").GetProperty("files")
            .GetProperty("assets").GetProperty("files");
        var prefix = id + "-spritesheet-";
        foreach (var item in assets.EnumerateObject()
            .Where(p => p.Name.StartsWith(prefix,StringComparison.Ordinal) && p.Name.EndsWith(".webp",StringComparison.Ordinal))
            .OrderByDescending(p => p.Value.GetProperty("size").GetInt32()))
        {
            int size = item.Value.GetProperty("size").GetInt32();
            if (size is <= 0 or > 32*1024*1024 || !long.TryParse(item.Value.GetProperty("offset").GetString(),out long offset)
                || offset < 0 || offset > archive.Length - payload - size) continue;
            archive.Position = payload+offset;
            using var sheet = new MemoryStream(input.ReadBytes(size),false);
            try { return await PetLibrary.Decode(sheet,id == "bsod" ? "BSOD" : id); }
            catch (InvalidDataException) { } // The one-row preview is not an animation sheet.
        }
        return null;
    }
}
