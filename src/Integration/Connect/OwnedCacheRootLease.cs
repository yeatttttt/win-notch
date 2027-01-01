using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using R=WinNotch.Integration.Connect.OwnedCacheReservation;

namespace WinNotch.Integration.Connect;

// Dormant native create-new directory authority for an explicitly authorized,
// private local parent. It never adopts a pre-existing session/batch directory,
// opens payloads, deletes files, recovers old roots, or enables transfer. The
// caller must authorize the parent before calling; future product activation
// must establish its single session owner and orphan policy. Test callers use
// generated private scratch only. Same-user/admin adversaries are out of scope.
internal sealed partial class OwnedCacheRootLease : IDisposable
{
    internal sealed class BatchLease
    {
        internal Guid BatchId {get;}
        internal string Path {get;}
        internal M.FileIdentity Identity {get;}
        internal R.Creation Creation {get;}
        internal BatchLease(R.Creation creation,string path,M.FileIdentity identity)
        {Creation=creation;BatchId=creation.Owner.BatchId;Path=path;Identity=identity;}
    }

    readonly object gate=new();
    readonly R ledger;
    readonly R.NativeSessionClaim session;
    readonly SecurityIdentifier owner;
    readonly string parent;
    readonly M.FileIdentity parentId;
    readonly SafeFileHandle parentHandle,rootHandle;
    readonly Dictionary<Guid,(BatchLease Lease,SafeFileHandle Handle)> batches=new();
    bool disposed,blocked,ingressActive,disposeRequested;
    internal string RootPath {get;}
    internal M.FileIdentity RootIdentity {get;}
    internal bool Unavailable {get{lock(gate)return disposed||blocked;}}

    private OwnedCacheRootLease(R ledger,R.NativeSessionClaim session,SecurityIdentifier owner,string parent,M.FileIdentity parentId,SafeFileHandle parentHandle,
        string root,M.FileIdentity rootId,SafeFileHandle rootHandle)
    {this.ledger=ledger;this.session=session;this.owner=owner;this.parent=parent;this.parentId=parentId;this.parentHandle=parentHandle;
        RootPath=root;RootIdentity=rootId;this.rootHandle=rootHandle;}

