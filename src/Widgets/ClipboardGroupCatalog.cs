using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WinNotch.Widgets;

// Stable filter/assignment IDs are independent of localization, display aliases
// and chosen colors. Clipboard history remains in-memory, as before.
internal sealed class ClipboardGroupCatalog
{
    internal sealed record Entry(int Id,string? Alias,string? Color);
    sealed record Document(int Version,Entry[] Groups);
    internal const int All=0,Favorites=1,Work=2,Code=3,Images=4,Links=-1,Colors=-2,PlainText=-3;
    static readonly int[] Builtins=[All,Favorites,Code,Links,Colors,Images,PlainText,Work];
    internal static readonly string[] ColorChoices=["#AC60FF","#189FFF","#FF63B0","#19D8DE","#FFB32A","#3BDF72",
        "#8398FF","#FF805E","#C5E66D","#DB80FF","#8CE7FF","#B9BEC8"];
    internal static readonly string[] ParallelColorChoices=["#98DBB0","#B9A2F0","#9CB9FF","#FF8FB6","#5BE0E2","#E5C890",
        "#E5A385","#C07BC1","#6CC892","#D4D5DF","#0A84FF","#E78284"];
    readonly Dictionary<int,Entry> entries;
    readonly string? path;
    readonly bool blocked;
    readonly object queue=new();
    byte[]? expectedBytes;
    Task tail=Task.CompletedTask;
    internal bool PersistenceBlocked=>blocked;
    internal IReadOnlyList<int> FilterIds=>Builtins.Concat(entries.Keys.Where(id=>id>=5).OrderBy(id=>id)).ToArray();
    internal IReadOnlyList<int> AssignableIds=>new[]{All,Work,Code}.Concat(entries.Keys.Where(id=>id>=5).OrderBy(id=>id)).ToArray();

    ClipboardGroupCatalog(IEnumerable<Entry> items,string? path=null,byte[]? original=null,bool blocked=false)
    {
        entries=items.ToDictionary(item=>item.Id);this.path=path;expectedBytes=original;this.blocked=blocked;
    }

    internal static ClipboardGroupCatalog Memory(IEnumerable<string>? names=null)=>new(LegacyEntries(names??[]));
    internal static ClipboardGroupCatalog LoadDefault()
    {
        try
        {
            var folder=Voice.ObsidianNotes.DataFolder;
            return LoadMigrated(Path.Combine(folder,"clipboard-groups.json"),Path.Combine(folder,"clipboard-group-metadata.json"));
        }
        catch{return new([],blocked:true);}
    }
    // Preserve the actual legacy string[] file. Older binaries may be used for
    // rollback and must not interpret a versioned object as an empty group list.
    // The new file is authoritative only after an explicit edit has saved it.
    internal static ClipboardGroupCatalog LoadMigrated(string legacyFile,string metadataFile)
    {
        var metadata=Load(metadataFile);
        if(metadata.blocked||metadata.expectedBytes!=null)return metadata;
        var legacy=Load(legacyFile);
        return new(legacy.entries.Values,metadataFile,blocked:legacy.blocked);
    }
    internal static ClipboardGroupCatalog Load(string file)
    {
        byte[] bytes;
        try{bytes=File.ReadAllBytes(file);}
        catch(FileNotFoundException){return new([],file);}
        catch(DirectoryNotFoundException){return new([],file);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return new([],file,blocked:true);}
        try
        {
            ReadOnlyMemory<byte> content=bytes;
            if(bytes.Length>=3&&bytes[0]==0xEF&&bytes[1]==0xBB&&bytes[2]==0xBF)content=content[3..];
            using var json=JsonDocument.Parse(content);
            if(json.RootElement.ValueKind==JsonValueKind.Array)
            {
                var old=JsonSerializer.Deserialize<string[]>(content.Span)??throw new InvalidDataException();
                return new(LegacyEntries(old),file,bytes);
            }
            var doc=JsonSerializer.Deserialize<Document>(content.Span);
            if(doc is not {Version:1,Groups:not null})throw new InvalidDataException("Unsupported group metadata version");
            var valid=new List<Entry>();
            foreach(var item in doc.Groups)
            {
                if(item==null||item.Id==All||(!Builtins.Contains(item.Id)&&item.Id<5)||
                    valid.Any(previous=>previous.Id==item.Id)||(item.Id>=5&&string.IsNullOrWhiteSpace(item.Alias))||
                    (item.Color!=null&&NormalizeColor(item.Color)==null))throw new InvalidDataException("Invalid group metadata");
                valid.Add(item with{Color=item.Color==null?null:NormalizeColor(item.Color)});
            }
            return new(valid,file,bytes);
        }
        // Never overwrite malformed/unreadable/unknown data with an empty file.
        catch(Exception ex) when(ex is JsonException or InvalidDataException or ArgumentException or OverflowException)
        {return new([],file,bytes,blocked:true);}
    }
    static IEnumerable<Entry> LegacyEntries(IEnumerable<string> names)
    {
        int id=5;
        foreach(var name in names.Where(name=>!string.IsNullOrWhiteSpace(name)))
            yield return new(id++,name,null);
    }

