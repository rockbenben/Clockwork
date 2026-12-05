using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptProcessKillTests
{
    private sealed class Target(int pid) : IActionScriptProcessKillTarget
    {
        internal int Session = 7, Calls;
        internal string ProcessName = "owned";
        internal bool Protected, Exited;
        internal Exception? InspectFailure, KillFailure;
        internal Action? AfterKill;
        public int Pid => pid;
        public int SessionId => Session;
        public string Name => ProcessName;
        public bool HasExited => Exited;
        public bool IsProtected => InspectFailure == null ? Protected : throw InspectFailure;
        public bool Terminate() { Calls++; if (KillFailure != null) throw KillFailure; AfterKill?.Invoke(); return !Exited; }
    }
    private sealed class Killer(params Target[] targets) : IActionScriptProcessKiller
    {
        internal bool Disposed;
        internal int Session = 7, FindCalls;
        internal int? RequestedPid;
        internal string? RequestedName;
        internal Action? AfterFind;
        public int SessionId => Session;
        public IReadOnlyList<IActionScriptProcessKillTarget> Find(int? pid, string? name) { FindCalls++; RequestedPid = pid; RequestedName = name; AfterFind?.Invoke(); return targets; }
        public void Dispose() => Disposed = true;
    }
    private static ActionFlowResult Run(string body, Killer? killer = null, ActionFlowHost? host = null, bool debug = false)
    {
        string source = "public static int Main()\n{\n return " + body + ";\n}";
        using var session = debug ? new ActionScriptDebugSession("process-kill", source) : null;
        return new ActionRuntime().Run(new() { Id = "process-kill", Name = "process kill", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } },
            (host ?? new() { OpenUrl = _ => { }, CreateScriptProcessKiller = _ => killer! }) with { ScriptDebug = session });
    }
    [Theory]
    [InlineData("qk.Process.Kill(0)")]
    [InlineData("qk.Process.Kill(-1)")]
    [InlineData("qk.Process.Kill((string)null)")]
    [InlineData("qk.Process.Kill(\"\")")]
    [InlineData("qk.Process.Kill(\"bad/name\")")]
    [InlineData("qk.Process.Kill(\"own*\")")]
    [InlineData("qk.Process.Kill(\"bad\\nname\")")]
    public void Invalid_arguments_fail_before_acquiring_a_termination_source(string body)
    {
        int sources = 0; var result = Run(body, host: new() { OpenUrl = _ => { }, CreateScriptProcessKiller = _ => { sources++; return new Killer(); } });
        Assert.Equal("INVALID_ARGUMENT", result.Failure?.ScriptError?.Code); Assert.Equal(0, sources);
    }
    [Theory] [InlineData("qk.Process.Kill(42)", 42, null)] [InlineData("qk.Process.Kill(\" Owned.EXE \")", null, "Owned")] [InlineData("qk.Process.Kill(\"123\")", null, "123")]
    public void Each_overload_keeps_pid_and_whole_name_selection_separate(string body, int? pid, string? name)
    {
        var source = new Killer(); var result = Run(body, source); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(0, result.ReturnValue);
        Assert.Equal(pid, source.RequestedPid); Assert.Equal(name, source.RequestedName); Assert.True(source.Disposed);
    }
    [Fact]
    public void A_protected_member_refuses_the_whole_set_before_any_termination()
    {
        var first = new Target(1); var protectedTarget = new Target(2) { Protected = true }; var source = new Killer(first, protectedTarget);
        var result = Run("qk.Process.Kill(\"owned\")", source); Assert.Equal("INVALID_ARGUMENT", result.Failure?.ScriptError?.Code);
        Assert.Equal(0, first.Calls); Assert.Equal(0, protectedTarget.Calls); Assert.True(source.Disposed);
    }
    [Fact]
    public void Unverifiable_protection_aborts_preflight_without_terminating_the_earlier_candidate()
    {
        var first = new Target(1); var source = new Killer(first, new(2) { InspectFailure = new UnauthorizedAccessException("query denied") });
        var result = Run("qk.Process.Kill(\"owned\")", source); Assert.Equal("PROCESS_FAILED", result.Failure?.ScriptError?.Code); Assert.Equal(0, first.Calls); Assert.True(source.Disposed);
    }
    [Fact]
    public void Pid_selection_refuses_another_session_but_name_selection_excludes_it()
    {
        var other = new Target(42) { Session = 8, Protected = true }; var owned = new Target(43);
        var pid = Run("qk.Process.Kill(42)", new(other)); Assert.Equal("INVALID_ARGUMENT", pid.Failure?.ScriptError?.Code); Assert.Equal(0, other.Calls);
        var named = Run("qk.Process.Kill(\"owned\")", new(other, owned)); Assert.True(named.Completed, named.Failure?.Error); Assert.Equal(1, named.ReturnValue); Assert.Equal(1, owned.Calls); Assert.Equal(0, other.Calls);
    }
    [Fact]
    public void Missing_exited_nonmatching_and_duplicate_candidates_do_not_inflate_the_count()
    {
        var live = new Target(4); var dead = new Target(2) { Exited = true }; var different = new Target(3) { ProcessName = "other", Protected = true };
        var result = Run("qk.Process.Kill(\"OWNED\")", new(dead, different, live, live)); Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(1, result.ReturnValue); Assert.Equal(0, dead.Calls); Assert.Equal(0, different.Calls); Assert.Equal(1, live.Calls);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void A_named_call_attempts_all_eligible_targets_and_reports_failure_only_when_none_succeed(bool succeeds)
    {
        var first = new Target(1) { KillFailure = new UnauthorizedAccessException("first denied") }; var second = new Target(2) { KillFailure = succeeds ? null : new UnauthorizedAccessException("second denied") }; var source = new Killer(first, second);
        var result = Run("qk.Process.Kill(\"owned\")", source); Assert.Equal(1, first.Calls); Assert.Equal(1, second.Calls); Assert.True(source.Disposed);
        if (succeeds) { Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, result.ReturnValue); } else { Assert.Equal("PROCESS_FAILED", result.Failure?.ScriptError?.Code); Assert.Contains("first denied", result.Failure!.Error); }
    }
    [Fact]
    public void A_target_that_exits_before_termination_returns_zero_without_a_failure()
    {
        var target = new Target(1); target.AfterKill = () => target.Exited = true;
        var result = Run("qk.Process.Kill(1)", new(target)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(0, result.ReturnValue);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Stop_after_preflight_or_after_one_effect_never_admits_a_later_effect(bool afterEffect)
    {
        bool stopped = false; var first = new Target(1); var second = new Target(2); var source = new Killer(first, second);
        if (afterEffect) first.AfterKill = () => stopped = true; else source.AfterFind = () => stopped = true;
        var result = Run("qk.Process.Kill(\"owned\")", host: new() { OpenUrl = _ => { }, IsCancelled = () => stopped, CreateScriptProcessKiller = _ => source });
        Assert.True(result.Cancelled); Assert.Equal(afterEffect ? 1 : 0, first.Calls); Assert.Equal(0, second.Calls); Assert.True(source.Disposed);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Errors_keep_the_member_cause_and_original_source_location_in_both_execution_modes(bool debug)
    {
        var source = new Killer(new Target(42) { KillFailure = new UnauthorizedAccessException("owned denial") }); var result = Run("qk.Process.Kill(42)", source, debug: debug); var error = result.Failure!.ScriptError!;
        Assert.Equal("PROCESS_FAILED", error.Code); Assert.Equal("Process.Kill", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(9, error.Column); Assert.True(source.Disposed);
        Assert.IsType<UnauthorizedAccessException>(Assert.IsType<ActionScriptProcessException>(Assert.IsType<ActionApiException>(error.InnerException).InnerException).InnerException);
    }
    [Fact]
    public void Missing_backend_invalid_session_and_pre_stop_are_distinct()
    {
        var missing = Run("qk.Process.Kill(42)", host: new() { OpenUrl = _ => { } }); Assert.Equal("HOST_UNAVAILABLE", missing.Failure?.ScriptError?.Code);
        var source = new Killer { Session = -1 }; var invalid = Run("qk.Process.Kill(42)", source); Assert.Equal("PROCESS_FAILED", invalid.Failure?.ScriptError?.Code); Assert.Equal(0, source.FindCalls); Assert.True(source.Disposed);
        int opened = 0; var stopped = Run("qk.Process.Kill(42)", host: new() { OpenUrl = _ => { }, IsCancelled = () => true, CreateScriptProcessKiller = _ => { opened++; return new Killer(); } }); Assert.True(stopped.Cancelled); Assert.Equal(0, opened);
    }
}
