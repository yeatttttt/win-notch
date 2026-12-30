using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinNotch.Voice;

internal sealed class NoteStoreConflictException(string message):IOException(message);

// Dormant candidate. No production caller opens or activates this format yet.
// A legacy string[] cannot encode stable identities (equal strings can be
// distinct notes). Explicit one-time activation creates a separate document;
// the two original files are never written, deleted or inferred back into it.
internal sealed class VersionedNoteStore
{
    const int Schema = 2;
    internal const int MaxFileBytes = 32 * 1024 * 1024;
    internal const int MaxNotes = 20000, MaxGroups = 512;
    internal const int MaxTextLength = 1000000, MaxTotalText = 4000000;
    internal const int MaxTitleLength = 256, MaxGroupName = 64;
    static readonly UTF8Encoding utf8 = new(false, true);
    static readonly JsonSerializerOptions json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 16
    };

    internal enum LegacySource { Empty, Json, Text }
    internal sealed record LegacyPreview(string Token,int Count,LegacySource Source);
    internal sealed record Note(
        [property:JsonRequired] Guid Id,
        [property:JsonRequired] string Text,
        [property:JsonRequired] string? Title,
        [property:JsonRequired] Guid? GroupId,
        [property:JsonRequired] DateTimeOffset? CreatedAt,
        [property:JsonRequired] DateTimeOffset? ModifiedAt);
    internal sealed record Group(
        [property:JsonRequired] Guid Id,
        [property:JsonRequired] string Name,
        [property:JsonRequired] string Color);
    // Revision is the exact SHA256 of the current file, not just an in-memory
    // counter. Even an external edit preserving its declared generation fails CAS.
    internal sealed record Snapshot(string Revision,IReadOnlyList<Note> Notes,IReadOnlyList<Group> Groups);
    sealed record Envelope(
        [property:JsonRequired] int Version,
        [property:JsonRequired] string LegacyToken,
        [property:JsonRequired] Note[] Notes,
        [property:JsonRequired] Group[] Groups);
    sealed record Loaded(Envelope Value,string Revision);
    sealed record LegacyData(string Token,LegacySource Source,string[] Items);
    readonly string legacyJson, legacyText, file;
    readonly Func<DateTimeOffset> now;
    internal string FilePath=>file;

    internal VersionedNoteStore(string legacyJson,string legacyText,Func<DateTimeOffset>? now=null)
    {
        if(!Path.IsPathFullyQualified(legacyJson)||!Path.IsPathFullyQualified(legacyText))
            throw new ArgumentException("Absolute notes paths are required.");
        this.legacyJson=Path.GetFullPath(legacyJson);
        this.legacyText=Path.GetFullPath(legacyText);
        file=Path.ChangeExtension(this.legacyJson,".v2.json");
        if(string.Equals(this.legacyJson,this.legacyText,StringComparison.OrdinalIgnoreCase)||
           string.Equals(this.legacyText,file,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Notes storage paths must be distinct.");
        this.now=now??(()=>DateTimeOffset.UtcNow);
    }

    // All operations share the existing Notes/dictation FIFO. In particular,
    // activation must not bypass a pending manual editor commit. Legacy code
    // remains unchanged until a separately reviewed joint UI + voice switch.
    internal Task<LegacyPreview> InspectLegacyAsync()=>LocalNoteStore.Queue(()=>
    {
        RequireNotActivated();
        var source=ReadLegacy(parse:true);
        return new LegacyPreview(source.Token,source.Items.Length,source.Source);
    });
    internal Task<Snapshot> ActivateAsync(string expectedLegacyToken)=>LocalNoteStore.Queue(()=>
    {
        RequireNotActivated();
        var source=ReadLegacy(parse:true);
        if(!string.Equals(source.Token,expectedLegacyToken,StringComparison.Ordinal))throw ChangedLegacy();
        // Refuse an open/dirty legacy editor without flushing it. A
        // changed source requires a new preview; don't silently migrate edits.
        ManualNoteDrafts.AssertMigrationAvailable(legacyJson);
        if(!string.Equals(ReadLegacy(parse:false).Token,source.Token,StringComparison.Ordinal))throw ChangedLegacy();
        var value=new Envelope(Schema,source.Token,
            source.Items.Select(text=>new Note(Guid.NewGuid(),text,null,null,null,null)).ToArray(),[]);
        var encoded=Encode(value);
        RequireNotActivated();
        VerifyLegacy(value.LegacyToken);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LocalNoteStore.AtomicText(file,encoded,overwrite:false);
        return View(value,Hash(utf8.GetBytes(encoded)));
    });
    internal Task<Snapshot> ReadAsync()=>LocalNoteStore.Queue(()=>AsSnapshot(Read()));

    internal Task<Snapshot> AddNoteAsync(string expectedRevision,string text,string? title=null,Guid? groupId=null)=>Mutate(expectedRevision,value=>
    {
        RequireGroup(value,groupId);ValidateText(text);
        var at=Timestamp();
        return value with {Notes=[..value.Notes,new Note(Guid.NewGuid(),text,NormalizeTitle(title),groupId,at,at)]};
    });
    internal Task<Snapshot> UpdateNoteAsync(string expectedRevision,Guid id,string text,string? title,Guid? groupId)=>Mutate(expectedRevision,value=>
    {
        RequireGroup(value,groupId);ValidateText(text);
        title=NormalizeTitle(title);
        int index=RequireNote(value,id);
        var old=value.Notes[index];
        if(old.Text==text&&old.Title==title&&old.GroupId==groupId)return value;
        var items=value.Notes.ToArray();
        items[index]=old with {Text=text,Title=title,GroupId=groupId,ModifiedAt=Timestamp(old)};
        return value with {Notes=items};
    });
    internal Task<Snapshot> DeleteNoteAsync(string expectedRevision,Guid id)=>Mutate(expectedRevision,value=>
    {
        RequireNote(value,id);
        return value with {Notes=value.Notes.Where(note=>note.Id!=id).ToArray()};
    });
    internal Task<Snapshot> AddGroupAsync(string expectedRevision,string name,string color)=>Mutate(expectedRevision,value=>
    {
        name=NormalizeGroupName(name);color=NormalizeColor(color);
        RequireUniqueGroupName(value,name,null);
        return value with {Groups=[..value.Groups,new Group(Guid.NewGuid(),name,color)]};
    });
    internal Task<Snapshot> UpdateGroupAsync(string expectedRevision,Guid id,string name,string color)=>Mutate(expectedRevision,value=>
    {
        int index=RequireGroupIndex(value,id);
        name=NormalizeGroupName(name);color=NormalizeColor(color);
        RequireUniqueGroupName(value,name,id);
        var old=value.Groups[index];
        if(old.Name==name&&old.Color==color)return value;
        var groups=value.Groups.ToArray();
        groups[index]=old with {Name=name,Color=color};
        return value with {Groups=groups};
    });
    // Deleting a group unassigns its notes, never deletes their text. Name/color
    // changes do not touch their IDs or invent note creation timestamps.
    internal Task<Snapshot> DeleteGroupAsync(string expectedRevision,Guid id)=>Mutate(expectedRevision,value=>
    {
        RequireGroupIndex(value,id);
        var at=Timestamp();
        return value with {Groups=value.Groups.Where(group=>group.Id!=id).ToArray(),
            Notes=value.Notes.Select(note=>note.GroupId!=id?note:note with { GroupId=null,ModifiedAt=Latest(at,note) }).ToArray()};
    });

    // For future dictation integration: caller chooses one persistent note ID
    // per stopped recording/retry. Queue-bound (already inside SaveResolved's
    // FIFO in the future), so don't enqueue recursively. Public-to-tests async
    // wrapper simulates that boundary without starting a microphone.
    internal Task<Snapshot> AppendDictationAsync(Guid id,string transcript)=>LocalNoteStore.Queue(()=>AppendDictationOnQueue(id,transcript));
    internal Snapshot AppendDictationOnQueue(Guid id,string transcript)
    {
        if(id==Guid.Empty||string.IsNullOrWhiteSpace(transcript))throw new ArgumentException("A note ID and transcript are required.");
        ValidateText(transcript);
        var current=Read();
        var old=current.Value.Notes.FirstOrDefault(note=>note.Id==id);
        if(old!=null)
        {
            if(old.Text==transcript&&old.Title==null&&old.GroupId==null)return AsSnapshot(current);
            throw new NoteStoreConflictException("Dictation note ID already exists with different content.");
        }
        var at=Timestamp();
        return Commit(current,current.Value with {Notes=[..current.Value.Notes,new Note(id,transcript,null,null,at,at)]});
    }

    Task<Snapshot> Mutate(string expectedRevision,Func<Envelope,Envelope> change)=>LocalNoteStore.Queue(()=>
    {
        var current=Read();
        if(!string.Equals(current.Revision,expectedRevision,StringComparison.Ordinal))throw ChangedNotes();
        return Commit(current,change(current.Value));
    });
    Snapshot Commit(Loaded current,Envelope next)
    {
        if(ReferenceEquals(current.Value,next))return AsSnapshot(current);
        var encoded=Encode(next);
        // Repeat exact source/state checks after serialization. The app mutex
        // and FIFO serialize supported writers, not arbitrary external editors.
        // A divergent older app's legacy files are never merged or replaced.
        var observed=Read();
        if(observed.Revision!=current.Revision)throw ChangedNotes();
        LocalNoteStore.AtomicText(file,encoded,overwrite:true);
        return View(next,Hash(utf8.GetBytes(encoded)));
    }
    Loaded Read()
    {
        var bytes=ReadBounded(file)??throw new InvalidOperationException("Versioned notes have not been activated.");
        var value=JsonSerializer.Deserialize<Envelope>(bytes,json)??throw Invalid();
        ValidateEnvelope(value);VerifyLegacy(value.LegacyToken);
        return new(value,Hash(bytes));
    }
    void RequireNotActivated()
    {
        // Only confirmed not-found means eligible for migration. An existing
        // unreadable, corrupt or future-version file is still NOT a fresh store.
        if(ReadBounded(file)!=null)throw new NoteStoreConflictException("Versioned notes already exist; do not activate again.");
    }
    void VerifyLegacy(string token)
    {
        if(ReadLegacy(parse:false).Token!=token)throw ChangedLegacy();
    }
    LegacyData ReadLegacy(bool parse)
    {
        // Hash BOTH legacy files, even the shadowed note.txt, including an
        // absent-file marker. No identity joins, normalizing or deduplication.
        var sourceJson=ReadBounded(legacyJson);
        var sourceText=ReadBounded(legacyText);
        var token=Hash(utf8.GetBytes("json:"+(sourceJson==null?"-":Hash(sourceJson))+";text:"+(sourceText==null?"-":Hash(sourceText))));
        var source=sourceJson!=null?LegacySource.Json:sourceText!=null?LegacySource.Text:LegacySource.Empty;
        string[] items=[];
        if(parse)
        {
            if(sourceJson!=null)items=JsonSerializer.Deserialize<string[]>(Decode(sourceJson),json)??throw Invalid();
            else if(sourceText!=null)items=[Decode(sourceText)];
            ValidateLegacy(items);
        }
        return new(token,source,items);
    }
    static byte[]? ReadBounded(string path)
    {
        try
        {
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length>MaxFileBytes)throw new InvalidDataException("Notes file exceeds the supported size; original preserved.");
            byte[] data=new byte[(int)input.Length];
            input.ReadExactly(data);
            // FileShare.Read forbids another Windows writer during this read.
            if(input.ReadByte()!=-1)throw new IOException("Notes file changed during read.");
            return data;
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    static string Decode(byte[] bytes)
    {
        // Match legacy BOM detection without replacement characters. Malformed
        // encoding is not faithfully migratable; refuse instead of changing it.
        var span=bytes.AsSpan();
        if(span.StartsWith(new byte[]{0x00,0x00,0xfe,0xff}))return new UTF32Encoding(true,true,true).GetString(span[4..]);
        if(span.StartsWith(new byte[]{0xff,0xfe,0x00,0x00}))return new UTF32Encoding(false,true,true).GetString(span[4..]);
        if(span.StartsWith(new byte[]{0xfe,0xff}))return new UnicodeEncoding(true,true,true).GetString(span[2..]);
        if(span.StartsWith(new byte[]{0xff,0xfe}))return new UnicodeEncoding(false,true,true).GetString(span[2..]);
        if(span.StartsWith(new byte[]{0xef,0xbb,0xbf}))span=span[3..];
        return utf8.GetString(span);
    }
    static string Hash(byte[] value)=>Convert.ToHexString(SHA256.HashData(value));
    static Snapshot AsSnapshot(Loaded value)=>View(value.Value,value.Revision);
    static Snapshot View(Envelope value,string revision)=>new(revision,Array.AsReadOnly(value.Notes),Array.AsReadOnly(value.Groups));
    static string Encode(Envelope value)
    {
        ValidateEnvelope(value);
        var text=JsonSerializer.Serialize(value,json);
        if(utf8.GetByteCount(text)>MaxFileBytes)throw new InvalidDataException("Notes file exceeds the supported size; original preserved.");
        return text;
    }
    static void ValidateLegacy(string[] items)
    {
        if(items.Length>MaxNotes)throw Invalid();
        long length=0;
        foreach(var text in items){ValidateText(text);length+=text.Length;}
        if(length>MaxTotalText)throw Invalid();
    }
    static void ValidateEnvelope(Envelope value)
    {
        if(value.Version!=Schema||value.LegacyToken==null||value.LegacyToken.Length!=64||
           !value.LegacyToken.All(Uri.IsHexDigit)||value.Notes==null||value.Groups==null||
           value.Notes.Length>MaxNotes||value.Groups.Length>MaxGroups)throw Invalid();
        var groups=new HashSet<Guid>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in value.Groups)
        {
            if(group==null||group.Id==Guid.Empty||!groups.Add(group.Id)||group.Name!=NormalizeGroupName(group.Name)||
               !names.Add(group.Name)||group.Color!=NormalizeColor(group.Color))throw Invalid();
        }
        var ids=new HashSet<Guid>();long total=0;
        foreach(var note in value.Notes)
        {
            if(note==null||note.Id==Guid.Empty||!ids.Add(note.Id)||
               (note.GroupId is Guid id&&!groups.Contains(id))||note.Title!=NormalizeTitle(note.Title)||
               (note.CreatedAt is DateTimeOffset created&&(created.Offset!=TimeSpan.Zero||note.ModifiedAt==null||note.ModifiedAt<created))||
               (note.ModifiedAt is DateTimeOffset modified&&modified.Offset!=TimeSpan.Zero))throw Invalid();
            ValidateText(note.Text);total+=note.Text.Length;
        }
        if(total>MaxTotalText)throw Invalid();
    }
    static void ValidateText(string text)
    {
        if(text==null||text.Length>MaxTextLength)throw Invalid();
        _=utf8.GetByteCount(text); // reject unmatched UTF-16 surrogate, never replace it
    }
    static string? NormalizeTitle(string? title)
    {
        if(string.IsNullOrWhiteSpace(title))return null;
        title=title.Trim();
        if(title.Length>MaxTitleLength||title.Any(char.IsControl))throw new ArgumentException("Invalid note title.");
        _=utf8.GetByteCount(title);
        return title;
    }
    static string NormalizeGroupName(string name)
    {
        if(string.IsNullOrWhiteSpace(name))throw new ArgumentException("Group name required.");
        name=name.Trim();
        if(name.Length>MaxGroupName||name.Any(char.IsControl))throw new ArgumentException("Invalid group name.");
        _=utf8.GetByteCount(name);
        return name;
    }
    static string NormalizeColor(string color)
    {
        if(color==null||color.Length!=7||color[0]!='#'||!color.AsSpan(1).ToString().All(Uri.IsHexDigit))
            throw new ArgumentException("Group color must be #RRGGBB.");
        return color.ToUpperInvariant();
    }
    static void RequireUniqueGroupName(Envelope value,string name,Guid? except)
    {
        if(value.Groups.Any(group=>group.Id!=except&&string.Equals(group.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A group with this name already exists.");
    }
    static int RequireNote(Envelope value,Guid id)
    {
        int index=Array.FindIndex(value.Notes,note=>note.Id==id);
        if(index<0)throw new NoteStoreConflictException("Note no longer exists.");
        return index;
    }
    static int RequireGroupIndex(Envelope value,Guid id)
    {
        int index=Array.FindIndex(value.Groups,group=>group.Id==id);
        if(index<0)throw new NoteStoreConflictException("Group no longer exists.");
        return index;
    }
    static void RequireGroup(Envelope value,Guid? id){if(id.HasValue)RequireGroupIndex(value,id.Value);}
    DateTimeOffset Timestamp()=>now().ToUniversalTime();
    DateTimeOffset Timestamp(Note note)=>Latest(Timestamp(),note);
    static DateTimeOffset Latest(DateTimeOffset at,Note note)=>note.ModifiedAt is DateTimeOffset prior&&prior>at?prior:at;
    static InvalidDataException Invalid()=>new("Invalid or oversized notes store; original preserved.");
    static NoteStoreConflictException ChangedLegacy()=>new("Legacy notes changed after preview or activation; both stores preserved; a manual reconciliation is required.");
    static NoteStoreConflictException ChangedNotes()=>new("Notes changed on disk; reload before making changes.");
}
