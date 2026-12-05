using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Newtonsoft.Json.Linq;

namespace Clockwork.Tests.Core;

public class ActionDictionaryTests
{
    private static Dictionary<string, object> Dict(object value) => Assert.IsType<Dictionary<string, object>>(ActionParameters.ConvertValue(value, ActionValueType.Dictionary));
    private static ActionModuleResult Run(string method, Dictionary<string, object>? dict = null, Dictionary<string, object>? arguments = null, Func<bool>? cancelled = null)
    {
        var step = Step(method); var ports = ActionModules.Get(step, []);
        var values = arguments ?? new(); values["dict"] = dict ?? new(); values["type"] = method;
        return ActionDataModules.Execute(ActionDataModules.DictionaryKey, key =>
        {
            var port = ports.Inputs.Single(p => p.Key == key);
            return ActionParameters.ConvertValue(values.GetValueOrDefault(key, port.DefaultValue), port.Type);
        }, cancelled ?? (() => false));
    }
    private static ActionProgramStep Step(string method, string variable = "dict")
    {
        var step = ActionModules.Create(ActionDataModules.DictionaryKey); step.Inputs["type"].Value = method;
        step.Inputs["dict"].Variable = variable; return step;
    }
    private static ActionProgram Program(params ActionProgramStep[] steps) => new()
    {
        Variables = [new() { Name = "dict", Type = ActionValueType.Dictionary, DefaultValue = "Name:Clockwork\nurl:https://example.com" },
            new() { Name = "value", Type = ActionValueType.Any, DefaultValue = "preserved" }, new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = steps.ToList(),
    };
    private static ActionFlowHost Host() => new() { OpenUrl = _ => Assert.Fail("pure dictionary test") };

    [Fact]
    public void Contract_matches_catalog_types_defaults_choices_and_active_inputs()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerDataModuleContracts.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerDataModuleContracts.json")));
        var module = contract.RootElement.GetProperty("modules")[0]; var actual = ActionDataModules.All.Single(m => m.Key == ActionDataModules.DictionaryKey);
        Assert.Equal(module.GetProperty("key").GetString(), actual.Key);
        Assert.Equal(module.GetProperty("inputs").EnumerateArray().Select(p => p.GetProperty("key").GetString()), actual.Inputs.Select(p => p.Key));
        foreach (var port in actual.Inputs)
        {
            var declared = module.GetProperty("inputs").EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
            Assert.Equal(declared.GetProperty("defaultValue").GetString(), port.DefaultValue);
            Assert.Equal(declared.GetProperty("type").GetString() switch { "Enum" => ActionValueType.Text, "Dict" => ActionValueType.Dictionary, var type => Enum.Parse<ActionValueType>(type!) }, port.Type);
            Assert.Equal(declared.GetProperty("variableMode").GetString() == "UseVar", port.RequireVariable);
            foreach (string method in ActionDataModules.DictionaryMethods)
                Assert.Equal(!declared.TryGetProperty("validForList", out var active) || active.EnumerateArray().Any(v => v.GetString() == method), ActionDataModules.UsesInput(method, port.Key));
        }
        Assert.Equal(module.GetProperty("outputs").EnumerateArray().Select(p => p.GetProperty("key").GetString()), actual.Outputs.Select(p => p.Key));
        Assert.Equal(module.GetProperty("selections").GetProperty("type").GetProperty("items").EnumerateArray().Select(p => p.GetProperty("value").GetString()),
            ActionModules.Choices(actual.Key, "type").Select(c => c.Key));
    }

