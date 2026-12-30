using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using WinNotch.Integration;

namespace WinNotch.Connect.Helper;

// Dormant local-only owner boundary. Caller supplies a trusted, existing local parent; create only
// a random child. No startup/default caller, no scan of user storage or arbitrary CNG namespace.
// This is not a boundary against a hostile process already running as the same Windows user.
internal sealed class OwnedReceiveWorkspace : IDisposable
{
    internal const string RootPrefix="wnc-owner-", KeyPrefix="WinNotch-Connect-", OwnerProperty="WinNotch.Connect.Owner.v1";
    internal const CngPropertyOptions OwnerOptions=CngPropertyOptions.CustomProperty|CngPropertyOptions.Persist;
    internal static readonly CngProvider Provider=CngProvider.MicrosoftSoftwareKeyStorageProvider;
    static readonly SecurityIdentifier Network=new(WellKnownSidType.NetworkSid,null);
    static readonly UTF8Encoding Utf8=new(false,true);
    const int MaxJournals=4,MaxRecordBytes=4096;
    static readonly string[] States=["stage.active","stage.completed","stage.aborted"];
    readonly SecurityIdentifier sid;
    readonly string rootId;
    readonly FileStream ownershipLock;
    readonly List<KeyLease> leases=[];
    PhoneReceiveStage? stage;
    bool disposed;
    internal string Root {get;}
    internal string StageRoot=>Path.Combine(Root,"stage");
    internal string KeysRoot=>Path.Combine(Root,"keys");
    internal string RootId=>rootId;
    internal string OwnerSid=>sid.Value;

    OwnedReceiveWorkspace(string root,string id,SecurityIdentifier owner,FileStream ownershipLock)
    {Root=root;rootId=id;sid=owner;this.ownershipLock=ownershipLock;}

    internal static OwnedReceiveWorkspace? CreateExplicitlyEnabled(string trustedParent,bool enabled)
    {
        if(!enabled)return null; // before filesystem, identity or key operations
        string parent=ExistingDirectory(trustedParent);
        var owner=CurrentUser();
        string id=RandomId();
        return CreateOwnedRoot(parent,id,owner);
    }

    static OwnedReceiveWorkspace CreateOwnedRoot(string parent,string id,SecurityIdentifier owner)
    {
        string root=Path.Combine(parent,RootPrefix+id);
        CreateDirectory(root,owner);
        // Any partial creation is preserved on failure; never claim an existing or ambiguous root.
        WriteRecord(Path.Combine(root,"root.marker"),RootRecord(id,owner),owner);
        WriteRecord(Path.Combine(root,"root.lock"),RootRecord(id,owner),owner);
        CreateDirectory(Path.Combine(root,"stage"),owner);
        CreateDirectory(Path.Combine(root,"keys"),owner);
        return OpenExplicitlyEnabled(root,true)!;
    }

    internal static OwnedReceiveWorkspace? OpenExplicitlyEnabled(string exactRoot,bool enabled)
    {
        if(!enabled)return null;
        string root=ExistingDirectory(exactRoot),name=Path.GetFileName(root);
        if(!name.StartsWith(RootPrefix,StringComparison.Ordinal)||!IsId(name[RootPrefix.Length..]))
            throw new InvalidDataException("workspace name invalid");
        string id=name[RootPrefix.Length..];
        var owner=CurrentUser();
        ValidateDirectory(root,owner);
        ReadExact(Path.Combine(root,"root.marker"),RootRecord(id,owner),owner);
        string lockPath=Path.Combine(root,"root.lock");
        ValidateFile(lockPath,owner);
        var handle=new FileStream(lockPath,FileMode.Open,FileAccess.Read,FileShare.None);
        try
        {
            ValidateAcl(handle.GetAccessControl(),owner,false);
            if(ReadBounded(handle)!=RootRecord(id,owner))throw new InvalidDataException("workspace lock marker invalid");
            var workspace=new OwnedReceiveWorkspace(root,id,owner,handle);
            workspace.Reconcile();
            return workspace;
        }
        catch{handle.Dispose();throw;}
    }

