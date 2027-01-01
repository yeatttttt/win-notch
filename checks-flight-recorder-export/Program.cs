using System.Text;
using System.Text.Json;
using T=WinNotch.Integration.FlightRecorderTimeline;
using E=WinNotch.Integration.FlightRecorderExport;
using static WinNotch.Integration.FlightRecorderTimeline;

int checks=0;
void Check(bool ok,string detail){if(!ok)throw new Exception(detail);checks++;}
void Reject(Snapshot? snapshot,string detail){try{_=E.SerializeFrozen(snapshot!);}catch(InvalidDataException){checks++;return;}throw new Exception(detail);}
void Cancelled(Snapshot snapshot,CancellationToken token){try{_=E.SerializeFrozen(snapshot,token);}catch(OperationCanceledException e){Check(e.CancellationToken==token,"exact cancellation");return;}throw new Exception("cancelled export returned bytes");}
Snapshot Frozen(long elapsed,Point[] points,Marker[] events)=>new(Mode.Frozen,elapsed,points,events);
using var ring=new T();
Reject(ring.Inspect(0),"disabled");var g=ring.Arm(1_000_000)!;Reject(ring.Inspect(1_000_000),"armed");
Check(ring.Record(g,1_000_000,new(0,100,double.NaN)),"fixture sample");
Check(ring.Record(g,1_002_000,new(null,42.5,50)),"fixture gap sample");
Check(ring.MarkIncident(g,1_002_000)&&ring.Mark(g,1_002_000,EventKind.DisplayChanged)&&
      ring.Mark(g,1_002_100,EventKind.ScreenRecordingStarted)&&ring.Mark(g,1_002_200,EventKind.ScreenRecordingStopped),"fixture events");
Check(ring.Freeze(g,1_002_500),"fixture freeze");var frozen=ring.Inspect(1_999_999);
byte[] bytes=E.SerializeFrozen(frozen);byte[] second=E.SerializeFrozen(frozen);
Check(bytes.SequenceEqual(second)&&bytes[0]=='{'&&bytes.Length<=E.MaximumExportBytes,"canonical repeatable UTF8 no BOM");
using(var doc=JsonDocument.Parse(bytes))
{
    var root=doc.RootElement;
    Check(root.EnumerateObject().Select(x=>x.Name).SequenceEqual(new[]{"schema","version","windowDurationMs","samples","events"}),"exact v1 root property allowlist");
    Check(root.GetProperty("schema").GetString()==E.Schema&&root.GetProperty("version").GetInt32()==1&&root.GetProperty("windowDurationMs").GetInt64()==2500,"relative horizon only");
    var samples=root.GetProperty("samples").EnumerateArray().ToArray();var markers=root.GetProperty("events").EnumerateArray().ToArray();
    Check(samples.Length==2&&markers.Length==4,"exact counts");
    Check(samples.All(s=>s.EnumerateObject().Select(x=>x.Name).SequenceEqual(new[]{"tMs","cpuPermille","gpuPermille","ramPermille","gapBefore"})),"metric fields only");
    Check(samples[0].GetProperty("tMs").GetInt64()==0&&samples[0].GetProperty("cpuPermille").GetInt32()==0&&samples[0].GetProperty("gpuPermille").GetInt32()==1000&&samples[0].GetProperty("ramPermille").ValueKind==JsonValueKind.Null&&!samples[0].GetProperty("gapBefore").GetBoolean(),"zero/max/null and no false gap");
    Check(samples[1].GetProperty("tMs").GetInt64()==2000&&samples[1].GetProperty("cpuPermille").ValueKind==JsonValueKind.Null&&samples[1].GetProperty("gpuPermille").GetInt32()==425&&samples[1].GetProperty("ramPermille").GetInt32()==500&&samples[1].GetProperty("gapBefore").GetBoolean(),"relative gap and quantized load");
    Check(markers.All(m=>m.EnumerateObject().Select(x=>x.Name).SequenceEqual(new[]{"tMs","kind"}))&&markers.Select(m=>m.GetProperty("kind").GetString()).SequenceEqual(new[]{"incident","displayChanged","screenRecordingStarted","screenRecordingStopped"}),"enum-only event codes");
}
string json=Encoding.UTF8.GetString(bytes);
foreach(string forbidden in new[]{"1000000","1002500","DateTime","process","deviceId","clipboard","title","filename","path","username","sessionId","wallClock","C:\\","screenshot","transcript"})
    Check(!json.Contains(forbidden,StringComparison.OrdinalIgnoreCase),"no sensitive identifier/time/contents");
