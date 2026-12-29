using System.Globalization;
using System.IO;
using System.Security;

namespace WinNotch.Voice;

internal static class ObsidianNotes
{
    internal static string DataFolder
    {
        get
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local) || !Path.IsPathFullyQualified(local))
                throw new DirectoryNotFoundException(Ui.Pick("Локальное хранилище недоступно.", "Local storage unavailable."));
            return Path.Combine(local, "WinNotch");
        }
    }
    static string VaultSetting => Path.Combine(DataFolder, "obsidian-vault.txt");
    internal record struct Destination(string? Path, bool Requested, bool Available);
    internal record struct SavedNote(bool InVault, string? Path, bool FellBack);

    internal static string LoadVault() => File.Exists(VaultSetting) ? File.ReadAllText(VaultSetting).Trim() : "";

    internal static Destination Plan(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return default;
        try
        {
            if (!Path.IsPathFullyQualified(folder)) return new(null, true, false);
            var path = Path.GetFullPath(folder);
            return new(path, true, Directory.Exists(path));
        }
        catch (Exception ex) when (IsStorageFailure(ex)) { return new(null,true,false); }
    }

    internal static void SetVault(string folder)
    {
        if (folder.Length == 0)
        {
            try { File.Delete(VaultSetting); } catch (DirectoryNotFoundException) { }
            return;
        }
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException(Ui.Pick("Нужен полный путь к папке.", "An absolute folder path is required."));
        Directory.CreateDirectory(DataFolder);
        // Keep a valid configured path even if a removable/network vault is
        // temporarily unavailable. The path never becomes today's local path.
        LocalNoteStore.AtomicText(VaultSetting, Path.GetFullPath(folder), overwrite: true);
    }

    internal static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    static string Validate(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException(Ui.Pick("Заметка пуста.", "The note is empty."), nameof(text));
        return text.Trim();
    }

    internal static string Save(string vault, string text)
    {
        text = Validate(text);
        if (!Path.IsPathFullyQualified(vault) || !Directory.Exists(vault))
            throw new DirectoryNotFoundException(Ui.Pick("Папка хранилища недоступна.", "Vault folder unavailable."));
        var title = Ui.Pick("Голосовая заметка ", "Voice note ") + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        var target = Path.Combine(vault, title + " " + Guid.NewGuid().ToString("N") + ".md");
        LocalNoteStore.AtomicText(target, $"# {title}\n\n{text}\n", overwrite: false);
        return target;
    }

    // Called on the shared FIFO worker. Do not retry a successful vault write
    // locally. If the planned vault disappears before the atomic commit, keep
    // the complete transcription in the same store as manually typed Notes.
    internal static SavedNote SaveResolved(Destination destination, string text, string? local = null, string? legacy = null)
    {
        text = Validate(text);
        if (destination.Available && destination.Path is string target)
        {
            try { return new(true, Save(target,text),false); }
            catch (Exception ex) when (IsStorageFailure(ex)) { }
        }
        LocalNoteStore.Append(local ?? LocalNoteStore.FilePath, legacy ?? LocalNoteStore.LegacyPath, text);
        return new(false,null,destination.Requested);
    }
}
