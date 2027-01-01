using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinNotch.Connect.Helper;

// Bounded local-only proof framing; not a production IPC contract yet.
internal sealed record ProofFrame(string Kind,string? ParentPath=null,string? ExistingRoot=null,string? ExpectedPin=null,
    int LeaseMs=0,string? Root=null,string? Endpoint=null,string? Fingerprint=null,string? OfferId=null,
    string? Alias=null,string? Peer=null,ProofFile[]? Files=null,string[]? Selected=null);
internal sealed record ProofFile(string Id,string Name,long Size,string MediaType,string? Sha256);
internal static class LoopbackProofWire
{
    const int MaxFrame=24*1024;
    static readonly JsonSerializerOptions Json=new(){MaxDepth=8,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false};
    internal static async Task<ProofFrame?> ReadAsync(Stream pipe,CancellationToken cancel)
    {
        byte[] prefix=new byte[4];
        int read=await pipe.ReadAsync(prefix.AsMemory(0,1),cancel);
        if(read==0)return null;
        await pipe.ReadExactlyAsync(prefix.AsMemory(1),cancel);
        int length=BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if(length<=0||length>MaxFrame)throw new InvalidDataException("frame bound");
        byte[] data=new byte[length];
        await pipe.ReadExactlyAsync(data.AsMemory(),cancel);
        return JsonSerializer.Deserialize<ProofFrame>(data,Json)??throw new InvalidDataException("frame invalid");
    }
    internal static async Task WriteAsync(Stream pipe,ProofFrame frame,CancellationToken cancel)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(frame,Json);
        if(bytes.Length>MaxFrame)throw new InvalidDataException("frame bound");
        byte[] prefix=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(prefix,bytes.Length);
        await pipe.WriteAsync(prefix.AsMemory(),cancel);
        await pipe.WriteAsync(bytes.AsMemory(),cancel);
        await pipe.FlushAsync(cancel);
    }
}
