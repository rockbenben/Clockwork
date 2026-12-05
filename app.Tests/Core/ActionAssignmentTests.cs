using System.Globalization;
using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Newtonsoft.Json.Linq;

namespace Clockwork.Tests.Core;

public class ActionAssignmentTests
{
    private static ActionModuleResult Assign(object? value, ActionValueType target, Func<bool>? cancelled = null)
        => ActionModules.Execute(ActionAssignment.Key, _ => value!, cancelled ?? (() => false), target);
    private static ActionProgramStep Step(string text, string output = "target")
    {
        var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = text;
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = output }; return step;
    }
    private static ActionProgram Program(ActionProgramStep step, ActionValueType type = ActionValueType.Text, string initial = "old") => new()
    {
        Variables = [new() { Name = "source", DefaultValue = "source text" }, new() { Name = "target", Type = type, DefaultValue = initial },
            new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = [step],
    };
    private static ActionFlowHost Host() => new() { OpenUrl = _ => Assert.Fail("pure assignment test") };

    [Fact]
    public void Contract_matches_target_catalog_without_hidden_assignment_options()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerDataModuleContracts.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerDataModuleContracts.json")));
        var expected = json.RootElement.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("key").GetString() == ActionAssignment.Key);
        var module = ActionModules.Get(ActionAssignment.Key);
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            Assert.Equal(expected.GetProperty(name).EnumerateArray().Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var declared = expected.GetProperty(name).EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(Enum.Parse<ActionValueType>(declared.GetProperty("type").GetString()!), port.Type);
                if (name == "inputs") Assert.Equal(declared.GetProperty("defaultValue").GetString(), ActionModules.Create(module.Key).Inputs[port.Key].Value);
            }
        }
    }

    [Theory]
    [InlineData("literal {source}", "literal {source}")]
    [InlineData("$$Hello {source}", "Hello source text")]
    [InlineData("$= {source}.ToUpperInvariant()", "SOURCE TEXT")]
    [InlineData("$= \"$= 1 + 2\"", "$= 1 + 2")]
    public void Input_prefixes_resolve_once_before_assignment(string input, string expected)
    {
        var result = ActionFlowRunner.Run(Program(Step(input)), Host());
        Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); Assert.Equal(expected, result.Variables["target"]); Assert.Equal(true, result.Variables["ok"]);
    }

    [Theory]
    [InlineData(ActionValueType.Boolean, "true", true)]
    [InlineData(ActionValueType.Number, "1.25", 1.25)]
    [InlineData(ActionValueType.Integer, "9007199254740993", 9007199254740993L)]
    public void Conversion_uses_the_selected_receivers_actual_type(ActionValueType type, string input, object expected)
    {
        var result = ActionFlowRunner.Run(Program(Step(input), type, ""), Host()); Assert.True(result.Completed); Assert.Equal(expected, result.Variables["target"]);
    }

    [Fact]
    public void Variables_dates_and_null_keep_their_resolved_values_without_formula_reinterpretation()
    {
        var step = Step("ignored"); step.Inputs["input"].Variable = "source";
        var program = Program(step);
        // A variable can contain a prefix as data without making it executable.
        program.Variables[0].DefaultValue = "$= \"$= this is literal data\"";
        var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed); Assert.Equal("$= this is literal data", result.Variables["target"]);
        var date = new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        Assert.Equal(date, Assign(date, ActionValueType.DateTime).Outputs["output"]); Assert.Equal(DateTimeKind.Utc, ((DateTime)Assign(date, ActionValueType.DateTime).Outputs["output"]).Kind);
        Assert.Equal("", Assign(null, ActionValueType.Text).Outputs["output"]); Assert.Null(Assign(null, ActionValueType.Any).Outputs["output"]);
        Assert.False(Assign("1 + 2", ActionValueType.Integer).Success); Assert.False(Assign("$= 1 + 2", ActionValueType.Integer).Success);
    }

    [Fact]
    public void List_assignment_copies_the_container_even_for_self_assignment_and_expression_inputs()
    {
        var original = new List<object> { "a", "b" }; var copied = Assert.IsType<List<object>>(Assign(original, ActionValueType.List).Outputs["output"]);
        Assert.NotSame(original, copied); copied[0] = "changed"; copied.Add("new"); Assert.Equal(new object[] { "a", "b" }, original);
        original[1] = "original change"; Assert.Equal("b", copied[1]);
        var step = Step("$= {target}"); var result = ActionFlowRunner.Run(Program(step, ActionValueType.List, "a\nb"), Host());
        Assert.True(result.Completed); Assert.Equal(new object[] { "a", "b" }, Assert.IsType<List<object>>(result.Variables["target"]));
        var tokens = JArray.Parse("[1,{\"a\":true}]"); var tokenCopy = Assert.IsType<List<object>>(Assign(tokens, ActionValueType.List).Outputs["output"]);
        Assert.Equal(1L, tokenCopy[0]); Assert.Same(tokens[1], tokenCopy[1]); Assert.Null(tokens.Parent);
    }

    [Fact]
    public void Dictionary_assignment_copies_keys_values_and_the_existing_key_comparer()
    {
        var original = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Key"] = "old" };
        var copied = Assert.IsType<Dictionary<string, object>>(Assign(original, ActionValueType.Dictionary).Outputs["output"]);
        Assert.NotSame(original, copied); Assert.Same(original.Comparer, copied.Comparer); copied["KEY"] = "new"; copied["other"] = true;
        Assert.Single(original); Assert.Equal("old", original["key"]); Assert.Equal("new", copied["key"]);
        original["Key"] = "source change"; Assert.Equal("new", copied["key"]);
        var parsed = Assert.IsType<Dictionary<string, object>>(Assign("json:{\"n\":9007199254740993}", ActionValueType.Dictionary).Outputs["output"]);
        Assert.Equal(9007199254740993L, parsed["n"]);
    }

    [Fact]
    public void Nested_and_any_objects_keep_their_identity_instead_of_being_deep_serialized()
    {
        var nested = new List<object> { "a" }; var original = new Dictionary<string, object> { ["items"] = nested, ["self"] = null! }; original["self"] = original;
        var copied = Assert.IsType<Dictionary<string, object>>(Assign(original, ActionValueType.Dictionary).Outputs["output"]);
        Assert.Same(nested, copied["items"]); nested.Add("b"); Assert.Equal(2, ((List<object>)copied["items"]).Count); Assert.Same(original, copied["self"]);
        var list = new List<object> { nested }; Assert.Same(nested, ((List<object>)Assign(list, ActionValueType.List).Outputs["output"])[0]);
        Assert.Same(list, Assign(list, ActionValueType.Any).Outputs["output"]); Assert.Same(original, Assign(original, ActionValueType.Any).Outputs["output"]);
        var arbitrary = new object(); Assert.Same(arbitrary, Assign(arbitrary, ActionValueType.Any).Outputs["output"]);
    }

    [Fact]
    public void Multiline_list_defaults_and_conversion_preserve_empty_lines_and_accept_json_arrays()
    {
        var values = Assert.IsType<List<object>>(ActionParameters.ConvertValue(" a \r\n\r\nb\rc\n", ActionValueType.List));
        Assert.Equal(new object[] { " a ", "", "b", "c", "" }, values); Assert.Equal(" a \r\n\r\nb\r\nc\r\n", ActionParameters.ConvertValue(values, ActionValueType.Text));
        Assert.Empty((IReadOnlyList<object>)ActionParameters.ConvertValue("", ActionValueType.List));
        Assert.Equal(new object[] { "one item" }, (IReadOnlyList<object>)ActionParameters.ConvertValue("one item", ActionValueType.List));
        Assert.Equal(new object[] { "a", 2d, true }, (IReadOnlyList<object>)ActionParameters.ConvertValue("[\"a\",2,true]", ActionValueType.List));
        Assert.False(Assign("[malformed", ActionValueType.List).Success);
        var program = Program(Step("$= new[] { \"[literal]\" }"), ActionValueType.List, "old"); var result = ActionFlowRunner.Run(program, Host());
        Assert.True(result.Completed); Assert.Equal("[literal]", ((IReadOnlyList<object>)result.Variables["target"])[0]);
    }

    [Fact]
    public void List_to_text_formats_scalars_invariantly_and_nested_containers_as_compact_json()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var list = new List<object> { 1.25d, true, null!, new List<object> { "a", 2 }, new Dictionary<string, object> { ["a"] = "b" }, JObject.Parse("{\"x\":1}") };
            Assert.Equal("1.25\r\nTrue\r\n\r\n[\"a\",2]\r\n{\"a\":\"b\"}\r\n{\"x\":1}", Assign(list, ActionValueType.Text).Outputs["output"]);
            Assert.Equal("items=a\r\nb", ActionParameters.Resolve(new() { Value = "$$items={list}" }, ActionValueType.Text, new Dictionary<string, object> { ["list"] = new List<object> { "a", "b" } }));
            var cycle = new List<object>(); cycle.Add(cycle); Assert.False(Assign(cycle, ActionValueType.Text).Success);
        }
        finally { CultureInfo.CurrentCulture = prior; }
    }

    [Fact]
    public void Failed_target_conversion_only_writes_false_and_follows_stop_policy()
    {
        var step = Step("1.5"); var program = Program(step, ActionValueType.Integer, "7"); var after = Step("after", "marker"); after.Outputs.Remove("isSuccess");
        program.Variables.Add(new() { Name = "marker" }); program.Steps.Add(after);
        var result = ActionFlowRunner.Run(program, Host()); Assert.False(result.Completed); Assert.Equal(7L, result.Variables["target"]); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("", result.Variables["marker"]);
        Assert.Contains("Integer", Assert.Single(result.Events).Error!);
        step.Inputs["stopIfFail"].Value = "false"; result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed); Assert.Equal("after", result.Variables["marker"]); Assert.Equal(7L, result.Variables["target"]);
        step.Inputs["input"].Value = "json:not JSON"; program.Variables[1].Type = ActionValueType.Dictionary; program.Variables[1].DefaultValue = "a:old";
        result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed); Assert.Equal("old", ((Dictionary<string, object>)result.Variables["target"])["a"]);
    }

    [Fact]
    public void Stop_flag_is_read_before_assigning_its_own_variable()
    {
        var step = Step("not a bool", "ok"); step.Inputs["stopIfFail"] = new() { Variable = "ok" };
        var result = ActionFlowRunner.Run(Program(step), Host()); Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]);
    }

    [Fact]
    public void Input_expression_errors_remain_fatal_and_located_even_with_stop_disabled()
    {
        var step = Step("$= ((string)null).ToString()"); step.Inputs["stopIfFail"].Value = "false";
        var result = ActionFlowRunner.Run(Program(step), Host()); Assert.False(result.Completed); Assert.Equal(true, result.Variables["ok"]); Assert.Equal("old", result.Variables["target"]);
        var error = Assert.Single(result.Events).ExpressionError!; Assert.Equal("input", error.Field); Assert.Equal(step.Id, error.StepId); Assert.Equal(ActionExpressionStage.Runtime, error.Stage);
        step.Inputs["input"].Value = "$= missing"; Assert.Equal("input", Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(Program(step))).Field);
    }

    [Fact]
    public void Unbound_output_still_evaluates_input_and_can_write_success()
    {
        var step = Step("$= 42L", ""); var result = ActionFlowRunner.Run(Program(step), Host()); Assert.True(result.Completed); Assert.Equal("old", result.Variables["target"]);
        int reads = 0; var direct = ActionAssignment.Execute(_ => { reads++; return "value"; }, ActionValueType.Any, () => false); Assert.True(direct.Success); Assert.Equal(1, reads);
        step.Inputs["input"].Value = "$= ((string)null).ToString()"; result = ActionFlowRunner.Run(Program(step), Host()); Assert.False(result.Completed);
    }

    [Fact]
    public void Cancellation_during_copy_never_returns_a_partial_container()
    {
        var original = new List<object> { 1, 2, 3 }; int checks = 0;
        Assert.Throws<OperationCanceledException>(() => Assign(original, ActionValueType.List, () => ++checks == 4)); Assert.Equal(3, original.Count);
        var dictionary = new Dictionary<string, object> { ["a"] = 1, ["b"] = 2 }; checks = 0;
        Assert.Throws<OperationCanceledException>(() => Assign(dictionary, ActionValueType.Dictionary, () => ++checks == 4)); Assert.Equal(2, dictionary.Count);
        checks = 0; Assert.Throws<OperationCanceledException>(() => Assign("value", ActionValueType.Text, () => ++checks == 2));
    }

    [Fact]
    public void Repeated_assignments_create_distinct_containers_and_recompute_expressions()
    {
        var assign = Step("$= new[] { {index} }", "target"); assign.Outputs.Remove("isSuccess");
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "3"; loop.Outputs["count"] = "index"; loop.Then.Add(assign);
        var program = Program(assign, ActionValueType.List, "[]"); program.Steps = [loop]; program.Variables.Add(new() { Name = "index", Type = ActionValueType.Integer });
        var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed); Assert.Equal(2L, Assert.Single((IReadOnlyList<object>)result.Variables["target"]));
    }

    [Fact]
    public void Selection_list_copy_dictionary_copy_and_query_steps_reach_the_url_host()
    {
        var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "selected";
        var copy = Step("$= {original}", "copy"); var list = Step("", "items"); list.Inputs["input"].Variable = "selected";
        var each = ActionModules.Create("sys:each"); each.Inputs["input"].Variable = "items"; each.Outputs["item"] = "item";
        var set = ActionModules.Create(ActionDataModules.DictionaryKey); set.Inputs["dict"].Variable = "copy"; set.Inputs["key"].Value = "q"; set.Inputs["value"].Variable = "item";
        var query = ActionModules.Create(ActionDataModules.DictionaryKey); query.Inputs["type"].Value = "dictToQueryString"; query.Inputs["dict"].Variable = "copy"; query.Outputs["value"] = "query";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "$$https://example.com/?{query}"; each.Then = [set, query, url];
        var program = new ActionProgram { Variables = [new() { Name = "selected" }, new() { Name = "items", Type = ActionValueType.List }, new() { Name = "item" }, new() { Name = "query" },
            new() { Name = "original", Type = ActionValueType.Dictionary, DefaultValue = "lang:en" }, new() { Name = "copy", Type = ActionValueType.Dictionary }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [read, copy, list, each] };
        var action = new ActionDefinition { Name = "assignment flow", Content = program }; var document = new ActionLibraryDocument { Actions = [action] }; var opened = new List<string>();
        var result = new ActionRuntime().Run(action, new() { ReadSelectedText = (_, _) => new(true, "a+b\nb c"), OpenUrl = opened.Add }, document);
        Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); Assert.Equal(new[] { "https://example.com/?lang=en&q=a%2Bb", "https://example.com/?lang=en&q=b+c" }, opened);
        var original = (Dictionary<string, object>)result.Variables["original"]; Assert.Single(original); Assert.False(original.ContainsKey("q")); Assert.NotSame(original, result.Variables["copy"]);
    }
}
