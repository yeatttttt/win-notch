using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace WinNotch.Integration.Connect;

// Installed executable trust is intentionally distinct from the user-owned diagnostic
// staging policy. A machine add-on must not be writable by the ordinary current user.
// This slice is read-only and has no process, installer, firewall or listener entry.
internal static class InstalledHelperTrust
{
    internal enum Availability { Unavailable, Missing, Refused, Verified }
    internal sealed record Installed(HelperPackageManifest.Verified Package);
    internal sealed record Result(Availability State,Installed? Helper=null);
    sealed record Pins(string Version,string ManifestDigest,string PublisherCertificateSha256);
    sealed record Layout(string Product,string Container,string Payload,string Manifest,string Exe,string Dll);
    static readonly SecurityIdentifier SystemSid=new(WellKnownSidType.LocalSystemSid,null);
    static readonly SecurityIdentifier Administrators=new(WellKnownSidType.BuiltinAdministratorsSid,null);
    static readonly SecurityIdentifier TrustedInstaller=new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    const int MaximumTreeEntries=1025;

    // No signed release pins exist yet. Do not infer them
    // from a neighboring manifest, environment variable, registry, candidate or user input.
    // Future signed-build metadata must be embedded and independently approved. Absent
    // those pins, no I/O; the native verifier is dormant.
    internal static Result Probe()=>ProbeCore(null,InstalledAuthenticodeVerifier.Verify,NativeProgramFiles,ReadAcl);

