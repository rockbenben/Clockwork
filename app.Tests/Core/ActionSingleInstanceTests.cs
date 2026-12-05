using System.Collections.Concurrent;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSingleInstanceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ActionDefinition Action(bool single = true) => new() { Name = "shared", RunOptions = new() { SingleInstance = single },
        Content = new UrlOperation { Url = "https://example.com/target" } };

    [Theory] [InlineData(ActionEntrySource.Panel)] [InlineData(ActionEntrySource.Hotkey)] [InlineData(ActionEntrySource.Startup)]
    [InlineData(ActionEntrySource.Gesture)] [InlineData(ActionEntrySource.CommandLine)] [InlineData(ActionEntrySource.Schedule)] [InlineData(ActionEntrySource.Preview)]
    public async Task Shared_identity_rejects_other_entry_sources_before_preparation_or_side_effects(ActionEntrySource source)
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); int prepared = 0, opened = 0, started = 0, finished = 0;
        runtime.InstanceStarted += () => started++; runtime.InstanceFinished += () => finished++;
        var host = new ActionFlowHost { OpenUrl = _ => Interlocked.Increment(ref opened) };
        var first = runtime.RunAsync(action, host, prepare: _ => { prepared++; return release.Task; });
        try
        {
            var duplicate = await runtime.RunAsync(action, host with { Invocation = new(source, "second") },
                prepare: _ => { prepared++; return Task.CompletedTask; }).WaitAsync(Timeout);
            Assert.False(duplicate.Completed); Assert.False(duplicate.Cancelled); Assert.Equal(action.Id, duplicate.Failure!.ActionId);
            Assert.Equal(source, duplicate.Invocation!.Source); Assert.Contains(action.Name, duplicate.Failure.Error);
            Assert.Equal(1, runtime.RunningCount(action.Id)); Assert.Equal(1, prepared); Assert.Equal(0, opened); Assert.Equal(1, started); Assert.Equal(0, finished);
        }
        finally { release.TrySetResult(); Assert.True((await first.WaitAsync(Timeout)).Completed); }
        Assert.Equal(1, opened); Assert.Equal(1, finished); Assert.False(runtime.IsRunning);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Concurrent_default_or_a_fresh_definition_with_the_same_name_can_still_run(bool fresh)
    {
        var runtime = new ActionRuntime(); var action = Action(single: fresh); var release = Gate(); int opened = 0;
        var host = new ActionFlowHost { OpenUrl = _ => Interlocked.Increment(ref opened) };
        var first = runtime.RunAsync(action, host, prepare: _ => release.Task);
        try
        {
            var second = await runtime.RunAsync(fresh ? ActionDefinitions.Fresh(action) : action, host).WaitAsync(Timeout);
            Assert.True(second.Completed); Assert.Equal(1, opened); Assert.Equal(1, runtime.RunningCount(action.Id));
        }
        finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
        Assert.Equal(2, opened); Assert.False(runtime.IsRunning);
    }
    [Fact]
    public async Task Simultaneous_requests_admit_exactly_one_instance()
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); var called = Gate(); int requests = 0, prepared = 0, opened = 0;
        var tasks = Enumerable.Range(0, 32).Select(_ => Task.Run(() => {
            var task = runtime.RunAsync(action, new() { OpenUrl = _ => Interlocked.Increment(ref opened) },
                prepare: _ => { Interlocked.Increment(ref prepared); return release.Task; });
            if (Interlocked.Increment(ref requests) == 32) called.TrySetResult(); return task;
        })).ToArray();
        try { await called.Task.WaitAsync(Timeout); Assert.Equal(1, prepared); Assert.Equal(1, runtime.RunningCount(action.Id)); }
        finally { release.TrySetResult(); }
        var results = await Task.WhenAll(tasks).WaitAsync(Timeout);
        Assert.Single(results, r => r.Completed); Assert.Equal(31, results.Count(r => r.Failure != null)); Assert.Equal(1, opened); Assert.False(runtime.IsRunning);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Nested_waiting_and_detached_calls_report_rejected_admission_and_preserve_unwritten_outputs(bool wait)
    {
        var runtime = new ActionRuntime(); var target = Action(); var release = Gate(); var opened = new ConcurrentQueue<string>();
        var host = new ActionFlowHost { OpenUrl = opened.Enqueue };
        var first = runtime.RunAsync(target, host, prepare: _ => release.Task);
        try
        {
            var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id; call.Inputs["wait"].Value = wait.ToString();
            call.Inputs["stopIfFail"].Value = "false"; call.Outputs["isSuccess"] = "ok"; if (wait) call.Outputs["output"] = "answer";
            var fallback = ActionModules.Create("sys:openUrl"); fallback.Inputs["url"].Value = "https://example.com/fallback";
            var parent = new ActionDefinition { Name = "caller", Content = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean },
                new() { Name = "answer", DefaultValue = "keep" }], Steps = [call, fallback] } };
            int detached = 0; runtime.DetachedCompleted += (_, _) => detached++;
            var result = await runtime.RunAsync(parent, host, new() { Actions = [target, parent] }).WaitAsync(Timeout);
            Assert.True(result.Completed); Assert.False((bool)result.Variables["ok"]); Assert.Equal("keep", result.Variables["answer"]);
            Assert.Contains(result.Events, e => e.StepId == call.Id && !e.Success && e.Error!.Contains(target.Name));
            Assert.Equal(new[] { "https://example.com/fallback" }, opened.ToArray()); Assert.Equal(0, detached); Assert.Equal(1, runtime.RunningCount(target.Id));
        }
        finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
    }
    [Fact]
    public async Task The_new_invocations_snapshot_controls_admission_after_the_option_is_edited()
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); var host = new ActionFlowHost { OpenUrl = _ => { } };
        var first = runtime.RunAsync(action, host, prepare: _ => release.Task);
        try { action.RunOptions.SingleInstance = false; Assert.True((await runtime.RunAsync(action, host).WaitAsync(Timeout)).Completed); }
        finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
    }
    [Fact]
    public async Task Cancellation_holds_the_slot_until_cleanup_and_failure_does_not_leave_a_slot_behind()
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); var host = new ActionFlowHost { OpenUrl = _ => { } };
        var first = runtime.RunAsync(action, host, prepare: _ => release.Task);
        try
        {
            Assert.Equal(1, runtime.RequestStop(action.Id));
            Assert.False((await runtime.RunAsync(action, host).WaitAsync(Timeout)).Completed); Assert.Equal(1, runtime.RunningCount(action.Id));
        }
        finally { release.TrySetResult(); Assert.True((await first.WaitAsync(Timeout)).Cancelled); }
        Assert.False(runtime.IsRunning);
        Assert.False((await runtime.RunAsync(action, host with { OpenUrl = _ => throw new InvalidOperationException("failed") }).WaitAsync(Timeout)).Completed);
        Assert.True((await runtime.RunAsync(action, host).WaitAsync(Timeout)).Completed); Assert.False(runtime.IsRunning);
    }
    [Fact]
    public async Task A_remaining_wait_any_branch_keeps_the_slot_after_linear_completion()
    {
        var entered = Gate(); var release = Gate(); var runtime = new ActionRuntime();
        var group = ActionWaitAnyTests.Any(false, false, ActionStepGroupTests.Open("slow"), ActionStepGroupTests.Open("winner"));
        var action = new ActionDefinition { Name = "background", RunOptions = new() { SingleInstance = true }, Content = ActionStepGroupTests.Body(group) };
        var host = new ActionFlowHost { OpenUrl = url => {
            if (url.EndsWith("slow")) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); }
            else entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        } };
        var initial = await runtime.RunAsync(action, host).WaitAsync(Timeout);
        try
        {
            Assert.True(initial.Completed); Assert.NotNull(initial.BackgroundCompletion); Assert.Equal(1, runtime.RunningCount(action.Id));
            Assert.False((await runtime.RunAsync(action, host).WaitAsync(Timeout)).Completed);
        }
        finally { release.TrySetResult(); if (initial.BackgroundCompletion != null) await initial.BackgroundCompletion.WaitAsync(Timeout); }
        Assert.False(runtime.IsRunning); Assert.True((await runtime.RunAsync(action, host).WaitAsync(Timeout)).Completed);
    }
    [Fact]
    public async Task A_pre_cancelled_duplicate_is_cancelled_without_running_preparation()
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); var host = new ActionFlowHost { OpenUrl = _ => { } };
        var first = runtime.RunAsync(action, host, prepare: _ => release.Task);
        try
        {
            var result = await runtime.RunAsync(action, host with { IsCancelled = () => true }, prepare: _ => throw new Exception("must not prepare")).WaitAsync(Timeout);
            Assert.True(result.Cancelled); Assert.Null(result.Failure); Assert.Equal(1, runtime.RunningCount(action.Id));
        }
        finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
    }
    [Fact]
    public async Task A_detached_call_to_the_current_single_instance_action_reports_failure_instead_of_recursing()
    {
        var call = ActionModules.Create("sys:runAction"); call.Inputs["type"].Value = "StartCurrentAction";
        call.Inputs["wait"].Value = "false"; call.Inputs["stopIfFail"].Value = "false"; call.Outputs["isSuccess"] = "ok";
        var action = new ActionDefinition { Name = "self", RunOptions = new() { SingleInstance = true },
            Content = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [call] } };
        var runtime = new ActionRuntime(); int started = 0, detached = 0;
        runtime.InstanceStarted += () => started++; runtime.DetachedCompleted += (_, _) => detached++;
        var result = await runtime.RunAsync(action, new() { OpenUrl = _ => { } }).WaitAsync(Timeout);
        Assert.True(result.Completed); Assert.False((bool)result.Variables["ok"]); Assert.Equal(1, started); Assert.Equal(0, detached); Assert.False(runtime.IsRunning);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task A_throwing_cancellation_probe_on_rejection_reports_failure_without_rechecking_it(bool cancellationException)
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); var host = new ActionFlowHost { OpenUrl = _ => { } };
        var first = runtime.RunAsync(action, host, prepare: _ => release.Task); int probes = 0;
        try
        {
            var result = await runtime.RunAsync(action, host with { IsCancelled = () => {
                probes++; if (cancellationException) throw new OperationCanceledException("probe failed"); throw new InvalidOperationException("probe failed");
            } }).WaitAsync(Timeout);
            Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.Contains("probe failed", result.Failure!.Error);
            Assert.Equal(1, probes); Assert.Equal(1, runtime.RunningCount(action.Id));
        }
        finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
    }
}
