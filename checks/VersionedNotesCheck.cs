using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinNotch.Voice;

internal static class VersionedNotesCheck
{
    static int checks;
    static void Check(bool state,string label)
    {
        if(!state)throw new InvalidOperationException(label);
        checks++;Console.WriteLine("OK versioned notes "+label);
    }
    static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
    static bool Fails(Func<Task> run)
    {
        try{run().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();return false;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or InvalidDataException){return true;}
    }
    static bool Conflict(Func<Task> run)
    {
        try{run().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();return false;}
        catch(NoteStoreConflictException){return true;}
    }
    sealed class Fixture
    {
        internal readonly string Json,Text;
        internal readonly VersionedNoteStore Store;
        internal DateTimeOffset Now=new(2026,12,29,18,0,0,TimeSpan.Zero);
        internal Fixture(DirectoryInfo root,string name)
        {
            var folder=root.CreateSubdirectory(name);
            Json=Path.Combine(folder.FullName,"notes.json");Text=Path.Combine(folder.FullName,"note.txt");
            Store=new(Json,Text,()=>Now);
        }
        internal string V2=>Store.FilePath;
        internal void WriteLegacy(params string[] values)=>File.WriteAllText(Json,JsonSerializer.Serialize(values));
        internal VersionedNoteStore.Snapshot Activate()=>Await(Store.ActivateAsync(Await(Store.InspectLegacyAsync()).Token));
        internal VersionedNoteStore.Snapshot Read()=>Await(Store.ReadAsync());
        internal string Bytes()=>File.ReadAllText(V2);
    }

