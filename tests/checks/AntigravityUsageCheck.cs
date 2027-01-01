using System.Text;
using WinNotch.Integration;

internal static class AntigravityUsageCheck
{
    static int checks;
    static void Check(bool value,string label)
    {if(!value)throw new Exception("Antigravity candidate: "+label);checks++;Console.WriteLine("OK Antigravity "+label);}
    static byte[] Bytes(string value)=>Encoding.UTF8.GetBytes(value);
    // Constructed from the published envelope shape, fictional values only;
    // not a real user's quota response or authentication data.
    const string Valid="""
    {"status":"SUCCESS","num_turns":0,"usage":{"input_tokens":0,"output_tokens":0,"total_tokens":0},
      "response":"ignored summary","command":{"name":"usage","data":{"groups":[
        {"id":"model-group-a","name":"Example Group A","buckets":[
          {"id":"a-week","name":"Weekly quota","window":"weekly","remaining_fraction":0,"reset_time":"2030-01-03T03:00:00+03:00"},
          {"id":"a-five","name":"Five hour quota","window":"5h","remaining_fraction":0.97,"disabled":true}]},
        {"name":"Independent Models","buckets":[
          {"id":"b-five","name":"Five hour quota","window":"5h","remaining_fraction":0.37625,"reset_time":"2030-01-01T04:30:55.123Z"},
          {"id":"b-week","name":"Weekly quota","window":"weekly","remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"},
          {"id":"b-count","name":"Request allowance","window":"other","remaining_amount":16}]},
        {"name":"Future Group","buckets":[
          {"id":"future","name":"New allowance","window":"rolling","remaining_fraction":0.25,"remaining_amount":77,"reset_time":null}]}
      ]}}}
    """;
    static AntigravityParseResult Parse(string s)=>AntigravityUsageParser.Parse(Bytes(s));