    [Fact]
    public void Defaults_accept_line_pairs_json_prefix_and_json_objects_with_native_nested_values()
    {
        var lines = Dict("a:one:two\r\n\r\nb: value \rc:"); Assert.Equal("one:two", lines["a"]); Assert.Equal(" value ", lines["b"]); Assert.Equal("", lines["c"]);
        Assert.Empty(Dict("")); Assert.Equal("value", Dict(":value")[""]);
        var json = Dict("json:{\"name\":\"x\",\"n\":9007199254740993,\"o\":{\"x\":true},\"a\":[1,null],\"date\":\"2031-01-02T03:04:05Z\"}");
        Assert.Equal(9007199254740993L, json["n"]); Assert.Equal(true, Dict(json["o"])["x"]);
        Assert.Null(Assert.IsType<List<object>>(json["a"])[1]); Assert.IsType<string>(json["date"]);
        Assert.Equal(2L, Dict(" {\"n\":1,\"n\":2}")["n"]);
        Assert.Equal("x", Dict(JObject.Parse("{\"n\":\"x\"}"))["n"]);
        Assert.Equal("x", Dict(new ReadOnlyDictionary<string, object>(new Dictionary<string, object>() { ["n"] = "x" }))["n"]);
    }

    [Theory]
    [InlineData("missing separator")]
    [InlineData("a:1\na:2")]
    [InlineData("json:[]")]
    [InlineData("json:null")]
    [InlineData("json:{} {}")]
    [InlineData("{bad}")]
    public void Invalid_defaults_are_rejected_before_running(string text)
    {
        var program = new ActionProgram { Variables = [new() { Name = "dict", Type = ActionValueType.Dictionary, DefaultValue = text }] };
        Assert.ThrowsAny<Exception>(() => ActionProgramValidator.Validate(program));
    }

    [Fact]
    public void Excessive_depth_is_rejected_for_both_text_and_preparsed_objects()
    {
        string text = string.Concat(Enumerable.Repeat("{\"a\":", 66)) + "null" + new string('}', 66);
        Assert.ThrowsAny<Exception>(() => Dict(text));
        var root = new JObject(); var current = root;
        for (int i = 0; i < 66; i++) { var child = new JObject(); current["a"] = child; current = child; }
        Assert.Throws<InvalidDataException>(() => Dict(root));
    }

