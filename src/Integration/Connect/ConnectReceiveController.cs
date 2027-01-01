using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using WinNotch.Connect.Helper;

namespace WinNotch.Integration.Connect;

// Built only for the explicit local candidate. Factory config is read without touching files or
// network; actual Receive creates the protected test workspace and starts a verified child.
internal sealed class ConnectReceiveController : IConnectReceiveController,IAsyncDisposable
{
    readonly string parent,helperRoot,manifestPath,manifestDigest,helperVersion,mode;
    readonly int leaseMs;
    readonly object gate=new();
    readonly SemaphoreSlim operations=new(1);
    readonly CancellationTokenSource shuttingDown=new();
    bool nativeFactsBlocked=false;
    ConnectSnapshot snapshot=new(ConnectReceiveState.Off,null,[],null,[]);
    ChildSession? session;
    CancellationTokenSource? activeSave;
    bool disposed;
    int stopPending,discardPending;
    internal ConnectReceiveController(string parent,string helperRoot,string manifestPath,string manifestDigest,string helperVersion,string mode,int leaseMs=120_000)
    {if(leaseMs is <500 or >120_000)throw new ArgumentOutOfRangeException(nameof(leaseMs));this.parent=parent;this.helperRoot=helperRoot;this.manifestPath=manifestPath;this.manifestDigest=manifestDigest;this.helperVersion=helperVersion;this.mode=mode;this.leaseMs=leaseMs;}
    public ConnectSnapshot Snapshot{get{lock(gate)return snapshot;}}
    internal (int Pid,long StartTicks)? HelperIdentityForProof{get{lock(gate)return session?.Identity;}}
    internal HelperPackageManifest.Verified? HelperPackageForProof{get{lock(gate)return session?.Package;}}
    internal string? LastCleanupForProof{get;private set;}
    public event Action<ConnectSnapshot>? Changed;

