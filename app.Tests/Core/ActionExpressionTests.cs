using Clockwork.Core;
using System.IO;

namespace Clockwork.Tests.Core;

public class ActionExpressionTests
{
    [Theory]
    [InlineData("$= 2 + 3 * 4", "14")]
    [InlineData("$= (2 + 3) * 4", "20")]
    [InlineData("$= true && !false", "True")]
    [InlineData("$= false && (1 / {zero} > 0)", "False")]
    [InlineData("$= true ? \"yes\" : (1 / {zero}).ToString()", "yes")]
    [InlineData("$= \"Hello\".ToUpper().Contains(\"ELL\")", "True")]
    [InlineData("$= String.IsNullOrEmpty(null)", "True")]
    [InlineData("$= Math.Max(2, 3)", "3")]
    [InlineData("$= new[] { 1, 2, 3 }.Where(x => x > 1).Sum()", "5")]
    [InlineData("$= \"abcd\"[1..^1]", "bc")]
    [InlineData("$= 95 switch { >= 90 => \"A\", _ => \"B\" }", "A")]
    [InlineData("$= \"a&b\".UrlEncode()", "a%26b")]
    [InlineData("$= \"$=literal\"", "$=literal")]
    public void Csharp_value_expressions_follow_operator_and_branch_semantics(string source, string expected)
    {
        var result = ActionExpression.Evaluate(source, new Dictionary<string, object> { ["zero"] = 0d });
        Assert.Equal(expected, Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Cached_code_reads_new_values_without_inserting_them_into_the_source()
    {
        var frame = new Dictionary<string, object> { ["count"] = 2d, ["text"] = "\"; throw new Exception(); //" };
        const string source = "$= {count} > 2 ? {text} : \"small\"";
        Assert.Equal("small", ActionExpression.Evaluate(source, frame));
        frame["count"] = 3d;
        Assert.Equal(frame["text"], ActionExpression.Evaluate(source, frame));
        Assert.Equal("{count}", ActionExpression.Evaluate("$= \"{count}\"", frame));
        Assert.Equal(4d, ActionExpression.Evaluate("$= /* {missing} */ {count} + 1", frame));
    }

    [Fact]
    public void Parse_compile_and_runtime_errors_retain_the_original_position()
    {
        var frame = new Dictionary<string, object> { ["value"] = 2d, ["zero"] = 0d };
        var syntax = Assert.Throws<ActionExpressionException>(() => ActionExpression.Evaluate("$= 1 + )", frame));
        Assert.Equal(ActionExpressionStage.Parse, syntax.Stage);
        Assert.Equal(8, syntax.Column);
        var missing = Assert.Throws<ActionExpressionException>(() => ActionExpression.Evaluate("$=\n {missing} + 1", frame));
        Assert.Equal(ActionExpressionStage.Compile, missing.Stage);
        Assert.Equal(2, missing.Line);
        Assert.Equal(2, missing.Column);
        Assert.Equal("{missing}", missing.Fragment);
        const string source = "$=\n (long){value} / (long){zero}";
        var division = Assert.Throws<ActionExpressionException>(() => ActionExpression.Evaluate(source, frame));
        Assert.Equal(ActionExpressionStage.Runtime, division.Stage);
        Assert.Equal(source, division.Expression);
        Assert.Equal(2, division.Line);
        Assert.Equal(2, division.Column);
        Assert.Equal("(long){value} / (long){zero}", division.Fragment);
    }

    [Fact]
    public void Variable_defaults_are_evaluated_in_declaration_order_for_each_run()
    {
        var program = new ActionProgram { Variables =
        [
            new() { Name = "seed", Type = ActionValueType.Number, DefaultValue = "$= 2 + 3" },
            new() { Name = "limit", Type = ActionValueType.Number, DefaultValue = "$= {seed} * 2" },
            new() { Name = "values", Type = ActionValueType.List, DefaultValue = "$= new[] { 1, 2 }" },
            new() { Name = "text", DefaultValue = "$= \"value=\" + {limit}" },
        ] };
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } });
        Assert.Equal(10d, result.Variables["limit"]);
        Assert.Equal("value=10", result.Variables["text"]);
        Assert.Equal(2, ((IReadOnlyList<object>)result.Variables["values"]).Count);
        program.Variables[0].DefaultValue = "$= 6";
        Assert.Equal(12d, ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }).Variables["limit"]);
        program.Variables.Reverse();
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(program));
        Assert.Equal("text", error.VariableName);
        Assert.Equal("{limit}", error.Fragment);
    }

    [Fact]
    public void If_and_loop_conditions_re_evaluate_current_variables_with_cached_code()
    {
        var loop = ActionModules.Create("sys:repeat");
        loop.Inputs["count"].Value = "-1";
        loop.Inputs["repeatDelayMs"].Value = "$= {index} + 1";
        loop.Inputs["stopCondition"].Value = "$= {index} >= {limit}";
        loop.Outputs["count"] = "index";
        var branch = ActionModules.Create("sys:if");
        branch.Inputs["condition"].Value = "$= {index} % 2 == 0";
        ActionProgramStep Open(string label)
        {
            var step = ActionModules.Create("sys:openUrl");
            step.Inputs["url"].Value = "$= \"https://example.com/" + label + "/\" + {index}";
            return step;
        }
        branch.Then.Add(Open("even")); branch.Else.Add(Open("odd")); loop.Then.Add(branch);
        var program = new ActionProgram { Variables = [new() { Name = "index", Type = ActionValueType.Number },
            new() { Name = "limit", Type = ActionValueType.Number, DefaultValue = "$= 3" }], Steps = [loop] };
        var opened = new List<string>(); var waited = new List<int>();
        var host = new ActionFlowHost { OpenUrl = opened.Add, Wait = ms => { waited.Add(ms); return true; } };
        Assert.True(ActionFlowRunner.Run(program, host).Completed);
        Assert.Equal(new[] { "https://example.com/even/0", "https://example.com/odd/1", "https://example.com/even/2" }, opened);
        Assert.Equal(new[] { 1, 2, 3 }, waited);
        opened.Clear(); waited.Clear(); program.Variables[1].DefaultValue = "$= 2";
        Assert.True(ActionFlowRunner.Run(program, host).Completed);
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public void Nested_runtime_errors_identify_the_step_field_and_original_interpolation_source()
    {
        var step = ActionModules.Create("sys:openUrl");
        const string source = "$$$= {value} / decimal.Parse(\"0\")";
        step.Inputs["url"].Value = source;
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "true";
        branch.Then.Add(step);
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "2" },
                new() { Name = "zero", Type = ActionValueType.Number }], Steps = [branch],
        }, new() { OpenUrl = _ => Assert.Fail("invalid inputs must not run") });
        Assert.False(result.Completed);
        var error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(step.Id, error.StepId);
        Assert.Equal("url", error.Field);
        Assert.Equal(source, error.Expression);
        Assert.Equal("{value} / decimal.Parse(\"0\")", error.Fragment);
        Assert.Equal(6, error.Column);
    }

    [Fact]
    public void Type_conversion_and_policy_errors_happen_before_external_operations()
    {
        var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = "https://example.com";
        step.Inputs["stopIfFail"].Value = "$= new object()";
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step] },
            new() { OpenUrl = _ => Assert.Fail("must not open with invalid policy") });
        Assert.False(result.Completed);
        var error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(ActionExpressionStage.Conversion, error.Stage);
        Assert.Equal("stopIfFail", error.Field);
        Assert.Equal(step.Id, error.StepId);
    }

    [Fact]
    public void Validation_compiles_defaults_and_parameters_without_executing_them()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-expression-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var marker = Path.Combine(directory, "expression.txt");
            var literal = System.Text.Json.JsonSerializer.Serialize(marker);
            string expression = "$= File.CreateText(" + literal + ") != null";
            var program = new ActionProgram { Variables = [new() { Name = "created", Type = ActionValueType.Boolean, DefaultValue = expression }] };
            ActionProgramValidator.Validate(program);
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var draft = library.Draft(); draft.Actions.Add(new() { Name = "Compile only", Content = program }); library.Save(draft);
            _ = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            Assert.False(File.Exists(marker));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Parameter_prefix_processing_is_bounded_and_preserves_literals_and_formula_positions()
    {
        var frame = new Dictionary<string, object> { ["name"] = "a&b", ["n"] = 3d };
        Assert.Equal("a&b", ActionParameters.Resolve(new() { Value = "$$$= \"{name}\"" }, ActionValueType.Text, frame));
        Assert.Equal("$=1+2", ActionParameters.Resolve(new() { Value = "$$$$$=1+2" }, ActionValueType.Text, frame));
        Assert.Equal(7d, ActionParameters.Resolve(new() { Value = "1 + 2 * 3" }, ActionValueType.Number, frame));
        Assert.Equal(7d, ActionParameters.Resolve(new() { Value = "$= \"1 + 2 * 3\"" }, ActionValueType.Number, frame));
        Assert.True((bool)ActionParameters.Resolve(new() { Value = "$= \"{n} > 2\"" }, ActionValueType.Boolean, frame));
        Assert.True((bool)ActionParameters.Resolve(new() { Value = "{n} > 2" }, ActionValueType.Boolean, frame));
        var error = Assert.Throws<ActionExpressionException>(() => ActionParameters.Resolve(new() { Value = "1 + )" }, ActionValueType.Number, frame));
        Assert.Equal("1 + )", error.Expression);
        Assert.Equal(5, error.Column);
        Assert.Equal("{name}", ActionParameters.Resolve(new() { Value = "$= \"{name}\"" }, ActionValueType.Text, frame));
    }

    [Fact]
    public void Default_and_loop_errors_keep_their_field_context()
    {
        var variable = new ActionVariable { Name = "invalid", Type = ActionValueType.Number,
            DefaultValue = "$= int.Parse(\"invalid\")" };
        var error = Assert.Throws<ActionExpressionException>(() => ActionFlowRunner.Run(
            new ActionProgram { Variables = [variable] }, new() { OpenUrl = _ => { } }));
        Assert.Equal("invalid", error.VariableName);
        Assert.Equal(ActionExpressionStage.Runtime, error.Stage);
        Assert.Equal("int.Parse(\"invalid\")", error.Fragment);

        var loop = ActionModules.Create("sys:repeat");
        loop.Inputs["count"].Value = "1 / 2.0";
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [loop] }, new() { OpenUrl = _ => { } });
        error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(ActionExpressionStage.Conversion, error.Stage);
        Assert.Equal("count", error.Field);
        Assert.Equal("1 / 2.0", error.Fragment);

        loop.Inputs["count"].Value = "1";
        loop.Inputs["stopCondition"].Value = "$= bool.Parse(\"invalid\")";
        result = ActionFlowRunner.Run(new ActionProgram { Steps = [loop] }, new() { OpenUrl = _ => { } });
        error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(loop.Id, error.StepId);
        Assert.Equal("stopCondition", error.Field);
        Assert.Equal(ActionExpressionStage.Runtime, error.Stage);

        var branch = ActionModules.Create("sys:if");
        branch.Inputs["condition"].Value = "$= bool.Parse(\"invalid\")";
        result = ActionFlowRunner.Run(new ActionProgram { Steps = [branch] }, new() { OpenUrl = _ => { } });
        var failed = Assert.Single(result.Events);
        Assert.False(failed.Success);
        Assert.Equal("condition", failed.ExpressionError?.Field);
    }

    [Theory]
    [InlineData(ActionValueType.Boolean, "{n} > 2")]
    [InlineData(ActionValueType.Number, "{n} + 2")]
    [InlineData(ActionValueType.Integer, "{n} + 2")]
    public void Bound_text_intermediates_parse_formulas_for_boolean_and_numeric_parameters(ActionValueType type, string formula)
    {
        var values = new Dictionary<string, object> { ["formula"] = formula, ["n"] = 3L };
        var types = new Dictionary<string, ActionValueType> { ["formula"] = ActionValueType.Text, ["n"] = ActionValueType.Integer };
        object result = ActionParameters.Resolve(new() { Variable = "formula", Value = "unused" }, type, values, types);
        if (type == ActionValueType.Boolean) Assert.Equal(true, result);
        else if (type == ActionValueType.Integer) Assert.Equal(5L, result);
        else Assert.Equal(5d, result);
        Assert.Equal(formula, ActionParameters.Resolve(new() { Variable = "formula" }, ActionValueType.Text, values, types));
    }

    [Fact]
    public void Bound_formula_errors_point_to_the_executed_step_and_formula_without_rounding_integer_literals()
    {
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Variable = "formula";
        var body = new ActionProgram { Variables = [new() { Name = "formula", DefaultValue = "1 + )" }], Steps = [repeat] };
        var error = Assert.IsType<ActionExpressionException>(ActionFlowRunner.Run(body, new() { OpenUrl = _ => { } }).Events.Last().ExpressionError);
        Assert.Equal(repeat.Id, error.StepId); Assert.Equal("count", error.Field); Assert.Equal("1 + )", error.Expression); Assert.Equal(5, error.Column);
        body.Variables[0].DefaultValue = "9223372036854775808";
        error = Assert.IsType<ActionExpressionException>(ActionFlowRunner.Run(body, new() { OpenUrl = _ => { } }).Events.Last().ExpressionError);
        Assert.Equal(ActionExpressionStage.Conversion, error.Stage); Assert.Equal("9223372036854775808", error.Expression);
    }
}
