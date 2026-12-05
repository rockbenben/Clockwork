using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionTextModuleTests
{
    private static ActionModuleResult Run(string key, Dictionary<string, object> values, Func<bool>? cancelled = null)
        => ActionTextModules.Execute(key, name => values.TryGetValue(name, out var value) ? value : ActionParameters.Resolve(
            new() { Value = ActionModules.Get(key).Inputs.Single(p => p.Key == name).DefaultValue },
            ActionModules.Get(key).Inputs.Single(p => p.Key == name).Type, new Dictionary<string, object>()), cancelled ?? (() => false));
    private static string Result(ActionModuleResult result) { Assert.True(result.Success, result.Error); return (string)result.Outputs["output"]; }

    [Fact]
    public void Module_contracts_follow_the_local_catalog_with_canonical_match_keys_and_explicit_new_step_defaults()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app", "Core", "ActionProgram.cs"))) directory = directory.Parent;
        Assert.NotNull(directory);
        // The research checkout is local-only; this small contract extract must also run in CI.
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerTextModuleContracts.json")));
        foreach (var actual in ActionTextModules.All)
        {
            var declared = catalog.RootElement.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("key").GetString() == actual.Key);
            Assert.Equal(declared.GetProperty("inputs").EnumerateArray().Select(p => p.GetProperty("key").GetString()), actual.Inputs.Select(p => p.Key));
            Assert.Equal(declared.GetProperty("outputs").EnumerateArray().Select(p => p.GetProperty("key").GetString()!.Trim()), actual.Outputs.Select(p => p.Key));
            foreach (var port in actual.Inputs)
            {
                var expected = declared.GetProperty("inputs").EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(expected.GetProperty("defaultValue").GetString(), port.DefaultValue);
                // The JSON page explicitly accepts JToken; its Text catalog field is represented as a checked union locally.
                if (actual.Key == ActionJsonExtract.Key && port.Key == "data") Assert.Equal(ActionValueType.Any, port.Type);
                else Assert.Equal(expected.GetProperty("type").GetString() switch { "Enum" => ActionValueType.Text, "Integer" => ActionValueType.Integer, var name => Enum.Parse<ActionValueType>(name!) }, port.Type);
                if (expected.TryGetProperty("newStepDefaultValue", out var seed)) Assert.Equal(seed.GetString(), ActionModules.Create(actual.Key).Inputs[port.Key].Value);
            }
        }
        Assert.Equal("false", ActionModules.Create("sys:strReplace").Inputs["replaceEscapes"].Value);
        Assert.Equal("true", ActionModules.Get("sys:strReplace").Inputs.Single(p => p.Key == "replaceEscapes").DefaultValue);
    }

    [Fact]
    public void Splitting_keeps_whitespace_and_respects_empty_items_multi_separators_and_escape_order()
    {
        var split = Run("sys:splitString", new() { ["data"] = " a;;b;", ["separator"] = ";" });
        Assert.Equal(new object[] { " a", "b" }, (IReadOnlyList<object>)split.Outputs["output"]);
        split = Run("sys:splitString", new() { ["data"] = "a;;", ["separator"] = ";", ["removeEmpty"] = false });
        Assert.Equal(new object[] { "a", "", "" }, (IReadOnlyList<object>)split.Outputs["output"]);
        split = Run("sys:splitString", new() { ["data"] = "a\r\nb;c\td", ["separator"] = "\\r\\n\n;\n\\t", ["multiSeparator"] = true, ["escapeSeparator"] = true });
        Assert.Equal(new object[] { "a", "b", "c", "d" }, (IReadOnlyList<object>)split.Outputs["output"]);
        Assert.Empty((IReadOnlyList<object>)Run("sys:splitString", new() { ["data"] = "" }).Outputs["output"]);
        Assert.Throws<InvalidDataException>(() => Run("sys:splitString", new() { ["data"] = "a", ["separator"] = "" }));
    }

    [Fact]
    public void Joining_consumes_values_instead_of_variable_names_and_uses_invariant_conversion()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("a\r\n1.5\r\n", Result(Run("sys:joinList", new() { ["list"] = new object[] { "a", 1.5d, null! }, ["separator"] = "\\r\\n", ["escapeSeparator"] = true })));
            Assert.Equal("ab", Result(Run("sys:joinList", new() { ["list"] = new object[] { "a", "b" }, ["separator"] = "" })));
            Assert.Equal("", Result(Run("sys:joinList", new() { ["list"] = Array.Empty<object>() })));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Literal_and_regex_replacement_keep_their_distinct_case_capture_and_escape_semantics()
    {
        Assert.Equal("A.B", Result(Run("sys:strReplace", new() { ["input"] = "a.b", ["old"] = "a.b", ["new"] = "A.B", ["ignoreCase"] = true })));
        Assert.Equal("a\\nB", Result(Run("sys:strReplace", new() { ["input"] = "a\\nb", ["old"] = "b", ["new"] = "B", ["replaceEscapes"] = false })));
        Assert.Equal("a\tBb", Result(Run("sys:strReplace", new() { ["input"] = "a\nb", ["old"] = "\\n", ["new"] = "\\tB", ["escapeOld"] = true })));
        Assert.Equal("1:a\n2:b", Result(Run("sys:strReplace", new() { ["input"] = "a1 b2", ["old"] = "([a-z])(\\d) ?", ["new"] = "$2:$1\\n", ["useRegex"] = true })).TrimEnd('\n'));
        Assert.Equal("x", Result(Run("sys:strReplace", new() { ["input"] = "A\nB", ["old"] = "a.b", ["new"] = "x", ["useRegex"] = true, ["ignoreCase"] = true })));
        Assert.Throws<InvalidDataException>(() => Run("sys:strReplace", new() { ["input"] = "abc", ["old"] = "", ["new"] = "x" }));
    }

    [Fact]
    public void Batch_replacement_uses_ordered_rules_and_explicit_delimiters_without_decoding_row_boundaries()
    {
        Assert.Equal("CC|CC A", Result(Run("sys:strReplace", new() { ["type"] = "batch", ["input"] = "cc a", ["batchReplaceData"] = "a|A\ncc|||CC|CC" })));
        Assert.Equal("c", Result(Run("sys:strReplace", new() { ["type"] = "batch", ["input"] = "a", ["batchReplaceData"] = "a|b\nb|c" })));
        Assert.Equal("b|B\nc", Result(Run("sys:strReplace", new() { ["type"] = "batch", ["input"] = "a|A", ["batchReplaceData"] = "|==>\na|A=>b|B\\nc" })));
        Assert.Throws<InvalidDataException>(() => Run("sys:strReplace", new() { ["type"] = "batch", ["input"] = "a", ["batchReplaceData"] = "a|A\ninvalid" }));
        Assert.Contains("batchReplaceData:3", Assert.Throws<InvalidDataException>(() => Run("sys:strReplace", new()
            { ["type"] = "batch", ["input"] = "a", ["batchReplaceData"] = "|==>\na=>A\n(=>bad", ["useRegex"] = true })).Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    public void Regex_modes_follow_the_documented_group_table_and_expose_only_the_applicable_raw_objects(string mode)
    {
        var result = Run("sys:regexExtract", new() { ["getGroup"] = mode, ["data"] = "a1 b2", ["pattern"] = "([a-z])([0-9])" });
        Assert.True(result.Success); Assert.Equal(true, result.Outputs["isSuccess"]);
        Assert.Equal(mode == "1" ? new object[] { "a", "1" } : new object[] { "a1", "b2" }, (IReadOnlyList<object>)result.Outputs["matches"]);
        if (mode == "2")
        {
            Assert.Equal(new object[] { "a", "b" }, (IReadOnlyList<object>)result.Outputs["match1"]);
            Assert.Equal(new object[] { "1", "2" }, (IReadOnlyList<object>)result.Outputs["match2"]);
            Assert.Empty((IReadOnlyList<object>)result.Outputs["match5"]);
        }
        else { Assert.Equal(mode == "1" ? "a" : "a1", result.Outputs["match1"]); Assert.Equal("", result.Outputs["match5"]); }
        Assert.Equal(mode == "1", result.Outputs.ContainsKey("matchObj")); Assert.Equal(mode != "1", result.Outputs.ContainsKey("matchesCollection"));
        if (mode == "1") Assert.Equal("a1", Assert.IsType<Match>(result.Outputs["matchObj"]).Value);
        else Assert.Equal(2, Assert.IsType<MatchCollection>(result.Outputs["matchesCollection"]).Count);
    }

    [Fact]
    public void Regex_options_zero_width_and_non_contiguous_capture_numbers_keep_dotnet_semantics()
    {
        var reverse = Run("sys:regexExtract", new() { ["data"] = "a1 b2", ["pattern"] = "[a-z]\\d", ["rightToLeft"] = true });
        Assert.Equal(new object[] { "b2", "a1" }, (IReadOnlyList<object>)reverse.Outputs["matches"]);
        var groups = Run("sys:regexExtract", new() { ["getGroup"] = "1", ["data"] = "a", ["pattern"] = "(?<42>a)(b)?" });
        Assert.Equal(new object[] { "", "a" }, (IReadOnlyList<object>)groups.Outputs["matches"]);
        var zero = Run("sys:regexExtract", new() { ["data"] = "ab", ["pattern"] = "(?:)" });
        Assert.Equal(3, ((IReadOnlyList<object>)zero.Outputs["matches"]).Count);
        Assert.True(Run("sys:regexExtract", new() { ["data"] = "a\nb", ["pattern"] = "a.b", ["singleLine"] = true }).Success);
        Assert.True(Run("sys:regexExtract", new() { ["data"] = "a\nb", ["pattern"] = "^b$", ["multiLine"] = true }).Success);
        var previous = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR"); Assert.True(Run("sys:regexExtract", new() { ["data"] = "file", ["pattern"] = "FILE", ["ignoreCase"] = true }).Success); }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Regex_failure_updates_only_status_and_honors_its_policy_while_binding_errors_remain_fatal()
    {
        foreach (bool stop in new[] { false, true })
        {
            var regex = ActionModules.Create("sys:regexExtract"); regex.Inputs["data"].Value = "abc"; regex.Inputs["pattern"].Value = "\\d+";
            regex.Inputs["stopIfFail"].Value = stop.ToString(); regex.Outputs = new() { ["isSuccess"] = "ok", ["matches"] = "all", ["match1"] = "first" };
            if (stop) regex.Inputs["stopIfFail"].Variable = "ok";
            var after = ActionModules.Create("sys:openUrl"); after.Inputs["url"].Value = "https://example.com"; int effects = 0;
            var program = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" },
                new() { Name = "all", Type = ActionValueType.List, DefaultValue = "[\"old\"]" }, new() { Name = "first", DefaultValue = "old" }], Steps = [regex, after] };
            var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => effects++ });
            Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? 0 : 1, effects); Assert.Equal(false, result.Variables["ok"]);
            Assert.Equal("old", result.Variables["first"]); Assert.Equal(new object[] { "old" }, (IReadOnlyList<object>)result.Variables["all"]);
            regex.Inputs["data"].Value = "$= new[]{1}[4]";
            result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("binding failed") });
            Assert.False(result.Completed); Assert.Equal("data", Assert.Single(result.Events).ExpressionError!.Field);
        }
    }

    [Fact]
    public void Inactive_replacement_parameters_are_neither_evaluated_nor_compiled_and_failed_outputs_are_atomic()
    {
        var replace = ActionModules.Create("sys:strReplace"); replace.Inputs["input"].Value = "a"; replace.Inputs["old"].Value = "a"; replace.Inputs["new"].Value = "A";
        replace.Inputs["batchReplaceData"].Value = "$= invalid ignored"; replace.Inputs["ignoreCase"].Value = "$= invalid ignored"; replace.Outputs["output"] = "text";
        var program = new ActionProgram { Variables = [new() { Name = "text", DefaultValue = "old" }], Steps = [replace] };
        Assert.Equal("A", ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }).Variables["text"]);
        replace.Inputs["type"].Value = "batch"; replace.Inputs["batchReplaceData"].Value = "a|A\ninvalid";
        replace.Inputs["old"].Value = "$= also ignored"; replace.Inputs["new"].Value = "$= also ignored";
        var failed = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }); Assert.False(failed.Completed); Assert.Equal("old", failed.Variables["text"]);
        var regex = ActionModules.Create("sys:regexExtract"); regex.Inputs["getGroup"].Value = "1"; regex.Inputs["data"].Value = "a"; regex.Inputs["pattern"].Value = "a";
        regex.Outputs = new() { ["isSuccess"] = "ok", ["matchObj"] = "bad" };
        program = new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "bad", Type = ActionValueType.Boolean }], Steps = [regex] };
        failed = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }); Assert.False(failed.Completed); Assert.Equal(false, failed.Variables["ok"]);
    }

    [Fact]
    public void Text_pipeline_flows_through_selection_lists_each_and_url_outputs()
    {
        var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "text";
        var regex = ActionModules.Create("sys:regexExtract"); regex.Inputs["data"].Variable = "text"; regex.Inputs["pattern"].Value = "[a-z]\\d"; regex.Outputs["matches"] = "list";
        var join = ActionModules.Create("sys:joinList"); join.Inputs["list"].Variable = "list"; join.Inputs["separator"].Value = ";"; join.Outputs["output"] = "text";
        var replace = ActionModules.Create("sys:strReplace"); replace.Inputs["input"].Variable = "text"; replace.Inputs["old"].Value = "1"; replace.Inputs["new"].Value = "X"; replace.Outputs["output"] = "text";
        var split = ActionModules.Create("sys:splitString"); split.Inputs["data"].Variable = "text"; split.Inputs["separator"].Value = ";"; split.Outputs["output"] = "list";
        var each = ActionModules.Create("sys:each"); each.Inputs["input"].Variable = "list"; each.Outputs["item"] = "item";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{item}"; each.Then.Add(open);
        var program = new ActionProgram { Variables = [new() { Name = "text" }, new() { Name = "list", Type = ActionValueType.List }, new() { Name = "item", Type = ActionValueType.Any }], Steps = [read, regex, join, replace, split, each] };
        var opened = new List<string>(); var result = new ActionRuntime().Run(new() { Name = "Text pipeline", Content = program }, new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(true, "a1 b2") });
        Assert.True(result.Completed); Assert.Equal(new[] { "https://example.com/aX", "https://example.com/b2" }, opened);
    }

    [Fact]
    public void Regex_objects_are_usable_in_following_expressions_and_dangerous_patterns_time_out()
    {
        var regex = ActionModules.Create("sys:regexExtract"); regex.Inputs["getGroup"].Value = "1"; regex.Inputs["data"].Value = "a1"; regex.Inputs["pattern"].Value = "([a-z])(\\d)"; regex.Outputs["matchObj"] = "match";
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= ((System.Text.RegularExpressions.Match){match}).Groups[2].Value";
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "match", Type = ActionValueType.Any }], Steps = [regex, stop] }, new() { OpenUrl = _ => { } });
        Assert.True(result.Completed); Assert.Equal("1", result.ReturnValue);
        var timed = Run("sys:regexExtract", new() { ["data"] = new string('a', 20000) + "!", ["pattern"] = "(a+)+$" });
        Assert.False(timed.Success); Assert.StartsWith(Strings.Get("Ed_RegexPattern") + ":", timed.Error);
        int checks = 0;
        Assert.Throws<OperationCanceledException>(() => Run("sys:regexExtract", new() { ["data"] = new string('a', 100), ["pattern"] = "a" }, () => ++checks >= 5));
    }
}
