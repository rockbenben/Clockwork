using System.ComponentModel;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class WindowSimilarOperationsTests
{
    internal static WindowSimilarSnapshot Window(long handle, uint pid = 10, string image = "C:\\Apps\\editor.exe", string name = "Main", string app = "", string content = "", bool visible = true, bool minimized = false, bool restoreMax = false)
        => new(handle, pid, 20, image, name, app, content, visible, minimized, restoreMax);
    internal sealed class Source : IWindowSimilarSource
    {
        public readonly Dictionary<long, WindowSimilarSnapshot> Windows = new() { [10] = Window(10), [20] = Window(20), [30] = Window(30) };
        public long[] Order = [30, 10, 20]; public int Acquired, Released, Reads; public Action<long>? DuringRead; public Action? AfterCapture;
        public readonly Dictionary<long, Exception> Failures = []; public readonly List<WindowSimilarTarget> Targets = [];
        public WindowSimilarTarget Acquire(long handle)
        {
            var snapshot = Windows[handle]; Acquired++;
            var target = new WindowSimilarTarget(snapshot, () => { Reads++; DuringRead?.Invoke(handle); return Windows.GetValueOrDefault(handle); }, () => Released++, Failures.GetValueOrDefault(handle));
            Targets.Add(target); return target;
        }
        public IReadOnlyList<WindowSimilarTarget> Capture(WindowSimilarTarget reference, Func<bool> cancelled)
        {
            var all = Order.Select(Acquire).ToArray(); AfterCapture?.Invoke(); return all;
        }
    }
    internal sealed class Native : IWindowOperationNative
    {
        public IWindowWaitNative Identity => throw new Exception("batch uses its own snapshot source");
        public readonly List<(long Handle, string Action)> Calls = []; public readonly Dictionary<long, Exception> Failures = [];
        public Func<bool>? Pending; public Action<long>? BeforeApply; public bool Activation = true; public long ForegroundHandle = 10; public int ForegroundReads;
        private void Apply(long handle, string action) { BeforeApply?.Invoke(handle); if (Failures.TryGetValue(handle, out var failure)) throw failure; Calls.Add((handle, action)); }
        public long Foreground() { ForegroundReads++; return ForegroundHandle; }
        public ActionWindowRect Bounds(long h) => throw new Exception("unused"); public ActionWindowRect WorkArea(long h) => throw new Exception("unused");
        public bool Topmost(long h) => throw new Exception("unused"); public bool Maximized(long h) => throw new Exception("unused"); public bool Minimized(long h) => throw new Exception("unused"); public byte Alpha(long h) => throw new Exception("unused");
        public void Move(long h, ActionWindowRect r) => throw new Exception("unused"); public void Top(long h, bool v) => throw new Exception("unused"); public void Bottom(long h) => throw new Exception("unused");
        public void Show(long h, int command) => Apply(h, "show:" + command); public void Close(long h) => Apply(h, "close");
        public bool Activate(long h, Func<bool> current) { Pending = current; Apply(h, "activate"); return Activation && current(); }
        public void Kill(long h, Action check) => throw new Exception("must not terminate"); public void Transparency(long h, byte a, Action c) => throw new Exception("unused"); public void Border(long h, ActionWindowBorder b, Action c) => throw new Exception("unused");
    }
    internal static ActionModuleResult Run(string mode, Source source, Native native, bool keep = false, string direction = "next", Func<bool>? cancelled = null, long handle = 10)
        => ActionWindowOperations.Execute(new(mode, handle) { KeepCurrent = keep, Direction = direction }, () => new WindowOperationsNative(native, source), cancelled ?? (() => false));
    [Theory]
    [InlineData("closeSimilar", 3, 0)] [InlineData("minimizeSimilar", 3, 0)] [InlineData("restoreSimilar", 0, 3)]
    public void Batch_counters_cover_every_matching_window_and_release_every_snapshot(string mode, long affected, long skipped)
    {
        var source = new Source(); var native = new Native(); var result = Run(mode, source, native);
        Assert.True(result.Success); Assert.True((bool)result.Outputs["isSuccess"]); Assert.Equal(3L, result.Outputs["matchedCount"]); Assert.Equal(skipped, result.Outputs["skippedCount"]);
        Assert.Equal(affected, result.Outputs[mode == "closeSimilar" ? "requestedCount" : "affectedCount"]); Assert.Equal(0L, result.Outputs[mode == "closeSimilar" ? "requestFailedCount" : "failedCount"]);
        Assert.Equal(source.Acquired, source.Released); Assert.All(source.Targets, t => Assert.Null(t.Current()));
    }
    [Fact]
    public void Close_keep_current_is_explicit_and_permission_denials_are_a_subset_of_request_failures()
    {
        var source = new Source(); var native = new Native(); native.Failures[20] = new Win32Exception(5); native.Failures[30] = new Win32Exception(1400);
        var result = Run("closeSimilar", source, native, keep: true);
        Assert.False(result.Success); Assert.Equal(3L, result.Outputs["matchedCount"]); Assert.Equal(0L, result.Outputs["requestedCount"]);
        Assert.Equal(2L, result.Outputs["requestFailedCount"]); Assert.Equal(1L, result.Outputs["permissionDeniedCount"]); Assert.Equal(1L, result.Outputs["skippedCount"]); Assert.Empty(native.Calls);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Partial_close_failure_keeps_successful_requests_and_does_not_stop_processing_the_snapshot(bool wrapped)
    {
        var source = new Source(); source.Failures[20] = wrapped ? new ActionWindowTargetException("identity denied", new Win32Exception(5)) : new COMException("permission", unchecked((int)0x80070005));
        var native = new Native(); var result = Run("closeSimilar", source, native);
        Assert.False(result.Success); Assert.Equal(2L, result.Outputs["requestedCount"]); Assert.Equal(1L, result.Outputs["requestFailedCount"]); Assert.Equal(1L, result.Outputs["permissionDeniedCount"]);
        Assert.Equal(new long[] { 10, 30 }, native.Calls.Select(c => c.Handle)); Assert.Equal(source.Acquired, source.Released);
    }
    [Theory]
    [InlineData("next", 20)] [InlineData("previous", 30)]
    public void Switch_ring_is_independent_of_enumeration_and_recent_activation_order(string direction, long expected)
    {
        var source = new Source(); var native = new Native(); var first = Run("switchSimilar", source, native, direction: direction);
        Assert.True(first.Success); Assert.Equal((expected, "activate"), native.Calls.Last()); Assert.Equal(1L, first.Outputs["skippedCount"]);
        source.Order = [20, 30, 10]; native.Calls.Clear(); Assert.True(Run("switchSimilar", source, native, direction: direction).Success); Assert.Equal((expected, "activate"), native.Calls.Last());
        Assert.NotNull(native.Pending); Assert.False(native.Pending()); Assert.Equal(source.Acquired, source.Released);
    }
    [Fact]
    public void Switching_skips_lost_or_changed_candidates_and_wraps_without_a_z_order_fallback()
    {
        var source = new Source(); source.AfterCapture = () => source.Windows[20] = source.Windows[20] with { ApplicationId = "a different app" };
        var native = new Native(); var result = Run("switchSimilar", source, native);
        Assert.True(result.Success); Assert.Equal((30L, "activate"), native.Calls.Last()); Assert.Equal(2L, result.Outputs["skippedCount"]);
    }
    [Fact]
    public void A_failed_activation_does_not_start_another_foreground_request()
    {
        var source = new Source(); var native = new Native { Activation = false }; var result = Run("switchSimilar", source, native);
        Assert.False(result.Success); Assert.Equal(new[] { (20L, "show:5"), (20L, "activate") }, native.Calls); Assert.False(native.Pending!());
    }
    [Fact]
    public void Restore_distinguishes_previous_maximized_and_normal_states_and_minimize_skips_existing_icons()
    {
        var source = new Source(); source.Windows[10] = source.Windows[10] with { Minimized = true, RestoreMaximized = true };
        source.Windows[20] = source.Windows[20] with { Minimized = true }; var native = new Native();
        var result = Run("restoreSimilar", source, native); Assert.True(result.Success); Assert.Equal(new[] { (10L, "show:3"), (20L, "show:9") }, native.Calls);
        Assert.Equal(2L, result.Outputs["affectedCount"]); Assert.Equal(1L, result.Outputs["skippedCount"]);
        native.Calls.Clear(); result = Run("minimizeSimilar", source, native); Assert.True(result.Success); Assert.Equal(new[] { (30L, "show:6") }, native.Calls); Assert.Equal(2L, result.Outputs["skippedCount"]);
    }
    [Theory]
    [InlineData("closed")] [InlineData("process")] [InlineData("thread")] [InlineData("class")] [InlineData("image")] [InlineData("app")] [InlineData("content")] [InlineData("hidden")]
    public void Every_mutable_window_identity_component_is_revalidated_before_a_close_request(string change)
    {
        var source = new Source(); source.AfterCapture = () => {
            var w = source.Windows[20]; if (change == "closed") { source.Windows.Remove(20); return; }
            source.Windows[20] = change switch { "process" => w with { Process = 99 }, "thread" => w with { Thread = 99 }, "class" => w with { Class = "Changed" },
                "image" => w with { Image = "C:\\Other\\editor.exe" }, "app" => w with { ApplicationId = "Changed" }, "content" => w with { ContentIdentity = "Changed" }, _ => w with { Visible = false } };
        };
        var native = new Native(); var result = Run("closeSimilar", source, native);
        Assert.True(result.Success); Assert.Equal(3L, result.Outputs["matchedCount"]); Assert.Equal(1L, result.Outputs["skippedCount"]); Assert.Equal(2L, result.Outputs["requestedCount"]); Assert.DoesNotContain(native.Calls, c => c.Handle == 20);
    }
    [Fact]
    public void An_app_id_change_during_the_last_read_cannot_reach_the_native_operation()
    {
        var source = new Source(); source.DuringRead = handle => { if (handle == 20) source.Windows[20] = source.Windows[20] with { ApplicationId = "changed during query" }; };
        var native = new Native(); var result = Run("closeSimilar", source, native);
        Assert.True(result.Success); Assert.Equal(1L, result.Outputs["skippedCount"]); Assert.DoesNotContain(native.Calls, c => c.Handle == 20);
    }
    [Fact]
    public void Cancellation_after_an_accepted_request_cleans_up_and_does_not_publish_partial_outputs()
    {
        var source = new Source(); bool stop = false; var native = new Native { BeforeApply = _ => stop = true };
        Assert.Throws<OperationCanceledException>(() => Run("closeSimilar", source, native, cancelled: () => stop)); Assert.Single(native.Calls); Assert.Equal(source.Acquired, source.Released);
    }
    [Fact]
    public void Empty_and_single_window_rings_are_successful_no_ops_and_do_not_reactivate_the_current_window()
    {
        var source = new Source { Order = [10] }; var native = new Native(); var result = Run("switchSimilar", source, native);
        Assert.True(result.Success); Assert.Equal(1L, result.Outputs["skippedCount"]); Assert.Empty(native.Calls);
        source.Order = []; result = Run("closeSimilar", source, native); Assert.True(result.Success); Assert.Equal(0L, result.Outputs["matchedCount"]);
    }
    [Fact]
    public void Explicit_handle_does_not_recapture_foreground_and_blank_handle_resolves_once()
    {
        var source = new Source(); var native = new Native(); Assert.True(Run("closeSimilar", source, native).Success); Assert.Equal(0, native.ForegroundReads);
        Assert.True(Run("closeSimilar", source, native, handle: 0).Success); Assert.Equal(1, native.ForegroundReads);
    }
    [Fact]
    public void Grouping_uses_full_image_class_and_app_identity_instead_of_title_or_process_basename()
    {
        var normal = Window(10); Assert.True(normal.Similar(Window(20, pid: 99, image: "c:\\apps\\EDITOR.EXE", name: "main")));
        Assert.False(normal.Similar(Window(20, image: "C:\\Other\\editor.exe"))); Assert.False(normal.Similar(Window(20, name: "Dialog")));
        Assert.False(Window(10, app: "app.one").Similar(Window(20, app: "app.two"))); Assert.True(Window(10, app: "app.one").Similar(Window(20, pid: 99, app: "app.one")));
    }
    [Fact]
    public void Explorer_browser_classes_share_a_group_but_desktop_and_taskbar_classes_do_not()
    {
        var explorer = Window(10, image: "C:\\Windows\\explorer.exe", name: "CabinetWClass");
        Assert.True(explorer.Similar(Window(20, pid: 99, image: "C:\\Windows\\explorer.exe", name: "ExploreWClass")));
        Assert.False(explorer.Similar(explorer with { Handle = 30, Class = "Shell_TrayWnd" })); Assert.False(explorer.Similar(explorer with { Handle = 40, Class = "Progman" }));
    }
    [Fact]
    public void Shared_hosts_require_app_or_content_identity_and_unidentified_runtimes_are_process_scoped()
    {
        var host = Window(10, image: "C:\\Windows\\ApplicationFrameHost.exe", content: "app:one");
        Assert.False(host.Similar(host with { Handle = 20, ContentIdentity = "app:two" })); Assert.True(host.Similar(host with { Handle = 20, Process = 99 }));
        Assert.False((host with { ContentIdentity = "" }).Similar(host with { Handle = 20, ContentIdentity = "" }));
        var runtime = Window(10, image: "C:\\Runtime\\dotnet.exe"); Assert.True(runtime.Similar(runtime with { Handle = 20 })); Assert.False(runtime.Similar(runtime with { Handle = 20, Process = 99 }));
        Assert.True((runtime with { ApplicationId = "one" }).Similar(runtime with { Handle = 20, Process = 99, ApplicationId = "one" }));
    }
}
