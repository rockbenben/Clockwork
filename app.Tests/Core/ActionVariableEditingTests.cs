using Clockwork.Core;

namespace Clockwork.Tests.Core;

public sealed class ActionVariableEditingTests
{
    [Fact]
    public void Formula_strings_and_names_generated_at_runtime_are_not_guessed_as_references()
    {
        var ordinary = Input(ActionCompute.Key, "expression", "'{n}'");
        var enhanced = Input(ActionCompute.Key, "expression", "$= \"{n}\""); enhanced.Inputs["evalVar"].Value = "true";
        var program = Program(ordinary, enhanced);
        ActionVariableEditing.Rename(program, program.Variables[0], "count");
        Assert.Equal("'{n}'", ordinary.Inputs["expression"].Value);
        Assert.Equal("$= \"{n}\"", enhanced.Inputs["expression"].Value);
    }

    private static ActionProgram Program(params ActionProgramStep[] steps) => new()
    {
        Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "2" },
            new() { Name = "result", Type = ActionValueType.Integer }], Steps = [.. steps],
    };
    private static ActionProgramStep Input(string module, string key, string value)
    { var step = ActionModules.Create(module); step.Inputs[key].Value = value; return step; }

    [Fact]
    public void Rename_keeps_default_compute_if_and_loop_dataflow_connected()
    {
        var compute = Input(ActionCompute.Key, "expression", "{n} + 1"); compute.Inputs["evalVar"].Value = "true"; compute.Outputs["output"] = "result";
        var condition = Input("sys:if", "condition", "{n} == 2");
        condition.Then.Add(Input("sys:openUrl", "url", "$$https://example.invalid/{n}"));
        var repeat = Input("sys:repeat", "count", "{n}"); repeat.Inputs["repeatDelayMs"].Value = "0";
        var increment = Input(ActionAssignment.Key, "input", "$= {result} + 1"); increment.Outputs["output"] = "result"; repeat.Then.Add(increment);
        var program = Program(compute, condition, repeat);
        program.Variables.Add(new() { Name = "initial", Type = ActionValueType.Integer, DefaultValue = "$= {n} + 1" });
        ActionVariableEditing.Rename(program, program.Variables[0], "数量");
        Assert.Equal("$= {数量} + 1", program.Variables[2].DefaultValue);
        Assert.Equal("{数量} + 1", compute.Inputs["expression"].Value);
        Assert.Equal("{数量} == 2", condition.Inputs["condition"].Value);
        Assert.Equal("{数量}", repeat.Inputs["count"].Value);
        var opened = new List<string>(); var result = ActionFlowRunner.Run(program, new() { OpenUrl = opened.Add });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(["https://example.invalid/2"], opened);
        Assert.Equal(5L, result.Variables["result"]); Assert.Equal(3L, result.Variables["initial"]);
    }

    [Fact]
    public void Only_actual_references_change_in_defaults_interpolation_and_CSharp_tokens()
    {
        var raw = Input("sys:openUrl", "url", "literal {n}");
        var expression = Input(ActionAssignment.Key, "input", "$= new[] { {n}.ToString(), \"{n}\", @\"{n}\" } /* {n} */");
        var interpolation = Input("sys:openUrl", "url", "$$ {n} / {n} / {name} / {{n}} / { n }");
        var disabled = Input("sys:openUrl", "url", "$= {n}.ToString()"); disabled.Enabled = false;
        var literal = ActionModules.Create(ActionKeyInput.Key); literal.Inputs["keys"].Value = "$= {n}";
        var program = Program(raw, expression, interpolation, disabled, literal);
        program.Variables.AddRange([new() { Name = "plain", DefaultValue = "$$ {n}" },
            new() { Name = "quoted", DefaultValue = "$= \"{n}\"" }]);
        ActionVariableEditing.Rename(program, program.Variables[0], "value");
        Assert.Equal("literal {n}", raw.Inputs["url"].Value);
        Assert.Equal("$= new[] { {value}.ToString(), \"{n}\", @\"{n}\" } /* {n} */", expression.Inputs["input"].Value);
        Assert.Equal("$$ {value} / {value} / {name} / {{value}} / { n }", interpolation.Inputs["url"].Value);
        Assert.Equal("$= {value}.ToString()", disabled.Inputs["url"].Value);
        Assert.Equal("$= {n}", literal.Inputs["keys"].Value);
        Assert.Equal("$$ {n}", program.Variables[2].DefaultValue); Assert.Equal("$= \"{n}\"", program.Variables[3].DefaultValue);
    }

    [Theory]
    [InlineData(ActionSubprogramScope.Local)]
    [InlineData(ActionSubprogramScope.Public)]
    public void Main_and_subprogram_frames_remain_independent_and_call_port_keys_are_not_renamed(ActionSubprogramScope scope)
    {
        var inner = Input(ActionAssignment.Key, "input", "$= {n} + 1"); inner.Outputs["output"] = "n";
        var sub = new ActionSubprogram { Name = "independent", Variables = [new() { Name = "n", Type = ActionValueType.Integer, IsInput = true, IsOutput = true }], Steps = [inner] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.SubprogramScope = scope;
        call.Inputs["input:n"] = new() { Variable = "n" }; call.Outputs["output:n"] = "n";
        var program = Program(call);
        var shared = scope == ActionSubprogramScope.Public ? new[] { sub } : [];
        if (scope == ActionSubprogramScope.Local) program.Subprograms.Add(sub);
        ActionVariableEditing.Rename(program, program.Variables[0], "count", shared: shared);
        Assert.Equal("count", call.Inputs["input:n"].Variable); Assert.Equal("count", call.Outputs["output:n"]);
        Assert.Equal("n", sub.Variables[0].Name); Assert.Equal("$= {n} + 1", inner.Inputs["input"].Value);
        var definition = new ActionDefinition { Name = "caller", Content = program };
        var result = new ActionRuntime().Run(definition, new() { OpenUrl = _ => Assert.Fail("pure subprogram") },
            new() { Actions = [definition], PublicSubprograms = [.. shared] });
        Assert.True(result.Completed); Assert.Equal(3L, result.Variables["count"]);
        var body = new ActionProgram { Variables = sub.Variables, Steps = sub.Steps };
        ActionVariableEditing.Rename(body, sub.Variables[0], "inside");
        Assert.Equal("$= {inside} + 1", inner.Inputs["input"].Value); Assert.Equal("inside", inner.Outputs["output"]);
        Assert.True(call.Inputs.ContainsKey("input:n")); Assert.True(call.Outputs.ContainsKey("output:n"));
    }

    [Theory]
    [InlineData("[\"n\",\"result\"]")]
    [InlineData("n\r\nresult")]
    public void Captured_body_references_and_literal_capture_names_change_together(string names)
    {
        var schedule = ActionModules.Create(ActionAppointment.StepsModule); schedule.Inputs["capture"].Value = names;
        schedule.Then.Add(Input(ActionAssignment.Key, "input", "$= {n} + 1"));
        var program = Program(schedule); ActionVariableEditing.Rename(program, program.Variables[0], "count");
        Assert.Equal(new object[] { "count", "result" }, (IReadOnlyList<object>)ActionParameters.ConvertValue(schedule.Inputs["capture"].Value, ActionValueType.List));
        Assert.Equal("$= {count} + 1", schedule.Then[0].Inputs["input"].Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" n ")]
    [InlineData("{n}")]
    [InlineData("result")]
    [InlineData("quicker_in_param")]
    [InlineData("two words")]
    [InlineData("n-value")]
    [InlineData("123")]
    [InlineData("1abc")]
    [InlineData("@n")]
    public void An_invalid_or_duplicate_name_changes_nothing(string name)
    {
        var step = Input("sys:openUrl", "url", "$$https://example.invalid/{n}");
        var program = Program(step);
        Assert.Throws<System.IO.InvalidDataException>(() => ActionVariableEditing.Rename(program, program.Variables[0], name));
        Assert.Equal("n", program.Variables[0].Name); Assert.Equal("$$https://example.invalid/{n}", step.Inputs["url"].Value);
    }

    [Theory]
    [InlineData("中文_2")]
    [InlineData("count_2")]
    [InlineData("_name")]
    [InlineData("étoile")]
    [InlineData("class")]
    [InlineData("public")]
    [InlineData("object")]
    public void A_supported_name_remains_usable_in_expressions_after_rename_and_reload(string name)
    {
        var step = Input(ActionAssignment.Key, "input", "$= {n} + 1"); step.Outputs["output"] = "n";
        var program = Program(step); ActionVariableEditing.Rename(program, program.Variables[0], name);
        var restored = ConfigStore.DeepClone(program); ActionProgramValidator.Validate(restored);
        var result = ActionFlowRunner.Run(restored, new() { OpenUrl = _ => Assert.Fail("pure renamed expression") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3L, result.Variables[name]);
        ActionVariableEditing.Rename(restored, restored.Variables[0], "back");
        result = ActionFlowRunner.Run(restored, new() { OpenUrl = _ => Assert.Fail("pure reverse rename") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3L, result.Variables["back"]);
    }

    [Fact]
    public void Ordinary_CSharp_keywords_are_not_placeholders_without_a_matching_declaration()
    {
        var values = new Dictionary<string, object>();
        var booleans = Assert.IsType<bool[]>(ActionExpression.Evaluate("$= new[]{true}", values));
        Assert.Equal([true], booleans);
        Assert.Null(ActionExpression.Evaluate("$= new object[]{null}[0]", values));
        Assert.Equal(false, ActionExpression.Evaluate("$= {true}", new Dictionary<string, object> { ["true"] = false }));
    }

    [Fact]
    public void An_unresolved_module_cannot_partially_apply_the_rename()
    {
        var step = Input(ActionAssignment.Key, "input", "$= {n} + 1"); step.Outputs["output"] = "n";
        var program = Program(step, new() { Module = "missing:module" });
        Assert.ThrowsAny<Exception>(() => ActionVariableEditing.Rename(program, program.Variables[0], "count"));
        Assert.Equal("n", program.Variables[0].Name); Assert.Equal("n", step.Outputs["output"]); Assert.Equal("$= {n} + 1", step.Inputs["input"].Value);
    }

    [Fact]
    public void Naming_a_new_variable_does_not_turn_unset_bindings_into_references()
    {
        var step = Input("sys:openUrl", "url", "https://example.invalid"); step.Outputs["isSuccess"] = "";
        var variable = new ActionVariable(); var program = new ActionProgram { Variables = [variable], Steps = [step] };
        ActionVariableEditing.Rename(program, variable, "name");
        Assert.Empty(step.Inputs["url"].Variable); Assert.Empty(step.Outputs["isSuccess"]);
    }
}
