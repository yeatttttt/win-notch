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
            Syntax.IsMatch(raw) || Sql.IsMatch(raw)) return ClipKind.Code;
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
