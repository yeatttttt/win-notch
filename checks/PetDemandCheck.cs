using System.IO;
using WinNotch.Integration;

internal static class PetDemandCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("pet demand: "+label);
        Console.WriteLine("OK pet demand "+label);
    }

    internal static async Task Run()
    {
        long time=0;
        int reads=0;
        var gate=new PetRefreshDemand(()=>reads++,()=>time);
        object horizontal=new(), vertical=new(), home=new(), usage=new();
        gate.Check();
        gate.SetEnabled(true);
        gate.Check();
        Check(reads==0,"default Parallel without a visible mascot performs no checks");
        time=60000;gate.Check();
        Check(reads==0,"installed Codex alone is not mascot demand");
        gate.SetVisible(horizontal,true);
        Check(reads==1,"first actual collapsed consumer refreshes immediately");
        gate.SetVisible(horizontal,true);gate.SetVisible(vertical,true);
        Check(reads==1,"duplicate and overlapping consumers share one deadline");
        time+=29999;gate.Check();
        Check(reads==1,"existing refresh interval preserved");
        time++;gate.Check();
        Check(reads==2,"visible pet checks again at 30 seconds");
        gate.SetVisible(horizontal,false);gate.SetVisible(horizontal,false);
        time+=30000;gate.Check();
        Check(reads==3,"remaining side consumer retains refresh");
        gate.SetVisible(vertical,false);time+=30000;gate.Check();
        Check(reads==3,"last hidden or unloaded consumer stops all background checks");
        gate.SetVisible(home,true);
        Check(reads==4,"legacy Home actual pet toggled on refreshes immediately");
        gate.SetVisible(home,false);
        gate.SetVisible(usage,true);
        Check(reads==5,"legacy Codex page can demand mascot independently");
        gate.SetEnabled(false);time+=30000;gate.Check();
        Check(reads==5,"hidden/inactive or uninstalled stops checks even with retained view");
        gate.SetVisible(usage,false);gate.SetVisible(usage,true);gate.Check();
        Check(reads==5,"disabled enable prerequisites cannot trigger a check");
        gate.SetEnabled(true);
        Check(reads==6,"re-enable while already visible refreshes immediately");
        gate.SetEnabled(true);
        Check(reads==6,"idempotent active update does not restart interval");
        gate.SetEnabled(false);gate.SetVisible(usage,false);gate.Check();
        Check(reads==6,"disposed feed cannot initiate new work");

        // Paths are freshly allocated synthetic fixtures. No installed Codex,
        // personal preference, spritesheet, account or real config is accessed.
        var temp=Directory.CreateTempSubdirectory("WinNotch-pet-demand-");
        string config=Path.Combine(temp.FullName,"config.toml"),
            preference=Path.Combine(temp.FullName,"selection.txt"),
            pets=Path.Combine(temp.FullName,"pets");
        File.WriteAllText(config,"[desktop]\nselected-avatar-id = \"bsod\"\n");
        try
        {
            var library=new PetLibrary(pets,preference);
            var view=new object();
            TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            int publishes=0;
            library.Changed+=()=>{Interlocked.Increment(ref publishes);changed.TrySetResult();};
            library.SetAutomaticRefresh(true);
            library.RefreshVisible();
            Check(library.Current.Name=="Pixel"&&publishes==0&&!File.Exists(preference),
                "hidden library does not eagerly read or write selection");
            library.SetViewVisible(view,true);
            // The explicit manual cycle is issued without waiting for the
            // automatic read. It must not be silently lost behind a busy load.
            await library.Load(cycle:true);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(library.Current.Name=="Pixel"&&publishes==2&&File.Exists(preference),
                "explicit cycle is not dropped behind automatic initial load");
            string saved=File.ReadAllText(preference);
            library.SetViewVisible(view,false);
            library.SetAutomaticRefresh(false);
            library.RefreshVisible();
            Check(library.Current.Name=="Pixel"&&File.ReadAllText(preference)==saved,
                "disabling consumer retains current and saved selection");
            File.WriteAllText(config,"[desktop]\nselected-avatar-id = \"custom:test\"\n");
            changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            library.SetAutomaticRefresh(true);
            library.RefreshVisible();
            Check(library.Current.Name=="Pixel"&&publishes==2,
                "hidden avatar change does not cause a background publish");
            library.SetViewVisible(view,true);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(publishes==3&&File.ReadAllText(preference)==saved,
                "legitimate visibility restores checks without rewriting selection");
            library.SetAutomaticRefresh(false);
            library.SetViewVisible(view,false);
            await library.Load(cycle:true);
            Check(publishes==4&&library.Current.Name=="Pixel",
                "deliberately requested cycle still works when automatic demand is off");
            // Changed is raised while the manual load still owns its gate.
            // A reentrant repeat click therefore deterministically exercises
            // the admission boundary instead of racing a fast filesystem.
            bool repeatSuppressed=false;
            void RepeatClick(){library.Changed-=RepeatClick;repeatSuppressed=library.Load(cycle:true).IsCompletedSuccessfully;}
            library.Changed+=RepeatClick;
            await library.Load(cycle:true);
            Check(repeatSuppressed&&publishes==5,"repeat click cannot queue further selection writes");
        }
        finally
        {
            File.Delete(config);File.Delete(preference);temp.Delete();
        }
    }
}