    static string NativeProgramFiles()
    {
        if(RuntimeInformation.ProcessArchitecture!=Architecture.X64)throw new PlatformNotSupportedException();
        return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static bool Valid(Pins pins)=>Digest(pins.ManifestDigest)&&Digest(pins.PublisherCertificateSha256)&&
        pins.Version is{Length:>0 and <=128};

    // The signer seam must return true only for the actual Authenticode-validated signer
    // of the exact protected file, pinned by SHA256 of its DER certificate. Extraction of
    // an embedded certificate alone is not trust. No fake production implementation.
    static Result ProbeCore(Pins? pins,Func<InstalledAuthenticodeVerifier.Request,bool>? verifySigner,Func<string> programFiles,
        Func<string,bool,RawSecurityDescriptor> readAcl)
    {
        if(pins==null||verifySigner==null||!Valid(pins))return new(Availability.Unavailable);
        try
        {
            string pf=programFiles();
            var layout=Resolve(pf);
            ValidateAncestry(pf,readAcl);
            if(!Present(layout.Product))return new(Availability.Missing);
            DirectoryAcl(layout.Product,true,readAcl);
            if(!Present(layout.Container))return new(Availability.Missing);
            ValidateTree(layout,readAcl);
            var package=HelperPackageManifest.Verify(layout.Payload,layout.Manifest,pins.ManifestDigest,pins.Version);
            if(package.StageRoot!=null||package.Exe!=layout.Exe||
               !VerifyBinary(layout.Exe,"WinNotch.Connect.Helper.exe")||!VerifyBinary(layout.Dll,"WinNotch.Connect.Helper.dll"))
                return new(Availability.Refused);
            bool VerifyBinary(string path,string name)
            {
                var entry=HelperPackageManifest.PinnedHelperBinary(package,name);
                return verifySigner(new(path,entry.Bytes,entry.Sha256,pins.PublisherCertificateSha256));
            }
            // Future installer coordination must also prevent live replacement by privileged
            // upgrade/uninstall. This layer does not claim resistance to administrators.
            ValidateAncestry(pf,readAcl);
            DirectoryAcl(layout.Product,true,readAcl);
            ValidateTree(layout,readAcl);
            return new(Availability.Verified,new(package));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or
            ArgumentException or NotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {return new(Availability.Refused);}
    }

    static Layout Resolve(string pf)
    {
        ValidateCanonical(pf);
        if(Path.GetPathRoot(pf)==pf)throw new InvalidDataException("native Program Files directory required");
        string product=Path.Combine(pf,"WinNotch"),container=Path.Combine(product,"Connect"),payload=Path.Combine(container,"payload");
        return new(product,container,payload,Path.Combine(container,"package.manifest.json"),
            Path.Combine(payload,"WinNotch.Connect.Helper.exe"),Path.Combine(payload,"WinNotch.Connect.Helper.dll"));
    }
    static void ValidateCanonical(string path)
    {
        if(string.IsNullOrEmpty(path)||path.Length<3||path[1]!=':'||!Path.IsPathFullyQualified(path)||
           Path.GetFullPath(path)!=path||path.AsSpan(2).Contains(':')||path.Contains('/')||
           path.EndsWith('.')||path.EndsWith(' '))throw new InvalidDataException("unsafe installed package path");
    }
    static bool Present(string path)
    {
        try{_=File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    static RawSecurityDescriptor ReadAcl(string path,bool directory)
    {
        FileSystemSecurity acl=directory?new DirectoryInfo(path).GetAccessControl():new FileInfo(path).GetAccessControl();
        return new(acl.GetSecurityDescriptorBinaryForm(),0);
    }
    static bool MachinePrincipal(SecurityIdentifier sid)=>sid.Equals(SystemSid)||sid.Equals(Administrators)||sid.Equals(TrustedInstaller);

    // Fail-closed raw ACL policy. Outside the product tree, an ancestor may allow creating
    // unrelated siblings but cannot permit replacing an existing child. Within the product
    // tree even create/append rights are forbidden for every non-machine principal.
    internal static void ValidateAcl(RawSecurityDescriptor acl,bool installedObject)
    {
        if(acl.Owner is not SecurityIdentifier owner||!MachinePrincipal(owner)||acl.DiscretionaryAcl==null||
           (acl.ControlFlags&ControlFlags.DiscretionaryAclPresent)==0||acl.DiscretionaryAcl.Count==0)
            throw new UnauthorizedAccessException("installed owner or DACL refused");
        const AceFlags flags=AceFlags.ObjectInherit|AceFlags.ContainerInherit|AceFlags.NoPropagateInherit|AceFlags.InheritOnly|AceFlags.Inherited;
        const int benign=(int)(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize)|unchecked((int)0xA0000000); // generic read/execute
        int permitted=benign|(installedObject?0:(int)(FileSystemRights.WriteData|FileSystemRights.AppendData));
        foreach(GenericAce ace in acl.DiscretionaryAcl)
        {
            if(ace is not CommonAce common||common.IsCallback||(ace.AceFlags&~flags)!=0||
               common.AceQualifier is not(AceQualifier.AccessAllowed or AceQualifier.AccessDenied)||
               (ace.AceFlags&(AceFlags.InheritOnly|AceFlags.NoPropagateInherit))!=0&&
               (ace.AceFlags&(AceFlags.ObjectInherit|AceFlags.ContainerInherit))==0)
                throw new UnauthorizedAccessException("installed ACL ACE refused");
            if((ace.AceFlags&AceFlags.InheritOnly)!=0)continue; // validate actual inherited ACEs on every child
            if(common.AceQualifier==AceQualifier.AccessAllowed&&!MachinePrincipal(common.SecurityIdentifier)&&
                (common.AccessMask&~permitted)!=0)throw new UnauthorizedAccessException("installed ACL mutation right refused");
        }
    }
    static void DirectoryAcl(string path,bool installed,Func<string,bool,RawSecurityDescriptor> acl)
    {
        ValidateCanonical(path);
        if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
            throw new InvalidDataException("installed directory refused");
        ValidateAcl(acl(path,true),installed);
    }
    static void FileAcl(string path,Func<string,bool,RawSecurityDescriptor> acl)
    {
        ValidateCanonical(path);
        if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
            throw new InvalidDataException("installed file refused");
        ValidateAcl(acl(path,false),true);
    }
    static void ValidateAncestry(string path,Func<string,bool,RawSecurityDescriptor> acl)
    {
        var stack=new Stack<string>();
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))stack.Push(p);
        while(stack.Count>0)DirectoryAcl(stack.Pop(),false,acl);
    }
    static void ValidateTree(Layout layout,Func<string,bool,RawSecurityDescriptor> acl)
    {
        DirectoryAcl(layout.Container,true,acl);
        int children=0;
        foreach(string path in Directory.EnumerateFileSystemEntries(layout.Container))
            if(++children>2||path!=layout.Payload&&path!=layout.Manifest)throw new InvalidDataException("unexpected installed package entry");
        if(children!=2)throw new InvalidDataException("incomplete installed package");
        FileAcl(layout.Manifest,acl);
        var stack=new Stack<string>();stack.Push(layout.Payload);
        int entries=1;
        while(stack.Count>0)
        {
            string dir=stack.Pop();DirectoryAcl(dir,true,acl);
            foreach(string path in Directory.EnumerateFileSystemEntries(dir))
            {
                if(++entries>MaximumTreeEntries)throw new InvalidDataException("installed package entry bound");
                var attrs=File.GetAttributes(path);
                if((attrs&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("installed reparse refused");
                if((attrs&FileAttributes.Directory)!=0){stack.Push(path);continue;}
                FileAcl(path,acl);
            }
        }
    }
#if CONNECT_INSTALLED_TRUST_TEST
    // Test-only injection; excluded from every product and diagnostic app assembly.
    internal static Result ProbeForProof(string programFiles,string? version,string? manifestDigest,string? signerDigest,
        Func<InstalledAuthenticodeVerifier.Request,bool>? signer,Func<string,bool,RawSecurityDescriptor> acl)=>
        ProbeCore(version==null||manifestDigest==null||signerDigest==null?null:new(version,manifestDigest,signerDigest),signer,()=>programFiles,acl);
#endif
}
