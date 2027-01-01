using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace WinNotch.Integration;

// Dormant transport-neutral subset of https://github.com/localsend/protocol/blob/main/README.md
// Only a real HTTPS host may construct Peer from the negotiated TLS client cert DER SHA-256
// and actual socket address. No forwarded headers or announced fingerprints are authoritative.
// Host must bound raw headers, request target, decoding, connections, wire time and abort on deadline;
// stream reads and trusted local consent UI must honor cancellation. Never log query secrets.
internal sealed class PhoneReceiveProtocol
{
    internal const string PreparePath="/api/localsend/v2/prepare-upload", UploadPath="/api/localsend/v2/upload",
        CancelPath="/api/localsend/v2/cancel";
    internal const int MaximumMetadataBytes=32*1024;
    internal sealed record Peer(bool Tls,IPAddress? RemoteAddress,string? ClientCertificateSha256);
    // Host supplies already decoded query entries, preserving duplicates (no collapsing to a dictionary).
    internal sealed record Request(string Method,string Path,Peer Connection,IReadOnlyList<KeyValuePair<string,string>> Query,
        long? ContentLength,Stream Body);
    internal sealed record AdmissionBody([property:JsonPropertyName("sessionId")]string SessionId,
        [property:JsonPropertyName("files")]IReadOnlyDictionary<string,string> Files);
    internal sealed record Response(int Status,AdmissionBody? Body=null);
    internal sealed record LocalOffer(PhoneReceiveStage.Offer Offer,IPAddress ActualPeer,string CertificateSha256);
    internal sealed record LocalDecision(PhoneReceiveStage.Offer Offer,IReadOnlyList<string> SelectedIds);
    sealed record Binding(string Session,IPAddress Remote,string Fingerprint,IReadOnlyDictionary<string,long> Sizes,PhoneReceiveStage.Admission Admission);
    sealed class Malformed:Exception {}
    sealed class TooLarge:Exception {}
    readonly PhoneReceiveStage stage;
    readonly Func<LocalOffer,CancellationToken,Task<LocalDecision?>> consent;
    readonly TimeProvider time;
    readonly object gate=new();
    readonly Dictionary<IPAddress,int> peerCounts=new();
    readonly SemaphoreSlim capacity=new(PhoneReceiveStage.MaximumFiles+2);
    readonly SemaphoreSlim approvalSlot=new(1);
    long window;
    int total;
    Binding? binding;

    // One instance owns one stage. The local callback is NOT a network handler or automatic accept:
    // it must display the immutable exact metadata, identify alias as untrusted, and wait for user input.
    internal PhoneReceiveProtocol(PhoneReceiveStage stage,Func<LocalOffer,CancellationToken,Task<LocalDecision?>> consent,
        TimeProvider? timeProvider=null)
    {
        this.stage=stage;
        this.consent=consent;
        time=timeProvider??TimeProvider.System;
        window=time.GetTimestamp();
    }

