using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptStopOthersTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ActionDefinition Script(string source = "string Main(){qk.Actions.StopOthers();return \"survived\";}") => ActionScriptTests.Script(source);
    private static ActionFlowHost Host(params string[] savedIds) => new() { OpenUrl = _ => { }, SavedActionIds = savedIds.ToHashSet(StringComparer.Ordinal) };
    private static ActionLibraryDocument Doc(params ActionDefinition[] actions) => new() { Actions = actions.ToList() };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void An_execution_catalog_or_generated_id_does_not_prove_saved_identity(int mode)
    {
        var action = Script("string Main()\n{\n qk.Actions.StopOthers();\n return \"bad\";\n}");
        action.Id = "draft-id";
        var host = mode switch
        {
            0 => new ActionFlowHost { OpenUrl = _ => { } },
            1 => Host(),
            2 => Host(action.Id.ToUpperInvariant()),
            _ => Host(action.Name),
        };
        var result = new ActionRuntime().Run(action, host, mode == 0 ? null : Doc(action));
        Assert.False(result.Completed); var error = result.Failure!.ScriptError!;
        Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("Actions.StopOthers", error.OperationId); Assert.Equal(3, error.Line);
        Assert.Equal(ActionErrorCode.InvalidArgument, Assert.IsType<ActionApiException>(error.InnerException).Code);
    }

    [Fact]
    public void A_saved_instance_without_siblings_returns_immediately_and_does_not_stop_itself()
    {
        var action = Script(); var runtime = new ActionRuntime();
        var result = runtime.Run(action, Host(action.Id), Doc(action));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("survived", result.ReturnValue); Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preparing_siblings_are_requested_to_stop_while_other_actions_and_this_instance_survive(bool exempt)
    {
        var action = Script(); action.RunOptions.IgnoreGlobalStop = exempt;
        var other = Script(); other.Name = action.Name;
        var runtime = new ActionRuntime(); var release = Gate(); Func<bool>? firstStop = null, secondStop = null, otherStop = null;
        var first = runtime.RunAsync(action, Host(action.Id), prepare: stop => { firstStop = stop; return release.Task; });
        var second = runtime.RunAsync(action, Host(action.Id), prepare: stop => { secondStop = stop; return release.Task; });
        var unrelated = runtime.RunAsync(other, Host(other.Id), prepare: stop => { otherStop = stop; return release.Task; });
        try
        {
            var current = await runtime.RunAsync(action, Host(action.Id), Doc(action, other)).WaitAsync(Timeout);
            Assert.True(current.Completed, current.Failure?.Error); Assert.Equal("survived", current.ReturnValue);
            Assert.True(firstStop!()); Assert.True(secondStop!()); Assert.False(otherStop!());
            Assert.False(first.IsCompleted); Assert.False(second.IsCompleted); Assert.Equal(2, runtime.RunningCount(action.Id));
        }
        finally { release.TrySetResult(); }
        Assert.True((await first.WaitAsync(Timeout)).Cancelled); Assert.True((await second.WaitAsync(Timeout)).Cancelled);
        Assert.True((await unrelated.WaitAsync(Timeout)).Completed); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Executing_siblings_observe_the_same_cooperative_stop_request()
    {
        var caller = Script(); var sibling = ConfigStore.DeepClone(caller);
        sibling.Content = new ActionProgram { Steps = [ActionModules.Create(ActionSelectedText.Key)] };
        var ready = Gate(); var release = Gate(); Func<bool>? stopped = null; var runtime = new ActionRuntime();
        var running = runtime.RunAsync(sibling, Host(caller.Id) with
        {
            ReadSelectedText = (_, stop) =>
            {
                stopped = stop; ready.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); return new(true, "text");
            }
        });
        try
        {
            await ready.Task.WaitAsync(Timeout);
            Assert.True((await runtime.RunAsync(caller, Host(caller.Id)).WaitAsync(Timeout)).Completed);
            Assert.True(stopped!()); Assert.False(running.IsCompleted);
        }
        finally { release.TrySetResult(); }
        Assert.True((await running.WaitAsync(Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saved_identity_is_frozen_before_preparation_and_does_not_follow_a_mutated_host_set(bool saved)
    {
        var action = Script("string Main(){try{qk.Actions.StopOthers();return \"saved\";}catch(ActionApiException e){return e.Code.Value;}}");
        var ids = new HashSet<string>(StringComparer.Ordinal); if (saved) ids.Add(action.Id);
        var release = Gate(); var runtime = new ActionRuntime();
        var pending = runtime.RunAsync(action, Host() with { SavedActionIds = ids }, Doc(action), prepare: _ => release.Task);
        if (saved) ids.Clear(); else ids.Add(action.Id);
        release.SetResult(); var result = await pending.WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(saved ? "saved" : "INVALID_ARGUMENT", result.ReturnValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nested_calls_use_the_callee_identity_in_the_root_saved_snapshot(bool childSaved)
    {
        var child = Script("string Main(){try{qk.Actions.StopOthers();return \"saved\";}catch(ActionApiException e){return e.Code.Value;}}");
        var parent = Script("object Main()=>qk.Actions.Call(\"child\");"); child.Name = "child";
        var result = new ActionRuntime().Run(parent, Host(childSaved ? child.Id : parent.Id), Doc(parent, child));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(childSaved ? "saved" : "INVALID_ARGUMENT", result.ReturnValue);
    }

    [Fact]
    public void Stopping_an_awaited_same_action_parent_stops_the_child_and_bypasses_both_catches()
    {
        var action = Script("string Main(string quicker_in_param=\"\"){try{if(quicker_in_param==\"child\"){qk.Actions.StopOthers();return \"bad child\";}qk.Actions.Call(qk.Context.ActionId,\"child\");return \"bad parent\";}catch{qk.Log(\"bad catch\");return \"bad catch\";}finally{qk.Log(quicker_in_param==\"child\"?\"child cleanup\":\"parent cleanup\");}}");
        var logs = new List<string>(); var runtime = new ActionRuntime();
        var result = runtime.Run(action, Host(action.Id) with { ScriptLog = entry => logs.Add(entry.Message) }, Doc(action));
        Assert.True(result.Cancelled); Assert.False(result.Completed); Assert.False(runtime.IsRunning);
        Assert.Equal(new[] { "child cleanup", "parent cleanup" }, logs);
    }

    [Fact]
    public async Task Pending_wait_any_branches_remain_stoppable_as_siblings_of_the_script()
    {
        var caller = Script(); var sibling = ConfigStore.DeepClone(caller);
        var slow = ActionStepGroupTests.Group(false, ActionModules.Create(ActionSelectedText.Key)); slow.Outputs.Clear();
        sibling.Content = ActionStepGroupTests.Body(ActionWaitAnyTests.Any(false, false, slow, ActionStepGroupTests.Open("winner")));
        var entered = Gate(); var release = Gate(); Func<bool>? stop = null; var runtime = new ActionRuntime();
        var linear = await runtime.RunAsync(sibling, Host(caller.Id) with
        {
            OpenUrl = _ => entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult(),
            ReadSelectedText = (_, cancelled) => { stop = cancelled; entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); return new(true, "text"); },
        }).WaitAsync(Timeout);
        try
        {
            Assert.True(linear.Completed); Assert.NotNull(linear.BackgroundCompletion);
            Assert.True((await runtime.RunAsync(caller, Host(caller.Id)).WaitAsync(Timeout)).Completed);
            Assert.True(stop!()); Assert.True(runtime.IsRunning);
        }
        finally { release.TrySetResult(); }
        Assert.True((await linear.BackgroundCompletion!.WaitAsync(Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Stop_others_is_denied_during_stopped_cleanup_and_does_not_stop_a_preparing_sibling()
    {
        var action = Script("void Main(){try{qk.Wait(100);}finally{qk.Actions.StopOthers();}}"); var runtime = new ActionRuntime();
        var release = Gate(); Func<bool>? stop = null;
        var sibling = runtime.RunAsync(action, Host(action.Id), prepare: cancelled => { stop = cancelled; return release.Task; });
        try
        {
            var result = runtime.Run(action, Host(action.Id) with { Wait = _ => false });
            Assert.True(result.Cancelled); Assert.Contains(result.Events, item => item.CleanupFailed);
            Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code); Assert.Equal("Actions.StopOthers", result.Failure.ScriptError.OperationId);
            Assert.False(stop!());
        }
        finally { runtime.CancelAll(); release.TrySetResult(); }
        Assert.True((await sibling.WaitAsync(Timeout)).Cancelled);
    }

    [Fact]
    public void A_bare_body_does_not_invent_a_saved_identity_or_runtime_registry()
    {
        var action = Script(); var result = ActionFlowRunner.Run(action.Content, Host(action.Id));
        Assert.False(result.Completed); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }
}
