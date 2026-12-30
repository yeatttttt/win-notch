using System.Collections.Generic;
using System.Linq;

namespace WinNotch.Widgets;

// Bounded literal projection of the live in-memory source. No ClipListener, Clipboard APIs, OCR, settings,
// storage, global input or persistence.
internal enum ClipboardSearchStatus { Browse, Results, NoMatches, InvalidQuery, SourceUnavailable, Inactive }
internal readonly record struct ClipboardSearchMatch(ClipBoardPage.Snippet Item,int MatchIndex);
internal sealed record ClipboardSearchProjection(ClipboardSearchStatus Status,int GroupCount,
    IReadOnlyList<ClipboardSearchMatch> Rows,bool AllowCategoryClear);

internal static class ClipboardTextSearch
{
    internal const int MaxQuery=256,MaxRows=50,MaxText=32000;
    internal static bool Bounded(IReadOnlyList<ClipBoardPage.Snippet> history)=>
        history.Count<=MaxRows&&history.All(clip=>clip!=null&&clip.Text!=null&&clip.Text.Length<=MaxText);
    internal static ClipboardSearchProjection Empty(ClipboardSearchStatus status)=>
        new(status,0,Array.Empty<ClipboardSearchMatch>(),false);

    // Literal case-insensitive substring in the current category only. Empty
    // means the existing category browsing behavior; whitespace is a literal
    // nonempty query, not an ambiguous instruction to clear the whole category.
    // Preserve the actual snippet references, favorite/group and capture order.
    internal static ClipboardSearchProjection Project(IReadOnlyList<ClipBoardPage.Snippet> history,int group,string? query)
    {
        if(query==null||query.Length>MaxQuery)return Empty(ClipboardSearchStatus.InvalidQuery);
        if(!Bounded(history))return Empty(ClipboardSearchStatus.SourceUnavailable);
        bool active=query.Length!=0;
        int groupCount=0;List<ClipboardSearchMatch> matches=[];
        foreach(var clip in history)
        {
            if(!ClipBoardPage.MatchesFilter(clip,group))continue;
            groupCount++;
            if(!active){matches.Add(new(clip,-1));continue;}
            // Image Text is a size/hash identity, not user-readable text.
            // Never examine pixels, hash identity or generate OCR results.
            if(clip.Image!=null||clip.Kind==ClipKind.Image)continue;
            int index=clip.Text.IndexOf(query,StringComparison.OrdinalIgnoreCase);
            if(index>=0)matches.Add(new(clip,index));
        }
        return new(!active?ClipboardSearchStatus.Browse:matches.Count>0?ClipboardSearchStatus.Results:ClipboardSearchStatus.NoMatches,
            groupCount,Array.AsReadOnly(matches.ToArray()),!active);
    }
    internal static string Preview(ClipboardSearchMatch match)
    {
        if(match.Item.Image!=null||match.Item.Kind==ClipKind.Image)return Ui.Pick("Изображение","Image");
        var text=match.Item.Text;int start=Math.Max(0,match.MatchIndex-18);
        int length=Math.Min(96,text.Length-start);
        var visible=new string(text.AsSpan(start,length).ToArray().Select(c=>char.IsControl(c)||
            char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                System.Globalization.UnicodeCategory.ParagraphSeparator?' ':c).ToArray());
        return (start>0?"\u2026":"")+visible+(start+length<text.Length?"\u2026":"");
    }
}
