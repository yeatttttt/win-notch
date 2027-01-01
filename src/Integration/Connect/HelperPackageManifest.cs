using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace WinNotch.Integration.Connect;

// The local candidate pins this manifest digest from its explicit trusted build/test config.
// Never trust an unsigned manifest discovered alongside an arbitrary executable. Production
// distribution still requires independently signed/version-bound package and protected install path.
internal static class HelperPackageManifest
{
    const int MaxFiles=512,MaxManifestBytes=256*1024;
    const long MaxTotalBytes=192L*1024*1024;
    internal sealed record Entry(string RelativePath,long Bytes,string Sha256);
    internal sealed record Manifest(string Version,Entry[] Files);
    internal sealed record Verified(string Root,string Exe,string Version,string Digest,string ManifestPath,string? StageRoot=null);
    const string StagePrefix="wnc-helper-",PayloadName="payload",ManifestName="package.manifest.json";
    static readonly SecurityIdentifier Network=new(WellKnownSidType.NetworkSid,null);
    static readonly SecurityIdentifier SystemSid=new(WellKnownSidType.LocalSystemSid,null);
    static readonly SecurityIdentifier Administrators=new(WellKnownSidType.BuiltinAdministratorsSid,null);
    static readonly SecurityIdentifier TrustedInstaller=new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    static readonly ConditionalWeakTable<Verified,StageOwnership> Stages=new();
    static readonly ConcurrentDictionary<string,ParentOwnership> Parents=new(StringComparer.Ordinal);
    sealed record ParentOwnership(string Base,string OwnerSid,FileIdentity Identity);
    sealed record StageOwnership(string Parent,string Wrapper,string OwnerSid,IReadOnlyDictionary<string,FileIdentity> Identities);
    static readonly JsonSerializerOptions Json=new(){MaxDepth=5,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false};

    internal static Verified Verify(string root,string manifestPath,string expectedDigest,string expectedVersion)
    {
        ValidateDirectory(root);ValidateFile(manifestPath);
        if(!Digest(expectedDigest)||string.IsNullOrWhiteSpace(expectedVersion)||expectedVersion.Length>128)
            throw new InvalidDataException("trusted manifest pin/version required");
        using var manifestFile=new FileStream(manifestPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(manifestFile.Length is <1 or >MaxManifestBytes)throw new InvalidDataException("manifest bound");
        byte[] manifestBytes=new byte[(int)manifestFile.Length];manifestFile.ReadExactly(manifestBytes);
        if(manifestFile.ReadByte()!=-1||!CryptographicOperations.FixedTimeEquals(SHA256.HashData(manifestBytes),Convert.FromHexString(expectedDigest)))
            throw new InvalidDataException("manifest digest mismatch");
        var manifest=JsonSerializer.Deserialize<Manifest>(manifestBytes,Json)??throw new InvalidDataException("manifest invalid");
        if(manifest.Version!=expectedVersion||manifest.Files==null||manifest.Files.Length is <1 or >MaxFiles)
            throw new InvalidDataException("manifest version/count");
        var expected=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
        long total=0;
        foreach(var entry in manifest.Files)
        {
            if(entry==null||!ValidRelative(entry.RelativePath)||entry.Bytes<0||entry.Bytes>MaxTotalBytes-total||
                !Digest(entry.Sha256)||!expected.TryAdd(entry.RelativePath,entry))throw new InvalidDataException("manifest entry invalid");
            total+=entry.Bytes;
            string relative=entry.RelativePath;
            int slash=relative.LastIndexOf('/');
            while(slash>=0){relative=relative[..slash];directories.Add(relative);slash=relative.LastIndexOf('/');}
        }
        var actual=EnumerateExact(root,directories);
        if(actual.Count!=expected.Count)throw new InvalidDataException("package file count mismatch");
        foreach(var file in actual)
        {
            if(!expected.TryGetValue(file.RelativePath,out var entry)||entry.RelativePath!=file.RelativePath||
                entry.Bytes!=file.Bytes||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(entry.Sha256),Convert.FromHexString(file.Sha256)))
                throw new InvalidDataException("package file mismatch");
        }
        string exe=Path.Combine(root,"WinNotch.Connect.Helper.exe"),dll=Path.Combine(root,"WinNotch.Connect.Helper.dll");
        if(!expected.ContainsKey("WinNotch.Connect.Helper.exe")||!expected.ContainsKey("WinNotch.Connect.Helper.dll")||
            FileVersionInfo.GetVersionInfo(dll).ProductVersion!=expectedVersion)throw new InvalidDataException("helper product version mismatch");
        return new(root,exe,expectedVersion,expectedDigest.ToUpperInvariant(),manifestPath);
    }

