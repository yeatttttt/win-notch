using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WinNotch.Integration;

internal enum AntigravityUsageStatus { Disabled,RequiresVerification,Loading,Ready,Stale,Unavailable,NotInstalled,NotSignedIn,UnsupportedVersion,NoQuota }
internal enum AntigravityUsageIssue { None,Unverified,Cancelled,Timeout,OutputLimit,InvalidVersion,VersionChanged,AuthUnavailable,NotSignedIn,CommandFailed,InvalidResponse,NoQuota,Expired,NotInstalled,CleanupUncertain,Busy,Cooldown }
internal sealed record AntigravityUsageSnapshot(AntigravityUsageStatus Status,AntigravityUsageIssue Issue,
    IReadOnlyList<AntigravityQuotaGroup> Groups,DateTimeOffset? Updated)
{
    internal const string Source="Antigravity CLI";
    // The documented quota envelope has no stable personal account identity.
    // These are current CLI or last observed unknown-account measurements,
    // never a verified account ID, pooled quota, Codex or Claude Code data.
    internal bool AccountIdentityVerified=>false;
}

// Candidate service intentionally NOT registered in LiveData. Future UI must
// enable a user-approved exact-version/hash trust, then request manual Refresh.
// No timer, visibility callback, automatic auth or background process.
internal sealed class AntigravityUsageProvider : IDisposable
{
    internal static readonly TimeSpan RefreshTimeout=TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan FreshFor=TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan RefreshCooldown=TimeSpan.FromMinutes(2);
    readonly IAntigravityCliRunner runner;
    readonly Func<DateTimeOffset> now;
    readonly TimeSpan timeout,cooldown;
    readonly Func<long> tick;
    long? lastStarted;
    readonly object gate=new();
    AntigravityCliTrust? trust;
    AntigravityUsageSnapshot snapshot=new(AntigravityUsageStatus.Disabled,AntigravityUsageIssue.None,[],null);
    CancellationTokenSource? active;
    long generation;
    bool disposed;
    internal event Action? Changed;