    [Fact]
    public void Dictionary_expressions_are_statically_typed_and_evaluate_against_current_values()
    {
        var dict = Dict("a:value"); var values = new Dictionary<string, object> { ["dict"] = dict };
        Assert.Equal("value", ActionExpression.Evaluate("$= (string){dict}[\"a\"]", values));
        dict["a"] = "new"; Assert.Equal("new", ActionExpression.Evaluate("$= (string){dict}[\"a\"]", values));
        Assert.IsType<bool>(ActionExpression.Evaluate("$= {dict}[\"a\"] == (object)\"new\"", values));
        var program = Program(); program.Variables.Add(new() { Name = "alias", Type = ActionValueType.Dictionary, DefaultValue = "$= {dict}" });
        var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed); Assert.Same(result.Variables["dict"], result.Variables["alias"]);
        Assert.NotSame(result.Variables["dict"], ActionFlowRunner.Run(program, Host()).Variables["dict"]);
    }

    [Fact]
    public void Text_conversion_and_interpolation_serialize_dictionary_values_as_json()
    {
        var dict = new Dictionary<string, object> { ["n"] = 1.25, ["s"] = "$=raw", ["items"] = new List<object> { true } };
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            string text = (string)ActionParameters.ConvertValue(dict, ActionValueType.Text);
            Assert.Equal(1.25, Dict(text)["n"]); Assert.Equal("$=raw", Dict(text)["s"]);
            Assert.Equal("json=" + text, ActionParameters.Resolve(new() { Value = "$$json={dict}" }, ActionValueType.Text, new Dictionary<string, object> { ["dict"] = dict }));
            Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue(dict, ActionValueType.List));
            dict["cycle"] = dict; Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => ActionParameters.ConvertValue(dict, ActionValueType.Text));
        }
        finally { CultureInfo.CurrentCulture = prior; }
    }

    [Fact]
    public void Get_set_remove_clear_use_exact_keys_and_optional_ordinal_case_insensitivity()
    {
        var dict = Dict("Name:A\nNAME:B");
        Assert.Equal("A", Run("get", dict, new() { ["key"] = "name", ["ignoreCase"] = true }).Outputs["value"]);
        Assert.Equal("B", Run("get", dict, new() { ["key"] = "NAME", ["ignoreCase"] = true }).Outputs["value"]);
        Assert.False(Run("get", dict, new() { ["key"] = "name" }).Success);
        var missing = Run("get", dict, new() { ["key"] = "missing", ["returnEmptyIfKeyNotExist"] = true }); Assert.True(missing.Success); Assert.Null(missing.Outputs["value"]);
        Assert.True(Run("set", dict, new() { ["key"] = "name", ["value"] = 42L, ["ignoreCase"] = true }).Success); Assert.Equal("42", dict["Name"]); Assert.False(dict.ContainsKey("name"));
        Assert.True(Run("remove", dict, new() { ["key"] = "name", ["ignoreCase"] = true }).Success); Assert.False(dict.ContainsKey("Name"));
        Assert.True(Run("remove", dict, new() { ["key"] = "missing" }).Success); Assert.True(Run("clear", dict).Success); Assert.Empty(dict);
    }

    [Fact]
    public void Original_values_keep_reference_identity_while_text_values_serialize()
    {
        var list = new List<object> { "first" }; var nested = Dict("a:b"); var dict = Dict("");
        Assert.True(Run("setOriginValue", dict, new() { ["key"] = "items", ["value"] = list }).Success); Assert.Same(list, dict["items"]);
        list.Add("second"); Assert.Equal(2, ((List<object>)dict["items"]).Count);
        Run("setOriginValue", dict, new() { ["key"] = "nested", ["value"] = nested }); Assert.Same(nested, dict["nested"]);
        Run("set", dict, new() { ["key"] = "text", ["value"] = nested }); Assert.IsType<string>(dict["text"]);
        Assert.Equal("b", Dict(dict["text"])["a"]);
        Run("setOriginValue", dict, new() { ["key"] = "null", ["value"] = null! }); Assert.Null(dict["null"]);
    }

    [Fact]
    public void Key_value_lists_and_reverse_follow_declared_output_shapes_and_do_not_mutate_source()
    {
        var dict = Dict("a:x\nb:y");
        Assert.Equal(new object[] { "a", "b" }, Assert.IsType<List<object>>(Run("keyList", dict).Outputs["value"]));
        Assert.Equal(new object[] { "x", "y" }, Assert.IsType<List<object>>(Run("valueList", dict).Outputs["value"]));
        var reverse = Dict(Run("reverse", dict).Outputs["value"]); Assert.Equal("a", reverse["x"]); reverse["x"] = "changed"; Assert.Equal("x", dict["a"]);
        dict["b"] = "x"; Assert.False(Run("reverse", dict).Success); dict["b"] = 1; Assert.False(Run("reverse", dict).Success);
        Assert.Equal(new object[] { "x", "1" }, Assert.IsType<List<object>>(Run("valueList", dict).Outputs["value"]));
    }

    [Fact]
    public void Query_string_conversion_uses_utf8_form_encoding_first_equals_and_last_duplicate()
    {
        var parsed = Dict(Run("queryStringToDict", arguments: new() { ["queryString"] = "?name=A+B&name=%E4%B8%AD%E6%96%87&x=a=b&flag&%2B=%2B&=empty&&" }).Outputs["value"]);
        Assert.Equal("中文", parsed["name"]); Assert.Equal("a=b", parsed["x"]); Assert.Equal("", parsed["flag"]); Assert.Equal("+", parsed["+"]); Assert.Equal("empty", parsed[""]);
        var dict = new Dictionary<string, object> { ["a b"] = "x+y&=", ["中"] = "文", ["null"] = null! };
        string encoded = Assert.IsType<string>(Run("dictToQueryString", dict).Outputs["value"]); Assert.Contains("a+b=x%2By%26%3D", encoded);
        var roundtrip = Dict(Run("queryStringToDict", arguments: new() { ["queryString"] = encoded }).Outputs["value"]);
        Assert.Equal("x+y&=", roundtrip["a b"]); Assert.Equal("文", roundtrip["中"]); Assert.Equal("", roundtrip["null"]);
        Assert.Equal("a b=x+y&=&中=文&null=", Run("dictToQueryStringNoEncode", dict).Outputs["value"]);
        Assert.Empty(Dict(Run("queryStringToDict", arguments: new() { ["queryString"] = "" }).Outputs["value"]));
    }

    [Fact]
    public void Only_active_required_variables_and_expressions_are_validated_or_evaluated()
    {
        var query = Step("queryStringToDict"); query.Inputs.Remove("dict"); query.Inputs["queryString"].Value = "a=b"; query.Inputs["key"].Value = "$= unknown";
        var program = Program(query); Assert.True(ActionFlowRunner.Run(program, Host()).Completed);
        var get = Step("get"); get.Inputs.Remove("dict"); Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(Program(get)));
        get.Inputs["dict"] = new() { Variable = "value" }; Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(Program(get)));
        get.Inputs["dict"] = new() { Variable = "dict" }; get.Inputs["key"].Value = "$= unknown";
        Assert.Equal("key", Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(Program(get))).Field);
        Assert.Equal(ActionValueType.Any, ActionModules.Get(Step("setOriginValue"), []).Inputs.Single(p => p.Key == "value").Type);
        Assert.Equal(ActionValueType.Text, ActionModules.Get(Step("set"), []).Inputs.Single(p => p.Key == "value").Type);
        get.Inputs["type"].Value = "$= \"get\""; Assert.Equal(ActionValueType.Any, ActionModules.Get(get, []).Inputs.Single(p => p.Key == "value").Type);
    }

    [Fact]
    public void Failure_policy_is_resolved_before_writes_and_does_not_hide_expression_errors()
    {
        var get = Step("get"); get.Inputs["key"].Value = "missing"; get.Inputs["stopIfFail"] = new() { Variable = "ok" }; get.Outputs = new() { ["isSuccess"] = "ok", ["value"] = "value" };
        var result = ActionFlowRunner.Run(Program(get), Host()); Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("preserved", result.Variables["value"]);
        get.Inputs["stopIfFail"] = new() { Value = "false" }; result = ActionFlowRunner.Run(Program(get), Host()); Assert.True(result.Completed); Assert.False(result.Events.Single().Success);
        get.Inputs["key"].Value = "$= ((string)null).ToString()"; result = ActionFlowRunner.Run(Program(get), Host()); Assert.False(result.Completed); Assert.Equal("key", Assert.Single(result.Events).ExpressionError!.Field);
        Assert.False(Run("unknown").Success);
    }

    [Fact]
    public void Output_conversion_is_atomic_and_is_not_suppressed_by_stop_if_fail()
    {
        var get = Step("get"); get.Inputs["key"].Value = "Name"; get.Outputs = new() { ["isSuccess"] = "ok", ["value"] = "integer" };
        var program = Program(get); program.Variables.Add(new() { Name = "integer", Type = ActionValueType.Integer, DefaultValue = "5" }); program.Variables.Single(v => v.Name == "ok").DefaultValue = "false";
        var result = ActionFlowRunner.Run(program, Host()); Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(5L, result.Variables["integer"]);
    }

    [Fact]
    public void Dynamic_method_and_key_inputs_re_evaluate_each_iteration()
    {
        var set = Step("setOriginValue"); set.Inputs["type"].Value = "$= \"setOriginValue\""; set.Inputs["key"].Value = "$= {index}.ToString()"; set.Inputs["value"].Value = "$= {index} + 10";
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "3"; loop.Outputs["count"] = "index"; loop.Then.Add(set);
        var program = Program(loop); program.Variables.Add(new() { Name = "index", Type = ActionValueType.Integer }); var result = ActionFlowRunner.Run(program, Host());
        Assert.True(result.Completed); var dict = Dict(result.Variables["dict"]); Assert.Equal(10L, dict["0"]); Assert.Equal(12L, dict["2"]);
    }

    [Fact]
    public void Dynamic_text_set_still_converts_the_original_value_to_text()
    {
        var set = Step("set"); set.Inputs["type"].Value = "$= \"set\""; set.Inputs["key"].Value = "number"; set.Inputs["value"].Value = "$= 42L";
        var result = ActionFlowRunner.Run(Program(set), Host()); Assert.True(result.Completed); Assert.Equal("42", Dict(result.Variables["dict"])["number"]);
        var readOnly = new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { ["a"] = "b" });
        Assert.Equal("b", ActionExpression.Evaluate("$= (string){dict}[\"a\"]", new Dictionary<string, object> { ["dict"] = readOnly }));
    }

    [Fact]
    public void Subprogram_frames_share_an_explicit_dictionary_input_but_not_local_names()
    {
        var set = Step("setOriginValue"); set.Inputs["key"].Value = "changed"; set.Inputs["value"].Value = "$= 99L";
        var sub = new ActionSubprogram { Name = "mutate", Variables = [new() { Name = "dict", Type = ActionValueType.Dictionary, IsInput = true }, new() { Name = "privateName", DefaultValue = "child" }], Steps = [set] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.Inputs["input:dict"] = new() { Variable = "dict" };
        var program = Program(call); program.Subprograms.Add(sub);
        var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed); Assert.Equal(99L, Dict(result.Variables["dict"])["changed"]); Assert.False(result.Variables.ContainsKey("privateName"));
    }

    [Fact]
    public void Cancellation_before_mutation_and_during_collection_does_not_report_success()
    {
        var dict = Dict("a:1"); int checks = 0;
        Assert.Throws<OperationCanceledException>(() => Run("setOriginValue", dict, new() { ["key"] = "a", ["value"] = "changed" }, () => ++checks == 3)); Assert.Equal("1", dict["a"]);
        checks = 0; Assert.Throws<OperationCanceledException>(() => Run("queryStringToDict", arguments: new() { ["queryString"] = "a=1&b=2&c=3" }, cancelled: () => ++checks == 4));
    }

    [Fact]
    public void Captures_restore_nested_data_to_a_new_dictionary_and_reject_raw_tokens_or_cycles()
    {
        var dict = Dict("json:{\"a\":{\"b\":[1,true,null]},\"prefix\":\"$=raw\"}");
        var restored = Dict(ActionCapturedValues.Read(ActionCapturedValues.Freeze(dict, ActionValueType.Dictionary), ActionValueType.Dictionary));
        Assert.NotSame(dict, restored); Assert.Equal("$=raw", restored["prefix"]); Assert.Equal(1d, ((List<object>)Dict(restored["a"])["b"])[0]);
        dict["raw"] = new JObject(); Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(dict, ActionValueType.Dictionary));
        dict.Remove("raw"); dict["cycle"] = dict; Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(dict, ActionValueType.Dictionary));
    }

    [Fact]
    public void Selection_json_dictionary_mutation_query_encoding_and_if_reach_the_url_host()
    {
        var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "selected";
        var parse = ActionModules.Create(ActionJsonExtract.Key); parse.Inputs["data"].Variable = "selected"; parse.Inputs["p0"].Value = "$"; parse.Outputs["v0"] = "dict";
        var set = Step("setOriginValue"); set.Inputs["key"].Value = "count"; set.Inputs["value"].Value = "$= 42L";
        var query = Step("dictToQueryString"); query.Outputs["value"] = "query"; query.Outputs["isSuccess"] = "ok";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {ok} && (long){dict}[\"count\"] == 42L";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "$$https://example.com/?{query}"; branch.Then.Add(url);
        var program = Program(read, parse, set, query, branch); program.Variables.Add(new() { Name = "selected" }); program.Variables.Add(new() { Name = "query" });
        var action = new ActionDefinition { Name = "dictionary flow", Content = program }; var library = new ActionLibraryDocument { Actions = [action] }; var opened = new List<string>();
        var result = new ActionRuntime().Run(action, new() { ReadSelectedText = (_, _) => new(true, "{\"q\":\"a+b\"}"), OpenUrl = opened.Add }, library);
        Assert.True(result.Completed); Assert.Equal("https://example.com/?q=a%2Bb&count=42", Assert.Single(opened));
    }
}
