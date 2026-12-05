using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptLoopConditionDebugTests
{
    private static ActionDefinition Definition(string source) => new() { Id = "condition-" + Guid.NewGuid().ToString("N"), Name = "condition debug", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
    private static Task<ActionFlowResult> Run(ActionDefinition action, ActionScriptDebugSession? debug = null, ActionFlowHost? host = null)
        => new ActionRuntime().RunAsync(action, (host ?? new() { OpenUrl = _ => { } }) with { ScriptDebug = debug });
    [Theory]
    [InlineData("int Main(){ while(int.TryParse(\"bad\",out var value)) { return value; } return 0; }", 0)]
    [InlineData("int Main(){ object input=4; while(input is int value) { return value; } return 0; }", 4)]
    [InlineData("int Main(){ while(true) { return 4; } }", 4)]
    [InlineData("int Main(){ for(int value=0; true;value++) { return value; } }", 0)]
    [InlineData("int Main(){ do { } while(int.TryParse(\"bad\",out var value)); return 0; }", 0)]
    [InlineData("int Main(){ while(new System.Data.SqlTypes.SqlBoolean(true)) { return 7; } return 0; }", 7)]
    [InlineData("int Main(){ int value; while(int.TryParse(\"bad\",out value)) { return value; } return value; }", 0)]
    [InlineData("int Main(){ int value; do { } while(int.TryParse(\"bad\",out value)); return value; }", 0)]
    [InlineData("int Main(){ for(;;) { return 9; } }", 9)]
    [InlineData("int Main(){ do { return 5; } while(true); }", 5)]
    public async Task Constant_and_typed_conditions_preserve_original_Csharp_reachability(string source, int expected)
    {
        var action = Definition(source); var ordinary = await Run(action).WaitAsync(TimeSpan.FromSeconds(8)); using var debug = new ActionScriptDebugSession(action.Id, source);
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(ordinary.Completed, ordinary.Failure?.Error); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(expected, ordinary.ReturnValue); Assert.Equal(expected, result.ReturnValue);
    }
    [Theory] [InlineData("while")] [InlineData("for")] [InlineData("do")]
    public async Task Explicit_conditions_pause_before_every_test_including_the_final_false_test(string kind)
    {
        string source = kind switch
        {
            "while" => "int Main()\n{\n int value=0;\n while(value<3)\n {\n  value++;\n }\n return value;\n}",
            "for" => "int Main()\n{\n int value=0;\n for(int index=0;index<3;index++)\n {\n  value++;\n }\n return value;\n}",
            _ => "int Main()\n{\n int value=0;\n do\n {\n  value++;\n } while(value<3);\n return value;\n}",
        };
        int line = kind == "do" ? 7 : 4; var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(line, true);
        var values = new List<string?>(); var indices = new List<string?>(); var ids = new List<string>();
        debug.Changed += () =>
        {
            if (debug.State.Pause is not { } pause) return;
            if (!pause.Point.Id.EndsWith(":condition", StringComparison.Ordinal)) { debug.Resume(ActionDebugCommand.Continue); return; }
            ids.Add(pause.Point.Id); values.Add(pause.Variables.Single(value => value.Name == "value").Value?.Preview);
            if (kind == "for") indices.Add(pause.Variables.Single(value => value.Name == "index").Value?.Preview);
            debug.Resume(ActionDebugCommand.Continue);
        };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue);
        Assert.Equal(kind == "do" ? new[] { "1", "2", "3" } : new[] { "0", "1", "2", "3" }, values); Assert.All(ids, id => Assert.EndsWith(":condition", id));
        if (kind == "for") Assert.Equal(new[] { "0", "1", "2", "3" }, indices);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Constant_true_and_absent_for_conditions_pause_on_each_entry_without_duplicate_brace_points(bool absent)
    {
        string source = "int Main()\n{\n int value=0;\n for(int index=0;" + (absent ? "" : "true") + ";index++) {\n  value++;\n  if(value==3) break;\n }\n return value;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(4, true); var indices = new List<string?>();
        debug.Changed += () => { if (debug.State.Pause is { } pause) { if (pause.Point.Id.EndsWith(":condition", StringComparison.Ordinal)) indices.Add(pause.Variables.Single(value => value.Name == "index").Value?.Preview); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Equal(new[] { "0", "1", "2" }, indices);
    }
    [Fact]
    public async Task A_constant_do_condition_runs_after_continue_cleanup_and_is_skipped_by_break()
    {
        const string source = "int Main()\n{\n int count=0, cleaned=0;\n do\n {\n  try\n  {\n   count++;\n   if(count<3) continue;\n   break;\n  }\n  finally { cleaned++; }\n } while(true);\n return cleaned;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(13, true); var counters = new List<string?>(); var cleanups = new List<string?>();
        debug.Changed += () =>
        {
            if (debug.State.Pause is not { } pause) return;
            counters.Add(pause.Variables.Single(value => value.Name == "count").Value?.Preview); cleanups.Add(pause.Variables.Single(value => value.Name == "cleaned").Value?.Preview); debug.Resume(ActionDebugCommand.Continue);
        };
        var result = await Run(action, debug).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue);
        Assert.Equal(new[] { "1", "2" }, counters); Assert.Equal(new[] { "1", "2" }, cleanups);
    }
    [Fact]
    public async Task A_pattern_condition_exposes_its_assigned_value_only_in_the_body()
    {
        const string source = "int Main()\n{\n object input=4;\n while(input is int number)\n {\n  return number;\n }\n return 0;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(4, true); var running = Run(action, debug);
        try
        {
            await Wait(() => debug.State.Pause != null, running); var first = debug.State.Pause!; Assert.DoesNotContain(first.Variables, value => value.Name == "number"); debug.Resume(ActionDebugCommand.Into);
            await Wait(() => debug.State.Pause is { } pause && pause.Id != first.Id, running); var body = debug.State.Pause!; Assert.Equal(6, body.Point.Line); Assert.Equal("4", body.Variables.Single(value => value.Name == "number").Value?.Preview);
            debug.Resume(ActionDebugCommand.Continue); Assert.Equal(4, (await running.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue);
        }
        finally { debug.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Fact]
    public async Task A_condition_pause_precedes_evaluation_and_preserves_exactly_once_effect_order()
    {
        const string source = "int Main()\n{\n int value=0;\n while(Check(value))\n {\n  value++;\n }\n return value;\n}\nbool Check(int value){qk.Log(\"test\");return value<2;}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(4, true); int logs = 0; var counts = new List<int>();
        debug.Changed += () => { if (debug.State.Pause != null) { counts.Add(logs); debug.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(action, debug, new() { OpenUrl = _ => { }, ScriptLog = _ => logs++ }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.ReturnValue); Assert.Equal(new[] { 0, 1, 2 }, counts); Assert.Equal(3, logs);
    }
    [Fact]
    public async Task A_for_initializer_remains_a_separate_stop_before_its_effects()
    {
        const string source = "int Main()\n{\n for(int index=Init();index<1;index++) { }\n return 0;\n}\nint Init(){qk.Log(\"init\");return 0;}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(3, true); int effects = 0; var observations = new List<(string Role, int Effects, string? Index)>();
        debug.Changed += () =>
        {
            if (debug.State.Pause is not { } pause) return;
            observations.Add((pause.Point.Id.Split(':')[1], effects, pause.Variables.FirstOrDefault(value => value.Name == "index")?.Value?.Preview)); debug.Resume(ActionDebugCommand.Continue);
        };
        var result = await Run(action, debug, new() { OpenUrl = _ => { }, ScriptLog = _ => effects++ }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { ("statement", 0, (string?)null), ("condition", 1, "0"), ("iterator", 1, "0"), ("condition", 1, "1") }, observations);
    }
    [Fact]
    public async Task Stop_at_a_condition_prevents_the_condition_effect_and_unwinds_finally()
    {
        const string source = "int Main()\n{\n try\n {\n  while(Check())\n  {\n   return 1;\n  }\n  return 0;\n }\n finally {qk.Log(\"cleanup\");}\n}\nbool Check(){qk.Log(\"condition\");return true;}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(5, true); var running = Run(action, debug);
        try { await Wait(() => debug.State.Pause != null, running); debug.Stop(); var result = await running.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Cancelled); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message); }
        finally { debug.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task A_retested_condition_keeps_original_physical_positions_after_modifier_removal(bool debugging)
    {
        const string source = "public static int Main()\n{\n int value=0;\n while(++value<3 && int.Parse(\"bad\")>0)\n {\n }\n return value;\n}";
        var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); var result = await Run(action, debugging ? debug : null).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); var error = Assert.IsType<ActionScriptException>(result.Failure?.ScriptError); Assert.Equal(4, error.Line); Assert.Equal(2, error.Column);
    }
    [Fact]
    public async Task Typed_property_origins_also_survive_modifier_cleanup_in_both_modes()
    {
        const string source = "public static object Main(){\n    return Receiver().Mouse;\n}\nprivate static Ctx Receiver(){qk.Log(\"receiver\");return qk.Context;}";
        foreach (bool debugging in new[] { false, true })
        {
            var action = Definition(source); using var debug = new ActionScriptDebugSession(action.Id, source); var result = await Run(action, debugging ? debug : null).WaitAsync(TimeSpan.FromSeconds(8));
            var error = Assert.IsType<ActionScriptException>(result.Failure?.ScriptError); Assert.Equal("Ctx.Mouse", error.OperationId); Assert.Equal(2, error.Line); Assert.Equal(12, error.Column); Assert.Equal("receiver", Assert.Single(result.ScriptLogs).Message);
        }
    }
    private static async Task Wait(Func<bool> ready, Task<ActionFlowResult> running)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!ready()) { if (running.IsCompleted) { var result = await running; Assert.Fail("condition run ended before pause: " + result.Failure?.Error); } await Task.Delay(10, timeout.Token); }
    }
}
