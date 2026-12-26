using System.Globalization;
using System.IO;
using System.Text;

namespace WinNotch.Voice;

internal static class ObsidianNotes
{
    internal static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch");
    static string VaultSetting => Path.Combine(DataFolder, "obsidian-vault.txt");

    internal static string LoadVault() => File.Exists(VaultSetting) ? File.ReadAllText(VaultSetting).Trim() : "";

    internal static void SetVault(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Папка хранилища недоступна.");
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(VaultSetting + ".tmp", Path.GetFullPath(folder));
        File.Move(VaultSetting + ".tmp", VaultSetting, true);
    }

    internal static string Save(string vault, string text)
    {
        if (!Directory.Exists(vault)) throw new DirectoryNotFoundException("Папка хранилища недоступна.");
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Заметка пуста.", nameof(text));
        var title = "Голосовая заметка " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        var id = Guid.NewGuid().ToString("N");
        var target = Path.Combine(vault, title + " " + id[..8] + ".md");
        var temporary = Path.Combine(vault, "." + id + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write($"# {title}\n\n{text.Trim()}\n");
            File.Move(temporary, target);
            return target;
        }
        finally { File.Delete(temporary); }
    }
}
