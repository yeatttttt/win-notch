using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WinNotch.Integration.Connect;

// Dormant local authorization manifest. No filesystem reads, sockets, discovery,
// persistence, cleanup or handle acquisition. Only a future trusted OS adapter
// may produce Facts after validating the exact owned root and full traversal,
// opening a regular single-link local file on that volume, and hashing that
// very handle while writes/deletes are excluded. Never accept peer facts.
internal static class DeferredFileManifest
{
    internal enum StageKind { Shelf, ProtectedCache }
    internal readonly record struct FileIdentity(ulong VolumeSerial, ulong FileIdLow, ulong FileIdHigh)
    {
        internal bool Known => VolumeSerial!=0&&(FileIdLow!=0||FileIdHigh!=0);
    }
    internal sealed record Facts(Guid BatchId, StageKind Kind, string Root, string Path,
        bool LocalVolume, bool OwnedExactBatch, bool NoReparseTraversal, bool RegularFile,
        bool StableReadHandle, uint LinkCount, FileIdentity RootIdentity, FileIdentity Identity, long Bytes, string Sha256);
    internal sealed record Entry(string Path, FileIdentity Identity, PhoneSendProtocol.FileMetadata File);
    internal sealed class Manifest
    {
        internal Guid BatchId {get;}
        internal StageKind Kind {get;}
        internal string Root {get;}
        internal FileIdentity RootIdentity {get;}
        internal IReadOnlyList<Entry> Entries {get;}
        internal IReadOnlyList<PhoneSendProtocol.FileMetadata> WireFiles {get;}
        internal string Digest {get;}
        internal long Bytes {get;}
        private Manifest(Guid batch, StageKind kind, string root, FileIdentity rootIdentity, Entry[] entries, long bytes)
        {
            BatchId=batch;Kind=kind;Root=root;RootIdentity=rootIdentity;Entries=Array.AsReadOnly(entries.ToArray());
            WireFiles=Array.AsReadOnly(entries.Select(e=>e.File).ToArray());
            Bytes=bytes;Digest=CanonicalDigest(batch,kind,root,rootIdentity,entries);
        }
        // Match only the fresh claim about the held handle; this is not a read
        // permit or queue approval. Adapter must keep that same handle until
        // the actual send completes. Opening a path after this check is unsafe.
        internal bool MatchesFreshFacts(int ordinal,Facts? fresh)
        {
            if(ordinal<0||ordinal>=Entries.Count)return false;
            var item=Entries[ordinal];
            return ValidFacts(BatchId,Kind,Root,item.Path,fresh)&&fresh!.RootIdentity==RootIdentity&&fresh.Identity==item.Identity&&
                fresh.Bytes==item.File.Bytes&&string.Equals(fresh.Sha256,item.File.Sha256,StringComparison.OrdinalIgnoreCase);
        }
        internal static Manifest CreateValidated(Guid batch,StageKind kind,string root,IReadOnlyList<string> paths,Func<string,Facts?> inspect)
        {
            if(batch==Guid.Empty||kind is not(StageKind.Shelf or StageKind.ProtectedCache)||!CanonicalLocal(root)||
               paths==null||paths.Count is <1 or >PhoneSendProtocol.MaximumFiles||inspect==null)
                throw Invalid();
            var selected=new List<string>();var distinct=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var path in paths)
            {
                if(selected.Count>=PhoneSendProtocol.MaximumFiles||!DirectChild(root,path)||!distinct.Add(path))throw Invalid();
                selected.Add(path);
            }
            if(selected.Count!=paths.Count)throw Invalid();
            // Reject malformed namespace before invoking even the hypothetical fact adapter.
            var entries=new List<Entry>();var identities=new HashSet<FileIdentity>();long total=0;FileIdentity rootIdentity=default;
            foreach(string path in selected)
            {
                var facts=inspect(path);
                if(!ValidFacts(batch,kind,root,path,facts)||!identities.Add(facts!.Identity)||
                   facts.Bytes>PhoneSendProtocol.MaximumTotalBytes-total)throw Invalid();
                if(entries.Count==0)rootIdentity=facts.RootIdentity;
                else if(rootIdentity!=facts.RootIdentity)throw Invalid();
                string name=Path.GetFileName(path);
                var file=new PhoneSendProtocol.FileMetadata($"{batch:N}-{entries.Count:D2}",name,facts.Bytes,"application/octet-stream",facts.Sha256.ToUpperInvariant());
                if(!PhoneSendProtocol.ValidFileMetadata(file))throw Invalid();
                entries.Add(new(path,facts.Identity,file));total+=facts.Bytes;
            }
            return new(batch,kind,root,rootIdentity,entries.ToArray(),total);
        }
    }
    static readonly UTF8Encoding StrictUtf8=new(false,true);
    static readonly string ZeroDigest=new('0',64);
    internal static Manifest Create(Guid batch,StageKind kind,string root,IReadOnlyList<string> paths,Func<string,Facts?> inspect)=>
        Manifest.CreateValidated(batch,kind,root,paths,inspect);
    static InvalidDataException Invalid()=>new("Invalid local deferred stage reference or manifest");
    static bool ValidFacts(Guid batch,StageKind kind,string root,string path,Facts? facts)=>
        facts!=null&&facts.BatchId==batch&&facts.Kind==kind&&
        string.Equals(facts.Root,root,StringComparison.Ordinal)&&string.Equals(facts.Path,path,StringComparison.Ordinal)&&
        facts.LocalVolume&&facts.OwnedExactBatch&&facts.NoReparseTraversal&&facts.RegularFile&&facts.StableReadHandle&&
        facts.LinkCount==1&&facts.RootIdentity.Known&&facts.Identity.Known&&facts.RootIdentity!=facts.Identity&&facts.RootIdentity.VolumeSerial==facts.Identity.VolumeSerial&&facts.Bytes>=0&&facts.Bytes<=PhoneSendProtocol.MaximumFileBytes&&
        facts.Sha256 is {Length:64}&&facts.Sha256.All(Uri.IsHexDigit);
    static bool DirectChild(string root,string? path)=>CanonicalLocal(path)&&
        string.Equals(System.IO.Path.GetDirectoryName(path),root,StringComparison.Ordinal);
    static bool CanonicalLocal(string? value)
    {
        // This is a conservative Windows *lexical* guard only. Drive-letter
        // paths can still resolve to remote/reparse locations: real handle
        // traversal and local-volume facts above remain independently required.
        if(value is not{Length:>3 and <=1024}||!char.IsAsciiLetter(value[0])||value[1]!=':'||value[2]!='\\'||
           value.IndexOf(':',2)>=0||value.Contains('/')||value.EndsWith('\\'))return false;
        try
        {
            if(StrictUtf8.GetByteCount(value)>4096||!string.Equals(Path.GetFullPath(value),value,StringComparison.Ordinal))return false;
            foreach(var segment in value[3..].Split('\\'))
                if(!PhoneSendProtocol.ValidFileMetadata(new("stage",segment,0,"application/octet-stream",ZeroDigest)))return false;
            return true;
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){return false;}
    }
    static string CanonicalDigest(Guid batch,StageKind kind,string root,FileIdentity rootIdentity,IEnumerable<Entry> entries)
    {
        // Versioned length-prefixed binary encoding; binds order, path and
        // handle identity as well as all wire metadata. Raw local refs never
        // appear in WireFiles or in the queue's SHA256 digest value.
        using var buffer=new MemoryStream();
        using(var writer=new BinaryWriter(buffer,StrictUtf8,leaveOpen:true))
        {
            writer.Write("WinNotch.DeferredFileManifest/1");writer.Write(batch.ToByteArray());writer.Write((int)kind);writer.Write(root);writer.Write(rootIdentity.VolumeSerial);writer.Write(rootIdentity.FileIdLow);writer.Write(rootIdentity.FileIdHigh);
            var array=entries.ToArray();writer.Write(array.Length);
            foreach(var e in array)
            {
                writer.Write(e.Path);writer.Write(e.Identity.VolumeSerial);writer.Write(e.Identity.FileIdLow);writer.Write(e.Identity.FileIdHigh);
                writer.Write(e.File.Id);writer.Write(e.File.Name);writer.Write(e.File.Bytes);writer.Write(e.File.MediaType);writer.Write(e.File.Sha256);
            }
        }
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }
}
