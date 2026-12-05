using System.Collections.Concurrent;
using Clockwork.Core;
using static Clockwork.Tests.Core.ActionStepGroupTests;

namespace Clockwork.Tests.Core;

public class ActionParallelGroupTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Ready() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Wait(TaskCompletionSource ready) => ready.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
    private static ActionFlowHost Host(Action<string> open, Func<bool>? cancelled = null) => new() {
        OpenUrl = url => open(new Uri(url).AbsolutePath.TrimStart('/')), IsCancelled = cancelled ?? (() => false),
    };
    private static ActionProgramStep Branch(params ActionProgramStep[] steps)
    {
        var branch = Group(false, steps); branch.Outputs.Clear(); return branch;
    }
    internal static ActionProgramStep Parallel(bool ignore = false, params ActionProgramStep[] steps)
    {
        var group = Group(ignore, steps); group.Inputs["useMultiThread"].Value = "true"; return group;
    }
    private static ActionProgramStep Assign(string receiver, string value)
    {
        var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = value; step.Outputs["output"] = receiver; return step;
    }

    [Fact]
    public async Task Direct_children_overlap_but_each_child_body_stays_sequential_and_all_are_joined()
    {
        var left = Ready(); var right = Ready(); var release = Ready(); var calls = new ConcurrentQueue<string>();
        var a1 = Open("a1"); var a2 = Open("a2"); var b1 = Open("b1"); var b2 = Open("b2");
        var first = Branch(a1, a2); var second = ActionModules.Create("sys:if"); second.Inputs["condition"].Value = "true"; second.Then.AddRange([b1, b2]);
        var group = Parallel(false, first, second);
        var running = Task.Run(() => ActionFlowRunner.Run(Body(group, Open("after")), Host(path => {
            calls.Enqueue(path);
            if (path == "a1") { left.SetResult(); Wait(right); Wait(release); }
            if (path == "b1") { right.SetResult(); Wait(left); Wait(release); }
        })));
        try
        {
            await Task.WhenAll(left.Task, right.Task).WaitAsync(Timeout); Assert.False(running.IsCompleted);
        }
        finally { release.TrySetResult(); }
        var result = await running.WaitAsync(Timeout); var order = calls.ToArray();
        Assert.True(result.Completed); Assert.Equal("after", order[^1]); Assert.True(Array.IndexOf(order, "a1") < Array.IndexOf(order, "a2")); Assert.True(Array.IndexOf(order, "b1") < Array.IndexOf(order, "b2"));
        Assert.Equal(new[] { group.Id, first.Id }, result.Events.Single(e => e.StepId == a1.Id).GroupPath);
        Assert.Equal(new[] { group.Id }, result.Events.Single(e => e.StepId == b1.Id).GroupPath);
        Assert.All(result.Events.Where(e => e.GroupPath.Contains(group.Id)), e => { Assert.True(e.Concurrent); Assert.True(e.SuppressDebug); });
        Assert.False(result.Events[^1].Concurrent); Assert.Empty(result.Events[^1].GroupPath); Assert.False(result.Events[^2].SuppressDebug); Assert.True(result.Events[^2].Concurrent);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Failure_still_joins_other_branches_before_applying_the_group_ignore_policy(bool ignore)
    {
        var entered = Ready(); var failed = Ready(); var release = Ready(); var finished = Ready(); int after = 0;
        var group = Parallel(ignore, Open("fail"), Branch(Open("slow"), Open("finished")));
        var running = Task.Run(() => ActionFlowRunner.Run(Body(group, Open("after")), Host(path => {
            if (path == "fail") { Wait(entered); failed.SetResult(); throw new InvalidOperationException("branch failed"); }
            if (path == "slow") { entered.SetResult(); Wait(release); }
            if (path == "finished") finished.SetResult();
            if (path == "after") Interlocked.Increment(ref after);
        })));
        try { await failed.Task.WaitAsync(Timeout); Assert.False(running.IsCompleted); Assert.Equal(0, after); }
        finally { release.TrySetResult(); }
        var result = await running.WaitAsync(Timeout);
        Assert.True(finished.Task.IsCompletedSuccessfully); Assert.Equal(ignore, result.Completed); Assert.Equal(ignore ? 1 : 0, after);
        Assert.Equal(false, result.Variables["ok"]); Assert.Equal("branch failed", result.Variables["error"]);
    }

    [Fact]
    public void Shared_bindings_are_visible_to_other_branches_and_after_the_group_without_reinitializing_defaults()
    {
        var assigned = Ready(); var writer = Branch(Assign("text", "shared"), Open("written")); var readerUrl = Open("unused"); readerUrl.Inputs["url"].Value = "$$https://example.com/{text}";
        var group = Parallel(false, writer, Branch(Open("read"), readerUrl)); var program = Body(Assign("text", "before"), group);
        program.Variables.Add(new() { Name = "text", DefaultValue = "default" }); var calls = new ConcurrentQueue<string>();
        var result = ActionFlowRunner.Run(program, Host(path => { if (path == "written") assigned.SetResult(); if (path == "read") Wait(assigned); calls.Enqueue(path); }));
        Assert.True(result.Completed); Assert.Equal("shared", result.Variables["text"]); Assert.Contains("shared", calls); Assert.DoesNotContain("default", calls); Assert.DoesNotContain("before", calls);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Default_return_is_branch_local_until_the_join_and_ignore_does_not_leak_its_return_state(bool error)
    {
        int sibling = 0, after = 0;
        var group = Parallel(true, Branch(Stop(error), Open("unreachable")), Open("sibling"));
        var result = ActionFlowRunner.Run(Body(group, Open("after")), Host(path => {
            if (path == "unreachable") Assert.Fail("returned branch"); if (path == "sibling") sibling++; if (path == "after") after++;
        }));
        Assert.True(result.Completed); Assert.False(result.Stopped); Assert.False(result.ForceStopped); Assert.Null(result.ReturnValue); Assert.Null(result.Message);
        Assert.Equal(1, sibling); Assert.Equal(1, after); Assert.Equal(!error, result.Variables["ok"]);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Force_return_from_a_nested_subprogram_cancels_a_siblings_later_steps_and_keeps_its_receipt(bool error)
    {
        var started = Ready(); var call = ActionModules.Create("sys:subprogram"); var sub = new ActionSubprogram { Name = "forced", Steps = [Open("wait-start"), Stop(error, force: true)] }; call.SubprogramId = sub.Id;
        var send = ActionModules.Create(ActionSendKeys.Key); send.Inputs["keys"].Value = "a";
        var group = Parallel(true, call, Branch(send, Open("unreachable"))); var body = Body(group, Open("after")); body.Subprograms.Add(sub);
        var result = ActionFlowRunner.Run(body, Host(path => {
            if (path == "wait-start") Wait(started); else Assert.Fail("force return escaped");
        }) with { SendKeys = (_, cancelled) => { started.SetResult(); Assert.True(SpinWait.SpinUntil(cancelled, Timeout)); } });
        Assert.True(result.ForceStopped); Assert.True(result.Stopped); Assert.False(result.Cancelled); Assert.Equal(!error, result.Completed); Assert.Equal("group-return", result.ReturnValue);
        var stop = result.Events.Single(e => e.Module == "sys:stop"); Assert.Equal(sub.Id, stop.SubprogramId); Assert.Equal(new[] { group.Id }, stop.GroupPath);
    }

    [Theory] [InlineData("sys:break")] [InlineData("sys:continue")]
    public void A_parallel_branch_cannot_jump_into_its_parents_loop(string operation)
    {
        var jump = ActionModules.Create(operation); var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Inputs["repeatDelayMs"].Value = "0";
        loop.Then.Add(Parallel(false, jump)); var result = ActionFlowRunner.Run(Body(loop), Host(_ => { }));
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.Contains(result.Events, e => e.StepId == jump.Id && !e.Success && !string.IsNullOrEmpty(e.Error));
    }

    [Fact]
    public void A_loop_owned_by_a_parallel_child_keeps_its_own_jump_semantics()
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "5"; loop.Inputs["repeatDelayMs"].Value = "0";
        loop.Then.AddRange([Open("once"), ActionModules.Create("sys:break"), Open("unreachable")]); int calls = 0;
        var result = ActionFlowRunner.Run(Body(Parallel(false, loop)), Host(path => { Assert.Equal("once", path); calls++; }));
        Assert.True(result.Completed); Assert.Equal(1, calls);
    }

    [Fact]
    public void All_parallel_branches_share_the_step_budget_and_ignore_cannot_bypass_exhaustion()
    {
        ActionProgramStep Forever() { var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1"; loop.Inputs["repeatDelayMs"].Value = "0"; return loop; }
        var budget = new RunBudget(); var result = ActionFlowRunner.Run(Body(Parallel(true, Forever(), Forever()), Open("unreachable")), Host(_ => Assert.Fail("exhausted")), budget);
        Assert.True(budget.Exhausted); Assert.False(result.Completed); Assert.False(result.Cancelled);
    }

    [Fact]
    public void Empty_and_disabled_children_are_not_scheduled()
    {
        var child = Open("unreachable"); child.Enabled = false;
        var result = ActionFlowRunner.Run(Body(Parallel(false, child)), Host(_ => Assert.Fail("disabled child")));
        Assert.True(result.Completed); Assert.True(Assert.Single(result.Events).Concurrent); Assert.Equal(true, result.Variables["ok"]);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Without_ignore_a_default_return_reaches_the_containing_program_after_all_children_finish(bool error)
    {
        int calls = 0;
        var result = ActionFlowRunner.Run(Body(Parallel(false, Stop(error), Open("sibling")), Open("unreachable")), Host(path => { Assert.Equal("sibling", path); calls++; }));
        Assert.Equal(!error, result.Completed); Assert.True(result.Stopped); Assert.False(result.ForceStopped); Assert.Equal("group-return", result.ReturnValue); Assert.Equal("group-message", result.Message); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Runtime_keeps_the_joining_instance_registered_until_canceled_branches_finish_cleanup()
    {
        var entered = Ready(); var canceled = Ready(); var release = Ready(); var runtime = new ActionRuntime();
        var send = ActionModules.Create(ActionSendKeys.Key); send.Inputs["keys"].Value = "a";
        var action = new ActionDefinition { Name = "cancel join", Content = Body(Parallel(true, Branch(send, Open("unreachable"))), Open("after")) };
        int finished = 0; runtime.InstanceFinished += () => Interlocked.Increment(ref finished);
        var running = runtime.RunAsync(action, Host(_ => Assert.Fail("cancellation must escape")) with {
            SendKeys = (_, isCancelled) => { entered.SetResult(); Assert.True(SpinWait.SpinUntil(isCancelled, Timeout)); canceled.SetResult(); Wait(release); },
        });
        try
        {
            await entered.Task.WaitAsync(Timeout); runtime.CancelAll(); await canceled.Task.WaitAsync(Timeout);
            Assert.True(runtime.IsRunning); Assert.Equal(1, runtime.RunningCount(action.Id)); Assert.Equal(0, finished); Assert.False(running.IsCompleted);
        }
        finally { release.TrySetResult(); }
        var result = await running.WaitAsync(Timeout);
        Assert.False(runtime.IsRunning); Assert.Equal(1, finished); Assert.True(result.Cancelled); Assert.False(result.Completed); Assert.Equal("old", result.Variables["error"]);
    }

    [Fact]
    public void Cleanup_failure_after_force_cancellation_is_still_reportable_through_an_ignoring_group()
    {
        var entered = Ready(); var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize();
        var result = ActionFlowRunner.Run(Body(Parallel(true, Branch(Open("wait"), Stop(force: true)), input)), Host(path => { Assert.Equal("wait", path); Wait(entered); }) with {
            CreateKeyInput = canceled => { entered.SetResult(); Assert.True(SpinWait.SpinUntil(canceled, Timeout)); throw new ActionKeyInputCleanupException(new InvalidOperationException("release failed")); },
        });
        Assert.True(result.ForceStopped); Assert.True(result.Stopped); Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.True(result.ShouldReportFailure); Assert.Contains("release failed", (string)result.Variables["error"]);
    }

    private sealed class ConcurrentWindow : IActionWaitWindow
    {
        private int _closed = 1;
        public int Shows, Disposals;
        public bool IsClosed => Volatile.Read(ref _closed) != 0;
        public string SelectedOperation => "";
        public void Show(ActionWaitOptions options) { Interlocked.Increment(ref Shows); Volatile.Write(ref _closed, 0); }
        public void Update(ActionWaitAppearance appearance) { }
        public void Close() => Volatile.Write(ref _closed, 1);
        public void Dispose() { Interlocked.Increment(ref Disposals); Close(); }
    }

    [Fact]
    public void Parallel_show_steps_share_exactly_one_wait_presenter_and_dispose_it_after_the_join()
    {
        var window = new ConcurrentWindow(); int created = 0;
        var group = Parallel(false, Enumerable.Range(0, 12).Select(_ => ActionWaitTests.WindowStep("show")).ToArray());
        var result = ActionFlowRunner.Run(Body(group), Host(_ => { }) with { CreateWaitWindow = (_, _) => { Interlocked.Increment(ref created); return window; } });
        Assert.True(result.Completed); Assert.Equal(1, created); Assert.Equal(12, window.Shows); Assert.Equal(1, window.Disposals); Assert.True(window.IsClosed);
    }

    [Fact]
    public void Parallel_mode_uses_the_normal_binding_pipeline_and_is_fixed_at_group_entry()
    {
        var ready = Ready(); var group = Parallel(false, Branch(Assign("parallel", "$= false"), Open("written")), Branch(Open("reader")));
        group.Inputs["useMultiThread"].Variable = "parallel"; var program = Body(group); program.Variables.Add(new() { Name = "parallel", Type = ActionValueType.Boolean, DefaultValue = "true" });
        var result = ActionFlowRunner.Run(program, Host(path => { if (path == "written") ready.SetResult(); else Wait(ready); }));
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["parallel"]); Assert.True(result.Events[^1].Concurrent);
    }

    [Fact]
    public void Failing_expression_in_a_parallel_subprogram_keeps_the_actual_step_field_and_scope()
    {
        var bad = Open("unused"); bad.Inputs["url"].Value = "$= {n} / 0 + \"\"";
        var sub = new ActionSubprogram { Name = "bad", Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "1" }], Steps = [bad] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var group = Parallel(false, call, Open("sibling")); var body = Body(group); body.Subprograms.Add(sub);
        var result = new ActionRuntime().Run(new() { Name = "parallel expression", Content = body }, Host(_ => { }));
        Assert.False(result.Completed); var receipt = result.Events.First(e => e.StepId == bad.Id); var error = Assert.IsType<ActionExpressionException>(receipt.ExpressionError);
        Assert.Equal(bad.Id, error.StepId); Assert.Equal("url", error.Field); Assert.Equal(sub.Id, error.SubprogramId); Assert.NotNull(error.ActionId); Assert.Equal(new[] { group.Id }, receipt.GroupPath); Assert.True(receipt.Concurrent);
    }

    [Fact]
    public void A_nested_jump_reports_the_jump_step_and_preserves_the_nested_group_path()
    {
        var jump = ActionModules.Create("sys:break"); var nested = Branch(jump); var group = Parallel(false, nested);
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "1"; loop.Inputs["repeatDelayMs"].Value = "0"; loop.Then.Add(group);
        var result = ActionFlowRunner.Run(Body(loop), Host(_ => { }));
        Assert.False(result.Completed); var receipt = Assert.Single(result.Events, e => e.StepId == jump.Id); Assert.False(receipt.Success); Assert.Equal(new[] { group.Id, nested.Id }, receipt.GroupPath);
    }

    [Fact]
    public void Starting_parallel_children_does_not_reapply_variable_defaults()
    {
        var children = Enumerable.Range(0, 12).Select(_ => { var url = Open("unused"); url.Inputs["url"].Value = "$$https://example.com/{text}"; return url; }).ToArray();
        var body = Body(Assign("text", "before"), Parallel(false, children)); body.Variables.Add(new() { Name = "text", DefaultValue = "default" }); int calls = 0;
        var result = ActionFlowRunner.Run(body, Host(path => { Assert.Equal("before", path); Interlocked.Increment(ref calls); }));
        Assert.True(result.Completed); Assert.Equal(12, calls); Assert.Equal("before", result.Variables["text"]);
    }

    [Fact]
    public void Force_stop_reaches_an_action_call_waiting_in_a_sibling_branch()
    {
        var ready = Ready(); var send = ActionModules.Create(ActionSendKeys.Key); send.Inputs["keys"].Value = "a";
        var child = new ActionDefinition { Name = "waiting child", Content = new ActionProgram { Steps = [send, Open("unreachable-child")] } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = "true";
        var root = new ActionDefinition { Name = "root force", Content = Body(Parallel(true, call, Branch(Open("ready"), Stop(force: true))), Open("unreachable-root")) };
        var runtime = new ActionRuntime(); var library = new ActionLibraryDocument { Actions = [root, child] };
        var result = runtime.Run(root, Host(path => { Assert.Equal("ready", path); Wait(ready); }) with {
            SendKeys = (_, canceled) => { ready.SetResult(); Assert.True(SpinWait.SpinUntil(canceled, Timeout)); },
        }, library);
        Assert.True(result.Completed); Assert.True(result.ForceStopped); Assert.False(result.Cancelled); Assert.False(runtime.IsRunning); Assert.Equal(0, runtime.RunningCount(child.Id));
    }

    [Theory] [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void A_callee_cleanup_failure_crosses_the_call_boundary_even_when_cancellation_or_force_return_arrives(bool actionCall, bool force)
    {
        var ready = Ready(); int externalCancel = 0; var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize();
        var child = new ActionDefinition { Name = "cleanup child", Content = new ActionProgram { Steps = [input] } };
        var sub = new ActionSubprogram { Name = "cleanup sub", Steps = [input] }; var call = ActionModules.Create(actionCall ? "sys:runAction" : "sys:subprogram");
        if (actionCall) { call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = "true"; } else call.SubprogramId = sub.Id;
        var group = Parallel(true, force ? [call, Branch(Open("wait"), Stop(force: true))] : [call]);
        var body = Body(group); if (!actionCall) body.Subprograms.Add(sub);
        var root = new ActionDefinition { Name = "cleanup root", Content = body }; var runtime = new ActionRuntime();
        var result = runtime.Run(root, Host(path => { Assert.Equal("wait", path); Wait(ready); }, () => Volatile.Read(ref externalCancel) != 0) with {
            CreateKeyInput = canceled => {
                ready.SetResult(); if (force) Assert.True(SpinWait.SpinUntil(canceled, Timeout)); else Volatile.Write(ref externalCancel, 1);
                throw new ActionKeyInputCleanupException(new InvalidOperationException("callee release failed"));
            },
        }, new() { Actions = [root, child] });
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.Equal(force, result.ForceStopped); Assert.True(result.ShouldReportFailure); Assert.False(runtime.IsRunning);
        Assert.Contains("callee release failed", (string)result.Variables["error"]); var receipt = result.Events.First(e => e.StepId == input.Id); Assert.False(receipt.Success); Assert.Equal(new[] { group.Id }, receipt.GroupPath);
        if (actionCall) Assert.Equal(child.Id, receipt.ActionId); else Assert.Equal(sub.Id, receipt.SubprogramId);
    }
}
