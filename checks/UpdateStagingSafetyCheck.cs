using WinNotch.Integration;
using System.IO;

internal static class UpdateStagingSafetyCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("update staging: "+label);
        Console.WriteLine("OK update staging "+label);
    }

    internal static void Run()
    {
        const string appData=@"C:\Synthetic\LocalAppData";
        const string stageRoot=@"C:\Synthetic\LocalAppData\WinNotch\Updates";
        const string oldName="a48187e2feaa4a20a19a350aba8b452f";
        const string newName="1d294ae7777146738b455ce03645b992";
        DateTime now=new(2026,1,1,0,0,0,DateTimeKind.Utc);
        int existsCalls=0,enumerations=0,ageCalls=0;
        var deleted=new List<string>();
        var inspected=new List<string>();
        bool present=true;
        Func<string,IEnumerable<string>> children=root=>[Path.Combine(root,oldName)];
        bool Exists(string root){existsCalls++;inspected.Add(root);return present;}
        IEnumerable<string> Enumerate(string root){enumerations++;return children(root);}
        DateTime LastWrite(string path){ageCalls++;return Path.GetFileName(path)==newName?now.AddHours(-2):now.AddDays(-2);}
        void Delete(string path)=>deleted.Add(path); // spy only; no Directory.Delete
        void Clean(string? root)=>Updates.CleanUpFromLocalAppData(root,Exists,Enumerate,LastWrite,Delete,now);

        // A missing LocalAppData used to compose a relative root. Pretend such
        // a cwd subtree exists; no real file, directory or registry is queried.
        Clean("");
        Console.WriteLine($"INFO update staging empty LocalAppData: root={Updates.ResolveStagingRoot("")??"<denied>"}, exists={existsCalls}, enumerate={enumerations}, deleteSpy={deleted.Count}");
        Check(existsCalls==0&&enumerations==0&&ageCalls==0&&deleted.Count==0&&Updates.ResolveStagingRoot("")==null,
            "empty LocalAppData never invokes even existence/cleanup operations");
        foreach(string? invalid in new string?[]{null," ","WinNotch",@"C:relative",@"\relative","\0",@"\\.\C:\Fake", "C:\\bad\0"})
        {
            Clean(invalid);
            Check(Updates.ResolveStagingRoot(invalid)==null&&existsCalls==0&&enumerations==0&&ageCalls==0&&deleted.Count==0,
                "invalid or relative LocalAppData denied before all filesystem callbacks");
        }

        Check(Updates.ResolveStagingRoot(appData)==stageRoot&&Updates.ResolveStagingRoot(appData+@"\")==stageRoot,
            "valid absolute folder and trailing separator resolve exact staging root");
        Check(Updates.ResolveStagingRoot(@"\\SyntheticServer\Share\LocalAppData")==@"\\SyntheticServer\Share\LocalAppData\WinNotch\Updates",
            "absolute redirected LocalAppData stays supported without filesystem calls");
        present=false;Clean(appData);
        Check(existsCalls==1&&enumerations==0&&deleted.Count==0&&inspected.Single()==stageRoot,
            "missing valid staging directory enumerates/deletes nothing");
        present=true;
        var old=Path.Combine(stageRoot,oldName);
        var recent=Path.Combine(stageRoot,newName);
        Check(Updates.ResolveStagingChild(stageRoot,old+@"\")==old&&
            Updates.ResolveStagingChild(stageRoot,oldName)==null&&Updates.ResolveStagingChild(null,old)==null&&
            Updates.ResolveStagingChild(stageRoot,Path.Combine(stageRoot,"nested",oldName))==null&&
            Updates.ResolveStagingChild(stageRoot,Path.Combine(stageRoot,"worker"))==null,
            "worker and cleanup share exact absolute GUID-child admission");
        children=root=>[old,recent,Path.Combine(root,"not-a-guid"),oldName,
            @"C:\Synthetic\Unrelated\"+oldName,Path.Combine(root,"nested",oldName),root];
        Clean(appData);
        Check(existsCalls==2&&enumerations==1&&ageCalls==2&&deleted.SequenceEqual([old]),
            "only an expired GUID child of the resolved absolute root is eligible for fake cleanup");
        Check(inspected.All(path=>path==stageRoot),"all existence checks remain inside the exact resolved root");
    }
}
