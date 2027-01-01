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
    // Lexical only: no filesystem access until the explicit local-copy action.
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
    // Activation blockers: the current OLE drop freezes lexical paths only,
    // not their native IDs. Before real-file activation, capture an authorized
    // metadata-only selection identity at drop and require exact continuity
    // at Prepare; a replacement must require renewed review. Also, checking
    // offline/reparse/recall attributes after CreateFileW is NOT proof that the
    // open itself cannot recall an offline/cloud placeholder. Prove supported
    // no-recall open semantics and fail closed before any payload read.
    internal sealed class SelectedSource : IDisposable
    {
        readonly Dictionary<string,(SafeFileHandle Handle,M.FileIdentity Id)> ancestors=new(StringComparer.OrdinalIgnoreCase);
        readonly List<FileStream> files=new();
        readonly List<M.Entry> entries=new();
        bool disposed;
        internal IReadOnlyList<FileStream> Files=>files;
        internal IReadOnlyList<M.Entry> Entries=>entries;
        SelectedSource(){}
        static M.FileIdentity DirectoryId(SafeFileHandle h,string path)
        {
            Check(!h.IsClosed&&!h.IsInvalid&&GetFileInformationByHandleEx(h,9,out Attributes attrs,(uint)Marshal.SizeOf<Attributes>())&&
                (attrs.Value&((uint)FileAttributes.Directory|(uint)FileAttributes.ReparsePoint))==(uint)FileAttributes.Directory,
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
                var handle=CreateFileW(p,0x81,3,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
                try{ancestors.Add(p,(handle,DirectoryId(handle,p)));}
                catch{handle.Dispose();throw;}
            }
        }
        static void CheckOnlineRegular(SafeFileHandle handle)
        {
            const uint unavailable=(uint)(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline)|0x40000|0x400000;
            Check(GetFileInformationByHandleEx(handle,9,out Attributes attrs,(uint)Marshal.SizeOf<Attributes>())&&
                (attrs.Value&unavailable)==0,"selected file offline/reparse/type refusal");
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
        internal static SelectedSource Open(string[] authorized,CancellationToken cancel)
        {
            var paths=FreezeSelectedPaths(authorized)??throw new InvalidDataException("selected source path policy");
            var source=new SelectedSource();long total=0;var ids=new HashSet<M.FileIdentity>();
            try
            {
                for(int i=0;i<paths.Length;i++)
                {
                    cancel.ThrowIfCancellationRequested();string path=paths[i];source.HoldAncestors(path);
                    var handle=CreateFileW(path,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                    FileStream stream;
                    try{Check(!handle.IsInvalid,"selected file read lease refused");CheckOnlineRegular(handle);stream=new FileStream(handle,FileAccess.Read);}
                    catch{handle.Dispose();throw;}
                    source.files.Add(stream);
                    long bytes=stream.Length;Check(bytes>=0&&bytes<=W.MaximumFileBytes&&bytes<=W.MaximumTotalBytes-total,"selected file byte bound");
                    var id=FileIdentity(stream.SafeFileHandle,path,bytes);
                    var parent=source.ancestors[Path.GetDirectoryName(path)!].Id;
                    Check(id.VolumeSerial==parent.VolumeSerial&&ids.Add(id),"selected file identity collision/volume");
                    foreach(var ancestor in source.ancestors)
                        Check(DirectoryId(ancestor.Value.Handle,ancestor.Key)==ancestor.Value.Id,"selected source ancestor changed before payload read");
                    var hash=HashSelected(stream,bytes,cancel);
                    Check(FileIdentity(stream.SafeFileHandle,path,bytes)==id,"selected file identity changed");
                    source.entries.Add(new(path,id,new($"selected-{i:D2}",Path.GetFileName(path),bytes,"application/octet-stream",hash)));
                    total+=bytes;
                }
                cancel.ThrowIfCancellationRequested();return source;
            }
            catch{source.Dispose();throw;}
        }
        internal void Verify(BatchLease batch)
        {
            Check(!disposed&&entries.Count==files.Count&&
                entries.Select(e=>e.File.Bytes).SequenceEqual(batch.Creation.Owner.FileBytes),"selected source reservation mismatch");
            foreach(var ancestor in ancestors)
                Check(DirectoryId(ancestor.Value.Handle,ancestor.Key)==ancestor.Value.Id,"selected source ancestor replaced");
            for(int i=0;i<entries.Count;i++)
            {
                var e=entries[i];var stream=files[i];
                Check(e.Identity!=batch.Identity&&stream.CanRead&&!stream.CanWrite&&stream.CanSeek,"selected source handle refused");
                CheckOnlineRegular(stream.SafeFileHandle);
                Check(FileIdentity(stream.SafeFileHandle,e.Path,e.File.Bytes)==e.Identity,"selected source identity changed");
            }
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            foreach(var f in files)f.Dispose();foreach(var a in ancestors.Values)a.Handle.Dispose();
        }
    }
}