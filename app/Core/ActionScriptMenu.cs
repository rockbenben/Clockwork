using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

internal sealed record ActionScriptMenu(string Definition, IReadOnlyList<ActionMenuItem> Items)
{
    public static ActionScriptMenu? Parse(string? definition)
    {
        if (definition == null) return null;
        var items = new List<ActionMenuItem>(); ActionMenuItem? group = null; int number = 0;
        ArgumentException Error() => new(Strings.Lf("ActionMenu_InvalidLine", number), nameof(definition));
        using var reader = new StringReader(definition);
        while (reader.ReadLine() is { } line)
        {
            if (++number > 100) throw new ArgumentOutOfRangeException(nameof(definition));
            if (string.IsNullOrWhiteSpace(line)) continue;
            string body = line.TrimStart();
            if (body.StartsWith("|=", StringComparison.Ordinal)) throw Error();
            bool parent = body.StartsWith("[+]", StringComparison.Ordinal), child = body.StartsWith("[-]", StringComparison.Ordinal);
            if (parent || child) body = body[3..];
            if (child && group == null) throw Error();
            if (!child) group = null;
            if (body.TrimEnd() == "----" && !parent)
            {
                (child ? group!.Children : items).Add(new("", "", "", null, "", true, number)); continue;
            }
            int bar = parent ? -1 : body.IndexOf('|');
            if (!parent && bar < 0) throw Error();
            string title = (bar < 0 ? body : body[..bar]).Trim(); string parameter = bar < 0 ? "" : body[(bar + 1)..];
            if (parameter.StartsWith("qk-script-menu:", StringComparison.Ordinal)) throw Error();
            string icon = ""; string? color = null;
            if (title.StartsWith('['))
            {
                int close = title.IndexOf(']'); if (close < 0 || !title.StartsWith("[fa:", StringComparison.Ordinal)) throw Error();
                var parts = title[4..close].Split(':');
                if (parts.Length is < 1 or > 2 || string.IsNullOrWhiteSpace(parts[0])) throw Error();
                icon = parts[0];
                if (parts.Length == 2)
                {
                    color = parts[1]; if (color.Length != 7 || color[0] != '#' || !color[1..].All(Uri.IsHexDigit)) throw Error();
                }
                title = title[(close + 1)..].Trim();
            }
            if (title.Length == 0 && icon.Length == 0) throw Error();
            var item = new ActionMenuItem(title, "", icon, color, parameter, false, number) { IsGroup = parent };
            (child ? group!.Children : items).Add(item);
            if (parent) group = item;
        }
        return new(definition, items);
    }
}
