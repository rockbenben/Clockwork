using System.Security.Cryptography;
using System.IO;
using System.Text;
using Clockwork.I18n;

namespace Clockwork.Core;

internal sealed record ActionScriptMenuCall(string Method, string? SourceHash);

internal static class ActionScriptMenus
{
    internal const string Prefix = "qk-script-menu:";
    internal static string Hash(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    private static ActionScriptException Error(string message, string code = "INVALID_ARGUMENT")
        => new(ActionScriptStage.Runtime, 1, 1, code, message) { OperationId = "ActionMenu" };
    private static ActionScriptException Invalid(ActionScriptMenuEntry entry)
        => ActionScriptCompiler.Failure(ActionScriptStage.Compile, entry.Line, entry.Column, "INVALID_MENU", Strings.Get("Script_InvalidMenu"));

    internal static void Validate(IReadOnlyList<ActionScriptMenuEntry> entries)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Title.Split('/').Any(string.IsNullOrWhiteSpace) || !paths.Add(entry.Title)) throw Invalid(entry);
            if (entry.Icon.Length > 0)
            {
                try
                {
                    var items = ActionMenu.Parse("[" + entry.Icon + "]menu|");
                    if (items.Count != 1 || "fa:" + items[0].Icon + (items[0].Color == null ? "" : ":" + items[0].Color) != entry.Icon)
                        throw Invalid(entry);
                }
                catch (InvalidDataException) { throw Invalid(entry); }
            }
        }
        foreach (var entry in entries)
            if (entries.Any(other => other.Title.StartsWith(entry.Title + "/", StringComparison.Ordinal))) throw Invalid(entry);
    }

    internal static IReadOnlyList<ActionMenuItem> Items(string actionId, string source)
    {
        var roots = new List<ActionMenuItem>(); var groups = new Dictionary<string, ActionMenuItem>(StringComparer.Ordinal);
        string hash = Hash(source);
        foreach (var entry in ActionScriptCompiler.AnalyzeMenus(source))
        {
            var path = entry.Title.Split('/'); var parent = roots;
            for (int i = 0; i < path.Length - 1; i++)
            {
                string key = string.Join('/', path.Take(i + 1));
                if (!groups.TryGetValue(key, out var group))
                {
                    group = new(path[i], "", "", null, "", false, entry.Line) { IsGroup = true }; groups.Add(key, group); parent.Add(group);
                }
                parent = group.Children;
            }
            var icon = entry.Icon.Length == 0 ? null : ActionMenu.Parse("[" + entry.Icon + "]menu|")[0];
            string parameter = Prefix + Uri.EscapeDataString(actionId) + ":" + hash + ":" + Uri.EscapeDataString(entry.Method);
            parent.Add(new(path[^1], entry.Description, icon?.Icon ?? "", icon?.Color, parameter, false, entry.Line));
        }
        return roots;
    }

    internal static ActionScriptMenuCall? Resolve(ActionDefinition action, ActionFlowHost host, string? input)
    {
        if (host.PreviewScriptMenuMethod is { } preview)
        {
            if (host.Invocation.Source != ActionEntrySource.Preview || action.Content is not ScriptOperation script
                || !ActionScriptCompiler.AnalyzeMenus(script.Source).Any(menu => menu.Method == preview)) throw Error(Strings.Get("Script_InvalidMenu"));
            return new(preview, null);
        }
        if (host.Invocation.Source != ActionEntrySource.ContextMenu || input?.StartsWith(Prefix, StringComparison.Ordinal) != true) return null;
        var parts = input[Prefix.Length..].Split(':');
        if (parts.Length != 3 || Uri.EscapeDataString(action.Id) != parts[0] || action.Content is not ScriptOperation selected)
            throw Error(Strings.Get("Script_MenuSourceChanged"));
        VerifySource(action.Id, selected.Source, host, parts[1]);
        string method = Uri.UnescapeDataString(parts[2]);
        if (Uri.EscapeDataString(method) != parts[2] || !ActionScriptCompiler.AnalyzeMenus(selected.Source).Any(menu => menu.Method == method))
            throw Error(Strings.Get("Script_MenuSourceChanged"));
        return new(method, parts[1]);
    }

    internal static void VerifySource(string actionId, string source, ActionFlowHost host, string expected)
    {
        var read = host.ReadSavedScriptSource ?? throw Error(Strings.Get("Flow_OpUnavailable"), "HOST_UNAVAILABLE");
        string? saved;
        try { saved = read(actionId); }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit and not OperationCanceledException)
        { throw ActionScriptExecution.PreparationError(error); }
        if (Hash(source) != expected || saved == null || Hash(saved) != expected) throw Error(Strings.Get("Script_MenuSourceChanged"));
    }
}
