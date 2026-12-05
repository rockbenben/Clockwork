namespace Clockwork.Core;

// File-deletion protection inspects saved targets without evaluating expressions or running code.
public static class ActionFileReferences
{
    public static bool Contains(ActionLibraryDocument document, string path, IEnumerable<Reminder>? reminders = null)
    {
        path = LaunchTarget.NormalizeTarget(path);
        if (string.IsNullOrEmpty(path)) return false;
        bool RefersToFile(ActionContent content)
        {
            if (content is not ActionTemplateCall call) return Refers(content, path);
            var body = call.Apply(call.Source(document));
            if (Refers(body, path)) return true;
            if (body is not ActionProgram program) return false;
            var paths = program.Variables.Where(variable => SameTarget(variable.DefaultValue, path))
                .Select(variable => variable.Name).ToHashSet(StringComparer.Ordinal);
            var alternatives = program.Variables.Where(v => v.DefaultValue.Split('\n').Any(value => SameTarget(value, path)))
                .Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
            return ActionReferenceIndex.Steps(program.Steps).Any(step =>
                step.Module is ActionRun.Key or ActionLaunch.ProgramKey or ActionLaunch.FileKey or ActionLaunch.FolderKey
                && (step.Inputs.GetValueOrDefault("path") is { Variable.Length: > 0 } input && paths.Contains(input.Variable)
                    || step.Inputs.GetValueOrDefault("alternativePath") is { Variable.Length: > 0 } alternate && alternatives.Contains(alternate.Variable)));
        }
        return document.Actions.Any(action => RefersToFile(action.Content))
            || document.Templates.Any(preset => RefersToFile(new ActionTemplateCall { Key = preset.Key }))
            || document.PanelLocations.Any(entry => entry.Template != null && RefersToFile(entry.Template))
            || document.PanelLocations.Any(entry => entry.DirectLaunch is { } launch && Refers(launch.Operation, path))
            || document.StartupTriggers.Any(entry => entry.Snapshot is { } snapshot && RefersToFile(snapshot.Content))
            || document.HotkeyTriggers.Any(rule => rule.Snapshot is { } snapshot && RefersToFile(snapshot.Content))
            || document.GestureRules.Any(rule => rule.Snapshot is { } snapshot && RefersToFile(snapshot.Content))
            || document.PublicSubprograms.Any(subprogram => Refers(subprogram.Steps, path))
            || reminders?.Any(reminder => reminder.LibraryAction?.Snapshot is { } snapshot && RefersToFile(snapshot.Content)) == true;
    }

    private static bool Refers(ActionContent content, string path) => content switch
    {
        LaunchOperation launch => SameTarget(launch.Target, path),
        ActionProgram program => Refers(program.Steps, path) || program.Subprograms.Any(subprogram => Refers(subprogram.Steps, path)),
        _ => false,
    };

    private static bool Refers(IEnumerable<ActionProgramStep> steps, string path)
        => ActionReferenceIndex.Steps(steps).Any(step => step.Module is ActionRun.Key or ActionLaunch.ProgramKey or ActionLaunch.FileKey or ActionLaunch.FolderKey
            && (Matches(step.Inputs.GetValueOrDefault("path"), path)
                || Matches(step.Inputs.GetValueOrDefault("alternativePath"), path, multiline: true)
                || step.Inputs.GetValueOrDefault("path")?.Value.StartsWith("$=", StringComparison.Ordinal) == true
                    && TaskLaunchStep.Read(step)?.Operation is StartProgramOperation app
                    && (SameTarget(app.Target, path) || app.AlternativePath.Split('\n').Any(value => SameTarget(value, path)))));

    private static bool Matches(ActionParameter? parameter, string path, bool multiline = false)
    {
        if (parameter == null || parameter.Variable.Length > 0 || TaskLaunchStep.ReadLiteral(parameter.Value) is not { } literal) return false;
        return multiline
            ? literal.Split('\n').Any(value => SameTarget(value, path))
            : SameTarget(literal, path);
    }
    private static bool SameTarget(string target, string path)
        => string.Equals(LaunchTarget.NormalizeTarget(target), path, StringComparison.OrdinalIgnoreCase);
}
