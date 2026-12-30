using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WinNotch.Integration;

// Dormant receiver core, intentionally unaware of HTTP, discovery, UI, clipboard or File Shelf.
// Only the future adapter may construct transport facts from the *actual* TLS connection, never
// from self-declared JSON/headers. Local approval must present the exact immutable offer to a user.
internal sealed class PhoneReceiveStage
{
    internal const int MaximumFiles=16;
    internal const long MaximumFileBytes=64L*1024*1024, MaximumSessionBytes=128L*1024*1024;
    internal static readonly TimeSpan OfferLifetime=TimeSpan.FromMinutes(2), SessionLifetime=TimeSpan.FromMinutes(10);
    const int BufferSize=64*1024;
    internal enum Code { Disabled, Invalid, Busy, Forbidden, Expired, Length, Checksum, Cancelled, Storage, NotReady }
    internal sealed class Refusal(Code code):Exception("Phone receive: "+code) { internal Code Reason=>code; }

    internal sealed record Metadata(string Id,string Name,long Size,string MediaType,string? Sha256=null);
    internal sealed class Offer
    {
        internal Offer(string alias, IReadOnlyList<Metadata> files) { Alias=alias; Files=files; }
        internal string Alias {get;}
        internal IReadOnlyList<Metadata> Files {get;}
    }
    internal sealed class Admission
    {
        internal Admission(string sessionId, IReadOnlyDictionary<string,string> tokens) { SessionId=sessionId; Tokens=tokens; }
        internal string SessionId {get;}
        internal IReadOnlyDictionary<string,string> Tokens {get;}
    }
    internal sealed record Received(Metadata File,string Sha256);
    enum FileState { Pending, Writing, Ready, Failed, Exported }
    sealed class Entry(Metadata file,string token,string stem)
    {
        internal readonly Metadata File=file;
        internal readonly string Stem=stem;
        internal string? Token=token, Digest;
        internal FileState State;
        internal bool OwnPartial,OwnReady;
    }
    sealed class Session(Admission admission,string peer,string directory,Dictionary<string,Entry> files,long started)
    {
        internal readonly Admission Admission=admission;
        internal readonly string Peer=peer, Directory=directory;
        internal readonly Dictionary<string,Entry> Files=files;
        internal readonly long Started=started;
        internal readonly CancellationTokenSource Stop=new();
        internal bool Closed,PreserveReady;
        internal Task? StopSignal;
        internal int Active;
    }

    readonly object gate=new();
    readonly string root;
    readonly TimeProvider time;
    readonly bool preserveAccepted;
    bool enabled;
    Offer? offer;
    string? offerPeer;
    long offerStarted;
    Session? session;

    internal PhoneReceiveStage(string trustedPrivateRoot,TimeProvider? timeProvider=null,bool preserveAccepted=false)
    {
        // Root is not supplied by a peer. It must already be a locally owned private directory.
        if(!Path.IsPathFullyQualified(trustedPrivateRoot))throw new ArgumentException("Absolute staging root required.");
        root=Path.GetFullPath(trustedPrivateRoot);
        if(root.StartsWith(@"\\",StringComparison.Ordinal)||root.Length<4||root[1]!=':')
            throw new ArgumentException("Local staging directory required.");
        time=timeProvider??TimeProvider.System;
        this.preserveAccepted=preserveAccepted;
    }

    internal void SetEnabledLocally(bool value)
    {
        lock(gate)
        {
            enabled=value;
            if(!value)
            {
                ClearOffer();
                if(session!=null)Close(session);
            }
            SweepLocked();
        }
    }

    // Adapter must enforce JSON/token/request limits BEFORE calling this method. No peer-controlled
    // path is ever passed to the filesystem, including for names, file IDs, previews or MIME values.
    internal Offer PrepareFromPeer(bool tls,IPAddress remote,string alias,IEnumerable<Metadata> files)
    {
        lock(gate)
        {
            SweepLocked();
            if(!enabled)throw new Refusal(Code.Disabled);
            if(offer!=null||session!=null)throw new Refusal(Code.Busy);
            string peer=Peer(tls,remote);
            if(!SafeDisplay(alias,80))throw new Refusal(Code.Invalid);
            if(files==null)throw new Refusal(Code.Invalid);
            var result=new List<Metadata>();
            var ids=new HashSet<string>(StringComparer.Ordinal);
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            foreach(var file in files)
            {
                if(result.Count>=MaximumFiles||file==null||!ValidId(file.Id)||!ValidName(file.Name)||
                   file.Size<0||file.Size>MaximumFileBytes||!ValidMime(file.MediaType)||
                   (file.Sha256!=null&&!HexDigest(file.Sha256))||!ids.Add(file.Id)||!names.Add(file.Name)||
                   total>MaximumSessionBytes-file.Size)
                    throw new Refusal(Code.Invalid);
                total+=file.Size;
                result.Add(file with {Sha256=file.Sha256?.ToUpperInvariant()});
            }
            if(result.Count==0)throw new Refusal(Code.Invalid);
            offerPeer=peer;
            offerStarted=time.GetTimestamp();
            return offer=new Offer(alias,Array.AsReadOnly(result.ToArray()));
        }
    }

