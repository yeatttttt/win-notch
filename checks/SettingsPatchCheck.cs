using System.IO;
using System.Linq;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;

internal static class SettingsPatchCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Settings patches: "+label);checks++;Console.WriteLine("OK Settings patches "+label);}
    internal static void Run()
    {
        checks=0;var folder=Directory.CreateTempSubdirectory("WinNotch-settings-patch-");
        try
        {
            string file=Path.Combine(folder.FullName,"settings.json");
            var baseline=new Preferences(SectionFirst:true,Accent:6,Theme:2,City:"Kazan",AutoClipboard:false,GameOverlay:false,LastSection:Capsule.CompactTab.System,
                Position:new("synthetic-original",DockEdge.Top,false),PinnedUtility:PinnedUtility.Timer);
            Preferences.QueueFileUpdate(file,_=>baseline).GetAwaiter().GetResult();
            var unsafeDraft=baseline with{Accent=4,English=true,Density=CollapsedDensity.Detailed,SectionHiddenTabs=1<<(int)Capsule.CompactTab.Weather,
                AutoClipboard=true,GameOverlay=true,GameShortcut="Ctrl+F10",Metrics=GameMetrics.Cpu,SectionFirst=false,Compact=!baseline.Compact,Position=new("different",DockEdge.Left,true),
                City="Moscow",PinnedUtility=PinnedUtility.Notes,VideoHeight=720};
            var ordinary=Preferences.OrdinaryOptionsDraft(baseline,unsafeDraft);
            Check(ordinary.Accent==4&&ordinary.English&&ordinary.Density==CollapsedDensity.Detailed&&ordinary.SectionHiddenTabs==unsafeDraft.SectionHiddenTabs,"ordinary deliberate visual/layout fields projected");
            Check(!ordinary.AutoClipboard&&!ordinary.GameOverlay&&ordinary.GameShortcut==baseline.GameShortcut&&ordinary.Metrics==baseline.Metrics&&ordinary.SectionFirst==baseline.SectionFirst&&ordinary.Compact==baseline.Compact&&ordinary.Position==baseline.Position,
                "capture/global hooks/legacy mode/dock remain explicit");
            Check(ordinary.City==baseline.City&&ordinary.PinnedUtility==baseline.PinnedUtility&&ordinary.VideoHeight==baseline.VideoHeight&&ordinary.Theme==2,"runtime fields and hidden saved theme not rewritten");
            var concurrent=Preferences.QueueFileUpdate(file,p=>p with{City="Minsk",PinnedUtility=PinnedUtility.Color,LastSection=Capsule.CompactTab.Player,Position=new("new-screen",DockEdge.Right,true),VideoHeight=2160}).GetAwaiter().GetResult();
            var committed=Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,baseline,ordinary,rejectConflicts:true)).GetAwaiter().GetResult();
            Check(committed.Accent==4&&committed.English&&committed.City=="Minsk"&&committed.PinnedUtility==PinnedUtility.Color&&committed.LastSection==Capsule.CompactTab.Player&&committed.Position==concurrent.Position&&committed.VideoHeight==2160,
                "durable field patch merges latest unrelated runtime fields rather than stale editor snapshot");
            var edited=committed with{Accent=1};Preferences.QueueFileUpdate(file,p=>p with{Accent=3}).GetAwaiter().GetResult();var actual=File.ReadAllBytes(file);
            try{Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,committed,edited,rejectConflicts:true)).GetAwaiter().GetResult();throw new InvalidOperationException("Conflicting write unexpectedly allowed");}
            catch(Preferences.SettingsConflictException){}
            Check(File.ReadAllBytes(file).SequenceEqual(actual),"same-field concurrent conflict rejects entire write before altering durable bytes");
            var newest=Preferences.LoadFile(file);
            var replay=Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,committed,committed with{Accent=3},rejectConflicts:true)).GetAwaiter().GetResult();
            Check(replay.Accent==3&&replay.Position==newest.Position,"idempotent desired current value does not conflict or alter unrelated fields");
            try{Preferences.QueueFileUpdate(file,p=>Preferences.PatchCityIfUnchanged(p,"Kazan","Moscow")).GetAwaiter().GetResult();throw new InvalidOperationException("Old city unexpectedly changed");}
            catch(Preferences.SettingsConflictException){}
            Check(Preferences.LoadFile(file).City=="Minsk","stale city editor cannot overwrite newer committed city");
            var city=Preferences.QueueFileUpdate(file,p=>Preferences.PatchCityIfUnchanged(p,"Minsk","  Kazan  ")).GetAwaiter().GetResult();
            Check(city.City=="Kazan"&&city.Accent==3,"explicit city trims only its own field and preserves actual accent");
            actual=File.ReadAllBytes(file);
            try{Preferences.QueueFileUpdate(file,p=>Preferences.PatchCityIfUnchanged(p,"Kazan","x\nz")).GetAwaiter().GetResult();throw new InvalidOperationException("Invalid query unexpectedly written");}
            catch(ArgumentException){}
            Check(File.ReadAllBytes(file).SequenceEqual(actual),"invalid city query changes no bytes");
            File.WriteAllText(file,"{ malformed");actual=File.ReadAllBytes(file);
            try{Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,city,city with{Accent=1},rejectConflicts:true)).GetAwaiter().GetResult();throw new InvalidOperationException("Malformed file unexpectedly overwritten");}
            catch(System.Text.Json.JsonException){}
            Check(File.ReadAllBytes(file).SequenceEqual(actual),"strict merge read preserves malformed original and refuses autosave");
            File.WriteAllText(file,System.Text.Json.JsonSerializer.Serialize(city));var recovered=Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,city,city with{Accent=5},rejectConflicts:true)).GetAwaiter().GetResult();
            Check(recovered.Accent==5&&recovered.City=="Kazan","queue recovers after failure without losing later explicit edit");
        }
        finally{folder.Delete(true);}
        Console.WriteLine($"OK {checks} Settings patch checks (owned temp files only, no registry/device/vault)");
    }
}