    internal sealed record CandidatePaths(string Root,string ExportRoot);

    // Local candidate only: an explicit test parent inside current user temp. Durable exact root
    // pointer issued before root creation, never discover/reclaim by scanning sibling directories.
    internal static CandidatePaths PrepareSyntheticCandidateRootLocally(string parent)
    {
        ValidateCandidateParentName(parent);
        var owner=CurrentUser();
        string parentRecord="WinNotch.Connect.Candidate/v1\n"+owner.Value+"\n"+Path.GetFileName(parent)+"\n";
        if(!Present(parent))
        {CreateDirectory(parent,owner);WriteRecord(Path.Combine(parent,"candidate.marker"),parentRecord,owner);}
        else{WinNotch.Integration.Connect.HelperPackageManifest.ValidateCandidateContainer(parent);ReadExact(Path.Combine(parent,"candidate.marker"),parentRecord,owner);}
        string exports=Path.Combine(parent,"exports");
        if(!Present(exports))CreateDirectory(exports,owner);else ValidateDirectory(exports,owner);
        string pointer=Path.Combine(parent,"root.pointer");
        string prefix="WinNotch.Connect.Pointer/v1\n"+owner.Value+"\n";
        string id;
        if(!Present(pointer)){id=RandomId();WriteRecord(pointer,prefix+id+"\n",owner);}
        else
        {
            ValidateFile(pointer,owner);
            using var input=new FileStream(pointer,FileMode.Open,FileAccess.Read,FileShare.Read);
            string record=ReadBounded(input);
            if(!record.StartsWith(prefix,StringComparison.Ordinal)||!record.EndsWith("\n",StringComparison.Ordinal)||
                !IsId(record[prefix.Length..^1]))throw new InvalidDataException("candidate pointer invalid");
            id=record[prefix.Length..^1];
        }
        string root=Path.Combine(parent,RootPrefix+id);
        var allowed=new HashSet<string>(StringComparer.Ordinal){"candidate.marker","root.pointer","exports",Path.GetFileName(root)};
        if(Directory.EnumerateFileSystemEntries(parent).Any(entry=>!allowed.Contains(Path.GetFileName(entry))))
            throw new InvalidDataException("unreconciled candidate package or unknown owned sibling");
        using(var workspace=Present(root)?OpenExplicitlyEnabled(root,true)!:CreateOwnedRoot(parent,id,owner)){}
        return new(root,exports);
    }

