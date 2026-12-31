using System.Collections.Generic;
using System.Linq;

namespace WinNotch.Integration;

[Flags]
internal enum AiUsageCapability { None=0, QuotaWindows=1, Mascot=2 }
internal enum AiUsageStatus { Detecting, NotInstalled, Loading, Ready, Unavailable, NotConfigured }
internal sealed record AiUsageProviderDescriptor(string Id,string DisplayName,AiUsageCapability Capabilities);
internal sealed record AiUsageQuotaWindow(int RemainingPercent,int? DurationMinutes,DateTimeOffset? Reset,bool ResetEstimateTrusted=false);
internal sealed record AiUsageProviderState(AiUsageProviderDescriptor Provider,AiUsageStatus Status,
    IReadOnlyList<AiUsageQuotaWindow> Windows,DateTime? Updated);

// Adapters are independent. Snapshot is a read of already collected state;
// SetVisible only schedules/ends foreground collection, never blocks the UI.
// Providers with no implementation expose neither fabricated data nor fake auth.
internal interface IAiUsageProviderAdapter
{
    AiUsageProviderDescriptor Descriptor {get;}
    AiUsageProviderState Snapshot();
    event Action? Changed;
    void SetVisible(bool visible);
}

internal sealed class AiUsageProviderRegistry : IDisposable
{
    readonly IAiUsageProviderAdapter[] ordered;
    readonly Dictionary<string,IAiUsageProviderAdapter> byId;
    IAiUsageProviderAdapter? visible;
    bool disposed;
    internal event Action? Changed;

    internal AiUsageProviderRegistry(IEnumerable<IAiUsageProviderAdapter> adapters)
    {
        ordered=adapters.ToArray();
        // Ordinal stable IDs are independent of localization/brand display text.
        byId=ordered.ToDictionary(a=>a.Descriptor.Id,StringComparer.Ordinal);
        foreach(var adapter in ordered)adapter.Changed+=Notify;
    }

    void Notify(){if(!disposed)Changed?.Invoke();}

    internal IReadOnlyList<AiUsageProviderState> Snapshots => Array.AsReadOnly(ordered.Select(adapter=>
    {
        try{return adapter.Snapshot();}
        // One unavailable provider does not erase healthy provider readings.
        // Never log arbitrary adapter exceptions that might contain credentials.
        catch{return new AiUsageProviderState(adapter.Descriptor,AiUsageStatus.Unavailable,[],null);}
    }).ToArray());

    internal void SetVisible(string id,bool show)
    {
        if(disposed||!byId.TryGetValue(id,out var adapter))return;
        if(!show)
        {
            // A late Unloaded of the previous view cannot cancel the new one.
            if(ReferenceEquals(visible,adapter)){visible=null;adapter.SetVisible(false);}
            return;
        }
        if(ReferenceEquals(visible,adapter))return;
        visible?.SetVisible(false);
        visible=adapter;
        adapter.SetVisible(true);
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        visible?.SetVisible(false); visible=null;
        foreach(var adapter in ordered)adapter.Changed-=Notify;
    }
}

internal static class AiUsageProviders
{
    internal const string Codex="codex", Claude="claude", Antigravity="antigravity", Cursor="cursor";
    internal static readonly AiUsageProviderDescriptor CodexInfo=new(Codex,"Codex",AiUsageCapability.QuotaWindows|AiUsageCapability.Mascot);
    internal static readonly AiUsageProviderDescriptor ClaudeInfo=new(Claude,"Claude",AiUsageCapability.None);
    internal static readonly AiUsageProviderDescriptor AntigravityInfo=new(Antigravity,"Antigravity",AiUsageCapability.None);

    internal static readonly AiUsageProviderDescriptor CursorInfo=new(Cursor,"Cursor",AiUsageCapability.None);

    internal static AiUsageProviderRegistry Create(LiveData source)=>new([
        new CodexAdapter(source),new NotConfiguredAdapter(ClaudeInfo),new NotConfiguredAdapter(AntigravityInfo),new NotConfiguredAdapter(CursorInfo)
    ]);

    // Adapt the existing real CLI readings; preserve exact windows/reset times
    // and last successful timestamp, including honest stale data after failure.
    internal static AiUsageProviderState CodexSnapshot(bool? installed,CodexLimits.Window[] limits,DateTime? updated,bool failed)
    {
        var status=installed switch
        {
            false=>AiUsageStatus.NotInstalled,
            _ when failed=>AiUsageStatus.Unavailable,
            null=>AiUsageStatus.Detecting,
            _ when limits.Length==0=>AiUsageStatus.Loading,
            _=>AiUsageStatus.Ready
        };
        var windows=installed==true
            ? limits.Select(window=>new AiUsageQuotaWindow(window.Remaining,window.Minutes,window.Reset,window.ResetEstimateTrusted)).ToArray()
            : [];
        return new(CodexInfo,status,Array.AsReadOnly(windows),installed==true?updated:null);
    }

    sealed class CodexAdapter(LiveData source):IAiUsageProviderAdapter
    {
        public AiUsageProviderDescriptor Descriptor=>CodexInfo;
        public AiUsageProviderState Snapshot()=>CodexSnapshot(source.CodexInstalled,source.Limits,source.Updated,source.LimitsFailed);
        public event Action? Changed
        {
            add{source.LimitsChanged+=value;source.CodexInstallationChanged+=value;}
            remove{source.LimitsChanged-=value;source.CodexInstallationChanged-=value;}
        }
        public void SetVisible(bool visible)=>source.SetLimitsVisible(visible);
    }

    sealed class NotConfiguredAdapter(AiUsageProviderDescriptor descriptor):IAiUsageProviderAdapter
    {
        public AiUsageProviderDescriptor Descriptor=>descriptor;
        public AiUsageProviderState Snapshot()=>new(Descriptor,AiUsageStatus.NotConfigured,[],null);
        public event Action? Changed{add{}remove{}}
        public void SetVisible(bool visible){} // intentionally no access, polling, or credentials
    }
}
