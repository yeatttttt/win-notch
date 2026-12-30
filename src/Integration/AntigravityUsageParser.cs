using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinNotch.Integration;

// Antigravity's model-group quotas are separate from Codex, Claude Code,
// Gemini API and account credits. Do not flatten these into Codex windows.
internal sealed record AntigravityQuotaWindow(string Id,string Label,string Window,
    decimal? RemainingPercent,decimal? RemainingCount,DateTimeOffset? Reset,
    bool Disabled,bool BlockedByWeekly=false,DateTimeOffset? BlockedUntil=null)
{
    internal int? DurationMinutes=>Window switch{"5h"=>300,"weekly"=>10080,_=>null};
    internal bool Available=>!Disabled&&!BlockedByWeekly;
}
internal sealed record AntigravityQuotaGroup(string Id,string Label,IReadOnlyList<AntigravityQuotaWindow> Windows);
internal enum AntigravityParseStatus { Success,NoQuota,Invalid }
internal sealed record AntigravityParseResult(AntigravityParseStatus Status,IReadOnlyList<AntigravityQuotaGroup> Groups);

internal static partial class AntigravityUsageParser
{
    internal const int MaximumOutput=256*1024;
    static readonly Version MinimumVersion=new(1,5,28);
    internal static bool Supports(Version version)=>version>=MinimumVersion && version.Build>=0 && version.Revision<0;

    [GeneratedRegex(@"^(?:(?:agy|antigravity-cli|Antigravity CLI)(?: version)? )?v?([0-9]+\.[0-9]+\.[0-9]+)$",RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|[+-][0-9]{2}:[0-9]{2})$",RegexOptions.CultureInvariant)]
    private static partial Regex ResetPattern();

    internal static Version? VersionOf(byte[] bytes)
    {
        if(bytes.Length is 0 or >1024)return null;
        try
        {
            var match=VersionPattern().Match(new UTF8Encoding(false,true).GetString(bytes).Trim());
            return match.Success&&Version.TryParse(match.Groups[1].Value,out var version)?version:null;
        }
        catch(DecoderFallbackException){return null;}
    }

    static bool Unique(JsonElement e)
    {
        if(e.ValueKind==JsonValueKind.Object)
        {
            var seen=new HashSet<string>(StringComparer.Ordinal);
            return e.EnumerateObject().All(p=>seen.Add(p.Name)&&Unique(p.Value));
        }
        return e.ValueKind!=JsonValueKind.Array||e.EnumerateArray().All(Unique);
    }

    static bool Label(string? s)=>s is {Length:>0 and <=120} && !string.IsNullOrWhiteSpace(s) &&
        s==s.Trim() && s.All(c=>char.IsLetterOrDigit(c)||" -_.+/()&·–—%".Contains(c));
    static bool Identifier(string? s)=>s is {Length:>0 and <=120} &&
        s.All(c=>char.IsAsciiLetterOrDigit(c)||"._-".Contains(c));
    static string? Text(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    static bool ZeroIfPresent(JsonElement e,string name)=>!e.TryGetProperty(name,out var v)||
        v.ValueKind==JsonValueKind.Number&&v.TryGetDecimal(out var n)&&n==0;
    static bool Number(JsonElement e,string name,decimal? maximum,out decimal? value)
    {
        value=null;
        if(!e.TryGetProperty(name,out var v)||v.ValueKind==JsonValueKind.Null)return true;
        if(v.ValueKind!=JsonValueKind.Number||!v.TryGetDecimal(out var n)||n<0||maximum.HasValue&&n>maximum.Value)return false;
        value=n;return true;
    }
    static bool Reset(JsonElement e,out DateTimeOffset? reset)
    {
        reset=null;
        if(!e.TryGetProperty("reset_time",out var v)||v.ValueKind==JsonValueKind.Null)return true;
        if(v.ValueKind!=JsonValueKind.String)return false;
        var date=v.GetString();
        if(date=="")return true;
        if(date==null||!ResetPattern().IsMatch(date)||!DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var time)||time<DateTimeOffset.UnixEpoch)return false;
        // The CLI has emitted epoch as an omitted-reset sentinel; never show
        // a 1970 countdown or infer an entitlement refill.
        if(time!=DateTimeOffset.UnixEpoch)reset=time.ToUniversalTime();
        return true;
    }

    internal static AntigravityParseResult Parse(byte[] bytes)
    {
        AntigravityParseResult Invalid()=>new(AntigravityParseStatus.Invalid,[]);
        if(bytes.Length is 0 or >MaximumOutput)return Invalid();
        try
        {
            // Validate UTF-8 rather than allowing replacement characters in a
            // model-group name; bounded, strict JSON, no scraping response text.
            var json=new UTF8Encoding(false,true).GetString(bytes);
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=32});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!Unique(root)||Text(root,"status")!="SUCCESS"||
                !ZeroIfPresent(root,"num_turns")||
                !root.TryGetProperty("command",out var command)||command.ValueKind!=JsonValueKind.Object||
                Text(command,"name")!="usage"||!command.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Object||
                !data.TryGetProperty("groups",out var groups)||groups.ValueKind!=JsonValueKind.Array||groups.GetArrayLength()>64)return Invalid();
            if(root.TryGetProperty("usage",out var usage)&&(usage.ValueKind!=JsonValueKind.Object||
                !ZeroIfPresent(usage,"input_tokens")||!ZeroIfPresent(usage,"output_tokens")||
                !ZeroIfPresent(usage,"total_tokens")||!ZeroIfPresent(usage,"cached_input_tokens")))return Invalid();