    internal AntigravityUsageProvider(IAntigravityCliRunner? runner=null,Func<DateTimeOffset>? now=null,TimeSpan? timeout=null,TimeSpan? cooldown=null,Func<long>? tick=null)
    {
        this.runner=runner??new PinnedAntigravityCliRunner();
        this.now=now??(()=>DateTimeOffset.UtcNow);
        this.timeout=timeout??RefreshTimeout;
        this.cooldown=cooldown??RefreshCooldown;
        this.tick=tick??(()=>Environment.TickCount64);
        if(this.cooldown<TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(cooldown));
        if(this.timeout<=TimeSpan.Zero||this.timeout>RefreshTimeout)throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    internal AntigravityUsageSnapshot Snapshot()
    {
        lock(gate)
        {
            if(snapshot.Status!=AntigravityUsageStatus.Ready||snapshot.Updated is not { } last)return snapshot;
            var at=now();
            return at-last>FreshFor||at<last||snapshot.Groups.SelectMany(g=>g.Windows).Any(w=>
                w.Reset is { } reset&&reset<=at||w.BlockedUntil is { } blocked&&blocked<=at)?
                snapshot with{Status=AntigravityUsageStatus.Stale,Issue=AntigravityUsageIssue.Expired}:snapshot;
        }
    }

    // Only the explicit opt-in flow may call Enable; passing null disables
    // and clears all quota data. Reconfiguration invalidates pending writes.
    internal void Enable(AntigravityCliTrust? approved)
    {
        CancellationTokenSource? cancel;
        lock(gate)
        {
            if(disposed)return;
            trust=approved;generation++;cancel=active;lastStarted=null;
            snapshot=approved==null?new(AntigravityUsageStatus.Disabled,AntigravityUsageIssue.None,[],null):
                approved.Valid?new(AntigravityUsageStatus.Unavailable,AntigravityUsageIssue.None,[],null):
                    new(AntigravityUsageStatus.RequiresVerification,AntigravityUsageIssue.Unverified,[],null);
        }
        Cancel(cancel);Raise();
    }

    static void Cancel(CancellationTokenSource? c)
    {try{c?.Cancel();}catch(ObjectDisposedException){}catch(AggregateException){}}
    void Raise(){try{Changed?.Invoke();}catch(Exception){}}
    static AntigravityUsageSnapshot Empty(AntigravityUsageStatus status,AntigravityUsageIssue issue)=>new(status,issue,[],null);

    internal async Task<AntigravityUsageSnapshot> RefreshAsync(CancellationToken token=default)
    {
        AntigravityCliTrust approved;
        CancellationTokenSource request;
        AntigravityUsageSnapshot prior;
        long revision;
        lock(gate)
        {
            if(disposed||trust==null||!trust.Valid)return snapshot;
            if(active!=null)return snapshot with{Issue=AntigravityUsageIssue.Busy};
            long started=tick();
            if(lastStarted is long last&&started-last<cooldown.TotalMilliseconds)return Snapshot() with{Issue=AntigravityUsageIssue.Cooldown};
            lastStarted=started;
            approved=trust;revision=generation;prior=snapshot;
            active=request=CancellationTokenSource.CreateLinkedTokenSource(token);
            request.CancelAfter(timeout);
            // Do not display old quota as newly loaded while probing.
            snapshot=new(AntigravityUsageStatus.Loading,AntigravityUsageIssue.None,[],null);
        }
        Raise();
        bool authConfirmed=false;
        AntigravityUsageSnapshot Failure(AntigravityUsageIssue issue,bool keep)
        {
            // Previous values are *last observation*, not verified current
            // account. Known logout/version/path change always clears them.
            return keep&&prior.Updated.HasValue&&prior.Groups.Count>0?
                prior with{Status=AntigravityUsageStatus.Stale,Issue=issue}:
                Empty(AntigravityUsageStatus.Unavailable,issue);
        }
        AntigravityUsageIssue Map(AntigravityRunError error)=>error switch
        {
            AntigravityRunError.OutputLimit=>AntigravityUsageIssue.OutputLimit,
            AntigravityRunError.Timeout=>AntigravityUsageIssue.Timeout,
            AntigravityRunError.Cancelled when request.IsCancellationRequested&&!token.IsCancellationRequested=>AntigravityUsageIssue.Timeout,
            AntigravityRunError.Cancelled=>AntigravityUsageIssue.Cancelled,
            AntigravityRunError.CleanupUncertain=>AntigravityUsageIssue.CleanupUncertain,
            AntigravityRunError.Untrusted=>AntigravityUsageIssue.Unverified,
            AntigravityRunError.NotInstalled=>AntigravityUsageIssue.NotInstalled,
            _=>AntigravityUsageIssue.CommandFailed
        };
        AntigravityUsageSnapshot result=Empty(AntigravityUsageStatus.Unavailable,AntigravityUsageIssue.CommandFailed);
        async Task<AntigravityUsageSnapshot> Fetch()
        {
            request.Token.ThrowIfCancellationRequested();
            var opened=await runner.OpenAsync(approved,request.Token).ConfigureAwait(false);
            using var session=opened.Session;
            if(session==null||opened.Error!=AntigravityRunError.None)
                return opened.Error switch
                {
                    AntigravityRunError.NotInstalled=>Empty(AntigravityUsageStatus.NotInstalled,AntigravityUsageIssue.NotInstalled),
                    AntigravityRunError.Untrusted=>Empty(AntigravityUsageStatus.RequiresVerification,AntigravityUsageIssue.Unverified),
                    _=>Failure(Map(opened.Error),false)
                };
            int received=0;
            async Task<AntigravityCommandResult> ReadCommand(AntigravityCommand command)
            {
                var response=await session.RunAsync(command,request.Token).ConfigureAwait(false);
                if(response.Output.Length>AntigravityUsageParser.MaximumOutput-received)
                    return AntigravityCommandResult.Fail(AntigravityRunError.OutputLimit);
                received+=response.Output.Length;
                return response;
            }
            var version=await ReadCommand(AntigravityCommand.Version).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            if(version.Error!=AntigravityRunError.None)return Failure(Map(version.Error),false);
            if(version.ExitCode!=0)return Empty(AntigravityUsageStatus.UnsupportedVersion,AntigravityUsageIssue.InvalidVersion);
            var parsed=AntigravityUsageParser.VersionOf(version.Output);
            if(parsed==null||!AntigravityUsageParser.Supports(parsed))
                return Empty(AntigravityUsageStatus.UnsupportedVersion,AntigravityUsageIssue.InvalidVersion);
            if(parsed!=approved.ExactVersion)return Empty(AntigravityUsageStatus.RequiresVerification,AntigravityUsageIssue.VersionChanged);

            var status=await ReadCommand(AntigravityCommand.LoginStatus).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            // The documented --status exit code is the only auth evidence;
            // stdout/stderr may contain private identity, so never parse it.
            if(status.Error!=AntigravityRunError.None)return Failure(Map(status.Error),false);
            if(status.ExitCode==1)return Empty(AntigravityUsageStatus.NotSignedIn,AntigravityUsageIssue.NotSignedIn);
            if(status.ExitCode!=0)return Empty(AntigravityUsageStatus.Unavailable,AntigravityUsageIssue.AuthUnavailable);
            authConfirmed=true;
            var output=await ReadCommand(AntigravityCommand.UsageJson).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            if(output.Error!=AntigravityRunError.None)return Failure(Map(output.Error),true);
            if(output.ExitCode!=0)return Failure(AntigravityUsageIssue.CommandFailed,true);
            var data=AntigravityUsageParser.Parse(output.Output);
            return data.Status switch
            {
                AntigravityParseStatus.Success=>new(AntigravityUsageStatus.Ready,AntigravityUsageIssue.None,data.Groups,now()),
                AntigravityParseStatus.NoQuota=>Empty(AntigravityUsageStatus.NoQuota,AntigravityUsageIssue.NoQuota),
                _=>Failure(AntigravityUsageIssue.InvalidResponse,true)
            };
        }
        try
        {
            // Open and run entirely off the dispatcher, even when the runner's
            // initial file metadata/hash operations complete synchronously.
            result=await Task.Run(Fetch).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
        }
        catch(OperationCanceledException)
        {result=Failure(token.IsCancellationRequested?AntigravityUsageIssue.Cancelled:AntigravityUsageIssue.Timeout,authConfirmed);}
        catch(Exception){result=Failure(AntigravityUsageIssue.CommandFailed,authConfirmed);}
        finally
        {
            lock(gate)
            {
                if(ReferenceEquals(active,request))active=null;
                if(!disposed&&generation==revision)snapshot=result;
            }
            request.Dispose();Raise();
        }
        return Snapshot();
    }

    public void Dispose()
    {
        CancellationTokenSource? cancel;
        lock(gate)
        {
            if(disposed)return;
            disposed=true;generation++;trust=null;cancel=active;
            snapshot=Empty(AntigravityUsageStatus.Disabled,AntigravityUsageIssue.None);
        }
        Cancel(cancel);
    }
}
