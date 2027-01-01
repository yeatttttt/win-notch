using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WinNotch.Integration.Connect;

// Pure outbound LocalSend v2.2 authorization/protocol state. No socket, file access,
// discovery, pin learning, TLS implementation or UI integration. The future owner must
// establish the actual selected route and TLS certificate before creating this scope,
// enforce that pin BEFORE HTTP request bytes, and hold the exact selected file handles.
internal sealed class PhoneSendProtocol
{
    internal const int MaximumFiles=16,MaximumResponseBytes=16*1024,MaximumMetadataBytes=64*1024;
    internal const long MaximumFileBytes=64L*1024*1024,MaximumTotalBytes=128L*1024*1024;
    internal static readonly TimeSpan MaximumLifetime=TimeSpan.FromMinutes(2);
    internal const string PreparePath="/api/localsend/v2/prepare-upload",UploadPath="/api/localsend/v2/upload",CancelPath="/api/localsend/v2/cancel";
    internal enum Phase { WaitingConsent,Approved,Preparing,Admitted,Uploading,Acknowledged,PartialAcknowledgement,NoTransfer,Rejected,PinRequired,Busy,RateLimited,Failed,Cancelled,Expired,PeerChanged }
    internal enum ItemState { Pending,NotSelected,Declined,Admitted,Uploading,Acknowledged,Failed,Cancelled,Uncertain }
    internal sealed record FileMetadata(string Id,string Name,long Bytes,string MediaType,string Sha256);
    // Alias is untrusted display text. Scope equality is not a trusted device assertion;
    // session + actual local/remote socket addresses + actual DER pin bind this one offer.
    internal sealed record PeerScope(string LeaseId,string InterfaceId,string LocalAddress,int PrefixLength,
        string RemoteAddress,int RemotePort,string RemoteFingerprint,string RemoteAlias,string SenderFingerprint,int SenderPort);
    internal sealed record ItemResult(FileMetadata File,ItemState State);
    internal sealed record Snapshot(Phase State,IReadOnlyList<ItemResult> Items);
    internal sealed class Offer
    {
        internal PeerScope Peer{get;}
        internal IReadOnlyList<FileMetadata> Files{get;}
        internal Offer(PeerScope peer,FileMetadata[] files){Peer=peer;Files=Array.AsReadOnly(files);}
    }
    // Reference-bound permits are consumed under this transfer's lock, never reusable in
    // another transfer. Request paths/tokens are private protocol data, not UI/log fields.
    internal sealed class Approval{internal Approval(){}}
    internal sealed class PreparePermit
    {
        internal PeerScope Peer{get;}
        internal string Json{get;}
        internal PreparePermit(PeerScope peer,string json){Peer=peer;Json=json;}
    }
    internal sealed class UploadPermit
    {
        internal PeerScope Peer{get;}
        internal FileMetadata File{get;}
        internal string PathAndQuery{get;}
        internal UploadPermit(PeerScope peer,FileMetadata file,string path){Peer=peer;File=file;PathAndQuery=path;}
    }
    internal sealed class CancelPermit
    {
        internal PeerScope Peer{get;}
        internal string PathAndQuery{get;}
        internal CancelPermit(PeerScope peer,string path){Peer=peer;PathAndQuery=path;}
    }
    readonly object gate=new();
    readonly TimeProvider time;
    readonly long started;
    readonly TimeSpan lifetime;
    readonly Dictionary<string,ItemState> states;
    readonly Dictionary<string,string> tokens=new(StringComparer.Ordinal);
    Phase phase=Phase.WaitingConsent;
    Approval? approval;
    PreparePermit? prepare;
    UploadPermit? upload;
    string? session;
    bool cancelIssued;
    internal Offer CurrentOffer{get;}

