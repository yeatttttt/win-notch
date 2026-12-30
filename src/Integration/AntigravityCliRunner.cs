using System.Linq;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace WinNotch.Integration;

// A future opt-in flow must obtain this approval for an exact, trusted
// user-selected binary AFTER noninteractive signed-in/out/revoked testing.
// No approval is generated from provider selection, config scanning, PATH or
// a version string alone. Today this class is not wired to the registry/UI.
internal sealed record AntigravityCliTrust(string Executable,Version ExactVersion,string Sha256,bool VerifiedNoninteractive)
{
    internal bool Valid=>VerifiedNoninteractive&&AntigravityUsageParser.Supports(ExactVersion)&&
        Sha256 is {Length:64}&&Sha256.All(Uri.IsHexDigit)&&PathAllowed(Executable);

    internal static bool PathAllowed(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||path.Length>1024||path.Any(char.IsControl)||
            !Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||
            !string.Equals(Path.GetFileName(path),"agy.exe",StringComparison.OrdinalIgnoreCase))return false;
        try {return string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase);}
        catch(Exception ex) when(ex is ArgumentException or NotSupportedException or IOException){return false;}
    }
}

internal enum AntigravityCommand { Version,LoginStatus,UsageJson }
internal enum AntigravityRunError { None,Unavailable,NotInstalled,Untrusted,Timeout,OutputLimit,Cancelled,CleanupUncertain }
internal sealed record AntigravityCommandResult(AntigravityRunError Error,int? ExitCode,byte[] Output)
{
    internal static AntigravityCommandResult Fail(AntigravityRunError error)=>new(error,null,[]);
}
internal sealed record AntigravityOpenResult(AntigravityRunError Error,IAntigravityCliSession? Session);
internal interface IAntigravityCliRunner
{
    Task<AntigravityOpenResult> OpenAsync(AntigravityCliTrust trust,CancellationToken token);
}
internal interface IAntigravityCliSession : IDisposable
{
    Task<AntigravityCommandResult> RunAsync(AntigravityCommand command,CancellationToken token);
}

// One explicit local executable, three fixed commands, no shell (no --prompt,
// login without --status, update, MCP, home/profile override, token discovery).
internal sealed class PinnedAntigravityCliRunner : IAntigravityCliRunner
{
    static readonly SemaphoreSlim ChildGate=new(1,1);
    static int cleanupUncertain;
    internal static string[] Arguments(AntigravityCommand command)=>command switch
    {
        AntigravityCommand.Version=>["--version"],
        AntigravityCommand.LoginStatus=>["login","--status"],
        AntigravityCommand.UsageJson=>["usage","--json"],
        _=>throw new ArgumentOutOfRangeException(nameof(command))
    };

