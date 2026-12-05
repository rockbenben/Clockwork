namespace Clockwork.Core;

internal sealed record MissingCallBinding(string Name, bool Output)
{
    private string Prefix => Output ? "output:" : "input:";
    internal string Key => Prefix + Name;

    internal static IEnumerable<MissingCallBinding> Find(ActionProgramStep step, ActionSubprogram target)
    {
        foreach (var key in step.Inputs.Keys.Where(k => k.StartsWith("input:", StringComparison.Ordinal)))
            if (!target.Variables.Any(v => v.IsInput && v.Name == key[6..])) yield return new(key[6..], false);
        foreach (var key in step.Outputs.Keys.Where(k => k.StartsWith("output:", StringComparison.Ordinal)))
            if (!target.Variables.Any(v => v.IsOutput && v.Name == key[7..])) yield return new(key[7..], true);
    }

    internal IEnumerable<string> Replacements(ActionProgramStep step, ActionSubprogram target) => target.Variables
        .Where(v => Output ? v.IsOutput && !step.Outputs.ContainsKey(Prefix + v.Name)
            : v.IsInput && !step.Inputs.ContainsKey(Prefix + v.Name)).Select(v => v.Name);

    internal void Replace(ActionProgramStep step, ActionSubprogram target, string? name)
    {
        if (name != null && !Replacements(step, target).Contains(name)) return;
        if (Output)
        {
            if (step.Outputs.Remove(Key, out var destination) && name != null) step.Outputs.Add(Prefix + name, destination);
        }
        else if (step.Inputs.Remove(Key, out var source) && name != null) step.Inputs.Add(Prefix + name, source);
    }
}

// Use both the owning body and target ID: independent snapshots can share step IDs.
internal sealed record PublicCallSite(string? ActionId, string? SubprogramId, string StepId, string TargetId)
{
    internal static PublicCallSite? From(ActionReference reference) =>
        reference is { Kind: ActionReferenceKind.SubprogramCall, Confidence: ActionReferenceConfidence.Confirmed,
            Indirect: false, PublicTargetId: { } target }
            ? new(reference.SourceActionId, reference.SourceSubprogramId, reference.Location, target) : null;

    internal ActionProgramStep? Locate(ActionLibraryDocument document)
    {
        List<ActionProgramStep>? steps;
        if (ActionId == null) steps = document.PublicSubprograms.FirstOrDefault(s => s.Id == SubprogramId)?.Steps;
        else
        {
            var owners = document.Actions.Concat(document.Templates.Select(t => t.Definition))
                .Concat(document.StartupTriggers.Select(t => t.Snapshot).OfType<ActionDefinition>())
                .Concat(document.HotkeyTriggers.Select(t => t.Snapshot).OfType<ActionDefinition>())
                .Concat(document.GestureRules.Select(t => t.Snapshot).OfType<ActionDefinition>());
            if (owners.FirstOrDefault(a => a.Id == ActionId)?.Content is not ActionProgram body) return null;
            steps = SubprogramId == null ? body.Steps : body.Subprograms.FirstOrDefault(s => s.Id == SubprogramId)?.Steps;
        }
        return steps == null ? null : ActionReferenceIndex.Steps(steps).FirstOrDefault(s => s.Id == StepId
            && s.Module == "sys:subprogram" && s.SubprogramScope == ActionSubprogramScope.Public && s.SubprogramId == TargetId);
    }
}

internal sealed class PublicCallRepairs(ActionLibraryDocument document)
{
    internal HashSet<PublicCallSite> Edited { get; } = [];

    internal (PublicCallSite Site, ActionProgramStep Step, ActionSubprogram Target)? Resolve(ActionReference reference)
    {
        if (PublicCallSite.From(reference) is not { } site || site.Locate(document) is not { } step
            || document.PublicSubprograms.FirstOrDefault(s => s.Id == site.TargetId) is not { } target) return null;
        return (site, step, target);
    }

    // Nested editors own separate drafts. Transfer only bindings explicitly changed in this editor.
    internal void CopyTo(ActionLibraryDocument destination)
    {
        foreach (var site in Edited)
        {
            if (site.Locate(document) is not { } source || site.Locate(destination) is not { } target) continue;
            target.Inputs = ConfigStore.DeepClone(source.Inputs);
            target.Outputs = new(source.Outputs);
        }
    }
}
