using G=WinNotch.Integration.FlightRecorderExportGate;
using R=WinNotch.Integration.FlightRecorderTimeline;
using E=WinNotch.Integration.FlightRecorderExport;
using static WinNotch.Integration.FlightRecorderTimeline;

int checks=0;
void Check(bool ok,string detail){if(!ok)throw new Exception(detail);checks++;}
// Synthetic buffer inspection only: assert revocation zeroes the previously
// owned managed bytes, not just hiding the receipt from the fake view.
byte[] HeldSyntheticBytes(G owner)
{
    var state=typeof(G).GetField("ready",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(owner)??throw new Exception("no prepared buffer");
    return (byte[])state.GetType().GetProperty("Bytes")!.GetValue(state)!;
}
using var ring=new R();var generation=ring.Arm(0)!;ring.Record(generation,0,new(1,2,3));ring.MarkIncident(generation,500);ring.Freeze(generation,1000);
var snap=ring.Inspect(1000);var expected=E.SerializeFrozen(snap);var off=new Snapshot(Mode.Disabled,0,[],[]);var armed=new Snapshot(Mode.Armed,0,[],[]);
using var gate=new G();Check(gate.OpenSession()==null,"default privacy blocked");gate.SetPrivacyBlocked(false);
var session=gate.OpenSession()??throw new Exception("unlock refused");Check(true,"unlock permits explicit new session");
Check(gate.Present(session!,0,off)==null&&gate.Present(session,1,armed)==null,"disabled/armed no display grant");
var grant=gate.Present(session,2,snap)??throw new Exception("frozen grant refused");Check(ReferenceEquals(gate.Present(session,2,snap),grant),"same snapshot revision exact idempotent display");
Check(await gate.PrepareAsync(new G.Display(session,2))==null,"forged display request denied");
var ready=await gate.PrepareAsync(grant!);Check(ready!=null&&await gate.PrepareAsync(grant)==null,"explicit preparation consumes grant once");
Check(gate.Take(grant,new G.Ready())==null,"forged ready token denied");
var bytes=gate.Take(grant,ready!);Check(bytes!=null&&bytes.SequenceEqual(expected)&&gate.Take(grant,ready!)==null,"exact final take once equals frozen serializer");Array.Clear(bytes!);
Check(gate.Present(session,1,snap)==null,"stale revision ignored");
grant=gate.Present(session,3,snap)!;ready=await gate.PrepareAsync(grant);Check(ready!=null,"new exact revision may explicitly prepare");
var rearmBytes=HeldSyntheticBytes(gate);Check(gate.Present(session,4,armed)==null&&gate.Take(grant,ready!)==null&&rearmBytes.All(b=>b==0),"rearm erases prepared bytes and invalidates receipt");
grant=gate.Present(session,5,snap)!;ready=await gate.PrepareAsync(grant);Check(ready!=null,"frozen again");
Check(gate.Present(session,5,new Snapshot(Mode.Frozen,snap.AsOfMs,snap.Points.ToArray(),snap.Events.ToArray()))==null&&gate.Take(grant,ready!)==null,"conflicting same revision retires session");
Check(gate.Present(session,6,snap)==null,"retired session cannot revive");
session=gate.OpenSession()!;grant=gate.Present(session,0,snap)!;ready=await gate.PrepareAsync(grant);Check(ready!=null,"new navigation session");
var lockBytes=HeldSyntheticBytes(gate);gate.SetPrivacyBlocked(true);Check(gate.Take(grant,ready!)==null&&gate.OpenSession()==null&&lockBytes.All(b=>b==0),"lock erases ready bytes and blocks session");gate.SetPrivacyBlocked(false);
Check(gate.Present(session,1,snap)==null&&await gate.PrepareAsync(grant)==null,"unlock never revives old view");
session=gate.OpenSession()!;grant=gate.Present(session,0,snap)!;using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();Check(await gate.PrepareAsync(grant,cancelled.Token)==null,"cancel before request denies without consuming new action");}
using(var caller=new CancellationTokenSource())
{
        ready=await gate.PrepareAsync(grant,caller.Token);Check(ready!=null,"explicit cancellable preparation");var callerBytes=HeldSyntheticBytes(gate);caller.Cancel();Check(gate.Take(grant,ready!)==null&&callerBytes.All(b=>b==0),"caller cancellation after ready immediately erases bytes");
}
Check(gate.CloseSession(session)&&!gate.CloseSession(session),"exact close, double close ignored");

// Deterministic fake-worker barriers: worker intentionally ignores cancellation
// until released, proving no bytes can escape after each owner revocation.
foreach(var boundary in Enum.GetValues<G.ProofBoundary>())
foreach(string reason in new[]{"clear","rearm","lock","navigation","caller","dispose"})
{
    var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int encodes=0;
    using var held=new G((at,_)=>{if(at!=boundary||Interlocked.Increment(ref encodes)>1)return Task.CompletedTask;entered.TrySetResult();return release.Task;});
    held.SetPrivacyBlocked(false);var oldSession=held.OpenSession()!;var oldGrant=held.Present(oldSession,1,snap)!;
    using var cancellation=new CancellationTokenSource();var worker=held.PrepareAsync(oldGrant,cancellation.Token);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));Check(!worker.IsCompleted,"synthetic export held at exact boundary");
    G.Session? freshSession=oldSession;G.Display? freshGrant=null;
    switch(reason)
    {
        case "clear": held.Present(oldSession,2,off);freshGrant=held.Present(oldSession,3,snap);break;
        case "rearm": held.Present(oldSession,2,armed);freshGrant=held.Present(oldSession,3,snap);break;
        case "lock": held.SetPrivacyBlocked(true);held.SetPrivacyBlocked(false);freshSession=held.OpenSession();freshGrant=held.Present(freshSession!,1,snap);break;
        case "navigation": Check(held.CloseSession(oldSession),"close exact session");freshSession=held.OpenSession();freshGrant=held.Present(freshSession!,1,snap);break;
        case "caller": cancellation.Cancel();freshGrant=held.Present(oldSession,2,snap);break;
        case "dispose": held.Dispose();break;
    }
    if(freshGrant!=null)Check(await held.PrepareAsync(freshGrant)==null,"draining worker blocks new request");
    release.TrySetResult();Check(await worker.WaitAsync(TimeSpan.FromSeconds(3))==null,"revoked worker cannot return Ready even if fake defies cancellation");
    Check(held.Take(oldGrant,new G.Ready())==null,"stale receipt cannot return bytes");
    if(freshGrant!=null)
    {
        if(!ReferenceEquals(freshSession,oldSession))Check(!held.CloseSession(oldSession),"old navigation close cannot invalidate current session");
        var newReady=await held.PrepareAsync(freshGrant);Check(newReady!=null,"new exact request admitted only after drain");
        var newBytes=held.Take(freshGrant,newReady!);Check(newBytes!=null&&newBytes.SequenceEqual(expected),"fresh exact bytes only");Array.Clear(newBytes!);
    }
    else Check(held.OpenSession()==null,"disposed gate cannot reopen");
}
Console.WriteLine($"PASS {checks} pure flight recorder export gate checks. Synthetic frozen snapshots and cancellation barriers only; in-memory bytes, no file/network/UI.");