    internal bool Contains(int id)=>Builtins.Contains(id)||entries.ContainsKey(id);
    internal bool CanEdit(int id)=>id!=All&&Contains(id);
    internal string Label(int id)=>entries.TryGetValue(id,out var entry)&&!string.IsNullOrWhiteSpace(entry.Alias)?entry.Alias!:DefaultLabel(id);
    internal string Color(int id,bool impulse,bool parallel=false)=>entries.TryGetValue(id,out var entry)&&entry.Color!=null?entry.Color:DefaultColor(id,impulse,parallel);
    internal string? CustomColor(int id)=>entries.TryGetValue(id,out var entry)?entry.Color:null;
    internal static string DefaultLabel(int id)=>id switch
    {
        All=>Ui.Pick("Все","All"),Favorites=>Ui.Pick("Избранное","Favorites"),Work=>Ui.Pick("Работа","Work"),
        Code=>Ui.Pick("Код","Code"),Images=>Ui.Pick("Картинки","Images"),Links=>Ui.Pick("Ссылки","Links"),
        Colors=>Ui.Pick("Цвета","Colors"),PlainText=>Ui.Pick("Текст","Text"),_=>Ui.Pick("Группа","Group")+" "+id
    };
    internal static string DefaultColor(int id,bool impulse,bool parallel=false)
    {
        int slot=(int)((uint)id%5);
        if(parallel)return id switch
        {
            All=>"#F5F5F7",Favorites=>"#E5C890",Work=>"#98DBB0",Code=>"#B9A2F0",
            Images=>"#5BE0E2",Links=>"#9CB9FF",Colors=>"#FF8FB6",PlainText=>"#929298",
            _=>ParallelColorChoices[(int)((uint)id%(uint)ParallelColorChoices.Length)]
        };
        return impulse?id switch
        {
            All=>"#FFFFFF",Favorites or Work=>"#FFB32A",Code=>"#AC60FF",Images=>"#19D8DE",
            Links=>"#189FFF",Colors=>"#FF63B0",PlainText=>"#B9BEC8",
            _=>new[]{"#FF63B0","#19D8DE","#FFB32A","#AC60FF","#3BDF72"}[slot]
        }:id switch
        {
            All=>"#B9BBC1",Favorites=>"#F6D17B",Work=>"#E4C16C",Code=>"#C5ADFF",Images=>"#82D6B0",
            Links=>"#85C6FF",Colors=>"#F4A8A0",PlainText=>"#ADB2BE",
            _=>new[]{"#E7A8CF","#8DD7DB","#F5B189","#B9C9F0","#A8D69B"}[slot]
        };
    }
    internal string SuggestColor(bool impulse,int id,bool parallel=false)
    {
        var used=FilterIds.Select(item=>Color(item,impulse,parallel)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices=parallel?ParallelColorChoices:ColorChoices;
        return choices.FirstOrDefault(color=>!used.Contains(color))??choices[(int)((uint)id%(uint)choices.Length)];
    }
    internal int Add(string name,bool impulse,bool parallel=false)
    {
        string alias=ValidateAlias(name,null);
        int id=checked(Math.Max(4,entries.Keys.DefaultIfEmpty(4).Max())+1);
        entries.Add(id,new(id,alias,SuggestColor(impulse,id,parallel)));return id;
    }
    internal bool Rename(int id,string name)
    {
        if(!CanEdit(id))throw new ArgumentException("Group cannot be renamed");
        string alias=ValidateAlias(name,id);
        var previous=entries.GetValueOrDefault(id)??new(id,null,null);
        string? value=id<5&&string.Equals(alias,DefaultLabel(id),StringComparison.Ordinal)?null:alias;
        return Change(previous,previous with{Alias=value});
    }
    internal bool SetColor(int id,string? color)
    {
        if(!CanEdit(id))throw new ArgumentException("Group cannot be recolored");
        string? value=color==null?null:NormalizeColor(color)??throw new ArgumentException("Invalid group color");
        var previous=entries.GetValueOrDefault(id)??new(id,null,null);
        return Change(previous,previous with{Color=value});
    }
    bool Change(Entry before,Entry after)
    {
        if(before==after)return false;
        if(after.Id<5&&after.Alias==null&&after.Color==null)entries.Remove(after.Id);
        else entries[after.Id]=after;
        return true;
    }
    string ValidateAlias(string name,int? excluding)
    {
        string value=name.Trim();
        if(value.Length is <1 or >28||value.Any(char.IsControl))throw new ArgumentException("Invalid group name");
        if(FilterIds.Any(id=>id!=excluding&&StringComparer.CurrentCultureIgnoreCase.Equals(Label(id),value)))
            throw new InvalidOperationException("Group already exists");
        return value;
    }
    static string? NormalizeColor(string color)=>color.Length==7&&color[0]=='#'&&color.Skip(1).All(Uri.IsHexDigit)?color.ToUpperInvariant():null;

    // Serialize writes from UI edits; queue order is request order. Existing
    // malformed/unreadable/external modifications block replacement, not migration.
    internal Task SaveAsync()
    {
        if(blocked)return Task.FromException(new IOException("Existing group file could not be read; left unchanged."));
        if(path==null)return Task.CompletedTask;
        var snapshot=new Document(1,entries.Values.OrderBy(e=>e.Id).ToArray());
        lock(queue)
        {
            var previous=tail;
            tail=Task.Run(async()=>
            {
                try{await previous.ConfigureAwait(false);}catch{}
                Save(snapshot);
            });
            return tail;
        }
    }
    internal Task FlushAsync(){lock(queue)return tail;}
    void Save(Document doc)
    {
        string file=path!;
        byte[]? ReadExisting()
        {
            try{return File.ReadAllBytes(file);}
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
        }
        bool Unchanged(byte[]? current)=>expectedBytes==null?current==null:current!=null&&current.SequenceEqual(expectedBytes);
        if(!Unchanged(ReadExisting()))throw new IOException("Group file changed; existing data preserved.");
        var bytes=JsonSerializer.SerializeToUtf8Bytes(doc,new JsonSerializerOptions{WriteIndented=true});
        string directory=Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(directory);
        string temp=Path.Combine(directory,Path.GetFileName(file)+".tmp-"+Guid.NewGuid().ToString("N"));
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(bytes);output.Flush(flushToDisk:true);}
            if(!Unchanged(ReadExisting()))throw new IOException("Group file changed; existing data preserved.");
            File.Move(temp,file,overwrite:expectedBytes!=null);expectedBytes=bytes;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
