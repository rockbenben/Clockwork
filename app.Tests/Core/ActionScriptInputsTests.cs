using System.Globalization;
using System.Text.Json.Nodes;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptInputsTests
{
    internal const string AllTypes = "object Main(string text, string? note=null, bool flag=true, int count=1, long large=2, double ratio=1.5, decimal price=2m, int? limit=null, bool? maybe=null, string[] names=null, int[] ids=null, object data=null, DateTimeOffset when=default, TimeSpan duration=default, string quicker_in_param=\"\") => null;";
    [Fact]
    public void Form_values_use_invariant_numeric_types_nullable_values_arrays_objects_and_time()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var schema = ActionScriptCompiler.Analyze(AllTypes).ToDictionary(p => p.Name);
            object? Value(string name, string value) => ActionScriptInputs.Parse(schema[name], value);
            Assert.Equal("  text  ", Value("text", "  text  ")); Assert.Equal("  ", Value("note", "  ")); Assert.Null(Value("note", ""));
            Assert.False((bool)Value("flag", "false")!); Assert.Equal(12, Value("count", "12")); Assert.Equal(long.MaxValue, Value("large", long.MaxValue.ToString(CultureInfo.InvariantCulture)));
            Assert.Equal(1.25d, Value("ratio", "1.25")); Assert.Equal(1.25m, Value("price", "1.25")); Assert.Null(Value("limit", "")); Assert.Equal(3, Value("limit", "3")); Assert.Null(Value("maybe", ""));
            Assert.Equal(new[] { "a", "b" }, Assert.IsType<string[]>(Value("names", "[\"a\",\"b\"]")));
            Assert.Equal(new[] { 1, 2 }, Assert.IsType<int[]>(Value("ids", "[1,2]")));
            Assert.Equal(3, Assert.IsType<JsonObject>(Value("data", "{\"value\":3}"))["value"]!.GetValue<int>());
            var date = Assert.IsType<DateTimeOffset>(Value("when", "2026-11-12T12:34:56+08:00")); Assert.Equal(TimeSpan.FromHours(8), date.Offset);
            Assert.Equal(TimeSpan.FromSeconds(90), Value("duration", "00:01:30")); Assert.Contains("+08:00", ActionScriptInputs.Format(date));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory] [InlineData("count", "2147483648")] [InlineData("ratio", "1,5")] [InlineData("ratio", "NaN")]
    [InlineData("price", "1,5")] [InlineData("ids", "[1.5]")] [InlineData("names", "[1]")]
    [InlineData("when", "not a date")] [InlineData("duration", "bad")]
    public void Invalid_fields_are_located_at_their_parameter(string name, string value)
    {
        var parameter = ActionScriptCompiler.Analyze(AllTypes).Single(p => p.Name == name);
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptInputs.Parse(parameter, value));
        Assert.Equal(ActionScriptStage.Parameters, error.Stage); Assert.Equal(parameter.Line, error.Line); Assert.Equal(parameter.Column, error.Column);
    }

    [Fact]
    public void Prompt_override_is_transient_and_only_affects_eligible_direct_invocations()
    {
        var action = ActionScriptTests.Script("int Main(int count=1) => count;"); int prompts = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Preview), PromptScriptParameters = true,
            ReadScriptParameters = (_, _) => { prompts++; return new Dictionary<string, object?> { ["count"] = 2 }; } };
        var result = new ActionRuntime().Run(action, host); Assert.True(result.Completed); Assert.Equal(2, result.ReturnValue); Assert.Equal(1, prompts);
        result = new ActionRuntime().Run(action, host with { Invocation = new(ActionEntrySource.Hotkey) });
        Assert.True(result.Completed); Assert.Equal(1, result.ReturnValue); Assert.Equal(1, prompts);
    }

    [Fact]
    public void Log_observer_failures_do_not_change_execution_or_its_stored_log()
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main() { qk.Log(\"one\"); }"),
            new() { OpenUrl = _ => { }, ScriptLog = _ => throw new InvalidOperationException("observer") });
        Assert.True(result.Completed); Assert.Equal("one", Assert.Single(result.ScriptLogs).Message); Assert.Equal(1, result.Trace!.RecordingFaults);
    }
}
