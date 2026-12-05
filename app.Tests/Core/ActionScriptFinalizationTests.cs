using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptFinalizationTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };

    [Fact]
    public void A_failing_completion_callback_is_called_once_and_returns_an_honest_failure()
    {
        var cause = new IOException("completion failure"); int calls = 0; ActionFlowResult? result = null;
        var escaped = Record.Exception(() => result = ActionScriptExecution.Run(new() { Source = "void Main(){}" }, Host(), _ => { calls++; throw cause; }));
        Assert.Equal(1, calls); Assert.Null(escaped); Assert.False(result!.Completed); Assert.Same(cause, result.Failure!.Cause);
    }

    [Fact]
    public void Whole_action_return_is_encoded_after_the_real_branch_lifetime_has_selected_its_value()
    {
        var force = new ActionForceStop(); var lifetime = new ActionBranchLifetime(new(null, () => false, null), force, () => false);
        var host = Host() with { ForceStop = force, Wait = _ => {
            force.Request(false, new Dictionary<string, object> { ["value"] = 7 }, null, new("return", "stop", true, null)); throw new ActionScriptExit();
        } };
        var result = ActionScriptExecution.Run(new() { Source = "void Main(){qk.Wait(1);}" }, host, lifetime.Complete);
        Assert.True(result.Completed); Assert.True(result.ForceStopped); Assert.Equal("{\"value\":7}", result.ReturnValue);
    }

    [Fact]
    public void An_unsupported_forced_return_still_completes_the_lifetime_once_and_reports_return_diagnostics()
    {
        var force = new ActionForceStop(); var lifetime = new ActionBranchLifetime(new(null, () => false, null), force, () => false);
        int completions = 0; ActionFlowResult? result = null;
        var host = Host() with { ForceStop = force, Wait = _ => { force.Request(false, new object(), null, new("return", "stop", true, null)); throw new ActionScriptExit(); } };
        var escaped = Record.Exception(() => result = ActionScriptExecution.Run(new() { Source = "void Main(){qk.Wait(1);}" }, host, value => { completions++; return lifetime.Complete(value); }));
        Assert.Null(escaped); Assert.Equal(1, completions); Assert.False(result!.Completed); Assert.True(result.ForceStopped); Assert.Null(result.ReturnValue);
        Assert.Equal("return", result.Failure!.ScriptError!.OperationId); Assert.Equal("CODEC_UNSUPPORTED", result.Failure.ScriptError.Code);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Initial_clock_host_failure_returns_run_diagnostics_without_registering_an_instance(bool wallClock)
    {
        var cause = new IOException("clock failure"); var runtime = new ActionRuntime(); int starts = 0; runtime.ActiveChanged += () => starts++;
        var host = wallClock ? Host() with { Now = () => throw cause } : Host() with { MonotonicMilliseconds = () => throw cause };
        var result = await runtime.RunAsync(ActionScriptTests.Script("void Main(){qk.Log(\"entered\");}"), host);
        var error = result.Failure!.ScriptError!; Assert.Equal("run", error.OperationId); Assert.Equal("HOST_FAILED", error.Code); Assert.Same(cause, error.InnerException);
        Assert.Empty(result.ScriptLogs); Assert.False(result.Completed); Assert.False(runtime.IsRunning); Assert.Equal(0, starts);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Sync_and_async_preparation_failures_keep_run_cause_and_release_the_instance(bool asynchronous)
    {
        var cause = new IOException("preparation failure"); var runtime = new ActionRuntime(); int changes = 0; runtime.ActiveChanged += () => changes++;
        var result = await runtime.RunAsync(ActionScriptTests.Script("void Main(){qk.Log(\"entered\");}"), Host(), prepare: _ => asynchronous ? Task.FromException(cause) : throw cause);
        var error = result.Failure!.ScriptError!; Assert.Equal("run", error.OperationId); Assert.Equal("HOST_FAILED", error.Code); Assert.Same(cause, error.InnerException);
        Assert.Empty(result.ScriptLogs); Assert.False(runtime.IsRunning); Assert.Equal(2, changes);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Direct_execution_construction_keeps_a_structured_run_error(bool wallClock)
    {
        var cause = new IOException("execution construction failure");
        var host = wallClock ? Host() with { Now = () => throw cause } : Host() with { MonotonicMilliseconds = () => throw cause };
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptExecution.Run(new() { Source = "void Main(){}" }, host, value => value));
        Assert.Equal("run", error.OperationId); Assert.Equal("HOST_FAILED", error.Code); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void Saved_source_host_failure_keeps_run_metadata_without_replaying_the_read()
    {
        var cause = new IOException("source read failure"); int reads = 0;
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptMenus.VerifySource("id", "void Main(){}", Host() with { ReadSavedScriptSource = _ => { reads++; throw cause; } }, "hash"));
        Assert.Equal("run", error.OperationId); Assert.Equal("HOST_FAILED", error.Code); Assert.Same(cause, error.InnerException); Assert.Equal(1, reads);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Preparation_mapping_keeps_declared_code_detail_and_original_member(bool api)
    {
        Exception cause = api ? new ActionApiException("HOST_UNAVAILABLE", "original.member", "declared failure", "detail")
            : new ActionScriptException(ActionScriptStage.Parameters, 2, 3, "INVALID_ARGUMENT", "declared failure") { Detail = "detail", OperationId = "input" };
        var error = ActionScriptExecution.PreparationError(cause);
        Assert.Equal("run", error.OperationId); Assert.Equal(api ? "HOST_UNAVAILABLE" : "INVALID_ARGUMENT", error.Code); Assert.Equal("detail", error.Detail); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public async Task A_faulted_background_completion_becomes_a_failure_without_replaying_completion()
    {
        var cause = new IOException("late completion failure"); var pending = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously); int calls = 0;
        var result = ActionScriptExecution.Run(new() { Source = "int Main()=>7;" }, Host(), value => { calls++; return value with { BackgroundCompletion = pending.Task }; });
        Assert.True(result.Completed); pending.SetException(cause);
        var final = await result.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(final.Completed); Assert.Equal("HOST_FAILED", final.Failure!.ScriptError!.Code); Assert.Same(cause, final.Failure.Cause); Assert.Null(final.BackgroundCompletion); Assert.Equal(1, calls);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Late_whole_action_return_is_encoded_after_the_actual_lifetime_selects_it(bool supported)
    {
        var force = new ActionForceStop(); var lifetime = new ActionBranchLifetime(new(null, () => false, null), force, () => false);
        var pending = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously); lifetime.Register(pending.Task);
        var first = ActionScriptExecution.Run(new() { Source = "string Main()=>\"linear\";" }, Host() with { ForceStop = force }, lifetime.Complete);
        Assert.True(first.Completed); Assert.Equal("linear", first.ReturnValue);
        force.Request(false, supported ? new Dictionary<string, object> { ["value"] = 9 } : new object(), null, new("return", "stop", true, null));
        pending.SetResult(new(true, false, new Dictionary<string, object>(), []));
        var final = await first.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(supported, final.Completed); Assert.True(final.ForceStopped); Assert.Null(final.BackgroundCompletion);
        if (supported) Assert.Equal("{\"value\":9}", final.ReturnValue);
        else { Assert.Null(final.ReturnValue); Assert.Equal("return", final.Failure!.ScriptError!.OperationId); Assert.Equal("CODEC_UNSUPPORTED", final.Failure.ScriptError.Code); }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Real_public_subprogram_whole_returns_encode_lists_and_release_all_instances(bool late)
    {
        var stop = ActionStepGroupTests.Stop(force: true); stop.Inputs["return"].Variable = "data";
        var sub = ActionScriptSubprogramTests.Sub(stop); sub.Variables.Add(new() { Name = "data", Type = ActionValueType.List, DefaultValue = "first\nsecond" });
        if (late)
        {
            var branch = ActionStepGroupTests.Group(false, ActionStepGroupTests.Open("slow"), stop); branch.Outputs.Clear();
            var group = ActionWaitAnyTests.Any(false, false, branch, ActionStepGroupTests.Open("winner")); group.Outputs.Clear(); sub.Steps = [group];
        }
        var caller = ActionScriptTests.Script("string Main(){qk.Actions.CallSubprogram(\"public\");return \"linear\";}"); var runtime = new ActionRuntime();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = await runtime.RunAsync(caller, Host() with { OpenUrl = url => {
            if (url.EndsWith("slow")) { entered.TrySetResult(); release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult(); }
            else entered.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        } }, ActionScriptSubprogramTests.Doc(caller, sub)).WaitAsync(TimeSpan.FromSeconds(15));
        try { if (late) { Assert.True(first.Completed, first.Failure?.Error); Assert.Equal("linear", first.ReturnValue); Assert.True(runtime.IsRunning); } }
        finally { release.TrySetResult(); }
        var final = first.BackgroundCompletion == null ? first : await first.BackgroundCompletion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(final.Completed, final.Failure?.Error); Assert.True(final.ForceStopped); Assert.Equal("[\"first\",\"second\"]", final.ReturnValue); Assert.False(runtime.IsRunning);
    }
}
