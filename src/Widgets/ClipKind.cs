using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinNotch.Widgets;

internal enum ClipKind { Text, Link, Color, Code, Image }

internal static class ClipClassification
{
    static readonly Regex Hex = new(@"^#(?:[0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    // Look for syntax, not just words such as "import" or "class". The small
    // bounded recognizer is intentionally conservative about natural-language text.
    static readonly Regex Syntax = new(
        @"(?m)(?:^\s*(?:(?:const|let|var|auto)\s+[\w$]+(?:\s*:\s*[\w.<>]+)?\s*=|(?:async\s+)?def\s+\w+\s*\([^()\r\n]*\)\s*:|(?:pub\s+)?(?:async\s+)?fn\s+\w+\s*\(|(?:export\s+)?(?:async\s+)?function\s+\w*\s*\(|(?:public\s+|private\s+|sealed\s+|export\s+)?class\s+\w+(?:\s+extends\s+\w+)?\s*\{|(?:from\s+[\w.]+\s+import\s+\w+|import\s+[\w.]+(?:\s+as\s+\w+)?)\s*$|#include\s*[<""]|<[A-Za-z][\w:-]*(?:\s+[\w:-]+=[^>\r\n]+)?/?>|(?:return|throw)\s+[^;\r\n]+;|[\w.]+\([^()\r\n]*\);?\s*$)|(?:\([^()\r\n]*\)|\b[\w$]+)\s*=>\s*(?:\{|[\w$]+\s*[.(]))",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Sql = new(@"^\s*(?:SELECT\s+[\s\S]+?\s+FROM\s+[\w""\[]|INSERT\s+INTO\s+\w+\s*\(|UPDATE\s+\w+\s+SET\s+\w+\s*=)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Keep expressions separate so short fragments are recognized without running a parser
    // or treating an arbitrary sentence as programming. Every regex is linear-time.
    static readonly Regex[] Fragments = new[]
    {
        @"(?m)^[ \t]*(?:(?:public|private|protected|internal|static|readonly|async|final|export|local|global)\s+)*(?:(?:[A-Za-z_]\w*(?:[.<>\[\],?]+\w*)*)\s+)?[$A-Za-z_][\w.$]*\s*(?:\+=|-=|:=|=(?:[^=\r\n]|$))",
        @"(?m)^[ \t]*(?:(?:if|while|for|foreach|switch|catch|with)\s*\([^()\r\n]*\)\s*(?:\{|:|$)|(?:if|elif|for|while|with)\s+[^\r\n:]+:\s*$|(?:else|try|finally)[ \t]*\{|using\s+[\w.]+\s*;|package\s+[\w.]+\s*;|namespace\s+[\w.]+\s*(?:;|\{)|(?:(?:public|private|internal|protected|static|async|virtual|override)\s+)*(?:void|bool|int|string|Task(?:<[\w.]+>)?|[A-Z]\w*(?:<[\w.]+>)?)\s+\w+\s*\([^()\r\n]*\)\s*(?:\{|=>|$))",
        @"(?m)^[ \t]*(?:(?:Get|Set|New|Remove|Copy|Move|Start|Stop|Add|Clear|Write|Read|Select|Where|ForEach|Test|Invoke|Import|Export|ConvertTo|ConvertFrom|Join|Split|Resolve|Out)-[A-Z][\w-]*)(?:[ \t]+[^\r\n]+)?[ \t]*$",
        @"(?m)^[ \t]*(?:(?:sudo[ \t]+)?(?:git|docker|kubectl|helm|npm|npx|pnpm|yarn|pip|cargo|dotnet|terraform|ansible|systemctl|journalctl|chmod|chown|curl|wget|grep|sed|awk|find|cp|mv|mkdir|cd|ls|python3?|node|ssh|apt(?:-get)?|dnf|brew|make)(?:[ \t]+(?:--?[\w-]+|[./~][^\s]+|[\w./:-]+[ \t]+--?[\w-]+)|[ \t]+(?:status|diff|log|commit|push|pull|clone|install|build|run|apply|plan|init|exec|compose|restart|start|stop|version|test|check|add|remove|get|describe|fetch)\b)|(?:export|source)\s+[\w.~/][$\w./~-]*(?:=|/)|(?:echo|printf)\s+[""'])",
        @"(?m)^[ \t]*(?:[A-Z_][A-Z_0-9]+=[^\r\n]+|\[[A-Za-z0-9_.-]+\][ \t]*$|[A-Za-z_][\w.-]*[ \t]*=[ \t]*(?:[""']|true\b|false\b|[\d][\d.]*[ \t]*$))",
        @"(?:\b[\w.]+\([^()\r\n]*\)\s*(?:;|\.[A-Za-z_])|(?:\b[A-Za-z_][\w.$]*|\))\s*(?:===|!==|&&|\|\||=>)\s*(?:[\w$]|\(|\{))"
    }.Select(pattern => new Regex(pattern,RegexOptions.NonBacktracking|RegexOptions.CultureInvariant)).ToArray();
    static readonly Regex YamlKey = new(@"(?m)^[ \t]*(?:-[ \t]+)?[A-Za-z_][\w.-]*:[ \t]*(?:[^\r\n]*)$",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    static readonly Regex YamlStructure = new(@"(?m)^(?:[ \t]+(?:-[ \t]+)?[A-Za-z_][\w.-]*:|[ \t]*-[ \t]+[A-Za-z_][\w.-]*:|[A-Za-z_][\w.-]*:[ \t]*(?:$|true\b|false\b|[0-9]+[ \t]*$|[\[\{]))",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    internal static Uri? Link(string raw) => raw.Length <= 2048 && !raw.Any(char.IsWhiteSpace) &&
        Uri.TryCreate(raw, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" &&
        url.Host.Length > 0 ? url : null;

    internal static ClipKind Identify(string text, bool image)
    {
        if (image) return ClipKind.Image;
        var raw = text.Trim();
        if (Link(raw) != null) return ClipKind.Link;
        if (Hex.IsMatch(raw)) return ClipKind.Color;
        if (raw.Length == 0 || raw.Length > 32000) return ClipKind.Text;
        if (raw.StartsWith("#!", StringComparison.Ordinal) ||
            raw.StartsWith("```", StringComparison.Ordinal) && raw.Length > 6 && raw.EndsWith("```", StringComparison.Ordinal) ||
            Syntax.IsMatch(raw) || Sql.IsMatch(raw) || Fragments.Any(r => r.IsMatch(raw)) ||
            YamlStructure.IsMatch(raw) && YamlKey.Matches(raw).Count >= 2) return ClipKind.Code;
        if (raw[0] is '{' or '[' && raw[^1] is '}' or ']')
        {
            try
            {
                using var json = JsonDocument.Parse(raw);
                if (json.RootElement.ValueKind is JsonValueKind.Array or JsonValueKind.Object) return ClipKind.Code;
            }
            catch (JsonException) { }
        }
        return ClipKind.Text;
    }
}
