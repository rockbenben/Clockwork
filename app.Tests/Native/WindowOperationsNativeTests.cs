using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class WindowOperationsNativeTests
{
    internal sealed class Api : IWindowOperationNative
    {
        public readonly ActionWindowProbeTests.Native Lease = new(); public IWindowWaitNative Identity => Lease;
        public readonly List<string> Calls = []; public bool IsTop, IsMax, IsMin; public Action? DuringRead; public Func<bool>? DeferredActivation;
        public ActionWindowRect? Moved; public byte Opacity = 128; public ActionWindowBorder? Color; public int ForegroundReads;
        public long Foreground() { ForegroundReads++; return 42; }
        public ActionWindowRect Bounds(long h) { DuringRead?.Invoke(); return new(0, 0, 200, 100); }
        public ActionWindowRect WorkArea(long h) { DuringRead?.Invoke(); return new(-1000, 40, 0, 1040); }
        public bool Topmost(long h) { DuringRead?.Invoke(); return IsTop; }
        public bool Maximized(long h) { DuringRead?.Invoke(); return IsMax; }
        public bool Minimized(long h) => IsMin;
        public byte Alpha(long h) { DuringRead?.Invoke(); return Opacity; }
        public void Move(long h, ActionWindowRect rect) { Calls.Add("move"); Moved = rect; }
        public void Top(long h, bool on) { Calls.Add("top"); IsTop = on; }
        public void Bottom(long h) => Calls.Add("bottom");
        public void Show(long h, int cmd) => Calls.Add("show:" + cmd);
        public bool Activate(long h, Func<bool> current) { DeferredActivation = current; Calls.Add("activate"); return current(); }
        public void Close(long h) => Calls.Add("close");
        public void Kill(long h, Action check) { check(); Calls.Add("kill"); }
        public void Transparency(long h, byte alpha, Action check) { check(); Calls.Add("alpha"); Opacity = alpha; }
        public void Border(long h, ActionWindowBorder color, Action check) { check(); Calls.Add("border"); Color = color; }
    }
    private static ActionModuleResult Run(ActionWindowOperationCommand command, Api api, Func<bool>? cancel = null)
        => ActionWindowOperations.Execute(command, () => new WindowOperationsNative(api), cancel ?? (() => false));
    [Fact]
    public void Foreground_is_resolved_once_while_explicit_handles_never_recapture_it()
    {
        var api = new Api(); Assert.True(Run(new("close", 0), api).Success); Assert.Equal(1, api.ForegroundReads); Assert.Empty(api.Lease.Marks); Assert.Equal(1, api.Lease.Removes);
        api = new(); Assert.True(Run(new("close", 42), api).Success); Assert.Equal(0, api.ForegroundReads);
    }
    [Theory]
    [InlineData("move")] [InlineData("move_ex")] [InlineData("toggleTopMost")] [InlineData("show")] [InlineData("set_trans")]
    public void Handle_reuse_after_read_prevents_the_mutation(string mode)
    {
        var api = new Api(); api.DuringRead = api.Lease.Reuse;
        var command = new ActionWindowOperationCommand(mode, 42) { ShowCommand = "TOGGLE_MAXIMIZE", Area = ActionWindowOperations.ParseArea("0,0,50%,100%"), Width = -1, Height = -1 };
        var result = Run(command, api); Assert.False(result.Success); Assert.Empty(api.Calls); Assert.Empty(api.Lease.Marks);
    }
    [Fact]
    public void Permission_and_cleanup_errors_are_reported_without_a_weaker_identity_fallback()
    {
        var api = new Api(); api.Lease.Denied = true; Assert.False(Run(new("close", 42), api).Success); Assert.Empty(api.Calls);
        api = new(); api.Lease.FailRemove = true; var result = Run(new("close", 42), api); Assert.False(result.Success); Assert.Contains("cleanup failed", result.Error);
    }
    [Fact]
    public void Toggle_reports_final_topmost_state_and_all_z_changes_remain_explicit()
    {
        var api = new Api(); Assert.True((bool)Run(new("toggleTopMost", 42), api).Outputs["isTopmost"]);
        Assert.False((bool)Run(new("toggleTopMost", 42), api).Outputs["isTopmost"]);
        Assert.True(Run(new("setTopmost", 42), api).Success); Assert.True(api.IsTop);
        Assert.True(Run(new("removeTopmost", 42), api).Success); Assert.False(api.IsTop);
        Assert.True(Run(new("setBottom", 42), api).Success); Assert.Equal("bottom", api.Calls.Last());
    }
    [Fact]
    public void Show_toggle_and_foreground_restore_are_separate_requests_with_late_identity_guard()
    {
        var api = new Api { IsMax = true }; Assert.True(Run(new("show", 42) { ShowCommand = "TOGGLE_MAXIMIZE" }, api).Success); Assert.Equal("show:9", api.Calls.Last());
        api.IsMax = false; Assert.True(Run(new("show", 42) { ShowCommand = "TOGGLE_MAXIMIZE" }, api).Success); Assert.Equal("show:3", api.Calls.Last());
        api.IsMin = true; Assert.True(Run(new("SET_FOREGROUND", 42), api).Success); Assert.Equal(new[] { "show:9", "activate" }, api.Calls.TakeLast(2));
        Assert.NotNull(api.DeferredActivation); Assert.False(api.DeferredActivation());
    }
    [Fact]
    public void Geometry_and_color_commands_use_typed_normalized_values()
    {
        var api = new Api(); Assert.True(Run(new("move", 42) { X = -500, Y = 30, Width = -1, Height = 250 }, api).Success); Assert.Equal(new(-500, 30, -300, 280), api.Moved);
        Assert.True(Run(new("move_ex", 42) { Area = ActionWindowOperations.ParseArea("50%,0%,100%,100%") }, api).Success); Assert.Equal(new(-500, 40, 0, 1040), api.Moved);
        Assert.True(Run(new("set_trans", 42) { Alpha = ActionWindowOperations.ParseAlpha("-30") }, api).Success); Assert.Equal(98, api.Opacity);
        var color = ActionWindowOperations.ParseBorder("#ff112233"); Assert.True(Run(new("setBorderColor", 42) { Border = color }, api).Success); Assert.Equal(color, api.Color);
    }
    [Fact]
    public void Cancellation_between_read_and_mutation_leaves_no_output_or_marker()
    {
        var api = new Api(); bool stop = false; api.DuringRead = () => stop = true;
        Assert.Throws<OperationCanceledException>(() => Run(new("move", 42), api, () => stop)); Assert.Empty(api.Calls); Assert.Empty(api.Lease.Marks);
    }
    [Fact]
    public void Production_factory_and_stale_foreground_requests_are_guarded_before_native_io()
    {
        Assert.Throws<InvalidOperationException>(WindowOperationsNative.Create);
        Assert.False(ForegroundNudge.Activate(42, isCurrent: () => false));
    }
}