    internal async Task<Response> HandleAsync(Request request,CancellationToken cancel=default)
    {
        if(request.Connection is not {Tls:true,RemoteAddress:not null,ClientCertificateSha256:var fingerprint})
            return new(403);
        if(!Digest(fingerprint))return new(403);
        var suppliedRemote=request.Connection.RemoteAddress!;
        var remote=suppliedRemote.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6?
            new IPAddress(suppliedRemote.GetAddressBytes(),suppliedRemote.ScopeId):new IPAddress(suppliedRemote.GetAddressBytes());
        if(remote.IsIPv4MappedToIPv6)remote=remote.MapToIPv4();
        fingerprint=fingerprint!.ToUpperInvariant();
        if(cancel.IsCancellationRequested)return new(403);
        if(!TakeRate(remote))return new(429);
        if(request.Path is not (PreparePath or UploadPath or CancelPath))return new(404);
        if(request.Method!="POST")return new(405);
        if(request.Body==null||!request.Body.CanRead||request.ContentLength is <0)return new(400);
        if(!capacity.Wait(0))return new(429);
        try
        {
            if(request.Path==PreparePath)
                return await PrepareAsync(request,remote,fingerprint,cancel).ConfigureAwait(false);
            if(request.Path==UploadPath)
            {
                var query=Query(request.Query,"sessionId","fileId","token");
                if(!Digest(query["sessionId"])||!Digest(query["token"])||query["fileId"].Length>128)return new(400);
                var bound=Match(query["sessionId"],remote,fingerprint);
                if(bound==null||!bound.Sizes.TryGetValue(query["fileId"],out long expectedBytes))return new(403);
                if(request.ContentLength>PhoneReceiveStage.MaximumFileBytes)return new(413);
                if(request.ContentLength.HasValue&&request.ContentLength.Value!=expectedBytes)return new(400);
                await stage.ReceiveAsync(true,remote,query["sessionId"],query["fileId"],query["token"],
                    request.Body,cancel).ConfigureAwait(false);
                return new(200);
            }
            var cancelQuery=Query(request.Query,"sessionId");
            if(!Digest(cancelQuery["sessionId"]))return new(400);
            if(Match(cancelQuery["sessionId"],remote,fingerprint)==null)return new(403);
            if(request.ContentLength is >0)return new(400);
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                byte[] one=new byte[1];
                if(await request.Body.ReadAsync(one.AsMemory(),deadline.Token).ConfigureAwait(false)!=0)return new(400);
            }
            stage.CancelFromPeer(true,remote,cancelQuery["sessionId"]);
            return new(200);
        }
        catch(Malformed){return new(400);}
        catch(JsonException){return new(400);}
        catch(TooLarge){return new(413);}
        catch(PhoneReceiveStage.Refusal e){return new(Map(e.Reason));}
        catch(OperationCanceledException){return new(403);}
        catch(IOException){return new(500);}
        finally{capacity.Release();}
    }

    async Task<Response> PrepareAsync(Request request,IPAddress remote,string fingerprint,CancellationToken cancel)
    {
        if(request.Query==null||request.Query.Count!=0)return new(400); // No PIN mode yet.
        if(request.ContentLength>MaximumMetadataBytes)return new(413);
        using var readDeadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        readDeadline.CancelAfter(TimeSpan.FromSeconds(10));
        byte[] bytes=new byte[MaximumMetadataBytes+1];
        int length=0;
        while(true)
        {
            readDeadline.Token.ThrowIfCancellationRequested();
            int read=await request.Body.ReadAsync(bytes.AsMemory(length),readDeadline.Token).ConfigureAwait(false);
            if(read==0)break;
            if(read<0||read>bytes.Length-length)throw new Malformed();
            length+=read;
            if(length>MaximumMetadataBytes)throw new TooLarge();
        }
        if(request.ContentLength.HasValue&&request.ContentLength.Value!=length)throw new Malformed();
        (string alias,List<PhoneReceiveStage.Metadata> files) parsed;
        try{parsed=Parse(bytes.AsMemory(0,length),fingerprint);}
        catch(InvalidOperationException){throw new Malformed();}
        var (alias,files)=parsed;
        cancel.ThrowIfCancellationRequested();
        // Clear only the exact pending reference on rejection, disconnect, expiry or callback failure.
        var offer=stage.PrepareFromPeer(true,remote,alias,files);
        bool approved=false;
        try
        {
            using var approvalDeadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            approvalDeadline.CancelAfter(PhoneReceiveStage.OfferLifetime);
            if(!approvalSlot.Wait(0))return new(409);
            Task<LocalDecision?> pending;
            try
            {
                var shownPeer=remote.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6?
                    new IPAddress(remote.GetAddressBytes(),remote.ScopeId):new IPAddress(remote.GetAddressBytes());
                pending=consent(new(offer,shownPeer,fingerprint),approvalDeadline.Token);
                if(pending==null)throw new InvalidOperationException();
            }
            catch(OperationCanceledException){approvalSlot.Release();throw;}
            catch(Exception e) when(e is not OutOfMemoryException){approvalSlot.Release();return new(500);}
            _=pending.ContinueWith(done=>{_=done.Exception;approvalSlot.Release();},CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            LocalDecision? answer;
            try{answer=await pending.WaitAsync(approvalDeadline.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is not OutOfMemoryException){return new(500);}
            approvalDeadline.Token.ThrowIfCancellationRequested();
            if(answer==null||!ReferenceEquals(answer.Offer,offer))return new(403);
            lock(gate)
            {
                approvalDeadline.Token.ThrowIfCancellationRequested();
                var admission=stage.ApproveLocally(offer,answer.SelectedIds);
                if(approvalDeadline.IsCancellationRequested)
                {
                    stage.CancelFromPeer(true,remote,admission.SessionId);
                    approvalDeadline.Token.ThrowIfCancellationRequested();
                }
                binding=new(admission.SessionId,remote,fingerprint,offer.Files.Where(f=>admission.Tokens.ContainsKey(f.Id))
                    .ToDictionary(f=>f.Id,f=>f.Size,StringComparer.Ordinal),admission);
                approved=true;
                return new(200,new(admission.SessionId,admission.Tokens));
            }
        }
        finally
        {
            if(!approved)
                try{stage.RejectLocally(offer);}catch(PhoneReceiveStage.Refusal){}
        }
    }

    internal PhoneReceiveStage.Admission? CurrentAdmissionLocally(){lock(gate)return binding?.Admission;}

    Binding? Match(string session,IPAddress remote,string fingerprint)
    {
        lock(gate)return binding is { } b&&b.Remote.Equals(remote)&&b.Fingerprint==fingerprint&&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(b.Session),Encoding.ASCII.GetBytes(session))?b:null;
    }

    // Fixed-size state and monotonic fixed window; all attempts (including malformed) count.
    // A real host additionally needs connection and sliding/burst limits before it enters this seam.
    bool TakeRate(IPAddress remote)
    {
        lock(gate)
        {
            long now=time.GetTimestamp();
            if(time.GetElapsedTime(window,now)>=TimeSpan.FromMinutes(1))
            { window=now; total=0; peerCounts.Clear(); }
            if(total>=120)return false;
            if(!peerCounts.TryGetValue(remote,out int count)&&peerCounts.Count>=32)return false;
            if(count>=48)return false;
            total++;
            peerCounts[remote]=count+1;
            return true;
        }
    }

    static Dictionary<string,string> Query(IReadOnlyList<KeyValuePair<string,string>> entries,params string[] names)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        if(entries==null||entries.Count!=names.Length)throw new Malformed();
        foreach(var p in entries)
            if(!names.Contains(p.Key,StringComparer.Ordinal)||string.IsNullOrEmpty(p.Value)||p.Value.Length>128||
               !result.TryAdd(p.Key,p.Value))throw new Malformed();
        return result;
    }

    static (string,List<PhoneReceiveStage.Metadata>) Parse(ReadOnlyMemory<byte> bytes,string actualFingerprint)
    {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=8});
        UniqueObjects(doc.RootElement);
        var info=Required(doc.RootElement,"info");
        var alias=String(info,"alias");
        // Current native LocalSend rejects a claimed fingerprint that differs from the TLS
        // client certificate. It never uses the claim as identity; the actual certificate wins.
        var claimed=String(info,"fingerprint");
        if(!Digest(claimed)||!string.Equals(claimed,actualFingerprint,StringComparison.OrdinalIgnoreCase))
            throw new PhoneReceiveStage.Refusal(PhoneReceiveStage.Code.Forbidden);
        if(String(info,"protocol")!="https"||String(info,"version") is not ("2.0" or "2.1" or "2.2"))
            throw new Malformed();
        var map=Required(doc.RootElement,"files");
        if(map.ValueKind!=JsonValueKind.Object)throw new Malformed();
        var result=new List<PhoneReceiveStage.Metadata>();
        foreach(var item in map.EnumerateObject())
        {
            if(result.Count>=PhoneReceiveStage.MaximumFiles)throw new Malformed();
            var value=item.Value;
            string id=String(value,"id");
            if(id!=item.Name)throw new Malformed();
            var size=Required(value,"size");
            if(size.ValueKind!=JsonValueKind.Number||!size.TryGetInt64(out long length))throw new Malformed();
            // Preview/text-only and metadata-driven file time setting are unsupported. Ignore file
            // timestamps and other bounded unknown metadata, never interpret preview as a file body.
            if(value.TryGetProperty("preview",out var preview)&&preview.ValueKind!=JsonValueKind.Null)throw new Malformed();
            string? digest=null;
            if(value.TryGetProperty("sha256",out var sha)&&sha.ValueKind!=JsonValueKind.Null)
                digest=sha.ValueKind==JsonValueKind.String?sha.GetString():throw new Malformed();
            result.Add(new(id,String(value,"fileName"),length,String(value,"fileType"),digest));
        }
        if(result.Count==0)throw new Malformed();
        return(alias,result);
    }

    static void UniqueObjects(JsonElement element)
    {
        if(element.ValueKind==JsonValueKind.Object)
        {
            var keys=new HashSet<string>(StringComparer.Ordinal);
            foreach(var p in element.EnumerateObject())
            { if(!keys.Add(p.Name))throw new Malformed(); UniqueObjects(p.Value); }
        }
        else if(element.ValueKind==JsonValueKind.Array)
            foreach(var child in element.EnumerateArray())UniqueObjects(child);
    }
    static JsonElement Required(JsonElement element,string name)=>element.ValueKind==JsonValueKind.Object&&
        element.TryGetProperty(name,out var value)?value:throw new Malformed();
    static string String(JsonElement element,string name)
    {
        var value=Required(element,name);
        return value.ValueKind==JsonValueKind.String?value.GetString()!:throw new Malformed();
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static int Map(PhoneReceiveStage.Code code)=>code switch
    {
        PhoneReceiveStage.Code.Busy=>409,
        PhoneReceiveStage.Code.Invalid or PhoneReceiveStage.Code.Length=>400,
        PhoneReceiveStage.Code.Checksum=>422,
        PhoneReceiveStage.Code.Storage=>500,
        _=>403
    };
}
