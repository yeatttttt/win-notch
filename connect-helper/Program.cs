namespace WinNotch.Connect.Helper;

internal static class Program
{
    // Dormant helper: no arguments means immediate off/exit. No listeners, certificates,
    // settings, user files, or startup hooks. Only a verified parent-owned IPC seam is active.
    static async Task<int> Main(string[] args)
    {
        if(args.Length==0)return 0;
#if CONNECT_LOCAL_CANDIDATE
        if(args.Length==3&&args[0]=="--parent-owned-connect"&&ParentOwnedPipe.ValidName(args[1])&&
            int.TryParse(args[2],out int candidatePid)&&candidatePid>0)
        {
            try{return await ConnectCandidateEntry.Run(args[1],candidatePid);}
            catch(Exception e) when(e is not OutOfMemoryException){return 6;}
        }
#endif
#if CONNECT_LOOPBACK_PROOF
        if(args.Length==3&&args[0]=="--parent-owned-loopback-proof"&&ParentOwnedPipe.ValidName(args[1])&&
            int.TryParse(args[2],out int proofPid)&&proofPid>0)
        {
            try{return await LoopbackProofEntry.Run(args[1],proofPid);}
            catch(Exception e) when(e is not OutOfMemoryException){return 6;}
        }
#endif
        if(args.Length!=3||args[0]!="--parent-owned"||!ParentOwnedPipe.ValidName(args[1])||
            !int.TryParse(args[2],System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,out int parentPid)||parentPid<=0)return 2;
        try{return await ParentOwnedPipe.RunChildAsync(args[1],parentPid).ConfigureAwait(false);}
        catch(Exception e) when(e is not OutOfMemoryException)
        {return 3;} // fixed status only, no request/pipe/challenge or secret logging
    }
}
