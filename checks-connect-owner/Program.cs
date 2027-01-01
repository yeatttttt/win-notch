using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using WinNotch.Connect.Helper;
using WinNotch.Integration;
using Workspace=WinNotch.Connect.Helper.OwnedReceiveWorkspace;

internal static class Program
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        checks++;Console.WriteLine("OK owner recovery "+label);
    }
    static bool Refused(Action action)
    {
        try{action();return false;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or InvalidOperationException){return true;}
    }
    static SecurityIdentifier Owner(){using var identity=WindowsIdentity.GetCurrent();return identity.User!;}
    static string RandomId()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    static string KeyId(string journal)=>Path.GetFileName(journal)[4..^7];
    static void Absent(string name)
    {
        Check(!CngKey.Exists(name,Workspace.Provider,CngKeyOpenOptions.UserKey),"exact test key absent");
        try{using var unexpected=CngKey.Open(name,Workspace.Provider,CngKeyOpenOptions.UserKey);Check(false,"test key still opens");}
        catch(CryptographicException e) when(e.HResult is unchecked((int)0x80090016) or unchecked((int)0x80090011)){Check(true,"exact fresh key open not found");}
    }
    static Workspace Create(string parent)=>Workspace.CreateExplicitlyEnabled(parent,true)!;
    static Workspace Open(string root)=>Workspace.OpenExplicitlyEnabled(root,true)!;
    static bool OpenRefused(string root)=>Refused(()=>{using var unexpected=Open(root);});
    static void RestoreSyntheticAce(string root)
    {
        var dir=new DirectoryInfo(root);
        if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("reparse fixture");
        var acl=dir.GetAccessControl(AccessControlSections.Access|AccessControlSections.Owner);
        var world=new SecurityIdentifier(WellKnownSidType.WorldSid,null);
        var user=Owner();
        var network=new SecurityIdentifier(WellKnownSidType.NetworkSid,null);
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        var extra=rules.Where(r=>r.IdentityReference.Equals(world)&&r.AccessControlType==AccessControlType.Allow&&!r.IsInherited).ToArray();
        var expected=new FileSystemAccessRule(world,FileSystemRights.ReadData,AccessControlType.Allow);
        if(!user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))||!acl.AreAccessRulesProtected||rules.Length!=3||
           rules.Count(r=>r.IdentityReference.Equals(user)&&r.AccessControlType==AccessControlType.Allow)!=1||
           rules.Count(r=>r.IdentityReference.Equals(network)&&r.AccessControlType==AccessControlType.Deny)!=1||
           extra.Length!=1||extra[0].FileSystemRights!=expected.FileSystemRights||extra[0].InheritanceFlags!=InheritanceFlags.None)
            throw new InvalidDataException("unexpected test ACL");
        acl.RemoveAccessRuleSpecific(extra[0]);
        dir.SetAccessControl(acl); // persist only changed Access section, not SACL/Owner
    }
    static void RemoveEmpty(string root)
    {
        // Test harness only: remove known exact roots created by this run, never recursive.
        foreach(string name in new[]{"stage","keys"})Directory.Delete(Path.Combine(root,name),false);
        File.Delete(Path.Combine(root,"root.marker"));
        File.Delete(Path.Combine(root,"root.lock"));
        Directory.Delete(root,false);
    }

    static async Task CrashLike(string root)
    {
        string exe=Environment.ProcessPath??throw new InvalidOperationException();
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        info.ArgumentList.Add("--crash-like-owned-key");
        info.ArgumentList.Add(root);
        using var child=Process.Start(info)??throw new InvalidOperationException("test child failed");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try{await child.WaitForExitAsync(timeout.Token);Check(child.ExitCode==0,"crash-like child exited without finally");}
        finally{if(!child.HasExited){child.Kill(entireProcessTree:false);await child.WaitForExitAsync();}}
    }
    static int CrashChild(string root)
    {
        // This test-only child exits without running finally: locks disappear, whereas its exact
        // journal and owned named key remain for the parent's bounded recovery. No crash dump.
        var workspace=Open(root);
        _=workspace.BeginStageLocally();
        var lease=workspace.CreateKeyLocally();
        GC.KeepAlive(lease);
        GC.KeepAlive(workspace);
        Environment.Exit(0);
        return 0;
    }
    static async Task<int> Main(string[] args)
    {
        try
        {
            if(args.Length==2&&args[0]=="--crash-like-owned-key")return CrashChild(args[1]);
            if(args.Length==2&&args[0]=="--create-empty-test-root")
            {
                var parent=args[1];
                if(Path.GetDirectoryName(parent)!=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)||!Path.GetFileName(parent).StartsWith("wnc-owner-check-",StringComparison.Ordinal))return 2;
                using var owner=Create(parent);Console.WriteLine(owner.Root);return 0;
            }
            if(args.Length==2&&args[0] is "--recover-exact-test-root" or "--restore-exact-test-acl")
            {
                var root=args[1];var parent=Path.GetDirectoryName(root)!;
                if(Path.GetDirectoryName(parent)!=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)||!Path.GetFileName(parent).StartsWith("wnc-owner-check-",StringComparison.Ordinal))return 2;
                if(args[0]=="--restore-exact-test-acl")RestoreSyntheticAce(root);
                using(var workspace=Open(root))Check(!Directory.EnumerateFileSystemEntries(workspace.KeysRoot).Any(),"exact test recovery journal cleared");
                RemoveEmpty(root);Directory.Delete(parent,false);return 0;
            }
            if(args.Length==2&&args[0]=="--reparse-root")
            {Check(OpenRefused(args[1]),"actual reparse root or ancestor refused");return 0;}
            if(args.Length!=0)return 2;
            await Run();
            Console.WriteLine("PASS owner workspace recovery "+checks+" checks");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine("FAIL owner recovery "+e.GetType().Name+" (0x"+e.HResult.ToString("X8")+")");return 1;}
    }

    static async Task Run()
    {
        var parent=Path.Combine(Path.GetTempPath(),"wnc-owner-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        string? root=null;
        try
        {
            Check(Workspace.CreateExplicitlyEnabled("invalid",false)==null&&Workspace.OpenExplicitlyEnabled("invalid",false)==null&&
                Directory.GetFileSystemEntries(parent).Length==0,"off avoids identity/files/keys");
            string rootId,sid;
            using(var owner=Create(parent))
            {
                root=owner.Root;rootId=owner.RootId;sid=owner.OwnerSid;
                Check(root.StartsWith(parent+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"unique exact owned child");
                foreach(string ownedDir in new[]{root,owner.StageRoot,owner.KeysRoot})
                {
                    var acl=new DirectoryInfo(ownedDir).GetAccessControl();
                    var actual=Owner();var network=new SecurityIdentifier(WellKnownSidType.NetworkSid,null);
                    var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
                    Check(actual.Equals(acl.GetOwner(typeof(SecurityIdentifier)))&&acl.AreAccessRulesProtected&&rules.Length==2&&
                        rules.Count(r=>r.AccessControlType==AccessControlType.Allow&&r.IdentityReference.Equals(actual))==1&&
                        rules.Count(r=>r.AccessControlType==AccessControlType.Deny&&r.IdentityReference.Equals(network))==1,
                        "protected actual-user directory ACL with NETWORK deny");
                }
                Check(OpenRefused(root),"exclusive owner lock blocks second process");
                Check(Refused(()=>owner.CreateKeyLocally()),"key cannot be created before stage enabled");
                var stage=owner.BeginStageLocally();
                Check(File.Exists(Path.Combine(root,"stage.active")),"durable active stage intent");
                string name;
                using(var key=owner.CreateKeyLocally())
                {
                    name=key.Name;
                    Check(CngKey.Exists(name,Workspace.Provider,CngKeyOpenOptions.UserKey)&&Directory.GetFiles(owner.KeysRoot).Length==1,
                        "exact key exists with durable journal");
                    using var signer=key.OpenSigningKey();
                    byte[] data=[1,2,3],signature=signer.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                    Check(signer.VerifyData(data,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1),"owned non-exportable signing works");
                }
                Absent(name);
                Check(!Directory.EnumerateFileSystemEntries(owner.KeysRoot).Any(),"normal key journal cleared");
                var offer=stage.PrepareFromPeer(true,IPAddress.Parse("192.0.2.10"),"Test",[new("file","test.png",3,"image/png")]);
                var admission=stage.ApproveLocally(offer,["file"]);
                using var input=new MemoryStream([1,2,3]);
                await stage.ReceiveAsync(true,IPAddress.Parse("192.0.2.10"),admission.SessionId,"file",admission.Tokens["file"],input);
                Check(Directory.GetFiles(owner.StageRoot,"*.ready",SearchOption.AllDirectories).Length==1,"actual core staging inside private root");
                owner.FinishStageLocally(true);
                Check(!File.Exists(Path.Combine(root,"stage.active"))&&!Directory.EnumerateFileSystemEntries(owner.StageRoot).Any(),"completed stage reconciled empty");
            }

            // Both terminal and interrupted empty stage records are deterministic, non-payload cleanup.
            using(var owner=Open(root))
            {
                Workspace.WriteRecord(Path.Combine(root,"stage.active"),owner.StateRecord("stage.active"),Owner());
                Workspace.WriteRecord(Path.Combine(root,"stage.aborted"),owner.StateRecord("stage.aborted"),Owner());
            }
            using(var owner=Open(root))Check(!File.Exists(Path.Combine(root,"stage.active"))&&!File.Exists(Path.Combine(root,"stage.aborted")),"empty aborted state reconciled");
            using(var owner=Open(root))Workspace.WriteRecord(Path.Combine(root,"stage.completed"),owner.StateRecord("stage.completed"),Owner());
            using(var owner=Open(root))Check(!File.Exists(Path.Combine(root,"stage.completed")),"empty completed state reconciled");

            string payload=Path.Combine(root,"stage","unexpected.partial");
            Workspace.WriteRecord(payload,"synthetic payload",Owner());
            Check(OpenRefused(root)&&File.ReadAllText(payload)=="synthetic payload","nonempty interrupted payload preserved and blocked");
            File.Delete(payload); // the exact synthetic file created above only
            using(var owner=Open(root)){}
            var dir=new DirectoryInfo(root);
            var altered=dir.GetAccessControl(AccessControlSections.Access);
            altered.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),FileSystemRights.ReadData,AccessControlType.Allow));
            dir.SetAccessControl(altered);
            try{Check(OpenRefused(root),"foreign SID ACL refused");}
            finally{RestoreSyntheticAce(root);}
            Check(OpenRefused(root+":stream"),"ADS root rejected");
            using(var owner=Open(root)){}

            await CrashLike(root);
            string journal=Directory.GetFiles(Path.Combine(root,"keys")).Single(),keyId=KeyId(journal);
            string nameAfterCrash=Workspace.KeyPrefix+rootId+"-"+keyId;
            Check(CngKey.Exists(nameAfterCrash,Workspace.Provider,CngKeyOpenOptions.UserKey),"interrupted owned key remains with journal");
            Check(File.Exists(Path.Combine(root,"stage.active")),"crash leaves active marker");
            string bad=Path.Combine(root,"keys","key-"+RandomId()+".intent");
            Workspace.WriteRecord(bad,"foreign record",Owner());
            Check(OpenRefused(root)&&File.Exists(bad)&&File.Exists(journal)&&CngKey.Exists(nameAfterCrash,Workspace.Provider,CngKeyOpenOptions.UserKey),
                "malformed journal blocks all key deletion and preserves evidence");
            File.Delete(bad); // exact synthetic bad record
            using(var owner=Open(root))Check(!Directory.EnumerateFileSystemEntries(owner.KeysRoot).Any()&&!File.Exists(Path.Combine(root,"stage.active")),
                "owned interrupted key and empty stage recovered");
            Absent(nameAfterCrash);

            // Valid-shaped journal alone is NOT authority to delete a foreign key lacking the
            // persisted ownership property. Create and delete only a dedicated synthetic handle.
            string foreignId=RandomId(),foreignName=Workspace.KeyPrefix+rootId+"-"+foreignId;
            string foreignJournal=Path.Combine(root,"keys","key-"+foreignId+".intent"),foreignRecord="WinNotch.Connect.Key/v1\n"+sid+"\n"+rootId+"\n"+foreignId+"\n";
            Workspace.WriteRecord(foreignJournal,foreignRecord,Owner());
            using(var foreign=CngKey.Create(CngAlgorithm.Rsa,foreignName,new CngKeyCreationParameters{
                Provider=Workspace.Provider,KeyCreationOptions=CngKeyCreationOptions.None,ExportPolicy=CngExportPolicies.None}))
            {
                try
                {
                    Check(OpenRefused(root)&&CngKey.Exists(foreignName,Workspace.Provider,CngKeyOpenOptions.UserKey)&&File.Exists(foreignJournal),
                        "valid-shaped intent with foreign ownership property is preserved");
                }
                finally
                {
                    if(foreign.KeyName!=foreignName||foreign.IsMachineKey)throw new InvalidOperationException("test foreign key identity mismatch");
                    foreign.Delete();
                }
            }
            Absent(foreignName);
            using(var owner=Open(root))Check(!File.Exists(foreignJournal),"absent-key intent reconciled, no guessed delete");
            RemoveEmpty(root);root=null;
            Directory.Delete(parent,false);
        }
        finally
        {
            // Unexpected state is preserved; do not recurse or remove arbitrary entries. A failed
            // test reports only its exact synthetic fixture location for controlled recovery.
            if(Directory.Exists(parent))
            {
                if(!Directory.EnumerateFileSystemEntries(parent).Any())Directory.Delete(parent,false);
                else Console.Error.WriteLine("Preserved synthetic owner fixture: "+parent);
            }
        }
    }
}
