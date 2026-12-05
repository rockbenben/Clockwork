using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptForIteratorDebugTests
{
    private static ActionDefinition Definition(string source) => new() { Id = "iterator-" + Guid.NewGuid().ToString("N"), Name = "iterator debug", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
    private static Task<ActionFlowResult> Run(ActionDefinition action, ActionScriptDebugSession? debug = null)
        => new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = debug });
    private static string? Value(ActionScriptDebugPause pause, string name) => pause.Variables.Single(value => value.Name == name).Value?.Preview;
    [Fact]
    public async Task Separate_iterators_pause_in_written_order_before_each_effect()
    {
        const string source = "int Main()\n{\n int sum=0;\n for(int index=0, other=0;\n     index<2;\n     index++,\n     other+=10)\n {\n  sum+=other;\n }\n return sum;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(6, true); debug.SetBreakpoint(7, true);
        var seen = new List<(int Line, string? Index, string? Other, string? Sum)>();
        debug.Changed += () => { if (debug.State.Pause is { } pause) { seen.Add((pause.Point.Line, Value(pause, "index"), Value(pause, "other"), Value(pause, "sum"))); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(10, result.ReturnValue);
        Assert.Equal(new (int, string?, string?, string?)[] { (6, "0", "0", "0"), (7, "1", "0", "0"), (6, "1", "10", "10"), (7, "2", "10", "10") }, seen);
        Assert.All(debug.Points.Where(point => point.Line is 6 or 7), point => Assert.EndsWith(":iterator", point.Id));
    }
    [Fact]
    public async Task Continue_runs_cleanup_before_the_iterator_and_break_skips_it()
    {
        const string source = "int Main()\n{\n int cleaned=0;\n for(int index=0;index<3;index++)\n {\n  try { if(index<2) continue; break; }\n  finally { cleaned++; }\n }\n return cleaned;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(4, true); var seen = new List<(string? Index, string? Cleaned)>();
        debug.Changed += () => { if (debug.State.Pause is { } pause) { if (pause.Point.Id.EndsWith(":iterator", StringComparison.Ordinal)) seen.Add((Value(pause, "index"), Value(pause, "cleaned"))); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Equal(new (string?, string?)[] { ("0", "1"), ("1", "2") }, seen);
    }
    [Fact]
    public async Task A_return_from_the_body_never_runs_or_pauses_the_iterator()
    {
        const string source = "int Main()\n{\n for(int index=0;index<2;qk.Log(\"iterator\")) { return 7; }\n return 0;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(3, true); int iterators = 0;
        debug.Changed += () => { if (debug.State.Pause is { } pause) { if (pause.Point.Id.EndsWith(":iterator", StringComparison.Ordinal)) iterators++; debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(7, result.ReturnValue); Assert.Empty(result.ScriptLogs); Assert.Equal(0, iterators);
    }
    [Fact]
    public async Task An_out_variable_from_an_earlier_iterator_is_assigned_at_the_later_iterator()
    {
        const string source = "int Main()\n{\n for(int index=0;\n     index<2;\n     Fill(out var amount),\n     index+=amount)\n {\n }\n return 2;\n}\nvoid Fill(out int amount){amount=1;}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(6, true); var seen = new List<string?>();
        debug.Changed += () => { if (debug.State.Pause is { } pause) { var value = pause.Variables.Single(item => item.Name == "amount"); Assert.Equal(ActionScriptDebugUnavailable.None, value.Unavailable); seen.Add(value.Value?.Preview); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "1", "1" }, seen);
    }
    [Fact]
    public async Task Ref_like_locals_are_not_boxed_at_iterator_points()
    {
        const string source = "int Main()\n{\n Span<int> values=stackalloc int[1];\n for(int index=0;index<2;\n     values[0]++, index++)\n {\n }\n return values[0];\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(5, true); int pauses = 0;
        debug.Changed += () => { if (debug.State.Pause is { } pause) { Assert.Equal(ActionScriptDebugUnavailable.Unboxable, pause.Variables.Single(value => value.Name == "values").Unavailable); pauses++; debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.ReturnValue); Assert.Equal(4, pauses);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task A_direct_iterator_failure_uses_its_original_line_and_column(bool debugging)
    {
        const string source = "public static int Main()\n{\n for(int index=0;index<1;\n     index+=int.Parse(\"bad\"))\n {\n }\n return 0;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); var result = await Run(action, debugging ? debug : null).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); var error = Assert.IsType<ActionScriptException>(result.Failure?.ScriptError); Assert.Equal(4, error.Line); Assert.Equal(6, error.Column);
    }
    [Fact]
    public async Task Stop_before_the_iterator_preserves_the_pre_increment_value_for_finally()
    {
        const string source = "int Main()\n{\n int index=0;\n try\n {\n  for(;index<2;\n      index++)\n  {\n  }\n }\n finally {qk.Log(index.ToString());}\n return index;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(7, true); var running = Run(action, debug);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (debug.State.Pause == null) { if (running.IsCompleted) { var ended = await running; Assert.Fail("Run ended before iterator: " + ended.Failure?.Error); } await Task.Delay(10, timeout.Token); }
            Assert.Equal("0", Value(debug.State.Pause!, "index")); debug.Stop(); var result = await running.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Cancelled); Assert.Equal("0", Assert.Single(result.ScriptLogs).Message);
        }
        finally { debug.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Theory]
    [InlineData("int Main(){int value=0;for(int index=0;index<3;Advance(ref index)) value++;return value;} void Advance(ref int index){index++;}", 3)]
    [InlineData("int Main(){int value=0;for(int index=0;true;index++){if(index==2)return value;value++;}}", 2)]
    [InlineData("int Main(){int value=0;for(int index=0;;index++){if(index==2)return value;value++;}}", 2)]
    [InlineData("int Main(){int value=0;for(int index=0;index<3;index++){for(int inner=0;inner<2;inner++){if(inner==0)continue;value++;}}return value;}", 3)]
    public async Task Iterator_instrumentation_preserves_source_results_and_reachability(string source, int expected)
    {
        var action = Definition(source); var ordinary = await Run(action).WaitAsync(TimeSpan.FromSeconds(8)); using var debug = new ActionScriptDebugSession(action.Id, source); var traced = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(ordinary.Completed, ordinary.Failure?.Error); Assert.True(traced.Completed, traced.Failure?.Error); Assert.Equal(expected, ordinary.ReturnValue); Assert.Equal(expected, traced.ReturnValue); Assert.Empty(ActionScriptCompiler.Get(source).DebugPoints);
    }
}
