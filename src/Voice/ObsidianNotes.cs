using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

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
    // One process-wide gate shared by the explicit Settings CAS and the
    // existing dictation path writer. No target folder I/O under this gate.
    static readonly object vaultGate=new();
    const int MaxSettingBytes=256*1024;
    const int MaxPathChars=32767;

    internal sealed class VaultSettingSnapshot
    {
        readonly byte[]? bytes;
        internal string SettingFile {get;}
        internal string Value {get;}
        internal bool Present=>bytes!=null;
        internal VaultSettingSnapshot(string settingFile,string value,byte[]? content)
        {SettingFile=settingFile;Value=value;bytes=content?.ToArray();}
        internal bool Same(VaultSettingSnapshot other)=>
            string.Equals(SettingFile,other.SettingFile,StringComparison.OrdinalIgnoreCase)&&
            (bytes==null ? other.bytes==null : other.bytes!=null&&bytes.AsSpan().SequenceEqual(other.bytes));
    }
    internal sealed class VaultSettingConflictException:IOException
    {
        internal VaultSettingConflictException():base(Ui.Pick("Путь Obsidian изменился. Обновите настройки и повторите сохранение.",
            "The Obsidian path changed. Reload settings and try again.")){}
    }
    internal record struct Destination(string? Path, bool Requested, bool Available);
    internal record struct SavedNote(bool InVault, string? Path, bool FellBack);

    internal static string LoadVault()=>ReadVaultSetting().Value;

    // settingFile argument is for isolated fixtures; runtime uses the one
    // existing local sidecar. Missing is distinct from access/encoding failure.
    internal static VaultSettingSnapshot ReadVaultSetting(string? settingFile=null)
    {
        string file=NormalizeSettingPath(settingFile??VaultSetting);
        lock(vaultGate)return ReadVaultCore(file);
    }

    internal static VaultSettingSnapshot SaveVaultIfUnchanged(VaultSettingSnapshot expected,string folder)
    {
        ArgumentNullException.ThrowIfNull(expected);
        string normalized=NormalizeVaultPath(folder);
        lock(vaultGate)
        {
            var current=ReadVaultCore(expected.SettingFile);
            if(!expected.Same(current))throw new VaultSettingConflictException();
            return SaveVaultCore(current,normalized);
        }
    }

    static string NormalizeSettingPath(string file)
    {
        if(!Path.IsPathFullyQualified(file))throw new ArgumentException("Vault setting path must be absolute.");
        return Path.GetFullPath(file);
    }

    // Only classify a missing sidecar in an accessible parent as absent.
    // A disconnected drive, inaccessible ancestor or file used as a parent
    // must not be interpreted as a fresh empty setting.
    static void CheckMissingParent(string file)
    {
        string? parent=Path.GetDirectoryName(file);
        while(!string.IsNullOrEmpty(parent))
        {
            try
            {
                if((File.GetAttributes(parent)&FileAttributes.Directory)==0)
                    throw new IOException("Vault setting parent is not a directory.");
                return;
            }
            catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException)
            {
                string? next=Path.GetDirectoryName(parent);
                if(string.IsNullOrEmpty(next)||string.Equals(parent,next,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Vault setting storage unavailable.",ex);
                parent=next;
            }
        }
        throw new IOException("Vault setting storage unavailable.");
    }

    static VaultSettingSnapshot ReadVaultCore(string file)
    {
        byte[] bytes;
        try
        {
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            long size=input.Length;
            if(size>MaxSettingBytes)throw new InvalidDataException("Vault setting is too large.");
            bytes=new byte[(int)size];
            input.ReadExactly(bytes);
            if(input.ReadByte()!=-1)throw new IOException("Vault setting changed while reading.");
        }
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException)
        {
            CheckMissingParent(file);
            return new(file,"",null);
        }
        // Preserve the legacy ReadAllText / Trim semantics for valid Unicode
        // BOMs, but never silently substitute malformed bytes.
        return new(file,DecodeSetting(bytes),bytes);
    }

    static string DecodeSetting(byte[] bytes)
    {
        ReadOnlySpan<byte> prefix=bytes;
        Encoding encoding=new UTF8Encoding(false,true);
        int start=0;
        if(prefix.StartsWith(new byte[]{0xFF,0xFE,0,0})){encoding=new UTF32Encoding(false,false,true);start=4;}
        else if(prefix.StartsWith(new byte[]{0,0,0xFE,0xFF})){encoding=new UTF32Encoding(true,false,true);start=4;}
        else if(prefix.StartsWith(new byte[]{0xEF,0xBB,0xBF}))start=3;
        else if(prefix.StartsWith(new byte[]{0xFF,0xFE})){encoding=new UnicodeEncoding(false,false,true);start=2;}
        else if(prefix.StartsWith(new byte[]{0xFE,0xFF})){encoding=new UnicodeEncoding(true,false,true);start=2;}
        try{return encoding.GetString(bytes,start,bytes.Length-start).Trim();}
        catch(DecoderFallbackException ex){throw new InvalidDataException("Vault setting contains invalid text.",ex);}
    }

    static string NormalizeVaultPath(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string value=folder.Trim().Replace('/','\\');
        if(value.Length==0)return "";
        // Only ordinary fully qualified drive/UNC filesystem paths. No
        // device namespace or alternate data stream, and no path probing.
        bool drive=value.Length>=3&&char.IsAsciiLetter(value[0])&&value[1]==':'&&value[2]=='\\';
        bool unc=value.StartsWith(@"\\",StringComparison.Ordinal);
        if(value.Length>MaxPathChars||!Path.IsPathFullyQualified(value)||(!drive&&!unc)||
           value.StartsWith(@"\\.\",StringComparison.Ordinal)||value.StartsWith(@"\\?\",StringComparison.Ordinal)||
           value.Any(c=>c<32||c is '"' or '<' or '>' or '|' or '?' or '*')||
           (drive?value.AsSpan(2).Contains(':'):value.Contains(':')))
            throw new ArgumentException(Ui.Pick("Нужен полный путь к папке.","An absolute folder path is required."));
        if(unc)
        {
            var parts=value[2..].Split('\\');
            if(parts.Length<2||string.IsNullOrWhiteSpace(parts[0])||string.IsNullOrWhiteSpace(parts[1])||
                parts[0] is "." or ".."||parts[1] is "." or "..")
                throw new ArgumentException(Ui.Pick("Нужен полный путь к сетевой папке.","An absolute network folder path is required."));
        }
        string full=Path.GetFullPath(value);
        // Reject unpaired surrogates rather than having the legacy UTF-8
        // writer silently substitute a character and change the path.
        if(full.Length>MaxPathChars||new UTF8Encoding(false,true).GetByteCount(full)>MaxSettingBytes)
            throw new ArgumentException("Vault folder path is too long.");
        return full;
    }

    static VaultSettingSnapshot SaveVaultCore(VaultSettingSnapshot current,string normalized)
    {
        // No disk churn on each unchanged dictation Start. An absent/empty
        // setting already means Notes; explicit nonempty→empty is one atomic
        // empty file, understood by the previous binary's ReadAllText.Trim.
        if(string.Equals(current.Value,normalized,StringComparison.Ordinal))return current;
        Directory.CreateDirectory(Path.GetDirectoryName(current.SettingFile)!);
        // Missing baseline: never overwrite a file created independently
        // after the check. Existing baseline: atomic replacement under the
        // shared in-process gate (not an OS-wide compare-and-swap).
        LocalNoteStore.AtomicText(current.SettingFile,normalized,overwrite:current.Present);
        return new(current.SettingFile,normalized,new UTF8Encoding(false).GetBytes(normalized));
    }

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

    internal static void SetVault(string folder)=>SetVault(folder,VaultSetting);

    internal static void SetVault(string folder,string settingFile)
    {
        string normalized=NormalizeVaultPath(folder),file=NormalizeSettingPath(settingFile);
        lock(vaultGate)
        {
            // Legacy explicit path writer remains supported. Operations with
            // malformed/unreadable settings fail closed, not silent repair.
            _=SaveVaultCore(ReadVaultCore(file),normalized);
        }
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