    internal PhoneSendProtocol(PeerScope peer,IReadOnlyList<FileMetadata> files,TimeSpan leaseRemaining,TimeProvider? clock=null)
    {
        if(!ValidPeer(peer)||leaseRemaining<=TimeSpan.Zero||leaseRemaining>MaximumLifetime||files==null||files.Count is <1 or >MaximumFiles)
            throw new InvalidDataException("invalid outbound scope/bounds");
        var copy=new List<FileMetadata>();var ids=new HashSet<string>(StringComparer.Ordinal);long total=0;
        foreach(var file in files)
        {
            if(copy.Count>=MaximumFiles||!ValidFileMetadata(file)||!ids.Add(file.Id)||file.Bytes>MaximumTotalBytes-total)
                throw new InvalidDataException("invalid outbound manifest");
            total+=file.Bytes;copy.Add(file with{Sha256=file.Sha256.ToUpperInvariant()});
        }
        if(copy.Count!=files.Count)throw new InvalidDataException("outbound list changed");
        CurrentOffer=new(peer,copy.ToArray());states=copy.ToDictionary(f=>f.Id,_=>ItemState.Pending,StringComparer.Ordinal);
        time=clock??TimeProvider.System;started=time.GetTimestamp();lifetime=leaseRemaining;
    }
    internal Snapshot State
    {
        get{lock(gate){Expire();return new(phase,Array.AsReadOnly(CurrentOffer.Files.Select(f=>new ItemResult(f,states[f.Id])).ToArray()));}}
    }
    // Transport adapters must link every operation to this remaining monotonic lease,
    // not merely check before acquiring a permit.
    internal TimeSpan RemainingLifetime
    {
        get{lock(gate){var left=lifetime-time.GetElapsedTime(started);if(left<=TimeSpan.Zero){Expire();return TimeSpan.Zero;}return left;}}
    }
    internal Approval? Approve(Offer exact,PeerScope current,IReadOnlyList<string> selected)
    {
        lock(gate)
        {
            if(phase!=Phase.WaitingConsent||!ReferenceEquals(exact,CurrentOffer)||!Current(current)||selected==null||selected.Count is <1 or >MaximumFiles)return null;
            var ids=new HashSet<string>(StringComparer.Ordinal);
            foreach(string id in selected)if(ids.Count>=MaximumFiles||id==null||!states.ContainsKey(id)||!ids.Add(id))return null;
            if(ids.Count!=selected.Count)return null;
            foreach(string id in states.Keys.ToArray())if(!ids.Contains(id))states[id]=ItemState.NotSelected;
            approval=new();phase=Phase.Approved;return approval;
        }
    }
    internal PreparePermit? BeginPrepare(Approval exact,PeerScope current)
    {
        lock(gate)
        {
            if(phase!=Phase.Approved||!ReferenceEquals(exact,approval)||!Current(current))return null;
            approval=null;
            var files=CurrentOffer.Files.Where(f=>states[f.Id]==ItemState.Pending).ToDictionary(f=>f.Id,f=>new{
                id=f.Id,fileName=f.Name,size=f.Bytes,fileType=f.MediaType,sha256=f.Sha256},StringComparer.Ordinal);
            var json=JsonSerializer.Serialize(new{info=new{alias="WinNotch",version="2.2",deviceModel="WinNotch",deviceType="desktop",
                fingerprint=current.SenderFingerprint,port=current.SenderPort,protocol="https",download=false},files});
            if(Encoding.UTF8.GetByteCount(json)>MaximumMetadataBytes){Abort(Phase.Failed);return null;}
            prepare=new(current,json);phase=Phase.Preparing;return prepare;
        }
    }
    internal bool ApplyPrepareResponse(PreparePermit exact,PeerScope current,int status,ReadOnlyMemory<byte> body)
    {
        lock(gate)
        {
            if(phase!=Phase.Preparing||!ReferenceEquals(exact,prepare)||!Current(current))return false;
            prepare=null;
            if(body.Length>MaximumResponseBytes){Abort(Phase.Failed);return false;}
            if(status!=200)
            {
                Abort(status switch{204 when body.IsEmpty=>Phase.NoTransfer,401=>Phase.PinRequired,403=>Phase.Rejected,409=>Phase.Busy,429=>Phase.RateLimited,_=>Phase.Failed});
                return false;
            }
            try
            {
                using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=4});
                var root=doc.RootElement;
                if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Count()!=2||
                   !root.TryGetProperty("sessionId",out var id)||id.ValueKind!=JsonValueKind.String||!Opaque(id.GetString())||
                   !root.TryGetProperty("files",out var map)||map.ValueKind!=JsonValueKind.Object)
                    throw new InvalidDataException("outbound admission shape");
                var result=new Dictionary<string,string>(StringComparer.Ordinal);var distinctTokens=new HashSet<string>(StringComparer.Ordinal);
                foreach(var entry in map.EnumerateObject())
                {
                    if(result.Count>=MaximumFiles||!states.TryGetValue(entry.Name,out var state)||state!=ItemState.Pending||
                       entry.Value.ValueKind!=JsonValueKind.String||!Opaque(entry.Value.GetString())||
                       !result.TryAdd(entry.Name,entry.Value.GetString()!)||!distinctTokens.Add(entry.Value.GetString()!))
                        throw new InvalidDataException("outbound admission token/subset");
                }
                if(result.Count==0){Abort(Phase.NoTransfer);return false;}
                session=id.GetString();foreach(var entry in result)tokens.Add(entry.Key,entry.Value);
                foreach(string fileId in states.Keys.ToArray())if(states[fileId]==ItemState.Pending)
                    states[fileId]=tokens.ContainsKey(fileId)?ItemState.Admitted:ItemState.Declined;
                phase=Phase.Admitted;return true;
            }
            catch(Exception e) when(e is JsonException or InvalidDataException or InvalidOperationException)
            {Abort(Phase.Failed);return false;}
        }
    }
    // Sequential upload only: consume the exact admitted token before any transport work.
    // The future transport must pin the selected endpoint on every handshake, verify the
    // held immutable source handle and hash BEFORE transmitting it, and report actual bytes.
    internal UploadPermit? BeginUpload(string fileId,PeerScope current)
    {
        lock(gate)
        {
            if(phase!=Phase.Admitted||!Current(current)||fileId==null||!tokens.Remove(fileId,out var token)||session==null)return null;
            var file=CurrentOffer.Files.Single(f=>f.Id==fileId);
            upload=new(current,file,UploadPath+"?sessionId="+session+"&fileId="+fileId+"&token="+token);
            states[fileId]=ItemState.Uploading;phase=Phase.Uploading;return upload;
        }
    }
    // Acknowledged means only peer HTTP 200 after exact transport evidence, never that the
    // phone saved/displayed the file. Even a non-200 or zero-byte upload may have reached
    // the peer once a permit was issued; report uncertainty, never automatic retry.
    internal bool CompleteUpload(UploadPermit exact,PeerScope current,int status,long actualBytes,string actualSha256)
    {
        lock(gate)
        {
            if(phase!=Phase.Uploading||!ReferenceEquals(exact,upload)||!Current(current))return false;
            upload=null;
            if(status!=200||actualBytes!=exact.File.Bytes||!Digest(actualSha256)||!string.Equals(actualSha256,exact.File.Sha256,StringComparison.OrdinalIgnoreCase))
            {states[exact.File.Id]=ItemState.Uncertain;Abort(Phase.Failed);return false;}
            states[exact.File.Id]=ItemState.Acknowledged;
            phase=tokens.Count>0?Phase.Admitted:states.Values.Contains(ItemState.Declined)?Phase.PartialAcknowledgement:Phase.Acknowledged;
            if(phase is Phase.Acknowledged or Phase.PartialAcknowledgement)session=null;
            return true;
        }
    }
    // Local cancel is immediate and authoritative. A remote cancel request is advisory,
    // and only the same unexpired verified peer with its known session may be contacted.
    // Do not call it on a new/reselected peer, and do not claim remote cancellation.
    internal CancelPermit? Cancel(PeerScope current)
    {
        lock(gate)
        {
            bool same=Current(current);
            if(!Terminal(phase))Abort(Phase.Cancelled);
            if(!same||cancelIssued||session==null||phase is Phase.Expired or Phase.PeerChanged)return null;
            cancelIssued=true;var result=new CancelPermit(current,CancelPath+"?sessionId="+session);session=null;return result;
        }
    }
    bool Current(PeerScope current)
    {
        Expire();
        if(phase is Phase.Expired or Phase.PeerChanged)return false;
        if(current!=CurrentOffer.Peer)
        {if(!Terminal(phase))Abort(Phase.PeerChanged);session=null;return false;}
        return true;
    }
    void Expire()
    {
        if(time.GetElapsedTime(started)<lifetime)return;
        if(!Terminal(phase))Abort(Phase.Expired);
        session=null; // no remote contact beyond lease, including failed transfers
    }
    void Abort(Phase terminal)
    {
        phase=terminal;approval=null;prepare=null;upload=null;tokens.Clear();
        foreach(string id in states.Keys.ToArray())
            states[id]=states[id] switch
            {
                // An in-flight request can have reached the phone before a local cancel,
                // timeout or route change. Never claim it was definitely unsent.
                ItemState.Uploading=>ItemState.Uncertain,
                ItemState.Admitted=>ItemState.Cancelled,
                ItemState.Pending when terminal is Phase.NoTransfer or Phase.Rejected=>ItemState.Declined,
                ItemState.Pending when terminal==Phase.Failed=>ItemState.Failed,
                ItemState.Pending=>ItemState.Cancelled,
                _=>states[id]
            };
    }
    static bool Terminal(Phase state)=>state is not(Phase.WaitingConsent or Phase.Approved or Phase.Preparing or Phase.Admitted or Phase.Uploading);
    internal static bool ValidFileMetadata(FileMetadata? file)=>file!=null&&Opaque(file.Id)&&SafeName(file.Name)&&Mime(file.MediaType)&&
        Digest(file.Sha256)&&file.Bytes>=0&&file.Bytes<=MaximumFileBytes;
    static bool Opaque(string? value)=>value is{Length:>0 and <=128}&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '~');
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static readonly UTF8Encoding StrictUtf8=new(false,true);
    internal static bool ValidPeerLabel(string? value)=>SafeText(value,128);
    static bool SafeText(string? value,int max)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>max||value.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))return false;
        try{return StrictUtf8.GetByteCount(value)<=max*4;}catch(EncoderFallbackException){return false;}
    }
    static bool SafeName(string? name)
    {
        if(!SafeText(name,255)||name!.EndsWith('.')||name.EndsWith(' ')||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           name.Contains('/')||name.Contains('\\')||name.Contains(':')||name is "." or "..")return false;
        string stem=name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
              (stem[3] is >= '1' and <= '9' or '\u00B9' or '\u00B2' or '\u00B3'));
    }
    static bool Mime(string? value)=>value is{Length:>2 and <=128}&&value.Split('/') is [var first,var second]&&
        first.Length>0&&second.Length>0&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '-' or '+' or '.');
    static bool Private(IPAddress ip)=>ip.AddressFamily==AddressFamily.InterNetwork&&ip.GetAddressBytes() is [var a,var b,_,_]&&
        (a==10||a==192&&b==168||a==172&&b is >=16 and <=31);
    static uint Number(IPAddress ip){byte[] b=ip.GetAddressBytes();return ((uint)b[0]<<24)|((uint)b[1]<<16)|((uint)b[2]<<8)|b[3];}
    static IPAddress Address(uint n)=>new(new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n});
    static bool ValidPeer(PeerScope? peer)
    {
        if(peer==null||!Digest(peer.LeaseId)||(!Guid.TryParse(peer.InterfaceId,out var nic)||nic==Guid.Empty)||!Digest(peer.RemoteFingerprint)||!Digest(peer.SenderFingerprint)||
           !ValidPeerLabel(peer.RemoteAlias)||peer.SenderPort!=53317||
           string.Equals(peer.SenderFingerprint,peer.RemoteFingerprint,StringComparison.OrdinalIgnoreCase)||
           !IPAddress.TryParse(peer.LocalAddress,out var local)||!IPAddress.TryParse(peer.RemoteAddress,out var remote)||
           local.ToString()!=peer.LocalAddress||remote.ToString()!=peer.RemoteAddress)return false;
#if CONNECT_SEND_LOOPBACK_PROOF
        // The isolated wire-proof executable alone defines this symbol. No product build
        // accepts loopback or a nonstandard receiver port through this test-only branch.
        if(local.Equals(IPAddress.Loopback)&&remote.Equals(IPAddress.Loopback)&&peer.PrefixLength==32&&peer.RemotePort is >0 and <=65535)return true;
#endif
        if(peer.RemotePort!=53317||peer.PrefixLength is <8 or >30||!Private(local)||!Private(remote))return false;
        uint mask=uint.MaxValue<<(32-peer.PrefixLength),localNumber=Number(local),remoteNumber=Number(remote),network=localNumber&mask,broadcast=network|~mask;
        return localNumber!=remoteNumber&&localNumber!=network&&localNumber!=broadcast&&remoteNumber!=network&&remoteNumber!=broadcast&&
            (remoteNumber&mask)==network&&Private(Address(network))&&Private(Address(broadcast));
    }
}
