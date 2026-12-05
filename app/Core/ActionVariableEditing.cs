namespace Clockwork.Core;

public static class ActionVariableEditing
{
    public static ActionVariable Change(ActionProgram program, ActionVariable? original, ActionVariable candidate,
        IReadOnlyList<ActionSubprogram>? local = null, IReadOnlyList<ActionSubprogram>? shared = null)
    {
        int index = original == null ? program.Variables.Count : program.Variables.IndexOf(original);
        if (index < 0) throw ActionModules.Invalid(candidate.Name);
        var draft = ConfigStore.DeepClone(candidate); var probe = ConfigStore.DeepClone(program);
        if (original == null) probe.Variables.Add(draft);
        else
        {
            Rename(probe, probe.Variables[index], draft.Name, local, shared);
            probe.Variables[index] = draft;
        }
        // Validate declarations without running defaults or requiring unrelated unfinished steps to be valid.
        ActionProgramValidator.Validate(new() { Variables = probe.Variables });
        if (original == null) { program.Variables.Add(draft); return draft; }
        Rename(program, original, draft.Name, local, shared);
        original.Type = draft.Type; original.CSharpType = draft.CSharpType; original.DefaultValue = draft.DefaultValue;
        original.TableColumns = draft.TableColumns; original.IsInput = draft.IsInput; original.IsOutput = draft.IsOutput; original.IsState = draft.IsState;
        return original;
    }
    public static void Rename(ActionProgram program, ActionVariable variable, string name,
        IReadOnlyList<ActionSubprogram>? local = null, IReadOnlyList<ActionSubprogram>? shared = null)
    {
        if (!program.Variables.Contains(variable) || string.IsNullOrWhiteSpace(name) || !ActionExpression.IsVariableName(name)
            || name == ActionModules.InputParameterName
            || program.Variables.Any(v => !ReferenceEquals(v, variable) && v.Name == name))
            throw ActionModules.Invalid(name);
        string old = variable.Name;
        if (old == name) return;
        var edits = new List<Action>();
        string Expression(string text)
        {
            foreach (var reference in ActionExpression.ReferencedVariables(text, program.Variables.Select(v => v.Name)).Where(r => r.Name == old).Reverse())
                text = text.Remove(reference.Offset + 1, reference.Length - 2).Insert(reference.Offset + 1, name);
            return text;
        }
        string Input(string text, ActionValueType type, bool formula = false)
            => text.StartsWith("$$", StringComparison.Ordinal) ? ActionParameters.RenameInterpolation(text, old, name)
                : text.StartsWith("$=", StringComparison.Ordinal) ? Expression(text)
                : formula || type == ActionValueType.Boolean || ActionModules.IsNumeric(type) ? Expression("$=" + text)[2..] : text;
        if (old.Length > 0)
        {
            foreach (var declaration in program.Variables.Where(v => v.Type is not (ActionValueType.Table or ActionValueType.Image)))
                if (declaration.HasDefaultExpression)
                {
                    string rewritten = Expression(declaration.DefaultValue);
                    if (rewritten != declaration.DefaultValue) edits.Add(() => declaration.DefaultValue = rewritten);
                }
            foreach (var step in ActionReferenceIndex.Steps(program.Steps))
            {
                var module = ActionModules.Get(step.Module);
                var definitions = step.SubprogramScope == ActionSubprogramScope.Public ? shared : local ?? program.Subprograms;
                if (step.Module != "sys:subprogram" || definitions?.Any(s => s.Id == step.SubprogramId) == true)
                    module = ActionModules.Get(step, local ?? program.Subprograms, shared);
                bool computeFormula = step.Module == ActionCompute.Key && step.Inputs.GetValueOrDefault("evalVar") is { Variable.Length: 0 } mode
                    && bool.TryParse(mode.Value, out bool enhanced) && enhanced;
                foreach (var (key, binding) in step.Inputs)
                {
                    var port = module.Inputs.FirstOrDefault(port => port.Key == key);
                    if (port?.LiteralOnly == true) continue;
                    if (binding.Variable == old) edits.Add(() => binding.Variable = name);
                    if (port != null)
                    {
                        string rewritten = Input(binding.Value, port.Type, computeFormula && key == "expression");
                        if (step.Module == ActionAppointment.StepsModule && key == "capture" && binding.Variable.Length == 0
                            && !binding.Value.StartsWith("$$", StringComparison.Ordinal) && !binding.Value.StartsWith("$=", StringComparison.Ordinal))
                        {
                            try
                            {
                                var names = (IReadOnlyList<object>)ActionParameters.ConvertValue(binding.Value, ActionValueType.List);
                                if (names.All(item => item is string) && names.Any(item => Equals(item, old)))
                                    rewritten = System.Text.Json.JsonSerializer.Serialize(names.Select(item => Equals(item, old) ? name : item));
                            }
                            catch (System.IO.InvalidDataException) { /* Leave an unfinished capture list available for correction. */ }
                        }
                        if (rewritten != binding.Value) edits.Add(() => binding.Value = rewritten);
                    }
                }
                foreach (var (key, receiver) in step.Outputs)
                    if (receiver == old) edits.Add(() => step.Outputs[key] = name);
            }
        }
        // Build every edit first so an unresolved module cannot leave half of a rename applied.
        foreach (var edit in edits) edit();
        if (!string.IsNullOrWhiteSpace(variable.SettingLabel) && old.Length > 0) variable.SettingKey ??= old;
        variable.Name = name;
    }
}