    static void Check(bool valid,string reason)
    {if(!valid)throw new InvalidDataException(reason);}
    static SecurityIdentifier Network=>new(WellKnownSidType.NetworkSid,null);
    static void ExactPrivateDirectory(string path,SecurityIdentifier owner)
    {
        HelperPackageManifest.ValidateTrustedBase(path);
        string? volume=Path.GetPathRoot(path);
        Check(volume!=null&&new DriveInfo(volume).DriveType==DriveType.Fixed,"owned cache requires fixed local volume");
        var acl=new DirectoryInfo(path).GetAccessControl();
        // Reuse the audited ACL check, but do not allow the optional third
        // benign candidate-package ACE for a private cache directory.
        HelperPackageManifest.ValidateCandidateContainerAcl(acl,owner);
        Check(new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0).DiscretionaryAcl?.Count==2,"owned cache ACL must have two exact ACEs");
    }
    static string DirectChild(string parent,string name)
    {
        string path=Path.Combine(parent,name);
        Check(Path.GetFullPath(path)==path&&Path.GetDirectoryName(path)==parent&&path.Length<=1024,"owned cache direct-child path");
        return path;
    }
    [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes{internal uint Length;internal IntPtr Descriptor;internal int Inherit;}
    [StructLayout(LayoutKind.Sequential)] readonly record struct NativeId(ulong Volume,ulong Low,ulong High);
    [StructLayout(LayoutKind.Sequential)] struct Attributes{internal uint Value,Tag;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateDirectoryW(string path,ref SecurityAttributes security);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out NativeId data,uint size);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out Attributes data,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint size,uint flags);

    static void CreatePrivateNew(string path,SecurityIdentifier owner)
    {
        var acl=new DirectorySecurity();acl.SetOwner(owner);acl.SetAccessRuleProtection(true,false);
        const InheritanceFlags inheritance=InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit;
        acl.AddAccessRule(new FileSystemAccessRule(Network,FileSystemRights.FullControl,inheritance,PropagationFlags.None,AccessControlType.Deny));
        acl.AddAccessRule(new FileSystemAccessRule(owner,FileSystemRights.FullControl,inheritance,PropagationFlags.None,AccessControlType.Allow));
        byte[] binary=acl.GetSecurityDescriptorBinaryForm();var pinned=GCHandle.Alloc(binary,GCHandleType.Pinned);
        try
        {
            var attrs=new SecurityAttributes{Length=(uint)Marshal.SizeOf<SecurityAttributes>(),Descriptor=pinned.AddrOfPinnedObject()};
            // CreateDirectoryW fails if *anything* already exists, including
            // an old root: never reopen/repair/adopt or change its ACL.
            if(!CreateDirectoryW(path,ref attrs))throw new IOException("owned cache create-new directory refused");
        }
        finally{pinned.Free();}
    }
    static SafeFileHandle HoldDirectory(string path)
    {
        // List-directory access participates in share arbitration. Refuse
        // competing writes/deletes; do not follow a final reparse object.
        var h=CreateFileW(path,0x81,1,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
        if(h.IsInvalid){h.Dispose();throw new IOException("owned cache directory handle refused");}
        return h;
    }
    static M.FileIdentity Identity(SafeFileHandle h,string path,SecurityIdentifier owner)
    {
        Check(!h.IsClosed&&!h.IsInvalid&&GetFileInformationByHandleEx(h,9,out Attributes attrs,(uint)Marshal.SizeOf<Attributes>())&&
            (attrs.Value&((uint)FileAttributes.Directory|(uint)FileAttributes.ReparsePoint))==(uint)FileAttributes.Directory,
            "owned cache directory type/reparse refusal");
        Check(GetFileInformationByHandleEx(h,18,out NativeId id,(uint)Marshal.SizeOf<NativeId>())&&id.Volume!=0&&(id.Low!=0||id.High!=0),
            "owned cache directory identity unavailable");
        var final=new StringBuilder(2048);uint length=GetFinalPathNameByHandleW(h,final,(uint)final.Capacity,0);
        Check(length>0&&length<final.Capacity&&string.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase),
            "owned cache actual held path mismatch");
        ExactPrivateDirectory(path,owner);
        return new(id.Volume,id.Low,id.High);
    }
    // The parent is only a held, caller-authorized private anchor; it is
    // never a cache root and this object has no deletion API. A fresh unique
    // session root is required. Failure preserves anything already created.
    internal static OwnedCacheRootLease CreateNew(string authorizedPrivateParent,R ledger)
    {
        if(ledger==null)throw new ArgumentNullException(nameof(ledger));
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.User??throw new InvalidDataException("owned cache user unavailable");
        ExactPrivateDirectory(authorizedPrivateParent,owner);
        var parentHold=HoldDirectory(authorizedPrivateParent);SafeFileHandle? rootHold=null;
        try
        {
            var parentId=Identity(parentHold,authorizedPrivateParent,owner);
            var session=ledger.TryClaimNativeSession()??throw new InvalidDataException("owned cache session claim unavailable");
            string root=DirectChild(authorizedPrivateParent,"cache-session-"+Guid.NewGuid().ToString("N"));
            CreatePrivateNew(root,owner);rootHold=HoldDirectory(root);
            var rootId=Identity(rootHold,root,owner);
            Check(rootId.VolumeSerial==parentId.VolumeSerial&&rootId!=parentId&&!Directory.EnumerateFileSystemEntries(root).Any(),
                "owned cache new session not exact empty local child");
            return new(ledger,session,owner,authorizedPrivateParent,parentId,parentHold,root,rootId,rootHold);
        }
        catch{rootHold?.Dispose();parentHold.Dispose();throw;}
    }
    bool RevalidateSession()
    {
        if(disposed||blocked)return false;
        try
        {
            Check(Identity(parentHandle,parent,owner)==parentId&&Identity(rootHandle,RootPath,owner)==RootIdentity,
                "owned cache session ancestor replaced");
            // Do not enumerate recursively or adopt unknown children.
            var entries=Directory.EnumerateFileSystemEntries(RootPath).Take(WinNotch.Integration.Connect.DeferredPhoneSendQueue.MaximumEntries+1)
                .Order(StringComparer.Ordinal).ToArray();
            Check(entries.SequenceEqual(batches.Values.Select(b=>b.Lease.Path).Order(StringComparer.Ordinal)),"owned cache unknown session child");
            foreach(var b in batches.Values)Check(Identity(b.Handle,b.Lease.Path,owner)==b.Lease.Identity,"owned cache batch replaced");
            return true;
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {blocked=true;return false;}
    }
    // Only the exact ledger's creating reservation can claim one native
    // directory. The active claim prevents Bind/Retain while creation I/O
    // runs. No path argument and no retry/adoption after ambiguity.
    internal BatchLease? TryCreateBatch(R.Creation exact)
    {
        lock(gate)
        {
            if(disposed||blocked||ingressActive)return null;
            var claim=ledger.TryClaimNativeRoot(session,exact);
            if(claim==null)return null;
            SafeFileHandle? hold=null;
            try
            {
                Check(RevalidateSession(),"owned cache session unavailable");
                string path=DirectChild(RootPath,"batch-"+exact.Owner.BatchId.ToString("N"));
                CreatePrivateNew(path,owner);hold=HoldDirectory(path);
                var id=Identity(hold,path,owner);
                Check(id.VolumeSerial==RootIdentity.VolumeSerial&&id!=RootIdentity&&!Directory.EnumerateFileSystemEntries(path).Any(),
                    "owned cache new batch not exact empty local child");
                var lease=new BatchLease(exact,path,id);
                batches.Add(lease.BatchId,(lease,hold));
                Check(ledger.CompleteNativeRootClaim(claim,true),"owned cache claim retired during creation");
                return lease;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                hold?.Dispose();blocked=true;ledger.CompleteNativeRootClaim(claim,false);
                return null; // retain all accounting and unknown bytes on ambiguity
            }
            catch
            {
                hold?.Dispose();blocked=true;ledger.CompleteNativeRootClaim(claim,false);throw;
            }
        }
    }
    // Creation authority is reference exact, not a path or ID alone; binding
    // or retaining the creation retires this writer lease even if its native
    // directory handle remains held for future separately verified cleanup.
    // This is a point-in-time proof, not a byte-copy permit: the future
    // owner must hold an operation lease across actual writes.
    internal bool VerifyCreation(BatchLease exact)
    {
        lock(gate)return !ingressActive&&exact!=null&&batches.TryGetValue(exact.BatchId,out var stored)&&ReferenceEquals(stored.Lease,exact)&&ledger.IsNativeCreationCurrent(session,exact.Creation)&&RevalidateSession()&&ledger.IsNativeCreationCurrent(session,exact.Creation);
    }
    public void Dispose()
    {
        lock(gate)
        {
            // Monitor locks are reentrant. A caller-owned read stream may
            // call back on this thread; never close native root handles
            // while its admitted writer is still unwinding.
            if(ingressActive){blocked=true;disposeRequested=true;return;}
            DisposeCore();
        }
    }
    void DisposeCore()
    {
        if(disposed)return;disposed=true;
        foreach(var ingress in completedIngress.Values)foreach(var held in ingress.Held)held.Dispose();
        foreach(var b in batches.Values)b.Handle.Dispose();
        rootHandle.Dispose();parentHandle.Dispose();
        // No delete, no capacity release, no recovery/adoption.
    }
}