    internal void RejectLocally(Offer expected)
    {
        lock(gate)
        {
            SweepLocked();
            if(!ReferenceEquals(offer,expected)||offer==null)throw new Refusal(Code.Forbidden);
            ClearOffer();
        }
    }

    // Only call after a trusted local user confirms the shown offer and selected file metadata.
    // No implicit "accept all", empty selection or reuse of an old confirmation.
    internal Admission ApproveLocally(Offer expected,IEnumerable<string> selectedIds)
    {
        lock(gate)
        {
            SweepLocked();
            if(!enabled)throw new Refusal(Code.Disabled);
            if(offer==null||!ReferenceEquals(offer,expected)||session!=null||selectedIds==null)
                throw new Refusal(Code.Forbidden);
            var selected=new HashSet<string>(StringComparer.Ordinal);
            foreach(string id in selectedIds)
                if(selected.Count>=MaximumFiles||!ValidId(id)||!selected.Add(id)||!offer.Files.Any(f=>f.Id==id))
                    throw new Refusal(Code.Invalid);
            if(selected.Count==0)throw new Refusal(Code.Invalid);
            var entries=offer.Files.Where(x=>selected.Contains(x.Id))
                .ToDictionary(x=>x.Id,x=>new Entry(x,Opaque(),Opaque()),StringComparer.Ordinal);
            var admission=new Admission(Opaque(),new ReadOnlyDictionary<string,string>(
                entries.ToDictionary(x=>x.Key,x=>x.Value.Token!,StringComparer.Ordinal)));
            string directory=Path.Combine(root,"wnc-"+Opaque());
            try
            {
                SafeDirectory(root);
                if(Exists(directory))throw new IOException();
                Directory.CreateDirectory(directory);
                SafeDirectory(directory);
            }
            catch(Exception e) when(StorageError(e)){ClearOffer();throw new Refusal(Code.Storage);}
            session=new Session(admission,offerPeer!,directory,entries,time.GetTimestamp());
            ClearOffer();
            return admission;
        }
    }

