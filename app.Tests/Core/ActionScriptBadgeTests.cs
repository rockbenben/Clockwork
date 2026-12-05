using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptBadgeTests
{
    private static ActionDefinition Script(string body) => ActionScriptTests.Script("void Main()\n{\n " + body + "\n}");
    private static ActionFlowHost Host(ActionDefinition action, ActionButtonStates states) => new()
    {
        OpenUrl = _ => { },
        SavedActionIds = new HashSet<string> { action.Id },
        SetActionBadge = (id, badge) => states.For(id).SetBadge(badge),
    };

    [Theory]
    [InlineData("#abc", "#ABCDEF")]
    [InlineData("#aBcDeF", "#80abcdef")]
    [InlineData("#00112233", null)]
    [InlineData(null, null)]
    public void Literal_text_and_all_documented_hex_color_shapes_remain_after_return(string? color, string? textColor)
    {
        var action = Script("qk.Actions.SetBadge(\"$= {literal}\"," + JsonSerializer.Serialize(color) + "," + JsonSerializer.Serialize(textColor) + ");");
        var states = new ActionButtonStates(); var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new ActionBadge("$= {literal}", color, textColor), states.For(action.Id).Badge);
    }

    [Theory]
    [InlineData(32, false)]
    [InlineData(33, false)]
    [InlineData(16, true)]
    [InlineData(17, true)]
    public void The_local_character_count_uses_utf16_code_units_and_rejects_overflow_without_mutating_state(int count, bool emoji)
    {
        string text = string.Concat(Enumerable.Repeat(emoji ? "😀" : "字", count));
        var action = Script("qk.Actions.SetBadge(" + JsonSerializer.Serialize(text) + ");"); var states = new ActionButtonStates();
        var previous = new ActionBadge("old", null, null); states.For(action.Id).SetBadge(previous);
        var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.Equal(text.Length <= 32, result.Completed);
        if (text.Length <= 32) Assert.Equal(text, states.For(action.Id).Badge!.Text);
        else { Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code); Assert.Same(previous, states.For(action.Id).Badge); }
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\v")]
    [InlineData("\f")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void Line_breaks_are_rejected_before_the_host_is_called(string separator)
    {
        var action = Script("qk.Actions.SetBadge(" + JsonSerializer.Serialize("a" + separator + "b") + ");"); int calls = 0;
        var result = new ActionRuntime().Run(action, Host(action, new()) with { SetActionBadge = (_, _) => calls++ });
        Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code);
        Assert.Equal("Actions.SetBadge", result.Failure.ScriptError.OperationId); Assert.Equal(3, result.Failure.ScriptError.Line); Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("")]
    [InlineData("#12")]
    [InlineData("#1234")]
    [InlineData("#12345")]
    [InlineData("#ggg")]
    [InlineData(" #fff")]
    [InlineData("#123456789")]
    public void Named_short_argb_whitespace_and_invalid_hex_colors_are_not_accepted(string color)
    {
        foreach (bool foreground in new[] { false, true })
        {
            var action = Script("qk.Actions.SetBadge(\"new\"," + (foreground ? "null," : "") + JsonSerializer.Serialize(color) + ");");
            var states = new ActionButtonStates(); var previous = new ActionBadge("old", null, null); states.For(action.Id).SetBadge(previous);
            var result = new ActionRuntime().Run(action, Host(action, states));
            Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Same(previous, states.For(action.Id).Badge);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Null_and_empty_clear_while_running_and_unused_colors_do_not_prevent_clearing(string? text)
    {
        var action = Script("qk.Actions.SetBadge(" + JsonSerializer.Serialize(text) + ",\"unused\",\"unused\");"); var states = new ActionButtonStates(); states.For(action.Id).SetBadge(new("old", null, null));
        var result = new ActionRuntime().Run(action, Host(action, states)); Assert.True(result.Completed, result.Failure?.Error); Assert.Null(states.For(action.Id).Badge);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", false)]
    [InlineData("new", false)]
    public void Stopped_finally_allows_only_null_clearing(string? text, bool allowed)
    {
        var action = ActionScriptTests.Script("void Main(){try{qk.Actions.SetBadge(\"old\");qk.Wait(100);}finally{qk.Actions.SetBadge(" + JsonSerializer.Serialize(text) + ");}}");
        var states = new ActionButtonStates(); var result = new ActionRuntime().Run(action, Host(action, states) with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal(allowed ? null : "old", states.For(action.Id).Badge?.Text);
        if (allowed) Assert.DoesNotContain(result.Events, item => item.CleanupFailed);
        else { Assert.Contains(result.Events, item => item.CleanupFailed); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code); Assert.Equal("Actions.SetBadge", result.Failure.ScriptError.OperationId); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_badge_is_not_automatically_cleared_on_success_or_failure(bool fail)
    {
        var action = Script("qk.Actions.SetBadge(\"retained\");" + (fail ? "throw new InvalidOperationException(\"failed\");" : ""));
        var states = new ActionButtonStates(); var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.Equal(!fail, result.Completed); Assert.Equal("retained", states.For(action.Id).Badge!.Text);
    }

    [Fact]
    public void Unsaved_and_unavailable_hosts_report_distinct_typed_errors()
    {
        var action = Script("qk.Actions.SetBadge(\"x\");"); var states = new ActionButtonStates();
        var result = new ActionRuntime().Run(action, Host(action, states) with { SavedActionIds = null }, new() { Actions = [action] });
        Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Null(states.For(action.Id).Badge);
        result = new ActionRuntime().Run(action, Host(action, states) with { SetActionBadge = null }); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
        result = ActionFlowRunner.Run(action.Content, Host(action, states)); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void A_host_failure_keeps_the_original_exception_and_call_site()
    {
        var action = Script("qk.Actions.SetBadge(\"x\");"); var original = new InvalidOperationException("badge host failure");
        var result = new ActionRuntime().Run(action, Host(action, new()) with { SetActionBadge = (_, _) => throw original });
        var error = result.Failure!.ScriptError!; Assert.Equal("HOST_FAILED", error.Code); Assert.Equal("Actions.SetBadge", error.OperationId); Assert.Equal(3, error.Line);
        var api = Assert.IsType<ActionApiException>(error.InnerException); Assert.Same(original, api.InnerException); Assert.Equal(ActionErrorCode.HostFailed, api.Code);
    }

    [Fact]
    public void Nested_calls_update_their_own_saved_action_and_never_the_parents_badge()
    {
        var child = Script("qk.Actions.SetBadge(\"child\");"); child.Name = "child";
        var parent = Script("qk.Actions.SetBadge(\"parent\");qk.Actions.Call(\"child\");"); var states = new ActionButtonStates();
        var result = new ActionRuntime().Run(parent, Host(parent, states) with { SavedActionIds = new HashSet<string> { parent.Id, child.Id } }, new() { Actions = [parent, child] });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("parent", states.For(parent.Id).Badge!.Text); Assert.Equal("child", states.For(child.Id).Badge!.Text);
    }

    [Fact]
    public async Task Concurrent_instances_publish_whole_badges_to_the_same_action_state()
    {
        var action = ActionScriptTests.Script("void Main(string quicker_in_param=\"\"){for(int i=0;i<100;i++)qk.Actions.SetBadge(quicker_in_param,quicker_in_param==\"A\"?\"#123\":\"#456\");}");
        var states = new ActionButtonStates(); var observed = new System.Collections.Concurrent.ConcurrentQueue<ActionBadge>();
        states.For(action.Id).Changed += () => { if (states.For(action.Id).Badge is { } badge) observed.Enqueue(badge); };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var runtime = new ActionRuntime();
        var first = runtime.RunAsync(action, Host(action, states), inputParameter: "A", prepare: _ => release.Task);
        var second = runtime.RunAsync(action, Host(action, states), inputParameter: "B", prepare: _ => release.Task);
        release.SetResult(); var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.All(results, result => Assert.True(result.Completed, result.Failure?.Error)); Assert.NotEmpty(observed);
        Assert.All(observed, badge => Assert.True(badge.Text == "A" && badge.Color == "#123" || badge.Text == "B" && badge.Color == "#456"));
        Assert.Contains(states.For(action.Id).Badge!.Text, new[] { "A", "B" }); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task An_owned_public_background_callback_can_update_the_badge_after_main_returns()
    {
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= ((Func<string>){callback})()"; assign.Outputs["output"] = "value";
        var slow = ActionStepGroupTests.Group(false, ActionStepGroupTests.Open("slow"), assign); slow.Outputs.Clear();
        var body = ActionStepGroupTests.Body(ActionWaitAnyTests.Any(false, false, slow, ActionStepGroupTests.Open("winner")));
        body.Variables.Add(new() { Name = "callback", Type = ActionValueType.Any, IsInput = true }); body.Variables.Add(new() { Name = "value" });
        var sub = new ActionSubprogram { Id = "public", Name = "public", Variables = body.Variables, Steps = body.Steps };
        var action = ActionScriptTests.Script("string Main(){qk.Actions.SetBadge(\"linear\");qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"callback\"]=(Func<string>)(()=>{qk.Actions.SetBadge(\"late\");return \"done\";})});return \"linear\";}");
        var states = new ActionButtonStates(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ActionRuntime(); var first = await runtime.RunAsync(action, Host(action, states) with
        {
            OpenUrl = url =>
            {
                if (url.EndsWith("slow")) { entered.TrySetResult(); release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult(); }
                else entered.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            }
        }, new() { Actions = [action], PublicSubprograms = [sub] }).WaitAsync(TimeSpan.FromSeconds(15));
        try { Assert.True(first.Completed, first.Failure?.Error); Assert.NotNull(first.BackgroundCompletion); Assert.Equal("linear", states.For(action.Id).Badge!.Text); }
        finally { release.TrySetResult(); }
        var final = await first.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(final.Completed, final.Failure?.Error); Assert.Equal("late", states.For(action.Id).Badge!.Text); Assert.False(runtime.IsRunning);
    }
}