    internal static void Run()
    {
        checks=0;
        var root=Directory.CreateTempSubdirectory("WinNotch-versioned-notes-check-");
        try
        {
            var a=new Fixture(root,"empty");
            var preview=Await(a.Store.InspectLegacyAsync());
            Check(preview.Count==0&&preview.Source==VersionedNoteStore.LegacySource.Empty&&!File.Exists(a.V2),"empty read-only preview does not initialize any store");
            Check(Fails(()=>a.Store.ReadAsync())&&!File.Exists(a.V2),"read requires explicit activation, no fallback creation");
            var s=Await(a.Store.ActivateAsync(preview.Token));
            Check(s.Notes.Count==0&&s.Groups.Count==0&&File.Exists(a.V2)&&!File.Exists(a.Json)&&!File.Exists(a.Text),"explicit first-run activation writes only v2");
            Check(Conflict(()=>a.Store.ActivateAsync(preview.Token))&&Conflict(()=>a.Store.InspectLegacyAsync()),"repeated activation refuses to overwrite an existing v2");

            var f=new Fixture(root,"legacy");
            string[] old=["duplicate","duplicate","","\r\nПривет 🌙\nsecond line","   ","\0literal"];
            f.WriteLegacy(old);File.WriteAllText(f.Text,"shadowed original");
            byte[] original=File.ReadAllBytes(f.Json),shadow=File.ReadAllBytes(f.Text);
            preview=Await(f.Store.InspectLegacyAsync());
            Check(preview.Count==old.Length&&preview.Source==VersionedNoteStore.LegacySource.Json&&!File.Exists(f.V2)&&File.ReadAllBytes(f.Json).SequenceEqual(original),"old arrays previewed read-only including blanks and duplicates");
            File.WriteAllText(f.Text,"modified shadow");
            Check(Conflict(()=>f.Store.ActivateAsync(preview.Token))&&!File.Exists(f.V2),"changed shadowed text source invalidates exact preview");
            File.WriteAllBytes(f.Text,shadow);
            File.AppendAllText(f.Json," ");
            Check(Conflict(()=>f.Store.ActivateAsync(preview.Token))&&!File.Exists(f.V2),"even whitespace byte change between preview and activation requires new preview");
            File.WriteAllBytes(f.Json,original);

            // Interrupted pre-commit migration may leave an owned temp file;
            // it is not an implicit versioned store or safe-to-delete foreign data.
            string orphan=Path.Combine(Path.GetDirectoryName(f.V2)!,"."+Guid.NewGuid().ToString("N")+".tmp");
            File.WriteAllText(orphan,"interrupted synthetic fixture");
            Check(Await(f.Store.InspectLegacyAsync()).Token==preview.Token&&Fails(()=>f.Store.ReadAsync()),"orphan pre-commit temp cannot be treated as current data");
            Directory.CreateDirectory(f.V2);
            Check(Fails(()=>f.Store.ActivateAsync(preview.Token))&&File.ReadAllBytes(f.Json).SequenceEqual(original)&&File.ReadAllBytes(f.Text).SequenceEqual(shadow),"blocked first migration destination leaves legacy unchanged");
            Directory.Delete(f.V2);
            s=Await(f.Store.ActivateAsync(preview.Token));
            Check(s.Notes.Select(n=>n.Text).SequenceEqual(old)&&s.Notes.Select(n=>n.Id).Distinct().Count()==old.Length&&s.Notes.All(n=>n.Id!=Guid.Empty&&n.Title==null&&n.GroupId==null&&n.CreatedAt==null&&n.ModifiedAt==null),"one stable unique ID per occurrence, exact strings, historical dates unknown");
            Check(File.ReadAllBytes(f.Json).SequenceEqual(original)&&File.ReadAllBytes(f.Text).SequenceEqual(shadow)&&File.Exists(orphan),"migration preserves both originals byte-for-byte and does not delete unrelated temp");
            var duplicate1=s.Notes[0].Id;var duplicate2=s.Notes[1].Id;
            var reopened=new VersionedNoteStore(f.Json,f.Text,()=>f.Now);
            Check(Await(reopened.ReadAsync()).Notes.SequenceEqual(s.Notes)&&Await(reopened.ReadAsync()).Revision==s.Revision,"reopened versioned file preserves all IDs and revision");
            Check(LocalNoteStore.Read(f.Json,f.Text).SequenceEqual(old),"existing old reader can still open pre-migration legacy view (not post-migration notes)");

            s=Await(f.Store.AddGroupAsync(s.Revision,"  Work  ","#a1B2c3"));
            var group=s.Groups.Single();
            Check(group.Id!=Guid.Empty&&group.Name=="Work"&&group.Color=="#A1B2C3","group has independent stable ID, trimmed name and canonical color");
            string stableBytes=f.Bytes(),revision=s.Revision;
            Check(Fails(()=>f.Store.AddGroupAsync(revision,"work","#112233"))&&Fails(()=>f.Store.AddGroupAsync(revision," ","#112233"))&&Fails(()=>f.Store.AddGroupAsync(revision,"Bad\nname","#112233"))&&Fails(()=>f.Store.AddGroupAsync(revision,"Other","#GG0000"))&&f.Bytes()==stableBytes,"invalid or duplicate group values never write");
            s=Await(f.Store.UpdateNoteAsync(s.Revision,duplicate1,"renamed content","  Explicit title ",group.Id));
            var edited=s.Notes.Single(n=>n.Id==duplicate1);
            Check(edited.Text=="renamed content"&&edited.Title=="Explicit title"&&edited.GroupId==group.Id&&edited.CreatedAt==null&&edited.ModifiedAt==f.Now&&s.Notes.Single(n=>n.Id==duplicate2).Text=="duplicate","edit/rename one duplicate by ID, no invented creation date");
            revision=s.Revision;
            Check(Await(f.Store.UpdateNoteAsync(revision,duplicate1,edited.Text,edited.Title,edited.GroupId)).Revision==revision,"identical edit is no-op, no timestamp churn");
            f.Now=f.Now.AddHours(1);
            s=Await(f.Store.AddNoteAsync(s.Revision,"new note",groupId:group.Id));
            var added=s.Notes.Last();
            Check(added.CreatedAt==f.Now&&added.ModifiedAt==f.Now&&added.Id!=duplicate1&&added.GroupId==group.Id,"new note records actual injected UTC timestamps");
            f.Now=f.Now.AddHours(-2);
            s=Await(f.Store.UpdateNoteAsync(s.Revision,added.Id,"new note edited",null,group.Id));
            Check(s.Notes.Last().CreatedAt==added.CreatedAt&&s.Notes.Last().ModifiedAt==added.ModifiedAt,"clock regression does not invert created/modified timestamps");
            s=Await(f.Store.UpdateGroupAsync(s.Revision,group.Id,"Personal","#00FF11"));
            Check(s.Groups.Single().Id==group.Id&&s.Groups.Single().Name=="Personal"&&s.Groups.Single().Color=="#00FF11"&&s.Notes.Single(n=>n.Id==duplicate1)==edited,"rename/recolor stable group without rewriting note identities/times");
            s=Await(f.Store.DeleteGroupAsync(s.Revision,group.Id));
            Check(s.Groups.Count==0&&s.Notes.Count==old.Length+1&&s.Notes.All(n=>n.GroupId==null)&&s.Notes.Single(n=>n.Id==duplicate1).Text==edited.Text,"delete group unassigns notes, never deletes or changes their text");
            s=Await(f.Store.DeleteNoteAsync(s.Revision,duplicate2));
            Check(s.Notes.All(n=>n.Id!=duplicate2)&&s.Notes.Single(n=>n.Id==duplicate1).Text==edited.Text,"delete one duplicate leaves the distinct occurrence intact");
            stableBytes=f.Bytes();revision=s.Revision;
            Check(Conflict(()=>f.Store.DeleteNoteAsync(revision,duplicate2))&&Conflict(()=>f.Store.DeleteGroupAsync(revision,group.Id))&&Conflict(()=>f.Store.AddNoteAsync(revision,"x",groupId:group.Id))&&Fails(()=>f.Store.AddNoteAsync(revision,"x","line\nbreak"))&&Fails(()=>f.Store.AddNoteAsync(revision,"\uD800"))&&f.Bytes()==stableBytes,"missing IDs, invalid titles and invalid Unicode fail without writing");

            // Two independent views use exact file CAS under shared FIFO.
            var first=f.Store.AddNoteAsync(revision,"first writer");
            var second=reopened.UpdateNoteAsync(revision,duplicate1,"stale editor",null,null);
            s=Await(first);
            Check(Conflict(()=>second)&&s.Notes.Any(n=>n.Text=="first writer")&&s.Notes.Any(n=>n.Id==duplicate1&&n.Text==edited.Text),"concurrent stale editor refused without losing other writer");
            revision=s.Revision;
            File.AppendAllText(f.V2," ");
            var external=f.Read();
            Check(external.Revision!=revision&&external.Notes.SequenceEqual(s.Notes)&&Conflict(()=>f.Store.AddNoteAsync(revision,"stale exact bytes")),"external same-generation byte edit changes revision, CAS rejects stale view");
            s=external;
            stableBytes=f.Bytes();
            using(var locked=new FileStream(f.V2,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Check(Fails(()=>f.Store.AddNoteAsync(external.Revision,"blocked write"))&&f.Bytes()==stableBytes,"atomic replacement blocked by lock preserves earlier v2 exactly");
            }
            s=Await(f.Store.AddNoteAsync(s.Revision,"retry saved"));
            Check(s.Notes.Count(n=>n.Text=="retry saved")==1&&s.Notes.All(n=>n.Text!="blocked write"),"retry after write failure succeeds once, no partial record");
            Check(Directory.GetFiles(Path.GetDirectoryName(f.V2)!,"*.tmp").SequenceEqual([orphan]),"only synthetic foreign orphan remains after failed replacement, no owned temp leak");

            var voice=Guid.NewGuid();var voice2=Guid.NewGuid();
            string beforeVoice=s.Revision;
            var recording=f.Store.AppendDictationAsync(voice,"same transcript");
            var recording2=reopened.AppendDictationAsync(voice2,"same transcript");
            Await(recording);s=Await(recording2);
            Check(s.Notes.Count(n=>n.Text=="same transcript")==2&&s.Notes.Any(n=>n.Id==voice)&&s.Notes.Any(n=>n.Id==voice2),"serialized voice appends with equal content but different IDs preserve both");
            Check(Await(f.Store.AppendDictationAsync(voice,"same transcript")).Revision==s.Revision&&Conflict(()=>f.Store.AppendDictationAsync(voice,"different content"))&&Conflict(()=>f.Store.AddNoteAsync(beforeVoice,"old manual snapshot")),"same stopped recording ID retry idempotent, different content/stale editor refused");

            // Previous binaries see the old format, cannot overwrite v2, and
            // their later writes block new-format mutation until reconciliation.
            stableBytes=f.Bytes();revision=s.Revision;
            LocalNoteStore.Write(f.Json,["older binary changed legacy"]);
            Check(Conflict(()=>f.Store.ReadAsync())&&Conflict(()=>f.Store.DeleteNoteAsync(revision,voice))&&f.Bytes()==stableBytes&&LocalNoteStore.Read(f.Json,f.Text).SequenceEqual(["older binary changed legacy"]),"old writer divergence fails closed with both datasets preserved");
            File.WriteAllBytes(f.Json,original);
            File.Delete(f.Text);
            Check(Conflict(()=>f.Store.ReadAsync())&&f.Bytes()==stableBytes,"shadowed source deletion detected, no fallback or rewrite");
            File.WriteAllBytes(f.Text,shadow);
            Check(f.Read().Revision==revision&&File.ReadAllBytes(f.Json).SequenceEqual(original)&&File.ReadAllBytes(f.Text).SequenceEqual(shadow),"restored exact source resolves conflict without merging identities");

            // Every corrupt/unknown envelope is a hard failure, not migration.
            var valid=JsonNode.Parse(stableBytes)!.AsObject();
            void Corrupt(Action<JsonObject> mutate,string label)
            {
                var node=(JsonObject)valid.DeepClone();mutate(node);
                var bad=node.ToJsonString();File.WriteAllText(f.V2,bad);
                Check(Fails(()=>f.Store.ReadAsync())&&Fails(()=>f.Store.AddNoteAsync(revision,"must not write"))&&Conflict(()=>f.Store.ActivateAsync(preview.Token))&&f.Bytes()==bad,label);
            }
            Corrupt(n=>n["version"]=3,"unknown schema refused and preserved");
            Corrupt(n=>n.Remove("notes"),"missing required member refused and preserved");
            Corrupt(n=>n["unknownField"]=true,"unknown member refused and preserved");
            Corrupt(n=>n["notes"]![0]!["groupId"]=Guid.NewGuid().ToString(),"dangling group ID refused and preserved");
            Corrupt(n=>n["notes"]![1]!["id"]=n["notes"]![0]!["id"]!.DeepClone(),"duplicate stable ID refused and preserved");
            Corrupt(n=>n["notes"]![0]!["createdAt"]="2027-01-02T00:00:00Z","created timestamp without ordering/modified refused and preserved");
            Corrupt(n=>n["notes"]![0]!["modifiedAt"]="2026-01-02T00:00:00+03:00","non-UTC persisted timestamp rejected");
            File.WriteAllText(f.V2,"{\"version\":2,"+stableBytes.TrimStart()[1..]);
            string duplicateKey=f.Bytes();
            Check(Fails(()=>f.Store.ReadAsync())&&f.Bytes()==duplicateKey,"duplicate JSON property refused");
            File.WriteAllText(f.V2,"{\"version\":2");
            Check(Fails(()=>f.Store.ReadAsync())&&Fails(()=>f.Store.AddGroupAsync(revision,"no","#010101"))&&f.Bytes()=="{\"version\":2","partial/corrupt v2 refuses write and legacy fallback");
            File.WriteAllText(f.V2,stableBytes);
            Check(f.Read().Revision==revision,"queue recovers after failure when exact valid file restored");

            var pending=new Fixture(root,"pending");pending.WriteLegacy("old editor base");
            var pendingPreview=Await(pending.Store.InspectLegacyAsync());
            var editor=Await(ManualNoteDrafts.OpenAsync(pending.Json,pending.Text));
            Check(Fails(()=>pending.Store.ActivateAsync(pendingPreview.Token))&&!File.Exists(pending.V2),"open legacy editor blocks migration");
            ManualNoteDrafts.Stage(editor.Document,["pending draft"]);ManualNoteDrafts.Close(editor.Document);
            Check(Fails(()=>pending.Store.ActivateAsync(pendingPreview.Token))&&!File.Exists(pending.V2)&&LocalNoteStore.Read(pending.Json,pending.Text).SequenceEqual(["old editor base"]),"closed dirty draft blocks migration without writing it automatically");
            Check(Await(ManualNoteDrafts.FlushAsync())&&Conflict(()=>pending.Store.ActivateAsync(pendingPreview.Token)),"after explicit save changed source needs fresh preview");
            Check(pending.Activate().Notes.Single().Text=="pending draft","fresh explicit activation after saved draft includes exact updated text");

            var single=new Fixture(root,"single");
            string bomText="Текст\r\nlegacy 🌿";
            File.WriteAllText(single.Text,bomText,new UnicodeEncoding(false,true,true));
            var singlePreview=Await(single.Store.InspectLegacyAsync());
            Check(singlePreview.Source==VersionedNoteStore.LegacySource.Text&&singlePreview.Count==1&&single.Activate().Notes.Single().Text==bomText&&!File.Exists(single.Json),"UTF-16 BOM legacy note.txt migrates losslessly without creating notes.json");
            var badLegacy=new Fixture(root,"bad-legacy");
            File.WriteAllText(badLegacy.Json,"[null]");File.WriteAllText(badLegacy.Text,"fallback must not hide corrupt JSON");
            Check(Fails(()=>badLegacy.Store.InspectLegacyAsync())&&!File.Exists(badLegacy.V2)&&File.ReadAllText(badLegacy.Json)=="[null]","invalid legacy array is not silently repaired or masked by note.txt");
            File.Delete(badLegacy.Json);File.WriteAllBytes(badLegacy.Text,[0xff,0xfe,0x01]);
            Check(Fails(()=>badLegacy.Store.InspectLegacyAsync())&&!File.Exists(badLegacy.V2),"malformed legacy encoding fails closed rather than replacing characters");
            var huge=new Fixture(root,"huge");
            using(var output=File.Create(huge.Json))output.SetLength(VersionedNoteStore.MaxFileBytes+1L);
            Check(Fails(()=>huge.Store.InspectLegacyAsync())&&new FileInfo(huge.Json).Length==VersionedNoteStore.MaxFileBytes+1L&&!File.Exists(huge.V2),"oversized legacy refused without truncation or allocation based on declared size");
            var limited=new Fixture(root,"limited");limited.WriteLegacy(new string('x',VersionedNoteStore.MaxTextLength+1));
            Check(Fails(()=>limited.Store.InspectLegacyAsync())&&!File.Exists(limited.V2),"oversized single-note migration refused, no silent truncation");
            Console.WriteLine($"OK {checks}/{checks} versioned notes checks (synthetic only; dormant)");
        }
        finally{root.Delete(true);}
    }
}
