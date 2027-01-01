using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using W=WinNotch.Integration.Connect.PhoneSendProtocol;
using R=WinNotch.Integration.Connect.OwnedCacheReservation;

namespace WinNotch.Integration.Connect;

internal sealed partial class OwnedCacheRootLease
{
    // Explicit caller-owned held source selection, not path adoption. Current
    // only caller is the generated scratch fixture; a future user-selected
    // source adapter must independently authorize and hold its read handles
    // for the whole call. No caller path is opened for reading here.
    internal sealed class HeldSource
    {
        internal M.Manifest Manifest {get;}
        internal SafeFileHandle Root {get;}
        internal IReadOnlyList<FileStream> Files {get;}
        internal HeldSource(M.Manifest manifest,SafeFileHandle root,IReadOnlyList<FileStream> files)
        {
            if(manifest==null||root==null||files==null||files.Count is <1 or >W.MaximumFiles)throw new InvalidDataException("held source selection bounds");
            var copy=new List<FileStream>();
            foreach(var file in files){if(file==null||copy.Count>=W.MaximumFiles)throw new InvalidDataException("held source selection bounds");copy.Add(file);}
            if(copy.Count!=files.Count)throw new InvalidDataException("held source selection changed");
            Manifest=manifest;Root=root;Files=Array.AsReadOnly(copy.ToArray());
        }
    }
    // KnownCompleted is diagnostic exact-object metadata, NOT permission to
    // clean a path. Unverified incomplete files remain charged and preserved.
    internal sealed record IngressResult(BatchLease Batch,M.Manifest? Manifest,IReadOnlyList<M.Entry> KnownCompleted)
    {internal bool Owned=>Manifest!=null;}
    sealed record HeldIngress(IngressResult Receipt,FileStream[] Held);
    readonly Dictionary<Guid,HeldIngress> completedIngress=new();