    internal static ConnectReceiveController? FromExplicitEnvironment()
    {
        if(Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_LOCAL_CANDIDATE")!="1")return null;
        string? parent=Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_PARENT"),helper=Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_HELPER_ROOT"),
            manifest=Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_MANIFEST"),digest=Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_MANIFEST_SHA256"),
            version=Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_HELPER_VERSION");
        string mode=Environment.GetEnvironmentVariable("WINNOTCH_CONNECT_MODE")??"loopback";
        if(parent==null||helper==null||manifest==null||digest==null||version==null||mode is not("loopback" or "private"))return null;
#if !CONNECT_LAN_CANDIDATE
        if(mode!="loopback")return null;
#endif
        return new(parent,helper,manifest,digest,version,mode);
    }

    void Publish(Func<ConnectSnapshot,ConnectSnapshot> update)
    {
        ConnectSnapshot next;
        lock(gate){snapshot=next=update(snapshot);}
        foreach(Action<ConnectSnapshot> observer in Changed?.GetInvocationList()??[])
            try{observer(next);}catch(Exception e) when(e is not OutOfMemoryException){}
    }
    void Error(string code)=>Publish(s=>s with{Error=code});
    static bool RecoveryBlocked(string? code)=>code is "recovery-blocked" or "package-cleanup-blocked" or "package-cleanup-locked";

    public Task RefreshInterfacesAsync(CancellationToken cancel=default)=>Task.Run(()=>RefreshCoreAsync(cancel));
    async Task RefreshCoreAsync(CancellationToken cancel)
    {
        using var operationCancel=CancellationTokenSource.CreateLinkedTokenSource(cancel,shuttingDown.Token);
        cancel=operationCancel.Token;
        await operations.WaitAsync(cancel);
        try
        {
            if(disposed||nativeFactsBlocked||RecoveryBlocked(Snapshot.Error)||Snapshot.State is not(ConnectReceiveState.Off or ConnectReceiveState.Error))return;
            IReadOnlyList<ConnectNicOption> options;string? refusal=null;
            if(mode=="loopback")options=[new("loopback","127.0.0.1","Local loopback test")];
            else
            {
#if CONNECT_LAN_CANDIDATE
                var native=Task.Run(()=>{
                    var facts=new WindowsConnectNicFacts().Read();
                    var list=new List<ConnectNicOption>();
                    foreach(var nic in facts)
                        try
                        {
                            var bound=LocalSendDiscovery.SelectPrivate(facts,nic.InterfaceId,nic.Address);
                            list.Add(new(bound.InterfaceId,bound.Address.ToString(),bound.Address.ToString()));
                        }
                        catch(InvalidDataException){}
                    return (Options:(IReadOnlyList<ConnectNicOption>)list,Refusal:list.Count==0?LocalSendDiscovery.RefusalCode(facts)??"interfaces-unavailable":null);
                });
                try{var result=await native.WaitAsync(TimeSpan.FromSeconds(2),cancel);options=result.Options;refusal=result.Refusal;}
                                catch
                {
                    if(!native.IsCompleted)
                    {
                        // Never start repeated native workers while an earlier COM/WMI call
                        // remains uncompleted. A finished normal refusal can be refreshed.
                        nativeFactsBlocked=true;
                        _ = native.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                    }
                    else _=native.Exception;
                    throw;
                }
#else
                options=[];refusal="interfaces-unavailable";
#endif
            }
            Publish(s=>s with{Interfaces=options,Error=refusal});
        }
        catch(Exception e) when(e is not OutOfMemoryException){Publish(s=>s with{Interfaces=[],Error=nativeFactsBlocked?"interfaces-restart-required":"interfaces-unavailable"});}
        finally{operations.Release();}
    }

    public Task StartAsync(ConnectNicOption selected,CancellationToken cancel=default)=>Task.Run(()=>StartCoreAsync(selected,cancel));
    async Task StartCoreAsync(ConnectNicOption selected,CancellationToken cancel)
    {
        using var operationCancel=CancellationTokenSource.CreateLinkedTokenSource(cancel,shuttingDown.Token);
        cancel=operationCancel.Token;
        await operations.WaitAsync(cancel);
        try
        {
            if(disposed||nativeFactsBlocked||Volatile.Read(ref stopPending)!=0||Volatile.Read(ref discardPending)!=0||session!=null||Snapshot.Ready.Count!=0||!Snapshot.Interfaces.Contains(selected)||
                Snapshot.State is not(ConnectReceiveState.Off or ConnectReceiveState.Error)||RecoveryBlocked(Snapshot.Error))return;
            Publish(s=>s with{State=ConnectReceiveState.Starting,Error=null,Offer=null});
            var config=await Task.Run(()=>{
                cancel.ThrowIfCancellationRequested();
                var verified=HelperPackageManifest.Verify(helperRoot,manifestPath,manifestDigest,helperVersion);
                cancel.ThrowIfCancellationRequested();
                var paths=OwnedReceiveWorkspace.PrepareSyntheticCandidateRootLocally(parent);
                var staged=HelperPackageManifest.StageVerified(verified,parent);
                return(verified:staged,paths);
            },cancel);
            var child=await ChildSession.StartAsync(this,config.verified,config.paths,selected,mode,leaseMs,cancel);
            lock(gate)session=child;
            Publish(s=>FromFrame(s,child.Ready) with{ExportFolder=config.paths.ExportRoot});
            child.StartReader();
        }
        catch(ChildExitUnverified uncertain)
        {
            lock(gate)session=uncertain.Child;
            Publish(s=>s with{State=ConnectReceiveState.Stopping,Error="recovery-blocked",Offer=null,ReceiveEndpoint=null,ReceiverFingerprint=null,LeaseExpiresAt=null});
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {Publish(s=>s with{State=ConnectReceiveState.Error,Error=e is PortInUseException?"port-in-use":e is InvalidDataException?"recovery-blocked":"start-refused",Offer=null});}
        finally{operations.Release();}
    }

    public Task DecideAsync(string offerId,IReadOnlyList<string> selectedIds,CancellationToken cancel=default)
    {
        var selected=selectedIds?.ToArray();
        return Task.Run(()=>CommandAsync("decision",offerId:selected==null?null:offerId,selected:selected,cancel:cancel));
    }
    public Task SaveAsync(string fileId,string chosenPath,CancellationToken cancel=default)
        =>Task.Run(()=>CommandAsync("save",fileId:fileId,chosenPath:chosenPath,cancel:cancel));
    public Task StopAsync(CancellationToken cancel=default)
    {
        Interlocked.Increment(ref stopPending);CancelSave();
        return Task.Run(async()=>{try{await CommandAsync("stop",cancel:CancellationToken.None);}
            finally{Interlocked.Decrement(ref stopPending);}});
    }
    public Task DiscardAsync(CancellationToken cancel=default)
    {
        Interlocked.Increment(ref discardPending);CancelSave();
        return Task.Run(async()=>{try{await CommandAsync("discard",cancel:cancel);}
            finally{Interlocked.Decrement(ref discardPending);}});
    }

    void CancelSave(){lock(gate){activeSave?.Cancel();}}
    async Task CommandAsync(string kind,string? offerId=null,string[]? selected=null,string? fileId=null,string? chosenPath=null,CancellationToken cancel=default)
    {
        using var operationCancel=CancellationTokenSource.CreateLinkedTokenSource(cancel,shuttingDown.Token);
        cancel=operationCancel.Token;
        await operations.WaitAsync(cancel);
        CancellationTokenSource? save=null;
        try
        {
            ChildSession? child;lock(gate)child=session;
            if(disposed||child==null)return;
            var current=Snapshot;
            if(kind=="decision"&&(current.Offer==null||current.Offer.OfferId!=offerId||current.State!=ConnectReceiveState.Receiving))
            {Error("stale-offer");return;}
            if(kind=="save")
            {
                if(chosenPath==null||current.ExportFolder==null||!current.Ready.Any(f=>f.Id==fileId))
                {Error("save-refused");return;}
                await Task.Run(()=>OwnedReceiveWorkspace.ValidatePrivateExportParent(current.ExportFolder,Path.GetDirectoryName(chosenPath)??""),cancel);
                lock(gate)
                {
                    if(Volatile.Read(ref stopPending)!=0||Volatile.Read(ref discardPending)!=0)return;
                    activeSave=save=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                }
            }
            if(kind=="stop")Publish(s=>s with{State=ConnectReceiveState.Stopping,Offer=null});
            await child.RequestAsync(new(kind,RequestId:Guid.NewGuid().ToString("N"),OfferId:offerId,
                Selected:selected,FileId:fileId,SavePath:chosenPath),save?.Token??cancel);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            if(kind=="stop")
            {
                ChildSession? failed;lock(gate)failed=session;
                if(failed!=null)
                {
                    try{await failed.DisposeAsync();}
                    catch(Exception closeError) when(closeError is not OutOfMemoryException){}
                    if(failed.TerminalOff&&failed.ExitedCleanly)return;
                    if(!failed.ExitVerified)
                    {Publish(s=>s with{State=ConnectReceiveState.Stopping,Error="recovery-blocked",Offer=null,ReceiveEndpoint=null,ReceiverFingerprint=null,LeaseExpiresAt=null});return;}
                }
                if(failed==null&&(Snapshot.State==ConnectReceiveState.Off||RecoveryBlocked(Snapshot.Error)))return;
                Publish(s=>s with{State=ConnectReceiveState.Error,Error=failed?.RecoveryError??"recovery-blocked",Offer=null,ReceiveEndpoint=null,ReceiverFingerprint=null,LeaseExpiresAt=null});
            }
            else Error(kind=="save"?"save-refused":"command-refused");
        }
        finally
        {
            if(save!=null){lock(gate){if(ReferenceEquals(activeSave,save))activeSave=null;}save.Dispose();}
            operations.Release();
        }
    }

    static ConnectFile FileDto(ConnectWireFile file)=>new(file.Id,file.Name,file.Size,file.Sha256);
    static ConnectSnapshot FromFrame(ConnectSnapshot current,ConnectFrame frame)
    {
        if(frame.Kind=="offer"&&frame.OfferId!=null&&frame.Alias!=null&&frame.Peer!=null&&frame.Fingerprint!=null&&frame.Files!=null)
            return current with{Offer=new(frame.OfferId,frame.Alias,frame.Peer,frame.Fingerprint,frame.Files.Select(FileDto).ToArray())};
        if(frame.Kind is "ready" or "state" or "result")
        {
            if(!Enum.TryParse<ConnectReceiveState>(frame.State,out var state)||!Enum.IsDefined(state))state=ConnectReceiveState.Error;
            if(state==ConnectReceiveState.Off)state=ConnectReceiveState.Stopping; // terminal Off only after verified child exit
            var offer=current.Offer?.OfferId==frame.OfferId?current.Offer:null;
            return current with{State=state,Error=frame.Error==null&&frame.Files is{Length:>0}&&current.Error=="saved-source-retained"?current.Error:frame.Error,Offer=offer,
                Ready=frame.Files?.Select(FileDto).ToArray()??[],LeaseExpiresAt=frame.LeaseExpiresAt,
                ReceiveEndpoint=frame.Endpoint,ReceiverFingerprint=frame.Fingerprint};
        }
        return current;
    }
    void Receive(ChildSession child,ConnectFrame frame)
    {
        lock(gate){if(!ReferenceEquals(session,child))return;}
        Publish(s=>FromFrame(s,frame));
    }
    void Ended(ChildSession child)
    {
        bool wasCurrent;
        lock(gate){wasCurrent=ReferenceEquals(session,child);if(wasCurrent){LastCleanupForProof=$"exit={child.ExitCodeForProof};off={child.TerminalOff};cleanup={child.CleanupOutcome};detail={child.CleanupDetailForProof}";if(child.ExitVerified)session=null;}}
        if(!wasCurrent)return;
        Publish(s=>s with{State=!child.ExitVerified?ConnectReceiveState.Stopping:child.TerminalOff&&child.ExitedCleanly?ConnectReceiveState.Off:ConnectReceiveState.Error,
            Error=child.TerminalOff&&child.ExitedCleanly?s.Error:child.RecoveryError,Offer=null,Ready=[],ReceiveEndpoint=null,ReceiverFingerprint=null,LeaseExpiresAt=null});
    }

    public ValueTask DisposeAsync(){shuttingDown.Cancel();CancelSave();return new(Task.Run(DisposeCoreAsync));}
    async Task DisposeCoreAsync()
    {
        CancelSave();
        await operations.WaitAsync();
        try
        {
            if(disposed)return;disposed=true;
            ChildSession? child;lock(gate){child=session;session=null;}
            if(child!=null)await child.DisposeAsync(); // EOF preserves any unsaved accepted bytes
        }
        finally{operations.Release();}
    }

    sealed class PortInUseException:Exception {}
    sealed class StartRefusedException:Exception {}
    sealed class ChildExitUnverified(ChildSession child,Exception? cause=null):Exception("exact helper exit not verified",cause)
    {internal ChildSession Child=>child;}

    sealed class ChildSession : IAsyncDisposable
    {
        readonly ConnectReceiveController owner;
        readonly NamedPipeServerStream pipe;
        readonly Process child;
        internal HelperPackageManifest.Verified Package{get;}
        readonly CancellationTokenSource lifetime=new();
        readonly SemaphoreSlim writer=new(1);
        readonly object gate=new();
        TaskCompletionSource<ConnectFrame>? pending;
        string? pendingId;
        Task? reader;
        readonly object closeGate=new();
        Task? closeCompletion;
        internal ConnectFrame Ready{get;private set;}=null!;
        internal (int Pid,long StartTicks) Identity=>(child.Id,child.StartTime.ToUniversalTime().Ticks);
        internal bool TerminalOff{get;private set;}
        internal bool ExitedCleanly{get;private set;}
        internal bool ExitVerified{get;private set;}
        internal bool PackageRemoved{get;private set;}
        internal int? ExitCodeForProof{get;private set;}
        internal string? CleanupDetailForProof{get;private set;}
        internal HelperPackageManifest.StageCleanupOutcome CleanupOutcome{get;private set;}=HelperPackageManifest.StageCleanupOutcome.NotOwned;
        internal string RecoveryError=>!ExitVerified||PackageRemoved?"recovery-blocked":CleanupOutcome==HelperPackageManifest.StageCleanupOutcome.LockedBeforeMutation?"package-cleanup-locked":"package-cleanup-blocked";
        ChildSession(ConnectReceiveController owner,NamedPipeServerStream pipe,Process child,HelperPackageManifest.Verified package)
        {this.owner=owner;this.pipe=pipe;this.child=child;Package=package;}

        internal static async Task<ChildSession> StartAsync(ConnectReceiveController owner,HelperPackageManifest.Verified verified,
            OwnedReceiveWorkspace.CandidatePaths paths,ConnectNicOption selected,string mode,int leaseMs,CancellationToken cancel)
        {
            NamedPipeServerStream? pipe=null;
            Process? child=null;
            ChildSession? current=null;
            try
            {
                cancel.ThrowIfCancellationRequested();
                if(verified.StageRoot==null)throw new InvalidDataException("protected helper stage required");
                string name=ParentOwnedPipe.NewName();pipe=ParentOwnedPipe.Server(name);
                HelperPackageManifest.ValidateTrustedBase(verified.StageRoot);
                _=HelperPackageManifest.Verify(verified.Root,verified.ManifestPath,verified.Digest,verified.Version);
                cancel.ThrowIfCancellationRequested();
                var info=new ProcessStartInfo(verified.Exe){UseShellExecute=false,CreateNoWindow=true,
                    WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=verified.Root};
                // self-contained child: strip all inherited startup hooks, profiler, hosting, PATH
                // and proxy variables. Minimal OS/temp values only; no selected filenames/keys on argv.
                info.Environment.Clear();
                string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                info.Environment["SystemRoot"]=windows;info.Environment["WINDIR"]=windows;
                string temp=Path.GetTempPath();info.Environment["TEMP"]=temp;info.Environment["TMP"]=temp;
                info.ArgumentList.Add("--parent-owned-connect");info.ArgumentList.Add(name);
                info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                child=Process.Start(info)??throw new InvalidOperationException("helper start failed");
                current=new(owner,pipe,child,verified);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                await pipe.WaitForConnectionAsync(deadline.Token);
                if(!await ParentOwnedPipe.ParentHandshakeAsync(pipe,child.Id,deadline.Token))throw new InvalidOperationException("helper handshake");
                await ConnectControlWire.WriteAsync(pipe,new("start",Root:paths.Root,Mode:mode,
                    InterfaceId:selected.Id,Address:selected.Address,LeaseMs:leaseMs),deadline.Token);
                current.Ready=await ConnectControlWire.ReadAsync(pipe,deadline.Token)??throw new StartRefusedException();
                if(current.Ready.Kind=="startup-error"&&current.Ready.Error=="port-in-use")throw new PortInUseException();
                if(current.Ready.Kind!="ready"||current.Ready.Root!=paths.Root||current.Ready.State!="Receiving"||
                    current.Ready.Endpoint==null||current.Ready.Fingerprint==null)throw new InvalidDataException("invalid receiver readiness");
                return current;
            }
            catch
            {
                if(current!=null)
                {
                    try{await current.DisposeAsync();}
                    catch(Exception closeError) when(closeError is not OutOfMemoryException)
                    {
                        if(!current.ExitVerified)throw new ChildExitUnverified(current,closeError);
                        throw new InvalidDataException("helper cleanup not verified",closeError);
                    }
                    if(!current.ExitVerified)throw new ChildExitUnverified(current);
                    if(!current.PackageRemoved)throw new InvalidDataException("helper stage remains");
                }
                else
                {
                    pipe?.Dispose();
                    if(child==null)
                    {
                        if(!HelperPackageManifest.CleanupStaged(verified)||!PackageAbsent(verified))throw new InvalidDataException("helper stage remains");
                    }
                    else child.Dispose();
                }
                throw;
            }
        }

        internal void StartReader()=>reader=ReadLoop();
        async Task ReadLoop()
        {
            try
            {
                while(!lifetime.IsCancellationRequested)
                {
                    var frame=await ConnectControlWire.ReadAsync(pipe,lifetime.Token);
                    if(frame==null)break;
                    if(frame.State=="Off")TerminalOff=true;
                    owner.Receive(this,frame);
                    if(frame.Kind=="result")
                        lock(gate){if(frame.RequestId==pendingId)pending?.TrySetResult(frame);}
                }
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException){}
            finally
            {
                lock(gate)pending?.TrySetCanceled();
                try{await CloseProcessAsync();}
                finally{owner.Ended(this);}
            }
        }

        internal async Task RequestAsync(ConnectFrame frame,CancellationToken cancel)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel,lifetime.Token);
            timeout.CancelAfter(frame.Kind=="save"?TimeSpan.FromMinutes(2):TimeSpan.FromSeconds(10));
            var response=new TaskCompletionSource<ConnectFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock(gate){if(pending!=null)throw new InvalidOperationException("command busy");pending=response;pendingId=frame.RequestId;}
            try
            {
                await writer.WaitAsync(timeout.Token);
                try{await ConnectControlWire.WriteAsync(pipe,frame,timeout.Token);}
                finally{writer.Release();}
                await response.Task.WaitAsync(timeout.Token);
            }
            finally{lock(gate){if(ReferenceEquals(pending,response)){pending=null;pendingId=null;}}}
        }
        static bool PackageAbsent(HelperPackageManifest.Verified package)
        {
            try{if(package.StageRoot==null)return false;_=File.GetAttributes(package.StageRoot);return false;}
            catch(FileNotFoundException){return true;}catch(DirectoryNotFoundException){return true;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
        }
        Task CloseProcessAsync(){lock(closeGate)return closeCompletion??=CloseProcessCoreAsync();}
        async Task CloseProcessCoreAsync()
        {
            lifetime.Cancel();pipe.Dispose();
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
                try{await child.WaitForExitAsync(deadline.Token);}
                catch(OperationCanceledException)
                {
                    if(!child.HasExited)child.Kill(entireProcessTree:false);
                    using var killed=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await child.WaitForExitAsync(killed.Token);
                }
                ExitVerified=child.HasExited;
                if(ExitVerified){ExitCodeForProof=child.ExitCode;CleanupOutcome=await HelperPackageManifest.CleanupStagedAfterExitAsync(Package,detail=>CleanupDetailForProof=detail);}
                PackageRemoved=ExitVerified&&CleanupOutcome==HelperPackageManifest.StageCleanupOutcome.Removed&&PackageAbsent(Package);
                ExitedCleanly=ExitVerified&&child.ExitCode==0&&PackageRemoved;
            }
            finally{child.Dispose();lifetime.Dispose();}
        }
        public async ValueTask DisposeAsync()
        {
            await CloseProcessAsync();
            if(reader!=null)try{await reader;}catch(OperationCanceledException){}
        }
    }
}
