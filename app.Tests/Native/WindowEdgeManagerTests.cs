using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class WindowEdgeManagerTests
{
    internal sealed class Factory : IWindowEdgeFactory
    {
        internal readonly WindowEdgeControllerTests.Session Session = new();
        internal int Opens, Queries; internal bool Busy;
        public bool HasOwner(long handle) { Queries++; return Busy; }
        public IWindowEdgeSession Open(long handle) { Opens++; Session.OwnerThread = Environment.CurrentManagedThreadId; return Session; }
    }
    [Fact]
    public void Enable_is_persistent_idempotent_and_toggle_releases_on_the_same_worker_thread()
    {
        var factory = new Factory(); var errors = new List<string>(); using var manager = new WindowEdgeManager(factory, errors.Add);
        var options = WindowEdgeControllerTests.Options(); Assert.True((bool)manager.Configure(42, options, () => false).Outputs["isEdgeAutoHideEnabled"]);
        Assert.True((bool)manager.Configure(42, options, () => false).Outputs["isEdgeAutoHideEnabled"]); Assert.Equal(1, factory.Opens);
        var result = manager.Configure(42, options with { Action = "toggle" }, () => false);
        Assert.True(result.Success); Assert.False((bool)result.Outputs["isEdgeAutoHideEnabled"]); Assert.True(factory.Session.Released); Assert.True(factory.Session.ReleaseRestored);
        Assert.Equal(factory.Session.OwnerThread, factory.Session.ReleaseThread); Assert.NotEqual(Environment.CurrentManagedThreadId, factory.Session.OwnerThread); Assert.Empty(errors);
    }
    [Fact]
    public void Busy_windows_are_not_stolen_and_canceled_requests_do_not_open_a_session()
    {
        var factory = new Factory { Busy = true }; using var manager = new WindowEdgeManager(factory, _ => { });
        var result = manager.Configure(42, WindowEdgeControllerTests.Options(), () => false); Assert.False(result.Success); Assert.True((bool)result.Outputs["isEdgeAutoHideEnabled"]); Assert.Equal(0, factory.Opens);
        int queries = factory.Queries; Assert.Throws<OperationCanceledException>(() => manager.Configure(42, WindowEdgeControllerTests.Options(), () => true)); Assert.Equal(queries, factory.Queries);
    }
    [Fact]
    public void Disable_of_an_unowned_window_is_a_noop_and_shutdown_closes_the_admission_gate()
    {
        var factory = new Factory(); var manager = new WindowEdgeManager(factory, _ => { });
        var result = manager.Configure(42, WindowEdgeControllerTests.Options() with { Action = "disable" }, () => false);
        Assert.True(result.Success); Assert.False((bool)result.Outputs["isEdgeAutoHideEnabled"]); Assert.Equal(0, factory.Opens);
        manager.Dispose(); manager.Dispose(); Assert.Throws<ObjectDisposedException>(() => manager.Configure(42, WindowEdgeControllerTests.Options(), () => false));
    }
    [Fact]
    public void Shutdown_reveals_hidden_windows_before_releasing_their_ownership()
    {
        var factory = new Factory(); var errors = new List<string>(); var manager = new WindowEdgeManager(factory, errors.Add);
        try {
            manager.Configure(42, WindowEdgeControllerTests.Options(), () => false);
            factory.Session.Position(new(0, 100, 200, 300)); factory.Session.State = factory.Session.State! with { Cursor = new(500, 400) };
            Assert.True(SpinWait.SpinUntil(() => factory.Session.HiddenRecord && factory.Session.State!.Bounds.Left < 0, 3000));
        } finally { manager.Dispose(); }
        Assert.True(factory.Session.Released); Assert.True(factory.Session.ReleaseRestored); Assert.Equal(factory.Session.Saved, factory.Session.State!.Bounds); Assert.False(factory.Session.State.Topmost); Assert.Empty(errors);
    }
    [Fact]
    public void Production_manager_factory_refuses_real_desktop_control_in_the_test_host()
        => Assert.Throws<InvalidOperationException>(() => WindowEdgeManager.Create(_ => { }));
    [Fact]
    public void A_disable_reports_a_recovery_failure_even_if_later_cleanup_makes_the_window_visible()
    {
        var factory = new Factory(); var errors = new System.Collections.Concurrent.ConcurrentQueue<string>(); using var manager = new WindowEdgeManager(factory, errors.Enqueue);
        manager.Configure(42, WindowEdgeControllerTests.Options(), () => false); int remaining = 1;
        factory.Session.VisualChange = () => { if (Interlocked.Exchange(ref remaining, 0) == 1) throw new InvalidOperationException("original region lost"); };
        var result = manager.Configure(42, WindowEdgeControllerTests.Options() with { Action = "disable" }, () => false);
        Assert.False(result.Success); Assert.False((bool)result.Outputs["isEdgeAutoHideEnabled"]); Assert.Equal("original region lost", result.Error);
        Assert.True(factory.Session.Released); Assert.True(factory.Session.ReleaseRestored); Assert.Contains("original region lost", Assert.Single(errors));
    }
    [Fact]
    public void A_background_read_failure_stops_and_recovers_the_session_and_reports_it_once()
    {
        var factory = new Factory(); var errors = new System.Collections.Concurrent.ConcurrentQueue<string>(); using var manager = new WindowEdgeManager(factory, errors.Enqueue);
        manager.Configure(42, WindowEdgeControllerTests.Options(), () => false); int remaining = 1;
        factory.Session.Reading = () => { if (Interlocked.Exchange(ref remaining, 0) == 1) throw new InvalidOperationException("read failed"); };
        Assert.True(SpinWait.SpinUntil(() => factory.Session.Released, 3000)); Assert.True(factory.Session.ReleaseRestored); Assert.Contains("read failed", Assert.Single(errors));
    }
}