Check(frozen.Points.Count==2&&frozen.Events.Count==4&&ring.Inspect(9_000_000).AsOfMs==2500,"serializer never mutates frozen snapshot");
using var cancelled=new CancellationTokenSource();cancelled.Cancel();Cancelled(frozen,cancelled.Token);
// Cancellation must also win over malformed input and never return a buffer.
Cancelled(new Snapshot(Mode.Armed,0,[],[]),cancelled.Token);
Reject(null,"null snapshot");Reject(Frozen(-1,[],[]),"negative frozen duration");Reject(Frozen(10,[new(-1,0,0,0,false)],[]),"negative relative sample");
Reject(Frozen(1000,[new(1001,0,0,0,false)],[]),"future sample");Reject(Frozen(1_000_000,[new(399_999,0,0,0,false)],[]),"outside bounded retention window");
Reject(Frozen(1000,[new(0,1001,0,0,false)],[]),"invalid CPU");Reject(Frozen(1000,[new(0,0,ushort.MaxValue,0,false)],[]),"invalid GPU");Reject(Frozen(1000,[new(0,0,0,1001,false)],[]),"invalid RAM");
Reject(Frozen(2000,[new(1000,0,0,0,false),new(0,0,0,0,false)],[]),"out-of-order sample");
Reject(Frozen(1000,[new(0,0,0,0,false),new(999,0,0,0,false)],[]),"duplicate time bucket");
Reject(Frozen(2000,[new(0,0,0,0,false),new(2000,0,0,0,false)],[]),"unmarked missing bucket");
Reject(Frozen(1000,[],[new(1001,EventKind.Incident)]),"future mark");Reject(Frozen(1000,[],[new(-1,EventKind.Incident)]),"negative mark");
Reject(Frozen(1000,[],[new(1,(EventKind)99)]),"unknown event data");Reject(Frozen(1000,[],[new(2,EventKind.Incident),new(1,EventKind.Incident)]),"out-of-order marks");
Reject(Frozen(1_000_000,[],[new(399_999,EventKind.Incident)]),"mark outside retention window");
Reject(Frozen(600_000,Enumerable.Range(0,MaximumPoints+1).Select(i=>new Point(i*1000L,0,0,0,false)).ToArray(),[]),"over point capacity");
Reject(Frozen(0,[],Enumerable.Repeat(new Marker(0,EventKind.Incident),MaximumEvents+1).ToArray()),"over event capacity");
var empty=E.SerializeFrozen(Frozen(0,[],[]));using(var doc=JsonDocument.Parse(empty))Check(doc.RootElement.GetProperty("samples").GetArrayLength()==0&&doc.RootElement.GetProperty("events").GetArrayLength()==0,"empty frozen explicit export valid");
// A long session is normalized to its retained last 10 minutes, never its
// original start time. Even Int64 maximum cannot overflow relative offsets.
long asOf=long.MaxValue;long start=asOf-WindowMilliseconds;
var full=Frozen(asOf,Enumerable.Range(0,MaximumPoints).Select(i=>new Point(start+i*1000L,1000,1000,1000,false)).ToArray(),Enumerable.Range(0,MaximumEvents).Select(i=>new Marker(start+i,EventKind.ScreenRecordingStopped)).ToArray());
var maximal=E.SerializeFrozen(full);using(var doc=JsonDocument.Parse(maximal))
{
    var root=doc.RootElement;Check(root.GetProperty("windowDurationMs").GetInt64()==WindowMilliseconds&&root.GetProperty("samples").GetArrayLength()==MaximumPoints&&root.GetProperty("events").GetArrayLength()==MaximumEvents,"maximum valid bounded payload");
    Check(root.GetProperty("samples")[0].GetProperty("tMs").GetInt64()==0&&root.GetProperty("samples")[MaximumPoints-1].GetProperty("tMs").GetInt64()==599_000&&maximal.Length<E.MaximumExportBytes,"long-session normalization and actual byte bound");
}
Check(!Encoding.UTF8.GetString(maximal).Contains(asOf.ToString(),StringComparison.Ordinal),"original elapsed session value omitted");
Console.WriteLine($"PASS {checks} pure flight recorder export checks. Frozen synthetic snapshots only; in-memory JSON, no file/network/UI. Maximum fixture {maximal.Length} bytes.");
