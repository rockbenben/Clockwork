using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionDefinitions
{
    internal static void ValidateMetadata(ActionDefinition action)
    {
        if (action == null || string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Name)
            || action.Content == null || action.Icon == null || action.Icon.Length > 32767 || action.Icon.Any(char.IsControl)
            || action.Description == null || action.RunOptions == null)
            throw new System.IO.InvalidDataException(Strings.Get("Input_Invalid"));
    }

    public static ActionDefinition ResolveId(ActionLibraryDocument document, string id)
        => document.Actions.FirstOrDefault(action => action.Id == id)
            ?? throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
    internal static string CandidateLabel(ActionDefinition action, ILookup<string, ActionDefinition> byName)
    {
        var sameName = byName[action.Name];
        if (sameName.Count() == 1) return action.Name;
        string id = action.Id[..Math.Min(8, action.Id.Length)];
        if (sameName.Any(other => other.Id != action.Id && other.Id.StartsWith(id, StringComparison.Ordinal)))
            id = action.Id;
        return $"{action.Name} [{id}]";
    }

    internal static Dictionary<string, string> ShortcutLabels(IEnumerable<ActionDefinition> actions)
    {
        var byName = actions.ToLookup(action => action.Name, StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in byName) {
            if (group.Count() == 1) {
                var only = group.First();
                labels.Add(only.Id, only.Name);
                continue;
            }
            foreach (var targets in group.GroupBy(action => (action.Content as LaunchOperation)?.Target, StringComparer.OrdinalIgnoreCase)) {
                foreach (var action in targets) {
                    string label = targets.Count() == 1 ? action.Name : CandidateLabel(action, byName);
                    labels.Add(action.Id, string.IsNullOrEmpty(targets.Key) ? label : label + " · " + targets.Key);
                }
            }
        }
        return labels;
    }

    public static ActionDefinition Fresh(ActionDefinition source)
    {
        var action = ConfigStore.DeepClone(source); action.Id = Guid.NewGuid().ToString();
        if (action.Content is ActionProgram program)
            foreach (var step in ActionReferenceIndex.Steps(program.Steps.Concat(program.Subprograms.SelectMany(s => s.Steps))))
                step.Id = Guid.NewGuid().ToString();
        return action;
    }

    public static ActionDefinition Combine(ActionLibraryDocument document, IEnumerable<string> selected, bool useSelectionOrder = false)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var chosen = selected.Where(ids.Add).ToArray();
        var libraryOrder = document.Actions.Select(action => action.Id).Where(ids.Contains).ToArray();
        if (ids.Count < 2 || libraryOrder.Length != ids.Count || !ids.SetEquals(libraryOrder))
            throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
        var order = useSelectionOrder ? chosen : libraryOrder;
        var program = new ActionProgram();
        foreach (var id in order)
        {
            var step = ActionModules.Create("sys:runAction");
            step.Inputs["actionId"].Value = id;
            program.Steps.Add(step);
        }
        return new() { Name = Strings.Lf("Group_CombinedName", order.Length), Content = program };
    }

    // Only offer the checklist for an ordinary sequence. A workflow with bindings, disabled
    // steps or custom failure policies needs its full editor to retain their meaning.
    internal static string[] SimpleCombinationTargets(ActionDefinition? action, ActionLibraryDocument catalog)
    {
        if (action?.Content is not ActionProgram { Variables.Count: 0, Subprograms.Count: 0 } program || program.Steps.Count < 2) return [];
        var ports = ActionModules.Get("sys:runAction").Inputs;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var step in program.Steps)
        {
            if (step.Module != "sys:runAction" || !step.Enabled || step.Outputs.Count != 0 || step.Then.Count != 0 || step.Else.Count != 0
                || step.Timing != null || step.SubprogramId.Length != 0
                || step.Inputs.GetValueOrDefault("actionId") is not { Variable.Length: 0, Value: { Length: > 0 } id }
                || id.StartsWith("$=", StringComparison.Ordinal) || id.StartsWith("$$", StringComparison.Ordinal) || !seen.Add(id)) return [];
            if (step.Inputs.Any(pair => pair.Key != "actionId" && (pair.Value.Variable.Length != 0
                || !ports.Any(port => port.Key == pair.Key && port.DefaultValue == pair.Value.Value)))) return [];
            order.Add(id);
        }
        // Name-based calls deliberately follow name resolution, including ambiguity.
        // Converting those into ID references would change an existing workflow.
        seen.ExceptWith(catalog.Actions.Select(a => a.Id));
        return catalog.Actions.Any(a => seen.Contains(a.Name)) ? [] : order.ToArray();
    }
}