    internal static CandidatePaths ValidateSyntheticCandidateRootLocally(string exactRoot)
    {
        string parent=Path.GetDirectoryName(exactRoot)??throw new InvalidDataException("candidate parent required");
        ValidateCandidateParentName(parent);
        var owner=CurrentUser();WinNotch.Integration.Connect.HelperPackageManifest.ValidateCandidateContainer(parent);
        ReadExact(Path.Combine(parent,"candidate.marker"),"WinNotch.Connect.Candidate/v1\n"+owner.Value+"\n"+Path.GetFileName(parent)+"\n",owner);
        string rootName=Path.GetFileName(exactRoot);
        if(!rootName.StartsWith(RootPrefix,StringComparison.Ordinal)||!IsId(rootName[RootPrefix.Length..]))throw new InvalidDataException("candidate root invalid");
        ReadExact(Path.Combine(parent,"root.pointer"),"WinNotch.Connect.Pointer/v1\n"+owner.Value+"\n"+rootName[RootPrefix.Length..]+"\n",owner);
        string exports=Path.Combine(parent,"exports");ValidateDirectory(exports,owner);
        return new(exactRoot,exports);
    }
    static void ValidateCandidateParentName(string parent)
    {
        string name=Path.GetFileName(parent);
        string profile=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd(Path.DirectorySeparatorChar);
        WinNotch.Integration.Connect.HelperPackageManifest.ValidateTrustedBase(profile);
        if(!string.Equals(Path.GetDirectoryName(parent),profile,StringComparison.OrdinalIgnoreCase)||
            !name.StartsWith("wnc-candidate-",StringComparison.Ordinal)||!Guid.TryParseExact(name["wnc-candidate-".Length..],"N",out _))
            throw new InvalidDataException("local synthetic candidate parent only");
    }
    internal static void ValidatePrivateExportParent(string trustedExportRoot,string chosenParent)
    {
        string root=ExistingDirectory(trustedExportRoot),parent=ExistingDirectory(chosenParent);
        WinNotch.Integration.Connect.HelperPackageManifest.ValidateTrustedBase(root);
        if(!parent.Equals(root,StringComparison.OrdinalIgnoreCase)&&!parent.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("outside trusted private export root");
        var owner=CurrentUser();
        for(string? p=parent;p!=null;p=Path.GetDirectoryName(p))
        {
            ValidateDirectory(p,owner);
            if(p.Equals(root,StringComparison.OrdinalIgnoreCase))return;
        }
        throw new UnauthorizedAccessException("private export ancestry invalid");
    }

    // Only the normal core may touch owned staging paths while active; no orphan payload is guessed
    // safe to delete. Nonempty staging during startup is an explicit preservation/recovery blocker.
    internal PhoneReceiveStage BeginStageLocally(bool preserveAccepted=false)
    {
        EnsureOpen();
        if(stage!=null)throw new InvalidOperationException("stage already active");
        using var identity=WindowsIdentity.GetCurrent();
        // Existing core creates child files with inherited ACL and default owner. Refuse elevated
        // group-default owner, rather than permitting group ownership of received payload.
        if(identity.Owner is not { } defaultOwner||!sid.Equals(defaultOwner))throw new InvalidOperationException("default file owner is not current user");
        ValidateLayout();
        if(States.Any(s=>Present(Path.Combine(Root,s)))||Directory.EnumerateFileSystemEntries(StageRoot).Any())
            throw new InvalidDataException("staging not reconciled");
        WriteRecord(Path.Combine(Root,States[0]),StateRecord(States[0]),sid);
        stage=new PhoneReceiveStage(StageRoot,preserveAccepted:preserveAccepted);
        stage.SetEnabledLocally(true);
        return stage;
    }

    internal void FinishStageLocally(bool completed)
    {
        EnsureOpen();
        var current=stage??throw new InvalidOperationException("no active stage");
        current.SetEnabledLocally(false);
        current.SweepLocally();
        ValidateDirectory(StageRoot,sid);
        if(Directory.EnumerateFileSystemEntries(StageRoot).Any())
            throw new InvalidDataException("stage not empty; preserve for recovery");
        string terminal=completed?States[1]:States[2],path=Path.Combine(Root,terminal);
        WriteRecord(path,StateRecord(terminal),sid);
        DeleteRecord(Path.Combine(Root,States[0]),StateRecord(States[0]),sid);
        DeleteRecord(path,StateRecord(terminal),sid);
        stage=null;
    }

    // Key generation is allowed only after an explicit active receive stage exists. Receiver
    // certificate construction can later use this lease; no export/PFX/store or machine key.
    internal KeyLease CreateKeyLocally()
    {
        EnsureOpen();
        if(stage==null)throw new InvalidOperationException("receive is not enabled");
        ValidateLayout();
        if(ReadJournals().Count>=MaxJournals)throw new InvalidDataException("journal cap");
        string id=RandomId(),name=KeyName(id),path=JournalPath(id),record=KeyRecord(id);
        VerifyAbsent(name);
        WriteRecord(path,record,sid); // durable intent before CNG creation
        CngKey? key=null;
        try
        {
            var options=new CngKeyCreationParameters{
                Provider=Provider,KeyCreationOptions=CngKeyCreationOptions.None,
                ExportPolicy=CngExportPolicies.None,KeyUsage=CngKeyUsages.Signing|CngKeyUsages.Decryption};
            options.Parameters.Add(new CngProperty("Length",BitConverter.GetBytes(2048),CngPropertyOptions.None));
            options.Parameters.Add(new CngProperty(OwnerProperty,Ownership(id),OwnerOptions));
            key=CngKey.Create(CngAlgorithm.Rsa,name,options);
            VerifyOwned(key,id);
            var lease=new KeyLease(this,id,key);
            leases.Add(lease);
            return lease;
        }
        catch
        {
            // If creation failed before returning a verified ownership handle, preserve the intent
            // and any ambiguous key rather than guessing that the generated name proves ownership.
            key?.Dispose();
            throw;
        }
    }

    internal sealed class KeyLease : IDisposable
    {
        readonly OwnedReceiveWorkspace workspace;
        readonly string id;
        CngKey? key;
        internal string Name=>workspace.KeyName(id);
        internal KeyLease(OwnedReceiveWorkspace workspace,string id,CngKey key)
        {this.workspace=workspace;this.id=id;this.key=key;}
        // Borrow signing implementation; caller disposes derived RSA/cert before the lease.
        internal RSA OpenSigningKey()
        {
            var value=key??throw new ObjectDisposedException(nameof(KeyLease));
            workspace.VerifyOwned(value,id);
            return new RSACng(value);
        }
        public void Dispose()
        {
            var owned=key;if(owned==null)return;
            key=null;
            try
            {
                workspace.DeleteKeyAndRecord(id,owned);
                workspace.leases.Remove(this);
            }
            finally{owned.Dispose();}
        }
    }

    void Reconcile()
    {
        ValidateLayout();
        var markers=States.Where(s=>Present(Path.Combine(Root,s))).ToArray();
        foreach(string marker in markers)ReadExact(Path.Combine(Root,marker),StateRecord(marker),sid);
        if(markers.Contains(States[1])&&markers.Contains(States[2]))
            throw new InvalidDataException("conflicting stage markers");
        if(Directory.EnumerateFileSystemEntries(StageRoot).Any())
            throw new InvalidDataException("nonempty interrupted staging preserved");
        var ids=ReadJournals(); // validate all names/content/ACLs before opening any key
        var opened=new List<(string Id,CngKey? Key)>();
        try
        {
            foreach(string id in ids)
            {
                string name=KeyName(id);
                if(CngKey.Exists(name,Provider,CngKeyOpenOptions.UserKey))
                {
                    var key=CngKey.Open(name,Provider,CngKeyOpenOptions.UserKey);
                    opened.Add((id,key));
                    VerifyOwned(key,id);
                }
                else{VerifyAbsent(name);opened.Add((id,null));}
            }
            // No mutation until the entire bounded state is validated.
            foreach(var entry in opened)DeleteKeyAndRecord(entry.Id,entry.Key);
            foreach(string marker in markers)DeleteRecord(Path.Combine(Root,marker),StateRecord(marker),sid);
        }
        finally{foreach(var entry in opened)entry.Key?.Dispose();}
    }

    List<string> ReadJournals()
    {
        ValidateDirectory(KeysRoot,sid);
        var ids=new List<string>();
        foreach(string path in Directory.EnumerateFileSystemEntries(KeysRoot))
        {
            string name=Path.GetFileName(path);
            if(ids.Count>=MaxJournals||!name.StartsWith("key-",StringComparison.Ordinal)||
               !name.EndsWith(".intent",StringComparison.Ordinal)||!IsId(name[4..^7]))
                throw new InvalidDataException("unrecognized key journal");
            string id=name[4..^7];
            ReadExact(path,KeyRecord(id),sid);
            ids.Add(id);
        }
        return ids;
    }

    void DeleteKeyAndRecord(string id,CngKey? key)
    {
        string path=JournalPath(id),name=KeyName(id);
        ReadExact(path,KeyRecord(id),sid);
        if(key!=null)
        {
            VerifyOwned(key,id);
            key.Delete();
        }
        VerifyAbsent(name);
        DeleteRecord(path,KeyRecord(id),sid);
    }

    void VerifyOwned(CngKey key,string id)
    {
        if(key.KeyName!=KeyName(id)||key.Provider!=Provider||key.IsMachineKey||key.IsEphemeral||
           key.Algorithm!=CngAlgorithm.Rsa||key.ExportPolicy!=CngExportPolicies.None||
           !CryptographicOperations.FixedTimeEquals(key.GetProperty(OwnerProperty,CngPropertyOptions.CustomProperty).GetValue(),Ownership(id)))
            throw new InvalidDataException("CNG owner mismatch; preserve journal/key");
    }
    static void VerifyAbsent(string name)
    {
        if(CngKey.Exists(name,Provider,CngKeyOpenOptions.UserKey))throw new InvalidDataException("key name exists");
        try{using var unexpected=CngKey.Open(name,Provider,CngKeyOpenOptions.UserKey);throw new InvalidDataException("key still opens");}
        catch(CryptographicException e) when(e.HResult is unchecked((int)0x80090016) or unchecked((int)0x80090011)){}
    }

    internal string KeyName(string id)=>IsId(id)?KeyPrefix+rootId+"-"+id:throw new InvalidDataException("invalid key id");
    internal string JournalPath(string id)=>IsId(id)?Path.Combine(KeysRoot,"key-"+id+".intent"):throw new InvalidDataException("invalid key id");
    internal string KeyRecord(string id)=>"WinNotch.Connect.Key/v1\n"+sid.Value+"\n"+rootId+"\n"+id+"\n";
    internal string StateRecord(string state)=>"WinNotch.Connect.Stage/v1\n"+sid.Value+"\n"+rootId+"\n"+state+"\n";
    // NCRYPT_PERSIST_FLAG is only a set flag. Query the persisted custom namespace with CustomProperty alone.
    byte[] Ownership(string id)=>SHA256.HashData(Utf8.GetBytes(KeyRecord(id)));
    static string RootRecord(string id,SecurityIdentifier owner)=>"WinNotch.Connect.Root/v1\n"+owner.Value+"\n"+id+"\n";
    static string RandomId()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    static bool IsId(string id)=>id.Length==64&&id.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    static SecurityIdentifier CurrentUser()
    {
        using var identity=WindowsIdentity.GetCurrent();
        return identity.User??throw new UnauthorizedAccessException("actual user SID unavailable");
    }

    void ValidateLayout()
    {
        ValidateDirectory(Root,sid);
        ReadExact(Path.Combine(Root,"root.marker"),RootRecord(rootId,sid),sid);
        ValidateDirectory(StageRoot,sid);
        ValidateDirectory(KeysRoot,sid);
        var allowed=new HashSet<string>(States.Concat(["root.marker","root.lock","stage","keys"]),StringComparer.Ordinal);
        foreach(string path in Directory.EnumerateFileSystemEntries(Root))
            if(!allowed.Remove(Path.GetFileName(path)))throw new InvalidDataException("unknown workspace entry");
    }
    void EnsureOpen(){if(disposed)throw new ObjectDisposedException(nameof(OwnedReceiveWorkspace));}

    static string ExistingDirectory(string path)
    {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||path.Length<3||
            path[1]!=':'||path.AsSpan(2).Contains(':')||Path.GetFullPath(path)!=path)
            throw new InvalidDataException("noncanonical local path");
        string? part=path;
        while(part!=null)
        {
            if(part.EndsWith(' ')||part.EndsWith('.'))throw new InvalidDataException("ambiguous directory component");
            var attrs=File.GetAttributes(part);
            if((attrs&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidDataException("unsafe directory ancestry");
            part=Path.GetDirectoryName(part);
        }
        return path;
    }
    static bool Present(string path)
    {
        try{_=File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    static void CreateDirectory(string path,SecurityIdentifier owner)
    {
        if(Present(path))throw new IOException("workspace directory exists");
        var acl=new DirectorySecurity();
        ConfigureAcl(acl,owner,true);
        new DirectoryInfo(path).Create(acl);
        if(WinNotch.Integration.Connect.HelperPackageManifest.IsCandidateContainerPath(path))WinNotch.Integration.Connect.HelperPackageManifest.ValidateCandidateContainer(path);else ValidateDirectory(path,owner);
    }
    static void ConfigureAcl(FileSystemSecurity acl,SecurityIdentifier owner,bool directory)
    {
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(true,false);
        var inherit=directory?InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit:InheritanceFlags.None;
        acl.AddAccessRule(new FileSystemAccessRule(Network,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Deny));
        acl.AddAccessRule(new FileSystemAccessRule(owner,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Allow));
    }
    static void ValidateDirectory(string path,SecurityIdentifier owner)
    {
        ExistingDirectory(path);
        ValidateAcl(new DirectoryInfo(path).GetAccessControl(),owner,true);
    }
    static void ValidateRecordParent(string path,SecurityIdentifier owner)
    {
        string parent=Path.GetDirectoryName(path)!;
        if((Path.GetFileName(path) is "candidate.marker" or "root.pointer")&&
            WinNotch.Integration.Connect.HelperPackageManifest.IsCandidateContainerPath(parent))
            WinNotch.Integration.Connect.HelperPackageManifest.ValidateCandidateContainer(parent);
        else ValidateDirectory(parent,owner);
    }
    static void ValidateFile(string path,SecurityIdentifier owner)
    {
        ValidateRecordParent(path,owner);
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new InvalidDataException("unsafe record file");
        ValidateAcl(new FileInfo(path).GetAccessControl(),owner,false);
    }
    static void ValidateAcl(FileSystemSecurity acl,SecurityIdentifier owner,bool directory)
    {
        if(!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier)))||!acl.AreAccessRulesProtected)
            throw new UnauthorizedAccessException("workspace ACL owner/protection mismatch");
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        var inherit=directory?InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit:InheritanceFlags.None;
        var denied=new FileSystemAccessRule(Network,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Deny).FileSystemRights;
        if(rules.Length!=2||rules.Any(r=>r.IsInherited||r.InheritanceFlags!=inherit||r.PropagationFlags!=PropagationFlags.None)||
           rules.Count(r=>r.IdentityReference.Equals(owner)&&r.AccessControlType==AccessControlType.Allow&&r.FileSystemRights==FileSystemRights.FullControl)!=1||
           rules.Count(r=>r.IdentityReference.Equals(Network)&&r.AccessControlType==AccessControlType.Deny&&
               r.FileSystemRights==denied)!=1)
            throw new UnauthorizedAccessException("workspace ACL rules mismatch");
    }
    internal static void WriteRecord(string path,string content,SecurityIdentifier owner)
    {
        ValidateRecordParent(path,owner);
        byte[] bytes=Utf8.GetBytes(content);
        if(bytes.Length>MaxRecordBytes)throw new InvalidDataException("record too large");
        var acl=new FileSecurity();
        ConfigureAcl(acl,owner,false);
        using(var file=new FileInfo(path).Create(FileMode.CreateNew,FileSystemRights.FullControl,FileShare.None,
            4096,FileOptions.WriteThrough,acl))
        {
            ValidateAcl(file.GetAccessControl(),owner,false);
            file.Write(bytes);
            file.Flush(flushToDisk:true);
        }
        ValidateFile(path,owner);
    }
    static string ReadBounded(FileStream file)
    {
        if(file.Length>MaxRecordBytes||file.Length<1)throw new InvalidDataException("record size invalid");
        byte[] bytes=new byte[(int)file.Length];file.ReadExactly(bytes);
        if(file.ReadByte()!=-1)throw new InvalidDataException("record grew while reading");
        return Utf8.GetString(bytes);
    }
    static void ReadExact(string path,string expected,SecurityIdentifier owner)
    {
        ValidateFile(path,owner);
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        ValidateAcl(file.GetAccessControl(),owner,false);
        if(ReadBounded(file)!=expected)throw new InvalidDataException("record identity mismatch");
    }
    static void DeleteRecord(string path,string expected,SecurityIdentifier owner)
    {
        ReadExact(path,expected,owner);
        File.Delete(path); // exact known record, no recursive cleanup
    }

    public void Dispose()
    {
        if(disposed)return;
        try
        {
            try{if(stage!=null)FinishStageLocally(false);}
            finally{foreach(var lease in leases.ToArray())lease.Dispose();}
        }
        finally{disposed=true;ownershipLock.Dispose();}
    }
}