    // LocalSend v2 upload accepts parallel POSTs; each admitted token is single-use even on IO
    // or checksum failure. Parallelism is bounded by the fixed admission file limit.
    internal async Task<Received> ReceiveAsync(bool tls,IPAddress remote,string sessionId,string fileId,string token,
        Stream input,CancellationToken cancel=default)
    {
        if(input==null||!input.CanRead)throw new Refusal(Code.Invalid);
        Session owner;
        Entry entry;
        lock(gate)
        {
            SweepLocked();
            owner=Authorize(tls,remote,sessionId);
            if(owner.Active>=MaximumFiles)throw new Refusal(Code.Busy);
            if(!ValidId(fileId)||!owner.Files.TryGetValue(fileId,out entry!)||
               entry.State!=FileState.Pending||!TokenEquals(entry.Token,token))
                throw new Refusal(Code.Forbidden);
            entry.Token=null;
            entry.State=FileState.Writing;
            owner.Active++;
        }
        string partial=FilePath(owner,entry,".partial"),ready=FilePath(owner,entry,".ready");
        bool created=false,committed=false;
        try
        {
            using var timeout=new CancellationTokenSource(Remaining(owner));
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token,owner.Stop.Token,cancel);
            CancellationToken ct=stop.Token;
            ct.ThrowIfCancellationRequested();
            SafeDirectory(owner.Directory);
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long left=entry.File.Size;
            byte[] buffer=new byte[BufferSize];
            // CreateNew avoids overwriting even in a pre-existing, privately owned staging area.
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                       BufferSize,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                created=true;
                entry.OwnPartial=true;
                while(true)
                {
                    ct.ThrowIfCancellationRequested();
                    if(Remaining(owner)<=TimeSpan.Zero)throw new Refusal(Code.Expired);
                    int limit=(int)Math.Min(buffer.Length,left+1);
                    int read=await input.ReadAsync(buffer.AsMemory(0,limit),ct).ConfigureAwait(false);
                    if(read==0)break;
                    if(read<0||read>limit||read>left)throw new Refusal(Code.Length);
                    digest.AppendData(buffer,0,read);
                    await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false);
                    left-=read;
                }
                if(left!=0)throw new Refusal(Code.Length);
                ct.ThrowIfCancellationRequested();
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(true);
            }
            string actual=Convert.ToHexString(digest.GetHashAndReset());
            if(entry.File.Sha256!=null&&!TokenEquals(entry.File.Sha256,actual))throw new Refusal(Code.Checksum);
            lock(gate)
            {
                ct.ThrowIfCancellationRequested();
                if(Remaining(owner)<=TimeSpan.Zero)throw new Refusal(Code.Expired);
                if(owner.Closed||!enabled||!ReferenceEquals(session,owner))throw new Refusal(Code.Cancelled);
                SafeDirectory(owner.Directory);
                SafeFile(partial);
                File.Move(partial,ready,overwrite:false);
                committed=true;
                entry.OwnPartial=false;
                entry.OwnReady=true;
                entry.Digest=actual;
                entry.State=FileState.Ready;
                return new Received(entry.File,actual);
            }
        }
        catch(OperationCanceledException)
        {
            throw new Refusal(Remaining(owner)<=TimeSpan.Zero?Code.Expired:Code.Cancelled);
        }
        catch(Exception e) when(StorageError(e)){throw new Refusal(Code.Storage);}
        finally
        {
            lock(gate)
            {
                if(!committed)
                {
                    entry.State=FileState.Failed;
                    if(created)
                    {
                        if(TryDeleteFile(owner,partial))entry.OwnPartial=false;
                        else Close(owner);
                    }
                }
                owner.Active--;
                SweepLocked();
            }
        }
    }

    internal void CancelFromPeer(bool tls,IPAddress remote,string sessionId)
    {
        lock(gate)
        {
            SweepLocked();
            var owner=Authorize(tls,remote,sessionId);
            // Peer cancel applies to an unfinished transfer, never a completed local result.
            if(owner.Files.Values.Any(x=>x.State is FileState.Pending or FileState.Writing))Close(owner);
            SweepLocked();
        }
    }

    // Ready results are metadata, not file paths. No automatic shell, destination, history,
    // timestamp, preview execution, clipboard or copy is performed by receiving content.
    internal IReadOnlyList<Received> ReadyLocally(Admission expected)
    {
        lock(gate)
        {
            SweepLocked();
            var owner=Local(expected);
            return Array.AsReadOnly(owner.Files.Values.Where(x=>x.State==FileState.Ready)
                .Select(x=>new Received(x.File,x.Digest!)).ToArray());
        }
    }

    // A caller may explicitly choose an output stream. It owns any destination choice and
    // atomicity there. We never accept a peer filename as an output path.
    internal async Task CopyReadyLocallyAsync(Admission expected,string fileId,Stream destination,CancellationToken cancel=default)
    {
        if(destination==null||!destination.CanWrite)throw new Refusal(Code.Invalid);
        Session owner;
        Entry entry;
        FileStream input;
        bool retained;
        lock(gate)
        {
            SweepLocked();
            owner=Local(expected);
            retained=owner.PreserveReady;
            if(owner.Active>=MaximumFiles)throw new Refusal(Code.Busy);
            if(!ValidId(fileId)||!owner.Files.TryGetValue(fileId,out entry!)||entry.State!=FileState.Ready)
                throw new Refusal(Code.NotReady);
            try
            {
                SafeDirectory(owner.Directory);
                string path=FilePath(owner,entry,".ready");
                SafeFile(path);
                input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,BufferSize,
                    FileOptions.Asynchronous|FileOptions.SequentialScan);
                if(input.Length!=entry.File.Size){input.Dispose();throw new Refusal(Code.Storage);}
            }
            catch(Exception e) when(StorageError(e)){throw new Refusal(Code.Storage);}
            owner.Active++;
        }
        try
        {
            using(input)
            using(var timeout=new CancellationTokenSource(retained?TimeSpan.FromMinutes(2):Remaining(owner)))
            using(var stop=retained?CancellationTokenSource.CreateLinkedTokenSource(timeout.Token,cancel):
                CancellationTokenSource.CreateLinkedTokenSource(timeout.Token,owner.Stop.Token,cancel))
            {
                var ct=stop.Token;
                // Detect local stage corruption before writing anything to the selected destination.
                string hash=Convert.ToHexString(await SHA256.HashDataAsync(input,ct).ConfigureAwait(false));
                if(!TokenEquals(entry.Digest,hash))throw new Refusal(Code.Checksum);
                if(!retained&&Remaining(owner)<=TimeSpan.Zero)throw new Refusal(Code.Expired);
                input.Position=0;
                byte[] buffer=new byte[BufferSize];
                long left=entry.File.Size;
                while(left>0)
                {
                    ct.ThrowIfCancellationRequested();
                    if(!retained&&Remaining(owner)<=TimeSpan.Zero)throw new Refusal(Code.Expired);
                    int count=(int)Math.Min(left,buffer.Length);
                    int read=await input.ReadAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
                    if(read<=0||read>count)throw new Refusal(Code.Storage);
                    await destination.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false);
                    left-=read;
                }
                ct.ThrowIfCancellationRequested();
                if(!retained&&Remaining(owner)<=TimeSpan.Zero)throw new Refusal(Code.Expired);
            }
        }
        catch(OperationCanceledException){throw new Refusal(!retained&&Remaining(owner)<=TimeSpan.Zero?Code.Expired:Code.Cancelled);}
        catch(Exception e) when(StorageError(e)){throw new Refusal(Code.Storage);}
        finally{lock(gate){owner.Active--;SweepLocked();}}
    }

    internal void DiscardLocally(Admission expected)
    {
        lock(gate)
        {
            if(session==null||!ReferenceEquals(session.Admission,expected))throw new Refusal(Code.Forbidden);
            Close(session);
            session.PreserveReady=false; // only an explicit local discard can remove retained bytes
            SweepLocked();
        }
    }

    // After an explicit, independently verified no-overwrite export, remove only that exact ready file.
    internal void AcknowledgeSavedLocally(Admission expected,string fileId)
    {
        lock(gate)
        {
            SweepLocked();
            var owner=Local(expected);
            if(owner.Active!=0)throw new Refusal(Code.Busy);
            if(!owner.Files.TryGetValue(fileId,out var entry)||entry.State!=FileState.Ready||!entry.OwnReady)
                throw new Refusal(Code.NotReady);
            if(!TryDeleteFile(owner,FilePath(owner,entry,".ready")))throw new Refusal(Code.Storage);
            entry.OwnReady=false;entry.State=FileState.Exported;
            if(!owner.Files.Values.Any(x=>x.State is FileState.Pending or FileState.Writing or FileState.Ready))Close(owner);
            SweepLocked();
        }
    }

    // Future owning service must call this periodically and upon shutdown. The dormant core
    // owns no background timer/listener. A failed cleanup blocks the next admission.
    internal void SweepLocally(){lock(gate)SweepLocked();}

    void ClearOffer(){offer=null;offerPeer=null;}
    Session Local(Admission expected)=>session is { } owner&&(!owner.Closed||owner.PreserveReady)&&ReferenceEquals(owner.Admission,expected)
        ?owner:throw new Refusal(Code.Forbidden);
    Session Authorize(bool tls,IPAddress remote,string sessionId)
    {
        if(!enabled)throw new Refusal(Code.Disabled);
        string peer=Peer(tls,remote);
        if(session is not {Closed:false} active||active.Peer!=peer||!TokenEquals(active.Admission.SessionId,sessionId))
            throw new Refusal(Code.Forbidden);
        return active;
    }
    TimeSpan Remaining(Session value)
    {
        TimeSpan left=SessionLifetime-time.GetElapsedTime(value.Started);
        return left>TimeSpan.Zero?left:TimeSpan.Zero;
    }
    void Close(Session value)
    {
        if(value.Closed)return;
        value.Closed=true;
        value.PreserveReady=preserveAccepted&&value.Files.Values.Any(x=>x.State==FileState.Ready&&x.OwnReady);
        foreach(var entry in value.Files.Values)entry.Token=null;
        // Mark cancellation immediately, dispatch arbitrary stream callbacks outside this lock.
        value.StopSignal=value.Stop.CancelAsync();
    }
    void SweepLocked()
    {
        if(offer!=null&&time.GetElapsedTime(offerStarted)>=OfferLifetime)ClearOffer();
        if(session is not {} owner)return;
        if(Remaining(owner)<=TimeSpan.Zero||!enabled)Close(owner);
        if(!owner.Closed||owner.Active!=0)return;
        try
        {
            SafeDirectory(owner.Directory);
            foreach(var entry in owner.Files.Values)
            {
                if(entry.OwnPartial)
                {
                    if(!TryDeleteFile(owner,FilePath(owner,entry,".partial")))return;
                    entry.OwnPartial=false;
                }
                if(entry.OwnReady&&!owner.PreserveReady)
                {
                    if(!TryDeleteFile(owner,FilePath(owner,entry,".ready")))return;
                    entry.OwnReady=false;
                }
            }
            if(owner.PreserveReady&&owner.Files.Values.Any(x=>x.OwnReady))return; // preserve accepted payload on stop/death
            Directory.Delete(owner.Directory,recursive:false); // never deletes unknown content
            session=null;
            _=owner.StopSignal!.ContinueWith(done=>
            {
                _=done.Exception; // Observe a faulty cooperative stream cancellation callback.
                owner.Stop.Dispose();
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        catch(Exception e) when(StorageError(e)){} // fail closed; retry via SweepLocally; no path traversal
    }
    static string FilePath(Session owner,Entry entry,string suffix)=>Path.Combine(owner.Directory,entry.Stem+suffix);
    static bool TryDeleteFile(Session owner,string path)
    {
        try
        {
            SafeDirectory(owner.Directory);
            if(!Exists(path))return true;
            SafeFile(path);
            File.Delete(path);
            return true;
        }
        catch(Exception e) when(StorageError(e)){return false;}
    }
    static bool StorageError(Exception e)=>e is IOException or UnauthorizedAccessException or System.Security.SecurityException
        or ObjectDisposedException or NotSupportedException;
    static bool Exists(string path)
    {
        try{_ = File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    static void SafeDirectory(string path)
    {
        // Reject reparse points (including ancestor junctions) and non-directories. A private
        // directory is required; this is not a security boundary against a hostile same-user process.
        for(DirectoryInfo? info=new(path);info!=null;info=info.Parent)
        {
            var a=File.GetAttributes(info.FullName);
            if((a&FileAttributes.Directory)==0||(a&FileAttributes.ReparsePoint)!=0)throw new IOException();
        }
    }
    static void SafeFile(string path)
    {
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new IOException();
    }
    static string Peer(bool tls,IPAddress remote)
    {
        if(!tls||remote==null)throw new Refusal(Code.Forbidden);
        if(remote.IsIPv4MappedToIPv6)remote=remote.MapToIPv4();
        if(remote.Equals(IPAddress.Any)||remote.Equals(IPAddress.IPv6Any)||remote.Equals(IPAddress.Broadcast)||
           remote.IsIPv6Multicast||(remote.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&
           remote.GetAddressBytes()[0]>=224))throw new Refusal(Code.Invalid);
        return remote.ToString();
    }
    static string Opaque()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    static bool HexDigest(string s)=>s.Length==64&&s.All(Uri.IsHexDigit);
    static bool TokenEquals(string? a,string? b)=>a!=null&&b!=null&&a.Length==64&&b.Length==64&&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a),Encoding.UTF8.GetBytes(b));
    static bool ValidId(string? s)=>s is {Length:>0 and <=128}&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.');
    static bool SafeDisplay(string? s,int max)=>s!=null&&s.Length>=1&&s.Length<=max&&s.Trim()==s&&
        s.All(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&char.GetUnicodeCategory(c) is not
            (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
    static bool ValidMime(string? s)=>s is {Length:>2 and <=100}&&s.Count(c=>c=='/')==1&&s[0]!='/'&&s[^1]!='/'&&
        s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '+' or '-' or '.' or '_');
    static bool ValidName(string? name)
    {
        if(!SafeDisplay(name,180)||name is "." or ".."||name!.EndsWith('.')||
           name.Any(c=>c is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*')||
           name.Any(char.IsSurrogate)||!name.IsNormalized(NormalizationForm.FormC))return false;
        string stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
              "0123456789¹²³".Contains(stem[3]));
    }
}
