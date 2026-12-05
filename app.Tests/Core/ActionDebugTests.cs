using System.Collections.Concurrent;
using System.Threading.Channels;
using Clockwork.Core;
using static Clockwork.Tests.Core.ActionStepGroupTests;

namespace Clockwork.Tests.Core;

public class ActionDebugTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private sealed class Run : IAsyncDisposable
    {
        internal readonly ActionBreakpointSet Points = new();
        internal readonly ActionDebugSession Session;
        internal readonly ActionRuntime Runtime = new();
        internal readonly Channel<ActionDebugPause> Pauses = Channel.CreateUnbounded<ActionDebugPause>();
        internal readonly ConcurrentQueue<string> Calls = new();
        internal readonly ActionDefinition Action;
        internal readonly Task<ActionFlowResult> Task;
        internal Run(ActionProgram body, ActionFlowHost? host = null, ActionLibraryDocument? document = null)
        {
            var notified = new HashSet<Guid>();
            Session = new(Points); Session.Changed += () => {
                if (Session.State.Pause is { } pause) lock (notified) { if (notified.Add(pause.FrameId)) Pauses.Writer.TryWrite(pause); }
            };
            Session.Changed += () => throw new InvalidOperationException("observer failure must not affect execution");
            Action = new() { Name = "debug", Content = body };
            Task = Runtime.RunAsync(Action, (host ?? new() { OpenUrl = url => Calls.Enqueue(new Uri(url).AbsolutePath.TrimStart('/')) }) with { Debug = Session }, document);
        }
        internal async Task<ActionDebugPause> Pause() => await Pauses.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        internal void Resume(ActionDebugCommand command = ActionDebugCommand.Continue) => Assert.True(Session.Resume(command));
        public async ValueTask DisposeAsync() { Session.Stop(); Runtime.CancelAll(); var value = await Task.WaitAsync(Timeout); if (value.BackgroundCompletion is { } pending) await pending.WaitAsync(Timeout); }
    }
    private static ActionProgramStep If(params ActionProgramStep[] steps)
    { var step = ActionModules.Create("sys:if"); step.Inputs["condition"].Value = "true"; step.Then.AddRange(steps); return step; }

    [Fact]
    public async Task First_serial_step_pauses_before_parameters_and_side_effects_then_F10_skips_its_entire_body()
    {
        var child = Open("child"); var conditional = If(child); var after = Open("after");
        await using var run = new Run(new() { Steps = [conditional, after] });
        Assert.Equal(conditional.Id, (await run.Pause()).Context.StepId); Assert.Empty(run.Calls);
        run.Resume(ActionDebugCommand.Over); Assert.Equal(after.Id, (await run.Pause()).Context.StepId); Assert.Equal(new[] { "child" }, run.Calls);
        run.Resume(); Assert.True((await run.Task.WaitAsync(Timeout)).Completed); Assert.Equal(new[] { "child", "after" }, run.Calls); Assert.Equal(ActionDebugStatus.Completed, run.Session.State.Status);
    }

    [Fact]
    public async Task F11_enters_and_ShiftF11_leaves_the_enclosing_structure()
    {
        var first = Open("first"); var second = Open("second"); var conditional = If(first, second); var after = Open("after");
        await using var run = new Run(new() { Steps = [conditional, after] }); await run.Pause(); run.Resume(ActionDebugCommand.Into);
        Assert.Equal(first.Id, (await run.Pause()).Context.StepId); Assert.Empty(run.Calls); run.Resume(ActionDebugCommand.Out);
        Assert.Equal(after.Id, (await run.Pause()).Context.StepId); Assert.Equal(new[] { "first", "second" }, run.Calls); run.Resume(); Assert.True((await run.Task.WaitAsync(Timeout)).Completed);
    }

    [Fact]
    public async Task Live_explicit_breakpoints_interrupt_F10_and_continue_and_never_change_the_action_definition()
    {
        var leaf = Open("leaf"); var conditional = If(leaf); var after = Open("after"); var body = new ActionProgram { Steps = [conditional, after] };
        var before = System.Text.Json.JsonSerializer.Serialize(body, ConfigStore.JsonOptions);
        await using var run = new Run(body); await run.Pause(); var point = new ActionBreakpoint(run.Action.Id, leaf.Id); run.Points.Set(point, true);
        run.Resume(ActionDebugCommand.Over); Assert.Equal(leaf.Id, (await run.Pause()).Context.StepId); run.Points.Set(point, false);
        run.Points.Set(new(run.Action.Id, after.Id), true); run.Resume(); Assert.Equal(after.Id, (await run.Pause()).Context.StepId); run.Resume();
        Assert.True((await run.Task.WaitAsync(Timeout)).Completed); Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(body, ConfigStore.JsonOptions));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task F11_and_ShiftF11_cross_awaited_action_and_subprogram_frames(bool actionCall)
    {
        var leaf = Open("leaf"); var tail = Open("tail"); var after = Open("after"); var target = new ActionDefinition { Name = "child", Content = new ActionProgram { Steps = [leaf, tail] } };
        var sub = new ActionSubprogram { Name = "child", Steps = [leaf, tail] };
        var call = ActionModules.Create(actionCall ? "sys:runAction" : "sys:subprogram");
        if (actionCall) { call.Inputs["actionId"].Value = target.Id; call.Inputs["wait"].Value = "true"; } else call.SubprogramId = sub.Id;
        await using var run = new Run(new() { Steps = [call, after], Subprograms = actionCall ? [] : [sub] }, document: new() { Actions = [target] });
        var root = await run.Pause(); run.Resume(ActionDebugCommand.Into); var inner = await run.Pause(); Assert.Equal(leaf.Id, inner.Context.StepId);
        Assert.Equal(actionCall ? target.Id : run.Action.Id, inner.ActionId); Assert.Equal(actionCall ? null : sub.Id, inner.Context.SubprogramId);
        Assert.Equal(actionCall, root.InvocationId != inner.InvocationId);
        run.Resume(ActionDebugCommand.Out); Assert.Equal(after.Id, (await run.Pause()).Context.StepId); Assert.Equal(new[] { "leaf", "tail" }, run.Calls);
        run.Resume(); Assert.True((await run.Task.WaitAsync(Timeout)).Completed);
    }

    [Fact]
    public async Task Repeated_step_visits_have_new_frames_and_observe_current_typed_variable_values()
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Inputs["repeatDelayMs"].Value = "0"; loop.Outputs["count"] = "index"; var leaf = Open("body"); loop.Then.Add(leaf);
        await using var run = new Run(new() { Variables = [new() { Name = "index", Type = ActionValueType.Integer, DefaultValue = "-1" }], Steps = [loop] });
        await run.Pause(); run.Points.Set(new(run.Action.Id, leaf.Id), true); run.Resume(); var first = await run.Pause();
        Assert.Equal("0", first.Variables.Single(v => v.Name == "index").Value.Preview); run.Resume(); var second = await run.Pause();
        Assert.Equal("1", second.Variables.Single(v => v.Name == "index").Value.Preview); Assert.NotEqual(first.FrameId, second.FrameId);
        Assert.Equal("0", first.Variables.Single(v => v.Name == "index").Value.Preview); run.Resume(); Assert.True((await run.Task.WaitAsync(Timeout)).Completed);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Parallel_and_suppressed_regions_run_without_pausing_and_report_the_downgrade(bool parallel)
    {
        var leaf = Open("body"); var group = Group(false, leaf); group.Inputs["useMultiThread"].Value = parallel.ToString(); group.Inputs["skipWhenDebugging"].Value = (!parallel).ToString(); var after = Open("after");
        await using var run = new Run(Body(group, after)); await run.Pause(); run.Points.Set(new(run.Action.Id, leaf.Id), true); run.Resume(ActionDebugCommand.Into);
        Assert.Equal(after.Id, (await run.Pause()).Context.StepId); Assert.True(run.Session.State.HasExcludedRegions); Assert.Equal(new[] { "body" }, run.Calls);
        run.Resume(); Assert.True((await run.Task.WaitAsync(Timeout)).Completed);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Global_or_debug_stop_releases_a_paused_gate_without_executing_the_step(bool global)
    {
        var leaf = Open("must-not-run"); await using var run = new Run(new() { Steps = [leaf] }); await run.Pause();
        if (global) run.Runtime.CancelAll(); else run.Session.Stop();
        var result = await run.Task.WaitAsync(Timeout); Assert.True(result.Cancelled); Assert.Empty(run.Calls); Assert.Equal(ActionDebugStatus.Completed, run.Session.State.Status);
        Assert.Single(result.Trace!.Snapshot(), r => r.Kind == ActionTraceKind.Skipped && r.Context.StepId == leaf.Id);
    }

    [Fact]
    public async Task Pause_requests_wait_for_the_next_safe_step_and_Out_at_root_runs_to_completion()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Open("first"); var next = Open("next");
        await using var run = new Run(new() { Steps = [first, next] }, new() { OpenUrl = url => { if (url.EndsWith("first", StringComparison.Ordinal)) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); } } });
        await run.Pause(); run.Resume(); await entered.Task.WaitAsync(Timeout);
        try { run.Session.Pause(); Assert.Equal(ActionDebugStatus.Running, run.Session.State.Status); } finally { release.TrySetResult(); }
        Assert.Equal(next.Id, (await run.Pause()).Context.StepId); run.Resume(ActionDebugCommand.Out); Assert.True((await run.Task.WaitAsync(Timeout)).Completed);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Stop_during_WaitAny_pause_keeps_the_instance_until_outstanding_cleanup_finishes(bool global)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var group = ActionWaitAnyTests.Any(false, false, Open("hold"), Open("winner")); var after = Open("after");
        await using var run = new Run(Body(group, after), new() { OpenUrl = url => {
            if (url.EndsWith("hold", StringComparison.Ordinal)) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); }
            else entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        } });
        try {
            await run.Pause(); run.Resume(ActionDebugCommand.Into); Assert.Equal(after.Id, (await run.Pause()).Context.StepId);
            Assert.True(run.Session.State.HasExcludedRegions); if (global) run.Runtime.CancelAll(); else run.Session.Stop(); var initial = await run.Task.WaitAsync(Timeout);
            Assert.True(initial.Cancelled); Assert.NotNull(initial.BackgroundCompletion); Assert.True(run.Runtime.IsRunning); Assert.Equal(ActionDebugStatus.Stopping, run.Session.State.Status);
        } finally { release.TrySetResult(); }
        var value = await run.Task; await value.BackgroundCompletion!.WaitAsync(Timeout); Assert.False(run.Runtime.IsRunning); Assert.Equal(ActionDebugStatus.Completed, run.Session.State.Status);
    }

    [Fact]
    public async Task Stopping_only_a_paused_callee_does_not_leave_a_ghost_pause_on_the_running_caller()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaf = Open("unreachable"); var target = new ActionDefinition { Name = "child", Content = new ActionProgram { Steps = [leaf] } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id; call.Inputs["wait"].Value = "true"; call.Inputs["stopIfFail"].Value = "false";
        await using var run = new Run(new() { Steps = [call, Open("after")] }, new() { OpenUrl = url => {
            Assert.EndsWith("after", url, StringComparison.Ordinal); entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        } }, new() { Actions = [target] });
        try {
            await run.Pause(); run.Points.Set(new(target.Id, leaf.Id), true); run.Resume(); Assert.Equal(leaf.Id, (await run.Pause()).Context.StepId);
            Assert.Equal(1, run.Runtime.RequestStop(target.Id)); await entered.Task.WaitAsync(Timeout);
            Assert.Null(run.Session.State.Pause); Assert.Equal(ActionDebugStatus.Running, run.Session.State.Status); Assert.False(run.Session.IsStopped);
        } finally { release.TrySetResult(); }
        Assert.True((await run.Task.WaitAsync(Timeout)).Completed);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Detached_action_breakpoints_do_not_take_the_serial_pause_gate_and_root_completion_preserves_independence(bool stopParent)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int childTail = 0;
        var leaf = Open("child"); var target = new ActionDefinition { Name = "detached", Content = new ActionProgram { Steps = [leaf, Open("tail")] } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id; call.Inputs["wait"].Value = "false"; var after = Open("after");
        await using var run = new Run(new() { Steps = [call, after] }, new() { OpenUrl = url => { if (url.EndsWith("child", StringComparison.Ordinal)) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); } else if (url.EndsWith("tail", StringComparison.Ordinal)) Interlocked.Increment(ref childTail); } }, new() { Actions = [target] });
        try {
            await run.Pause(); run.Points.Set(new(target.Id, leaf.Id), true); run.Resume(ActionDebugCommand.Into);
            Assert.Equal(after.Id, (await run.Pause()).Context.StepId); await entered.Task.WaitAsync(Timeout); Assert.True(run.Session.State.HasExcludedRegions);
            if (stopParent) run.Session.Stop(); else run.Resume();
            var result = await run.Task.WaitAsync(Timeout); Assert.Equal(!stopParent, result.Completed); Assert.Equal(stopParent, result.Cancelled);
            Assert.Equal(1, run.Runtime.RunningCount(target.Id)); Assert.Equal(stopParent, run.Session.IsStopped);
        } finally { release.TrySetResult(); }
        Assert.True(SpinWait.SpinUntil(() => run.Runtime.RunningCount(target.Id) == 0, Timeout));
        Assert.Equal(1, childTail);
    }

    [Fact]
    public async Task Direct_flow_execution_uses_the_same_gate_and_completes_the_debug_controller()
    {
        var debug = new ActionDebugSession(); var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int calls = 0;
        debug.Changed += () => { if (debug.State.Pause != null) ready.TrySetResult(); };
        var task = Task.Run(() => ActionFlowRunner.Run(new ActionProgram { Steps = [Open("direct")] }, new() { Debug = debug, OpenUrl = _ => calls++ }));
        try { await ready.Task.WaitAsync(Timeout); Assert.Equal(0, calls); Assert.True(debug.Resume(ActionDebugCommand.Continue)); var result = await task.WaitAsync(Timeout); Assert.True(result.Completed); Assert.Equal(1, calls); Assert.Equal(ActionDebugStatus.Completed, debug.State.Status); }
        finally { debug.Stop(); await task.WaitAsync(Timeout); }
    }

    [Fact]
    public void Breakpoints_distinguish_action_local_and_public_definition_scope()
    {
        var points = new ActionBreakpointSet(); var point = new ActionBreakpoint("action-a", "step", "sub", ActionSubprogramScope.Public); points.Set(point, true);
        Assert.True(points.Matches("action-a", new("step", "sys:openUrl", true, null, SubprogramId: "sub", SubprogramScope: ActionSubprogramScope.Public)));
        Assert.False(points.Matches("action-b", new("step", "sys:openUrl", true, null, SubprogramId: "sub", SubprogramScope: ActionSubprogramScope.Public)));
        Assert.False(points.Matches("action-a", new("step", "sys:openUrl", true, null, SubprogramId: "sub", SubprogramScope: ActionSubprogramScope.Local)));
        points.Set(new(null, "step", "sub", ActionSubprogramScope.Public), true);
        Assert.True(points.Matches("action-b", new("step", "sys:openUrl", true, null, SubprogramId: "sub", SubprogramScope: ActionSubprogramScope.Public)));
    }
}