    // Installed signer verification uses the digest/size from the same independently
    // pinned manifest, not from the executable it is about to authenticate.
    internal static Entry PinnedHelperBinary(Verified package,string name)
    {
        if(name is not("WinNotch.Connect.Helper.exe" or "WinNotch.Connect.Helper.dll"))throw new InvalidDataException("unexpected helper binary");
        var manifest=JsonSerializer.Deserialize<Manifest>(ReadPinnedManifest(package.ManifestPath,package.Digest),Json)
            ??throw new InvalidDataException("manifest invalid");
        if(manifest.Version!=package.Version||manifest.Files==null||manifest.Files.Length is <1 or >MaxFiles)
            throw new InvalidDataException("manifest version/count");
        var entry=manifest.Files.SingleOrDefault(f=>f!=null&&f.RelativePath==name);
        if(entry==null||entry.Bytes<=0||entry.Bytes>MaxTotalBytes||!Digest(entry.Sha256))throw new InvalidDataException("helper binary pin unavailable");
        return entry;
    }
    // Provides an exact in-process-owned staging parent under an explicitly chosen safe
    // base (the local candidate uses the current user profile). Never modify existing ACLs.
    // The receive workspace may be under TEMP, but executable staging must not fall back
    // to TEMP or any ancestor with replacement permissions for other principals.
    internal static string CreateProtectedStagingParent(string trustedBase)
    {
        var owner=ActualUser();
        ValidateSafeAncestorTree(trustedBase,owner);
        string parent=Path.Combine(trustedBase,"wnc-helper-parent-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        CreatePrivateDirectoryCore(parent,owner);
        ValidateProtectedParent(parent,owner);
        var ownership=new ParentOwnership(trustedBase,owner.Value,Identity(parent,true));
        if(!Parents.TryAdd(parent,ownership))throw new InvalidDataException("parent identity collision");
        return parent;
    }

    // Only the same process that created this exact, empty parent can remove it.
    internal static bool CleanupProtectedStagingParent(string path)
    {
        if(path==null||!Parents.TryGetValue(path,out var ownership))return false;
        lock(ownership)
        {
            if(!Parents.TryGetValue(path,out _))return false;
            try
            {
                var owner=ActualUser();
                if(owner.Value!=ownership.OwnerSid||Path.GetDirectoryName(path)!=ownership.Base)return false;
                ValidateProtectedParent(path,owner);
                if(Directory.EnumerateFileSystemEntries(path).Any())return false;
                using(var h=OpenIdentity(path,true))
                {
                    if(ReadIdentity(h,true)!=ownership.Identity)return false;
                    MarkDelete(h);
                }
                Parents.TryRemove(path,out _);
                return true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
            {return false;}
        }
    }
    // Stage exact pinned bytes into a newly created, owner-only directory; never execute
    // directly from the source directory. The manifest is outside the payload itself.
    // The source may change while we copy; only the full re-verified private copy is returned.
    // No implicit cleanup of a partially created directory: retain it on ambiguity.
    internal static Verified StageVerified(Verified source,string protectedParent)
    {
        ArgumentNullException.ThrowIfNull(source);
        if(source.StageRoot!=null)throw new InvalidDataException("cannot restage a staging lease");
        var owner=ActualUser();
        ValidateProtectedParent(protectedParent,owner);
        var trusted=Verify(source.Root,source.ManifestPath,source.Digest,source.Version);
        if(!string.Equals(source.Exe,trusted.Exe,StringComparison.Ordinal)||
           Within(source.Root,protectedParent)||Within(protectedParent,source.Root))
            throw new InvalidDataException("source/staging overlap or executable mismatch");
        byte[] manifestBytes=ReadPinnedManifest(source.ManifestPath,trusted.Digest);
        var manifest=JsonSerializer.Deserialize<Manifest>(manifestBytes,Json)??throw new InvalidDataException("manifest invalid");
        if(manifest.Files==null||manifest.Version!=trusted.Version)throw new InvalidDataException("manifest changed");
        string wrapper=Path.Combine(protectedParent,StagePrefix+Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        string payload=Path.Combine(wrapper,PayloadName),privateManifest=Path.Combine(wrapper,ManifestName);
        var identities=new Dictionary<string,FileIdentity>(StringComparer.Ordinal);
        // Atomic directory creation: an existing object cannot be adopted even if it is owner-only.
        CreatePrivateDirectory(wrapper,owner);identities.Add(wrapper,Identity(wrapper,true));
        CreatePrivateDirectory(payload,owner);identities.Add(payload,Identity(payload,true));
        foreach(string relative in Directories(manifest))
        {
            string target=RelativeTarget(payload,relative);
            CreatePrivateDirectory(target,owner);identities.Add(target,Identity(target,true));
        }
        foreach(var entry in manifest.Files)
        {
            string from=RelativeTarget(trusted.Root,entry.RelativePath),to=RelativeTarget(payload,entry.RelativePath);
            ValidateFile(from);ValidatePrivateDirectory(Path.GetDirectoryName(to)!,owner);
            using(var input=new FileStream(from,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(input.Length!=entry.Bytes)throw new InvalidDataException("source size changed");
                using(var output=CreatePrivateFile(to,owner))
                {
                    // Copy no more than the pinned byte count; a growing source cannot fill disk.
                    byte[] buffer=new byte[64*1024];long left=entry.Bytes;
                    while(left>0)
                    {
                        int n=input.Read(buffer,0,(int)Math.Min(left,buffer.Length));
                        if(n<=0)throw new InvalidDataException("source shrank");
                        output.Write(buffer,0,n);left-=n;
                    }
                    if(input.ReadByte()!=-1||input.Length!=entry.Bytes)throw new InvalidDataException("source grew");
                    output.Flush(flushToDisk:true);
                }
            }
            ValidatePrivateFile(to,owner);identities.Add(to,Identity(to,false));
        }
        using(var output=CreatePrivateFile(privateManifest,owner))
        {output.Write(manifestBytes);output.Flush(flushToDisk:true);}
        ValidatePrivateFile(privateManifest,owner);identities.Add(privateManifest,Identity(privateManifest,false));

        var ownership=new StageOwnership(protectedParent,wrapper,owner.Value,identities);
        // Validate full staged tree, pin/version and every file digest again, in addition to
        // all ACLs and file identities. No source path is returned for launching.
        var staged=new Verified(payload,Path.Combine(payload,"WinNotch.Connect.Helper.exe"),trusted.Version,trusted.Digest,privateManifest,wrapper);
        ValidateStaged(staged,ownership,owner);
        Stages.Add(staged,ownership);
        return staged;
    }

    // Only the parent holding the original Verified instance may remove its own stage
    // after the exact child exited. No discovery, marker-based adoption, traversal of extras,
    // or recursive delete; altered/ambiguous state is intentionally retained.
    internal enum StageCleanupOutcome { Removed, NotOwned, LockedBeforeMutation, VerificationRefused, DeletionRefused, PartialMutation }
    internal static bool CleanupStaged(Verified staged)=>TryCleanupStaged(staged)==StageCleanupOutcome.Removed;

    // Exact child has already exited. A scanner/runtime can briefly hold a file open after exit.
    // Retry only recognized sharing/lock violation before the first deletion. Validate the entire
    // pinned tree and exact ACL/file identities from scratch on every attempt; never retry a
    // partial mutation, unknown ownership, modified content, or any other refusal.
    internal static async Task<StageCleanupOutcome> CleanupStagedAfterExitAsync(Verified staged,Action<string>? diagnostic=null)
    {
        int[] delays=[100,250,500,1000,1500];
        for(int attempt=0;;attempt++)
        {
            var outcome=TryCleanupStaged(staged,diagnostic);
            if(outcome!=StageCleanupOutcome.LockedBeforeMutation||attempt==delays.Length)return outcome;
            await Task.Delay(delays[attempt]).ConfigureAwait(false);
        }
    }

    static bool IsSharingOrLock(Exception error)
    {
        for(Exception? e=error;e!=null;e=e.InnerException)
        {
            if(e is System.ComponentModel.Win32Exception win32&&win32.NativeErrorCode is 32 or 33)return true;
            if(e is IOException&&(e.HResult==unchecked((int)0x80070020)||e.HResult==unchecked((int)0x80070021)))return true;
        }
        return false;
    }

    internal static StageCleanupOutcome TryCleanupStaged(Verified staged,Action<string>? diagnostic=null)
    {
        if(staged==null||!Stages.TryGetValue(staged,out var ownership))return StageCleanupOutcome.NotOwned;
        lock(ownership)
        {
            if(!Stages.TryGetValue(staged,out _))return StageCleanupOutcome.NotOwned;
            bool validated=false,mutated=false;string preflight="owner";
            try
            {
                var owner=ActualUser();
                if(owner.Value!=ownership.OwnerSid)return StageCleanupOutcome.VerificationRefused;
                var manifest=ValidateStaged(staged,ownership,owner,phase=>preflight=phase);
                validated=true;
                // All known paths were validated before the first deletion. Validate each
                // object again, then request deletion by the verified open object handle.
                void Remove(string path,bool directory)
                {DeleteExact(path,directory,ownership,owner);mutated=true;}
                foreach(var entry in manifest.Files)
                    Remove(RelativeTarget(staged.Root,entry.RelativePath),false);
                foreach(string relative in Directories(manifest).Reverse())
                    Remove(RelativeTarget(staged.Root,relative),true);
                Remove(staged.Root,true);
                Remove(staged.ManifestPath,false);
                Remove(ownership.Wrapper,true);
                Stages.Remove(staged);
                return StageCleanupOutcome.Removed;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
            {
                // Safe diagnostic only: fixed operation phase, exception type and numeric codes;
                // never include exception message, paths, file data or payload.
                try
                {
                    var native=e;
                    while(native is not System.ComponentModel.Win32Exception&&native.InnerException!=null)native=native.InnerException;
                    string safeReason=e is UnauthorizedAccessException?e.Message switch
                    {
                        "actual user SID unavailable"=>"user-sid", "untrusted staging ancestor owner or DACL"=>"ancestor-owner-dacl", "unknown ancestor ACE"=>"ancestor-ace",
                        "untrusted ancestor replacement rights"=>"ancestor-rights", "staging ACL owner/protection mismatch"=>"owner-protection",
                        "staging ACL structure mismatch"=>"acl-structure", "staging ACL rules mismatch"=>"acl-rules",_=>"os-access-denied"
                    }:"";
                    diagnostic?.Invoke((mutated?"partial":validated?"first-delete":"preflight-"+preflight)+"/"+e.GetType().Name+
                        "/"+e.HResult.ToString("X8")+(native is System.ComponentModel.Win32Exception w?"/win32:"+w.NativeErrorCode:"")+(safeReason.Length>0?"/"+safeReason:""));
                }
                catch(Exception observerError) when(observerError is not OutOfMemoryException){}
                if(mutated)return StageCleanupOutcome.PartialMutation;
                if(IsSharingOrLock(e))return StageCleanupOutcome.LockedBeforeMutation;
                return validated?StageCleanupOutcome.DeletionRefused:StageCleanupOutcome.VerificationRefused;
            }
        }
    }

    static Manifest ValidateStaged(Verified staged,StageOwnership ownership,SecurityIdentifier owner,Action<string>? phase=null)
    {
        if(staged.StageRoot!=ownership.Wrapper||Path.GetDirectoryName(ownership.Wrapper)!=ownership.Parent||
           staged.Root!=Path.Combine(ownership.Wrapper,PayloadName)||staged.ManifestPath!=Path.Combine(ownership.Wrapper,ManifestName)||
           staged.Exe!=Path.Combine(staged.Root,"WinNotch.Connect.Helper.exe")||owner.Value!=ownership.OwnerSid)
            throw new InvalidDataException("staged ownership mismatch");
        phase?.Invoke("parent-acl");ValidateProtectedParent(ownership.Parent,owner);
        phase?.Invoke("wrapper-acl-id");CheckOwnedObject(ownership.Wrapper,true,ownership,owner);
        phase?.Invoke("payload-acl-id");CheckOwnedObject(staged.Root,true,ownership,owner);
        phase?.Invoke("manifest-acl-id");CheckOwnedObject(staged.ManifestPath,false,ownership,owner);
        phase?.Invoke("wrapper-layout");var wrapperChildren=Directory.EnumerateFileSystemEntries(ownership.Wrapper).ToArray();
        if(wrapperChildren.Length!=2||!wrapperChildren.Contains(staged.Root,StringComparer.Ordinal)||
           !wrapperChildren.Contains(staged.ManifestPath,StringComparer.Ordinal))
            throw new InvalidDataException("unexpected staged wrapper member");
        phase?.Invoke("content");var verified=Verify(staged.Root,staged.ManifestPath,staged.Digest,staged.Version);
        if(verified.Exe!=staged.Exe)throw new InvalidDataException("staged executable mismatch");
        phase?.Invoke("manifest-content");var manifest=JsonSerializer.Deserialize<Manifest>(ReadPinnedManifest(staged.ManifestPath,staged.Digest),Json)
            ??throw new InvalidDataException("manifest invalid");
        var dirs=Directories(manifest).ToArray();
        if(ownership.Identities.Count!=3+dirs.Length+manifest.Files.Length)throw new InvalidDataException("staged identity count");
        phase?.Invoke("directory-acl-id");foreach(string dir in dirs)CheckOwnedObject(RelativeTarget(staged.Root,dir),true,ownership,owner);
        phase?.Invoke("file-acl-id");foreach(var entry in manifest.Files)CheckOwnedObject(RelativeTarget(staged.Root,entry.RelativePath),false,ownership,owner);
        return manifest;
    }

    static byte[] ReadPinnedManifest(string path,string digest)
    {
        ValidateFile(path);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <1 or >MaxManifestBytes)throw new InvalidDataException("manifest bound");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
        if(input.ReadByte()!=-1||!Digest(digest)||
           !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),Convert.FromHexString(digest)))
            throw new InvalidDataException("manifest pin mismatch");
        return bytes;
    }

    static IEnumerable<string> Directories(Manifest manifest)
    {
        var directories=new HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in manifest.Files)
        {
            string relative=entry.RelativePath;int slash=relative.LastIndexOf('/');
            while(slash>=0){relative=relative[..slash];directories.Add(relative);slash=relative.LastIndexOf('/');}
        }
        return directories.OrderBy(x=>x.Count(c=>c=='/')).ThenBy(x=>x,StringComparer.Ordinal);
    }

    static bool Within(string root,string path)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static string RelativeTarget(string root,string relative)
    {
        if(!ValidRelative(relative))throw new InvalidDataException("invalid staged path");
        string target=Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));
        if(!Within(root,target)||target==root||Path.GetFullPath(target)!=target)throw new InvalidDataException("staged path escape");
        return target;
    }

    static SecurityIdentifier ActualUser()
    {
        using var identity=WindowsIdentity.GetCurrent();
        return identity.User??throw new UnauthorizedAccessException("actual user SID unavailable");
    }
    static bool Privileged(SecurityIdentifier sid,SecurityIdentifier owner)
        =>sid.Equals(owner)||sid.Equals(SystemSid)||sid.Equals(Administrators)||sid.Equals(TrustedInstaller);

    // The outer candidate container contains only names of separately protected child objects.
    // Windows may add an inheritable read/traverse ACE to this container. Do not edit ACLs or
    // relax any child object: owner/NETWORK rules stay exact, and any extra is bounded to one
    // noncallback explicit read/execute allow with the observed inheritance flags. No mutation
    // or replacement right is tolerated. Only the exact direct-profile candidate namespace.
    internal static bool IsCandidateContainerPath(string path)
    {
        if(string.IsNullOrEmpty(path)||!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path)return false;
        string profile=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd(Path.DirectorySeparatorChar);
        string name=Path.GetFileName(path);
        const string prefix="wnc-candidate-";
        return string.Equals(Path.GetDirectoryName(path),profile,StringComparison.OrdinalIgnoreCase)&&
            name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out _);
    }
    internal static void ValidateCandidateContainer(string path)
    {
        if(!IsCandidateContainerPath(path))throw new InvalidDataException("exact candidate container required");
        var owner=ActualUser();
        ValidateDirectory(path);
        ValidateSafeAncestorTree(Path.GetDirectoryName(path)!,owner);
        ValidateCandidateContainerAcl(new DirectoryInfo(path).GetAccessControl(),owner);
    }
    internal static void ValidateCandidateContainerAcl(FileSystemSecurity acl,SecurityIdentifier owner)
    {
        if(!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier)))||!acl.AreAccessRulesProtected)
            throw new UnauthorizedAccessException("candidate container ACL owner/protection mismatch");
        var descriptor=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
        if(descriptor.DiscretionaryAcl==null||(descriptor.ControlFlags&ControlFlags.DiscretionaryAclPresent)==0||
           descriptor.DiscretionaryAcl.Count is <2 or >3||
           descriptor.DiscretionaryAcl.Cast<GenericAce>().Any(a=>a is not CommonAce c||c.IsCallback||
               c.AceQualifier is not(AceQualifier.AccessAllowed or AceQualifier.AccessDenied)))
            throw new UnauthorizedAccessException("candidate container ACL shape mismatch");
        const InheritanceFlags inherit=InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit;
        const AceFlags rawFlags=AceFlags.ContainerInherit|AceFlags.ObjectInherit;
        var denied=new FileSystemAccessRule(Network,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Deny).FileSystemRights;
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        if(rules.Length!=descriptor.DiscretionaryAcl.Count||rules.Any(r=>r.IsInherited||r.InheritanceFlags!=inherit||r.PropagationFlags!=PropagationFlags.None)||
           rules.Count(r=>r.IdentityReference.Equals(owner))!=1||rules.Count(r=>r.IdentityReference.Equals(Network))!=1||
           rules.Count(r=>r.IdentityReference.Equals(owner)&&r.AccessControlType==AccessControlType.Allow&&r.FileSystemRights==FileSystemRights.FullControl)!=1||
           rules.Count(r=>r.IdentityReference.Equals(Network)&&r.AccessControlType==AccessControlType.Deny&&r.FileSystemRights==denied)!=1)
            throw new UnauthorizedAccessException("candidate container ACL base rules mismatch");
        const int benign=(int)(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize);
        foreach(CommonAce ace in descriptor.DiscretionaryAcl)
        {
            if(ace.AceFlags!=rawFlags)throw new UnauthorizedAccessException("candidate container ACL flags mismatch");
            if(ace.SecurityIdentifier.Equals(owner)||ace.SecurityIdentifier.Equals(Network))continue;
            if(ace.AceQualifier!=AceQualifier.AccessAllowed||ace.AccessMask==0||(ace.AccessMask&~benign)!=0)
                throw new UnauthorizedAccessException("candidate container additional write/unknown right");
        }
    }

    static void ValidateProtectedParent(string path,SecurityIdentifier owner)
    {
        if(IsCandidateContainerPath(path)){ValidateCandidateContainer(path);return;}
        ValidatePrivateDirectory(path,owner);
        string ancestor=Path.GetDirectoryName(path)??throw new InvalidDataException("staging parent cannot be a volume root");
        ValidateSafeAncestorTree(ancestor,owner);
    }
    internal static void ValidateTrustedBase(string trustedBase)=>ValidateSafeAncestorTree(trustedBase,ActualUser());
    static void ValidateSafeAncestorTree(string path,SecurityIdentifier owner)
    {
        ValidateDirectory(path);
        // A protected child ACL cannot prevent a principal with DELETE_CHILD on its
        // parent from removing/replacing it. Check effective ACEs on every ancestor,
        // not just the leaf. Ignore inheritable-only ACEs that don't apply to that object.
        // SYSTEM, Administrators and TrustedInstaller are privileged Windows principals;
        // this boundary does not defend against an administrator or the same user SID.
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
        {
            var acl=new DirectoryInfo(p).GetAccessControl();
            var descriptor=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
            if(descriptor.Owner is not SecurityIdentifier ancestorOwner||!Privileged(ancestorOwner,owner)||
               descriptor.DiscretionaryAcl==null||(descriptor.ControlFlags&ControlFlags.DiscretionaryAclPresent)==0)
                throw new UnauthorizedAccessException("untrusted staging ancestor owner or DACL");
            const int dangerous=(int)(FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|
                FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership|FileSystemRights.WriteAttributes|
                FileSystemRights.WriteExtendedAttributes)|unchecked((int)0x50000000); // GENERIC_ALL / GENERIC_WRITE
            foreach(GenericAce ace in descriptor.DiscretionaryAcl)
            {
                if((ace.AceFlags&AceFlags.InheritOnly)!=0)continue;
                if(ace is not QualifiedAce qualified||
                   qualified.AceQualifier is not(AceQualifier.AccessAllowed or AceQualifier.AccessDenied))
                    throw new UnauthorizedAccessException("unknown ancestor ACE");
                if(qualified.AceQualifier==AceQualifier.AccessAllowed&&!Privileged(qualified.SecurityIdentifier,owner)&&
                   (qualified.AccessMask&dangerous)!=0)
                    throw new UnauthorizedAccessException("untrusted ancestor replacement rights");
            }
        }
    }

    static void ConfigureAcl(FileSystemSecurity acl,SecurityIdentifier owner,bool directory)
    {
        acl.SetOwner(owner);acl.SetAccessRuleProtection(true,false);
        var inheritance=directory?InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit:InheritanceFlags.None;
        acl.AddAccessRule(new FileSystemAccessRule(Network,FileSystemRights.FullControl,inheritance,PropagationFlags.None,AccessControlType.Deny));
        acl.AddAccessRule(new FileSystemAccessRule(owner,FileSystemRights.FullControl,inheritance,PropagationFlags.None,AccessControlType.Allow));
    }
    static void ValidateAcl(FileSystemSecurity acl,SecurityIdentifier owner,bool directory)
    {
        if(!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier)))||!acl.AreAccessRulesProtected)
            throw new UnauthorizedAccessException("staging ACL owner/protection mismatch");
        var descriptor=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
        if(descriptor.DiscretionaryAcl==null||descriptor.DiscretionaryAcl.Count!=2||
           descriptor.DiscretionaryAcl.Cast<GenericAce>().Any(a=>a is not CommonAce c||c.IsCallback))
            throw new UnauthorizedAccessException("staging ACL structure mismatch");
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        var inherit=directory?InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit:InheritanceFlags.None;
        var denied=new FileSystemAccessRule(Network,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Deny).FileSystemRights;
        if(rules.Length!=2||rules.Any(r=>r.IsInherited||r.InheritanceFlags!=inherit||r.PropagationFlags!=PropagationFlags.None)||
           rules.Count(r=>r.IdentityReference.Equals(owner)&&r.AccessControlType==AccessControlType.Allow&&r.FileSystemRights==FileSystemRights.FullControl)!=1||
           rules.Count(r=>r.IdentityReference.Equals(Network)&&r.AccessControlType==AccessControlType.Deny&&r.FileSystemRights==denied)!=1)
            throw new UnauthorizedAccessException("staging ACL rules mismatch");
    }
    static void ValidatePrivateDirectory(string path,SecurityIdentifier owner)
    {ValidateDirectory(path);ValidateAcl(new DirectoryInfo(path).GetAccessControl(),owner,true);}
    static void ValidatePrivateFile(string path,SecurityIdentifier owner)
    {ValidateFile(path);ValidateAcl(new FileInfo(path).GetAccessControl(),owner,false);}

    // Atomic CreateDirectoryW with explicit self-relative security descriptor.
    // https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-createdirectoryw
    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes{public int Length;public IntPtr Descriptor;public int Inherit;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateDirectoryW(string path,ref SecurityAttributes security);
    static void CreatePrivateDirectory(string path,SecurityIdentifier owner)
    {
        string parent=Path.GetDirectoryName(path)!;
        if(IsCandidateContainerPath(parent))ValidateCandidateContainer(parent);else ValidatePrivateDirectory(parent,owner);
        CreatePrivateDirectoryCore(path,owner);
    }
    static void CreatePrivateDirectoryCore(string path,SecurityIdentifier owner)
    {
        var acl=new DirectorySecurity();ConfigureAcl(acl,owner,true);
        byte[] descriptor=acl.GetSecurityDescriptorBinaryForm();
        var pinned=GCHandle.Alloc(descriptor,GCHandleType.Pinned);
        try
        {
            var attrs=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=pinned.AddrOfPinnedObject(),Inherit=0};
            if(!CreateDirectoryW(path,ref attrs))throw new IOException("private directory creation refused",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally{pinned.Free();}
        ValidatePrivateDirectory(path,owner);
    }
    static FileStream CreatePrivateFile(string path,SecurityIdentifier owner)
    {
        ValidatePrivateDirectory(Path.GetDirectoryName(path)!,owner);
        var acl=new FileSecurity();ConfigureAcl(acl,owner,false);
        var f=new FileInfo(path).Create(FileMode.CreateNew,FileSystemRights.FullControl,FileShare.None,65536,FileOptions.WriteThrough,acl);
        try{ValidateAcl(f.GetAccessControl(),owner,false);return f;}
        catch{f.Dispose();throw;}
    }

    // Verify the identity of the actual open file/directory, including no reparse point.
    // FileIdInfo uses the full volume serial and 128-bit file identifier.
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct FileIdentity(ulong VolumeSerial,ulong IdLow,ulong IdHigh);
    [StructLayout(LayoutKind.Sequential)]
    struct AttributeTag{public uint Attributes,Tag;}
    [StructLayout(LayoutKind.Sequential)]
    struct Disposition{public int Delete;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out FileIdentity value,uint size);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out AttributeTag value,uint size);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h,int kind,ref Disposition value,uint size);
    static SafeFileHandle OpenIdentity(string path,bool delete=false)
    {
        const uint ReadAttributes=0x80,DeleteAccess=0x10000,BackupSemantics=0x02000000,OpenReparsePoint=0x00200000;
        SafeFileHandle h=CreateFileW(path,ReadAttributes|(delete?DeleteAccess:0),7,IntPtr.Zero,3,BackupSemantics|OpenReparsePoint,IntPtr.Zero);
        if(!h.IsInvalid)return h;
        int error=Marshal.GetLastWin32Error();h.Dispose();
        throw new IOException("staged object open refused",new System.ComponentModel.Win32Exception(error));
    }
    static FileIdentity ReadIdentity(SafeFileHandle h,bool directory)
    {
        if(!GetFileInformationByHandleEx(h,9,out AttributeTag tag,(uint)Marshal.SizeOf<AttributeTag>())||
           (tag.Attributes&(uint)FileAttributes.ReparsePoint)!=0||
           ((tag.Attributes&(uint)FileAttributes.Directory)!=0)!=directory||
           !GetFileInformationByHandleEx(h,18,out FileIdentity id,(uint)Marshal.SizeOf<FileIdentity>())||
           id.IdLow==0&&id.IdHigh==0)
            throw new IOException("staged object identity unavailable");
        return id;
    }
    static FileIdentity Identity(string path,bool directory)
    {using var h=OpenIdentity(path);return ReadIdentity(h,directory);}
    static void CheckOwnedObject(string path,bool directory,StageOwnership ownership,SecurityIdentifier owner)
    {
        if(!Within(ownership.Wrapper,path)||!ownership.Identities.TryGetValue(path,out var expected))
            throw new InvalidDataException("unknown staged object");
        if(directory)ValidatePrivateDirectory(path,owner);else ValidatePrivateFile(path,owner);
        if(Identity(path,directory)!=expected)throw new InvalidDataException("staged object replaced");
    }
    static void DeleteExact(string path,bool directory,StageOwnership ownership,SecurityIdentifier owner)
    {
        ValidateProtectedParent(ownership.Parent,owner);
        CheckOwnedObject(path,directory,ownership,owner);
        if(directory&&Directory.EnumerateFileSystemEntries(path).Any())throw new InvalidDataException("nonempty staged directory");
        using var h=OpenIdentity(path,true);
        if(ReadIdentity(h,directory)!=ownership.Identities[path])throw new InvalidDataException("staged deletion identity mismatch");
        MarkDelete(h);
    }
    static void MarkDelete(SafeFileHandle h)
    {
        var disposition=new Disposition{Delete=1};
        if(!SetFileInformationByHandle(h,4,ref disposition,(uint)Marshal.SizeOf<Disposition>()))
            throw new IOException("staged object deletion refused",new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
    }
    // Test build harness can create bytes; digest must be pinned by the caller, never self-learned by controller.
    internal static byte[] BuildProofManifest(string root,string version)
    {
        ValidateDirectory(root);
        var entries=EnumerateExact(root,null).OrderBy(f=>f.RelativePath,StringComparer.Ordinal).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(new Manifest(version,entries),Json);
    }

    static List<Entry> EnumerateExact(string root,HashSet<string>? allowedDirectories)
    {
        var stack=new Stack<string>();stack.Push(root);
        var files=new List<Entry>();int dirs=0;long total=0;
        while(stack.Count>0)
        {
            string dir=stack.Pop();ValidateDirectory(dir);
            if(++dirs>MaxFiles+1)throw new InvalidDataException("package directory bound");
            string relativeDir=dir==root?"":Path.GetRelativePath(root,dir).Replace('\\','/');
            if(allowedDirectories!=null&&!allowedDirectories.Contains(relativeDir))throw new InvalidDataException("unexpected package directory");
            foreach(string path in Directory.EnumerateFileSystemEntries(dir))
            {
                var attrs=File.GetAttributes(path);
                if((attrs&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("package reparse");
                if((attrs&FileAttributes.Directory)!=0){stack.Push(path);continue;}
                if(files.Count>=MaxFiles)throw new InvalidDataException("package file bound");
                ValidateFile(path);
                string rel=Path.GetRelativePath(root,path).Replace('\\','/');
                if(!ValidRelative(rel))throw new InvalidDataException("package relative path invalid");
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                long size=input.Length;
                if(size<0||size>MaxTotalBytes-total)throw new InvalidDataException("package size bound");
                total+=size;
                string hash=Convert.ToHexString(SHA256.HashData(input));
                if(input.Length!=size)throw new InvalidDataException("package changed during verification");
                files.Add(new(rel,size,hash));
            }
        }
        return files;
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static bool ValidRelative(string? path)=>path is{Length:>0 and <=240}&&!path.Contains('\\')&&
        path.Split('/').All(part=>part.Length>0&&part is not("." or "..")&&!part.EndsWith('.')&&!part.EndsWith(' ')&&
            part.IndexOfAny(Path.GetInvalidFileNameChars())<0&&!part.Contains(':')&&!DosDevice(part));
    static bool DosDevice(string part)
    {
        string stem=part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"||
            stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
            (stem[3] is >= '1' and <= '9' or '\u00B9' or '\u00B2' or '\u00B3');
    }
    static void ValidateFile(string path)
    {
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path||path.AsSpan(2).Contains(':')||
            (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new InvalidDataException("unsafe package file");
        ValidateDirectory(Path.GetDirectoryName(path)!);
    }
    static void ValidateDirectory(string path)
    {
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path||path.Length<3||path[1]!=':'||
            path.StartsWith(@"\\",StringComparison.Ordinal)||path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("unsafe package directory");
        for(string? dir=path;dir!=null;dir=Path.GetDirectoryName(dir))
            if((File.GetAttributes(dir)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory||
                dir.EndsWith('.')||dir.EndsWith(' '))throw new InvalidDataException("unsafe package ancestry");
    }
}