    internal static void Run()
    {
        Parser();Providers().GetAwaiter().GetResult();
        Console.WriteLine($"OK {checks} Antigravity tests (synthetic runner, no real CLI/account)");
    }
    static void Parser()
    {
        var r=Parse(Valid);
        Check(r.Status==AntigravityParseStatus.Success&&r.Groups.Count==3&&
            r.Groups.Select(g=>g.Label).SequenceEqual(["Example Group A","Independent Models","Future Group"]),
            "dynamic model groups, no Codex/Claude account quotas");
        var a=r.Groups[0].Windows;var b=r.Groups[1].Windows;var future=r.Groups[2].Windows[0];
        Check(a[0].RemainingPercent==0&&a[0].Reset==DateTimeOffset.Parse("2030-01-03T00:00:00Z")&&a[0].DurationMinutes==10080,
            "0 fraction, explicit RFC3339 offset normalized");
        Check(!a[1].Available&&a[1].Disabled&&a[1].RemainingPercent==null&&a[1].BlockedByWeekly&&a[1].Reset==null&&
            a[1].BlockedUntil==a[0].Reset,"disabled high stale fraction suppressed; confirmed weekly block separate");
        Check(b[0].RemainingPercent==37.625m&&b[0].DurationMinutes==300&&b[0].Reset?.Millisecond==123,
            "decimal percentage and RFC3339 fractional seconds preserved");
        Check(b[1].RemainingPercent==100&&b[1].Reset==null&&b[2].RemainingPercent==null&&b[2].RemainingCount==16&&
            b[2].DurationMinutes==null,"epoch sentinel absent; count remains count, no unknown duration");
        Check(future.RemainingPercent==25&&future.RemainingCount==null&&future.Window=="rolling"&&future.Reset==null,
            "future window retained; explicit ratio wins over count, no inferred reset");
        var weeklyBlocks=Parse(Valid.Replace("\"disabled\":true","\"disabled\":false"));
        Check(!weeklyBlocks.Groups[0].Windows[1].Available&&weeklyBlocks.Groups[1].Windows[0].Available,
            "same-group exhausted weekly blocks five-hour only, never another model group");
        foreach(var malformed in new[]{
            "{}",Valid.Replace("\"SUCCESS\"","\"ERROR\""),Valid.Replace("\"name\":\"usage\"","\"name\":\"other\""),
            Valid.Replace("0.37625","1.1"),Valid.Replace("0.37625","-0.1"),Valid.Replace("0.37625","\"0.5\""),
            Valid.Replace("0.37625","null"),Valid.Replace("16","-1"),Valid.Replace("\"disabled\":true","\"disabled\":\"true\""),
            Valid.Replace("2030-01-01T04:30:55.123Z","2030-01-01"),Valid.Replace("2030-01-01T04:30:55.123Z","2030-01-01T04:30:55"),
            Valid.Replace("\"status\":\"SUCCESS\"","\"status\":\"SUCCESS\",\"status\":\"ERROR\""),
            Valid.Replace("\"id\":\"b-week\"","\"id\":\"b-five\""),Valid.Replace("\"num_turns\":0","\"num_turns\":1"),
            Valid.Replace("\"total_tokens\":0","\"total_tokens\":12"),Valid.Replace("\"name\":\"Future Group\"","\"name\":\"name@example.test\""),
            "{\"status\":\"SUCCESS\",\"response\":\"looks like usage\"}"})
            Check(Parse(malformed).Status==AntigravityParseStatus.Invalid,"invalid or ambiguous envelope fails closed");
        Check(Parse("""{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[]}}}""").Status==AntigravityParseStatus.NoQuota,
            "no quota response not fake zero");
        Check(AntigravityUsageParser.Parse(new byte[AntigravityUsageParser.MaximumOutput+1]).Status==AntigravityParseStatus.Invalid,"bounded JSON bytes");
        Check(AntigravityUsageParser.VersionOf(Bytes("agy version 1.5.28\n"))==new Version(1,5,28)&&
            !AntigravityUsageParser.Supports(new Version(1,5,27))&&AntigravityUsageParser.VersionOf(Bytes("unexpected 1.5.28"))==null,
            "strict known stable version; no old CLI or arbitrary version text");
        Check(PinnedAntigravityCliRunner.Arguments(AntigravityCommand.Version).SequenceEqual(["--version"])&&
            PinnedAntigravityCliRunner.Arguments(AntigravityCommand.LoginStatus).SequenceEqual(["login","--status"])&&
            PinnedAntigravityCliRunner.Arguments(AntigravityCommand.UsageJson).SequenceEqual(["usage","--json"]),"only fixed documented commands");
        Check(!AntigravityCliTrust.PathAllowed("agy.exe")&&!AntigravityCliTrust.PathAllowed(@"\\example.test\tools\agy.exe")&&
            !AntigravityCliTrust.PathAllowed(@"C:\Fixture\wrapper.cmd")&&AntigravityCliTrust.PathAllowed(@"C:\Approved Fixture\agy.exe"),
            "explicit absolute exe only, not PATH/UNC/wrapper");
    }

    static readonly AntigravityCliTrust Approved=new(@"C:\Approved Fixture\agy.exe",new Version(1,5,28),new string('A',64),true);
    sealed class FakeRunner:IAntigravityCliRunner
    {
        internal readonly List<AntigravityCommand> Calls=[];
        internal int Opens,Disposals;
        internal AntigravityRunError OpenError;
        internal string Version="1.5.28";internal int AuthExit,UsageExit;
        internal byte[] Usage=Bytes(Valid);
        internal AntigravityRunError UsageError;
        internal bool HoldUsage;
        internal TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Running,MaxRunning;
        public Task<AntigravityOpenResult> OpenAsync(AntigravityCliTrust trust,CancellationToken token)
        {
            Opens++;
            return Task.FromResult(new AntigravityOpenResult(OpenError,OpenError==AntigravityRunError.None?new Session(this):null));
        }
        sealed class Session(FakeRunner owner):IAntigravityCliSession
        {
            public async Task<AntigravityCommandResult> RunAsync(AntigravityCommand command,CancellationToken token)
            {
                owner.Calls.Add(command);int current=Interlocked.Increment(ref owner.Running);owner.MaxRunning=Math.Max(owner.MaxRunning,current);
                try
                {
                    if(command==AntigravityCommand.Version)return new(AntigravityRunError.None,0,Bytes(owner.Version));
                    if(command==AntigravityCommand.LoginStatus)return new(AntigravityRunError.None,owner.AuthExit,[]);
                    owner.Entered.TrySetResult();
                    if(owner.HoldUsage)await Task.Delay(Timeout.Infinite,token);
                    return new(owner.UsageError,owner.UsageExit,owner.Usage);
                }
                finally{Interlocked.Decrement(ref owner.Running);}
            }
            public void Dispose()=>owner.Disposals++;
        }
    }

