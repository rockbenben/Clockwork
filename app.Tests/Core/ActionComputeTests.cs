using System.Globalization;
using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Xunit;

namespace Clockwork.Tests.Core;

public sealed class ActionComputeTests
{
    private static ActionModuleResult Compute(string formula, bool enhanced = false,
        IReadOnlyDictionary<string, object>? values = null, Func<bool>? cancelled = null)
        => ActionCompute.Execute(key => key == "expression" ? formula : enhanced,
            code => ActionExpression.Evaluate(code, values ?? new Dictionary<string, object>()), cancelled ?? (() => false));

    private static ActionProgramStep Step(string formula, bool enhanced = false, bool stop = true)
    {
        var step = ActionModules.Create(ActionCompute.Key);
        step.Inputs["expression"].Value = formula;
        step.Inputs["evalVar"].Value = enhanced ? "true" : "false";
        step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "value" };
        return step;
    }

    private static ActionProgram Program(params ActionProgramStep[] steps) => new()
    {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" },
            new() { Name = "value", Type = ActionValueType.Any, DefaultValue = "old" },
            new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "2" }], Steps = [.. steps],
    };
    private static ActionFlowHost Host(List<string>? opened = null) => new() { OpenUrl = url =>
    {
        if (opened == null) Assert.Fail("pure compute must not open a URL");
        else opened.Add(url);
    } };

    [Fact]
    public void Contract_matches_the_target_metadata_and_required_formula()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerComputeContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "app.Tests", "Fixtures", "QuickerComputeContract.json")));
        var module = ActionModules.Get(ActionCompute.Key);
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            var expected = json.RootElement.GetProperty(name).EnumerateArray().ToArray();
            Assert.Equal(expected.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var declared = expected.Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(declared.GetProperty("type").GetString(), port.Type.ToString());
                if (name == "inputs") Assert.Equal(declared.GetProperty("defaultValue").GetString(), ActionModules.Create(module.Key).Inputs[port.Key].Value);
            }
        }
        Assert.True(module.Inputs.Single(p => p.Key == "expression").Required);
    }

    [Theory]
    [InlineData("3*5+20", 35)]
    [InlineData("50 * 2 * Sqrt(40)", 632.4555320336759)]
    [InlineData("Acos(1)", 0)]
    [InlineData("Asin(0)", 0)]
    [InlineData("Atan(0)", 0)]
    [InlineData("Ceiling(1.5)", 2)]
    [InlineData("Cos(0)", 1)]
    [InlineData("Exp(0)", 1)]
    [InlineData("Floor(1.5)", 1)]
    [InlineData("IEEERemainder(3,2)", -1)]
    [InlineData("Log(1,10)", 0)]
    [InlineData("Log10(1)", 0)]
    [InlineData("Max(1,2)", 2)]
    [InlineData("Min(1,2)", 1)]
    [InlineData("Pow(3,2)", 9)]
    [InlineData("Round(3.222,2)", 3.22)]
    [InlineData("Sign(-10)", -1)]
    [InlineData("Sin(0)", 0)]
    [InlineData("Sqrt(4)", 2)]
    [InlineData("Tan(0)", 0)]
    [InlineData("Truncate(1.7)", 1)]
    [InlineData("5 ^ 3", 6)]
    [InlineData("1 << 3", 8)]
    public void Ordinary_mode_uses_the_documented_NCalc_math(string formula, double expected)
    {
        var result = Compute(formula);
        Assert.True(result.Success, result.Error);
        Assert.Equal(expected, Convert.ToDouble(result.Outputs["output"], CultureInfo.InvariantCulture), 10);
        Assert.Equal(true, result.Outputs["isSuccess"]);
    }

    [Theory]
    [InlineData("15>6", true)]
    [InlineData("30 > 5 and 30 < 20", false)]
    [InlineData("in(1+1,1,2,3)", true)]
    [InlineData("not false && 2 <> 3", true)]
    public void Ordinary_booleans_remain_typed(string formula, bool expected)
        => Assert.Equal(expected, Assert.IsType<bool>(Compute(formula).Outputs["output"]));

    [Fact]
    public void Ordinary_text_decimal_and_UTC_timestamp_outputs_keep_their_types()
    {
        Assert.Equal("value is true", Compute("if(3%2=1,'value is true','value is false')").Outputs["output"]);
        Assert.Equal(1m, Assert.IsType<decimal>(Compute("Abs(-1)").Outputs["output"]));
        var time = Assert.IsType<DateTime>(Compute("UnixTimestampToDateTime(1552437663)").Outputs["output"]);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1552437663).UtcDateTime, time);
        Assert.Equal(DateTimeKind.Utc, time.Kind);
    }

    [Theory]
    [InlineData("1+", ActionExpressionStage.Parse)]
    [InlineData("UnknownFunction(1)", ActionExpressionStage.Runtime)]
    [InlineData("UnixTimestampToDateTime(1.5)", ActionExpressionStage.Runtime)]
    [InlineData("UnixTimestampToDateTime()", ActionExpressionStage.Runtime)]
    [InlineData("Abs(1,2)", ActionExpressionStage.Runtime)]
    public void Ordinary_failures_return_false_without_a_fabricated_output(string formula, ActionExpressionStage stage)
    {
        var result = Compute(formula);
        Assert.False(result.Success);
        Assert.Equal(false, result.Outputs["isSuccess"]);
        Assert.False(result.Outputs.ContainsKey("output"));
        Assert.Equal(stage, result.ExpressionError!.Stage);
        Assert.Equal(formula, result.ExpressionError.Expression);
    }

    [Fact]
    public void Enhanced_mode_uses_the_current_variable_frame_and_CSharp_Math()
    {
        var values = new Dictionary<string, object> { ["n"] = 3L };
        Assert.Equal(9d, Compute("Math.Pow({n}, 2)", true, values).Outputs["output"]);
        Assert.Equal(true, Compute("{n} > 2", true, values).Outputs["output"]);
        var ordinary = Compute("{n} + 1", false, values);
        Assert.False(ordinary.Success);
        Assert.Equal(1.5d, Compute("3/2").Outputs["output"]);
        Assert.Equal(1, Compute("3/2", true).Outputs["output"]);
    }

    [Theory]
    [InlineData("$$ {n} * 5", false, 10)]
    [InlineData("$= 1 + 1", true, 2)]
    [InlineData("$= \"1 + 1\"", true, 2)]
    [InlineData("$= \"2 * 3\"", false, 6)]
    public void Input_binding_and_interpolation_run_before_the_explicit_computation(string text, bool enhanced, int expected)
    {
        var result = ActionFlowRunner.Run(Program(Step(text, enhanced)), Host());
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(expected, Convert.ToInt32(result.Variables["value"], CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_repeat_reevaluates_the_formula_against_the_changed_variable_frame()
    {
        var compute = Step("{n} * 3", true);
        var assign = ActionModules.Create(ActionAssignment.Key);
        assign.Inputs["input"].Value = "$= {n} + 1";
        assign.Outputs["output"] = "n";
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "2";
        repeat.Then = [compute, assign];
        var result = ActionFlowRunner.Run(Program(repeat), Host());
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(9L, result.Variables["value"]);
        Assert.Equal(4L, result.Variables["n"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_computation_writes_success_false_and_obeys_stopIfFail(bool stop)
    {
        var compute = Step("1+", stop: stop);
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"] = new() { Variable = "ok" };
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/fallback";
        branch.Else = [open];
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(Program(compute, branch), Host(opened));
        Assert.Equal(!stop, result.Completed);
        Assert.Equal(false, result.Variables["ok"]);
        Assert.Equal("old", result.Variables["value"]);
        Assert.Equal(stop ? 0 : 1, opened.Count);
        var error = result.Events.Single(e => e.StepId == compute.Id).ExpressionError!;
        Assert.Equal(compute.Id, error.StepId);
        Assert.Equal("expression", error.Field);
    }

    [Fact]
    public void Enhanced_diagnostics_point_to_the_original_formula_without_the_synthetic_prefix()
    {
        const string formula = "Math.Pow({n}, 2) +\n {missing}";
        var step = Step(formula, enhanced: true);
        var result = ActionFlowRunner.Run(Program(step), Host());
        Assert.False(result.Completed);
        var error = result.Failure!.ExpressionError!;
        Assert.Equal(formula, error.Expression);
        Assert.Equal(2, error.Line);
        Assert.Contains("missing", error.Fragment);
        Assert.Equal(step.Id, error.StepId);
        Assert.Equal("expression", error.Field);
    }

    [Fact]
    public void Unselected_outputs_do_not_change_variables_and_cancellation_is_not_a_computation_failure()
    {
        var step = Step("2+2"); step.Outputs.Clear();
        var result = ActionFlowRunner.Run(Program(step), Host());
        Assert.True(result.Completed);
        Assert.Equal("old", result.Variables["value"]);
        int inputs = 0;
        Assert.Throws<OperationCanceledException>(() => ActionCompute.Execute(_ => { inputs++; return "1+1"; }, _ => 2, () => true));
        Assert.Equal(0, inputs);
        bool cancelled = false;
        Assert.Throws<OperationCanceledException>(() => ActionCompute.Execute(key => key == "expression" ? "1+1" : true,
            _ => { cancelled = true; return 2; }, () => cancelled));
    }

    [Fact]
    public void Formula_and_mode_can_be_bound_without_reinterpreting_the_variable_text_as_an_input_prefix()
    {
        var step = Step("unused");
        step.Inputs["expression"] = new() { Variable = "formula" };
        step.Inputs["evalVar"] = new() { Variable = "enhanced" };
        var program = Program(step);
        program.Variables.Add(new() { Name = "formula", DefaultValue = "{n} + 1" });
        program.Variables.Add(new() { Name = "enhanced", Type = ActionValueType.Boolean, DefaultValue = "true" });
        var result = ActionFlowRunner.Run(program, Host());
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(3L, result.Variables["value"]);
    }

    [Fact]
    public void Output_conversion_is_atomic_when_the_result_cannot_fit_its_receiver()
    {
        var step = Step("'not an integer'"); step.Outputs["output"] = "n";
        var result = ActionFlowRunner.Run(Program(step), Host());
        Assert.False(result.Completed);
        Assert.Equal(step.Id, result.Failure!.StepId);
        var error = Assert.IsType<ActionExpressionException>(result.Failure.ExpressionError);
        Assert.Equal(ActionExpressionStage.Conversion, error.Stage);
        Assert.Equal("output", error.Field);
        Assert.True(error.IsOutput);
        Assert.Equal("n", error.ReceiverVariable);
        Assert.Null(error.VariableName);
        Assert.NotNull(error.InnerException);
        Assert.Equal(2L, result.Variables["n"]);
        Assert.Equal(true, result.Variables["ok"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_subprogram_error_keeps_the_formula_step_subprogram_and_action_identity(bool outputConversion)
    {
        var step = Step(outputConversion ? "\"not an integer\"" : "{missing}", true);
        if (outputConversion) step.Outputs["output"] = "n";
        var body = Program(step);
        var sub = new ActionSubprogram { Name = "calculation", Variables = body.Variables, Steps = body.Steps };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var definition = new ActionDefinition { Name = "owner", Content = new ActionProgram { Subprograms = [sub], Steps = [call] } };
        var result = new ActionRuntime().Run(definition, Host());
        Assert.False(result.Completed);
        var error = result.Events.Single(e => e.StepId == step.Id).ExpressionError!;
        Assert.Equal(step.Id, error.StepId);
        Assert.Equal(sub.Id, error.SubprogramId);
        Assert.Equal(definition.Id, error.ActionId);
        Assert.Equal(outputConversion ? "output" : "expression", error.Field);
        Assert.Equal(outputConversion, error.IsOutput);
    }

    [Fact]
    public void Ordinary_formulas_use_invariant_numbers_even_under_a_comma_decimal_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(1.5d, Compute("1.2+0.3").Outputs["output"]);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Cancellation_after_resolving_the_formula_does_not_evaluate_the_mode_parameter()
    {
        bool cancelled = false;
        int reads = 0;
        Assert.Throws<OperationCanceledException>(() => ActionCompute.Execute(_ =>
        {
            reads++; cancelled = true; return "1+1";
        }, _ => throw new InvalidOperationException("no evaluation"), () => cancelled));
        Assert.Equal(1, reads);
    }
}
