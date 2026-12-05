using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptEmbeddedDebugTests
{
    private static ActionDefinition Definition(string source) => new() { Id = "embedded-" + Guid.NewGuid().ToString("N"), Name = "embedded debug", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
    private static Task<ActionFlowResult> Run(ActionDefinition action, ActionScriptDebugSession? debug = null)
        => new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = debug });
    private static int Line(string source, string token)
    { int offset = source.IndexOf(token, StringComparison.Ordinal); Assert.True(offset >= 0); return source[..offset].Count(character => character == '\n') + 1; }
    private static async Task<ActionScriptDebugPause> Pause(ActionScriptDebugSession session, Task<ActionFlowResult> running, Guid? previous = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (session.State.Pause is not { } pause || pause.Id == previous)
        {
            if (running.IsCompleted) { var result = await running; Assert.Fail("Run ended before embedded pause: " + result.Failure?.Error); }
            await Task.Delay(10, deadline.Token);
        }
        return session.State.Pause!;
    }
    [Theory] [InlineData(true, "value += 2;", 3)] [InlineData(false, "value += 4;", 5)]
    public async Task Unbraced_if_and_else_pause_before_the_selected_statement_with_original_offsets(bool choose, string target, int expected)
    {
        string source = "int Main(bool choose = " + (choose ? "true" : "false") + ")\n{\n int value = 1;\n if (choose)\n  value += 2;\n else\n  value += 4;\n return value;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(Line(source, target), true); var running = Run(action, session);
        try
        {
            var pause = await Pause(session, running); Assert.Equal(source.IndexOf(target, StringComparison.Ordinal), pause.Point.Offset);
            Assert.Equal("1", Assert.Single(pause.Variables, variable => variable.Name == "value").Value?.Preview); Assert.Contains(pause.Point.Line, session.BoundBreakpoints);
            Assert.True(session.Resume(ActionDebugCommand.Continue)); var result = await running.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(expected, result.ReturnValue);
        }
        finally { session.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Fact]
    public async Task An_untaken_embedded_branch_can_bind_but_does_not_pause_or_execute()
    {
        const string source = "int Main()\n{\n int value = 1;\n if (value < 0)\n  qk.Log(\"untaken\");\n else\n  value += 2;\n return value;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); int target = Line(source, "qk.Log"); session.SetBreakpoint(target, true);
        var result = await Run(action, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Empty(result.ScriptLogs); Assert.Contains(target, session.BoundBreakpoints);
    }
    [Fact]
    public async Task Else_if_conditions_are_separate_steps_and_pattern_variables_are_assigned_in_the_taken_body()
    {
        const string source = "int Main()\n{\n object input = 7;\n if (input is string text)\n  return text.Length;\n else if (input is int number)\n  return number + 1;\n else\n  return 0;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(6, true); var running = Run(action, session);
        try
        {
            var condition = await Pause(session, running); Assert.Equal(6, condition.Point.Line); Assert.DoesNotContain(condition.Variables, variable => variable.Name == "number");
            session.Resume(ActionDebugCommand.Into); var body = await Pause(session, running, condition.Id); Assert.Equal(7, body.Point.Line);
            var number = Assert.Single(body.Variables, variable => variable.Name == "number"); Assert.Equal(ActionScriptDebugUnavailable.None, number.Unavailable); Assert.Equal("7", number.Value?.Preview);
            session.Resume(ActionDebugCommand.Continue); Assert.Equal(8, (await running.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue);
        }
        finally { session.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Theory]
    [InlineData("for (int item = 1; item <= 2; item++)")]
    [InlineData("foreach (int item in new[] { 1, 2 })")]
    [InlineData("foreach (var (item, ignored) in new[] { (1, 0), (2, 0) })")]
    public async Task An_if_inside_an_unbraced_loop_pauses_once_for_each_executed_leaf_and_sees_the_iteration_variable(string loop)
    {
        string source = "int Main()\n{\n int sum = 0;\n " + loop + "\n  if (item > 0)\n   sum += item;\n return sum;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(6, true); var running = Run(action, session);
        try
        {
            var first = await Pause(session, running); Assert.Equal("1", Assert.Single(first.Variables, variable => variable.Name == "item").Value?.Preview); Assert.Equal("0", Assert.Single(first.Variables, variable => variable.Name == "sum").Value?.Preview);
            session.Resume(ActionDebugCommand.Continue); var second = await Pause(session, running, first.Id); Assert.Equal("2", Assert.Single(second.Variables, variable => variable.Name == "item").Value?.Preview); Assert.Equal("1", Assert.Single(second.Variables, variable => variable.Name == "sum").Value?.Preview);
            session.Resume(ActionDebugCommand.Continue); Assert.Equal(3, (await running.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue);
        }
        finally { session.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Fact]
    public async Task Stopping_before_a_using_body_disposes_the_resource_and_runs_the_existing_finally_cleanup()
    {
        const string source = "int Main()\n{\n var memory = new System.IO.MemoryStream();\n int value = 1;\n try\n {\n  using (memory)\n   value = 2;\n }\n finally { qk.Log(memory.CanRead ? \"open\" : \"closed\"); }\n return value;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(8, true); var running = Run(action, session);
        try
        {
            var pause = await Pause(session, running); Assert.Equal("1", Assert.Single(pause.Variables, variable => variable.Name == "value").Value?.Preview); Assert.Null(Assert.Single(pause.Variables, variable => variable.Name == "memory").Value?.Preview);
            session.Stop(); var result = await running.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Cancelled); Assert.Equal("closed", Assert.Single(result.ScriptLogs).Message);
        }
        finally { session.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Fact]
    public async Task A_using_declaration_variable_is_available_at_its_embedded_body()
    {
        const string source = "int Main()\n{\n using (var memory = new System.IO.MemoryStream())\n  return memory.CanRead ? 1 : 0;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(4, true); var running = Run(action, session);
        try
        {
            var pause = await Pause(session, running); Assert.Equal(ActionScriptDebugUnavailable.None, Assert.Single(pause.Variables, variable => variable.Name == "memory").Unavailable);
            session.Resume(ActionDebugCommand.Continue); Assert.Equal(1, (await running.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue);
        }
        finally { session.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Fact]
    public async Task A_bare_empty_body_is_a_real_point_before_the_following_effect()
    {
        const string source = "void Main()\n{\n if (true)\n  ;\n qk.Log(\"after\");\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(4, true); var running = Run(action, session);
        try { var pause = await Pause(session, running); Assert.Equal(4, pause.Point.Line); session.Resume(ActionDebugCommand.Continue); Assert.Equal("after", Assert.Single((await running.WaitAsync(TimeSpan.FromSeconds(8))).ScriptLogs).Message); }
        finally { session.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task An_embedded_throw_reports_its_original_statement_location(bool debugging)
    {
        const string source = "int Main()\n{\n if (true)\n  throw new InvalidOperationException(\"branch error\");\n return 0;\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); var result = await Run(action, debugging ? session : null).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); var error = Assert.IsType<ActionScriptException>(result.Failure?.ScriptError); Assert.Equal(4, error.Line); Assert.Equal(3, error.Column); Assert.Contains("branch error", error.Message);
    }
    [Fact]
    public async Task Branch_conditions_and_short_circuit_effects_are_evaluated_once_in_the_original_order()
    {
        const string source = "int Main()\n{\n int value = 0;\n if (Choose(false))\n  value = 1;\n else if (Choose(true))\n  value = 2;\n else\n  value = 3;\n return value;\n}\nbool Choose(bool value) { qk.Log(value ? \"yes\" : \"no\"); return value; }";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.Pause(); session.Changed += () => { if (session.State.Pause != null) session.Resume(ActionDebugCommand.Into); };
        var result = await Run(action, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.ReturnValue); Assert.Equal(["no", "yes"], result.ScriptLogs.Select(entry => entry.Message));
    }
    [Fact]
    public async Task Anonymous_function_branches_remain_excluded_from_source_pauses()
    {
        const string source = "int Main()\n{\n Func<int,int> choose = value =>\n {\n  if (value > 0)\n   return value;\n  else\n   return 0;\n };\n return choose(3);\n}";
        var action = Definition(source); using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(6, true);
        var result = await Run(action, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.True(session.State.HasExcludedRegions); Assert.DoesNotContain(6, session.BoundBreakpoints);
    }
    [Theory]
    [InlineData("int Main(){ int value=0; if(true) if(false) value=1; else value=2; return value; }", 2)]
    [InlineData("int Main(){ int value=0; if(false) value=1; else if(true) value=2; else value=3; return value; }", 2)]
    [InlineData("int Main(){ object input=4; if(input is int number) return number; return 0; }", 4)]
    [InlineData("int Main(){ if(false) return 0; else if(int.TryParse(\"4\",out var number)) return number; return number; }", null)]
    [InlineData("int Main(){ if(true) int.TryParse(\"4\",out var number); return number; }", null)]
    [InlineData("int Main(){ int number=0; if(true) int.TryParse(\"4\",out number); return number; }", 4)]
    [InlineData("int Main(){ int sum=0; foreach(var pair in new[]{(1,2),(3,4)}) if(pair.Item1>0) sum+=pair.Item2; return sum; }", 6)]
    [InlineData("int Main(){ int n=0; while(n<3) if(++n==2) continue; else if(n==3) break; return n; }", 3)]
    [InlineData("int Main(){ int n=0; do if(++n==2) break; while(n<5); return n; }", 2)]
    [InlineData("int Main(){ using(var memory=new System.IO.MemoryStream()) if(memory.CanRead) return 1; else return 0; }", 1)]
    [InlineData("int Main(){ int value=0; if(true) { int local=3; value=local; } else { value=4; } return value; }", 3)]
    public async Task Instrumentation_preserves_normal_source_validity_scope_and_control_flow(string source, int? expected)
    {
        if (expected == null)
        {
            var original = Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.Get(source));
            var debugError = Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.Get(source, true)); Assert.Equal(original.Stage, debugError.Stage); Assert.Equal(original.Code, debugError.Code); Assert.Equal(original.Line, debugError.Line); Assert.Equal(original.Column, debugError.Column); return;
        }
        var action = Definition(source); var ordinary = await Run(action).WaitAsync(TimeSpan.FromSeconds(8)); using var session = new ActionScriptDebugSession(action.Id, source);
        var debug = await Run(action, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(ordinary.Completed, ordinary.Failure?.Error); Assert.True(debug.Completed, debug.Failure?.Error); Assert.Equal(expected.Value, ordinary.ReturnValue); Assert.Equal(expected.Value, debug.ReturnValue); Assert.Empty(ActionScriptCompiler.Get(source).DebugPoints);
    }
}
