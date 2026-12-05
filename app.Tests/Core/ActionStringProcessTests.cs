using System.Globalization;
using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionStringProcessTests
{
    private static ActionModuleResult Run(string method, string data, Dictionary<string, object>? values = null, Func<bool>? cancelled = null)
        => ActionStringProcess.Execute(key => key == "method" ? method : key == "data" ? data : values?.GetValueOrDefault(key)
            ?? ActionParameters.Resolve(new() { Value = ActionStringProcess.Module.Inputs.Single(p => p.Key == key).DefaultValue },
                ActionStringProcess.Module.Inputs.Single(p => p.Key == key).Type, new Dictionary<string, object>()), cancelled ?? (() => false));
    private static string Output(string method, string data, Dictionary<string, object>? values = null)
    {
        var result = Run(method, data, values); Assert.True(result.Success, result.Error);
        Assert.Equal(true, result.Outputs["isSuccess"]); return (string)result.Outputs["output"];
    }
    private static ActionProgram Program(ActionProgramStep step) => new()
    {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "text", DefaultValue = "preserved" }],
        Steps = [step],
    };
    private static ActionProgramStep Step(string method, string data)
    {
        var step = ActionModules.Create(ActionStringProcess.Key); step.Inputs["method"].Value = method; step.Inputs["data"].Value = data;
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "text" }; return step;
    }

    [Theory]
    [InlineData("toUpper", "abc", "ABC")]
    [InlineData("toLower", "ABC", "abc")]
    [InlineData("reverse", "A😀é", "é😀A")]
    [InlineData("substring", "abc", "abc")]
    [InlineData("trimStart", " \ta \t", "a \t")]
    [InlineData("trimEnd", " \ta \t", " \ta")]
    [InlineData("trim", " \ta \t", "a")]
    [InlineData("urlEncode", "中文 +", "%E4%B8%AD%E6%96%87+%2B")]
    [InlineData("urlDecode", "%E4%B8%AD%E6%96%87+%2B", "中文 +")]
    [InlineData("urlDataDecode", "%E4%B8%AD+%2B", "中++")]
    [InlineData("htmlEncode", "<a>&\"", "&lt;a&gt;&amp;&quot;")]
    [InlineData("htmlDecode", "&lt;a&gt;&amp;&quot;", "<a>&\"")]
    [InlineData("intercappedToSentence", "thisIsChina HTTPServer", "this Is China HTTP Server")]
    [InlineData("base64Encode", "中文", "5Lit5paH")]
    [InlineData("base64Decode", "5Lit5paH", "中文")]
    [InlineData("removeEmptyLine", "a\r\n \r\nb\r\t\rc", "a\nb\nc")]
    [InlineData("mergeEmptyLine", "a\n\n \n\tb\n", "a\n\n\tb\n")]
    [InlineData("sortLinesAsc", "b\nA\na", "A\na\nb")]
    [InlineData("sortLinesDesc", "b\nA\na", "b\na\nA")]
    [InlineData("reverseLines", "a\r\nb\r\nc", "c\nb\na")]
    [InlineData("toTitleCase", "hello world", "Hello World")]
    [InlineData("formatJson", "[1,2]", "[\n  1,\n  2\n]")]
    [InlineData("md5", "abc", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("sha256Hash", "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("sha1Hash", "abc", "a9993e364706816aba3e25717850c26c9cd0d89d")]
    [InlineData("escapeJson", "a\nb", "\"a\\nb\"")]
    [InlineData("DecodeUnicode", "\\u65b9\\u6b63\\u5c0f", "方正小")]
    [InlineData("convertEncoding", "ASCII", "ASCII")]
    [InlineData("toCnNum", "1234", "壹仟贰佰叁拾肆元")]
    [InlineData("cn2num", "一万二千三百四十五点四五", "12345.45")]
    [InlineData("num2cn", "12,345.45", "一万二千三百四十五点四五")]
    [InlineData("ExpandEnvironmentVariables", "literal", "literal")]
    [InlineData("padLeft", "abc", "       abc")]
    [InlineData("padRight", "abc", "abc       ")]
    [InlineData("insert", "abc", "abc")]
    [InlineData("append", "abc", "abc")]
    [InlineData("remove", "abc", "abc")]
    [InlineData("removeZeroWidthChars", "a\u200b\u200c\u200d\u2060\ufeffb", "ab")]
    [InlineData("html2text", "<p>a&amp;b</p><!--hidden--><script>bad()</script><style>bad</style><div>c<br>d</div>", "a&b\nc\nd\n")]
    public void Every_declared_operation_executes_with_independent_examples(string method, string data, string expected)
        => Assert.Equal(expected, Output(method, data).Replace("\r\n", "\n"));

    [Fact]
    public void Method_choices_and_active_parameter_contract_are_pinned_to_the_source_catalog()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerTextModuleContracts.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerTextModuleContracts.json")));
        var module = contract.RootElement.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("key").GetString() == ActionStringProcess.Key);
        Assert.Equal(module.GetProperty("methods").EnumerateArray().Select(m => m.GetString()), ActionStringProcess.Methods);
        Assert.Equal(ActionStringProcess.Methods, ActionTextModules.Choices(ActionStringProcess.Key, "method").Select(c => c.Key));
        foreach (var port in module.GetProperty("inputs").EnumerateArray())
            if (port.TryGetProperty("validForList", out var active))
                foreach (string method in ActionStringProcess.Methods)
                    Assert.Equal(active.EnumerateArray().Any(item => item.GetString() == method), ActionStringProcess.UsesInput(method, port.GetProperty("key").GetString()!));
        Assert.Equal("", ActionModules.Create(ActionStringProcess.Key).Inputs["method"].Value);
    }

    [Fact]
    public void Positions_follow_negative_start_and_substring_end_rules_without_clamping()
    {
        Assert.Equal("aabba", Output("insert", "aaa", new() { ["start"] = 2, ["value"] = "bb" }));
        Assert.Equal("abcde", Output("remove", "abcdefg", new() { ["start"] = -2, ["length"] = 2 }));
        Assert.Equal("efg", Output("substring", "abcdefg", new() { ["start"] = -3 }));
        Assert.Equal("cde", Output("substring", "abcdefg", new() { ["start"] = 2, ["length"] = -2 }));
        Assert.Equal("", Output("substring", "abcdefg", new() { ["start"] = 7 }));
        Assert.Equal("**abc", Output("padLeft", "abc", new() { ["totalWidth"] = 5, ["paddingChar"] = "*" }));
        Assert.Equal("abc", Output("padRight", "abc", new() { ["totalWidth"] = 1 }));
        Assert.Equal("abc!", Output("append", "abc", new() { ["value"] = "!" }));
        Assert.False(Run("substring", "abc", new() { ["start"] = -4 }).Success);
        Assert.False(Run("substring", "abc", new() { ["start"] = 2, ["length"] = -2 }).Success);
        Assert.False(Run("remove", "abc", new() { ["length"] = -1 }).Success);
        Assert.False(Run("padLeft", "abc", new() { ["paddingChar"] = "ab" }).Success);
        Assert.Throws<InvalidDataException>(() => Run("substring", "abc", new() { ["start"] = 0.5 }));
    }

    [Fact]
    public void Encodings_support_registered_code_pages_and_reject_invalid_bytes_or_lossy_conversion()
    {
        Assert.Equal("%D6%D0%CE%C4", Output("urlEncode", "中文", new() { ["srcEncoding"] = "gbk" }));
        Assert.Equal("中文 +", Output("urlDecode", "%D6%D0%CE%C4+%2B", new() { ["srcEncoding"] = "gb2312" }));
        Assert.Equal("中文", Output("convertEncoding", "ä¸­æ–‡", new() { ["srcEncoding"] = "windows-1252", ["dstEncoding"] = "utf-8" }));
        Assert.False(Run("urlDecode", "%E4%B8", new() { ["srcEncoding"] = "utf-8" }).Success);
        Assert.False(Run("urlDecode", "%ZZ").Success);
        Assert.False(Run("urlEncode", "😀", new() { ["srcEncoding"] = "gbk" }).Success);
        Assert.False(Run("urlDecode", "a", new() { ["srcEncoding"] = "missing-encoding" }).Success);
        Assert.False(Run("base64Decode", "/w==").Success);
        Assert.False(Run("base64Decode", "bad").Success);
    }

    [Fact]
    public void Text_and_line_operations_preserve_their_distinct_whitespace_and_culture_rules()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("I", Output("toUpper", "i"));
            Assert.Equal("Istanbul City", Output("toTitleCase", "istanbul city"));
            Assert.Equal("A\na\nb", Output("sortLinesAsc", "b\na\nA"));
            Assert.Equal("a\n \nb", Output("mergeEmptyLine", "a\n \n\t\n\nb"));
            Assert.Equal("\u200b", Output("trim", " \u200b \t"));
            Assert.Equal("\t a \n", Output("removeZeroWidthChars", "\t\u200b a \n"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Assert.Equal("", Output("removeEmptyLine", " \r\n\t\n"));
        Assert.Equal("", Output("mergeEmptyLine", "\n\n\n"));
    }

    [Fact]
    public void Json_and_unicode_processing_do_not_apply_unrelated_escapes_or_evaluate_data()
    {
        string data = "\"quote\"\t\n中";
        Assert.Equal(data, JsonSerializer.Deserialize<string>(Output("escapeJson", data)));
        using var json = JsonDocument.Parse(Output("formatJson", "{\"x\":[1,true,null],\"s\":\"$= not code\"}"));
        Assert.Equal("$= not code", json.RootElement.GetProperty("s").GetString());
        Assert.Equal("😀\\n\\uZZZZ", Output("DecodeUnicode", "\\uD83D\\uDE00\\n\\uZZZZ"));
        Assert.Equal("2 < 3 > 1; text", Output("html2text", "2 < 3 > 1; <a title='1>0'>text</a>"));
        Assert.False(Run("formatJson", "{invalid}").Success);
    }

    [Theory]
    [InlineData("0", "零")]
    [InlineData("10", "十")]
    [InlineData("1001", "一千零一")]
    [InlineData("10001", "一万零一")]
    [InlineData("100000001", "一亿零一")]
    [InlineData("100010001", "一亿零一万零一")]
    [InlineData("1230000000000", "一兆二千三百亿")]
    [InlineData("-12.03", "负十二点零三")]
    public void Chinese_numbers_handle_section_zeros_signs_and_decimal_values(string number, string chinese)
    {
        Assert.Equal(chinese, Output("num2cn", number)); Assert.Equal(number, Output("cn2num", chinese));
    }

    [Fact]
    public void Chinese_financial_values_and_accepted_aliases_have_explicit_bounded_rules()
    {
        Assert.Equal("2026", Output("cn2num", "二〇二六")); Assert.Equal("20002.05", Output("cn2num", "兩萬零貳點零伍"));
        Assert.Equal("1000000000000", Output("cn2num", "一万亿"));
        Assert.Equal("壹万元零壹分", Output("toCnNum", "10000.01"));
        Assert.Equal("负壹元贰角肆分", Output("toCnNum", "-1.235")); Assert.Equal("零元", Output("toCnNum", "0"));
        Assert.Equal("零元壹分", Output("toCnNum", "0.01"));
        Assert.False(Run("num2cn", "12,34.5").Success); Assert.False(Run("num2cn", "1e3").Success);
        Assert.False(Run("cn2num", "一百cat").Success); Assert.False(Run("cn2num", "一百百").Success);
        Assert.False(Run("cn2num", "一亿" + new string('亿', 100)).Success);
        const string maximum = "79228162514264337593543950335";
        Assert.Equal(maximum, Output("cn2num", Output("num2cn", maximum)));
    }

    [Fact]
    public void Operation_failure_writes_only_status_and_resolves_stop_policy_before_that_write()
    {
        var step = Step("formatJson", "invalid"); var program = Program(step);
        var failed = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } });
        Assert.False(failed.Completed); Assert.Equal(false, failed.Variables["ok"]); Assert.Equal("preserved", failed.Variables["text"]);
        step.Inputs["stopIfFail"].Variable = "ok";
        Assert.False(ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }).Completed);
        step.Inputs["stopIfFail"] = new() { Value = "false" };
        var continued = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } });
        Assert.True(continued.Completed); Assert.Single(continued.Events, e => !e.Success); Assert.Equal("preserved", continued.Variables["text"]);
    }

    [Fact]
    public void Dynamic_parameters_are_reevaluated_and_unused_parameters_are_never_compiled_or_read()
    {
        var step = Step("substring", "abcdef"); step.Inputs["start"].Value = "$= {index}"; step.Inputs["length"].Value = "1";
        step.Inputs["srcEncoding"].Value = "$= not used"; step.Inputs["value"].Value = "$= not used";
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "3"; loop.Outputs["count"] = "index"; loop.Then.Add(step);
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{text}"; loop.Then.Add(open);
        var program = Program(loop); program.Variables.Add(new() { Name = "index", Type = ActionValueType.Number });
        var opened = new List<string>(); var result = ActionFlowRunner.Run(program, new() { OpenUrl = opened.Add });
        Assert.True(result.Completed); Assert.Equal(new[] { "https://example.com/a", "https://example.com/b", "https://example.com/c" }, opened);
        Assert.Equal("abc", (string)ActionStringProcess.Execute(key => key switch { "method" => "toLower", "data" => "ABC", _ => throw new Exception(key) }, () => false).Outputs["output"]);
    }

    [Fact]
    public void Binding_and_integer_conversion_errors_stay_fatal_and_keep_the_expression_field()
    {
        var step = Step("substring", "abc"); step.Inputs["stopIfFail"].Value = "false";
        step.Inputs["start"].Value = "$= 1.5";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { } });
        Assert.False(result.Completed); Assert.Equal(true, result.Variables["ok"]); Assert.Equal("preserved", result.Variables["text"]);
        Assert.Equal("start", Assert.Single(result.Events).ExpressionError!.Field);
        step.Inputs["start"].Value = "$= int.Parse(\"bad\")";
        result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { } });
        Assert.False(result.Completed); Assert.Equal("start", Assert.Single(result.Events).ExpressionError!.Field);
        step.Inputs["method"].Value = "$= \"urlDecode\""; step.Inputs["start"].Value = "$= int.Parse(\"unused\")"; step.Inputs["srcEncoding"].Value = "$= int.Parse(\"bad\").ToString()";
        result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { } });
        Assert.False(result.Completed); Assert.Equal("srcEncoding", Assert.Single(result.Events).ExpressionError!.Field);
    }

    [Fact]
    public void Environment_expansion_cancellation_and_output_conversion_use_the_shared_execution_boundary()
    {
        const string variable = "CW_TEST_TEXT_PROCESS";
        var prior = Environment.GetEnvironmentVariable(variable);
        try { Environment.SetEnvironmentVariable(variable, "value"); Assert.Equal("value/end", Output("ExpandEnvironmentVariables", "%" + variable + "%/end")); }
        finally { Environment.SetEnvironmentVariable(variable, prior); }
        int checks = 0; Assert.Throws<OperationCanceledException>(() => Run("reverse", new string('a', 100), cancelled: () => ++checks >= 3));
        var step = Step("toUpper", "abc"); step.Outputs["output"] = "bad";
        var program = Program(step); program.Variables.Add(new() { Name = "bad", Type = ActionValueType.Number });
        Assert.Throws<InvalidDataException>(() => ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }));
        step.Inputs["stopIfFail"].Value = "false"; step.Inputs["method"].Value = "missing";
        step.Outputs.Remove("output"); var failed = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } });
        Assert.False(failed.Completed); Assert.Equal(true, failed.Variables["ok"]);
    }
}
