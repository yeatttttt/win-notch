using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinNotch.Widgets;

// Session-only, bounded text templates. No storage, I/O, macro evaluation or
// automatic actions. Only these explicitly authored skeletons are retained.
internal sealed class ClipboardTemplate
{
    internal const int MaxBody=4096,MaxTitle=60,MaxFields=8,MaxField=24,MaxValue=1024,MaxOutput=16000;
    readonly record struct Part(string Text,bool IsField);
    readonly Part[] parts;
    internal string Title{get;}
    internal string Body{get;}
    internal IReadOnlyList<string> Fields{get;}
    ClipboardTemplate(string title,string body,Part[] segments,string[] fields)
    {Title=title;Body=body;parts=segments;Fields=Array.AsReadOnly(fields);}

    internal static ClipboardTemplate? Parse(string title,string body)
    {
        title=title.Trim();
        if(title.Length is <1 or >MaxTitle||title.Any(char.IsControl)||
            string.IsNullOrWhiteSpace(body)||body.Length>MaxBody||body.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t')))return null;
        var segments=new List<Part>();var names=new List<string>();var cursor=0;
        while(cursor<body.Length)
        {
            int open=body.IndexOf("{{",cursor,StringComparison.Ordinal),close=body.IndexOf("}}",cursor,StringComparison.Ordinal);
            if(close>=0&&(open<0||close<open))return null;
            if(open<0){segments.Add(new(body[cursor..],false));break;}
            if(open>cursor)segments.Add(new(body[cursor..open],false));
            close=body.IndexOf("}}",open+2,StringComparison.Ordinal);
            if(close<0)return null;
            string name=body[(open+2)..close];
            if(name.Length is <1 or >MaxField||!char.IsLetter(name[0])||name.Any(c=>!char.IsLetterOrDigit(c)&&c!='_'&&c!='-'))return null;
            string? existing=names.Find(n=>StringComparer.OrdinalIgnoreCase.Equals(n,name));
            if(existing==null){if(names.Count>=MaxFields)return null;names.Add(name);existing=name;}
            segments.Add(new(existing,true));cursor=close+2;
        }
        // One or more actual fields is required. Plain text remains the existing clipboard function.
        return names.Count==0?null:new(title,body,segments.ToArray(),names.ToArray());
    }
    internal string? Fill(IReadOnlyDictionary<string,string> values)
    {
        if(values.Count!=Fields.Count||Fields.Any(name=>!values.TryGetValue(name,out var value)||
            string.IsNullOrWhiteSpace(value)||value.Length>MaxValue||value.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t'))))return null;
        var output=new StringBuilder();
        foreach(var part in parts)
        {
            string value=part.IsField?values[part.Text]:part.Text;
            if(output.Length+value.Length>MaxOutput)return null;
            output.Append(value);
        }
        return output.ToString();
    }
}

internal sealed class ClipboardTemplateSession
{
    internal const int Capacity=16;
    readonly List<ClipboardTemplate> templates=[];
    internal IReadOnlyList<ClipboardTemplate> Items=>templates.AsReadOnly();
    internal bool Add(ClipboardTemplate template)
    {
        if(templates.Count>=Capacity||templates.Any(t=>StringComparer.OrdinalIgnoreCase.Equals(t.Title,template.Title)))return false;
        templates.Add(template);return true;
    }
    internal bool Remove(ClipboardTemplate template)=>templates.Remove(template);
}
