using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class ActionWindowProbeTests
{
    internal sealed class Native : IWindowWaitNative
    {
        public readonly Dictionary<long, ActionWindowInfo> Windows = new() { [42] = ActionWindowWaitTests.Window() };
        public readonly HashSet<(long Handle, string Name)> Marks = [];
        public bool Child, Denied, FailRead, FailRemove;
        public uint Process = 10;
        public Action? DuringRead;
        public int MarkCalls, Reads, Enumerations, Removes;
        public long[] Enumerate(Func<bool> cancelled) { Enumerations++; return Windows.Keys.ToArray(); }
        public bool Exists(long handle) => Windows.ContainsKey(handle);
        public bool TopLevel(long handle) => !Child;
        public (uint Process, uint Thread) Identity(long handle) => (Process, 20);
        public void Mark(long handle, string name) { MarkCalls++; if (Denied) throw new UnauthorizedAccessException("denied"); Marks.Add((handle, name)); }
        public bool HasMark(long handle, string name) => Marks.Contains((handle, name));
        public void Unmark(long handle, string name) { Removes++; if (FailRemove) throw new InvalidOperationException("cleanup failed"); Marks.Remove((handle, name)); }
        public long Foreground() => 42;
        public ActionWindowInfo? Read(long handle, long foreground, Dictionary<uint, string> processNames, ActionWindowRequest request)
        {
            Reads++; DuringRead?.Invoke(); if (FailRead) throw new InvalidOperationException("read failed"); return Windows.GetValueOrDefault(handle);
        }
        public void Destroy() { Windows.Remove(42); Marks.RemoveWhere(p => p.Handle == 42); }
        public void Reuse() { Destroy(); Windows[42] = ActionWindowWaitTests.Window() with { Title = "new window" }; }
    }
    [Fact]
    public void Production_factory_refuses_foreign_window_access_in_a_test_host()
        => Assert.Throws<InvalidOperationException>(() => ActionWindowProbe.Create(ActionWindowWaitTests.Request()));
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void An_initial_missing_or_child_handle_is_invalid_without_marking(bool child)
    {
        var native = new Native { Child = child }; if (!child) native.Destroy();
        Assert.Throws<ActionWindowTargetException>(() => ActionWindowProbe.Create(ActionWindowWaitTests.Request(target: "handle"), native)); Assert.Equal(0, native.MarkCalls);
    }
    [Fact]
    public void Permission_denial_produces_invalidTarget_instead_of_weak_identity_fallback()
    {
        var native = new Native { Denied = true };
        var result = ActionWindowWait.Execute(ActionWindowWaitTests.Request(target: "handle"), r => ActionWindowProbe.Create(r, native), () => false, () => false, _ => true, () => 0);
        Assert.Equal("invalidTarget", result.Outputs["outcome"]); Assert.Contains("denied", result.Error); Assert.Empty(native.Marks);
    }
    [Fact]
    public void Concurrent_leases_own_distinct_markers_and_dispose_independently()
    {
        var native = new Native(); using var a = WindowWaitIdentity.Acquire(42, native); using var b = WindowWaitIdentity.Acquire(42, native);
        Assert.Equal(2, native.Marks.Count); a.Dispose(); Assert.Single(native.Marks); Assert.Equal(ActionWindowTargetState.Present, b.State);
        b.Dispose(); Assert.Empty(native.Marks); Assert.Equal(2, native.Removes);
    }
    [Fact]
    public void Reused_numeric_handle_in_the_same_process_and_thread_is_not_the_original_window()
    {
        var native = new Native(); using var a = WindowWaitIdentity.Acquire(42, native); native.Reuse();
        using var b = WindowWaitIdentity.Acquire(42, native); Assert.Equal(ActionWindowTargetState.Reused, a.State); Assert.Equal(ActionWindowTargetState.Present, b.State);
        a.Dispose(); Assert.Single(native.Marks); Assert.Equal(ActionWindowTargetState.Present, b.State);
    }
    [Fact]
    public void Destruction_during_read_discards_the_snapshot_and_reports_destroyed()
    {
        var native = new Native(); using var probe = ActionWindowProbe.Create(ActionWindowWaitTests.Request(target: "handle"), native);
        native.DuringRead = native.Destroy; native.FailRead = true;
        var scan = probe.Check(() => false); Assert.Empty(scan.Windows); Assert.Equal(ActionWindowTargetState.Destroyed, scan.TargetState);
        Assert.Equal(0, native.Enumerations);
    }
    [Fact]
    public void Reuse_during_read_does_not_publish_metadata_from_the_new_window()
    {
        var native = new Native(); using var probe = ActionWindowProbe.Create(ActionWindowWaitTests.Request(target: "handle"), native);
        native.DuringRead = native.Reuse;
        var scan = probe.Check(() => false); Assert.Empty(scan.Windows); Assert.Equal(ActionWindowTargetState.Reused, scan.TargetState);
    }
    [Fact]
    public void Changed_process_identity_invalidates_a_marker_even_if_it_remains_present()
    {
        var native = new Native(); using var lease = WindowWaitIdentity.Acquire(42, native); native.Process++;
        Assert.Equal(ActionWindowTargetState.Reused, lease.State);
    }
    [Fact]
    public void Query_mode_does_not_mark_windows_and_checks_cancellation_between_reads()
    {
        var native = new Native(); native.Windows[43] = ActionWindowWaitTests.Window(43); bool canceled = false;
        using var probe = ActionWindowProbe.Create(ActionWindowWaitTests.Request(), native); native.DuringRead = () => canceled = true;
        Assert.Throws<OperationCanceledException>(() => probe.Check(() => canceled)); Assert.Equal(1, native.Reads); Assert.Equal(0, native.MarkCalls);
    }
    [Fact]
    public void Cleanup_failure_is_reported_instead_of_hidden_by_a_matched_result()
    {
        var native = new Native { FailRemove = true };
        var result = ActionWindowWait.Execute(ActionWindowWaitTests.Request(target: "handle"), r => ActionWindowProbe.Create(r, native), () => false, () => false, _ => true, () => 0);
        Assert.Equal("error", result.Outputs["outcome"]); Assert.Contains("cleanup failed", result.Error); Assert.Equal(1, native.Removes);
    }
}