    [StructLayout(LayoutKind.Sequential)] struct FileStandard{internal long Allocation,End;internal uint Links;internal byte Deleted,Directory;}
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out FileStandard data,uint size);
    static M.FileIdentity FileIdentity(SafeFileHandle h,string path,long bytes)
    {
        Check(!h.IsClosed&&!h.IsInvalid&&GetFileInformationByHandleEx(h,9,out Attributes attrs,(uint)Marshal.SizeOf<Attributes>())&&
            (attrs.Value&((uint)FileAttributes.Directory|(uint)FileAttributes.ReparsePoint))==0,
            "owned cache file type/reparse refusal");
        Check(GetFileInformationByHandleEx(h,1,out FileStandard standard,(uint)Marshal.SizeOf<FileStandard>())&&
            standard.Directory==0&&standard.Deleted==0&&standard.Links==1&&standard.End==bytes,"owned cache file size/link refusal");
        Check(GetFileInformationByHandleEx(h,18,out NativeId id,(uint)Marshal.SizeOf<NativeId>())&&id.Volume!=0&&(id.Low!=0||id.High!=0),
            "owned cache file identity unavailable");
        var final=new StringBuilder(2048);uint length=GetFinalPathNameByHandleW(h,final,(uint)final.Capacity,0);
        Check(length>0&&length<final.Capacity&&string.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase),
            "owned cache held file path mismatch");
        return new(id.Volume,id.Low,id.High);
    }
    FileSecurity NewPrivateFileAcl()
    {
        var acl=new FileSecurity();acl.SetOwner(owner);acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(Network,FileSystemRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new FileSystemAccessRule(owner,FileSystemRights.FullControl,AccessControlType.Allow));
        return acl;
    }
    void ExactFileAcl(FileStream file)
    {
        var acl=file.GetAccessControl();var raw=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        var denied=new FileSystemAccessRule(Network,FileSystemRights.FullControl,AccessControlType.Deny).FileSystemRights;
        Check(owner.Equals(acl.GetOwner(typeof(SecurityIdentifier)))&&acl.AreAccessRulesProtected&&raw.DiscretionaryAcl?.Count==2&&
            raw.DiscretionaryAcl.Cast<GenericAce>().All(a=>a is CommonAce c&&!c.IsCallback&&c.AceQualifier is AceQualifier.AccessAllowed or AceQualifier.AccessDenied)&&
            rules.Length==2&&rules.All(r=>!r.IsInherited&&r.InheritanceFlags==InheritanceFlags.None&&r.PropagationFlags==PropagationFlags.None)&&
            rules.Count(r=>r.IdentityReference.Equals(owner)&&r.AccessControlType==AccessControlType.Allow&&r.FileSystemRights==FileSystemRights.FullControl)==1&&
            rules.Count(r=>r.IdentityReference.Equals(Network)&&r.AccessControlType==AccessControlType.Deny&&r.FileSystemRights==denied)==1,
            "owned cache file private ACL mismatch");
    }
    static bool DeniesMutationOpen(string path)
    {
        // Nonmutating open probes for the explicitly authorized held private
        // source only; an unexpected successful handle is immediately closed.
        using var writer=CreateFileW(path,0x40000000,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        int writeError=Marshal.GetLastWin32Error();
        using var deleter=CreateFileW(path,0x10000,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        int deleteError=Marshal.GetLastWin32Error();
        return writer.IsInvalid&&writeError==32&&deleter.IsInvalid&&deleteError==32;
    }
    static bool DeniesDirectoryDelete(string path)
    {
        using var probe=CreateFileW(path,0x10000,7,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
        int error=Marshal.GetLastWin32Error();return probe.IsInvalid&&error==32;
    }
    void VerifySource(HeldSource source,BatchLease batch)
    {
        var m=source.Manifest;
        Check(m.Kind==M.StageKind.ProtectedCache&&m.RootIdentity!=batch.Identity&&m.RootIdentity!=RootIdentity&&
            Identity(source.Root,m.Root,owner)==m.RootIdentity&&DeniesDirectoryDelete(m.Root)&&
            m.WireFiles.Select(f=>f.Bytes).SequenceEqual(batch.Creation.Owner.FileBytes)&&source.Files.Count==m.Entries.Count,
            "held private source selection mismatch");
        Check(Directory.EnumerateFileSystemEntries(m.Root).Take(W.MaximumFiles+1).Order(StringComparer.Ordinal)
            .SequenceEqual(m.Entries.Select(e=>e.Path).Order(StringComparer.Ordinal)),"held source contains unknown objects");
        for(int i=0;i<m.Entries.Count;i++)
        {
            var entry=m.Entries[i];var file=source.Files[i]??throw new InvalidDataException("null held source file");
            Check(file.CanRead&&!file.CanWrite&&file.CanSeek&&
                FileIdentity(file.SafeFileHandle,entry.Path,entry.File.Bytes)==entry.Identity&&DeniesMutationOpen(entry.Path),
                "held private source file identity/share mismatch");
            ExactFileAcl(file);
        }
    }
    static string ReadBackHash(FileStream file)
    {file.Position=0;string value=Convert.ToHexString(SHA256.HashData(file));file.Position=0;return value;}
    void ThrowIfIngressStopped(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(blocked||disposed||disposeRequested)throw new OperationCanceledException("owned cache writer retired");
    }
    // Bounded copy from already held file, never beyond the exact charged
    // length, including zero-length files. Read one EOF byte but do not write
    // it; cancellation cannot create additional bytes after admission.
    string CopyExact(FileStream source,FileStream destination,long bytes,CancellationToken cancel)
    {
        long position=source.Position;source.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[64*1024];long left=bytes;
        try
        {
            while(left>0)
            {
                ThrowIfIngressStopped(cancel);
                int read=source.Read(buffer,0,(int)Math.Min(left,buffer.Length));
                Check(read>0&&read<=buffer.Length&&read<=left,"owned cache source ended or exceeded bound");
                ThrowIfIngressStopped(cancel);
                destination.Write(buffer,0,read);hash.AppendData(buffer,0,read);left-=read;
            }
            Check(source.ReadByte()==-1,"owned cache source exceeded reserved length");
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally{source.Position=position;}
    }
    FileStream OpenVerifiedRead(string path,M.FileIdentity exact,long bytes,string sha)
    {
        var h=CreateFileW(path,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        FileStream? stream=null;
        try
        {
            Check(!h.IsInvalid&&FileIdentity(h,path,bytes)==exact,"owned cache created file replaced before held read");
            stream=new FileStream(h,FileAccess.Read);
            ExactFileAcl(stream);
            Check(ReadBackHash(stream)==sha&&FileIdentity(stream.SafeFileHandle,path,bytes)==exact,"owned cache created bytes changed");
            return stream;
        }
        catch{if(stream!=null)stream.Dispose();else h.Dispose();throw;}
    }

    // Dormant actual ingress transaction. This root owner holds its gate and
    // native directory leases across all copy I/O, and the ledger's exact
    // writer claim blocks bind/retain/cleanup. It never implicitly removes
    // files on failure; an unknown/partial result stays charged and blocks
    // this session. No production caller, source discovery or network.
    internal IngressResult? CopyFromHeld(BatchLease exact,HeldSource source,CancellationToken cancel=default)
        =>source==null?null:CopyFromInputs(exact,source.Manifest.Entries,source.Files,b=>VerifySource(source,b),cancel);

    internal IngressResult? CopyFromSelection(BatchLease exact,SelectedSource source,CancellationToken cancel)
        =>source==null?null:CopyFromInputs(exact,source.Entries,source.Files,b=>source.Verify(b),cancel);

    IngressResult? CopyFromInputs(BatchLease exact,IReadOnlyList<M.Entry> inputs,IReadOnlyList<FileStream> files,
        Action<BatchLease> verify,CancellationToken cancel)
    {
        lock(gate)
        {
            if(ingressActive||!VerifyCreation(exact))return null;
            var claim=ledger.TryClaimNativeIngress(session,exact.Creation);
            if(claim==null)return null;
            ingressActive=true;
            var written=new List<M.Entry>();var held=new List<FileStream>();var facts=new List<M.Facts>();bool committed=false;
            try
            {
                ThrowIfIngressStopped(cancel);
                verify(exact);
                Check(!Directory.EnumerateFileSystemEntries(exact.Path).Any(),"owned cache batch was not empty before ingress");
                for(int i=0;i<inputs.Count;i++)
                {
                    ThrowIfIngressStopped(cancel);
                    Check(Identity(batches[exact.BatchId].Handle,exact.Path,owner)==exact.Identity,"owned cache write root changed");
                    var item=inputs[i];var input=files[i];
                    string path=DirectChild(exact.Path,item.File.Name);
                    M.FileIdentity createdId;string digest;
                    using(var output=new FileInfo(path).Create(FileMode.CreateNew,FileSystemRights.FullControl,FileShare.None,
                        4096,FileOptions.WriteThrough,NewPrivateFileAcl()))
                    {
                        ExactFileAcl(output);createdId=FileIdentity(output.SafeFileHandle,path,0);
                        Check(createdId.VolumeSerial==exact.Identity.VolumeSerial&&createdId!=exact.Identity,"owned cache created file not exact local object");
                        digest=CopyExact(input,output,item.File.Bytes,cancel);
                        output.Flush(true);
                        Check(digest==item.File.Sha256&&output.Length==item.File.Bytes&&ReadBackHash(output)==digest&&
                            FileIdentity(output.SafeFileHandle,path,item.File.Bytes)==createdId&&
                            FileIdentity(input.SafeFileHandle,item.Path,item.File.Bytes)==item.Identity,"owned cache copy identity/digest mismatch");
                    }
                    var stable=OpenVerifiedRead(path,createdId,item.File.Bytes,digest);held.Add(stable);
                    var metadata=new W.FileMetadata($"{exact.BatchId:N}-{i:D2}",item.File.Name,item.File.Bytes,"application/octet-stream",digest);
                    written.Add(new M.Entry(path,createdId,metadata));
                    facts.Add(new M.Facts(exact.BatchId,M.StageKind.ProtectedCache,exact.Path,path,true,true,true,true,true,1,
                        exact.Identity,createdId,item.File.Bytes,digest));
                }
                ThrowIfIngressStopped(cancel);
                verify(exact);
                Check(RevalidateSession()&&Directory.EnumerateFileSystemEntries(exact.Path).Take(W.MaximumFiles+1).Order(StringComparer.Ordinal)
                    .SequenceEqual(written.Select(e=>e.Path).Order(StringComparer.Ordinal)),"owned cache committed tree changed");
                var manifest=M.Create(exact.BatchId,M.StageKind.ProtectedCache,exact.Path,written.Select(e=>e.Path).ToArray(),
                    p=>facts.Single(f=>f.Path==p));
                var receipt=new IngressResult(exact,manifest,Array.AsReadOnly(written.ToArray()));
                completedIngress.Add(exact.BatchId,new HeldIngress(receipt,held.ToArray()));
                // Admission linearization: cancellation/retirement observed before
                // this final check retains the whole charge. A concurrent cancel
                // after this admission cannot undo an already admitted bind.
                ThrowIfIngressStopped(cancel);
                Check(ledger.CompleteNativeIngress(claim,manifest),"owned cache writer manifest refused");
                committed=true;return receipt;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {return new IngressResult(exact,null,Array.AsReadOnly(written.ToArray()));}
            finally
            {
                if(!committed)
                {
                    completedIngress.Remove(exact.BatchId);
                    foreach(var item in held)item.Dispose();
                    blocked=true;ledger.CompleteNativeIngress(claim,null);
                }
                ingressActive=false;if(disposeRequested)DisposeCore();
            }
        }
    }
}
