using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptBreakpointOptionsTests
{
    private const string Loop = "int Main()\n{\n int sum=0;\n for(int index=0;index<4;index++)\n {\n  sum+=index;\n }\n return sum;\n}";
    private static Task<ActionFlowResult> Run(string source, ActionScriptDebugSession debug, Action<ActionScriptLog>? log = null)
        => new ActionRuntime().RunAsync(new() { Id = "options", Name = "options", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } },
            new() { OpenUrl = _ => { }, ScriptDebug = debug, ScriptLog = log });
    private static string? Value(ActionScriptDebugPause pause, string name) => pause.Variables.Single(value => value.Name == name).Value?.Preview;
    private static async Task<ActionScriptDebugPause> Paused(ActionScriptDebugSession debug, Task<ActionFlowResult> task)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (debug.State.Pause == null) { if (task.IsCompleted) { var ended = await task; Assert.Fail("Run ended: " + ended.Failure?.Error); } await Task.Delay(10, deadline.Token); }
        return debug.State.Pause!;
    }
    [Fact]
    public async Task A_condition_reads_each_current_value_and_pauses_before_the_effect_only_when_true()
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.ConfigureBreakpoint(6, new("$= {index} == 2"));
        var seen = new List<(string?, string?)>();
        debug.Changed += () => { if (debug.State.Pause is { } pause) { seen.Add((Value(pause, "index"), Value(pause, "sum"))); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(Loop, debug).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(6, result.ReturnValue); Assert.Equal(new[] { ((string?)"2", (string?)"1") }, seen); Assert.Equal(0, debug.ObserverFaults);
    }
    [Theory] [InlineData("")] [InlineData("$= true")] [InlineData("$= false")]
    public async Task An_empty_or_constant_condition_keeps_its_boolean_meaning(string condition)
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.ConfigureBreakpoint(6, new(condition)); int pauses = 0;
        debug.Changed += () => { if (debug.State.Pause != null) { pauses++; debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(Loop, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(condition == "$= false" ? 0 : 4, pauses);
    }
    [Fact]
    public async Task A_conditional_logpoint_writes_literal_messages_without_pausing_and_uses_the_live_log_sink()
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.ConfigureBreakpoint(6, new("$= {index} % 2 == 0", "$= {index} {0}")); int pauses = 0; var live = new List<ActionScriptLog>();
        debug.Changed += () => { if (debug.State.Pause != null) { pauses++; debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(Loop, debug, entry => live.Add(entry)).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(0, pauses); Assert.Equal(6, result.ReturnValue); Assert.Equal(2, result.ScriptLogs.Count);
        Assert.All(result.ScriptLogs, entry => Assert.Equal(new("$= {index} {0}", "info"), entry)); Assert.Equal(result.ScriptLogs, live);
    }
    [Fact]
    public async Task A_step_still_pauses_at_a_false_condition_or_a_logpoint()
    {
        const string source = "int Main()\n{\n int value=1;\n value++;\n value++;\n return value;\n}";
        using var debug = new ActionScriptDebugSession("options", source); debug.SetBreakpoint(3, true); debug.ConfigureBreakpoint(4, new("$= false")); debug.ConfigureBreakpoint(5, new(LogMessage: "step")); var task = Run(source, debug);
        try
        {
            Assert.Equal(3, (await Paused(debug, task)).Point.Line); Assert.True(debug.Resume(ActionDebugCommand.Over));
            Assert.Equal(4, (await Paused(debug, task)).Point.Line); Assert.True(debug.Resume(ActionDebugCommand.Over));
            Assert.Equal(5, (await Paused(debug, task)).Point.Line); debug.SetBreakpoint(3, false); Assert.True(debug.Resume(ActionDebugCommand.Continue));
            var result = await task.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("step", Assert.Single(result.ScriptLogs).Message);
        }
        finally { debug.Stop(); await task.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Theory]
    [InlineData("$= {missing} > 0")]
    [InlineData("$= (")]
    [InlineData("$= 1")]
    [InlineData("$= int.Parse(\"invalid\") > 0")]
    public async Task Condition_errors_keep_the_source_location_and_the_inner_expression_diagnostic(string condition)
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.ConfigureBreakpoint(6, new(condition)); var result = await Run(Loop, debug).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); var error = Assert.IsType<ActionScriptException>(result.Failure?.ScriptError);
        Assert.Equal("BREAKPOINT_CONDITION", error.Code); Assert.Equal("debug.condition", error.OperationId); Assert.Equal(6, error.Line); Assert.Equal(3, error.Column); Assert.NotNull(error.InnerException); Assert.NotEmpty(error.Detail!);
    }
    [Fact]
    public async Task Condition_evaluation_preserves_a_local_declared_type_and_exact_integer_width()
    {
        const string source = "int Main()\n{\n int value=2;\n object boxed=\"text\";\n return value;\n}";
        using var debug = new ActionScriptDebugSession("options", source); debug.ConfigureBreakpoint(5, new("$= {value}.GetType() == typeof(int) && {boxed}.GetType() == typeof(string)")); int pauses = 0;
        debug.Changed += () => { if (debug.State.Pause != null) { pauses++; debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(source, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, pauses);
        using var bad = new ActionScriptDebugSession("options", source); bad.ConfigureBreakpoint(5, new("$= {boxed}.Length == 4"));
        var failed = await Run(source, bad).WaitAsync(TimeSpan.FromSeconds(8)); Assert.Equal("BREAKPOINT_CONDITION", failed.Failure?.ScriptError?.Code);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Unassigned_and_unboxable_locals_are_not_read_by_a_condition(bool span)
    {
        string source = span ? "int Main()\n{\n Span<int> value=stackalloc int[1];\n return value[0];\n}" : "int Main()\n{\n int value;\n value=1;\n return value;\n}";
        using var debug = new ActionScriptDebugSession("options", source); debug.ConfigureBreakpoint(4, new("$= {value} == null")); var result = await Run(source, debug).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); Assert.Equal("BREAKPOINT_CONDITION", result.Failure?.ScriptError?.Code); Assert.Equal(4, result.Failure?.ScriptError?.Line);
    }
    [Fact]
    public async Task A_condition_can_call_an_available_delegate_without_reentering_breakpoints()
    {
        const string source = "int Main()\n{\n Func<bool> predicate=Test;\n return 7;\n}\nbool Test()\n{\n return true;\n}";
        using var debug = new ActionScriptDebugSession("options", source); debug.ConfigureBreakpoint(4, new("$= {predicate}()")); debug.SetBreakpoint(8, true); var lines = new List<int>();
        debug.Changed += () => { if (debug.State.Pause is { } pause) { lines.Add(pause.Point.Line); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(source, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { 4 }, lines); Assert.Equal(7, result.ReturnValue);
    }
    [Fact]
    public async Task An_unbound_or_removed_condition_never_executes()
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.ConfigureBreakpoint(2, new("$= int.Parse(\"bad\") > 0")); debug.ConfigureBreakpoint(6, new("$= int.Parse(\"bad\") > 0")); debug.SetBreakpoint(6, false);
        var result = await Run(Loop, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Empty(debug.BoundBreakpoints); Assert.DoesNotContain(6, debug.BreakpointOptions.Keys);
    }
    [Fact]
    public async Task Separate_iterator_visits_apply_the_condition_to_their_own_values()
    {
        const string source = "int Main()\n{\n for(int index=0;index<3;\n     index++)\n {\n }\n return 3;\n}";
        using var debug = new ActionScriptDebugSession("options", source); debug.ConfigureBreakpoint(4, new("$= {index} == 1", "iterator"));
        var result = await Run(source, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("iterator", Assert.Single(result.ScriptLogs).Message);
    }
    [Fact]
    public async Task Logpoints_obey_the_existing_log_limit_and_locate_the_overflow()
    {
        const string source = "int Main()\n{\n for(int index=0;index<1100;index++)\n {\n  int value=index;\n }\n return 0;\n}";
        using var debug = new ActionScriptDebugSession("options", source); debug.ConfigureBreakpoint(5, new(LogMessage: "bounded")); var result = await Run(source, debug, _ => throw new InvalidOperationException("observer")).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); Assert.Equal(1024, result.ScriptLogs.Count); Assert.Equal("LIMIT_EXCEEDED", result.Failure?.ScriptError?.Code); Assert.Equal(5, result.Failure?.ScriptError?.Line);
    }
    [Fact]
    public async Task Run_to_a_line_still_pauses_at_a_false_condition()
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.SetBreakpoint(3, true); debug.ConfigureBreakpoint(6, new("$= false")); var task = Run(Loop, debug);
        try
        {
            await Paused(debug, task); debug.SetBreakpoint(3, false); Assert.True(debug.RunToLine(6)); Assert.Equal(6, (await Paused(debug, task)).Point.Line);
            debug.Stop(); Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(8))).Cancelled);
        }
        finally { debug.Stop(); await task.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Fact]
    public void Invalid_options_are_atomic_and_public_options_are_detached_readonly_values()
    {
        using var debug = new ActionScriptDebugSession("options", Loop); debug.ConfigureBreakpoint(6, new(" $= true ", "message")); var snapshot = debug.BreakpointOptions;
        Assert.Throws<ArgumentException>(() => debug.ConfigureBreakpoint(6, new("index > 2"))); Assert.Equal("$= true", debug.BreakpointOptions[6].Condition);
        Assert.Throws<ArgumentException>(() => debug.ConfigureBreakpoint(6, new(LogMessage: new string('x', 4097)))); Assert.Equal("message", debug.BreakpointOptions[6].LogMessage);
        Assert.Throws<ArgumentOutOfRangeException>(() => debug.ConfigureBreakpoint(100, new()));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<int, ActionScriptBreakpoint>)snapshot).Clear()); debug.SetBreakpoint(6, false); Assert.Single(snapshot); Assert.Empty(debug.BreakpointOptions);
    }
}