    // Refuse UNC/remote/removable paths and reparse points. Open with no
    // write/delete sharing; keep executable bytes pinned until all children
    // have exited, to prevent replacement between the check and execution.
    internal static bool LocalPath(string path)
    {
        if(!AntigravityCliTrust.PathAllowed(path))return false;
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)return false;
        string? part=path;
        while(part!=null)
        {
            if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)return false;
            part=Path.GetDirectoryName(part);
        }
        return true;
    }

    public async Task<AntigravityOpenResult> OpenAsync(AntigravityCliTrust trust,CancellationToken token)
    {
        if(!trust.Valid)return new(AntigravityRunError.Untrusted,null);
        FileStream? pinned=null;
        DirectoryInfo? scratch=null;
        try
        {
            token.ThrowIfCancellationRequested();
            if(!LocalPath(trust.Executable))return new(AntigravityRunError.Untrusted,null);
            pinned=new FileStream(trust.Executable,FileMode.Open,FileAccess.Read,FileShare.Read,
                65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
            var fingerprint=Convert.ToHexString(await SHA256.HashDataAsync(pinned,token).ConfigureAwait(false));
            if(!string.Equals(fingerprint,trust.Sha256,StringComparison.OrdinalIgnoreCase))
                return new(AntigravityRunError.Untrusted,null);
            token.ThrowIfCancellationRequested();
            scratch=Directory.CreateTempSubdirectory("WinNotch-agy-");
            var session=new Session(trust.Executable,trust.ExactVersion,pinned,scratch);
            pinned=null;scratch=null;
            return new(AntigravityRunError.None,session);
        }
        catch(FileNotFoundException){return new(AntigravityRunError.NotInstalled,null);}
        catch(DirectoryNotFoundException){return new(AntigravityRunError.NotInstalled,null);}
        catch(OperationCanceledException){return new(AntigravityRunError.Cancelled,null);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {return new(AntigravityRunError.Unavailable,null);}
        finally
        {
            pinned?.Dispose();
            // The folder is ours; do not recursively delete any files a
            // third-party CLI might write. Best-effort empty removal only.
            if(scratch!=null)RemoveEmpty(scratch);
        }
    }

    static void RemoveEmpty(DirectoryInfo folder)
    {try{folder.Delete();}catch(IOException){}catch(UnauthorizedAccessException){}}

    sealed class Session(string executable,Version exact,FileStream pinned,DirectoryInfo scratch):IAntigravityCliSession
    {
        int bytesRemaining=AntigravityUsageParser.MaximumOutput;
        int stage;
        bool disposed;
        public async Task<AntigravityCommandResult> RunAsync(AntigravityCommand command,CancellationToken token)
        {
            if(disposed||Volatile.Read(ref cleanupUncertain)!=0)
                return AntigravityCommandResult.Fail(AntigravityRunError.CleanupUncertain);
            try {await ChildGate.WaitAsync(token).ConfigureAwait(false);}
            catch(OperationCanceledException){return AntigravityCommandResult.Fail(AntigravityRunError.Cancelled);}
            try
            {
                if(disposed||Volatile.Read(ref cleanupUncertain)!=0)
                    return AntigravityCommandResult.Fail(AntigravityRunError.CleanupUncertain);
                if(Volatile.Read(ref bytesRemaining)<=0)return AntigravityCommandResult.Fail(AntigravityRunError.OutputLimit);
                if((int)command!=stage)return AntigravityCommandResult.Fail(AntigravityRunError.Untrusted);
                var result=await RunChild(command,token).ConfigureAwait(false);
                // Enforce the one-shot read-only protocol at the runner
                // boundary as well: no usage without exact version and auth.
                stage=result.Error==AntigravityRunError.None&&result.ExitCode==0&&
                    (command!=AntigravityCommand.Version||AntigravityUsageParser.VersionOf(result.Output)==exact)?stage+1:-1;
                return result;
            }
            finally{ChildGate.Release();}
        }

        async Task<AntigravityCommandResult> RunChild(AntigravityCommand command,CancellationToken token)
        {
            var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                WorkingDirectory=scratch.FullName};
            foreach(var argument in Arguments(command))start.ArgumentList.Add(argument);
            Process? child=null;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<byte[]>? stdout=null,stderr=null;
            Task? exit=null;
            int exceeded=0;
            AntigravityCommandResult result=AntigravityCommandResult.Fail(AntigravityRunError.Unavailable);
            async Task<byte[]> Drain(Stream source,bool keep)
            {
                using var output=new MemoryStream();
                var buffer=new byte[4096];
                while(true)
                {
                    int n=await source.ReadAsync(buffer,stop.Token).ConfigureAwait(false);
                    if(n==0)break;
                    if(Interlocked.Add(ref bytesRemaining,-n)<0)
                    {
                        Interlocked.Exchange(ref exceeded,1);stop.Cancel();throw new OperationCanceledException(stop.Token);
                    }
                    if(keep)output.Write(buffer,0,n); // stderr is counted, never retained
                }
                return output.ToArray();
            }

            try
            {
                token.ThrowIfCancellationRequested();
                child=Process.Start(start);
                if(child==null)return result;
                // EOF from the start. Never accept a prompt, password, code
                // or any interactive fallback; never launch another program.
                child.StandardInput.Close();
                stdout=Drain(child.StandardOutput.BaseStream,command!=AntigravityCommand.LoginStatus);
                stderr=Drain(child.StandardError.BaseStream,false);
                exit=child.WaitForExitAsync();
                await Task.WhenAll(stdout,stderr,exit).WaitAsync(stop.Token).ConfigureAwait(false);
                result=new(AntigravityRunError.None,child.ExitCode,await stdout.ConfigureAwait(false));
            }
            catch(OperationCanceledException)
            {result=AntigravityCommandResult.Fail(Volatile.Read(ref exceeded)!=0?AntigravityRunError.OutputLimit:AntigravityRunError.Cancelled);}
            catch(Exception ex) when(ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {result=AntigravityCommandResult.Fail(AntigravityRunError.Unavailable);}
            finally
            {
                try {stop.Cancel();}catch(AggregateException){}
                if(child!=null)
                {
                    // Operate on this exact owned handle only, not processes
                    // by name and not the user's installed CLI instances.
                    try {if(!child.HasExited)child.Kill();}
                    catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                    try
                    {
                        await (exit??child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    }
                    catch(Exception)
                    {
                        // Bounded wait and fail closed for this process lifetime;
                        // never start a second child if termination is uncertain.
                        Interlocked.Exchange(ref cleanupUncertain,1);
                        result=AntigravityCommandResult.Fail(AntigravityRunError.CleanupUncertain);
                    }
                    child.Dispose();
                }
                // Streams are bounded and cancellation has been requested.
                // Observe completion, without logging any exception/output.
                static void Observe(Task? task)
                {if(task!=null)_=task.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);}
                Observe(stdout);Observe(stderr);
            }
            return result;
        }

        public void Dispose()
        {
            if(disposed)return;disposed=true;
            pinned.Dispose();RemoveEmpty(scratch);
        }
    }
}