            var output=new List<AntigravityQuotaGroup>();
            var groupIds=new HashSet<string>(StringComparer.Ordinal);
            foreach(var group in groups.EnumerateArray())
            {
                if(group.ValueKind!=JsonValueKind.Object)return Invalid();
                var label=Text(group,"name");
                if(!Label(label))return Invalid();
                string id=label!;
                if(group.TryGetProperty("id",out _))
                {
                    var supplied=Text(group,"id");if(!Identifier(supplied))return Invalid();id=supplied!;
                }
                if(!groupIds.Add(id)||!group.TryGetProperty("buckets",out var buckets)||
                    buckets.ValueKind!=JsonValueKind.Array||buckets.GetArrayLength()>64)return Invalid();
                var windows=new List<AntigravityQuotaWindow>();
                var ids=new HashSet<string>(StringComparer.Ordinal);
                foreach(var bucket in buckets.EnumerateArray())
                {
                    if(bucket.ValueKind!=JsonValueKind.Object)return Invalid();
                    var key=Text(bucket,"id");var name=Text(bucket,"name");var window=Text(bucket,"window");
                    if(!Identifier(key)||!Label(name)||!Identifier(window)||!ids.Add(key!))return Invalid();
                    bool disabled=false;
                    if(bucket.TryGetProperty("disabled",out var d))
                    {
                        if(d.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return Invalid();
                        disabled=d.GetBoolean();
                    }
                    if(!Number(bucket,"remaining_fraction",1,out var fraction)||
                        !Number(bucket,"remaining_amount",null,out var count)||!Reset(bucket,out var reset)||
                        !disabled&&fraction==null&&count==null)return Invalid();
                    // A count is not a percentage; if both exist, choose only
                    // the explicit ratio and never derive it from a count.
                    windows.Add(new(key!,name!,window!,disabled?null:fraction*100,
                        disabled||fraction.HasValue?null:count,reset,disabled));
                }
                // Groups share the weekly/5h entitlement. A confirmed zero
                // weekly bucket can block 5h even when a stale ratio is high.
                var weekly=windows.Where(w=>w.Window=="weekly"&&w.Available&&
                    (w.RemainingPercent==0||w.RemainingCount==0)).ToArray();
                if(weekly.Length==1)
                {
                    for(int i=0;i<windows.Count;i++)if(windows[i].Window=="5h")
                        windows[i]=windows[i] with{BlockedByWeekly=true,BlockedUntil=weekly[0].Reset,
                            RemainingPercent=null,RemainingCount=null};
                }
                output.Add(new(id,label!,Array.AsReadOnly(windows.ToArray())));
            }
            return output.Any(g=>g.Windows.Count>0)?new(AntigravityParseStatus.Success,Array.AsReadOnly(output.ToArray())):
                new(AntigravityParseStatus.NoQuota,[]);
        }
        catch(JsonException){return Invalid();}
        catch(DecoderFallbackException){return Invalid();}
    }
}
