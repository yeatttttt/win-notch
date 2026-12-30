using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinNotch.Connect.Helper;

// No production call site yet. Trust boundary is current user + exact process IDs from the OS,
// not a secret command-line pipe name. Same-user process injection is not a security boundary.
// Only the child process launched by this parent is ever terminated on bounded teardown.
internal static class ParentOwnedPipe
{
    const string Prefix="WinNotch.Connect.";
    internal static readonly TimeSpan HandshakeTimeout=TimeSpan.FromSeconds(4), StopTimeout=TimeSpan.FromSeconds(3);
    const byte Stop=0x53,Acknowledged=0x41;
    const int NonceLength=32;
    static readonly byte[] Domain=Encoding.ASCII.GetBytes("WinNotch.Connect.Pipe.v1:child");

    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint processId);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint processId);

    internal static string NewName()=>Prefix+Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal static bool ValidName(string? value)=>value?.Length==Prefix.Length+64&&
        value.StartsWith(Prefix,StringComparison.Ordinal)&&value.AsSpan(Prefix.Length).ToArray().All(Uri.IsHexDigit);

    internal static NamedPipeServerStream Server(string name)
    {
        if(!ValidName(name))throw new ArgumentException("invalid pipe name");
        // .NET 10 CurrentUserOnly checks token Owner rather than actual User SID; an
        // elevated token owner can be a group. Pin the real user in an explicit protected DACL.
        using var identity=WindowsIdentity.GetCurrent();
        var user=identity.User??throw new UnauthorizedAccessException("current user SID unavailable");
        var acl=new PipeSecurity();
        acl.SetOwner(user);
        acl.SetAccessRuleProtection(isProtected:true,preserveInheritance:false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,4096,4096,acl,HandleInheritability.None);
    }
    internal static NamedPipeClientStream Client(string name)
    {
        if(!ValidName(name))throw new ArgumentException("invalid pipe name");
        return new(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
    }

    internal static bool ExactChild(NamedPipeServerStream pipe,int expectedPid)
        =>expectedPid>0&&GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid)&&pid==(uint)expectedPid;
    internal static bool ExactParent(NamedPipeClientStream pipe,int expectedPid)
    {
        if(expectedPid<=0||!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid)||pid!=(uint)expectedPid)return false;
        using var identity=WindowsIdentity.GetCurrent();
        return identity.User is { } user&&user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
    }

    // A nonce proves protocol liveness after the OS has authenticated the exact process pair.
    // It is not a substitute for OS identity binding or a reusable authentication secret.
    static byte[] Proof(ReadOnlySpan<byte> nonce)
    {
        Span<byte> data=stackalloc byte[Domain.Length+NonceLength];
        Domain.CopyTo(data);
        nonce.CopyTo(data[Domain.Length..]);
        return SHA256.HashData(data);
    }

    internal static async Task<bool> ParentHandshakeAsync(NamedPipeServerStream pipe,int expectedPid,CancellationToken cancel)
    {
        if(!ExactChild(pipe,expectedPid))return false;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(HandshakeTimeout);
        byte[] nonce=RandomNumberGenerator.GetBytes(NonceLength),answer=new byte[NonceLength];
        try
        {
            await pipe.WriteAsync(nonce.AsMemory(),deadline.Token).ConfigureAwait(false);
            await pipe.FlushAsync(deadline.Token).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(answer.AsMemory(),deadline.Token).ConfigureAwait(false);
            return CryptographicOperations.FixedTimeEquals(answer,Proof(nonce));
        }
        finally{CryptographicOperations.ZeroMemory(nonce);CryptographicOperations.ZeroMemory(answer);}
    }

    internal static async Task<NamedPipeClientStream?> ConnectChildAsync(string name,int parentPid)
    {
        var pipe=Client(name);
        try
        {
            using var handshake=new CancellationTokenSource(HandshakeTimeout);
            await pipe.ConnectAsync(handshake.Token).ConfigureAwait(false);
            if(!ExactParent(pipe,parentPid)){pipe.Dispose();return null;}
            byte[] nonce=new byte[NonceLength];
            try
            {
                await pipe.ReadExactlyAsync(nonce.AsMemory(),handshake.Token).ConfigureAwait(false);
                var proof=Proof(nonce);
                try
                {
                    await pipe.WriteAsync(proof.AsMemory(),handshake.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(handshake.Token).ConfigureAwait(false);
                }
                finally{CryptographicOperations.ZeroMemory(proof);}
            }
            finally{CryptographicOperations.ZeroMemory(nonce);}
            return pipe;
        }
        catch{pipe.Dispose();throw;}
    }

    internal static async Task<int> RunChildAsync(string name,int parentPid)
    {
        using var pipe=await ConnectChildAsync(name,parentPid).ConfigureAwait(false);
        if(pipe==null)return 4;
        // No polling, timer or listener. A blocking asynchronous read exits when the parent closes
        // or disconnects. All subsequent commands are fixed-size and unknown commands fail closed.
        byte[] command=new byte[1];
        int read=await pipe.ReadAsync(command.AsMemory()).ConfigureAwait(false);
        if(read==0)return 0;
        if(read!=1||command[0]!=Stop)return 5;
        using var stop=new CancellationTokenSource(StopTimeout);
        command[0]=Acknowledged;
        await pipe.WriteAsync(command.AsMemory(),stop.Token).ConfigureAwait(false);
        await pipe.FlushAsync(stop.Token).ConfigureAwait(false);
        return 0;
    }

    internal sealed class ParentSession : IAsyncDisposable
    {
        readonly Process child;
        readonly NamedPipeServerStream pipe;
        readonly SemaphoreSlim transition=new(1);
        bool disposed;
        internal int ChildPid=>child.Id;
        internal bool HasExited=>child.HasExited;
        internal int ExitCode=>child.ExitCode;
        ParentSession(Process child,NamedPipeServerStream pipe){this.child=child;this.pipe=pipe;}

        // Future parent must call only with an independently verified installed helper path.
        // This dormant seam never searches PATH, no shell, no secrets on argv or stdout.
        internal static async Task<ParentSession> StartAsync(string verifiedHelperPath,CancellationToken cancel=default)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Path.IsPathFullyQualified(verifiedHelperPath)||!File.Exists(verifiedHelperPath))
                throw new ArgumentException("absolute verified helper required");
            string name=NewName();
            var pipe=Server(name);
            Process? child=null;
            try
            {
                var start=new ProcessStartInfo(verifiedHelperPath){UseShellExecute=false,CreateNoWindow=true,
                    WindowStyle=ProcessWindowStyle.Hidden};
                start.ArgumentList.Add("--parent-owned");
                start.ArgumentList.Add(name);
                start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                child=Process.Start(start)??throw new InvalidOperationException("helper start failed");
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                deadline.CancelAfter(HandshakeTimeout);
                await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
                if(!await ParentHandshakeAsync(pipe,child.Id,deadline.Token).ConfigureAwait(false))
                    throw new InvalidOperationException("helper process handshake rejected");
                return new(child,pipe);
            }
            catch
            {
                pipe.Dispose();
                if(child!=null){try{await EnsureExited(child).ConfigureAwait(false);}finally{child.Dispose();}}
                throw;
            }
        }

        // Graceful stop with bounded ACK and process exit. If the child is unresponsive we close
        // the connection and terminate only our own launched Process object, not a PID lookup.
        internal async Task<bool> StopAsync(CancellationToken cancel=default)
        {
            await transition.WaitAsync().ConfigureAwait(false);
            try{return await StopLockedAsync(cancel).ConfigureAwait(false);}
            finally{transition.Release();}
        }
        async Task<bool> StopLockedAsync(CancellationToken cancel)
        {
            if(disposed)return false;
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(StopTimeout);
            bool acknowledged=false;
            try
            {
                await pipe.WriteAsync(new byte[]{Stop},deadline.Token).ConfigureAwait(false);
                await pipe.FlushAsync(deadline.Token).ConfigureAwait(false);
                byte[] ack=new byte[1];
                await pipe.ReadExactlyAsync(ack.AsMemory(),deadline.Token).ConfigureAwait(false);
                acknowledged=ack[0]==Acknowledged;
                await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                return acknowledged&&child.ExitCode==0;
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or InvalidOperationException){return false;}
            finally{pipe.Dispose();await EnsureExited(child).ConfigureAwait(false);}
        }

        // Synthetic tests simulate parent death by closing the sole noninheritable pipe handle;
        // the future real parent process exit closes it automatically.
        internal async Task<bool> DisconnectAsync()
        {
            await transition.WaitAsync().ConfigureAwait(false);
            try{return await DisconnectLockedAsync().ConfigureAwait(false);}
            finally{transition.Release();}
        }
        async Task<bool> DisconnectLockedAsync()
        {
            if(disposed)return false;
            pipe.Dispose();
            using var deadline=new CancellationTokenSource(StopTimeout);
            try{await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);return child.ExitCode==0;}
            catch(OperationCanceledException){return false;}
            finally{await EnsureExited(child).ConfigureAwait(false);}
        }

        static async Task EnsureExited(Process process)
        {
            if(process.HasExited)return;
            using(var grace=new CancellationTokenSource(StopTimeout))
            {
                try{await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);return;}
                catch(OperationCanceledException){}
            }
            if(!process.HasExited)
            {
                try{process.Kill(entireProcessTree:false);}
                catch(InvalidOperationException) when(process.HasExited){}
            }
            using var deadline=new CancellationTokenSource(StopTimeout);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            await transition.WaitAsync().ConfigureAwait(false);
            try
            {
                if(disposed)return;
                disposed=true;
                pipe.Dispose();
                try{await EnsureExited(child).ConfigureAwait(false);}
                finally{child.Dispose();}
            }
            finally{transition.Release();}
        }
    }
}
