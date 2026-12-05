using Clockwork.I18n;

namespace Clockwork.Core;

// Clockwork keeps one tray entry per definition; menu order follows the action list.
public static class ActionTray
{
    public static IReadOnlyList<ActionDefinition> Actions(ActionLibraryDocument document)
    {
        var visible = document.TrayActions.ToHashSet(StringComparer.Ordinal);
        return document.Actions.Where(action => visible.Contains(action.Id)).ToArray();
    }
    public static ActionDefinition Resolve(ActionLibraryDocument document, string id)
        => document.TrayActions.Contains(id) && document.Actions.FirstOrDefault(action => action.Id == id) is { } action
            ? action : throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
}
