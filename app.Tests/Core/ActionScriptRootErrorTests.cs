using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptRootErrorTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null) => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host());

    [Theory]
    [InlineData("Log", "qk.Log(null);", "INVALID_ARGUMENT")]
    [InlineData("Log", "qk.Log(\"text\",null);", "INVALID_ARGUMENT")]
    [InlineData("Log", "qk.Log(\"text\",\"INFO\");", "INVALID_ARGUMENT")]
    [InlineData("Log", "qk.Log(new string('x',4097));", "LIMIT_EXCEEDED")]
    [InlineData("Wait", "qk.Wait(-1);", "INVALID_ARGUMENT")]
    public void Root_validation_uses_the_documented_unprefixed_operation_name(string member, string body, string code)
    {
        int published = 0, waited = 0;
        var result = Run("void Main(){\n    " + body + "\n}", Host() with { ScriptLog = _ => published++, Wait = _ => { waited++; return true; } });
        var diagnostic = result.Failure!.ScriptError!; var error = Assert.IsType<ActionApiException>(diagnostic.InnerException);
        Assert.Equal(member, error.OperationId); Assert.Equal(code, error.Code.Value); Assert.IsType<ActionScriptException>(error.InnerException);
        Assert.Equal(2, diagnostic.Line); Assert.Equal(5, diagnostic.Column); Assert.Equal(0, published); Assert.Equal(0, waited);
    }

    [Fact]
    public void Log_size_and_level_boundaries_preserve_successful_entries()
    {
        var result = Run("void Main(){qk.Log(new string('x',4096));foreach(var level in new[]{\"debug\",\"info\",\"warn\",\"error\"})qk.Log(\"\",level);}");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(4096, result.ScriptLogs[0].Message.Length);
        Assert.Equal(new[] { "info", "debug", "info", "warn", "error" }, result.ScriptLogs.Select(log => log.Level));
    }

    [Fact]
    public void Catching_log_quota_errors_does_not_remove_entries_reset_the_budget_or_publish_failures()
    {
        int published = 0;
        var result = Run("int Main(){for(int i=0;i<1024;i++)qk.Log(\"entry\");int rejected=0;for(int i=0;i<3;i++){try{qk.Log(\"excess\");}catch(ActionApiException e){if(e.Code!=ActionErrorCode.LimitExceeded||e.OperationId!=\"Log\")throw e;rejected++;}}return rejected;}", Host() with { ScriptLog = _ => published++ });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Equal(1024, result.ScriptLogs.Count); Assert.Equal(1024, published);
    }

    [Fact]
    public void Observer_failures_do_not_replay_or_reject_an_already_recorded_log()
    {
        int published = 0;
        var result = Run("void Main(){qk.Log(\"kept\");}", Host() with { ScriptLog = _ => { published++; throw new IOException("observer failure"); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("kept", Assert.Single(result.ScriptLogs).Message); Assert.Equal(1, published);
    }

    [Fact]
    public void A_wait_host_failure_keeps_the_original_cause_and_is_not_retried()
    {
        var cause = new IOException("wait failure"); int calls = 0;
        var result = Run("void Main(){\n    qk.Wait(30);\n}", Host() with { Wait = _ => { calls++; throw cause; } });
        var diagnostic = result.Failure!.ScriptError!; var error = Assert.IsType<ActionApiException>(diagnostic.InnerException);
        Assert.Equal(ActionErrorCode.HostFailed, error.Code); Assert.Equal("Wait", error.OperationId); Assert.Same(cause, error.InnerException);
        Assert.Equal(2, diagnostic.Line); Assert.Equal(5, diagnostic.Column); Assert.Equal(1, calls);
    }

    [Fact]
    public void Zero_wait_does_not_enter_the_host_and_positive_wait_keeps_bounded_slices()
    {
        var slices = new List<int>(); var result = Run("void Main(){qk.Wait(0);qk.Wait(43);}", Host() with { Wait = ms => { slices.Add(ms); return true; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { 20, 20, 3 }, slices);
    }

    [Theory]
    [InlineData("qk.Log(Message());", "string Message(){return null;}", "Log")]
    [InlineData("qk.Wait(Duration());", "int Duration(){qk.Log(\"argument\");return -1;}", "Wait")]
    public void Helper_argument_checkpoints_do_not_replace_the_root_invocation(string call, string helper, string member)
    {
        var result = Run("void Main(){\n    " + call + "\n}\n" + helper);
        var diagnostic = result.Failure!.ScriptError!; Assert.Equal(member, diagnostic.OperationId); Assert.Equal(2, diagnostic.Line); Assert.Equal(5, diagnostic.Column);
    }

    [Fact]
    public void Root_alias_receiver_named_argument_order_and_null_short_circuit_are_preserved()
    {
        var result = Run("void Main(){\n    ActionScriptApi? none=null;none?.Log(Message());\n    Receiver().Log(level:Level(),message:Message());\n}\nActionScriptApi Receiver(){qk.Log(\"receiver\");return qk;}\nstring Level(){qk.Log(\"level\");return \"bad\";}\nstring Message(){qk.Log(\"message\");return \"text\";}");
        Assert.Equal(new[] { "receiver", "level", "message" }, result.ScriptLogs.Select(log => log.Message));
        var error = result.Failure!.ScriptError!; Assert.Equal("Log", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(5, error.Column);
    }

    [Theory] [InlineData(0)] [InlineData(1)]
    public void Wait_is_denied_in_stopped_finally_even_for_zero_duration(int duration)
    {
        int calls = 0;
        var result = Run("void Main(){try{qk.Wait(1);}finally{qk.Wait(" + duration + ");}}", Host() with { Wait = _ => { calls++; return false; } });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal(1, calls);
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(ActionErrorCode.CapabilityDenied, error.Code); Assert.Equal("Wait", error.OperationId);
    }

    [Fact]
    public void Stopped_finally_log_failure_preserves_cancellation_and_is_not_swallowed_by_a_user_catch()
    {
        var result = Run("void Main(){try{qk.Wait(1);}finally{try{qk.Log(null);}catch(ActionApiException e){if(e.Code!=ActionErrorCode.InvalidArgument||e.OperationId!=\"Log\")throw e;qk.Log(\"cleanup\");}}}", Host() with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Empty(result.ScriptLogs);
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(ActionErrorCode.InvalidArgument, error.Code); Assert.Equal("Log", error.OperationId);
    }

    [Fact]
    public void Cancellation_during_wait_failure_wins_over_an_ordinary_host_error()
    {
        bool stopped = false;
        var result = Run("void Main(){try{qk.Wait(1);}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"cleanup\");}}", Host() with { IsCancelled = () => stopped, Wait = _ => { stopped = true; throw new IOException("late failure"); } });
        Assert.True(result.Cancelled); Assert.Null(result.Failure?.ScriptError); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Whole_action_exit_from_the_wait_host_is_not_wrapped_as_an_api_error()
    {
        var execution = new ActionScriptExecution(new(), Host() with { Wait = _ => throw new ActionScriptExit() });
        Assert.Throws<ActionScriptExit>(() => execution.Api.Wait(1));
    }
}
