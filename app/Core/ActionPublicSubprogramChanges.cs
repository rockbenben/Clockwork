using System.Text.Json;

namespace Clockwork.Core;

public sealed record ActionPublicSubprogramChange(string Id, string Name, IReadOnlyList<ActionReference> References);

public static class ActionPublicSubprogramChanges
{
    private sealed record Port(string Name, ActionValueType Type, bool Input, bool Output, string DefaultValue, string TableColumns, string CSharpType);
    private static IEnumerable<Port> Signature(ActionSubprogram sub) => sub.Variables.Where(v => v.IsInput || v.IsOutput)
        .OrderBy(v => v.Name, StringComparer.Ordinal)
        .Select(v => new Port(v.Name, v.Type, v.IsInput, v.IsOutput, v.IsInput ? v.DefaultValue : "",
            v.Type == ActionValueType.Table ? JsonSerializer.Serialize(v.TableColumns ?? []) : "", v.Type == ActionValueType.Specified ? ActionExpression.TypeSignature(v.CSharpType) : ""));

    public static IReadOnlyList<ActionPublicSubprogramChange> Find(ActionLibraryDocument before, ActionLibraryDocument after,
        IReadOnlyList<Reminder>? reminders = null)
    {
        var previous = before.PublicSubprograms.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var changed = after.PublicSubprograms.Where(s => previous.TryGetValue(s.Id, out var old)
            && (s.Name != old.Name || !Signature(s).SequenceEqual(Signature(old)))).ToArray();
        if (changed.Length == 0) return [];
        var currentIndex = new ActionReferenceIndex(after, reminders);
        var previousIndex = new ActionReferenceIndex(before, reminders);
        return changed.Select(sub => new ActionPublicSubprogramChange(sub.Id, sub.Name,
            // A renamed text tool can disappear from the new graph; retain its former call site.
            currentIndex.ForSubprogram(sub.Id, ActionSubprogramScope.Public)
                .Concat(previousIndex.ForSubprogram(sub.Id, ActionSubprogramScope.Public))
                .GroupBy(r => (r.Kind, r.SourceActionId, r.SourceSubprogramId, r.SourceScope, r.Location, r.Indirect))
                .Select(g => g.OrderBy(r => r.Confidence == ActionReferenceConfidence.Confirmed ? 0 : 1).First())
                .ToArray())).ToArray();
    }
}
