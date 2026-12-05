using Clockwork.Core;
using static Clockwork.Tests.Core.ActionStepGroupTests;

namespace Clockwork.Tests.Core;

public class ActionTraceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static ActionFlowHost Host(ActionTraceSession trace, Action<string>? open = null) => new() { Trace = trace, OpenUrl = open ?? (_ => { }) };
    private static ActionTraceRecord End(ActionTraceSession trace, string step) => Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.StepEnded && r.Context.StepId == step);

    [Fact]
    public void Inputs_and_unbound_outputs_are_recorded_without_repeating_real_work_or_leaking_default_values()
    {
        var program = ActionModules.SearchSelection(); int reads = 0, opens = 0;
        program.Steps[0].Outputs.Remove("output");
        var result = ActionFlowRunner.Run(program, Host(new(), _ => opens++) with { ReadSelectedText = (_, _) => { reads++; return new(true, "secret selection"); } });
        var records = result.Trace!.Snapshot();
        Assert.True(result.Completed); Assert.Equal(1, reads); Assert.Equal(1, opens); Assert.Equal("", result.Variables["selectedText"]);
        var output = Assert.Single(records, r => r.Context.StepId == program.Steps[0].Id && r.Kind == ActionTraceKind.Output && r.Port == "output");
        Assert.Equal(16, output.Value!.Count); Assert.Null(output.Value.Preview);
        Assert.All(records, r => { Assert.Null(r.Source); Assert.Null(r.Value?.Preview); });
    }

    [Fact]
    public void Explicit_value_capture_is_bounded_and_snapshots_do_not_retain_mutable_containers()
    {
        var trace = new ActionTraceSession(true); var step = Open("secret");
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, Host(trace));
        Assert.True(result.Completed);
        var input = Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.Input && r.Port == "url");
        Assert.Equal("https://example.com/secret", input.Value!.Preview); Assert.Equal(step.Inputs["url"].Value, input.Source);
        var value = ActionTraceSession.Summarize(new string('x', 400), ActionValueType.Text, true); Assert.Equal(241, value.Preview!.Length);
        var list = new List<object> { "secret" }; var summary = ActionTraceSession.Summarize(list, ActionValueType.List, true); list.Clear();
        Assert.Equal(1, summary.Count); Assert.Null(summary.Preview);
        Assert.Null(ActionTraceSession.Summarize(new Hostile(), ActionValueType.Any, true).Preview);
    }
    private sealed class Hostile { public override string ToString() => throw new InvalidOperationException("must never inspect user objects"); }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Expressions_with_side_effects_are_evaluated_only_by_execution_including_dynamic_loop_conditions(bool values)
    {
        var queue = new Queue<string>(["https://example.com/once", "must remain"]); var conditions = new Queue<bool>([false, true]);
        var open = Open("unused"); open.Inputs["url"].Value = "$= ((System.Collections.Generic.Queue<string>){queue}).Dequeue()";
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1"; loop.Inputs["repeatDelayMs"].Value = "0";
        loop.Inputs["stopCondition"].Value = "$= ((System.Collections.Generic.Queue<bool>){conditions}).Dequeue()"; loop.Then.Add(open);
        var program = new ActionProgram { Variables = [new() { Name = "queue", Type = ActionValueType.Any }, new() { Name = "conditions", Type = ActionValueType.Any }], Steps = [loop] };
        var trace = new ActionTraceSession(values); var opened = new List<string>();
        var result = ActionFlowRunner.Run(program, Host(trace, opened.Add) with { InitialVariables = new Dictionary<string, object> { ["queue"] = queue, ["conditions"] = conditions } });
        Assert.True(result.Completed); Assert.Equal("https://example.com/once", Assert.Single(opened)); Assert.Single(queue); Assert.Empty(conditions);
        Assert.Equal(2, trace.Snapshot().Count(r => r.Kind == ActionTraceKind.Input && r.Port == "stopCondition"));
        Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.Input && r.Context.StepId == open.Id && r.Port == "url");
    }

    [Fact]
    public void Subprogram_identity_and_runtime_expression_diagnostics_reach_the_report()
    {
        var leaf = Open("unused"); leaf.Inputs["url"].Value = "$= ((string)null).ToUpper()";
        var sub = new ActionSubprogram { Name = "child", Steps = [leaf] }; var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var trace = new ActionTraceSession(); var result = ActionFlowRunner.Run(new ActionProgram { Subprograms = [sub], Steps = [call] }, Host(trace, _ => Assert.Fail("must not open")));
        Assert.False(result.Completed); var ended = End(trace, leaf.Id); Assert.Equal(sub.Id, ended.Context.SubprogramId); Assert.Equal(End(trace, call.Id).ExecutionId, ended.ParentId);
        Assert.Equal("url", ended.Context.ExpressionError?.Field); Assert.Equal(leaf.Id, ended.Context.ExpressionError?.StepId); Assert.Equal(leaf.Id, End(trace, call.Id).FailureStepId);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Failed_children_preserve_parent_identity_and_the_actual_failure_location(bool stop)
    {
        var leaf = stop ? Stop(true) : Open("failure"); var conditional = ActionModules.Create("sys:if"); conditional.Inputs["condition"].Value = "true"; conditional.Then.Add(leaf);
        var action = new ActionDefinition { Name = "nested", Content = new ActionProgram { Steps = [conditional] } }; var trace = new ActionTraceSession();
        var result = new ActionRuntime().Run(action, Host(trace, _ => throw new InvalidOperationException("leaf error")));
        Assert.False(result.Completed); var parent = End(trace, conditional.Id); Assert.Equal(ActionTraceOutcome.Failed, parent.Outcome); Assert.Equal(leaf.Id, parent.FailureStepId);
        var child = End(trace, leaf.Id); Assert.Equal(parent.ExecutionId, child.ParentId);
        var start = Assert.Single(trace.Snapshot(), r => r.ExecutionId == parent.ExecutionId && r.Kind == ActionTraceKind.StepStarted); Assert.Equal(start.Context.StepId, parent.Context.StepId);
        var actionEnd = Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.ActionEnded); Assert.Equal(action.Id, actionEnd.Context.StepId); Assert.Equal(parent.ParentId, actionEnd.ExecutionId);
    }

    [Fact]
    public void Disabled_unselected_and_post_stop_peers_have_skip_records_without_operational_receipts()
    {
        var disabled = Open("disabled"); disabled.Enabled = false; var alternative = Open("alternative"); var after = Open("after");
        var conditional = ActionModules.Create("sys:if"); conditional.Inputs["condition"].Value = "true"; conditional.Then.Add(Stop()); conditional.Else.Add(alternative);
        var trace = new ActionTraceSession(); var result = ActionFlowRunner.Run(new ActionProgram { Steps = [disabled, conditional, after] }, Host(trace, _ => Assert.Fail("must not execute")));
        Assert.True(result.Completed); Assert.True(result.Stopped);
        foreach (var step in new[] { disabled, alternative, after })
        {
            Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.Skipped && r.Context.StepId == step.Id);
            Assert.DoesNotContain(result.Events, r => r.StepId == step.Id);
        }
        Assert.Equal(ActionTraceOutcome.Stopped, End(trace, conditional.Id).Outcome);
        var skips = trace.Snapshot().Where(r => r.Kind == ActionTraceKind.Skipped).ToArray();
        Assert.Null(skips.Single(r => r.Context.StepId == after.Id).ParentId);
        Assert.Equal(End(trace, conditional.Id).ExecutionId, skips.Single(r => r.Context.StepId == alternative.Id).ParentId);
    }

    [Fact]
    public void Cancellation_skips_remaining_peers_and_does_not_turn_a_completed_leaf_into_failure()
    {
        bool cancelled = false; var first = Open("first"); var after = Open("after"); var trace = new ActionTraceSession();
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [first, after] }, Host(trace, _ => cancelled = true) with { IsCancelled = () => cancelled });
        Assert.True(result.Cancelled); Assert.DoesNotContain(result.Events, r => r.StepId == after.Id);
        Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.Skipped && r.Context.StepId == after.Id && r.Outcome == ActionTraceOutcome.Cancelled);
    }

    [Fact]
    public void Ignored_group_failure_is_distinguishable_from_success()
    {
        var child = Open("fail"); var group = Group(true, child); var trace = new ActionTraceSession();
        var result = ActionFlowRunner.Run(Body(group), Host(trace, _ => throw new InvalidOperationException("handled")));
        Assert.True(result.Completed); Assert.Equal(ActionTraceOutcome.HandledFailure, End(trace, group.Id).Outcome); Assert.Equal(child.Id, End(trace, group.Id).FailureStepId);
    }

    [Theory] [InlineData("sys:break", ActionTraceOutcome.Break)] [InlineData("sys:continue", ActionTraceOutcome.Continue)]
    public void Loop_control_and_each_iteration_have_separate_identity_and_loop_context(string key, ActionTraceOutcome outcome)
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Inputs["repeatDelayMs"].Value = "0";
        var control = ActionModules.Create(key); loop.Then.Add(control); var trace = new ActionTraceSession();
        Assert.True(ActionFlowRunner.Run(new ActionProgram { Steps = [loop] }, Host(trace)).Completed);
        var ends = trace.Snapshot().Where(r => r.Kind == ActionTraceKind.StepEnded && r.Context.StepId == control.Id).ToArray();
        Assert.Equal(key == "sys:break" ? 1 : 2, ends.Length); Assert.Equal(ends.Length, ends.Select(r => r.ExecutionId).Distinct().Count());
        Assert.All(ends, r => { Assert.Equal(outcome, r.Outcome); Assert.Equal(loop.Id, Assert.Single(r.Context.LoopPath).StepId); });
        Assert.Equal(ActionTraceOutcome.Completed, End(trace, loop.Id).Outcome);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Suppressed_and_parallel_bodies_never_capture_values_even_when_explicitly_enabled(bool parallel)
    {
        var child = Open("secret"); var group = Group(false, child); group.Inputs["skipWhenDebugging"].Value = "true"; group.Inputs["useMultiThread"].Value = parallel.ToString(); var trace = new ActionTraceSession(true);
        Assert.True(ActionFlowRunner.Run(Body(group), Host(trace)).Completed);
        Assert.True(End(trace, child.Id).Context.SuppressDebug); Assert.Equal(parallel, End(trace, child.Id).Context.Concurrent);
        Assert.Contains(group.Id, End(trace, child.Id).Context.GroupPath);
        Assert.DoesNotContain(trace.Snapshot(), r => r.Context.StepId == child.Id && r.Kind is ActionTraceKind.Input or ActionTraceKind.Output);
    }

    [Fact]
    public void Recording_clock_and_observer_faults_do_not_change_action_results()
    {
        int calls = 0, goodObserver = 0; var trace = new ActionTraceSession(false, 100, () => throw new InvalidOperationException("diagnostic clock"));
        trace.Recorded += _ => throw new InvalidOperationException("diagnostic observer"); trace.Recorded += _ => goodObserver++;
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Open("ok")] }, Host(trace, _ => calls++));
        Assert.True(result.Completed); Assert.Equal(1, calls); Assert.True(trace.RecordingFaults > 0); Assert.Equal(trace.Snapshot().Length, goodObserver);
    }

    [Fact]
    public void Capacity_sequence_and_duration_are_deterministic_and_recursive_observers_do_not_recurse()
    {
        long clock = 10; var trace = new ActionTraceSession(false, 8, () => clock); int observed = 0;
        trace.Recorded += _ => { observed++; trace.Skip("a", Guid.Empty, new("nested", "sys:openUrl", true, null), ActionTraceOutcome.Skipped); };
        using (var span = trace.Step("a", Guid.Empty, new("step", "sys:openUrl", true, null))) { clock = 37; span.Finish(ActionTraceOutcome.Completed); }
        Assert.Equal(2, observed); Assert.Equal(4, trace.Snapshot().Length); Assert.Equal(27, End(trace, "step").ElapsedMilliseconds);
        for (int i = 0; i < 10; i++) trace.Skip("a", Guid.Empty, new("extra", "sys:openUrl", true, null), ActionTraceOutcome.Skipped);
        Assert.Equal(8, trace.Snapshot().Length); Assert.True(trace.DroppedCount > 0);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => (long)i), trace.Snapshot().Select(r => r.Sequence));
    }

    [Fact]
    public async Task WaitAny_records_linear_return_before_late_failure_and_action_lifetime_end()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = Open("slow"); var group = ActionWaitAnyTests.Any(false, false, slow, Open("winner")); var trace = new ActionTraceSession(true); var runtime = new ActionRuntime();
        var action = new ActionDefinition { Name = "background", Content = Body(group) };
        var initial = await runtime.RunAsync(action, Host(trace, url => {
            if (url.EndsWith("slow", StringComparison.Ordinal)) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); throw new InvalidOperationException("late failure"); }
            entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        })).WaitAsync(Timeout);
        try { Assert.True(runtime.IsRunning); Assert.NotNull(initial.BackgroundCompletion); Assert.Single(trace.Snapshot(), r => r.Kind == ActionTraceKind.ActionLinearEnded); Assert.DoesNotContain(trace.Snapshot(), r => r.Kind == ActionTraceKind.ActionEnded); }
        finally { release.TrySetResult(); }
        var final = await initial.BackgroundCompletion!.WaitAsync(Timeout); Assert.False(final.Completed); Assert.False(runtime.IsRunning);
        var records = trace.Snapshot(); var linear = Assert.Single(records, r => r.Kind == ActionTraceKind.ActionLinearEnded); var ended = Assert.Single(records, r => r.Kind == ActionTraceKind.ActionEnded);
        Assert.True(End(trace, group.Id).Sequence < End(trace, slow.Id).Sequence); Assert.True(linear.Sequence < End(trace, slow.Id).Sequence); Assert.True(End(trace, slow.Id).Sequence < ended.Sequence);
        Assert.Equal("late failure", ended.Context.Error); Assert.Equal(group.Id, records.Single(r => r.ExecutionId == End(trace, slow.Id).ParentId && r.Kind == ActionTraceKind.StepStarted).Context.StepId);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Called_actions_share_the_collector_but_keep_invocation_and_parent_identity(bool wait)
    {
        var child = new ActionDefinition { Name = "child", Content = new ActionProgram { Steps = [Open("child")] } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = wait.ToString();
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [call] } }; var trace = new ActionTraceSession();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var runtime = new ActionRuntime(); runtime.DetachedCompleted += (_, _) => ready.TrySetResult();
        Assert.True((await runtime.RunAsync(parent, Host(trace), new() { Actions = [parent, child] })).Completed);
        if (!wait) await ready.Task.WaitAsync(Timeout);
        var starts = trace.Snapshot().Where(r => r.Kind == ActionTraceKind.ActionStarted).ToArray(); Assert.Equal(2, starts.Length); Assert.NotEqual(starts[0].InvocationId, starts[1].InvocationId);
        var childStart = starts.Single(r => r.ActionId == child.Id); Assert.Equal(End(trace, call.Id).ExecutionId, childStart.ParentId); Assert.Equal(!wait, childStart.Context.Concurrent);
    }
}
