#if CONNECT_INSTALLED_TRUST_TEST
using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using WinNotch.Integration.Connect;
using Trust=WinNotch.Integration.Connect.InstalledHelperTrust;
using Availability=WinNotch.Integration.Connect.InstalledHelperTrust.Availability;

static class Program
{
    static int checks;
    static readonly SecurityIdentifier SystemSid=new(WellKnownSidType.LocalSystemSid,null);
    static readonly SecurityIdentifier Admin=new(WellKnownSidType.BuiltinAdministratorsSid,null);
    static readonly SecurityIdentifier Users=new(WellKnownSidType.BuiltinUsersSid,null);
    static readonly SecurityIdentifier Everyone=new(WellKnownSidType.WorldSid,null);
    static readonly SecurityIdentifier CurrentUser=WindowsIdentity.GetCurrent().User??throw new InvalidOperationException();
    static readonly string PublisherPin=new('A',64);
    static void Check(bool success,string message){if(!success)throw new InvalidOperationException(message);checks++;}
    static bool Denied(Action operation)
    {try{operation();return false;}catch(UnauthorizedAccessException){return true;}}
    static RawSecurityDescriptor Acl(SecurityIdentifier? extra=null,int mask=0,AceFlags flags=AceFlags.None,SecurityIdentifier? owner=null,
        AceQualifier qualifier=AceQualifier.AccessAllowed,bool callback=false)
    {
        var dacl=new RawAcl(GenericAcl.AclRevision,3);
        dacl.InsertAce(0,new CommonAce(AceFlags.None,AceQualifier.AccessAllowed,(int)FileSystemRights.FullControl,SystemSid,false,null));
        dacl.InsertAce(1,new CommonAce(AceFlags.None,AceQualifier.AccessAllowed,(int)FileSystemRights.FullControl,Admin,false,null));
        if(extra!=null)dacl.InsertAce(2,new CommonAce(flags,qualifier,mask,extra,callback,callback?[1,2,3,4]:null));
        return new(ControlFlags.DiscretionaryAclPresent,owner??Admin,Admin,null,dacl);
    }
    static RawSecurityDescriptor SafeAcl()=>Acl(Users,(int)(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize));
    static void TestAcl()
    {
        Trust.ValidateAcl(SafeAcl(),true);Check(true,"machine owner and ordinary read/execute only");
        Trust.ValidateAcl(Acl(CurrentUser,(int)FileSystemRights.ReadAndExecute,owner:SystemSid),true);Check(true,"current SID may read but not own or modify");
        var installer=new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        Trust.ValidateAcl(Acl(owner:installer),true);Check(true,"TrustedInstaller owner");
        foreach(var owner in new[]{CurrentUser,Everyone,Users})
            Check(Denied(()=>Trust.ValidateAcl(Acl(owner:owner),true)),"ordinary owner refused");
        foreach(int bad in new[]{(int)FileSystemRights.WriteData,(int)FileSystemRights.AppendData,(int)FileSystemRights.Delete,
            (int)FileSystemRights.DeleteSubdirectoriesAndFiles,(int)FileSystemRights.ChangePermissions,(int)FileSystemRights.TakeOwnership,
            (int)FileSystemRights.WriteAttributes,(int)FileSystemRights.WriteExtendedAttributes,unchecked((int)0x40000000),0x10000000,0x02000000})
        {
            Check(Denied(()=>Trust.ValidateAcl(Acl(CurrentUser,bad),true)),"current SID mutation rights refused");
            Check(Denied(()=>Trust.ValidateAcl(Acl(Everyone,bad),true)),"unprivileged mutation rights refused");
            if(bad!=(int)FileSystemRights.WriteData&&bad!=(int)FileSystemRights.AppendData)
                Check(Denied(()=>Trust.ValidateAcl(Acl(Users,bad),false)),"ancestor replacement/unknown rights refused");
        }
        Trust.ValidateAcl(Acl(Users,(int)(FileSystemRights.WriteData|FileSystemRights.AppendData)),false);
        Check(true,"outer ancestor may create unrelated siblings only");
        Trust.ValidateAcl(Acl(Everyone,unchecked((int)0xA0000000)),true);Check(true,"generic read/execute accepted");
        Trust.ValidateAcl(Acl(Everyone,(int)FileSystemRights.FullControl,qualifier:AceQualifier.AccessDenied),true);Check(true,"ordinary deny ACE harmless");
        Trust.ValidateAcl(Acl(Everyone,(int)FileSystemRights.FullControl,AceFlags.ContainerInherit|AceFlags.InheritOnly),false);
        Check(true,"inherit-only not effective, child ACL checked separately");
        Check(Denied(()=>Trust.ValidateAcl(Acl(Everyone,(int)FileSystemRights.ReadData,AceFlags.InheritOnly),true)),"malformed inherit-only ACE refused");
        Check(Denied(()=>Trust.ValidateAcl(Acl(Everyone,(int)FileSystemRights.ReadData,callback:true),true)),"callback ACE refused");
        var obj=Acl();obj.DiscretionaryAcl!.InsertAce(2,new ObjectAce(AceFlags.None,AceQualifier.AccessAllowed,(int)FileSystemRights.ReadData,
            Users,ObjectAceFlags.ObjectAceTypePresent,Guid.NewGuid(),Guid.Empty,false,null));
        Check(Denied(()=>Trust.ValidateAcl(obj,true)),"object ACE refused");
        Check(Denied(()=>Trust.ValidateAcl(new RawSecurityDescriptor(ControlFlags.None,Admin,Admin,null,null),true)),"missing DACL refused");
        Check(Denied(()=>Trust.ValidateAcl(new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent,Admin,Admin,null,new RawAcl(2,0)),true)),"empty DACL refused");
    }
    static void MakeReparse(string link,string target)
    {
        try{Directory.CreateSymbolicLink(link,target);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            // fallback only for the two exact paths in this unique synthetic fixture
            var psi=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"cmd.exe"))
                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{"/d","/c","mklink","/J",link,target})psi.ArgumentList.Add(arg);
            using var child=Process.Start(psi)??throw new InvalidOperationException("synthetic junction command");
            child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(5000)||child.ExitCode!=0)throw new IOException("synthetic junction creation refused");
        }
        Check((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0,"actual synthetic reparse created");
    }
    static void Main(string[] args)
    {
        if(args.Length==1&&args[0] is "--read-only-system-abi" or "--read-only-sdk-abi"){AuthenticodeChecks.PublicFixture(args[0]=="--read-only-sdk-abi");return;}
        if(args.Length!=0)throw new InvalidOperationException("unexpected installed trust proof arguments");
        AuthenticodeChecks.Run(Check);
        Check(Trust.Probe().State==Availability.Unavailable&&Trust.Probe().Helper==null,"ordinary entry disabled without signed release anchors");
        Check(Trust.ProbeForProof("not a path",null,null,null,_=>throw new Exception("unexpected signer"),(_,_)=>throw new Exception("unexpected read")).State==Availability.Unavailable,
            "missing anchors refuse before any IO");
        Check(Trust.ProbeForProof("not a path","1.0.0",new string('0',64),PublisherPin,null,(_,_)=>throw new Exception("unexpected read")).State==Availability.Unavailable,
            "absent signer refuses before IO");
        TestAcl();
        // Unprivileged synthetic file tree; ACL reads and signer results below are simulated.
        // No real PE signing/launch, Program Files write, firewall or listener.
        string fixture=Path.Combine(Path.GetTempPath(),"wnc-installed-proof-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string product=Path.Combine(fixture,"WinNotch"),container=Path.Combine(product,"Connect"),payload=Path.Combine(container,"payload"),
            exe=Path.Combine(payload,"WinNotch.Connect.Helper.exe"),dll=Path.Combine(payload,"WinNotch.Connect.Helper.dll"),
            data=Path.Combine(payload,"runtime.bin"),manifest=Path.Combine(container,"package.manifest.json"),extra=Path.Combine(container,"foreign.txt"),
            link=Path.Combine(payload,"reparse"),target=Path.Combine(fixture,"synthetic-target");
        string pin=new('0',64),version="1.0.0";
        int signed=0;string? damaged=null;
        bool Signer(InstalledAuthenticodeVerifier.Request request){Check(request.Path==exe||request.Path==dll,"signer scope exact executable/assembly");
            Check(request.PublisherCertificateSha256==PublisherPin,"publisher pin independent");
            using var input=File.OpenRead(request.Path);Check(request.Bytes==input.Length&&request.FileSha256==Convert.ToHexString(SHA256.HashData(input)),"exact manifest binary bytes/hash passed to signer");signed++;return true;}
        RawSecurityDescriptor Read(string path,bool directory)=>path==damaged?Acl(CurrentUser,(int)FileSystemRights.WriteData):SafeAcl();
        Trust.Result Probe(Func<InstalledAuthenticodeVerifier.Request,bool>? signer=null)=>Trust.ProbeForProof(fixture,version,pin,PublisherPin,signer??Signer,Read);
        try
        {
            Check(Probe().State==Availability.Missing&&signed==0,"only absent fixed product reports missing");
            Directory.CreateDirectory(product);
            Check(Probe().State==Availability.Missing,"absent fixed add-on reports missing");
            Directory.CreateDirectory(payload);
            Check(Probe().State==Availability.Refused,"partial install not mistaken for missing");
            File.WriteAllBytes(exe,[0x4D,0x5A,0,1]);File.Copy(Assembly.GetExecutingAssembly().Location,dll);
            File.WriteAllBytes(data,[1,2,3,4]);
            version=FileVersionInfo.GetVersionInfo(dll).ProductVersion??throw new InvalidOperationException("synthetic version missing");
            byte[] raw=HelperPackageManifest.BuildProofManifest(payload,version);File.WriteAllBytes(manifest,raw);pin=Convert.ToHexString(SHA256.HashData(raw));
            var verified=Probe();Check(verified.State==Availability.Verified&&verified.Helper?.Package is {StageRoot:null} p&&p.Exe==exe&&signed==2,"simulated signer and exact all-file manifest positive proof");
            Check(Probe(_=>false).State==Availability.Refused,"invalid Authenticode/signer refuses package");
            Check(Probe(request=>request.Path==exe).State==Availability.Refused,"unsigned assembly refuses package");
            string goodPin=pin;pin=new string('0',64);Check(Probe().State==Availability.Refused,"manifest pin mismatch refuses package");pin=goodPin;
            string goodVersion=version;version="9.9.9";Check(Probe().State==Availability.Refused,"version mismatch refuses package");version=goodVersion;
            File.WriteAllBytes(data,[9,8,7,6]);Check(Probe().State==Availability.Refused,"all-file hash mismatch refuses package");File.WriteAllBytes(data,[1,2,3,4]);
            File.WriteAllText(extra,"extra");Check(Probe().State==Availability.Refused,"unknown container file refused");File.Delete(extra);
            string unexpected=Path.Combine(payload,"unexpected.dll");File.WriteAllText(unexpected,"extra");Check(Probe().State==Availability.Refused,"unknown payload file refused");File.Delete(unexpected);
            foreach(var path in new[]{product,container,payload,manifest,exe,dll,data})
            {damaged=path;Check(Probe().State==Availability.Refused,"installed current-user mutation denied on each object");}
            damaged=fixture; // ancestor WriteData alone is permissible, never delete/replacement rights.
            Check(Probe().State==Availability.Verified,"ancestor sibling-create right does not grant payload mutation");damaged=null;
            Check(Trust.ProbeForProof(fixture,version,pin,PublisherPin,Signer,(path,_)=>path==fixture?Acl(Users,(int)FileSystemRights.DeleteSubdirectoriesAndFiles):SafeAcl()).State==Availability.Refused,
                "ancestor delete-child blocked before package read");
            Check(Trust.ProbeForProof(fixture+":unsafe",version,pin,PublisherPin,Signer,(_,_)=>throw new Exception("ADS read")).State==Availability.Refused,"ADS root rejected before IO");
            Check(Trust.ProbeForProof(fixture+"\\..",version,pin,PublisherPin,Signer,(_,_)=>throw new Exception("traversal read")).State==Availability.Refused,"noncanonical root rejected before IO");
            Directory.CreateDirectory(target);MakeReparse(link,target);
            Check(Probe().State==Availability.Refused,"actual payload reparse denied before signer");
            Directory.Delete(link,false);Directory.Delete(target,false);
            // Revalidate after signer to catch a changed permissions view before return.
            Check(Probe(_=>{damaged=dll;return true;}).State==Availability.Refused,"post-signature ACL revalidation refuses changed trust");damaged=null;
        }
        finally
        {
            // Only exact owned synthetic objects; preserve unknown contents on failure.
            foreach(var file in new[]{extra,Path.Combine(payload,"unexpected.dll"),manifest,exe,dll,data})if(File.Exists(file))File.Delete(file);
            if(Directory.Exists(link))Directory.Delete(link,false);
            if(Directory.Exists(target))Directory.Delete(target,false);
            foreach(var dir in new[]{payload,container,product,fixture})if(Directory.Exists(dir))Directory.Delete(dir,false);
        }
        Console.WriteLine($"PASS installed helper trust {checks} checks (synthetic ACL/signer, real manifest bytes)");
    }
}
#else
// Same production trust source, compiled without proof-only entry point or delegates.
internal static class Program
{
    static void Main(string[] args)
    {
        var result=WinNotch.Integration.Connect.InstalledHelperTrust.Probe();
        if(result.State!=WinNotch.Integration.Connect.InstalledHelperTrust.Availability.Unavailable||result.Helper!=null||
           typeof(WinNotch.Integration.Connect.InstalledHelperTrust).GetMethod("ProbeForProof",
               System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!=null||
           typeof(WinNotch.Integration.Connect.InstalledAuthenticodeVerifier).GetMethod("VerifyForProof",
               System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!=null)
            throw new InvalidOperationException("disabled installed-helper entry point regression");
        Console.WriteLine("PASS ordinary installed-helper probe unavailable; proof injection absent");
    }
}
#endif
