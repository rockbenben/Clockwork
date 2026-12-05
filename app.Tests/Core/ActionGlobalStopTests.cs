using System.IO;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionGlobalStopTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ActionDefinition Action(bool ignore = true) => new() { Name = "resident", RunOptions = new() { IgnoreGlobalStop = ignore },
        Content = new UrlOperation { Url = "https://example.com" } };
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    public void Dispose() => StopSignal.Clear();

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Bulk_stop_uses_each_admitted_snapshot_even_when_instances_share_an_id(bool sameId)
    {
        var runtime = new ActionRuntime(); var protectedAction = Action(); var ordinary = sameId ? ConfigStore.DeepClone(protectedAction) : Action();
        ordinary.RunOptions.IgnoreGlobalStop = false; var release = Gate(); Func<bool>? protectedStop = null, ordinaryStop = null;
        var first = runtime.RunAsync(protectedAction, Host(), prepare: stop => { protectedStop = stop; return release.Task; });
        var second = runtime.RunAsync(ordinary, Host(), prepare: stop => { ordinaryStop = stop; return release.Task; });
        protectedAction.RunOptions.IgnoreGlobalStop = false; ordinary.RunOptions.IgnoreGlobalStop = true;
        try {
            runtime.RequestGlobalStop(); Assert.False(protectedStop!()); Assert.True(ordinaryStop!()); Assert.True(runtime.IsRunning);
            runtime.RequestGlobalStop(); Assert.False(protectedStop()); Assert.True(ordinaryStop());
        } finally { release.TrySetResult(); }
        Assert.True((await first.WaitAsync(Timeout)).Completed); Assert.True((await second.WaitAsync(Timeout)).Cancelled);
        Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Explicit_or_force_stop_overrides_the_bulk_exemption(bool force)
    {
        var runtime = new ActionRuntime(); var action = Action(); var release = Gate(); Func<bool>? cancelled = null;
        var running = runtime.RunAsync(action, Host(), prepare: stop => { cancelled = stop; return release.Task; });
        try {
            runtime.RequestGlobalStop(); Assert.False(cancelled!());
            if (force) runtime.CancelAll(); else Assert.Equal(1, runtime.RequestStop(action.Id));
            Assert.True(cancelled()); Assert.True(runtime.IsRunning);
        } finally { release.TrySetResult(); }
        Assert.True((await running.WaitAsync(Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData("host")] [InlineData("debug")] [InlineData("timeout")]
    public async Task Explicit_cancellation_and_script_timeout_are_not_bulk_stop(string source)
    {
        var action = source == "timeout" ? ActionScriptTests.Script("string Main() => \"late\";", timeout: 1) : Action();
        action.RunOptions.IgnoreGlobalStop = true; var runtime = new ActionRuntime(); var release = Gate();
        bool stopHost = false; long now = 0; var debug = new ActionDebugSession(); Func<bool>? cancelled = null;
        var running = runtime.RunAsync(action, Host() with { IsCancelled = () => stopHost, Debug = debug, MonotonicMilliseconds = () => now },
            prepare: stop => { cancelled = stop; return release.Task; });
        try {
            runtime.RequestGlobalStop(); Assert.False(cancelled!());
            if (source == "host") stopHost = true; else if (source == "debug") debug.Stop(); else now = 1000;
            Assert.True(cancelled());
        } finally { release.TrySetResult(); }
        Assert.True((await running.WaitAsync(Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Pending_wait_any_cleanup_retains_its_own_bulk_policy_and_force_stop(bool ignore)
    {
        var entered = Gate(); var release = Gate(); var runtime = new ActionRuntime(); Func<bool>? cancelled = null;
        var group = ActionWaitAnyTests.Any(false, false, ActionStepGroupTests.Open("slow"), ActionStepGroupTests.Open("winner"));
        var action = Action(ignore); action.RunOptions.SingleInstance = true; action.Content = ActionStepGroupTests.Body(group);
        var initial = await runtime.RunAsync(action, Host() with { OpenUrl = url => {
            if (url.EndsWith("slow")) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); }
            else entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        } }, prepare: stop => { cancelled = stop; return Task.CompletedTask; }).WaitAsync(Timeout);
        try {
            Assert.True(initial.Completed); Assert.NotNull(initial.BackgroundCompletion);
            runtime.RequestGlobalStop(); Assert.Equal(!ignore, cancelled!()); Assert.Equal(1, runtime.RunningCount(action.Id));
            Assert.False((await runtime.RunAsync(action, Host()).WaitAsync(Timeout)).Completed);
            runtime.CancelAll(); Assert.True(cancelled());
        } finally { release.TrySetResult(); if (initial.BackgroundCompletion is { } final) await final.WaitAsync(Timeout); }
        Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(ActionEntrySource.Panel)] [InlineData(ActionEntrySource.Hotkey)] [InlineData(ActionEntrySource.Startup)]
    [InlineData(ActionEntrySource.Gesture)] [InlineData(ActionEntrySource.CommandLine)] [InlineData(ActionEntrySource.Schedule)]
    [InlineData(ActionEntrySource.Preview)]
    public async Task Production_orchestration_preserves_a_resident_but_stops_ordinary_instances_and_admits_new_roots(ActionEntrySource source)
    {
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new(() => Path.GetTempPath()));
        var release = Gate(); Func<bool>? protectedStop = null, ordinaryStop = null;
        var host = Host() with { Invocation = new(source) };
        var first = runner.RunLibraryAsync(Action(), host, stop => { protectedStop = stop; return release.Task; });
        var second = runner.RunLibraryAsync(Action(false), host, stop => { ordinaryStop = stop; return release.Task; });
        try {
            runner.StopRunningActions(); Assert.True(StopSignal.IsRequested); Assert.False(protectedStop!()); Assert.True(ordinaryStop!());
            Assert.True((await runner.RunLibraryAsync(Action(false), host).WaitAsync(Timeout)).Completed);
            Assert.True(StopSignal.IsRequested); Assert.False(protectedStop()); Assert.True(ordinaryStop());
        } finally { release.TrySetResult(); }
        Assert.True((await first.WaitAsync(Timeout)).Completed); Assert.True((await second.WaitAsync(Timeout)).Cancelled);
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task A_resident_does_not_keep_a_previous_stop_latched_for_the_next_startup_list()
    {
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new(() => Path.GetTempPath()));
        var release = Gate(); Func<bool>? cancelled = null; int opened = 0;
        var running = runner.RunLibraryAsync(Action(), Host(), stop => { cancelled = stop; return release.Task; });
        var next = Action(false); var doc = new ActionLibraryDocument { Actions = [next], StartupTriggers = [new() { ActionId = next.Id, Enabled = true }] };
        runner.CreateLibraryHost = (_, _) => Host() with { OpenUrl = _ => opened++ };
        try {
            for (int i = 0; i < 2; i++) {
                runner.StopRunningActions(); Assert.True(StopSignal.IsRequested); Assert.False(cancelled!());
                var result = await runner.RunStartupActionsAsync(new(doc), false, 0).WaitAsync(Timeout);
                Assert.Equal(1, result.Summary.Total); Assert.False(result.Summary.Stopped); Assert.False(cancelled());
            }
            Assert.Equal(2, opened); Assert.True(runner.IsRunning);
        } finally { release.TrySetResult(); await running.WaitAsync(Timeout); }
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task A_protected_startup_entry_finishes_but_the_stopped_list_does_not_dispatch_the_next_entry()
    {
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new(() => Path.GetTempPath()));
        var current = Action(); current.Content = new ActionProgram { Steps = [ActionModules.Create(ActionSelectedText.Key)] };
        var next = Action(false); var doc = new ActionLibraryDocument { Actions = [current, next], StartupTriggers = [
            new() { ActionId = current.Id, Enabled = true }, new() { ActionId = next.Id, Enabled = true }] };
        var entered = Gate(); var release = Gate(); Func<bool>? cancelled = null;
        runner.CreateLibraryHost = (_, _) => Host() with { OpenUrl = _ => Assert.Fail("stopped list dispatched the next entry"), ReadSelectedText = (_, stop) => {
            cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); return new(true, "text");
        } };
        var running = runner.RunStartupActionsAsync(new(doc), false, 0);
        try {
            await entered.Task.WaitAsync(Timeout); runner.StopRunningActions();
            Assert.False(cancelled!()); Assert.False(running.IsCompleted); Assert.True(runner.IsRunning);
        } finally { release.TrySetResult(); }
        var result = await running.WaitAsync(Timeout);
        Assert.True(result.Summary.Stopped); Assert.Equal(1, result.Summary.Total); Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task An_in_flight_startup_list_keeps_its_stop_until_it_leaves_even_with_a_protected_resident()
    {
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new(() => Path.GetTempPath()));
        var release = Gate(); var resident = runner.RunLibraryAsync(Action(), Host(), _ => release.Task);
        var next = Action(false); var doc = new ActionLibraryDocument { Actions = [next], StartupTriggers = [new() { ActionId = next.Id, Enabled = true, DelayMs = int.MaxValue }] };
        runner.CreateLibraryHost = (_, _) => throw new Exception("stopped startup must not admit a body");
        Task<ActionStartupResult>? pending = null;
        try {
            pending = runner.RunStartupActionsAsync(new(doc), false, 0); runner.StopRunningActions();
            var stopped = await pending.WaitAsync(Timeout); Assert.True(stopped.Summary.Stopped); Assert.Equal(0, stopped.Summary.Total);
            Assert.True(runner.IsRunning); Assert.False(resident.IsCompleted);
        } finally { release.TrySetResult(); if (pending != null) await pending.WaitAsync(Timeout); await resident.WaitAsync(Timeout); }
        Assert.False(runner.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task A_waited_child_observes_its_parent_stop_but_a_detached_protected_child_remains_independent(bool wait)
    {
        var runtime = new ActionRuntime(); var entered = Gate(); var release = Gate(); Func<bool>? cancelled = null;
        var target = Action(); target.Content = new ActionProgram { Steps = [ActionModules.Create(ActionSelectedText.Key)] };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id; call.Inputs["wait"].Value = wait.ToString();
        var parent = Action(false); parent.Content = new ActionProgram { Steps = [call] };
        var running = runtime.RunAsync(parent, Host() with { ReadSelectedText = (_, stop) => {
            cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); return new(true, "text");
        } }, new() { Actions = [target, parent] });
        try {
            await entered.Task.WaitAsync(Timeout); runtime.RequestGlobalStop(); Assert.Equal(wait, cancelled!());
            runtime.CancelAll(); Assert.True(cancelled());
        } finally { release.TrySetResult(); await running.WaitAsync(Timeout); }
        var end = DateTime.UtcNow + Timeout;
        while (runtime.IsRunning && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Configuration_retirement_forces_protected_roots_and_their_detached_children(bool detached)
    {
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new(() => Path.GetTempPath()));
        var entered = Gate(); var release = Gate(); Func<bool>? cancelled = null;
        var target = Action(); var read = ActionModules.Create(ActionSelectedText.Key); target.Content = new ActionProgram { Steps = [read] };
        var caller = Action(); var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id; call.Inputs["wait"].Value = (!detached).ToString();
        caller.Content = new ActionProgram { Steps = [call] };
        var task = runner.RunLibraryAsync(caller, Host() with { ReadSelectedText = (_, stop) => {
            cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); return new(true, "text");
        } }, document: new() { Actions = [caller, target] });
        try {
            await entered.Task.WaitAsync(Timeout); runner.StopRunningActions(); Assert.False(cancelled!());
            runner.Retire(); StopSignal.Clear(); Assert.True(cancelled());
            Assert.True((await runner.RunLibraryAsync(Action(), Host()).WaitAsync(Timeout)).Cancelled);
        } finally { release.TrySetResult(); await task.WaitAsync(Timeout); }
        var end = DateTime.UtcNow + Timeout;
        while (runner.IsRunning && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.False(runner.IsRunning);
    }
}
