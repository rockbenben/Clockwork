using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class WindowSimilarSourceTests
{
    private static ActionWindowProbeTests.Native Native()
    {
        var native = new ActionWindowProbeTests.Native(); native.Windows[43] = ActionWindowWaitTests.Window() with { Handle = 43 }; native.Windows[44] = ActionWindowWaitTests.Window() with { Handle = 44 }; return native;
    }
    [Fact]
    public void Enumeration_leases_each_candidate_before_metadata_and_releases_unrelated_windows_immediately()
    {
        var native = Native(); var data = new Dictionary<long, WindowSimilarSnapshot> { [42] = WindowSimilarOperationsTests.Window(42), [43] = WindowSimilarOperationsTests.Window(43), [44] = WindowSimilarOperationsTests.Window(44, image: "C:\\Other.exe") };
        var source = new WindowSimilarSource(native, h => { Assert.Contains(native.Marks, p => p.Handle == h); return data.GetValueOrDefault(h); }, visit => {
            visit(43); Assert.Contains(native.Marks, p => p.Handle == 43); visit(44); Assert.DoesNotContain(native.Marks, p => p.Handle == 44); visit(42);
        });
        var reference = source.Acquire(42); var captured = source.Capture(reference, () => false);
        Assert.Equal(new long[] { 43, 42 }, captured.Select(t => t.Snapshot.Handle)); foreach (var t in captured) t.Dispose(); reference.Dispose(); Assert.Empty(native.Marks);
    }
    [Fact]
    public void A_reused_handle_with_the_same_pid_thread_and_metadata_loses_its_original_marker()
    {
        var native = Native(); var source = new WindowSimilarSource(native, h => WindowSimilarOperationsTests.Window(h), visit => visit(43));
        using var reference = source.Acquire(42); var captured = source.Capture(reference, () => false); var candidate = Assert.Single(captured);
        native.Marks.RemoveWhere(p => p.Handle == 43); Assert.Null(candidate.Current()); candidate.Dispose(); Assert.NotNull(reference.Current());
    }
    [Fact]
    public void Reused_reference_is_not_reacquired_as_a_new_window_during_enumeration()
    {
        var native = Native(); var source = new WindowSimilarSource(native, h => WindowSimilarOperationsTests.Window(h), visit => { native.Reuse(); visit(42); visit(43); });
        using var reference = source.Acquire(42); var captured = source.Capture(reference, () => false);
        Assert.Equal(43L, Assert.Single(captured).Snapshot.Handle); foreach (var candidate in captured) candidate.Dispose(); Assert.Null(reference.Current());
    }
    [Fact]
    public void A_known_matching_permission_failure_is_retained_without_an_unleased_operation()
    {
        var native = Native(); var source = new WindowSimilarSource(native, h => WindowSimilarOperationsTests.Window(h), visit => { native.Denied = true; visit(43); });
        using var reference = source.Acquire(42); var captured = source.Capture(reference, () => false); var target = Assert.Single(captured);
        var error = Assert.Throws<ActionWindowTargetException>(() => target.Current()); Assert.IsType<UnauthorizedAccessException>(error.InnerException); target.Dispose(); Assert.DoesNotContain(native.Marks, p => p.Handle == 43);
    }
    [Fact]
    public void Interrupted_enumeration_releases_all_captured_candidates_before_propagating()
    {
        var native = Native(); var source = new WindowSimilarSource(native, h => WindowSimilarOperationsTests.Window(h), visit => { visit(43); throw new InvalidOperationException("enumeration failed"); });
        using var reference = source.Acquire(42); var error = Assert.Throws<InvalidOperationException>(() => source.Capture(reference, () => false)); Assert.Equal("enumeration failed", error.Message);
        Assert.DoesNotContain(native.Marks, p => p.Handle == 43); Assert.NotNull(reference.Current());
    }
    [Fact]
    public void Production_enumeration_is_rejected_by_the_test_host_before_touching_foreign_windows()
    {
        var native = Native(); var source = new WindowSimilarSource(native, h => WindowSimilarOperationsTests.Window(h)); using var reference = source.Acquire(42);
        Assert.Throws<InvalidOperationException>(() => source.Capture(reference, () => false));
    }
    [Fact]
    public void Every_other_target_is_released_even_if_one_cleanup_fails_and_counters_are_retained()
    {
        int released = 0; var source = new CleanupSource(() => released++); var native = new WindowSimilarOperationsTests.Native();
        var result = ActionWindowOperations.Execute(new("closeSimilar", 10), () => new WindowOperationsNative(native, source), () => false);
        Assert.False(result.Success); Assert.Contains("cleanup failed", result.Error); Assert.Equal(3L, result.Outputs["requestedCount"]); Assert.Equal(2, released);
    }
    private sealed class CleanupSource(Action released) : IWindowSimilarSource
    {
        public WindowSimilarTarget Acquire(long handle) => new(WindowSimilarOperationsTests.Window(handle), () => WindowSimilarOperationsTests.Window(handle));
        public IReadOnlyList<WindowSimilarTarget> Capture(WindowSimilarTarget reference, Func<bool> cancelled) => [
            new(WindowSimilarOperationsTests.Window(10), () => WindowSimilarOperationsTests.Window(10), () => throw new InvalidOperationException("cleanup failed")),
            new(WindowSimilarOperationsTests.Window(20), () => WindowSimilarOperationsTests.Window(20), released),
            new(WindowSimilarOperationsTests.Window(30), () => WindowSimilarOperationsTests.Window(30), released)];
    }
}
