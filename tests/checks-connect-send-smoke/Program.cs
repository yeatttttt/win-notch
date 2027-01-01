#if !CONNECT_SUPERVISED_SEND_SMOKE
#error Standalone supervised synthetic send only.
#endif
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WinNotch.Connect.Helper;
using Q=WinNotch.Integration.Connect.DeferredPhoneSendQueue;
using Queue=WinNotch.Integration.Connect.DeferredSendCoordinator;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;

// Never a product entry point. No discovery, multicast, listener, firewall,
// config changes, real file selection, persistence or automatic retry.
static class Program
{
    static async Task<T> ReadLocal<T>(Func<T> read,CancellationToken cancel)
        =>await Task.Run(read).WaitAsync(TimeSpan.FromSeconds(4),cancel).ConfigureAwait(false);
    static bool Eligible(IReadOnlyList<LocalSendDiscovery.NicSnapshot> all,LocalSendDiscovery.NicSnapshot n)
    {
        try{_=LocalSendDiscovery.SelectPrivate(all,n.InterfaceId,n.Address);return true;}
        catch(InvalidDataException){return false;}
    }
    static string? Prompt(string message){Console.Write(message);return Console.ReadLine();}
    // No command-line, clipboard read or echoed fingerprint. The local user
    // enters only the actual fingerprint field; an invalid/overlong input
    // never becomes a truncated pin. Clear the small transient character buffer.
    static string? ReadFingerprint(CancellationToken cancel)
    {
        Console.Write("Phone certificate SHA-256 (64 hex characters, input hidden): ");
        char[] chars=new char[64];int used=0;bool invalid=false;
        try
        {
            while(true)
            {
                cancel.ThrowIfCancellationRequested();
                var key=Console.ReadKey(intercept:true);
                if(key.Key==ConsoleKey.Escape)return null;
                if(key.Key==ConsoleKey.Enter)break;
                if(key.Key==ConsoleKey.Backspace){if(used>0)chars[--used]='\0';continue;}
                if(used>=chars.Length||!char.IsAsciiHexDigit(key.KeyChar)){invalid=true;continue;}
                chars[used++]=key.KeyChar;
            }
            return invalid||used!=64?null:SmokeInputs.Pin(new string(chars));
        }
        finally{Array.Clear(chars);Console.WriteLine();}
    }
    static async Task<int> Main(string[] args)
    {
        if(!SmokeInputs.Enabled(args,!Console.IsInputRedirected&&!Console.IsOutputRedirected&&!Console.IsErrorRedirected,OperatingSystem.IsWindows()&&RuntimeInformation.ProcessArchitecture==Architecture.X64))
        {Console.WriteLine("Disabled. Requires local interactive supervised synthetic-send flag.");return 2;}
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;_ = cancel.CancelAsync();};
        Console.CancelKeyPress+=handler;
        try{return await Run(cancel.Token).ConfigureAwait(false);}
        catch(Exception e) when(e is not OutOfMemoryException)
        {Console.WriteLine("Stopped/refused or local cleanup unconfirmed. No automatic retry. If acknowledgment appeared above, do not resend.");return 3;}
        finally{Console.CancelKeyPress-=handler;}
    }
    static async Task<int> Run(CancellationToken cancel)
    {
        Console.WriteLine("WinNotch isolated PC → phone test. Only generated harmless text; no personal files.");
        Console.WriteLine("Use official LocalSend 1.19.x or newer, encryption on, native receiving ready, same trusted private network. Do not change firewall/VPN settings to bypass refusal.");
        var provider=new WindowsConnectNicFacts();
        var rows=await ReadLocal(provider.Read,cancel);
        var choices=rows.Where(n=>Eligible(rows,n)).ToArray();
        if(choices.Length==0){Console.WriteLine("No eligible private interface. Stopped.");return 3;}
        for(int i=0;i<choices.Length;i++)Console.WriteLine($"{i+1}: {choices[i].Address}/{choices[i].PrefixLength}");
        if(!int.TryParse(Prompt("Select exact PC address number: "),out int index)||index<1||index>choices.Length)return 2;
        var chosen=choices[index-1];
        string? remote=Prompt("Enter phone IPv4 address (no port): ");
        if(SmokeInputs.CanonicalIpv4(remote)==null)return 2;
        Console.WriteLine("On iPhone LocalSend: Settings → About → Debugging → Security. Read ONLY Certificate SHA-256 (fingerprint).");
        Console.WriteLine("This screen also contains the private key and Reset. NEVER screenshot/send/copy the private key, the whole page, or press Reset. Type the full fingerprint locally below, not in chat.");
        string? pin=ReadFingerprint(cancel);
        if(pin==null)return 2;
        var current=await ReadLocal(()=>provider.ReadSelectedNetwork(chosen.InterfaceId,chosen.Address,chosen.PrefixLength),cancel);
        if(current==null){Console.WriteLine("Selected network no longer verified. Stopped.");return 3;}
        // Validate selected route before creating any key or stage, using only
        // placeholders for our not-yet-created identity and lease; never dial.
        string dummySender=pin==new string('A',64)?new string('B',64):new string('A',64);
        if(SmokeInputs.SelectedPeer(chosen,current.Facts,remote!,pin,dummySender,new string('C',64))==null)
        {Console.WriteLine("Phone is outside the selected private route. Stopped.");return 3;}
        byte[] generated=SmokeInputs.SyntheticBytes();
        Console.WriteLine($"One attempt: {SmokeInputs.SyntheticName}, {generated.Length} bytes, from {chosen.Address} to {remote}:53317 over pinned HTTPS.");
        Console.WriteLine("The phone must explicitly accept. No listener or firewall change on PC. Ctrl+C cancels locally.");
        if(!SmokeInputs.Confirmed(Prompt("Type SEND to confirm this exact synthetic transfer: ")))return 2;
        cancel.ThrowIfCancellationRequested();

        // Stage owns exactly one generated cache file and read-only no-write/delete handle.
        using var stage=ProtectedCandidateStage.Create([new(SmokeInputs.SyntheticName,generated)]);
        var receipt=stage.ExactReceipt;
        string profile=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd(Path.DirectorySeparatorChar);
        string keyParent=Path.Combine(profile,"wnc-candidate-"+Guid.NewGuid().ToString("N"));
        OwnedReceiveWorkspace.CandidatePaths? keyPaths=null;
        try
        {
            keyPaths=OwnedReceiveWorkspace.PrepareSyntheticCandidateRootLocally(keyParent);
            using(var owner=OwnedReceiveWorkspace.OpenExplicitlyEnabled(keyPaths.Root,true)!)
            {
                owner.BeginStageLocally();
                try
                {
                    using var key=owner.CreateKeyLocally();using var rsa=key.OpenSigningKey();
                    // Native-shaped RSA self-signed client identity, unique name/key per
                    // attempt; key stays nonexportable, no cert store/PFX/machine key.
                    var request=new CertificateRequest("CN=WinNotch supervised sender",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                    using var sender=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1));
                    var peer=SmokeInputs.SelectedPeer(chosen,current.Facts,remote!,pin,PinnedLoopbackSendClient.Pin(sender),
                        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))??throw new InvalidDataException("selected scope");
                    var scope=new Q.VerifiedScope(current.NetworkId,peer.InterfaceId,peer.LocalAddress,peer.PrefixLength,peer.RemoteAddress,peer.RemotePort,peer.RemoteFingerprint);
                    return await SendOne(stage,receipt,peer,scope,sender,cancel).ConfigureAwait(false);
                }
                finally{owner.FinishStageLocally(false);}
            }
        }
        finally
        {
            try{if(keyPaths!=null)CleanupKeyFixture(keyParent,keyPaths.Root);}
            catch{Console.WriteLine("Preserved synthetic key fixture for local review: "+keyParent);throw;}
            finally{try{stage.CleanupSynthetic(receipt);}catch{Console.WriteLine("Preserved synthetic outbound stage for local review: "+stage.Root);throw;}}
        }
    }
    static async Task<int> SendOne(ProtectedCandidateStage stage,ProtectedCandidateStage.Receipt receipt,Send.PeerScope peer,Q.VerifiedScope scope,
        X509Certificate2 sender,CancellationToken cancel)
    {
        using var queue=new Queue();var origin=new Queue.Origin(Guid.NewGuid(),0);
        var facts=stage.Fresh(receipt);
        var fresh=new Queue.Fresh(scope,peer,facts);
        var proposal=queue.Propose(receipt.Manifest,scope,origin,TimeSpan.FromMinutes(2))??throw new InvalidDataException("proposal");
        if(!queue.Approve(proposal,receipt.Manifest,origin,scope,facts))throw new InvalidDataException("consent");
        var authority=PrivateSendRouteAuthority.Native(peer,scope.NetworkId,TimeSpan.FromMinutes(2),cancel);
        Queue.Attempt? exact=null;
        try
        {
            // Native watch must be installed and selected network GUID re-read
            // before queue attempt or socket. No implicit route/DNS/pin fallback.
            if(!await authority.StartAsync().ConfigureAwait(false)){Console.WriteLine("Exact selected network not verified. Stopped.");return 3;}
            fresh=new(scope,peer,stage.Fresh(receipt));exact=queue.TryBegin(proposal,fresh,TimeSpan.FromMinutes(2));
            if(exact==null){Console.WriteLine("Exact consent no longer valid. Stopped.");return 3;}
            using var client=new PinnedLoopbackSendClient(peer,sender,authority,queue,exact,fresh);
            if(!await client.QueuePrepare(queue,exact,fresh).ConfigureAwait(false))
            {
                Console.WriteLine(client.SuccessfulPins==0?"Peer TLS pin not confirmed. No approved payload sent.":"Metadata not admitted. No automatic retry.");
                return 3;
            }
            Console.WriteLine("Phone admitted the generated file. Sending exact held bytes.");
            var id=receipt.Manifest.WireFiles.Single().Id;
            fresh=new(scope,peer,stage.Fresh(receipt));
            if(!await client.QueueUpload(queue,exact,id,fresh,stage.Held(receipt,id)).ConfigureAwait(false))
            {Console.WriteLine("No confirmed acknowledgement; transfer may be uncertain. Check phone manually. No retry.");return 3;}
            Console.WriteLine("Peer acknowledged exact generated file. Verify it appears on the phone; acknowledgement is not proof of save.");
            return 0;
        }
        finally
        {
            // Retire actual attempt, wait only after its I/O unwound, then stop
            // exact watcher. No new claims/retry even on failure.
            try
            {
                if(exact!=null)
                {
                    queue.EndAttempt(exact);exact.Dispose();
                    await exact.ReleaseCompleted.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
            }
            finally
            {
                if(!await authority.StopAsync().ConfigureAwait(false))
                    throw new InvalidDataException("exact native watcher cleanup not confirmed");
            }
        }
    }
    static void CleanupKeyFixture(string parent,string root)
    {
        // Only this process's exact synthetic candidate workspace. Verify pointer,
        // lock/marker and empty stage/key journals before deleting known names.
        var paths=OwnedReceiveWorkspace.ValidateSyntheticCandidateRootLocally(root);
        if(paths.Root!=root||paths.ExportRoot!=Path.Combine(parent,"exports")||Path.GetDirectoryName(root)!=parent)
            throw new InvalidDataException("synthetic key root identity mismatch");
        using(var owner=OwnedReceiveWorkspace.OpenExplicitlyEnabled(root,true)!)
        {
            if(Directory.EnumerateFileSystemEntries(owner.StageRoot).Any()||Directory.EnumerateFileSystemEntries(owner.KeysRoot).Any()||
               Directory.EnumerateFileSystemEntries(paths.ExportRoot).Any())throw new InvalidDataException("synthetic key root not empty");
        }
        string[] knownRoot=["stage","keys","root.marker","root.lock"];
        string[] knownParent=["exports","candidate.marker","root.pointer",Path.GetFileName(root)];
        if(!Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(knownRoot.Order(StringComparer.Ordinal))||
           !Directory.EnumerateFileSystemEntries(parent).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(knownParent.Order(StringComparer.Ordinal)))
            throw new InvalidDataException("unexpected synthetic key entry");
        Directory.Delete(Path.Combine(root,"stage"),false);Directory.Delete(Path.Combine(root,"keys"),false);
        File.Delete(Path.Combine(root,"root.marker"));File.Delete(Path.Combine(root,"root.lock"));Directory.Delete(root,false);
        Directory.Delete(paths.ExportRoot,false);File.Delete(Path.Combine(parent,"root.pointer"));File.Delete(Path.Combine(parent,"candidate.marker"));Directory.Delete(parent,false);
    }
}