    static async Task Providers()
    {
        var f=new FakeRunner();var at=DateTimeOffset.Parse("2030-01-01T00:00:00Z");
        using var provider=new AntigravityUsageProvider(f,()=>at,cooldown:TimeSpan.Zero);
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.Disabled&&f.Opens==0,"default disabled no child");
        provider.Enable(Approved with{VerifiedNoninteractive=false});
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.RequiresVerification&&f.Opens==0,
            "version/path approval never substitutes exact noninteractive verification");
        provider.Enable(Approved with{ExactVersion=new(1,5,27)});
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.RequiresVerification&&f.Opens==0,"unsupported trusted version no child");
        provider.Enable(Approved);
        Check(f.Opens==0&&provider.Snapshot().Groups.Count==0,"explicit Enable alone does not start any collection");
        f.OpenError=AntigravityRunError.NotInstalled;
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.NotInstalled&&f.Calls.Count==0,"missing binary no command");
        f.OpenError=AntigravityRunError.Untrusted;
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.RequiresVerification&&f.Calls.Count==0,"changed/untrusted binary no command");
        f.OpenError=AntigravityRunError.None;
        f.Version="1.5.27";
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.UnsupportedVersion&&
            f.Calls.SequenceEqual([AntigravityCommand.Version]),"old actual CLI never calls login/usage");
        f.Calls.Clear();f.Version="1.5.29";
        Check((await provider.RefreshAsync()).Issue==AntigravityUsageIssue.VersionChanged&&
            f.Calls.SequenceEqual([AntigravityCommand.Version]),"upgraded version requires new exact approval");
        f.Calls.Clear();f.Version="1.5.28";f.AuthExit=1;
        Check((await provider.RefreshAsync()).Status==AntigravityUsageStatus.NotSignedIn&&
            f.Calls.SequenceEqual([AntigravityCommand.Version,AntigravityCommand.LoginStatus]),"logged out status never invokes usage or auth UI");
        f.Calls.Clear();f.AuthExit=2;
        Check((await provider.RefreshAsync()).Issue==AntigravityUsageIssue.AuthUnavailable&&
            f.Calls.SequenceEqual([AntigravityCommand.Version,AntigravityCommand.LoginStatus]),"unknown auth fails closed");
        f.Calls.Clear();f.AuthExit=0;
        var ready=await provider.RefreshAsync();
        Check(ready.Status==AntigravityUsageStatus.Ready&&ready.Groups.Count==3&&!ready.AccountIdentityVerified&&
            ready.Updated==at&&f.Calls.SequenceEqual([AntigravityCommand.Version,AntigravityCommand.LoginStatus,AntigravityCommand.UsageJson]),
            "explicit successful probe in exact order, real-source label and unknown account");
        at=at.AddMinutes(6);
        Check(provider.Snapshot().Status==AntigravityUsageStatus.Stale&&provider.Snapshot().Updated==ready.Updated,"old read marked stale, not silently refreshed");
        f.UsageError=AntigravityRunError.OutputLimit;
        var failed=await provider.RefreshAsync();
        Check(failed.Status==AntigravityUsageStatus.Stale&&failed.Issue==AntigravityUsageIssue.OutputLimit&&failed.Groups.SequenceEqual(ready.Groups),
            "usage failure retains labelled last read only after auth preflight");
        f.UsageError=AntigravityRunError.None;f.Usage=Bytes("invalid");
        Check((await provider.RefreshAsync()).Issue==AntigravityUsageIssue.InvalidResponse,"bad output no invented quota");
        f.Usage=Bytes(Valid);f.UsageExit=5;
        Check((await provider.RefreshAsync()).Issue==AntigravityUsageIssue.CommandFailed,"nonzero usage exit no new quota");
        f.UsageExit=0;f.AuthExit=1;
        Check((await provider.RefreshAsync()) is {Status:AntigravityUsageStatus.NotSignedIn,Updated:null} loggedOut&&loggedOut.Groups.Count==0,
            "explicit logout clears all stale readings immediately");
        f.AuthExit=0;f.Usage=new byte[AntigravityUsageParser.MaximumOutput+1];
        Check((await provider.RefreshAsync()).Issue==AntigravityUsageIssue.OutputLimit,"provider enforces cumulative stdout bound independently");
        f.Usage=Bytes("""{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[]}}}""");
        Check((await provider.RefreshAsync()) is {Status:AntigravityUsageStatus.NoQuota,Updated:null},"enterprise/no quota no synthetic 100 percent");
        f.Usage=Bytes(Valid);await provider.RefreshAsync();
        at=DateTimeOffset.Parse("2030-01-02T00:00:00Z");
        Check(provider.Snapshot().Status==AntigravityUsageStatus.Stale&&provider.Snapshot().Groups[0].Windows[0].RemainingPercent==0,
            "elapsed reset never pretends quota refilled");

        var reduced=new FakeRunner();
        long tick=100;
        using(var cooled=new AntigravityUsageProvider(reduced,()=>at,tick:()=>tick))
        {
            cooled.Enable(Approved);await cooled.RefreshAsync();tick+=119_000;
            Check((await cooled.RefreshAsync()).Issue==AntigravityUsageIssue.Cooldown&&reduced.Opens==1,
                "manual clicks respect cooldown without scheduling retry");
            tick+=1000;await cooled.RefreshAsync();
            Check(reduced.Opens==2,"next explicit request allowed after cooldown");
        }
        f=new FakeRunner{HoldUsage=true};
        using var slow=new AntigravityUsageProvider(f,()=>at,TimeSpan.FromMilliseconds(400));
        slow.Enable(Approved);
        var run=slow.RefreshAsync();await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check((await slow.RefreshAsync()).Issue==AntigravityUsageIssue.Busy&&f.Opens==1,"overlap does not launch another child");
        Check((await run).Issue==AntigravityUsageIssue.Timeout&&f.MaxRunning==1&&f.Running==0&&f.Disposals==1,
            "bounded fake timeout cancels and cleans session, no retry");
        f=new FakeRunner{HoldUsage=true};
        using var disabling=new AntigravityUsageProvider(f,()=>at);
        disabling.Enable(Approved);
        run=disabling.RefreshAsync();await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));disabling.Enable(null);
        Check((await run).Status==AntigravityUsageStatus.Disabled&&disabling.Snapshot().Groups.Count==0&&f.Running==0,
            "disable mid-read cancels and ignores late result");
        f=new FakeRunner{HoldUsage=true};
        using var changing=new AntigravityUsageProvider(f,()=>at);
        changing.Enable(Approved);
        run=changing.RefreshAsync();await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        changing.Enable(Approved with{Executable=@"C:\Another Fixture\agy.exe"});
        Check((await changing.RefreshAsync()).Issue==AntigravityUsageIssue.Busy&&f.Opens==1,"reconfiguration cancels but does not overlap old session");
        await run;
        Check(changing.Snapshot().Groups.Count==0&&changing.Snapshot().Updated==null,"changed config discards all prior identity-unknown readings");
    }
}
