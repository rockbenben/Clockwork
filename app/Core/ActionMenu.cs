using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionMenuItem(string Title, string Tooltip, string Icon, string? Color,
    string Parameter, bool Separator, int Line)
{
    public List<ActionMenuItem> Children { get; } = [];
    public bool IsGroup { get; init; }
}

public sealed record ActionMenuRequest(ActionDefinition Action, ActionLibraryDocument Document,
    IReadOnlyList<ActionMenuItem> Items, bool OnlyCustom);

public static class ActionMenu
{
    public static bool HasCommands(IReadOnlyList<ActionMenuItem> items)
    {
        var pending = new Stack<ActionMenuItem>(items);
        while (pending.TryPop(out var item))
        {
            if (!item.Separator && !item.IsGroup && item.Children.Count == 0) return true;
            foreach (var child in item.Children) pending.Push(child);
        }
        return false;
    }

    internal static IReadOnlyList<ActionMenuItem> Compose(ActionDefinition action, ActionScriptMenu? additional, string? savedScriptSource = null)
        => (savedScriptSource == null ? [] : ActionScriptMenus.Items(action.Id, savedScriptSource)).Concat(Parse(action.MenuDefinition)).Concat(additional?.Items ?? []).ToArray();

    public static IReadOnlyList<ActionMenuItem> Parse(string text)
    {
        if (text == null) throw Error(1);
        var roots = new List<ActionMenuItem>();
        var levels = new List<(int Indent, List<ActionMenuItem> Items)> { (0, roots) };
        char? indentation = null;
        int lineNumber = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            int indent = 0;
            while (indent < line.Length && line[indent] is ' ' or '\t') indent++;
            var body = line[indent..];
            if (body.StartsWith("////", StringComparison.Ordinal)) continue;
            for (int i = 0; i < indent; i++)
            {
                indentation ??= line[i];
                if (line[i] != indentation) throw Error(lineNumber);
            }
            if (indent > levels[^1].Indent)
            {
                var parent = levels[^1].Items.LastOrDefault();
                if (parent == null || parent.Separator) throw Error(lineNumber);
                levels.Add((indent, parent.Children));
            }
            else
            {
                while (levels.Count > 1 && indent < levels[^1].Indent) levels.RemoveAt(levels.Count - 1);
                if (indent != levels[^1].Indent) throw Error(lineNumber);
            }
            if (body.TrimEnd() == "----")
            {
                levels[^1].Items.Add(new("", "", "", null, "", true, lineNumber));
                continue;
            }
            int bar = body.IndexOf('|');
            string appearance = (bar < 0 ? body : body[..bar]).Trim();
            string parameter = bar < 0 ? "" : body[(bar + 1)..];
            string icon = "", tooltip = "";
            string? color = null;
            if (appearance.StartsWith('['))
            {
                int close = appearance.IndexOf(']');
                if (close < 0 || !appearance.StartsWith("[fa:", StringComparison.Ordinal)) throw Error(lineNumber);
                var parts = appearance[4..close].Split(':');
                if (parts.Length is < 1 or > 2 || string.IsNullOrWhiteSpace(parts[0])) throw Error(lineNumber);
                icon = parts[0];
                if (parts.Length == 2)
                {
                    color = parts[1];
                    if (color.Length != 7 || color[0] != '#' || !color[1..].All(Uri.IsHexDigit)) throw Error(lineNumber);
                }
                appearance = appearance[(close + 1)..].Trim();
            }
            if (appearance.EndsWith(')') && appearance.LastIndexOf('(') is var open && open >= 0)
            {
                tooltip = appearance[(open + 1)..^1];
                appearance = appearance[..open].TrimEnd();
            }
            if (appearance.Length == 0 && tooltip.Length == 0 && icon.Length == 0) throw Error(lineNumber);
            levels[^1].Items.Add(new(appearance, tooltip, icon, color, parameter, false, lineNumber));
        }
        return roots;
    }

    private static InvalidDataException Error(int line) => new(Strings.Lf("ActionMenu_InvalidLine", line));
}
