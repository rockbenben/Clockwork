using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionVariableChangeTests
{
    private static ActionProgram Seed()
    {
        var step = ActionSpecifiedTypeTests.Assign("$= {n} + 1");
        return new() { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "2" }, new() { Name = "later", Type = ActionValueType.Integer, DefaultValue = "$= {n} + 1" }], Steps = [step] };
    }
    [Fact]
    public void Rename_and_type_change_commit_together_keep_identities_and_update_later_defaults()
    {
        var program = Seed(); var variable = program.Variables[0]; var step = program.Steps[0]; var draft = ConfigStore.DeepClone(variable);
        draft.Name = "count"; draft.Type = ActionValueType.Specified; draft.CSharpType = "long"; draft.DefaultValue = "$= 2L";
        Assert.Same(variable, ActionVariableEditing.Change(program, variable, draft)); Assert.Same(step, program.Steps[0]);
        Assert.Equal("$= {count} + 1", step.Inputs["input"].Value); Assert.Equal("count", step.Outputs["output"]); Assert.Equal("$= {count} + 1", program.Variables[1].DefaultValue);
        var result = new ActionRuntime().Run(new() { Name = "changed", Content = program }, new() { OpenUrl = _ => { } }); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3L, result.Variables["count"]);
    }
    [Theory] [InlineData("duplicate")] [InlineData("syntax")] [InlineData("default")] [InlineData("state")] [InlineData("later")]
    public void Failed_changes_leave_all_definitions_bindings_and_defaults_untouched(string failure)
    {
        var program = Seed(); var original = program.Variables[0]; var candidate = ConfigStore.DeepClone(original); candidate.Name = "count";
        switch (failure)
        {
            case "duplicate": candidate.Name = "later"; break;
            case "syntax": candidate.Type = ActionValueType.Specified; candidate.CSharpType = "List<"; break;
            case "default": candidate.DefaultValue = "$= MissingFunction()"; break;
            case "state": candidate.Type = ActionValueType.Any; candidate.IsState = true; break;
            case "later": candidate.DefaultValue = "$= {later}"; break;
        }
        string before = JsonSerializer.Serialize(program); Assert.ThrowsAny<Exception>(() => ActionVariableEditing.Change(program, original, candidate)); Assert.Equal(before, JsonSerializer.Serialize(program)); Assert.Same(original, program.Variables[0]);
    }
    [Fact]
    public void Adding_a_variable_does_not_require_unrelated_unfinished_step_parameters_to_be_valid()
    {
        var program = new ActionProgram { Steps = [ActionSpecifiedTypeTests.Assign("$= Missing(")] };
        var variable = ActionVariableEditing.Change(program, null, new() { Name = "created", Type = ActionValueType.Boolean, DefaultValue = "true" }); Assert.Same(variable, Assert.Single(program.Variables)); Assert.Equal("$= Missing(", program.Steps[0].Inputs["input"].Value);
    }
    [Fact]
    public void Foreign_originals_and_reserved_or_empty_new_names_cannot_modify_the_program()
    {
        var program = Seed(); string before = JsonSerializer.Serialize(program);
        Assert.ThrowsAny<Exception>(() => ActionVariableEditing.Change(program, ConfigStore.DeepClone(program.Variables[0]), new() { Name = "x" }));
        foreach (string name in new[] { "", ActionModules.InputParameterName }) Assert.ThrowsAny<Exception>(() => ActionVariableEditing.Change(program, null, new() { Name = name }));
        Assert.Equal(before, JsonSerializer.Serialize(program));
    }
    [Fact]
    public void Missing_specified_dependencies_can_be_saved_and_fail_at_runtime_without_Any_fallback()
    {
        var program = new ActionProgram(); ActionVariableEditing.Change(program, null, ActionSpecifiedTypeTests.Variable("Unavailable.Package.Widget"));
        var result = new ActionRuntime().Run(new() { Name = "missing", Content = program }, new() { OpenUrl = _ => { } }); Assert.False(result.Completed); Assert.Equal("n", result.Failure?.ExpressionError?.VariableName);
    }
    [Fact]
    public void Accepted_table_columns_are_detached_from_the_modal_candidate()
    {
        var candidate = ActionTableTests.Variable(); var program = new ActionProgram(); var saved = ActionVariableEditing.Change(program, null, candidate);
        candidate.TableColumns![0].Name = "later edit"; Assert.Equal("id", saved.TableColumns![0].Name); Assert.NotSame(candidate.TableColumns[0], saved.TableColumns[0]);
    }
    [Fact]
    public void Confirming_defaults_compiles_without_executing_them()
    {
        string key = "cw-variable-change-" + Guid.NewGuid().ToString("N");
        try
        {
            var program = new ActionProgram(); ActionVariableEditing.Change(program, null, new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "$= ((Func<int>)(() => { AppDomain.CurrentDomain.SetData(\"" + key + "\", true); return 2; }))()" }); Assert.Null(AppDomain.CurrentDomain.GetData(key));
            var result = new ActionRuntime().Run(new() { Name = "default", Content = program }, new() { OpenUrl = _ => { } }); Assert.True(result.Completed); Assert.Equal(true, AppDomain.CurrentDomain.GetData(key));
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
    [Fact]
    public void Unresolved_module_rename_failures_cannot_leave_partial_reference_edits()
    {
        var program = Seed(); program.Steps.Add(new() { Module = "unavailable:module" }); var draft = ConfigStore.DeepClone(program.Variables[0]); draft.Name = "count";
        string before = JsonSerializer.Serialize(program); Assert.ThrowsAny<Exception>(() => ActionVariableEditing.Change(program, program.Variables[0], draft)); Assert.Equal(before, JsonSerializer.Serialize(program));
    }
    [Fact]
    public void Local_subprogram_edits_rewrite_their_own_body_without_renaming_the_callers_frame_or_ports()
    {
        var local = new ActionSubprogram { Id = "sub", Name = "sub", Variables = Seed().Variables, Steps = Seed().Steps }; var body = new ActionProgram { Variables = local.Variables, Steps = local.Steps };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = local.Id; call.Inputs["input:n"] = new() { Variable = "n" }; var main = Seed(); main.Steps = [call]; main.Subprograms.Add(local);
        var candidate = ConfigStore.DeepClone(body.Variables[0]); candidate.Name = "inside"; ActionVariableEditing.Change(body, body.Variables[0], candidate, [local]);
        Assert.Equal("$= {inside} + 1", local.Steps[0].Inputs["input"].Value); Assert.Equal("n", main.Variables[0].Name); Assert.Equal("n", call.Inputs["input:n"].Variable); Assert.True(call.Inputs.ContainsKey("input:n"));
    }
}
