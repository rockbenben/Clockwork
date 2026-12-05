using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionBranchLifetimeTests
{
    [Fact]
    public async Task A_later_ignored_receipt_cannot_hide_an_unhandled_background_failure()
    {
        var wait = new ActionWaitSession(null, () => false, null); var lifetime = new ActionBranchLifetime(wait, new(), () => false);
        var primary = new ActionFlowEvent("failed", "sys:openUrl", false, "unhandled");
        var quiet = new ActionFlowEvent("quiet", "sys:readClipboardImage", false, "ignored") { SuppressNotice = true };
        var variables = new Dictionary<string, object>(); var initial = new ActionFlowResult(true, false, variables, []);
        lifetime.Capture(() => initial with { Events = [primary, quiet] });
        var first = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lifetime.Register(first.Task); lifetime.Register(second.Task); lifetime.LeaveUnwaited([first.Task], false); lifetime.LeaveUnwaited([second.Task], true);
        var linear = lifetime.Complete(initial); Assert.NotNull(linear.BackgroundCompletion);
        first.SetResult(new(false, false, variables, [primary])); second.SetResult(new(false, false, variables, [quiet]));
        var final = await linear.BackgroundCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(final.ShouldReportFailure); Assert.Equal(quiet, final.Events[^1]); Assert.Equal(primary, final.Failure); Assert.Null(final.BackgroundCompletion);
    }

    [Fact]
    public async Task An_unexpected_faulted_branch_task_is_observed_and_becomes_a_final_failure()
    {
        var lifetime = new ActionBranchLifetime(new(null, () => false, null), new(), () => false);
        var source = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously); lifetime.Register(source.Task);
        var initial = lifetime.Complete(new(true, false, new Dictionary<string, object>(), [])); Assert.NotNull(initial.BackgroundCompletion);
        source.SetException(new InvalidOperationException("task fault"));
        var final = await initial.BackgroundCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(final.Completed); Assert.True(final.ShouldReportFailure); Assert.Equal("task fault", final.Failure?.Error); Assert.Contains(final.Events, e => e.Error == "task fault");
    }
}
