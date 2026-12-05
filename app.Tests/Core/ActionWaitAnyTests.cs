using System.Collections.Concurrent;
using Clockwork.Core;
using static Clockwork.Tests.Core.ActionStepGroupTests;

namespace Clockwork.Tests.Core;

public class ActionWaitAnyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Ready() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Wait(TaskCompletionSource source) => source.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
    private static ActionFlowHost Host(Action<string> open) => new() { OpenUrl = url => open(new Uri(url).AbsolutePath.TrimStart('/')) };
    private static ActionProgramStep Branch(params ActionProgramStep[] steps) { var group = Group(false, steps); group.Outputs.Clear(); return group; }
    internal static ActionProgramStep Any(bool ignore, bool cancel, params ActionProgramStep[] steps)
    {
        var group = ActionParallelGroupTests.Parallel(ignore, steps); group.Inputs["waitAny"].Value = "true"; group.Inputs["cancelRemainingOnWaitAny"].Value = cancel.ToString(); return group;
    }
    private static Task<ActionFlowResult> Final(ActionFlowResult result) => result.BackgroundCompletion ?? Task.FromResult(result);
    private static ActionProgramStep Send() { var step = ActionModules.Create(ActionSendKeys.Key); step.Inputs["keys"].Value = "a"; return step; }
    private static ActionProgramStep Assign(string name, string value) { var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = value; step.Outputs["output"] = name; return step; }

    [Fact]
    public async Task Linear_result_returns_before_remaining_work_and_final_result_contains_its_updates_without_mutating_the_first_snapshot()
    {
        var entered = Ready(); var release = Ready(); var calls = new ConcurrentQueue<string>();
        var tail = Open("tail"); var slow = Branch(Open("slow"), Assign("text", "late"), tail); var group = Any(false, false, slow, Open("winner"));
        var body = Body(group, Open("after")); body.Variables.Add(new() { Name = "text", DefaultValue = "initial" });
        var initial = ActionFlowRunner.Run(body, Host(path => { if (path == "slow") { entered.SetResult(); Wait(release); } if (path == "winner") Wait(entered); calls.Enqueue(path); }));
        try
        {
            Assert.True(initial.Completed); Assert.NotNull(initial.BackgroundCompletion); Assert.False(initial.BackgroundCompletion.IsCompleted);
            Assert.Contains("after", calls); Assert.DoesNotContain("tail", calls); Assert.Equal("initial", initial.Variables["text"]); Assert.DoesNotContain(initial.Events, e => e.StepId == tail.Id);
        }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.Null(final.BackgroundCompletion); Assert.Equal("late", final.Variables["text"]); Assert.Equal("initial", initial.Variables["text"]);
        Assert.Equal(new[] { group.Id, slow.Id }, final.Events.Single(e => e.StepId == tail.Id).GroupPath); Assert.Equal(true, final.Variables["ok"]); Assert.Equal("", final.Variables["error"]);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Cancel_remaining_is_cooperative_does_not_wait_for_cleanup_and_never_cancels_the_continuation(bool cancel)
    {
        var entered = Ready(); var release = Ready(); var observed = Ready(); int tail = 0, after = 0;
        var group = Any(false, cancel, Branch(Send(), Open("tail")), Open("winner"));
        var initial = ActionFlowRunner.Run(Body(group, Open("after")), Host(path => { if (path == "winner") Wait(entered); if (path == "tail") tail++; if (path == "after") after++; }) with {
            SendKeys = (_, canceled) => { entered.SetResult(); if (cancel) { Assert.True(SpinWait.SpinUntil(canceled, Timeout)); observed.SetResult(); } Wait(release); },
        });
        try
        {
            Assert.True(initial.Completed); Assert.Equal(1, after); Assert.NotNull(initial.BackgroundCompletion); Assert.False(initial.BackgroundCompletion.IsCompleted);
            if (cancel) await observed.Task.WaitAsync(Timeout);
        }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.False(final.Cancelled); Assert.Equal(cancel ? 0 : 1, tail); Assert.Equal(true, final.Variables["ok"]);
    }

    [Fact]
    public async Task Runtime_keeps_the_instance_and_cancellation_alive_after_linear_completion_until_cleanup_finishes()
    {
        var entered = Ready(); var canceled = Ready(); var release = Ready(); var runtime = new ActionRuntime(); int finished = 0;
        runtime.InstanceFinished += () => Interlocked.Increment(ref finished);
        var action = new ActionDefinition { Name = "background", Content = Body(Any(false, false, Branch(Send(), Open("unreachable")), Open("winner"))) };
        var initial = await runtime.RunAsync(action, Host(path => { Assert.Equal("winner", path); Wait(entered); }) with {
            SendKeys = (_, isCanceled) => { entered.SetResult(); Assert.True(SpinWait.SpinUntil(isCanceled, Timeout)); canceled.SetResult(); Wait(release); },
        }).WaitAsync(Timeout);
        try
        {
            Assert.True(initial.Completed); Assert.True(runtime.IsRunning); Assert.Equal(1, runtime.RunningCount(action.Id)); Assert.Equal(0, finished);
            Assert.Equal(1, runtime.RequestStop(action.Id)); await canceled.Task.WaitAsync(Timeout);
            Assert.False(Final(initial).IsCompleted); Assert.True(runtime.IsRunning);
        }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Cancelled); Assert.False(final.Completed); Assert.False(runtime.IsRunning); Assert.Equal(1, finished); Assert.Equal(0, runtime.RunningCount(action.Id));
    }

    private sealed class Window : IActionWaitWindow
    {
        public int Shows, Disposals;
        public bool IsClosed { get; private set; } = true;
        public string SelectedOperation => "";
        public void Show(ActionWaitOptions options) { Interlocked.Increment(ref Shows); IsClosed = false; }
        public void Update(ActionWaitAppearance appearance) { }
        public void Close() => IsClosed = true;
        public void Dispose() { Interlocked.Increment(ref Disposals); Close(); }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Wait_presenter_can_be_used_before_or_after_linear_return_and_is_disposed_once_at_lifetime_end(bool showBefore)
    {
        var entered = Ready(); var release = Ready(); var window = new Window(); int created = 0;
        var show = ActionWaitTests.WindowStep("show"); var hold = Open("hold"); var slow = Branch(showBefore ? [show, hold] : [hold, show]);
        var initial = ActionFlowRunner.Run(Body(Any(false, false, slow, Open("winner"))), Host(path => { if (path == "hold") { entered.SetResult(); Wait(release); } else Wait(entered); }) with {
            CreateWaitWindow = (_, _) => { Interlocked.Increment(ref created); return window; },
        });
        try { Assert.True(initial.Completed); Assert.Equal(showBefore ? 1 : 0, created); Assert.Equal(0, window.Disposals); Assert.False(Final(initial).IsCompleted); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.Equal(1, created); Assert.Equal(1, window.Shows); Assert.Equal(1, window.Disposals); Assert.True(window.IsClosed);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Late_failure_is_reported_after_linear_success_unless_the_group_ignores_it(bool ignore)
    {
        var entered = Ready(); var release = Ready(); var runtime = new ActionRuntime(); int notices = 0; ActionFlowResult? notification = null;
        runtime.DetachedCompleted += (_, result) => { notification = result; Interlocked.Increment(ref notices); };
        var fail = Open("fail"); var group = Any(ignore, false, fail, Open("winner")); var action = new ActionDefinition { Name = "late failure", Content = Body(group, Open("after")) };
        var initial = await runtime.RunAsync(action, Host(path => { if (path == "fail") { entered.SetResult(); Wait(release); throw new InvalidOperationException("late rejected"); } if (path == "winner") Wait(entered); })).WaitAsync(Timeout);
        try { Assert.True(initial.Completed); Assert.Equal(0, notices); Assert.True(runtime.IsRunning); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.Equal(ignore, final.Completed); Assert.Equal(!ignore, final.ShouldReportFailure); Assert.Equal(ignore ? 0 : 1, notices); Assert.False(runtime.IsRunning);
        Assert.Equal(true, final.Variables["ok"]); Assert.Equal("", final.Variables["error"]);
        Assert.Contains(final.Events, e => e.StepId == fail.Id && !e.Success && e.ActionId == action.Id);
        if (!ignore) { Assert.NotNull(notification); Assert.Equal("late rejected", notification.Failure?.Error); Assert.Equal(new[] { group.Id }, notification.Failure?.GroupPath); }
    }

    [Fact]
    public async Task An_enclosing_ignoring_group_also_owns_its_nested_background_failure_policy()
    {
        var entered = Ready(); var release = Ready(); var inner = Any(false, false, Open("fail"), Open("winner")); inner.Outputs.Clear();
        var outer = Group(true, inner); var initial = ActionFlowRunner.Run(Body(outer), Host(path => { if (path == "fail") { entered.SetResult(); Wait(release); throw new InvalidOperationException("ignored by outer"); } Wait(entered); }));
        release.TrySetResult(); var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.False(final.ShouldReportFailure); Assert.Contains(final.Events, e => e.Error == "ignored by outer" && e.GroupPath.SequenceEqual(new[] { outer.Id, inner.Id }));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Cleanup_failure_after_cancel_remaining_remains_reportable_even_if_errors_are_ignored(bool ignore)
    {
        var entered = Ready(); var release = Ready(); var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize();
        var initial = ActionFlowRunner.Run(Body(Any(ignore, true, input, Open("winner"))), Host(_ => Wait(entered)) with {
            CreateKeyInput = canceled => { entered.SetResult(); Assert.True(SpinWait.SpinUntil(canceled, Timeout)); Wait(release); throw new ActionKeyInputCleanupException(new InvalidOperationException("late release failed")); },
        });
        try { Assert.True(initial.Completed); Assert.False(Final(initial).IsCompleted); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.False(final.Completed); Assert.False(final.Cancelled); Assert.True(final.ShouldReportFailure); Assert.True(final.Failure?.CleanupFailed); Assert.Contains("late release failed", final.Failure?.Error);
    }

    [Fact]
    public async Task Lifetime_also_waits_for_descendants_registered_after_the_outer_WaitAny_returned()
    {
        var outerReady = Ready(); var outerRelease = Ready(); var innerReady = Ready(); var innerRelease = Ready(); var branchReturned = Ready();
        var inner = Any(false, false, Open("inner-slow"), Open("inner-winner")); inner.Outputs.Clear();
        var branch = Branch(Open("outer-slow"), inner, Open("branch-returned")); var outer = Any(false, false, branch, Open("outer-winner"));
        var initial = ActionFlowRunner.Run(Body(outer), Host(path => {
            switch (path) {
                case "outer-slow": outerReady.SetResult(); Wait(outerRelease); break;
                case "outer-winner": Wait(outerReady); break;
                case "inner-slow": innerReady.SetResult(); Wait(innerRelease); break;
                case "inner-winner": Wait(innerReady); break;
                case "branch-returned": branchReturned.SetResult(); break;
            }
        }));
        try { outerRelease.TrySetResult(); await branchReturned.Task.WaitAsync(Timeout); Assert.False(Final(initial).IsCompleted); }
        finally { outerRelease.TrySetResult(); innerRelease.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.Contains(final.Events, e => e.GroupPath.SequenceEqual(new[] { outer.Id, branch.Id, inner.Id }));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task A_late_force_return_cancels_other_remaining_branches_and_preserves_its_return_and_message(bool error)
    {
        var ready = Ready(); var forceRelease = Ready(); var sendReady = Ready(); var canceled = Ready(); var cleanupRelease = Ready();
        var runtime = new ActionRuntime(); int notices = 0; runtime.DetachedCompleted += (_, _) => Interlocked.Increment(ref notices);
        var group = Any(true, false, Branch(Open("force"), Stop(error, force: true)), Branch(Send(), Open("unreachable")), Open("winner"));
        var action = new ActionDefinition { Name = "late force", Content = Body(group) };
        var initial = await runtime.RunAsync(action, Host(path => {
            if (path == "force") { ready.SetResult(); Wait(forceRelease); }
            else if (path == "winner") { Wait(ready); Wait(sendReady); }
            else Assert.Fail("force return must prevent later steps");
        }) with { SendKeys = (_, isCanceled) => { sendReady.SetResult(); Assert.True(SpinWait.SpinUntil(isCanceled, Timeout)); canceled.SetResult(); Wait(cleanupRelease); } }).WaitAsync(Timeout);
        try { Assert.True(initial.Completed); forceRelease.TrySetResult(); await canceled.Task.WaitAsync(Timeout); Assert.True(runtime.IsRunning); Assert.False(Final(initial).IsCompleted); }
        finally { forceRelease.TrySetResult(); cleanupRelease.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.ForceStopped); Assert.True(final.Stopped); Assert.False(final.Cancelled); Assert.Equal(!error, final.Completed); Assert.Equal("group-return", final.ReturnValue); Assert.Equal("group-message", final.Message);
        Assert.Equal(error, final.ShouldReportFailure); Assert.Equal(1, notices); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task A_default_stop_in_the_main_body_cancels_pending_work_without_becoming_a_cancellation_result()
    {
        var ready = Ready(); var release = Ready(); var canceled = Ready();
        var initial = ActionFlowRunner.Run(Body(Any(false, false, Branch(Send(), Open("unreachable")), Open("winner")), Stop()), Host(_ => Wait(ready)) with {
            SendKeys = (_, isCanceled) => { ready.SetResult(); Assert.True(SpinWait.SpinUntil(isCanceled, Timeout)); canceled.SetResult(); Wait(release); },
        });
        try { Assert.True(initial.Stopped); await canceled.Task.WaitAsync(Timeout); Assert.False(Final(initial).IsCompleted); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.True(final.Stopped); Assert.False(final.ForceStopped); Assert.False(final.Cancelled); Assert.Equal("group-return", final.ReturnValue);
    }

    [Fact]
    public async Task A_default_return_from_an_unwaited_branch_does_not_rewrite_the_completed_main_return()
    {
        var ready = Ready(); var release = Ready(); var initial = ActionFlowRunner.Run(Body(Any(false, false, Branch(Open("hold"), Stop()), Open("winner"))), Host(path => {
            if (path == "hold") { ready.SetResult(); Wait(release); } else Wait(ready);
        }));
        release.TrySetResult(); var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.Completed); Assert.False(final.Stopped); Assert.Null(final.ReturnValue); Assert.Null(final.Message);
    }

    [Fact]
    public async Task Late_expression_failure_keeps_its_action_subprogram_step_and_field_location()
    {
        var ready = Ready(); var release = Ready(); var bad = Open("unused"); bad.Inputs["url"].Value = "$= {n} / 0 + \"\"";
        var sub = new ActionSubprogram { Name = "late expression", Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "1" }], Steps = [Open("hold"), bad] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; var group = Any(false, false, call, Open("winner")); var body = Body(group); body.Subprograms.Add(sub);
        var action = new ActionDefinition { Name = "expression root", Content = body }; var runtime = new ActionRuntime();
        var initial = await runtime.RunAsync(action, Host(path => { if (path == "hold") { ready.SetResult(); Wait(release); } else Wait(ready); })).WaitAsync(Timeout);
        release.TrySetResult(); var final = await Final(initial).WaitAsync(Timeout);
        Assert.False(final.Completed); var error = Assert.IsType<ActionExpressionException>(final.Failure?.ExpressionError);
        Assert.Equal(action.Id, error.ActionId); Assert.Equal(sub.Id, error.SubprogramId); Assert.Equal(bad.Id, error.StepId); Assert.Equal("url", error.Field); Assert.Equal(new[] { group.Id }, final.Failure?.GroupPath);
    }

    [Fact]
    public void Empty_WaitAny_groups_complete_immediately_without_a_background_task()
    {
        var result = ActionFlowRunner.Run(Body(Any(false, true)), Host(_ => Assert.Fail("empty")));
        Assert.True(result.Completed); Assert.Null(result.BackgroundCompletion); Assert.Equal(true, result.Variables["ok"]); Assert.Equal("", result.Variables["error"]);
    }

    [Fact]
    public async Task Waiting_for_an_action_uses_its_linear_completion_while_its_background_instance_remains_counted()
    {
        var ready = Ready(); var release = Ready(); var allFinished = Ready(); var runtime = new ActionRuntime(); int finished = 0;
        runtime.InstanceFinished += () => { if (Interlocked.Increment(ref finished) == 2) allFinished.TrySetResult(); };
        var child = new ActionDefinition { Name = "child Any", Content = Body(Any(false, false, Open("hold"), Open("winner")), Open("child-after")) };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = "true";
        var root = new ActionDefinition { Name = "waiting parent", Content = Body(call, Open("parent-after")) }; var calls = new ConcurrentQueue<string>();
        var result = await runtime.RunAsync(root, Host(path => {
            if (path == "hold") { ready.SetResult(); Wait(release); } if (path == "winner") Wait(ready); calls.Enqueue(path);
        }), new() { Actions = [root, child] }).WaitAsync(Timeout);
        try
        {
            Assert.True(result.Completed); Assert.Null(result.BackgroundCompletion); Assert.Contains("child-after", calls); Assert.Contains("parent-after", calls);
            Assert.Equal(0, runtime.RunningCount(root.Id)); Assert.Equal(1, runtime.RunningCount(child.Id)); Assert.True(runtime.IsRunning); Assert.Equal(1, finished);
        }
        finally { release.TrySetResult(); }
        await allFinished.Task.WaitAsync(Timeout); Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Detached_action_notifies_only_after_its_background_lifetime_finishes(bool fail)
    {
        var ready = Ready(); var release = Ready(); var notification = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously); int notices = 0;
        var runtime = new ActionRuntime(); var child = new ActionDefinition { Name = "detached Any", Content = Body(Any(false, false, Open("hold"), Open("winner"))) };
        runtime.DetachedCompleted += (action, result) => { Assert.Equal(child.Id, action.Id); Interlocked.Increment(ref notices); notification.TrySetResult(result); };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = "false";
        var root = new ActionDefinition { Name = "parent", Content = Body(call) };
        var result = await runtime.RunAsync(root, Host(path => {
            if (path == "hold") { ready.SetResult(); Wait(release); if (fail) throw new InvalidOperationException("detached late failure"); }
            else Wait(ready);
        }), new() { Actions = [root, child] }).WaitAsync(Timeout);
        try { await ready.Task.WaitAsync(Timeout); Assert.True(result.Completed); Assert.Equal(0, notices); Assert.False(notification.Task.IsCompleted); Assert.True(runtime.IsRunning); }
        finally { release.TrySetResult(); }
        var final = await notification.Task.WaitAsync(Timeout); Assert.Equal(!fail, final.Completed); Assert.Equal(fail, final.ShouldReportFailure); Assert.Equal(1, notices); Assert.False(runtime.IsRunning); Assert.Null(final.BackgroundCompletion);
    }

    [Fact]
    public async Task WaitAny_flags_use_variables_and_expressions_and_are_fixed_before_children_change_the_sources()
    {
        var ready = Ready(); var release = Ready(); var canceled = Ready();
        var group = Any(false, false, Branch(Assign("any", "$= false"), Assign("cancel", "$= false"), Open("winner")), Branch(Send(), Open("unreachable")));
        group.Inputs["useMultiThread"].Value = "$= true"; group.Inputs["waitAny"].Variable = "any"; group.Inputs["cancelRemainingOnWaitAny"].Value = "$= {cancel}";
        var body = Body(group); body.Variables.AddRange([new() { Name = "any", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "cancel", Type = ActionValueType.Boolean, DefaultValue = "true" }]);
        var initial = ActionFlowRunner.Run(body, Host(path => { Assert.Equal("winner", path); Wait(ready); }) with {
            SendKeys = (_, isCanceled) => { ready.SetResult(); Assert.True(SpinWait.SpinUntil(isCanceled, Timeout)); canceled.SetResult(); Wait(release); },
        });
        try { Assert.True(initial.Completed); await canceled.Task.WaitAsync(Timeout); Assert.False(Final(initial).IsCompleted); Assert.Equal(false, initial.Variables["any"]); Assert.Equal(false, initial.Variables["cancel"]); }
        finally { release.TrySetResult(); }
        Assert.True((await Final(initial).WaitAsync(Timeout)).Completed);
    }

    [Fact]
    public async Task A_late_bound_failure_can_remain_quiet_without_erasing_its_receipt()
    {
        var ready = Ready(); var release = Ready(); var read = ActionModules.Create(ActionClipboardImage.Key); read.Inputs["stopIfFail"].Value = "true"; read.Outputs["isSuccess"] = "imageOk";
        var body = Body(Any(false, false, Branch(Open("hold"), read), Open("winner"))); body.Variables.Add(new() { Name = "imageOk", Type = ActionValueType.Boolean });
        var initial = ActionFlowRunner.Run(body, Host(path => { if (path == "hold") { ready.SetResult(); Wait(release); } else Wait(ready); }) with { ReadClipboardImage = _ => null });
        release.TrySetResult(); var final = await Final(initial).WaitAsync(Timeout);
        Assert.False(final.Completed); Assert.False(final.ShouldReportFailure); Assert.True(final.Failure?.SuppressNotice); Assert.Contains(final.Events, e => e.StepId == read.Id && !e.Success); Assert.Equal(false, final.Variables["imageOk"]);
    }

    [Fact]
    public async Task Presenter_disposal_failure_is_observable_in_the_final_result_and_does_not_leak_the_runtime_instance()
    {
        var ready = Ready(); var release = Ready(); var runtime = new ActionRuntime(); var show = ActionWaitTests.WindowStep("show");
        var action = new ActionDefinition { Name = "dispose failure", Content = Body(Any(false, false, Branch(show, Open("hold")), Open("winner"))) };
        var initial = await runtime.RunAsync(action, Host(path => { if (path == "hold") { ready.SetResult(); Wait(release); } else Wait(ready); }) with {
            CreateWaitWindow = (_, _) => new ThrowingWindow(),
        }).WaitAsync(Timeout);
        release.TrySetResult(); var final = await Final(initial).WaitAsync(Timeout);
        Assert.False(final.Completed); Assert.True(final.ShouldReportFailure); Assert.True(final.Failure?.CleanupFailed); Assert.Equal("dispose rejected", final.Failure?.Error); Assert.False(runtime.IsRunning);
    }
    private sealed class ThrowingWindow : IActionWaitWindow
    {
        public bool IsClosed => false;
        public string SelectedOperation => "";
        public void Show(ActionWaitOptions options) { }
        public void Update(ActionWaitAppearance appearance) { }
        public void Close() { }
        public void Dispose() => throw new InvalidOperationException("dispose rejected");
    }

    [Fact]
    public async Task Background_and_foreground_uses_of_the_same_subprogram_keep_distinct_group_membership()
    {
        var ready = Ready(); var release = Ready(); var leaf = Open("same"); var sub = new ActionSubprogram { Name = "shared definition", Steps = [leaf] };
        ActionProgramStep Call() { var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; return call; }
        var slow = Branch(Open("hold"), Call()); var any = Any(false, false, slow, Open("winner")); var foreground = Group(false, Call()); foreground.Outputs.Clear();
        var body = Body(any, foreground); body.Subprograms.Add(sub);
        var initial = ActionFlowRunner.Run(body, Host(path => { if (path == "hold") { ready.SetResult(); Wait(release); } else if (path == "winner") Wait(ready); }));
        try { Assert.Equal(new[] { foreground.Id }, Assert.Single(initial.Events, e => e.StepId == leaf.Id).GroupPath); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout); var receipts = final.Events.Where(e => e.StepId == leaf.Id).ToArray();
        Assert.Equal(2, receipts.Length); Assert.Equal(new[] { foreground.Id }, receipts[0].GroupPath); Assert.Equal(new[] { any.Id, slow.Id }, receipts[1].GroupPath); Assert.All(receipts, e => Assert.Equal(sub.Id, e.SubprogramId));
    }

    [Fact]
    public async Task A_main_failure_is_not_reported_again_when_remaining_background_work_succeeds()
    {
        var ready = Ready(); var release = Ready(); var runtime = new ActionRuntime(); int notices = 0; runtime.DetachedCompleted += (_, _) => notices++;
        var action = new ActionDefinition { Name = "main failure", Content = Body(Any(false, false, Open("hold"), Open("winner")), Open("main-fail")) };
        var initial = await runtime.RunAsync(action, Host(path => {
            if (path == "hold") { ready.SetResult(); Wait(release); } else if (path == "winner") Wait(ready); else throw new InvalidOperationException("already reported");
        })).WaitAsync(Timeout);
        try { Assert.True(initial.ShouldReportFailure); Assert.Equal("already reported", initial.Failure?.Error); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.ShouldReportFailure); Assert.Equal(initial.Failure, final.Failure); Assert.Equal(0, notices); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Cleanup_failure_after_a_canceled_linear_result_still_delivers_a_late_failure_notice()
    {
        var ready = Ready(); var release = Ready(); var runtime = new ActionRuntime(); int notices = 0; runtime.DetachedCompleted += (_, _) => notices++;
        var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize();
        var action = new ActionDefinition { Name = "cancel cleanup", Content = Body(Any(true, false, input, Open("winner")), Open("cancel")) };
        var initial = await runtime.RunAsync(action, Host(path => { if (path == "winner") Wait(ready); else runtime.RequestStop(action.Id); }) with {
            CreateKeyInput = canceled => { ready.SetResult(); Assert.True(SpinWait.SpinUntil(canceled, Timeout)); Wait(release); throw new ActionKeyInputCleanupException(new InvalidOperationException("late cleanup rejected")); },
        }).WaitAsync(Timeout);
        try { Assert.True(initial.Cancelled); Assert.False(initial.ShouldReportFailure); Assert.False(Final(initial).IsCompleted); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.False(final.Cancelled); Assert.False(final.Completed); Assert.True(final.ShouldReportFailure); Assert.Equal(1, notices); Assert.Contains("late cleanup rejected", final.Failure?.Error); Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Late_budget_exhaustion_cannot_be_ignored_or_changed_into_cancellation(bool ignore)
    {
        var ready = Ready(); var release = Ready(); var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1"; loop.Inputs["repeatDelayMs"].Value = "0";
        var initial = ActionFlowRunner.Run(Body(Any(ignore, false, Branch(Open("hold"), loop), Open("winner"))), Host(path => {
            if (path == "hold") { ready.SetResult(); Wait(release); } else Wait(ready);
        }));
        try { Assert.True(initial.Completed); Assert.False(Final(initial).IsCompleted); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.False(final.Completed); Assert.False(final.Cancelled); Assert.True(final.ShouldReportFailure); Assert.True(final.Failure?.BudgetExhausted); Assert.Equal(loop.Id, final.Failure?.StepId);
    }

    [Fact]
    public async Task A_late_failure_does_not_repeat_the_message_already_returned_by_the_winning_branch()
    {
        var ready = Ready(); var release = Ready(); var runtime = new ActionRuntime(); ActionFlowResult? notice = null; runtime.DetachedCompleted += (_, value) => notice = value;
        var action = new ActionDefinition { Name = "return then failure", Content = Body(Any(false, false, Open("hold"), Stop())) };
        var initial = await runtime.RunAsync(action, Host(_ => { ready.SetResult(); Wait(release); throw new InvalidOperationException("new late failure"); })).WaitAsync(Timeout);
        try { Assert.Equal("group-message", initial.Message); Assert.True(initial.Stopped); await ready.Task.WaitAsync(Timeout); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.Equal("group-message", final.Message); Assert.NotNull(notice); Assert.Null(notice.Message); Assert.True(notice.ShouldReportFailure); Assert.Equal("new late failure", notice.Failure?.Error);
    }

    [Fact]
    public async Task A_late_message_does_not_repeat_an_already_reported_main_failure()
    {
        var ready = Ready(); var release = Ready(); var runtime = new ActionRuntime(); ActionFlowResult? notice = null; runtime.DetachedCompleted += (_, value) => notice = value;
        var group = Any(false, false, Branch(Open("hold"), Stop(force: true)), Open("winner"));
        var action = new ActionDefinition { Name = "failure then message", Content = Body(group, Open("main-fail")) };
        var initial = await runtime.RunAsync(action, Host(path => {
            if (path == "hold") { ready.SetResult(); Wait(release); } else if (path == "winner") Wait(ready); else throw new InvalidOperationException("old main failure");
        })).WaitAsync(Timeout);
        try { Assert.True(initial.ShouldReportFailure); Assert.Null(initial.Message); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout);
        Assert.True(final.ShouldReportFailure); Assert.Equal("old main failure", final.Failure?.Error); Assert.Equal("group-message", final.Message);
        Assert.NotNull(notice); Assert.False(notice.ShouldReportFailure); Assert.Equal("group-message", notice.Message);
    }
}
