using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using WinNotch.Connect.Helper;
using Stage=WinNotch.Integration.PhoneReceiveStage;

internal static class RetentionChecks
{
    static readonly byte[] Bytes=[1,2,3,4];
    static readonly IPAddress Peer=IPAddress.Parse("192.0.2.10");
    static async Task<Stage.Admission> Fill(Stage stage)
    {
        stage.SetEnabledLocally(true);
        var offer=stage.PrepareFromPeer(true,Peer,"Synthetic",[new("file","not-a-destination.txt",Bytes.Length,"text/plain")]);
        var admission=stage.ApproveLocally(offer,["file"]);
        using var stream=new MemoryStream(Bytes);
        await stage.ReceiveAsync(true,Peer,admission.SessionId,"file",admission.Tokens["file"],stream);
        return admission;
    }
    internal static async Task Run(Action<bool,string> check)
    {
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"wnc-retain-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string staged=Path.Combine(root,"stage"),exports=Path.Combine(root,"exports"),existing=Path.Combine(exports,"existing.txt"),saved=Path.Combine(exports,"saved.txt");
        Directory.CreateDirectory(staged);
        using(var identity=WindowsIdentity.GetCurrent())
        {
            var owner=identity.User!;var acl=new DirectorySecurity();acl.SetOwner(owner);acl.SetAccessRuleProtection(true,false);
            var inherit=InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit;
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Deny));
            acl.AddAccessRule(new FileSystemAccessRule(owner,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(exports).Create(acl);
        }
        var stage=new Stage(staged,preserveAccepted:true);
        try
        {
            var admission=await Fill(stage);
            stage.SetEnabledLocally(false);
            check(stage.ReadyLocally(admission).Count==1&&Directory.GetFiles(staged,"*.ready",SearchOption.AllDirectories).Length==1,
                "candidate stop retains accepted ready bytes");
            File.WriteAllText(existing,"untouched");
            try{await LocalFileExport.SaveAsync(stage,admission,"file",existing,exports,default);check(false,"existing export refused");}
            catch(IOException){check(File.ReadAllText(existing)=="untouched"&&stage.ReadyLocally(admission).Count==1,"existing destination preserved and ready source retained");}
            try{await LocalFileExport.SaveAsync(stage,admission,"file",saved+":bad",exports,default);check(false,"ADS export refused");}
            catch(InvalidDataException){check(true,"ADS destination refused");}
            using(var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                try{await LocalFileExport.SaveAsync(stage,admission,"file",saved,exports,cancel.Token);check(false,"canceled export refused");}
                catch(OperationCanceledException){check(!File.Exists(saved)&&stage.ReadyLocally(admission).Count==1,"canceled export preserves ready");}
            }
            check(await LocalFileExport.SaveAsync(stage,admission,"file",saved,exports,default)==LocalFileExport.Outcome.Saved&&
                File.ReadAllBytes(saved).SequenceEqual(Bytes),"explicit atomic no-overwrite export of retained bytes");
            check(!Directory.EnumerateFileSystemEntries(staged).Any()&&!Directory.GetFiles(exports,"*.partial").Any(),
                "successful export acknowledges exact source and leaves no partial");
            admission=await Fill(stage);
            stage.SetEnabledLocally(false);
            stage.DiscardLocally(admission);
            check(!Directory.EnumerateFileSystemEntries(staged).Any(),"explicit discard removes retained batch");
        }
        finally
        {
            // test-owned exact outputs only; no recursive cleanup or unrelated path deletion
            if(File.Exists(existing))File.Delete(existing);
            if(File.Exists(saved))File.Delete(saved);
            Directory.Delete(staged,false);Directory.Delete(exports,false);Directory.Delete(root,false);
        }
    }
}
