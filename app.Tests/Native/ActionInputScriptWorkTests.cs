using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionInputScriptWorkTests
{
    private static readonly ActionInputScriptPlan Plan = ActionInputScript.Parse("input:x");
    [Fact]
    public async Task Stop_signals_the_worker_and_waits_for_cleanup_before_finishing()
    {
        var done = new TaskCompletionSource<ActionModuleResult>(TaskCreationOptions.RunContinuationsAsynchronously); Func<bool>? shutdown = null;
        var work = new ActionInputScriptWork((_, _, stop) => { shutdown = stop; return done.Task; });
        var running = work.RunAsync(Plan, () => false, () => false); Assert.True(work.IsRunning); Assert.False(shutdown!());
        var drain = work.StopAsync(); Assert.True(shutdown()); Assert.False(drain.IsCompleted);
        Assert.Throws<OperationCanceledException>(() => { _ = work.RunAsync(Plan, () => false, () => false); });
        done.SetResult(new(true, new())); Assert.Null(await drain); Assert.True(running.IsCompleted); Assert.False(work.IsRunning);
    }
    [Fact]
    public async Task Cancelled_relaunch_resumes_with_a_fresh_generation_after_cleanup()
    {
        var done = new TaskCompletionSource<ActionModuleResult>(TaskCreationOptions.RunContinuationsAsynchronously); var stops = new List<Func<bool>>();
        var work = new ActionInputScriptWork((_, _, stop) => { stops.Add(stop); return stops.Count == 1 ? done.Task : Task.FromResult(new ActionModuleResult(true, new())); });
        _ = work.RunAsync(Plan, () => false, () => false); var pending = work.PauseAsync(); Assert.True(stops[0]()); Assert.False(pending.IsCompleted);
        Assert.Throws<OperationCanceledException>(() => { _ = work.RunAsync(Plan, () => false, () => false); }); done.SetResult(new(true, new()));
        using (var pause = await pending) { Assert.Null(pause.Failure); Assert.Throws<OperationCanceledException>(() => { _ = work.RunAsync(Plan, () => false, () => false); }); }
        await work.RunAsync(Plan, () => false, () => false); Assert.False(stops[1]()); Assert.True(stops[0]());
    }
    [Fact]
    public async Task Drain_reports_cleanup_failure_and_disposing_a_pause_cannot_reopen_stopped_work()
    {
        var done = new TaskCompletionSource<ActionModuleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = new ActionInputScriptWork((_, _, _) => done.Task); _ = work.RunAsync(Plan, () => false, () => false);
        var pausing = work.PauseAsync(); var stopping = work.StopAsync(); var failure = new InvalidOperationException("release"); done.SetException(failure);
        using (var pause = await pausing) Assert.Contains(failure, Assert.IsType<AggregateException>(pause.Failure).InnerExceptions);
        Assert.Contains(failure, Assert.IsType<AggregateException>(await stopping).InnerExceptions);
        Assert.Throws<OperationCanceledException>(() => { _ = work.RunAsync(Plan, () => false, () => false); });
    }
}
