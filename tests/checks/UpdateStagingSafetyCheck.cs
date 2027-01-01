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
        void Clean(string? root)=>Updates.CleanUpFromLocalAppData(root,Exists,Enumerate,LastWrite,Delete,now,_=>FileAttributes.Directory);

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
        // Metadata and operations are entirely fake. The old implementation
        // enumerated one GUID via a redirected root and reached delete once.
        int redirectEnumerations=0,redirectDeletes=0,redirectAges=0;
        var attributes=new Dictionary<string,FileAttributes?>(StringComparer.OrdinalIgnoreCase);
        var metadataReads=new List<string>();
        string? denied=null;
        FileAttributes? Metadata(string path)
        {
            metadataReads.Add(path);
            if(path==denied)throw new UnauthorizedAccessException("synthetic metadata denied");
            return attributes.GetValueOrDefault(path,FileAttributes.Directory);
        }
        void FakeCleanup(Func<string,IEnumerable<string>> enumerate,Func<string,DateTime>? age=null)
        {
            Updates.CleanUpFromLocalAppData(appData,_=>true,root=>{redirectEnumerations++;return enumerate(root);},
                path=>{redirectAges++;return age?.Invoke(path)??now.AddDays(-2);},_=>redirectDeletes++,now,Metadata);
        }
        attributes[stageRoot]=FileAttributes.Directory|FileAttributes.ReparsePoint;
        FakeCleanup(_=>[old]);
        Console.WriteLine($"INFO update staging junction: enumerated={redirectEnumerations}, redirectedDeleteSpy={redirectDeletes}");
        Check(redirectEnumerations==0&&redirectAges==0&&redirectDeletes==0,"junction root fails closed before enumeration/deletion");
        Check(Updates.ResolvePlainStagingChild(stageRoot,old,Metadata)==null&&
            !Updates.TryDiscardStagingChild(stageRoot,old,Metadata,_=>redirectDeletes++)&&redirectDeletes==0,
            "same junction root blocks worker admission and direct rollback cleanup");
        attributes.Clear();metadataReads.Clear();
        attributes[appData]=FileAttributes.Directory|FileAttributes.ReparsePoint;
        FakeCleanup(_=>[old]);
        Check(redirectEnumerations==0&&!metadataReads.Contains(stageRoot)&&
            !Updates.PlainDirectoryChain(stageRoot,Metadata,true),"ancestor junction stops before probing descendants or create admission");
        attributes.Clear();metadataReads.Clear();
        attributes[old]=FileAttributes.Directory|FileAttributes.ReparsePoint;
        FakeCleanup(_=>[old,recent]);
        Check(redirectEnumerations==1&&redirectAges==1&&redirectDeletes==1&&
            Updates.ResolvePlainStagingChild(stageRoot,old,Metadata)==null&&
            Updates.ResolvePlainStagingChild(stageRoot,recent,Metadata)==recent,
            "junction GUID child never reaches age/deletion or worker; genuine sibling stays eligible");
        attributes.Clear();denied=stageRoot;metadataReads.Clear();
        FakeCleanup(_=>[old]);
        Check(redirectEnumerations==1&&redirectDeletes==1&&!Updates.PlainDirectoryChain(stageRoot,Metadata,true)&&
            !metadataReads.Contains(old),"unreadable metadata is not missing and does not permit cleanup or create");
        denied=null;attributes[stageRoot]=FileAttributes.Normal;
        Check(!Updates.PlainDirectoryChain(stageRoot,Metadata,true),"regular file at root cannot be a directory");
        attributes[stageRoot]=null;attributes[old]=null;
        Check(!Updates.PlainDirectoryChain(stageRoot,Metadata)&&Updates.PlainDirectoryChain(stageRoot,Metadata,true)&&
            Updates.ResolvePlainStagingChild(stageRoot,old,Metadata)==null&&Updates.ResolvePlainStagingChild(stageRoot,old,Metadata,true)==old,
            "genuine absence can admit create preflight but never existing worker/cleanup");
        attributes.Clear();metadataReads.Clear();
        string uncRoot=@"\\SyntheticServer\Share\LocalAppData\WinNotch\Updates";
        string uncChild=Path.Combine(uncRoot,oldName);
        Check(Updates.ResolvePlainStagingChild(uncRoot,uncChild,Metadata)==uncChild&&
            metadataReads.All(path=>path.StartsWith(@"\\SyntheticServer\Share\LocalAppData",StringComparison.Ordinal)),
            "ordinary absolute UNC ancestors are checked below the share without device-path access");
        metadataReads.Clear();
        Check(Updates.ResolvePlainStagingChild(stageRoot,@"D:\SyntheticUnrelated\"+oldName,Metadata)==null&&metadataReads.Count==0,
            "out-of-root candidate refuses before metadata despite fake ordinary directory");
        foreach(string name in new[]{"WinNotch.Update.exe","WinNotch-x64.msi","SHA256SUMS.txt","install.log","WinNotch-x64.zip"})
        {
            string file=Path.Combine(old,name);
            attributes[file]=FileAttributes.ReparsePoint;
            Check(Updates.ResolvePlainStagedFile(stageRoot,old,name,Metadata)==null&&
                Updates.ResolvePlainStagedFile(stageRoot,old,name,Metadata,true)==null,"reparse staged "+name+" cannot be admitted");
            attributes[file]=FileAttributes.Normal;
            Check(Updates.ResolvePlainStagedFile(stageRoot,old,name,Metadata)==file,"ordinary staged "+name+" remains admitted");
            attributes[file]=null;
            Check(Updates.ResolvePlainStagedFile(stageRoot,old,name,Metadata)==null&&
                Updates.ResolvePlainStagedFile(stageRoot,old,name,Metadata,true)==file,"only optional non-existing staged "+name+" admitted");
        }
        metadataReads.Clear();attributes.Clear();
        var refusedFile=Updates.ResolvePlainStagedFile(stageRoot,old,@"..\WinNotch.Update.exe",Metadata);
        Check(refusedFile==null,"stage file helper refuses traversal names");
        FakeCleanup(_=>[old],_=>{attributes[stageRoot]=FileAttributes.Directory|FileAttributes.ReparsePoint;return now.AddDays(-2);});
        Check(redirectEnumerations==2&&redirectAges==2&&redirectDeletes==1,"cleanup rechecks metadata after age and skips changed root");
    }
}