using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using M=WinNotch.Integration.Connect.DeferredFileManifest;
using W=WinNotch.Integration.Connect.PhoneSendProtocol;

namespace WinNotch.Integration.Connect;

internal sealed partial class OwnedCacheRootLease
{
    // Lexical only: no file data read until the explicit local-copy action.
    // The full Windows path is kept only in the pending selection owner.
    internal static string[]? FreezeSelectedPaths(IReadOnlyList<string>? paths)
    {
        if(paths==null||paths.Count is <1 or >W.MaximumFiles)return null;
        var frozen=paths.ToArray();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach(var path in frozen)
            {
                if(path is not {Length:>3 and <=1024}||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
                   path.IndexOf(':',2)>=0||path.Contains('/')||Path.GetFullPath(path)!=path||path.EndsWith('\\'))return null;
                foreach(string part in path[3..].Split('\\'))
                    if(!W.ValidFileMetadata(new("selected",part,0,"application/octet-stream",new string('0',64))))return null;
                if(!names.Add(Path.GetFileName(path)))return null; // no overwrite or same-name ambiguity
            }
            return frozen;
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){return null;}
    }

    // Ordinary selected input is not a cache manifest and must not pretend to
    // have a protected source ACL. Own exact read handles and held no-delete
    // ancestor identities, without listing/reading any unselected siblings.
    // Drop captures metadata only and closes all source handles. Prepare
    // reopens with NO_RECALL and proves the *whole* snapshot before any payload
    // read. Offline/cloud/reparse attributes are refused before AND after open.
    // Generated local files cannot prove a real cloud provider honors NO_RECALL;
    // production must stay disabled until that no-hydration boundary is proved.
    internal sealed class SelectedSource : IDisposable
    {
        readonly Dictionary<string,(SafeFileHandle Handle,M.FileIdentity Id)> ancestors=new(StringComparer.OrdinalIgnoreCase);
        readonly List<FileStream> files=new();
        readonly List<M.Entry> entries=new();
        SelectionSnapshot? admitted;
        const uint NoRecall=0x00100000,NoReparse=0x00200000,BackupSemantics=0x02000000;
        const uint UnsupportedStorage=(uint)(FileAttributes.ReparsePoint|FileAttributes.Offline)|
            0x40000u|0x80000u|0x100000u|0x400000u; // recall-on-open, pinned, unpinned, recall-on-data
        internal static bool SupportedRegularAttributes(uint attrs)=>attrs!=uint.MaxValue&&
            (attrs&(UnsupportedStorage|(uint)FileAttributes.Directory))==0;
        [StructLayout(LayoutKind.Sequential)] struct Basic
        {internal long Created,Accessed,Written,Changed;internal uint Attributes;}
        [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true,ExactSpelling=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileBasicInformation(SafeFileHandle h,int kind,out Basic basic,uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern uint GetFileAttributesW(string path);
        internal sealed record Metadata(string Path,M.FileIdentity Id,long Bytes,long Created,long Written,long Changed,uint Attributes);
        internal sealed class SelectionSnapshot
        {
            internal IReadOnlyList<Metadata> Files {get;}
            internal IReadOnlyDictionary<string,M.FileIdentity> Ancestors {get;}
            internal long Bytes {get;}
            SelectionSnapshot(IEnumerable<Metadata> files,Dictionary<string,M.FileIdentity> ancestors,long bytes)
            {
                Files=Array.AsReadOnly(files.ToArray());
                Ancestors=new System.Collections.ObjectModel.ReadOnlyDictionary<string,M.FileIdentity>(ancestors);
                Bytes=bytes;
            }
            // No content handle or FileStream, no directory enumeration.
            internal static SelectionSnapshot Capture(string[] authorized)
            {
                var paths=FreezeSelectedPaths(authorized)??throw new InvalidDataException("selected source path policy");
                using var scope=new SelectedSource();
                var observed=new List<Metadata>();var ids=new HashSet<M.FileIdentity>();long bytes=0;
                foreach(string path in paths)
                {
                    scope.HoldAncestors(path);
                    var item=scope.ReadMetadata(path);
                    Check(item.Bytes<=W.MaximumFileBytes&&item.Bytes<=W.MaximumTotalBytes-bytes&&ids.Add(item.Id),
                        "selected source drop bounds/duplicate identity");
                    bytes+=item.Bytes;observed.Add(item);
                }
                // Validate full metadata/ancestry once more before releasing the
                // temporary holds. A subsequent change must fail Prepare.
                scope.VerifyAncestors();
                foreach(var item in observed)
                    Check(scope.ReadMetadata(item.Path)==item,"selected source changed during metadata snapshot");
                return new(observed,scope.ancestors.ToDictionary(a=>a.Key,a=>a.Value.Id,StringComparer.OrdinalIgnoreCase),bytes);
            }
        }
        internal sealed class SelectionChanged : IOException
        {internal SelectionChanged():base("selected file identity or metadata changed; review again"){}}
        bool disposed;
        internal IReadOnlyList<FileStream> Files=>files;
        internal IReadOnlyList<M.Entry> Entries=>entries;
        SelectedSource(){}
        static M.FileIdentity DirectoryId(SafeFileHandle h,string path)
        {
            Check(!h.IsClosed&&!h.IsInvalid&&GetFileInformationByHandleEx(h,9,out Attributes attrs,(uint)Marshal.SizeOf<Attributes>())&&
                (attrs.Value&((uint)FileAttributes.Directory|UnsupportedStorage))==(uint)FileAttributes.Directory,
                "selected source ancestor reparse/type refusal");
            Check(GetFileInformationByHandleEx(h,18,out NativeId id,(uint)Marshal.SizeOf<NativeId>())&&id.Volume!=0&&(id.Low!=0||id.High!=0),
                "selected source ancestor identity");
            var final=new StringBuilder(2048);uint length=GetFinalPathNameByHandleW(h,final,(uint)final.Capacity,0);
            Check(length>0&&length<final.Capacity&&string.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase),
                "selected source ancestor actual path mismatch");
            return new(id.Volume,id.Low,id.High);
        }
        void HoldAncestors(string path)
        {
            var volume=Path.GetPathRoot(path);
            Check(volume!=null&&new DriveInfo(volume).DriveType==DriveType.Fixed,"selected local fixed volume required");
            var chain=new Stack<string>();
            for(string? p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
            foreach(string p in chain)
            {
                if(ancestors.ContainsKey(p))continue;
                // Participate in share arbitration; allow ordinary modifications
                // inside unrelated ancestors, but not rename/delete this object.
                uint attrs=GetFileAttributesW(p);
                Check(attrs!=uint.MaxValue&&(attrs&((uint)FileAttributes.Directory|UnsupportedStorage))==(uint)FileAttributes.Directory,
                    "selected source ancestor unsupported before open");
                var handle=CreateFileW(p,0x81,3,IntPtr.Zero,3,BackupSemantics|NoReparse|NoRecall,IntPtr.Zero);
                try{ancestors.Add(p,(handle,DirectoryId(handle,p)));}
                catch{handle.Dispose();throw;}
            }
        }
        static Metadata MetadataOnHandle(SafeFileHandle handle,string path)
        {
            Check(!handle.IsInvalid&&!handle.IsClosed&&GetFileInformationByHandleEx(handle,9,out Attributes attrs,(uint)Marshal.SizeOf<Attributes>())&&
                SupportedRegularAttributes(attrs.Value),"selected file offline/reparse/type refused after open");
            Check(GetFileBasicInformation(handle,0,out Basic basic,(uint)Marshal.SizeOf<Basic>())&&
                SupportedRegularAttributes(basic.Attributes),"selected file basic metadata unavailable");
            Check(GetFileInformationByHandleEx(handle,1,out FileStandard standard,(uint)Marshal.SizeOf<FileStandard>())&&
                standard.Directory==0&&standard.Deleted==0&&standard.Links==1&&standard.End>=0&&standard.End<=W.MaximumFileBytes,
                "selected file regular single-link/length refusal");
            var id=FileIdentity(handle,path,standard.End);
            return new(path,id,standard.End,basic.Created,basic.Written,basic.Changed,basic.Attributes);
        }
        void VerifyAncestors()
        {
            foreach(var ancestor in ancestors)
                Check(DirectoryId(ancestor.Value.Handle,ancestor.Key)==ancestor.Value.Id,"selected source ancestor replaced");
        }
        Metadata ReadMetadata(string path)
        {
            VerifyAncestors();
            // The path attribute query and READ_ATTRIBUTES handle are
            // metadata only. Refuse unsupported flags before any open.
            Check(SupportedRegularAttributes(GetFileAttributesW(path)),"selected file unsupported before metadata open");
            using var handle=CreateFileW(path,0x80,7,IntPtr.Zero,3,NoReparse|NoRecall,IntPtr.Zero);
            var result=MetadataOnHandle(handle,path);
            Check(result.Id.VolumeSerial==ancestors[Path.GetDirectoryName(path)!].Id.VolumeSerial,"selected source volume changed");
            return result;
        }
        void VerifySnapshot(SelectionSnapshot exact)
        {
            VerifyAncestors();
            Check(ancestors.Count==exact.Ancestors.Count&&ancestors.All(a=>exact.Ancestors.TryGetValue(a.Key,out var id)&&id==a.Value.Id),
                "selected source ancestors differ from drop");
            Check(files.Count==exact.Files.Count,"selected source read leases incomplete");
            for(int i=0;i<files.Count;i++)
                Check(MetadataOnHandle(files[i].SafeFileHandle,exact.Files[i].Path)==exact.Files[i],"selected source differs from drop");
        }
        static string HashSelected(FileStream file,long bytes,CancellationToken cancel)
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[64*1024];file.Position=0;long left=bytes;
            while(left>0)
            {
                cancel.ThrowIfCancellationRequested();
                int read=file.Read(buffer,0,(int)Math.Min(left,buffer.Length));
                Check(read>0&&read<=left,"selected file length changed");hash.AppendData(buffer,0,read);left-=read;
            }
            cancel.ThrowIfCancellationRequested();Check(file.ReadByte()==-1,"selected file grew");
            file.Position=0;return Convert.ToHexString(hash.GetHashAndReset());
        }
        internal static SelectedSource Open(SelectionSnapshot exact,CancellationToken cancel)
        {
            var source=new SelectedSource();
            try
            {
                // Capture all native ancestors, then all exact read handles.
                // Do not hash file one while file two is still unverified.
                try
                {
                    foreach(var item in exact.Files)
                    {
                        cancel.ThrowIfCancellationRequested();source.HoldAncestors(item.Path);
                    }
                    source.VerifyAncestors();
                    Check(source.ancestors.Count==exact.Ancestors.Count&&source.ancestors.All(a=>
                        exact.Ancestors.TryGetValue(a.Key,out var id)&&id==a.Value.Id),"selected source ancestors differ from drop");
                    foreach(var item in exact.Files)
                    {
                        cancel.ThrowIfCancellationRequested();
                        Check(source.ReadMetadata(item.Path)==item,"selected source changed since drop");
                        // Even after the metadata check, the path may be replaced
                        // before this open. NO_RECALL plus held-object reproof,
                        // *before* any payload read, is mandatory.
                        Check(SupportedRegularAttributes(GetFileAttributesW(item.Path)),"selected source unsupported before read open");
                        var handle=CreateFileW(item.Path,0x80000000,1,IntPtr.Zero,3,NoReparse|NoRecall,IntPtr.Zero);
                        FileStream stream;
                        try
                        {
                            Check(MetadataOnHandle(handle,item.Path)==item,"selected source changed at read open");
                            stream=new FileStream(handle,FileAccess.Read);
                        }
                        catch{handle.Dispose();throw;}
                        source.files.Add(stream);
                    }
                    source.VerifySnapshot(exact);
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException)
                {throw new SelectionChanged();}
                cancel.ThrowIfCancellationRequested();
                source.admitted=exact;
                for(int i=0;i<exact.Files.Count;i++)
                {
                    var item=exact.Files[i];var stream=source.files[i];
                    var hash=HashSelected(stream,item.Bytes,cancel);
                    Check(MetadataOnHandle(stream.SafeFileHandle,item.Path)==item,"selected source changed during payload read");
                    source.entries.Add(new(item.Path,item.Id,new($"selected-{i:D2}",Path.GetFileName(item.Path),item.Bytes,"application/octet-stream",hash)));
                }
                source.VerifySnapshot(exact);cancel.ThrowIfCancellationRequested();return source;
            }
            catch{source.Dispose();throw;}
        }
        internal void Verify(BatchLease batch)
        {
            Check(!disposed&&admitted!=null&&entries.Count==files.Count&&
                entries.Select(e=>e.File.Bytes).SequenceEqual(batch.Creation.Owner.FileBytes),"selected source reservation mismatch");
            VerifySnapshot(admitted!);
            for(int i=0;i<entries.Count;i++)
            {
                var e=entries[i];var stream=files[i];
                Check(e.Identity!=batch.Identity&&stream.CanRead&&!stream.CanWrite&&stream.CanSeek,"selected source handle refused");
            }
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            foreach(var f in files)f.Dispose();foreach(var a in ancestors.Values)a.Handle.Dispose();
        }
    }
}