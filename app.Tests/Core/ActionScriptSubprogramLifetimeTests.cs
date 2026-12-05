using Clockwork.Core;
using static Clockwork.Tests.Core.ActionScriptSubprogramTests;
using ScriptTest = Clockwork.Tests.Core.ActionScriptSubprogramTests;

namespace Clockwork.Tests.Core;

public class ActionScriptSubprogramLifetimeTests
{
    private static ActionSubprogram Parallel(params ActionProgramStep[] slow)
    {
        var branch = ActionStepGroupTests.Group(false, slow); branch.Outputs.Clear();
        var group = ActionWaitAnyTests.Any(false, false, branch, ActionStepGroupTests.Open("winner")); var body = ActionStepGroupTests.Body(group);
        body.Variables.Add(new() { Name = "answer", DefaultValue = "linear", IsOutput = true });
        return new() { Id = "public", Name = "parallel", Variables = body.Variables, Steps = body.Steps };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wait_any_keeps_the_script_instance_until_cleanup_and_reports_late_failures(bool fail)
    {
        var sub = Parallel(ActionModules.Create(ActionSelectedText.Key)); var caller = Script("object Main()=>qk.Actions.CallSubprogram(\"public\")[\"answer\"];");
        var entered = Gate(); var release = Gate(); var notice = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ActionRuntime(); int starts = 0, finishes = 0; Func<bool>? cancelled = null; runtime.InstanceStarted += () => starts++; runtime.InstanceFinished += () => finishes++;
        runtime.DetachedCompleted += (action, result) => { Assert.Equal(caller.Id, action.Id); notice.TrySetResult(result); };
        var first = await runtime.RunAsync(caller, Host() with
        {
            OpenUrl = _ => entered.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(),
            ReadSelectedText = (_, stop) =>
            {
                cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(); if (fail) throw new InvalidOperationException("late public failure"); return new(true, "text");
            }
        }, Doc(caller, sub)).WaitAsync(ScriptTest.Timeout);
        try { Assert.True(first.Completed, first.Failure?.Error); Assert.Equal("linear", first.ReturnValue); Assert.NotNull(first.BackgroundCompletion); Assert.Equal(1, starts); Assert.Equal(0, finishes); Assert.Equal(1, runtime.RunningCount(caller.Id)); Assert.Equal(0, runtime.RunningCount(sub.Id)); Assert.False(cancelled!()); }
        finally { release.TrySetResult(); }
        var final = await first.BackgroundCompletion!.WaitAsync(ScriptTest.Timeout); Assert.Equal(!fail, final.Completed); Assert.False(runtime.IsRunning); Assert.Equal(1, finishes);
        if (fail) { Assert.Equal(sub.Id, final.Failure!.SubprogramId); Assert.True((await notice.Task.WaitAsync(ScriptTest.Timeout)).ShouldReportFailure); }
    }

    [Fact]
    public async Task The_script_deadline_stays_active_while_its_own_public_branches_are_pending()
    {
        var sub = Parallel(ActionModules.Create(ActionSelectedText.Key)); var caller = Script("object Main()=>qk.Actions.CallSubprogram(\"public\")[\"answer\"];"); ((ScriptOperation)caller.Content).TimeoutSeconds = 1;
        long now = 0; var entered = Gate(); var release = Gate(); Func<bool>? cancelled = null; var runtime = new ActionRuntime();
        var first = await runtime.RunAsync(caller, Host() with
        {
            MonotonicMilliseconds = () => now,
            OpenUrl = _ => entered.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(),
            ReadSelectedText = (_, stop) =>
            {
                cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(); return new(true, "text");
            }
        }, Doc(caller, sub)).WaitAsync(ScriptTest.Timeout);
        try { Assert.True(first.Completed); Assert.False(cancelled!()); now = 2000; Assert.True(cancelled()); Assert.True(runtime.IsRunning); }
        finally { release.TrySetResult(); }
        Assert.True((await first.BackgroundCompletion!.WaitAsync(ScriptTest.Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_stop_and_wait_cancellation_reach_pending_public_work(bool waitCancel)
    {
        var sub = Parallel(ActionModules.Create(ActionSelectedText.Key)); var caller = Script(waitCancel ? "void Main(){qk.Actions.CallSubprogram(\"public\");qk.Wait(1);}" : "object Main()=>qk.Actions.CallSubprogram(\"public\")[\"answer\"];");
        var entered = Gate(); var release = Gate(); Func<bool>? cancelled = null; var runtime = new ActionRuntime();
        var first = await runtime.RunAsync(caller, Host() with
        {
            Wait = _ => false,
            OpenUrl = _ => entered.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(),
            ReadSelectedText = (_, stop) =>
            {
                cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(); return new(true, "text");
            }
        }, Doc(caller, sub)).WaitAsync(ScriptTest.Timeout);
        try { if (!waitCancel) Assert.Equal(1, runtime.RequestStop(caller.Id)); Assert.True(cancelled!()); Assert.True(runtime.IsRunning); }
        finally { release.TrySetResult(); }
        Assert.True((await first.BackgroundCompletion!.WaitAsync(ScriptTest.Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_whole_action_stop_updates_the_final_outcome(bool error)
    {
        var sub = Parallel(ActionStepGroupTests.Open("slow"), ActionStepGroupTests.Stop(error, force: true)); var caller = Script("object Main()=>qk.Actions.CallSubprogram(\"public\")[\"answer\"];");
        var entered = Gate(); var release = Gate(); var runtime = new ActionRuntime();
        var first = await runtime.RunAsync(caller, Host() with
        {
            OpenUrl = url =>
            {
                if (url.EndsWith("slow")) { entered.TrySetResult(); release.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(); } else entered.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult();
            }
        }, Doc(caller, sub)).WaitAsync(ScriptTest.Timeout);
        Assert.True(first.Completed); Assert.Equal("linear", first.ReturnValue); release.TrySetResult(); var final = await first.BackgroundCompletion!.WaitAsync(ScriptTest.Timeout);
        Assert.Equal(!error, final.Completed); Assert.True(final.ForceStopped); Assert.Equal("group-return", final.ReturnValue); Assert.Equal("group-message", final.Message); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Script_image_handles_remain_alive_for_callbacks_in_pending_public_work()
    {
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= ((Func<int>){callback})()"; assign.Outputs["output"] = "width";
        var show = ActionModules.Create("sys:openUrl"); show.Inputs["url"].Value = "$= \"https://example.com/\"+{width}";
        var sub = Parallel(ActionStepGroupTests.Open("slow"), assign, show); sub.Variables.Add(new() { Name = "callback", Type = ActionValueType.Any, IsInput = true }); sub.Variables.Add(new() { Name = "width", Type = ActionValueType.Number });
        var caller = Script("string Main(){var image=qk.Clipboard.GetImage()!;qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"callback\"]=(Func<int>)(()=>image.Width)});return \"linear\";}");
        var entered = Gate(); var release = Gate(); var runtime = new ActionRuntime(); string? width = null;
        var first = await runtime.RunAsync(caller, Host() with
        {
            ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()),
            OpenUrl = url =>
            {
                if (url.EndsWith("slow")) { entered.TrySetResult(); release.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(); } else if (url.EndsWith("winner")) entered.Task.WaitAsync(ScriptTest.Timeout).GetAwaiter().GetResult(); else width = new Uri(url).AbsolutePath;
            }
        }, Doc(caller, sub)).WaitAsync(ScriptTest.Timeout);
        Assert.True(first.Completed, first.Failure?.Error); release.TrySetResult(); var final = await first.BackgroundCompletion!.WaitAsync(ScriptTest.Timeout);
        Assert.True(final.Completed, final.Failure?.Error); Assert.Equal("/2", width); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public void Whole_action_stop_does_not_hide_a_script_finally_failure()
    {
        var caller = Script("void Main(){try{qk.Actions.CallSubprogram(\"public\");}finally{throw new InvalidOperationException(\"cleanup failed\");}}");
        var result = new ActionRuntime().Run(caller, Host(), Doc(caller, Sub(ActionStepGroupTests.Stop(force: true))));
        Assert.False(result.Completed); Assert.True(result.ForceStopped); Assert.Contains(result.Events, item => item.CleanupFailed);
    }
}
