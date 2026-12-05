using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionRuntimeTests
{
    private static ActionProgramStep Call(string target, string operation = "StartAction", bool wait = true, bool stopOnFailure = true)
    {
        var step = ActionModules.Create("sys:runAction");
        step.Inputs["type"].Value = operation; step.Inputs["actionId"].Value = target;
        step.Inputs["wait"].Value = wait ? "true" : "false";
        step.Inputs["stopIfFail"].Value = stopOnFailure ? "true" : "false";
        return step;
    }

    private static ActionProgramStep Return(string value, bool error = false, bool force = false)
    {
        var step = ActionModules.Create("sys:stop"); step.Inputs["return"].Value = value;
        step.Inputs["isError"].Value = error ? "true" : "false";
        step.Inputs["method"].Value = force ? "forcestop" : "default"; return step;
    }

    private static ActionDefinition Action(string name, params ActionProgramStep[] steps) => new() { Name = name, Content = new ActionProgram { Steps = steps.ToList() } };
    private static ActionLibraryDocument Library(params ActionDefinition[] actions) => new() { Actions = actions.ToList() };
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };

    [Fact]
    public void A_simple_operation_reports_one_consistent_cancellation_snapshot()
    {
        int reads = 0;
        var result = new ActionRuntime().Run(new() { Name = "url", Content = new UrlOperation { Url = "https://example.com" } },
            new() { OpenUrl = _ => { }, IsCancelled = () => Interlocked.Increment(ref reads) >= 4 });
        Assert.False(result.Completed && result.Cancelled);
    }

    [Fact]
    public async Task A_failing_host_callback_still_completes_and_unregisters_the_instance()
    {
        var runtime = new ActionRuntime();
        var result = await runtime.RunAsync(Action("failure", Return("unreachable")), new()
            { OpenUrl = _ => { }, IsCancelled = () => throw new InvalidOperationException("host failure") })
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.False(runtime.IsRunning);
        Assert.Equal("host failure", Assert.Single(result.Events).Error);
    }

    [Fact]
    public async Task Preparing_instances_are_counted_and_can_be_stopped_before_execution()
    {
        var runtime = new ActionRuntime(); var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = new ActionDefinition { Name = "preparing", Content = new UrlOperation { Url = "https://example.com" } };
        var running = runtime.RunAsync(action, new() { OpenUrl = _ => Assert.Fail("stopped before execution") }, prepare: _ => ready.Task);
        try
        {
            Assert.Equal(1, runtime.RunningCount(action.Id)); Assert.Equal(1, runtime.RequestStop(action.Id));
            ready.SetResult();
            Assert.True((await running.WaitAsync(TimeSpan.FromSeconds(10))).Cancelled); Assert.False(runtime.IsRunning);
        }
        finally { ready.TrySetResult(); runtime.CancelAll(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Waited_calls_resolve_ids_or_exact_names_and_keep_independent_parameters(bool byName)
    {
        var child = Action("Full child name", Return("$= {quicker_in_param}.ToUpperInvariant()"));
        var call = Call(byName ? child.Name : child.Id); call.Inputs["inputParam"].Value = "$= \"a&b\"";
        call.Outputs["output"] = "answer"; call.Outputs["actionTitle"] = "name";
        var parent = Action("parent", call, Return("$= {answer}"));
        ((ActionProgram)parent.Content).Variables = [new() { Name = "answer" }, new() { Name = "name" },
            new() { Name = "original", DefaultValue = "$= {quicker_in_param}" }];
        var result = new ActionRuntime().Run(parent, Host(), Library(parent, child), "caller");
        Assert.True(result.Completed); Assert.Equal("A&B", result.ReturnValue);
        Assert.Equal("caller", result.Variables["original"]); Assert.Equal("caller", result.Variables["quicker_in_param"]);
        Assert.Equal(child.Name, result.Variables["name"]);
        Assert.Contains(result.Events, e => e.ActionId == child.Id && e.Module == "sys:stop");
        Assert.Equal(parent.Id, result.Events.Last().ActionId);
    }

    [Fact]
    public void Resolution_prioritizes_id_and_rejects_missing_or_ambiguous_names()
    {
        var one = Action("same"); var two = Action("same"); var misleading = Action(one.Id);
        var document = Library(one, two, misleading);
        Assert.Same(one, ActionRuntime.Resolve(document, one.Id));
        Assert.Contains("same", Assert.Throws<InvalidOperationException>(() => ActionRuntime.Resolve(document, "same")).Message);
        Assert.Throws<InvalidOperationException>(() => ActionRuntime.Resolve(document, "Same"));
        var call = Call("missing", stopOnFailure: false); call.Outputs["isSuccess"] = "ok";
        var parent = Action("parent", call); ((ActionProgram)parent.Content).Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }];
        var result = new ActionRuntime().Run(parent, Host(), document);
        Assert.True(result.Completed); Assert.False((bool)result.Variables["ok"]);
        Assert.Equal(Strings.Lf("Flow_ActionMissing", "missing"), result.Events.Last().Error);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Error_returns_and_whole_action_stop_obey_the_action_boundary(bool stopOnFailure, bool force)
    {
        var child = Action("child", Return("failure detail", error: true, force: force));
        var call = Call(child.Id, stopOnFailure: stopOnFailure); call.Outputs["output"] = "answer"; call.Outputs["isSuccess"] = "ok";
        var parent = Action("parent", call); ((ActionProgram)parent.Content).Variables = [new() { Name = "answer" }, new() { Name = "ok", Type = ActionValueType.Boolean }];
        var result = new ActionRuntime().Run(parent, Host(), Library(parent, child));
        Assert.Equal(!stopOnFailure, result.Completed); Assert.False(result.Stopped); Assert.False(result.ForceStopped);
        Assert.Equal("failure detail", result.Variables["answer"]); Assert.False((bool)result.Variables["ok"]);
    }

    [Fact]
    public async Task Detached_calls_keep_final_outputs_unwritten_and_remain_registered_after_the_parent_returns()
    {
        using var ready = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var child = Action("child", ActionModules.Create("sys:getSelectedText"), Return("finished"));
        var call = Call(child.Id, wait: false); call.Outputs["output"] = "answer"; call.Outputs["isSuccess"] = "ok";
        var parent = Action("parent", call); ((ActionProgram)parent.Content).Variables = [new() { Name = "answer", DefaultValue = "keep" }, new() { Name = "ok", Type = ActionValueType.Boolean }];
        var runtime = new ActionRuntime(); var completed = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.DetachedCompleted += (_, result) => completed.TrySetResult(result);
        try
        {
            var result = runtime.Run(parent, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) =>
                { ready.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); return new(true, "text"); } }, Library(parent, child));
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(result.Completed); Assert.True((bool)result.Variables["ok"]); Assert.Equal("keep", result.Variables["answer"]);
            Assert.True(runtime.IsRunning); Assert.Equal(0, runtime.RunningCount(parent.Id)); Assert.Equal(1, runtime.RunningCount(child.Id));
            var query = Call(child.Name, "GetRunningActionCount"); query.Outputs["count"] = "count";
            var queryAction = Action("query", query); ((ActionProgram)queryAction.Content).Variables = [new() { Name = "count", Type = ActionValueType.Number }];
            Assert.Equal(1d, runtime.Run(queryAction, Host(), Library(child)).Variables["count"]);
            release.Set();
            Assert.Equal("finished", (await completed.Task.WaitAsync(TimeSpan.FromSeconds(10))).ReturnValue);
            Assert.False(runtime.IsRunning);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Detached_failures_are_delivered_separately_from_successful_admission()
    {
        var child = Action("child", Return("failure", error: true)); var parent = Action("parent", Call(child.Id, wait: false));
        var runtime = new ActionRuntime(); var completed = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.DetachedCompleted += (_, result) => completed.TrySetResult(result);
        Assert.True(runtime.Run(parent, Host(), Library(child)).Completed);
        var actual = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(actual.Completed); Assert.Equal("failure", actual.ReturnValue); Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_commands_target_running_instances_and_honor_the_message_option(bool hideMessage)
    {
        using var ready = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1";
        var worker = Action("worker", loop); var stop = Call(worker.Id, "StopAction"); stop.Inputs["hideMessage"].Value = hideMessage ? "true" : "false";
        stop.Inputs["wait"].Value = "$= )"; stop.Inputs["inputParam"].Value = "$= )";
        var controller = Action("controller", stop); var runtime = new ActionRuntime(); int messages = 0;
        runtime.StopRequested += _ => messages++;
        var running = runtime.RunAsync(worker, new() { OpenUrl = _ => { }, Wait = _ =>
            { ready.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); return true; } });
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            var result = runtime.Run(controller, Host(), Library(worker));
            Assert.True(result.Completed); Assert.Equal(hideMessage ? 0 : 1, messages);
            Assert.Equal(1, runtime.RunningCount(worker.Id));
            release.Set(); Assert.True((await running.WaitAsync(TimeSpan.FromSeconds(10))).Cancelled);
            Assert.False(runtime.IsRunning);
        }
        finally { release.Set(); runtime.CancelAll(); }
    }

    [Fact]
    public async Task Stop_other_instances_preserves_the_current_independent_instance()
    {
        using var ready = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {quicker_in_param} == \"worker\"";
        branch.Then.Add(loop); branch.Else.Add(Call("", "StopOtherInstance")); branch.Else.Add(Return("survived"));
        var action = Action("shared", branch); var runtime = new ActionRuntime();
        var running = runtime.RunAsync(action, new() { OpenUrl = _ => { }, Wait = _ =>
            { ready.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); return true; } }, inputParameter: "worker");
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            var result = runtime.Run(action, Host());
            Assert.True(result.Completed); Assert.False(result.Cancelled); Assert.Equal("survived", result.ReturnValue);
            release.Set(); Assert.True((await running.WaitAsync(TimeSpan.FromSeconds(10))).Cancelled);
        }
        finally { release.Set(); runtime.CancelAll(); }
    }

    [Fact]
    public async Task Run_current_action_uses_the_current_snapshot_and_supplies_a_new_parameter()
    {
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {quicker_in_param} == \"first\"";
        var call = Call("", "StartCurrentAction", wait: false); call.Inputs["actionId"].Value = "$= )"; call.Inputs["inputParam"].Value = "second";
        branch.Then.Add(call); branch.Else.Add(Return("$= {quicker_in_param}"));
        var action = Action("current", branch); var runtime = new ActionRuntime();
        var done = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.DetachedCompleted += (_, result) => done.TrySetResult(result);
        Assert.True(runtime.Run(action, Host(), inputParameter: "first").Completed);
        Assert.Equal("second", (await done.Task.WaitAsync(TimeSpan.FromSeconds(10))).ReturnValue);
    }

    [Fact]
    public void Recursive_actions_are_bounded_and_parameter_errors_keep_the_correct_action_scope()
    {
        var action = Action("recursive", Call("", "StartCurrentAction")); var runtime = new ActionRuntime();
        var result = runtime.Run(action, Host());
        Assert.False(result.Completed); Assert.False(runtime.IsRunning);
        Assert.Contains(result.Events, e => e.Error == Strings.Get("Flow_ActionCallDepth"));
        var child = Action("bad", Return("ignored")); ((ActionProgram)child.Content).Variables = [new() { Name = "bad", DefaultValue = "$= int.Parse(\"bad\")" }];
        var parent = Action("caller", Call(child.Id));
        result = runtime.Run(parent, Host(), Library(child));
        var error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(child.Id, error.ActionId); Assert.Equal("bad", error.VariableName);
        ((ActionProgram)parent.Content).Steps[0].Inputs["inputParam"].Value = "$= int.Parse(\"bad\")";
        result = runtime.Run(parent, Host(), Library(child));
        error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(parent.Id, error.ActionId); Assert.Equal("inputParam", error.Field);
    }

    [Fact]
    public void All_action_calls_share_the_budget_and_parallel_consumers_cannot_overspend_it()
    {
        int exhausted = 0, accepted = 0;
        var budget = new RunBudget(() => Interlocked.Increment(ref exhausted));
        Parallel.For(0, RunBudget.MaxRunSteps + 200, _ => { if (budget.TryConsume()) Interlocked.Increment(ref accepted); });
        Assert.Equal(RunBudget.MaxRunSteps, accepted); Assert.Equal(1, exhausted); Assert.True(budget.Exhausted);
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1"; loop.Inputs["repeatDelayMs"].Value = "0";
        var child = Action("loop", loop); var parent = Action("parent", Call(child.Id, stopOnFailure: false), Return("unreachable"));
        var result = new ActionRuntime().Run(parent, Host(), Library(child));
        Assert.False(result.Completed); Assert.Null(result.ReturnValue);
        Assert.Contains(result.Events, e => e.Error == Strings.Get("Warn_RunBudget"));
    }

    [Fact]
    public void Unrelated_incomplete_drafts_do_not_block_calls_and_new_runs_see_updated_definitions()
    {
        var child = Action("child", Return("first")); var call = Call(child.Id); call.Outputs["output"] = "answer";
        var parent = Action("parent", call, Return("$= {answer}")); ((ActionProgram)parent.Content).Variables = [new() { Name = "answer" }];
        var draft = Library(child, new() { Name = "unfinished", Content = new UrlOperation() }); var runtime = new ActionRuntime();
        Assert.Equal("first", runtime.Run(parent, Host(), draft).ReturnValue);
        ((ActionProgram)child.Content).Steps = [Return("second")];
        Assert.Equal("second", runtime.Run(parent, Host(), draft).ReturnValue);
        call.Inputs["inputParam"].Value = "line1\nline2";
        ((ActionProgram)child.Content).Steps = [Return("$= {quicker_in_param}")];
        var multiline = runtime.Run(parent, Host(), draft);
        Assert.True(multiline.Completed, multiline.Failure?.Error); Assert.Equal("line1\nline2", multiline.ReturnValue);
        Assert.Throws<System.IO.InvalidDataException>(() => ActionProgramValidator.Validate(new ActionProgram
            { Variables = [new() { Name = ActionModules.InputParameterName }] }));
    }
}
