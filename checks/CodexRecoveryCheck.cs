using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;

internal static class CodexRecoveryCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool passed,string name)
    {if(!passed)throw new InvalidOperationException("Codex recovery: "+name);checks++;Console.WriteLine("OK Codex recovery "+name);}
    static JsonElement Json(string value){using var json=JsonDocument.Parse(value);return json.RootElement.Clone();}
    static string Account(string user="fixture-user-a",string plan="plus",string type="chatgpt")=>
        JsonSerializer.Serialize(new{userId=user,account=new{type,planType=plan},requiresOpenaiAuth=false});
    static string Rate(bool? allowed,string workspace="fixture-work-a",string plan="plus",string bucket="codex",int used=100)
    {
        var rate=new{limitId=bucket,planType=plan,primary=new{usedPercent=used,windowDurationMins=300,resetsAt=2000000000L}};
        return JsonSerializer.Serialize(new{accountId=workspace,ordinaryUsageAllowed=allowed,rateLimits=rate,
            rateLimitsByLimitId=new Dictionary<string,object>{{bucket,rate}}});
    }
    static CodexOrdinaryProtocol.Observation? Observation(bool? allowed,string user="fixture-user-a",string workspace="fixture-work-a",string plan="plus",string bucket="codex",int used=100)
    {
        var account=CodexOrdinaryProtocol.Account(Json(Account(user,plan)));
        return CodexOrdinaryProtocol.Rate(Json(Rate(allowed,workspace,plan,bucket,used)),account,account);
    }
    static CodexRecoveryWatch.Notice? Observe(CodexRecoveryWatch gate,CodexOrdinaryProtocol.Observation? sample)
    {var ticket=gate.Begin();return ticket is long id?gate.Observe(id,sample,DateTimeOffset.UnixEpoch):null;}
    static void Pure()
    {
        var account=CodexOrdinaryProtocol.Account(Json(Account()))!;
        Check(account!=null&&CodexOrdinaryProtocol.Account(Json(Account(type:"apiKey")))==null,"only explicit ChatGPT account proof");
        Check(CodexOrdinaryProtocol.Account(Json("""{"userId":"a","userId":"b","account":{"type":"chatgpt","planType":"plus"}}"""))==null&&
            CodexOrdinaryProtocol.Account(Json("""{"account":{"type":"chatgpt","planType":"plus"}}"""))==null,"missing and duplicate identity fail closed");
        Check(Observation(true,used:100)?.Allowed==true&&Observation(false,used:0)?.Allowed==false&&Observation(null)==null,
            "permission is explicit top-level bool; usage percentages and reset never infer it");
        Check(Observation(true,bucket:"other")==null&&CodexOrdinaryProtocol.Rate(Json(Rate(true,plan:"team")),account,account)==null&&
            CodexOrdinaryProtocol.Rate(Json(Rate(true)),account,CodexOrdinaryProtocol.Account(Json(Account("different"))))==null,
            "different account proof, plan, or non-Codex bucket rejected");
        Check(CodexOrdinaryProtocol.Rate(Json("""{"accountId":"workspace","rateLimits":{"limitId":"codex","planType":"plus","ordinaryUsageAllowed":true}}"""),account,account)==null&&
            CodexOrdinaryProtocol.Rate(Json("""{"accountId":"workspace","ordinaryUsageAllowed":"true","rateLimits":{"limitId":"codex","planType":"plus"}}"""),account,account)==null&&
            CodexOrdinaryProtocol.Rate(Json("""{"accountId":"workspace","ordinaryUsageAllowed":false,"ordinaryUsageAllowed":true,"rateLimits":{"limitId":"codex","planType":"plus"}}"""),account,account)==null,
            "nested, string, duplicate or absent permission is not confirmation");
        Check(CodexOrdinaryProtocol.Rate(Json("""{"accountId":"workspace","ordinaryUsageAllowed":true,"rateLimits":{"limitId":"codex","planType":"plus"}}"""),account,account)?.Allowed==true&&
            CodexOrdinaryProtocol.Rate(Json("""{"accountId":"workspace","ordinaryUsageAllowed":true,"rateLimits":{"planType":"plus"}}"""),account,account)==null,
            "legacy single snapshot must identify explicit Codex bucket");
        using var gate=new CodexRecoveryWatch();
        Check(gate.Begin()==null&&gate.Snapshot.State==CodexRecoveryState.Off,"explicitly disabled pure controller never reads");
        gate.SetEnabled(true);
        Check(Observe(gate,Observation(true))==null&&gate.Snapshot.State==CodexRecoveryState.Allowed,"initial true reports status only, no notification");
        Check(Observe(gate,Observation(false))==null&&gate.Snapshot.State==CodexRecoveryState.Blocked,"confirmed false arms exact scope");
        var notice=Observe(gate,Observation(true))!;
        Check(notice!=null&&gate.AdmitNotice(notice)&&!gate.AdmitNotice(notice),"same-identity false to true commits exactly one notice");
        for(int i=0;i<100;i++)Check(Observe(gate,Observation(true))==null,"repeated true remains silent");
        Observe(gate,Observation(false));Observe(gate,null);
        Check(gate.Snapshot.State==CodexRecoveryState.Unavailable&&Observe(gate,Observation(true))==null,"null or failure erases arm; later true cannot notify");
        Observe(gate,Observation(false));Check(Observe(gate,Observation(true,user:"different"))==null,"changed user cannot inherit false");
        Observe(gate,Observation(false));Check(Observe(gate,Observation(true,workspace:"different"))==null,"changed workspace cannot inherit false");
        Observe(gate,Observation(false));Check(Observe(gate,Observation(true,plan:"team"))==null,"changed plan cannot inherit false");
        Observe(gate,Observation(false));var stale=gate.Begin()!.Value;var latest=gate.Begin()!.Value;
        Check(gate.Observe(stale,Observation(true),DateTimeOffset.UnixEpoch)==null&&gate.Observe(latest,Observation(true),DateTimeOffset.UnixEpoch)!=null,
            "superseded read cannot publish, current exact ticket can");
        gate.Invalidate();Check(Observe(gate,Observation(true))==null,"failed or cancelled collector invalidates pending/armed state");
        Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;gate.SetEnabled(false);
        Check(!gate.AdmitNotice(notice)&&gate.Begin()==null,"opt-out before UI publication cancels pending notice");
        gate.SetEnabled(true);Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;
        gate.SessionEvent(true);gate.SessionEvent(false);gate.ApplySessionState(false);
        Check(!gate.AdmitNotice(notice)&&gate.Begin()==null,"physical lock cancels uncommitted notice before dispatcher and stale unlock cannot rearm");
        gate.ApplySessionState(true);gate.ApplySessionState(false);
        Check(Observe(gate,Observation(true))==null,"unlock requires fresh blocked observation");
        Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;
        Check(notice!=null&&gate.AdmitNotice(notice),"fresh blocked then allowed after unlock produces new notice");
    }
    sealed class Reports: IProgress<CodexRecoveryWatch.Notice?>
    {
        internal List<CodexRecoveryWatch.Notice?> Items{get;}=[];
        public void Report(CodexRecoveryWatch.Notice? value)=>Items.Add(value);
    }
    static string Response(int id,string result)=>"{\"id\":"+id+",\"result\":"+result+"}";
    static (CodexLimits.Window[] Windows,Reports Reports,string[] Requests) Exchange(CodexRecoveryWatch gate,string rate,bool watch,
        string? before=null,string? after=null,bool accountUpdated=false,bool failAccount=false,bool wrongId=false,bool expectedPost=true)
    {
        var lines=new List<string>{Response(1,"{}")};
        if(watch)
        {
            lines.Add(failAccount?"""{"id":2,"error":{"code":-32601,"message":"unsupported fixture"}}""":Response(2,before??Account()));
            if(wrongId){lines.Add(Response(99,Rate(true)));lines.Add("{\"id\":3,\"method\":\"account/rateLimits/updated\",\"result\":"+Rate(true)+"}");}
            lines.Add(Response(3,rate));
            if(!failAccount)
            {
                if(accountUpdated)lines.Add("""{"method":"account/updated","params":{}}""");
                lines.Add(Response(4,after??before??Account()));
            }
        }
        else lines.Add(Response(2,rate));
        var input=new StringWriter();var report=new Reports();
        var output=new StringReader(string.Join("\n",lines));
        var windows=Task.Run(()=>CodexLimits.Exchange(output,input,CancellationToken.None,null,gate,report)).GetAwaiter().GetResult();
        var requests=input.ToString().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        string[] methods=requests.Select(line=>Json(line).GetProperty("method").GetString()!).ToArray();
        string[] expected=watch&&!failAccount&&expectedPost?["initialize","initialized","account/read","account/rateLimits/read","account/read"]:
            watch?["initialize","initialized","account/read","account/rateLimits/read"]:["initialize","initialized","account/rateLimits/read"];
        Check(methods.SequenceEqual(expected),"actual Exchange emits only authorized RPC methods on existing pipe");
        foreach(var line in requests)
        {
            var json=Json(line);var method=json.GetProperty("method").GetString();
            if(method=="account/read")Check(json.GetProperty("params").EnumerateObject().Count()==1&&json.GetProperty("params").GetProperty("refreshToken").ValueKind==JsonValueKind.False,"identity read explicitly never refreshes token");
            if(method=="account/rateLimits/read")Check(json.GetProperty("params").EnumerateObject().Count()==1&&json.GetProperty("params").GetProperty("excludeResetCreditDetails").ValueKind==JsonValueKind.True,"existing quota read excludes reset credit detail, no reserve or redemption");
        }
        return (windows,report,requests);
    }
    static void Rpc()
    {
        using var gate=new CodexRecoveryWatch();
        var off=Exchange(gate,Rate(false,used:70),false);
        Check(off.Windows.Single().Remaining==30&&off.Reports.Items.Count==0,"default legacy percentage read unchanged");
        gate.SetEnabled(true);
        var blocked=Exchange(gate,Rate(false,used:100),true,wrongId:true);
        Check(blocked.Windows.Single().Remaining==0&&blocked.Reports.Items.Single()==null&&gate.Snapshot.State==CodexRecoveryState.Blocked,"paired full blocked response arms after ignoring wrong response ID and sparse method event");
        var allowed=Exchange(gate,Rate(true,used:100),true);
        var notice=allowed.Reports.Items.Single();
        Check(allowed.Windows.Single().Remaining==0&&notice!=null&&gate.AdmitNotice(notice),"confirmed ordinary allowed transition even with 0 percent; no percentage inference");
        Exchange(gate,Rate(false),true);
        var changed=Exchange(gate,Rate(true),true,accountUpdated:true);
        Check(changed.Reports.Items.All(item=>item==null)&&gate.Snapshot.State==CodexRecoveryState.Unavailable,"account updated mid-RPC invalidates identity proof and notification");
        Check(Exchange(gate,Rate(true),true).Reports.Items.Single()==null,"fresh true after account update silent");
        Exchange(gate,Rate(false),true);
        var mismatched=Exchange(gate,Rate(true),true,after:Account("fixture-different"));
        Check(mismatched.Reports.Items.Single()==null&&gate.Snapshot.State==CodexRecoveryState.Unavailable,"unmatched pre/post account suppresses recovery");
        var unknown=Exchange(gate,Rate(true,used:55),true,failAccount:true);
        Check(unknown.Windows.Single().Remaining==45&&unknown.Reports.Items.Single()==null&&gate.Snapshot.State==CodexRecoveryState.Unavailable,"unsupported identity read preserves regular percentages while watch unavailable");
        Exchange(gate,Rate(false),true);var missing=Exchange(gate,Rate(null),true,expectedPost:false);
        Check(missing.Reports.Items.Single()==null&&gate.Snapshot.State==CodexRecoveryState.Unavailable,"missing ordinary permission cannot trigger notification");
        Observe(gate,Observation(false));
        using(var unrelatedInput=new StringWriter())
        using(var unrelatedOutput=new StringReader(string.Join("\n",new[]{Response(1,"{}"),Response(2,Account()),
            """{"id":999,"result":{},"result":{}}""",Response(3,Rate(true,used:34))})))
        {
            var unrelatedReport=new Reports();
            var ordinary=Task.Run(()=>CodexLimits.Exchange(unrelatedOutput,unrelatedInput,CancellationToken.None,null,gate,unrelatedReport)).GetAwaiter().GetResult();
            Check(ordinary.Single().Remaining==66&&unrelatedReport.Items.All(item=>item==null)&&gate.Snapshot.State==CodexRecoveryState.Unavailable,
                "default watch rejects unrelated malformed proof without losing valid ordinary snapshot");
        }
        Observe(gate,Observation(false));var pending=Observe(gate,Observation(true))!;var lifecycle=new Reports();
        CodexLimits.CompleteOneShotWatch(gate,lifecycle,true,pending,false);
        Check(lifecycle.Items.Single()==null&&!gate.AdmitNotice(pending)&&gate.Snapshot.State==CodexRecoveryState.Unavailable,"abnormal one-shot teardown suppresses notice and retires watch arm");
        Observe(gate,Observation(false));pending=Observe(gate,Observation(true))!;lifecycle=new Reports();
        CodexLimits.CompleteOneShotWatch(gate,lifecycle,true,pending,true);
        Check(ReferenceEquals(lifecycle.Items.Single(),pending)&&gate.AdmitNotice(pending),"only clean complete one-shot rotation releases the buffered notice");
    }
    sealed class ControlledReader:TextReader
    {
        readonly Channel<string> lines=Channel.CreateUnbounded<string>();
        int active,maximum;
        internal int MaxConcurrent=>Volatile.Read(ref maximum);
        internal void Send(string line)=>lines.Writer.TryWrite(line);
        internal void End()=>lines.Writer.TryComplete();
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            int current=Interlocked.Increment(ref active);
            while(true){int old=Volatile.Read(ref maximum);if(current<=old||Interlocked.CompareExchange(ref maximum,current,old)==old)break;}
            try{var line=await lines.Reader.ReadAsync(cancellationToken);if(line=="<disposed-fixture>")throw new ObjectDisposedException(nameof(ControlledReader));return line;}
            catch(ChannelClosedException){return null;}
            finally{Interlocked.Decrement(ref active);}
        }
        protected override void Dispose(bool disposing){if(disposing)End();base.Dispose(disposing);}
    }
    sealed class ControlledWriter(Action<string> sent):StringWriter
    {
        public override Task WriteLineAsync(string? value)
        {base.WriteLine(value);sent(value??"");return Task.CompletedTask;}
    }
    static void OptionalFailures()
    {
        foreach(string failure in new[]{"pre-timeout","post-timeout","pre-malformed","post-malformed","pre-eof","post-eof","pre-disposed","post-disposed","pre-cancel","post-cancel"})
        {
            using var gate=new CodexRecoveryWatch();gate.SetEnabled(true);Observe(gate,Observation(false));
            using var cts=new CancellationTokenSource();using var reader=new ControlledReader();var reports=new Reports();
            bool pre=failure.StartsWith("pre-",StringComparison.Ordinal);string kind=failure[(pre?4:5)..];
            using var writer=new ControlledWriter(line=>
            {
                var request=Json(line);string? method=request.GetProperty("method").GetString();
                if(method=="initialized")return;
                int id=request.GetProperty("id").GetInt32();
                if(method=="initialize"){reader.Send(Response(id,"{}"));return;}
                if(method=="account/rateLimits/read")
                {
                    if(failure=="pre-timeout")reader.Send(Response(2,Account("fixture-late-user"))); // old ID arrives after optional deadline
                    reader.Send(Response(id,Rate(true,used:58)));return;
                }
                if(method!="account/read")throw new InvalidOperationException("unexpected fixture method");
                bool failHere=pre?id==2:id==4;
                if(!failHere){reader.Send(Response(id,Account()));return;}
                if(kind=="malformed")reader.Send("{invalid-json");
                else if(kind=="eof")reader.End();
                else if(kind=="disposed")reader.Send("<disposed-fixture>");
                else if(kind=="cancel")cts.Cancel();
                // Timeout deliberately leaves exactly one underlying read pending;
                // the later rate request supplies the old ID then full snapshot.
            });
            CodexLimits.Window[]? result=null;Exception? failureSeen=null;
            try{result=Task.Run(()=>CodexLimits.Exchange(reader,writer,cts.Token,null,gate,reports,TimeSpan.FromMilliseconds(30))).GetAwaiter().GetResult();}
            catch(Exception ex){failureSeen=ex;}
            finally{reader.End();}
            var requests=writer.ToString().Split(new[]{(char)13,(char)10},StringSplitOptions.RemoveEmptyEntries).Select(line=>Json(line).GetProperty("method").GetString()).ToArray();
            Check(reader.MaxConcurrent==1,"optional failures retain one underlying pipe read "+failure);
            Check(reports.Items.All(notice=>notice==null),"optional failure never emits a recovery notice "+failure);
            if(kind=="cancel")
            {
                Check(failureSeen is OperationCanceledException&&result==null&&cts.IsCancellationRequested&&gate.Snapshot.State!=CodexRecoveryState.Allowed&&
                    requests.Count(method=>method=="account/rateLimits/read")== (pre?0:1),"real caller cancellation propagates, never an optional fallback "+failure);
            }
            else if(pre&&kind=="eof")
            {
                Check(failureSeen is EndOfStreamException&&result==null&&!requests.Contains("account/rateLimits/read")&&gate.Snapshot.State==CodexRecoveryState.Unavailable,
                    "pre identity EOF cannot revive broken pipe or invent ordinary snapshot");
            }
            else if(pre&&kind=="disposed")
            {
                Check(failureSeen is ObjectDisposedException&&result==null&&!requests.Contains("account/rateLimits/read")&&gate.Snapshot.State==CodexRecoveryState.Unavailable,
                    "disposed pre identity pipe is not a recoverable optional malformed response");
            }
            else
            {
                Check(failureSeen==null&&result?.Single().Remaining==42&&requests.Count(method=>method=="account/rateLimits/read")==1&&
                    requests.Count(method=>method=="account/read")== (pre?1:2)&&gate.Snapshot.State==CodexRecoveryState.Unavailable,
                    "optional identity "+failure+" preserves ordinary windows and invalidates watch");
                if(failure=="pre-timeout")Check(result?.Single().Remaining==42,"pre-timeout ignores late old identity ID on same pipe");
            }
        }
    }
    static void ResetEstimates()
    {
        var now=DateTimeOffset.UnixEpoch.AddDays(20000);
        DateTime observed=now.UtcDateTime;
        Check(CodexLimits.ResetImminent(now.AddSeconds(300),true,observed,true,now)&&
            CodexLimits.ResetImminent(now.AddSeconds(1),true,observed,true,now)&&
            !CodexLimits.ResetImminent(now.AddSeconds(301),true,observed,true,now)&&
            !CodexLimits.ResetImminent(now,true,observed,true,now),"only actual positive 0–300 second estimate qualifies");
        Check(!CodexLimits.ResetImminent(now.AddMinutes(1),false,observed,true,now)&&
            !CodexLimits.ResetImminent(now.AddMinutes(1),true,observed.AddSeconds(-121),true,now)&&
            !CodexLimits.ResetImminent(now.AddMinutes(1),true,observed,false,now)&&
            !CodexLimits.ResetImminent(null,true,observed,true,now),"unknown, stale, failed and missing reset estimates do not highlight");
        Check(CodexLimits.Parse(Json(Rate(false))).Single().ResetEstimateTrusted&&
            !CodexLimits.Parse(Json(Rate(false,bucket:"other"))).Single().ResetEstimateTrusted&&
            !CodexLimits.Parse(Json("""{"rateLimits":{"primary":{"usedPercent":70,"windowDurationMins":300,"resetsAt":2000000000}}}""")).Single().ResetEstimateTrusted,
            "only explicit valid Codex bucket and window earns trusted estimate");
        Check(!CodexLimits.Parse(Json("""{"rateLimits":{},"rateLimitsByLimitId":{"codex":{"limitId":"codex","primary":{"usedPercent":70,"windowDurationMins":300,"resetsAt":2000000000}},"codex":{"limitId":"codex","primary":{"usedPercent":70,"windowDurationMins":300,"resetsAt":2000000000}}}}""")).Single().ResetEstimateTrusted&&
            !CodexLimits.Parse(Json("""{"rateLimits":{},"rateLimitsByLimitId":{"codex":{"limitId":"other","primary":{"usedPercent":70,"windowDurationMins":300,"resetsAt":2000000000}}}}""")).Single().ResetEstimateTrusted,
            "duplicate or contradictory Codex bucket never qualifies for reset highlight");
        string legacy=JsonSerializer.Serialize(new{limitId="codex",primary=new{usedPercent=70,windowDurationMins=300,resetsAt=now.AddMinutes(2).ToUnixTimeSeconds()}});
        foreach(string declaration in new[]{"{}", "[]", "\"malformed\"", "{\"other\":{}}", "null,\"rateLimitsByLimitId\":{}"})
        {
            var fallback=CodexLimits.Parse(Json("{\"rateLimits\":"+legacy+",\"rateLimitsByLimitId\":"+declaration+"}")).Single();
            Check(fallback.Remaining==30&&fallback.Reset.HasValue&&!fallback.ResetEstimateTrusted&&
                !CodexLimits.ResetImminent(fallback.Reset,fallback.ResetEstimateTrusted,observed,true,now),
                "declared invalid or missing Codex map preserves legacy percentages but never trusts reset estimate");
        }
        foreach(string absent in new[]{"",",\"rateLimitsByLimitId\":null"})
        {
            var legacyOnly=CodexLimits.Parse(Json("{\"rateLimits\":"+legacy+absent+"}")).Single();
            Check(legacyOnly.Remaining==30&&legacyOnly.ResetEstimateTrusted&&CodexLimits.ResetImminent(legacyOnly.Reset,true,observed,true,now),
                "absent or null map permits explicit valid legacy Codex window");
        }
        using var defaults=new CodexRecoveryWatch(initialEnabled:true);
        Check(defaults.Snapshot.Enabled&&Observe(defaults,Observation(true))==null,"default-enabled controller initial allowed stays silent");
        defaults.SessionEvent(true);defaults.SetEnabled(false);defaults.SetEnabled(true);
        Check(defaults.Snapshot.Enabled&&defaults.Begin()==null,"preference on while locked cannot admit identity read");
    }
    static void InboxIdentity()
    {
        using var inbox=new NotificationInbox();inbox.Add("existing");inbox.Add("existing");
        Check(inbox.Entries.Count()==1,"generic Inbox title dedup remains unchanged");
        var first=new CodexRecoveryWatch.Notice(DateTimeOffset.UnixEpoch);var second=new CodexRecoveryWatch.Notice(DateTimeOffset.UnixEpoch);
        Check(inbox.AddConfirmedCodexRecovery(first,"Codex fixture")&&!inbox.AddConfirmedCodexRecovery(first,"Codex fixture")&&
            inbox.AddConfirmedCodexRecovery(second,"Codex fixture")&&inbox.Entries.Count()==3,"distinct same-timestamp recovery identities retained, repeated token rejected");
        for(int i=0;i<60;i++)inbox.AddConfirmedCodexRecovery(new CodexRecoveryWatch.Notice(DateTimeOffset.UnixEpoch),"Codex fixture");
        Check(inbox.Entries.Count()==50,"confirmed notice identity path preserves bounded Inbox retention");
    }
    static IEnumerable<T> Find<T>(DependencyObject source)where T:DependencyObject
    {
        if(source is T item)yield return item;
        foreach(var child in LogicalTreeHelper.GetChildren(source).OfType<DependencyObject>())
            foreach(var value in Find<T>(child))yield return value;
    }
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    static void Route(string folder,bool en,bool portrait,double dpi)
    {
        var shell=new Capsule(folder,dismissOnOutsideClick:false);
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new WinNotch.Settings.DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
            shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Codex,false,explicitRoute:true);
            var view=(UsagePage)shell.CurrentWidget!;
            var present=typeof(UsagePage).GetMethod("SetProviderPresentation",Hidden)!;
            present.Invoke(view,[true]);
            shell.Feeds.SetCodexInstalled(true);
            typeof(LiveData).GetMethod("PublishLimits",Hidden)!.Invoke(shell.Feeds,[new CodexLimits.Window[]{new(21,300,DateTimeOffset.Now.AddMinutes(40)),new(71,10080,DateTimeOffset.Now.AddDays(4))}]);
            var status=Find<TextBlock>(view).Single(t=>Equals(t.Tag,"codex-watch-status"));
            var gate=(CodexRecoveryWatch)typeof(LiveData).GetField("codexRecovery",Hidden)!.GetValue(shell.Feeds)!;
            var key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
            var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
            void Layout(string phase)=>capture.Invoke(null,[shell,"codex-watch-"+key+"-"+phase,portrait,dpi,null]);
            int Count()=>shell.Inbox.Entries.Count();
            Check(shell.Feeds.CodexWatch.Enabled&&!Find<Button>(view).Any(b=>Equals(b.Tag,"codex-watch-toggle"))&&
                status.Visibility==Visibility.Collapsed&&typeof(LiveData).GetField("limitsRequest",Hidden)!.GetValue(shell.Feeds)==null,
                "default recovery notifications need no header button or additional collector");
            Layout("waiting");
            void QuotaLayout(string phase)
            {
                var scroll=(ScrollViewer)typeof(UsagePage).GetField("providerScroll",Hidden)!.GetValue(view)!;
                var quota=Find<TextBlock>(view).Where(t=>t.Text=="21%"||t.Text=="71%").ToArray();
                Check(quota.Length==2&&quota.All(q=>
                {
                    var b=q.TransformToAncestor(scroll).TransformBounds(new Rect(q.RenderSize));
                    return q.ActualHeight>=20&&b.Top>=0&&b.Bottom<=scroll.ViewportHeight+.5&&b.Bottom<=scroll.ExtentHeight+.5;
                }),"existing real quota values fit actual scroller before/after watch header "+phase);
            }
            QuotaLayout("default-on");
            var now=DateTimeOffset.Now;
            var nearLimits=new CodexLimits.Window[]{new(21,300,now.AddMinutes(4),true),new(0,10080,now.AddDays(4),true)};
            typeof(LiveData).GetMethod("PublishLimits",Hidden)!.Invoke(shell.Feeds,[nearLimits]);
            Layout("near-reset");
            var near=Find<TextBlock>(view).Single(t=>Equals(t.Tag,"quota-reset-imminent"));
            Check(ReferenceEquals(near.Foreground,WinNotch.Widgets.Parallel.Codex)&&near.Text.StartsWith("≈")&&Count()==0&&
                Find<TextBlock>(view).Any(t=>t.Text=="0%"),"near reset highlights only its window, not blocked weekly quota or recovery notice");
            var strip=new Readings(shell.Feeds);var stripPrefs=new Preferences(SectionFirst:true,CollapsedQuotaReset:true,Density:CollapsedDensity.Detailed);
            typeof(LiveData).GetMethod("PublishLimits",Hidden)!.Invoke(shell.Feeds,[new CodexLimits.Window[]{new(1,300,now.AddMinutes(4),true),new(71,10080,now.AddDays(4),true)}]);
            strip.Configure(StripWidgets.Codex,stripPrefs);
            var countdown=(TextBlock)typeof(Readings).GetField("countdown",Hidden)!.GetValue(strip)!;
            Check(ReferenceEquals(countdown.Foreground,WinNotch.Widgets.Parallel.Codex),"actual collapsed countdown highlights trusted selected reset without adding a timer");
            strip.Configure(StripWidgets.Codex,stripPrefs with{CollapsedQuotaReset=false});
            Check(countdown.Visibility==Visibility.Collapsed,"existing collapsed detail preference remains authoritative");
            typeof(LiveData).GetMethod("PublishLimits",Hidden)!.Invoke(shell.Feeds,[new CodexLimits.Window[]{new(1,300,now.AddMinutes(4)),new(71,10080,now.AddDays(4),true)}]);
            strip.Configure(StripWidgets.Codex,stripPrefs);
            Check(!ReferenceEquals(countdown.Foreground,WinNotch.Widgets.Parallel.Codex),"collapsed unknown proof clears prior reset highlight");
            view.RefreshResetEstimates(now.AddMinutes(5));
            Check(!Find<TextBlock>(view).Any(t=>Equals(t.Tag,"quota-reset-imminent"))&&Count()==0,"expired or stale reset clears highlight without recovery event");
            view.RenderProvider(AiUsageProviders.CodexSnapshot(true,nearLimits,now.LocalDateTime,true));
            Check(!Find<TextBlock>(view).Any(t=>Equals(t.Tag,"quota-reset-imminent")),"failed snapshot never highlights stale estimate");
            typeof(LiveData).GetMethod("PublishLimits",Hidden)!.Invoke(shell.Feeds,[new CodexLimits.Window[]{new(21,300,now.AddMinutes(40)),new(71,10080,now.AddDays(4))}]);
            Layout("waiting");QuotaLayout("normal");
            shell.Feeds.PublishCodexWatch(Observe(gate,Observation(true)));
            Check(Count()==0&&shell.Feeds.CodexWatch.State==CodexRecoveryState.Allowed,"initial allowed paints status without inbox event");
            shell.Feeds.PublishCodexWatch(Observe(gate,Observation(false)));Layout("blocked");
            Check(status.Text.Contains(en?"blocked":"заблокирована",StringComparison.OrdinalIgnoreCase),"confirmed blocked status visible in real capsule");
            var notice=Observe(gate,Observation(true))!;shell.Feeds.PublishCodexWatch(notice);shell.Feeds.PublishCodexWatch(notice);Layout("allowed");
            Check(Count()==1&&shell.Inbox.Entries.Single().Title.Contains("Codex")&&!shell.Inbox.Entries.Single().Title.Contains("fixture-"),"real local Inbox receives exactly one recovery notice with no identity data");
            Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;
            var sessionQueue=new Queue<Action>();Microsoft.Win32.SessionSwitchEventHandler? notify=null;
            using(var notification=new SessionPrivacySubscription(handler=>notify=handler,handler=>notify=null,sessionQueue.Enqueue,shell.SetClipboardSessionLocked,shell.ClipboardTemplateSessionChanged))
            {
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));
                shell.Feeds.PublishCodexWatch(notice);
                Check(sessionQueue.Count==1&&Count()==1,"physical lock before queued UI commit suppresses pending actual Inbox notice");
                sessionQueue.Dequeue()();
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock));sessionQueue.Dequeue()();
            }
            shell.Feeds.PublishCodexWatch(Observe(gate,Observation(true)));
            Check(Count()==1,"unlock never inherits previous blocked state");
            // Actual session subscription only posts Lock/Unlock UI updates.
            // A disconnect must retire Codex's own RAM proof without relying
            // on a non-existent shared clipboard retirement callback.
            Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;
            using(var notification=new SessionPrivacySubscription(handler=>notify=handler,handler=>notify=null,sessionQueue.Enqueue,shell.SetClipboardSessionLocked,shell.ClipboardTemplateSessionChanged))
            {
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.RemoteDisconnect));
                shell.Feeds.PublishCodexWatch(notice);
                Check(sessionQueue.Count==0&&Count()==1&&gate.Begin()==null,
                    "disconnect immediately retires pending Codex notice without shared UI callback");
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.RemoteConnect));
                Check(sessionQueue.Count==0&&gate.Begin()==null,"reconnect alone is not session unlock evidence");
                notify!(null!,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock));
                Check(sessionQueue.Count==1&&gate.Begin()==null,"genuine unlock waits for dispatcher before fresh admission");
                sessionQueue.Dequeue()();
            }
            Check(Observe(gate,Observation(true))==null&&gate.Snapshot.State==CodexRecoveryState.Allowed&&Count()==1,
                "confirmed unlock after disconnect resumes fresh watch, never stale false-to-true notice");
            shell.Feeds.PublishCodexWatch(Observe(gate,null));Layout("unavailable");
            Check(shell.Feeds.CodexWatch.State==CodexRecoveryState.Unavailable&&status.Text.Contains(en?"unavailable":"недоступно",StringComparison.OrdinalIgnoreCase),"unknown protocol status exposed honestly");
            present.Invoke(view,[false]);var retired=status.Text;Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;
            shell.Feeds.PublishCodexWatch(notice);
            Check(status.Text==retired&&Count()==2,"hidden AI Usage does not repaint but distinct same-title local notice works");
            Check(shell.Feeds.CodexWatch.Enabled&&!Find<Button>(view).Any(b=>Equals(b.Tag,"codex-watch-toggle")),"hidden page owns no per-event notification action");
            present.Invoke(view,[true]);Observe(gate,Observation(false));notice=Observe(gate,Observation(true))!;
            var settingsPath=Path.Combine(folder,"preferences-"+key+".json");
            File.WriteAllText(settingsPath,JsonSerializer.Serialize(new{English=en,SectionFirst=true,SectionHiddenTabs=0,AutoClipboard=false,Accent=6}));
            var initial=Preferences.LoadFile(settingsPath);
            Check(initial.CodexRecoveryNotifications,"older settings without field migrate to default-on");
            var settings=new Options(initial,shell.Feeds,startupReader:()=>Task.FromResult(false),canonicalUserMode:true);
            settings.SelectCategory(Options.Category.Behavior);
            var opt=(System.Windows.Controls.CheckBox)typeof(Options).GetField("CodexRecoveryNotifications",Hidden)!.GetValue(settings)!;
            Check(opt.IsChecked==true&&opt.Style!=null&&opt.Content.ToString()!.Length>0&&Find<System.Windows.Controls.CheckBox>(settings).Contains(opt),
                "centralized Settings Behavior displays branded default-on Codex notification toggle");
            opt.IsChecked=false;
            var changed=settings.CapturePreferences();
            var saved=Preferences.QueueFileUpdate(settingsPath,p=>Preferences.MergeOptions(p,initial,changed)).GetAwaiter().GetResult();
            Check(!Preferences.LoadFile(settingsPath).CodexRecoveryNotifications&&
                !Preferences.MergeOptions(saved,initial,initial with{Visualizer=!initial.Visualizer}).CodexRecoveryNotifications,
                "explicit opt-out persists and unrelated stale settings save cannot re-enable it");
            shell.Configure(saved);shell.Feeds.PublishCodexWatch(notice);
            Check(!shell.Feeds.CodexWatch.Enabled&&status.Visibility==Visibility.Collapsed&&Count()==2,"settings opt-out retires already queued notice and collapses status");
            var settingsEvidence=new Options(saved,shell.Feeds,startupReader:()=>Task.FromResult(false),canonicalUserMode:true);
            shell.OpenPage(Ui.Pick("Настройки","Settings"),settingsEvidence);
            settingsEvidence.SelectCategory(Options.Category.Behavior);Layout("settings");
            Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive,"no actual desktop, CLI, account, network or system notification listener");
        }
        finally{shell.StopFeeds();shell.Close();}
    }
    internal static void Run()
    {
        checks=0;Pure();Rpc();OptionalFailures();InboxIdentity();ResetEstimates();var folder=Directory.CreateTempSubdirectory("WinNotch-codex-watch-");
        try{Route(folder.FullName,false,false,1);Route(folder.FullName,true,true,1.5);Route(folder.FullName,false,true,1.25);}
        finally{folder.Delete(true);}
        Console.WriteLine($"OK {checks} Codex recovery pure/RPC/detached UI assertions (no real process/auth/network)");
    }
}
