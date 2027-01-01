using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinNotch.Connect.Helper;

// Shared parent/child typed, bounded local IPC. No session tokens or peer paths are sent here.
internal sealed record ConnectFrame(string Kind,string? RequestId=null,string? Root=null,string? Mode=null,
    string? InterfaceId=null,string? Address=null,int LeaseMs=0,string? Endpoint=null,string? Fingerprint=null,
    DateTimeOffset? LeaseExpiresAt=null,string? OfferId=null,string? Alias=null,string? Peer=null,
    ConnectWireFile[]? Files=null,string[]? Selected=null,string? FileId=null,string? SavePath=null,
    string? State=null,string? Error=null);
internal sealed record ConnectWireFile(string Id,string Name,long Size,string? Sha256);
internal static class ConnectControlWire
{
    const int MaxFrame=32*1024;
    static readonly JsonSerializerOptions Json=new(){MaxDepth=8,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false};
    internal static async Task<ConnectFrame?> ReadAsync(Stream pipe,CancellationToken cancel)
    {
        byte[] prefix=new byte[4];
        if(await pipe.ReadAsync(prefix.AsMemory(0,1),cancel)==0)return null;
        await pipe.ReadExactlyAsync(prefix.AsMemory(1),cancel);
        int length=BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if(length<=0||length>MaxFrame)throw new InvalidDataException("control frame bound");
        byte[] bytes=new byte[length];await pipe.ReadExactlyAsync(bytes.AsMemory(),cancel);
        return JsonSerializer.Deserialize<ConnectFrame>(bytes,Json)??throw new InvalidDataException("invalid control frame");
    }
    internal static async Task WriteAsync(Stream pipe,ConnectFrame frame,CancellationToken cancel)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(frame,Json);
        if(bytes.Length>MaxFrame)throw new InvalidDataException("control frame bound");
        byte[] prefix=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(prefix,bytes.Length);
        await pipe.WriteAsync(prefix.AsMemory(),cancel);await pipe.WriteAsync(bytes.AsMemory(),cancel);await pipe.FlushAsync(cancel);
    }
}
