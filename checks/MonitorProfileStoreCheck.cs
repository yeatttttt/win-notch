using System.Drawing;
using System.IO;
using System.Linq;
using WinNotch.Windowing;

internal static class MonitorProfileStoreCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Monitor profiles store: "+label);checks++;Console.WriteLine("OK monitor profiles "+label);}
    static bool Fails<T>(Action action) where T:Exception
    {try{action();return false;}catch(T){return true;}}
    sealed class Fake(MonitorTopology active):IMonitorLayoutAdapter
    {
        internal MonitorTopology Active=active;internal int Reads,Writes;
        public MonitorTopology Read(){Reads++;return Active;}
        public void Validate(MonitorTopology expected,MonitorTopology desired){if(!expected.SameLayout(Active))throw new MonitorTopologyChangedException("fixture");}
        public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist){Validate(expected,desired);Writes++;Active=desired;}
    }
    static void FreshProof(MonitorTopology original,MonitorTopology horizontal,MonitorLayoutDraft staged)
    {
        var fake=new Fake(original);var controller=new MonitorLayoutController(fake);
        // Current actual geometry differs from staged original; no native write
        // is admitted, then a later fresh read may requalify the terminal status.
        var stale=controller.ApplyAsync(staged).GetAwaiter().GetResult();
        var proof=controller.ReadProfileAsync().GetAwaiter().GetResult();
        Check(stale.Status==MonitorApplyStatus.Stale&&fake.Writes==0&&proof.ReadProof?.Status==MonitorApplyStatus.Unchanged&&
            ReferenceEquals(controller.LastResult,stale)&&proof.Draft?.Original.SameLayout(original)==true,
            "fresh serialized profile proof recovers stale without changing the last outcome");
        fake.Active=horizontal;
        var pending=controller.ApplyAsync(staged).GetAwaiter().GetResult();
        int reads=fake.Reads;
        Check(pending.Pending&&controller.ReadProfileAsync().GetAwaiter().GetResult().ReadProof==null&&fake.Reads==reads,
            "pending temporary layout never qualifies as a saved profile");
        controller.RevertAsync(pending.Token!.Value).GetAwaiter().GetResult();
        using var shutdown=controller.BeginShutdownAsync().GetAwaiter().GetResult().Lease;
        reads=fake.Reads;
        Check(shutdown!=null&&controller.ReadProfileAsync().GetAwaiter().GetResult().ReadProof==null&&fake.Reads==reads,
            "shutdown admission blocks fresh profile discovery");
    }
    internal static void Run()
    {
        checks=0;
        var settled=new MonitorApplyResult(MonitorApplyStatus.Unchanged);
        var a=new MonitorTile(new(10,1,20,1,"fixture:A"),"A",new Rectangle(0,0,2560,1440),MonitorRotation.Landscape,true,"mode-A");
        var b=new MonitorTile(new(10,2,20,2,"fixture:B"),"B",new Rectangle(2560,-240,1080,1920),MonitorRotation.Portrait,false,"mode-B");
        var original=new MonitorTopology([a,b]);
        var profile=MonitorLayoutProfile.Capture(Guid.NewGuid(),"Работа",new(original),settled,false).Profile!;
        var horizontal=new MonitorTopology([a,b with{Bounds=new Rectangle(2560,0,1920,1080),Rotation=MonitorRotation.Landscape}],nativeState:new object());
        var fresh=new MonitorLayoutDraft(horizontal);
        var plan=profile.Plan(fresh,settled,false);
        var draft=fresh.StageExactProfile(plan);
        Check(draft.Dirty&&draft.Preview.Tiles.Single(t=>t.Id==b.Id).Bounds==b.Bounds&&ReferenceEquals(draft.Preview.NativeState,horizontal.NativeState),
            "exact profile staging keeps fresh native cookie and does not Arrange or write");
        Check(ReferenceEquals(fresh.Original,horizontal)&&!fresh.Dirty&&Fails<InvalidOperationException>(()=>fresh.StageExactProfile(profile.Plan(new(original),settled,false))),
            "profile staging is immutable and rejects plan computed against another layout");
        FreshProof(original,horizontal,draft);
        // Two distinct changes in a three-display profile must be one full
        // controller transaction, not successive per-screen writes.
        var c=new MonitorTile(new(10,3,20,3,"fixture:C"),"C",new Rectangle(-1920,0,1920,1080),MonitorRotation.Landscape,false,"mode-C");
        var threeCurrent=new MonitorTopology([a,horizontal.Tiles[1],c]);
        var threeSaved=new MonitorTopology([a,b with{Bounds=new Rectangle(-1080,-240,1080,1920)},c with{Bounds=new Rectangle(2560,0,1920,1080)}]);
        var multi=MonitorLayoutProfile.Capture(Guid.NewGuid(),"Three",new(threeSaved),settled,false).Profile!;
        var clean=new MonitorLayoutDraft(threeCurrent);var multiPlan=multi.Plan(clean,settled,false);
        var multiDraft=clean.StageExactProfile(multiPlan);var threeAdapter=new Fake(threeCurrent);var threeController=new MonitorLayoutController(threeAdapter);
        var transaction=threeController.ApplyAsync(multiDraft).GetAwaiter().GetResult();
        Check(multiPlan.Changes.Count==2&&transaction.Pending&&threeAdapter.Writes==1&&threeAdapter.Active.SameLayout(threeSaved),
            "two changed displays are one exact temporary atomic full-layout transaction");
        threeController.RevertAsync(transaction.Token!.Value).GetAwaiter().GetResult();
        Check(threeAdapter.Writes==2&&threeAdapter.Active.SameLayout(threeCurrent),"multi-display revert restores all original geometry together");
        var temp=Directory.CreateTempSubdirectory("WinNotch-profile-fixture-");
        try
        {
            var file=Path.Combine(temp.FullName,"profiles.json");var store=new MonitorProfileStore(file);
            var missing=store.Read();
            Check(missing.Profiles.Count==0&&!File.Exists(file),"missing profile store is read-only and empty");
            var saved=store.Add(missing,profile);var persisted=store.Read();
            Check(saved.Revision==persisted.Revision&&persisted.Profiles.Single().Name=="Работа"&&persisted.Profiles.Single().Placements.SequenceEqual(profile.Placements),
                "named profile persists exact identities and geometry across reopen");
            var json=File.ReadAllText(file);
            Check(!json.Contains("NativeState")&&!json.Contains("CanRotate")&&!json.Contains("DeviceName"),"profile JSON contains only public geometry identity/mode fields");
            Check(Fails<MonitorProfileConflictException>(()=>store.Remove(missing,profile.Id)),"stale revision refuses removal");
            var duplicate=MonitorLayoutProfile.Capture(Guid.NewGuid(),"работа",new(original),settled,false).Profile!;
            Check(Fails<InvalidDataException>(()=>store.Add(saved,duplicate))&&File.ReadAllText(file)==json,"duplicate case-insensitive name leaves exact bytes untouched");
            Check(Fails<InvalidDataException>(()=>store.Add(saved,profile))&&File.ReadAllText(file)==json,"duplicate identity refuses without overwrite");
            var before=store.Read();File.WriteAllText(file,"{bad");
            Check((Fails<System.Text.Json.JsonException>(()=>store.Add(before,duplicate)))&&File.ReadAllText(file)=="{bad","malformed store is never automatically overwritten");
            File.WriteAllText(file,json.Replace("\"Version\": 1","\"Version\": 1, \"Version\": 1"));
            Check(Fails<System.Text.Json.JsonException>(()=>store.Read()),"duplicate JSON fields fail strict read");
            File.WriteAllText(file,json.Replace("\"Primary\": true,",""));
            Check(Fails<System.Text.Json.JsonException>(()=>store.Read()),"missing required identity-mode fields fail strict read");
            File.WriteAllText(file,json);var restored=store.Read();
            var deleted=store.Remove(restored,profile.Id);
            Check(deleted.Profiles.Count==0&&store.Read().Profiles.Count==0&&File.Exists(file),"explicit remove is metadata-only and durable");
            Check(Fails<MonitorProfileConflictException>(()=>store.Add(restored,profile)),"old snapshot cannot revive a removed profile");
            var next=store.Add(deleted,profile);
            using(var locked=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Check(Fails<IOException>(()=>store.Remove(next,profile.Id)),"temporarily unreadable profile file fails closed");
            Check(store.Read().Profiles.Single().Id==profile.Id&&Directory.GetFiles(temp.FullName,"*.tmp").Length==0,"failure retains prior profile and cleans only owned staging files");
        }
        finally{temp.Delete(true);}
        Console.WriteLine("OK "+checks+" monitor profile store checks (synthetic only)");
    }
}
