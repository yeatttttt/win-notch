using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using WinNotch.Connect.Helper;
using Pipe=WinNotch.Connect.Helper.ParentOwnedPipe;

internal static class Program
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        checks++;Console.WriteLine("OK helper lifecycle "+label);
    }

    static Process Launch(string exe,params string[] args)
    {
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        foreach(string arg in args)info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new InvalidOperationException("test child launch failed");
    }

    // Only the exact synthetic Process returned by Launch; never enumerate/kill by name or PID.
    static async Task<int> Wait(Process p,TimeSpan timeout)
    {
        using var deadline=new CancellationTokenSource(timeout);
        try{await p.WaitForExitAsync(deadline.Token);return p.ExitCode;}
        finally
        {
            if(!p.HasExited)
            {
                p.Kill(entireProcessTree:false);
                using var killed=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await p.WaitForExitAsync(killed.Token);
            }
        }
    }

    static async Task<int> Main(string[] args)
    {
        try
        {
            if(args.Length!=1||!Path.IsPathFullyQualified(args[0])||!File.Exists(args[0]))return 2;
            await Run(args[0]);
            Console.WriteLine("PASS helper lifecycle "+checks+" checks");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine("FAIL helper lifecycle "+e.GetType().Name);return 1;}
    }

    static async Task Run(string helper)
    {
        using(var off=Launch(helper))
            Check(await Wait(off,TimeSpan.FromSeconds(4))==0,"default off exits immediately");
        using(var malformed=Launch(helper,"--parent-owned","bad","1"))
            Check(await Wait(malformed,TimeSpan.FromSeconds(4))==2,"malformed invocation rejected");

        await using(var session=await Pipe.ParentSession.StartAsync(helper))
        {
            Check(!session.HasExited&&session.ChildPid>0,"exact child OS identity + nonce handshake");
            Check(await session.StopAsync()&&session.HasExited&&session.ExitCode==0,"acknowledged stop and child exit");
        }
        await using(var session=await Pipe.ParentSession.StartAsync(helper))
        {
            Check(await session.DisconnectAsync()&&session.HasExited&&session.ExitCode==0,"parent disconnect exits child");
        }
        await using(var session=await Pipe.ParentSession.StartAsync(helper))
        using(var cancelStop=new CancellationTokenSource())
        {
            cancelStop.Cancel();
            Check(!await session.StopAsync(cancelStop.Token)&&session.HasExited,"cancelled stop still tears down exact child");
        }
        using(var cancelled=new CancellationTokenSource())
        {
            cancelled.Cancel();
            try{await using var unexpected=await Pipe.ParentSession.StartAsync(helper,cancelled.Token);Check(false,"pre-cancelled start");}
            catch(OperationCanceledException){Check(true,"pre-cancelled start rejected");}
        }

        string name=Pipe.NewName();
        using(var listener=Pipe.Server(name))
        using(var wrongParent=Launch(helper,"--parent-owned",name,(Environment.ProcessId+1).ToString()))
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await listener.WaitForConnectionAsync(timeout.Token);
            Check(Pipe.ExactChild(listener,wrongParent.Id)&&!Pipe.ExactChild(listener,Environment.ProcessId),"actual client pid cannot be self-claimed");
            Check(await Wait(wrongParent,TimeSpan.FromSeconds(4))==4,"child rejects wrong actual parent pid");
        }

        using(var absent=Launch(helper,"--parent-owned",Pipe.NewName(),Environment.ProcessId.ToString()))
            Check(await Wait(absent,TimeSpan.FromSeconds(7))==3,"missing pipe times out and child exits");

        name=Pipe.NewName();
        using(var listener=Pipe.Server(name))
        using(var client=Pipe.Client(name))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Task.WhenAll(listener.WaitForConnectionAsync(deadline.Token),client.ConnectAsync(deadline.Token));
            Check(Pipe.ExactParent(client,Environment.ProcessId)&&!Pipe.ExactParent(client,Environment.ProcessId+1),"actual server pid and owner check");
            using(var own=WindowsIdentity.GetCurrent())
            {
                var acl=listener.GetAccessControl();
                var user=own.User!;
                var network=new SecurityIdentifier(WellKnownSidType.NetworkSid,null);
                var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
                Check(user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))&&acl.AreAccessRulesProtected,"pipe owner exact current User SID, protected ACL");
                Check(rules.Length==2&&rules.All(r=>!r.IsInherited)&&rules.Count(r=>r.AccessControlType==AccessControlType.Allow&&r.IdentityReference.Equals(user)&&r.PipeAccessRights==PipeAccessRights.FullControl)==1,"single explicit user allow, no inherited or group allow");
                Check(rules.Count(r=>r.AccessControlType==AccessControlType.Deny&&r.IdentityReference.Equals(network)&&
                    (r.PipeAccessRights&(PipeAccessRights.ReadData|PipeAccessRights.WriteData))==(PipeAccessRights.ReadData|PipeAccessRights.WriteData))==1,"explicit NETWORK SID read/write deny");
            }
            Check(!await Pipe.ParentHandshakeAsync(listener,Environment.ProcessId+1,deadline.Token),"unexpected child rejected before challenge");
            var challenged=Pipe.ParentHandshakeAsync(listener,Environment.ProcessId,deadline.Token);
            byte[] nonce=new byte[32]; await client.ReadExactlyAsync(nonce.AsMemory(),deadline.Token);
            await client.WriteAsync(new byte[32],deadline.Token);
            await client.FlushAsync(deadline.Token);
            Check(!await challenged,"incorrect nonce proof rejected");
        }

        name=Pipe.NewName();
        using(var listener=Pipe.Server(name))
        using(var client=Pipe.Client(name))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(7));
            await Task.WhenAll(listener.WaitForConnectionAsync(deadline.Token),client.ConnectAsync(deadline.Token));
            var challenged=Pipe.ParentHandshakeAsync(listener,Environment.ProcessId,deadline.Token);
            byte[] nonce=new byte[32]; await client.ReadExactlyAsync(nonce.AsMemory(),deadline.Token);
            try{await challenged;Check(false,"held challenge timeout");}
            catch(OperationCanceledException){Check(true,"held challenge has bounded timeout");}
        }

        name=Pipe.NewName();
        using(var listener=Pipe.Server(name))
        using(var partial=Launch(helper,"--parent-owned",name,Environment.ProcessId.ToString()))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await listener.WaitForConnectionAsync(deadline.Token);
            Check(Pipe.ExactChild(listener,partial.Id),"partial challenge actual child");
            await listener.WriteAsync(new byte[1],deadline.Token);
            listener.Dispose();
            Check(await Wait(partial,TimeSpan.FromSeconds(4))==3,"truncated challenge exits child");
        }

        name=Pipe.NewName();
        using(var listener=Pipe.Server(name))
        using(var invalid=Launch(helper,"--parent-owned",name,Environment.ProcessId.ToString()))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await listener.WaitForConnectionAsync(deadline.Token);
            Check(await Pipe.ParentHandshakeAsync(listener,invalid.Id,deadline.Token),"unknown command test handshake");
            await listener.WriteAsync(new byte[]{0x00},deadline.Token);
            await listener.FlushAsync(deadline.Token);
            Check(await Wait(invalid,TimeSpan.FromSeconds(4))==5,"unknown command fails closed");
        }
    }
}
