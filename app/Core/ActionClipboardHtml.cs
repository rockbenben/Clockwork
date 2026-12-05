using System.Globalization;
using System.IO;
using System.Text;

namespace Clockwork.Core;

public sealed record ActionClipboardHtml(string Fragment, string Document, string SourceUrl)
{
    private static readonly HashSet<string> HeaderNames = new(["Version", "StartHTML", "EndHTML", "StartFragment", "EndFragment", "StartSelection", "EndSelection", "SourceURL"], StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> Headers(string text)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) break;
            var name = line[..colon];
            if (!HeaderNames.Contains(name)) break;
            if (!headers.TryAdd(name, line[(colon + 1)..].Trim())) throw ActionModules.Invalid("HTML header " + name);
        }
        return headers;
    }

    public static string ReadSourceUrl(string text) => Headers(text).GetValueOrDefault("SourceURL", "");
    public static ActionClipboardHtml Parse(string text, byte[] bytes)
    {
        var headers = Headers(text);
        int? Offset(string name)
        {
            if (!headers.TryGetValue(name, out var value)) return null;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : throw ActionModules.Invalid(name);
        }
        string? Slice(string start, string end)
        {
            int? a = Offset(start), b = Offset(end);
            if (a == null && b == null || a == -1 && b == -1) return null;
            int terminator = Array.IndexOf(bytes, (byte)0); int limit = terminator < 0 ? bytes.Length : terminator;
            if (a is null or < 0 || b is null || b < a || b > limit) throw ActionModules.Invalid(start + "/" + end);
            return ActionClipboardText.Decoder("utf-8", 65001).GetString(bytes, a.Value, b.Value - a.Value);
        }
        string document = Slice("StartHTML", "EndHTML") ?? (headers.Count == 0 ? text : "");
        string? fragment = Slice("StartFragment", "EndFragment");
        if (Offset("StartHTML") is >= 0 and var docStart && Offset("EndHTML") is { } docEnd && Offset("StartFragment") is >= 0 and var fragmentStart && Offset("EndFragment") is { } fragmentEnd
            && (fragmentStart < docStart || fragmentEnd > docEnd)) throw ActionModules.Invalid("StartFragment/EndFragment");
        if (fragment == null)
        {
            string fallback = document.Length > 0 ? document : text;
            int start = fallback.IndexOf("<!--StartFragment", StringComparison.OrdinalIgnoreCase);
            int openEnd = start < 0 ? -1 : fallback.IndexOf("-->", start, StringComparison.Ordinal);
            int end = openEnd < 0 ? -1 : fallback.IndexOf("<!--EndFragment", openEnd + 3, StringComparison.OrdinalIgnoreCase);
            fragment = end < 0 ? document : fallback[(openEnd + 3)..end];
        }
        return new(fragment, document, headers.GetValueOrDefault("SourceURL", ""));
    }
}
