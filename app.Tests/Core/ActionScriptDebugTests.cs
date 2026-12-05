using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptDebugTests
{
    private const string Id = "source-debug";
    private static ActionDefinition Script(string source) => new() { Id = Id, Name = "source debug", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
    private static Task<ActionFlowResult> Run(string source, ActionScriptDebugSession session, ActionFlowHost? host = null)
        => new ActionRuntime().RunAsync(Script(source), (host ?? new() { OpenUrl = _ => { } }) with { ScriptDebug = session });
    private static async Task<ActionScriptDebugPause> Paused(ActionScriptDebugSession session, Task<ActionFlowResult> task)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (session.State.Pause == null)
        {
            if (task.IsCompleted) { var result = await task; Assert.Fail("Run ended before pause: " + result.Failure?.Error); }
            await Task.Delay(10, deadline.Token);
        }
        return session.State.Pause!;
    }
    private static async Task Finish(ActionScriptDebugSession session, Task<ActionFlowResult> task)
    { session.Stop(); await task.WaitAsync(TimeSpan.FromSeconds(8)); }
    [Fact]
    public async Task A_breakpoint_pauses_before_the_statement_and_keeps_a_detached_readonly_snapshot()
    {
        const string source = "int Main(int input = 2)\n{\n int value = input;\n value = 9;\n return value;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(4, true); var task = Run(source, session);
        try
        {
            var pause = await Paused(session, task); Assert.Equal(4, pause.Point.Line); Assert.Equal(2, pause.Point.Column); Assert.Equal("Main", Assert.Single(pause.Stack).Method);
            var value = Assert.Single(pause.Variables, item => item.Name == "value"); Assert.Equal("2", value.Value?.Preview); Assert.Equal("System.Int32", value.RuntimeType);
            Assert.Equal("2", Assert.Single(pause.Variables, item => item.Name == "input").Value?.Preview);
            Assert.Throws<NotSupportedException>(() => ((IList<ActionScriptDebugVariable>)pause.Variables).Clear());
            Assert.True(session.Resume(ActionDebugCommand.Continue)); var result = await task.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(9, result.ReturnValue); Assert.Equal("2", value.Value?.Preview); Assert.Equal(ActionDebugStatus.Completed, session.State.Status);
        }
        finally { await Finish(session, task); }
    }
    private const string Calls = "int Main()\n{\n int value = 3;\n int returned = Add(value);\n return returned;\n}\nint Add(int value)\n{\n int result = value + 1;\n return result;\n}";
    [Fact]
    public async Task Into_over_and_out_follow_actual_helper_frames_and_values()
    {
        using var session = new ActionScriptDebugSession(Id, Calls); session.SetBreakpoint(4, true); var task = Run(Calls, session);
        try
        {
            await Paused(session, task); Assert.False(session.Resume(ActionDebugCommand.Out)); Assert.True(session.Resume(ActionDebugCommand.Into)); var helper = await Paused(session, task);
            Assert.Equal(9, helper.Point.Line); Assert.Equal(new[] { "Add", "Main" }, helper.Stack.Select(frame => frame.Method)); Assert.Equal("3", Assert.Single(helper.Variables, item => item.Name == "value").Value?.Preview);
            Assert.True(session.Resume(ActionDebugCommand.Over)); var returned = await Paused(session, task); Assert.Equal(10, returned.Point.Line); Assert.Equal("4", Assert.Single(returned.Variables, item => item.Name == "result").Value?.Preview);
            Assert.True(session.Resume(ActionDebugCommand.Out)); var caller = await Paused(session, task); Assert.Equal(5, caller.Point.Line); Assert.Single(caller.Stack); Assert.Equal("4", Assert.Single(caller.Variables, item => item.Name == "returned").Value?.Preview);
            Assert.True(session.Resume(ActionDebugCommand.Continue)); Assert.Equal(4, (await task.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue);
        }
        finally { await Finish(session, task); }
    }
    [Theory] [InlineData(false, 5)] [InlineData(true, 9)]
    public async Task Step_over_skips_helpers_until_a_real_breakpoint_inside_them(bool helperBreakpoint, int expected)
    {
        using var session = new ActionScriptDebugSession(Id, Calls); session.SetBreakpoint(4, true); if (helperBreakpoint) session.SetBreakpoint(9, true); var task = Run(Calls, session);
        try { await Paused(session, task); session.Resume(ActionDebugCommand.Over); Assert.Equal(expected, (await Paused(session, task)).Point.Line); session.Resume(ActionDebugCommand.Continue); Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(8))).Completed); }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task Run_to_line_rejects_unbound_lines_and_releases_only_the_requested_point()
    {
        using var session = new ActionScriptDebugSession(Id, Calls); session.SetBreakpoint(3, true); var task = Run(Calls, session);
        try
        {
            var original = await Paused(session, task); Assert.False(session.RunToLine(6)); Assert.Equal(original.Id, session.State.Pause?.Id);
            Assert.True(session.RunToLine(5)); Assert.Equal(5, (await Paused(session, task)).Point.Line); session.Resume(ActionDebugCommand.Continue); Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(8))).Completed);
        }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task A_resume_guard_failure_or_exception_keeps_the_same_pause_and_never_releases_code()
    {
        using var session = new ActionScriptDebugSession(Id, Calls); session.SetBreakpoint(4, true); var task = Run(Calls, session);
        try
        {
            var pause = await Paused(session, task); Assert.False(session.Resume(ActionDebugCommand.Continue, () => false)); Assert.Equal(pause.Id, session.State.Pause?.Id);
            Assert.Throws<InvalidOperationException>(() => session.Resume(ActionDebugCommand.Continue, () => throw new InvalidOperationException("restore failed"))); Assert.Equal(pause.Id, session.State.Pause?.Id); Assert.False(task.IsCompleted);
            Assert.True(session.Resume(ActionDebugCommand.Continue, () => true)); Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(8))).Completed);
        }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task Stopping_a_paused_script_runs_bounded_finally_without_new_debug_pauses()
    {
        const string source = "int Main()\n{\n try\n {\n  int value = 1;\n  return value;\n }\n finally { qk.Log(\"cleanup\"); }\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(6, true); var task = Run(source, session);
        try { await Paused(session, task); session.Stop(); var result = await task.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Cancelled); Assert.Contains(result.ScriptLogs, item => item.Message == "cleanup"); Assert.Equal(ActionDebugStatus.Completed, session.State.Status); }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task Existing_deadlines_continue_to_cancel_a_script_while_paused()
    {
        const string source = "int Main()\n{\n return 1;\n}"; long clock = 0;
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(3, true); var action = Script(source); ((ScriptOperation)action.Content).TimeoutSeconds = 1;
        var task = new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = session, MonotonicMilliseconds = () => Interlocked.Read(ref clock) });
        try { await Paused(session, task); Interlocked.Exchange(ref clock, 1000); var result = await task.WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Cancelled); Assert.Equal(ActionDebugStatus.Completed, session.State.Status); }
        finally { await Finish(session, task); }
    }
    [Theory]
    [InlineData("int Main(){int count=0;while(count<3){count++;}return count;}", 3)]
    [InlineData("int Main(){int count=0;for(int i=0;i<3;i++){count+=i;}return count;}", 3)]
    [InlineData("int Main(){int count=0;foreach(int item in new[]{1,2}){count+=item;}return count;}", 3)]
    [InlineData("int Main()=>Add(2);int Add(int value)=>value+1;", 3)]
    [InlineData("int Main(){int value=2;int Local(int input)=>input+1;return Local(value);}", 3)]
    [InlineData("int Main(){int value;Set(out value);return value;}void Set(out int result){result=3;qk.Log(\"set\");}", 3)]
    [InlineData("int Main(){int value=2;Set(ref value);return value;}void Set(ref int result){result++;}", 3)]
    [InlineData("int Main(){Span<int> values=stackalloc int[3];return values.Length;}", 3)]
    public async Task Instrumented_execution_keeps_loop_scope_arrows_local_functions_and_ref_semantics(string source, int expected)
    {
        using var session = new ActionScriptDebugSession(Id, source); session.Pause(); int pauses = 0;
        session.Changed += () => { if (session.State.Status == ActionDebugStatus.Paused) { pauses++; session.Resume(ActionDebugCommand.Into); } };
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(expected, result.ReturnValue); Assert.True(pauses > 0); Assert.Equal(ActionDebugStatus.Completed, session.State.Status);
    }
    [Fact]
    public async Task Lazy_user_sequences_are_not_enumerated_to_build_snapshots()
    {
        const string source = "int Main()\n{\n var lazy = Enumerable.Range(1,3).Select<int,int>(value => throw new Exception(\"enumerated\"));\n return 3;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(4, true); var task = Run(source, session);
        try { var pause = await Paused(session, task); var lazy = Assert.Single(pause.Variables, item => item.Name == "lazy"); Assert.Null(lazy.Value?.Preview); Assert.Null(lazy.Value?.Count); Assert.True(session.State.HasExcludedRegions); session.Resume(ActionDebugCommand.Continue); Assert.Equal(3, (await task.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue); }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task Debug_versions_have_a_separate_cache_and_normal_compilation_has_no_debug_points()
    {
        const string source = "int Main(){int value=2;return value+1;}";
        Assert.Empty(ActionScriptCompiler.Get(source).DebugPoints); using var session = new ActionScriptDebugSession(Id, source);
        Assert.True((await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8))).Completed); Assert.NotEmpty(session.Points); Assert.Empty(ActionScriptCompiler.Get(source).DebugPoints);
    }
    [Fact]
    public async Task Mismatched_source_or_action_sessions_cannot_execute_the_new_code()
    {
        string key = "cw-debug-source-" + Guid.NewGuid().ToString("N"); string source = "int Main(){AppDomain.CurrentDomain.SetData(\"" + key + "\",true);return 1;}";
        try { using var session = new ActionScriptDebugSession("other-id", source); var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.False(result.Completed); Assert.Null(AppDomain.CurrentDomain.GetData(key)); }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
    [Fact]
    public async Task Observer_failures_do_not_escape_into_the_script_or_keep_a_pause_stuck()
    {
        const string source = "int Main(){return 3;}"; using var session = new ActionScriptDebugSession(Id, source); session.Pause();
        session.Changed += () => throw new InvalidOperationException("observer"); session.Changed += () => { if (session.State.Status == ActionDebugStatus.Paused) session.Resume(ActionDebugCommand.Continue); };
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.True(session.ObserverFaults > 0);
    }
    [Fact]
    public async Task Ref_like_values_are_marked_unavailable_without_boxing_or_changing_their_execution()
    {
        const string source = "int Main()\n{\n Span<int> values = stackalloc int[3];\n return values.Length;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(4, true); var task = Run(source, session);
        try { var local = Assert.Single((await Paused(session, task)).Variables, item => item.Name == "values"); Assert.Equal(ActionScriptDebugUnavailable.Unboxable, local.Unavailable); Assert.Null(local.Value); session.Resume(ActionDebugCommand.Continue); Assert.Equal(3, (await task.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue); }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task Snapshot_variable_counts_are_bounded_and_report_omitted_locals()
    {
        string source = "int Main()\n{\n int " + string.Join(",", Enumerable.Range(0, 130).Select(index => "value" + index + "=" + index)) + ";\n return value129;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(4, true); var task = Run(source, session);
        try { var point = await Paused(session, task); Assert.Equal(128, point.Variables.Count); Assert.Equal(2, point.Point.OmittedLocals); session.Resume(ActionDebugCommand.Continue); Assert.Equal(129, (await task.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue); }
        finally { await Finish(session, task); }
    }
    private sealed class HostileValue : System.Collections.IEnumerable
    {
        public int Value => throw new InvalidOperationException("getter");
        public override string ToString() => throw new InvalidOperationException("ToString");
        public System.Collections.IEnumerator GetEnumerator() => throw new InvalidOperationException("enumerator");
    }
    [Fact]
    public async Task Snapshotting_an_opaque_input_does_not_call_user_getters_ToString_or_enumerators()
    {
        const string source = "int Main(object value)\n{\n return 3;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(3, true);
        var task = Run(source, session, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Preview), ReadScriptParameters = (_, _) => new Dictionary<string, object?> { ["value"] = new HostileValue() } });
        try { var value = Assert.Single((await Paused(session, task)).Variables); Assert.Null(value.Value?.Preview); Assert.Null(value.Value?.Count); Assert.Contains("HostileValue", value.RuntimeType); session.Resume(ActionDebugCommand.Continue); Assert.Equal(3, (await task.WaitAsync(TimeSpan.FromSeconds(8))).ReturnValue); }
        finally { await Finish(session, task); }
    }
    [Fact]
    public async Task Unbound_breakpoints_remain_visible_but_do_not_claim_a_nonexecuted_line_was_hit()
    {
        const string source = "int Main()\n{\n return 3;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(2, true);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.SetBreakpoint(0, true)); Assert.Throws<ArgumentOutOfRangeException>(() => session.SetBreakpoint(6, true));
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Contains(2, session.Breakpoints); Assert.DoesNotContain(2, session.BoundBreakpoints);
    }
    [Fact]
    public async Task Compile_failures_complete_the_owned_debug_session_without_executing_source()
    {
        const string source = "int Main(){ return Missing(); }"; using var session = new ActionScriptDebugSession(Id, source);
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.False(result.Completed); Assert.Equal(ActionDebugStatus.Completed, session.State.Status); Assert.NotNull(result.Failure?.ScriptError);
    }
    [Fact]
    public async Task A_debug_session_cannot_be_reused_to_execute_the_same_source_again()
    {
        string key = "cw-debug-once-" + Guid.NewGuid().ToString("N"); string source = "int Main(){AppDomain.CurrentDomain.SetData(\"" + key + "\",1);return 3;}";
        try
        {
            using var session = new ActionScriptDebugSession(Id, source); Assert.True((await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8))).Completed); AppDomain.CurrentDomain.SetData(key, 2);
            var second = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.False(second.Completed); Assert.Equal(2, AppDomain.CurrentDomain.GetData(key)); Assert.Equal(ActionDebugStatus.Completed, session.State.Status);
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
    [Fact]
    public async Task Stopping_before_admission_does_not_run_the_script()
    {
        const string source = "int Main(){throw new Exception(\"must not execute\");}"; using var session = new ActionScriptDebugSession(Id, source); session.Stop();
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Cancelled); Assert.Equal(ActionDebugStatus.Completed, session.State.Status);
    }
    [Fact]
    public async Task Concurrent_helper_execution_does_not_steal_the_serial_pause_gate()
    {
        const string source = "int Main()\n{\n var task = System.Threading.Tasks.Task.Factory.StartNew(() => Work(), CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default);\n task.GetAwaiter().GetResult();\n return 3;\n}\nvoid Work()\n{\n int value = 1;\n value++;\n}";
        using var session = new ActionScriptDebugSession(Id, source); session.SetBreakpoint(10, true); int workerPauses = 0;
        session.Changed += () => { if (session.State.Pause?.Point.Method == "Work") { workerPauses++; session.Resume(ActionDebugCommand.Continue); } };
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(0, workerPauses); Assert.True(session.State.HasExcludedRegions);
    }
    [Fact]
    public async Task Other_script_actions_keep_their_normal_compilation_and_mark_the_excluded_boundary()
    {
        const string source = "int Main(){qk.Actions.Call(\"child\");return 3;}"; var action = Script(source); var child = new ActionDefinition { Id = "child", Name = "child", Content = new ScriptOperation { Source = "int Main(){return 2;}" } };
        using var session = new ActionScriptDebugSession(Id, source); var result = await new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = session }, new() { Actions = [action, child] }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.True(session.State.HasExcludedRegions);
    }
    [Fact]
    public async Task A_source_debug_request_cannot_silently_execute_a_non_script_action()
    {
        using var session = new ActionScriptDebugSession(Id, "int Main(){return 3;}"); bool opened = false;
        var result = await new ActionRuntime().RunAsync(new() { Id = Id, Name = "url", Content = new UrlOperation { Url = "https://example.invalid/never" } }, new() { OpenUrl = _ => opened = true, ScriptDebug = session }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(result.Completed); Assert.False(opened); Assert.Equal("INVALID_ARGUMENT", result.Failure?.ScriptError?.Code);
    }
    [Fact]
    public async Task Reentrant_observers_do_not_recurse_when_updating_breakpoints()
    {
        const string source = "int Main(){return 3;}"; using var session = new ActionScriptDebugSession(Id, source);
        session.Changed += () => session.SetBreakpoint(1, false);
        var result = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(result.Completed, result.Failure?.Error);
    }
    [Fact]
    public async Task The_script_context_identifies_source_debug_execution_without_marking_normal_runs()
    {
        const string source = "bool Main()=>qk.Context.Debugging;"; using var session = new ActionScriptDebugSession(Id, source);
        var debug = await Run(source, session).WaitAsync(TimeSpan.FromSeconds(8)); Assert.True(debug.Completed, debug.Failure?.Error); Assert.Equal(true, debug.ReturnValue);
        var normal = await new ActionRuntime().RunAsync(Script(source), new() { OpenUrl = _ => { } }); Assert.True(normal.Completed); Assert.Equal(false, normal.ReturnValue);
    }
}
