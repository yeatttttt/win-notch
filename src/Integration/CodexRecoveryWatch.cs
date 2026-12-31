using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinNotch.Integration;

// Known rust-v0.180.0 wire fields only. Identity strings remain transient on
// the existing app-server pipe; the watch retains only an opaque digest.
internal static class CodexOrdinaryProtocol
{
    internal sealed record AccountProof(string Digest,string Plan);
    internal sealed record Observation(string Scope,bool Allowed);
    static bool UniqueObject(JsonElement value)
    {
        if(value.ValueKind!=JsonValueKind.Object)return false;
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in value.EnumerateObject())if(names.Count>=128||!names.Add(property.Name))return false;
        return true;
    }
    static string? BoundedString(JsonElement value,string name,int max=256)
    {
        if(!value.TryGetProperty(name,out var field)||field.ValueKind!=JsonValueKind.String)return null;
        string? text=field.GetString();
        return string.IsNullOrWhiteSpace(text)||text.Length>max||text.Any(char.IsControl)||text!=text.Trim()?null:text;
    }
    static string? Plan(JsonElement value)
    {
        var plan=BoundedString(value,"planType",48);
        return plan is null||plan.Equals("unknown",StringComparison.OrdinalIgnoreCase)||plan.Equals("none",StringComparison.OrdinalIgnoreCase)?null:plan;
    }
    static string Digest(params string[] fields)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0",fields))));
    internal static AccountProof? Account(JsonElement result)
    {
        if(!UniqueObject(result)||BoundedString(result,"userId") is not {} id||
            !result.TryGetProperty("account",out var account)||!UniqueObject(account)||
            BoundedString(account,"type")!="chatgpt"||Plan(account) is not {} plan)return null;
        return new(Digest(id,plan),plan);
    }
    internal static Observation? Rate(JsonElement result,AccountProof? before,AccountProof? after)
    {
        if(before==null||after==null||before!=after||!UniqueObject(result)||
            BoundedString(result,"accountId") is not {} workspace||
            !result.TryGetProperty("ordinaryUsageAllowed",out var allowed)||allowed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return null;
        JsonElement codex;
        if(result.TryGetProperty("rateLimitsByLimitId",out var all)&&all.ValueKind!=JsonValueKind.Null)
        {
            if(!UniqueObject(all)||!all.TryGetProperty("codex",out codex)||!UniqueObject(codex))return null;
            // An explicit map key is necessary; a contradictory nested ID is not a fallback.
            if(codex.TryGetProperty("limitId",out var nested)&&nested.ValueKind!=JsonValueKind.Null&&BoundedString(codex,"limitId")!="codex")return null;
        }
        else
        {
            if(!result.TryGetProperty("rateLimits",out codex)||!UniqueObject(codex)||BoundedString(codex,"limitId")!="codex")return null;
        }
        var plan=Plan(codex);
        if(plan==null||plan!=before.Plan)return null;
        return new(Digest(before.Digest,workspace,"codex",plan),allowed.GetBoolean());
    }
}

internal enum CodexRecoveryState { Off, Waiting, Unavailable, Blocked, Allowed }
internal sealed class CodexRecoveryWatch : IDisposable
{
    internal sealed class Notice(DateTimeOffset observed)
    {internal DateTimeOffset Observed{get;}=observed;}
    internal readonly record struct Presentation(bool Enabled,CodexRecoveryState State);
    readonly object sync=new();
    bool enabled,disposed,physicalLocked,uiLocked;
    long nextTicket,lockGeneration,retiredGeneration;
    long? reading;
    string? scope;
    bool armed;
    Notice? pending;
    CodexRecoveryState state=CodexRecoveryState.Off;
    internal CodexRecoveryWatch(bool initialEnabled=false)
    {enabled=initialEnabled;state=enabled?CodexRecoveryState.Waiting:CodexRecoveryState.Off;}
    bool Active=>enabled&&!disposed&&!physicalLocked&&!uiLocked;
    internal Presentation Snapshot{get{lock(sync)return new(enabled,state);}}
    void Reset(CodexRecoveryState next)
    {reading=null;scope=null;armed=false;pending=null;state=next;}
    internal void SetEnabled(bool value)
    {
        lock(sync)
        {
            if(disposed||enabled==value)return;
            enabled=value;Reset(enabled?CodexRecoveryState.Waiting:CodexRecoveryState.Off);
        }
    }
    internal long? Begin()
    {lock(sync){if(!Active)return null;return reading=++nextTicket;}}
    internal bool IsCurrent(long ticket)
    {lock(sync)return Active&&reading==ticket;}
    internal Notice? Observe(long ticket,CodexOrdinaryProtocol.Observation? observation,DateTimeOffset at)
    {
        lock(sync)
        {
            if(!Active||reading!=ticket)return null;
            reading=null;
            if(observation==null){Reset(CodexRecoveryState.Unavailable);return null;}
            if(scope!=observation.Scope){scope=observation.Scope;armed=false;pending=null;}
            if(!observation.Allowed)
            {
                armed=true;pending=null;state=CodexRecoveryState.Blocked;return null;
            }
            state=CodexRecoveryState.Allowed;
            if(!armed)return null; // Initial true and repeated true never notify.
            armed=false;return pending=new(at);
        }
    }
    // A worker-produced notice is only an uncommitted candidate. The existing
    // UI callback admits it atomically, after any opt-out or session lock.
    internal bool AdmitNotice(Notice notice)
    {
        lock(sync)
        {
            if(!Active||!ReferenceEquals(pending,notice)||state!=CodexRecoveryState.Allowed)return false;
            pending=null;return true;
        }
    }
    internal void Invalidate(bool unavailable=false)
    {
        lock(sync)if(!disposed)Reset(!enabled?CodexRecoveryState.Off:unavailable?CodexRecoveryState.Unavailable:CodexRecoveryState.Waiting);
    }
    internal void SessionEvent(bool locked)
    {
        lock(sync)
        {
            if(disposed)return;physicalLocked=locked;
            if(locked){lockGeneration++;uiLocked=true;Reset(enabled?CodexRecoveryState.Waiting:CodexRecoveryState.Off);}
        }
    }
    // Unlike SessionLock, Windows disconnect/logoff does not enqueue the
    // shared clipboard UI retirement callback. The watch has no private UI
    // draft to scrub: retire its entire in-memory proof synchronously here.
    // A reconnect is not unlock evidence; only a genuine Unlock plus its
    // existing dispatcher application can reopen fresh admission.
    internal void SessionLost()
    {
        lock(sync)
        {
            if(disposed)return;
            physicalLocked=uiLocked=true;retiredGeneration=++lockGeneration;
            Reset(enabled?CodexRecoveryState.Waiting:CodexRecoveryState.Off);
        }
    }
    internal void ApplySessionState(bool locked)
    {
        lock(sync)
        {
            if(disposed)return;
            if(locked){uiLocked=true;retiredGeneration=lockGeneration;Reset(enabled?CodexRecoveryState.Waiting:CodexRecoveryState.Off);}
            else if(!physicalLocked&&retiredGeneration==lockGeneration)uiLocked=false;
        }
    }
    public void Dispose()
    {lock(sync){disposed=true;enabled=false;Reset(CodexRecoveryState.Off);}}
}
