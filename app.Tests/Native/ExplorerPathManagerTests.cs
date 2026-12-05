using System.Collections.Concurrent;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ExplorerPathManagerTests
{
    [Fact]
    public void Observer_runs_on_one_sta_coalesces_pending_visits_and_ignores_late_older_results()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var visits = new ConcurrentQueue<ExplorerVisit>(); var errors = new ConcurrentQueue<Exception>();
        using var manager = new ExplorerPathManager((visit, check) => {
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState()); visits.Enqueue(visit);
            if (visit.Handle == 1) { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); }
            check(); return @"C:\visit" + visit.Handle;
        }, errors.Enqueue);
        try
        {
            manager.Observe(1, 10, 20, true, true); Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            manager.Observe(2, 10, 20, true, true); manager.Observe(3, 10, 20, true, true); release.Set();
            Assert.True(SpinWait.SpinUntil(() => manager.LastPath == @"C:\visit3", TimeSpan.FromSeconds(5)));
            Assert.Equal(new long[] { 1, 3 }, visits.Select(v => v.Handle)); Assert.Empty(errors);
        }
        finally { release.Set(); }
    }
    [Fact]
    public void Poll_and_focus_loss_refresh_the_last_real_visit_without_recording_other_programs()
    {
        int reads = 0; using var manager = new ExplorerPathManager((visit, _) => @"C:\path" + Interlocked.Increment(ref reads), _ => { });
        manager.Observe(42, 10, 20, true, true); Assert.True(SpinWait.SpinUntil(() => manager.LastPath == @"C:\path1", TimeSpan.FromSeconds(5)));
        manager.Observe(42, 10, 20, true, false); Assert.True(SpinWait.SpinUntil(() => manager.LastPath == @"C:\path2", TimeSpan.FromSeconds(5)));
        manager.Observe(99, 30, 40, false, true); Assert.True(SpinWait.SpinUntil(() => manager.LastPath == @"C:\path3", TimeSpan.FromSeconds(5)));
        manager.Observe(99, 30, 40, false, false); Assert.Equal(3, reads);
    }
    [Fact]
    public void Disposal_stops_admission_and_late_read_completion_cannot_publish_history()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var completed = new ManualResetEventSlim();
        var errors = new ConcurrentQueue<Exception>();
        var manager = new ExplorerPathManager((_, _) => { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); completed.Set(); return @"C:\late"; }, errors.Enqueue);
        try
        {
            manager.Observe(42, 10, 20, true, true); Assert.True(entered.Wait(TimeSpan.FromSeconds(5))); manager.Dispose();
            Assert.Throws<ObjectDisposedException>(() => manager.Execute(new("getPath"), () => false));
            manager.Observe(99, 10, 20, true, true); release.Set(); Assert.True(completed.Wait(TimeSpan.FromSeconds(5))); Assert.Equal("", manager.LastPath);
        }
        finally { release.Set(); manager.Dispose(); }
        Assert.Single(errors); Assert.IsType<TimeoutException>(errors.Single());
    }
    [Fact]
    public void Production_factories_refuse_ambient_Shell_and_event_observation_in_test_hosts()
    {
        Assert.Throws<InvalidOperationException>(() => ExplorerPathManager.Create(_ => { }));
        Assert.Throws<InvalidOperationException>(() => ShellExplorerPath.Execute(new("getPath"), () => "", () => false));
        Assert.Throws<InvalidOperationException>(() => ShellExplorerPath.AllPaths(() => { }));
        Assert.Throws<InvalidOperationException>(() => ShellExplorerPath.CurrentPath(0, true, true, () => { }));
    }
}
