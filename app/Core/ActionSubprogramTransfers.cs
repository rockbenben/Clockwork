using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionSubprogramTransfers
{
    public static ActionSubprogram CopyToLocal(ActionSubprogram source, ActionProgram target)
    {
        foreach (var step in ActionReferenceIndex.Steps(source.Steps).Where(s => s.Module == ActionUserInput.Key))
            if (step.Inputs.TryGetValue("extraSettings", out var binding) && target.Subprograms.Count > 0
                && (Dynamic(binding) || ActionTextTools.Parse("", binding.Value).Tools.Any(t => target.Subprograms.Any(s => s.Name == t.Subprogram))))
                throw new InvalidOperationException(Strings.Get("Flow_LocalDependency"));
        var copy = ConfigStore.DeepClone(source);
        copy.Id = Guid.NewGuid().ToString();
        foreach (var step in ActionReferenceIndex.Steps(copy.Steps))
        {
            step.Id = Guid.NewGuid().ToString();
            if (step.Module == "sys:subprogram" && step.SubprogramScope == ActionSubprogramScope.Public && step.SubprogramId == source.Id)
            { step.SubprogramScope = ActionSubprogramScope.Local; step.SubprogramId = copy.Id; }
        }
        target.Subprograms.Add(copy);
        return copy;
    }

    public static void PromoteToPublic(ActionProgram owner, ActionSubprogram source, List<ActionSubprogram> shared)
    {
        if (!owner.Subprograms.Contains(source) || shared.Any(s => s.Id == source.Id)) throw ActionModules.Invalid(source.Id);
        if ((shared.Any(s => s.Name == source.Name) || owner.Subprograms.Any(s => s != source && s.Name == source.Name))
            && ActionReferenceIndex.Steps(owner.Steps.Concat(owner.Subprograms.SelectMany(s => s.Steps)))
                .Any(s => s.Module == ActionUserInput.Key && s.Inputs.TryGetValue("extraSettings", out var binding)
                    && (Dynamic(binding) || ActionTextTools.Parse("", binding.Value).Tools.Any(t => t.Subprogram == source.Name))))
            throw new InvalidOperationException(Strings.Get("Flow_LocalDependency"));
        var copy = ConfigStore.DeepClone(source);
        foreach (var step in ActionReferenceIndex.Steps(copy.Steps).Where(s => s.Module == ActionUserInput.Key))
        {
            var binding = step.Inputs.GetValueOrDefault("extraSettings");
            if (binding == null) continue;
            if (Dynamic(binding)) throw new InvalidOperationException(Strings.Get("Flow_LocalDependency"));
            foreach (var tool in ActionTextTools.Parse("", binding.Value).Tools)
            {
                var (targets, scope) = ActionTextTools.Candidates(tool.Subprogram, owner.Subprograms, shared);
                if (scope == ActionSubprogramScope.Local && (targets.Length != 1 || targets[0].Id != source.Id)
                    || tool.Subprogram == source.Name && shared.Any(s => s.Name == source.Name))
                    throw new InvalidOperationException(Strings.Get("Flow_LocalDependency"));
            }
        }
        foreach (var step in ActionReferenceIndex.Steps(copy.Steps).Where(s => s.Module == "sys:subprogram" && s.SubprogramScope == ActionSubprogramScope.Local))
        {
            if (step.SubprogramId != source.Id) throw new InvalidOperationException(Strings.Get("Flow_LocalDependency"));
            step.SubprogramScope = ActionSubprogramScope.Public;
        }
        ActionProgramValidator.Validate(new() { Variables = copy.Variables, Steps = copy.Steps }, [], shared.Concat([copy]).ToList());
        foreach (var step in ActionReferenceIndex.Steps(owner.Steps.Concat(owner.Subprograms.Where(s => s != source).SelectMany(s => s.Steps))))
            if (step.Module == "sys:subprogram" && step.SubprogramScope == ActionSubprogramScope.Local && step.SubprogramId == source.Id)
                step.SubprogramScope = ActionSubprogramScope.Public;
        shared.Add(copy);
        owner.Subprograms.Remove(source);
    }
    private static bool Dynamic(ActionParameter binding) => binding.Variable.Length > 0 || binding.Value.StartsWith("$=", StringComparison.Ordinal) || binding.Value.StartsWith("$$", StringComparison.Ordinal);
}
