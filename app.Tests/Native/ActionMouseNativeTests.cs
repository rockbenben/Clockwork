using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionMouseNativeTests
{
    private sealed class Platform : IActionMousePlatform
    {
        internal ActionMousePoint Position;
        internal bool Lock = true, Held, Clamp;
        internal int Exits, Moves, Clicks, Releases;
        internal uint Accepted = 2;
        internal uint ButtonAccepted = 1, WheelAccepted = 1;
        internal int LastKey, LastButton;
        internal readonly List<string> Events = [];
        internal Action? OnButton, OnWheel;
        internal readonly Queue<uint> ReleaseResults = new([1]);
        internal Action? OnClick;
        public ActionMouseSnapshot Current() => new(Position, "Arrow");
        public ActionMousePoint PrimarySize() => new(1920, 1080);
        public ActionWindowRect Window(long handle) { Events.Add($"window:{handle}"); return new(-1000, 100, -200, 700); }
        public void Modifier(ushort key, bool down) { Events.Add($"modifier:{key}:{down}"); }
        public bool Enter(Func<bool> cancelled) => Lock;
        public void Exit() => Exits++;
        public void Move(ActionMousePoint point) { Moves++; Position = Clamp ? new(10, 10) : point; }
        public bool IsDown(int key) { LastKey = key; return Held; }
        public uint Click(int button, int count) { LastButton = button; Clicks++; OnClick?.Invoke(); return Accepted; }
        public uint Release(int button) { Releases++; return ReleaseResults.Dequeue(); }
        public uint Button(int button, bool down) { Events.Add($"button:{button}:{down}"); OnButton?.Invoke(); return ButtonAccepted; }
        public uint Wheel(int direction, bool horizontal) { Events.Add($"wheel:{direction}:{horizontal}"); OnWheel?.Invoke(); return WheelAccepted; }
    }
    [Fact]
    public void Native_factory_and_direct_release_refuse_the_test_host()
    {
        Assert.Throws<InvalidOperationException>(() => ActionMouseNative.Create(() => false)); Assert.Equal(0u, Win32.ReleaseMouseButton(1));
    }
    [Fact]
    public void Clamped_destination_is_a_failure_and_always_releases_the_lock()
    {
        var api = new Platform { Clamp = true }; var native = new ActionMouseNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => native.Move(new(-100, 20))); Assert.Equal(1, api.Exits); Assert.Equal(0, api.Clicks);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Held_button_or_unavailable_lock_never_sends_a_click(bool held)
    {
        var api = new Platform { Held = held, Lock = held }; var native = new ActionMouseNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => native.Click("left", 1)); Assert.Equal(0, api.Clicks); Assert.Equal(held ? 1 : 0, api.Exits);
    }
    [Fact]
    public void Pointer_changed_after_moving_prevents_the_following_click()
    {
        var api = new Platform(); var native = new ActionMouseNative(api, () => false);
        native.Move(new(50, 60)); api.Position = new(80, 90);
        Assert.Throws<InvalidOperationException>(() => native.Click("left", 1)); Assert.Equal(0, api.Clicks); Assert.Equal(2, api.Exits);
    }
    [Theory] [InlineData(0u, 0)] [InlineData(1u, 1)] [InlineData(2u, 0)] [InlineData(3u, 1)]
    public void Partial_batches_release_an_accepted_down_without_claiming_success(uint accepted, int releases)
    {
        var api = new Platform { Accepted = accepted }; var native = new ActionMouseNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => native.Click("left", 2)); Assert.Equal(releases, api.Releases); Assert.Equal(1, api.Exits);
    }
    [Fact]
    public void Cleanup_failure_remains_visible_even_if_cancellation_arrives_after_the_down()
    {
        bool cancelled = false; var api = new Platform { Accepted = 1, OnClick = () => cancelled = true }; api.ReleaseResults.Clear(); api.ReleaseResults.Enqueue(0); api.ReleaseResults.Enqueue(0);
        var native = new ActionMouseNative(api, () => cancelled);
        var failure = Assert.Throws<ActionKeyInputCleanupException>(() => ActionMouse.Execute(new("moveTo", 10, 20, ExtAction: "left"), null, () => native, _ => true, () => cancelled));
        Assert.NotEmpty(failure.Message); Assert.Equal(2, api.Releases); Assert.Equal(2, api.Exits);
    }
    [Theory] [InlineData(32512, "Arrow")] [InlineData(32513, "IBeam")] [InlineData(32649, "Hand")] [InlineData(32646, "SizeAll")] [InlineData(32644, "SizeWE")] [InlineData(32645, "SizeNS")] [InlineData(32643, "SizeNESW")] [InlineData(32642, "SizeNWSE")] [InlineData(32514, "Wait")] [InlineData(32650, "Appstarting")]
    public void Standard_cursor_handles_use_target_names(int id, string name)
        => Assert.Equal(name, ActionMouseNative.CursorName((nint)(id + 1000), value => (nint)(value + 1000)));
    [Theory] [InlineData(0)] [InlineData(-1)] [InlineData(456789)]
    public void Unknown_cursor_handles_are_invariant_numbers(long handle)
        => Assert.Equal(handle.ToString(System.Globalization.CultureInfo.InvariantCulture), ActionMouseNative.CursorName((nint)handle, _ => 0));
    [Theory] [InlineData("left", 1, 1)] [InlineData("right", 2, 2)] [InlineData("middle", 3, 4)] [InlineData("x1", 4, 5)] [InlineData("x2", 5, 6)]
    public void Five_button_names_preserve_native_identity_and_physical_down_checks(string button, int code, int key)
    {
        var api = new Platform(); var native = new ActionMouseNative(api, () => false);
        native.Click(button, 1); Assert.Equal(code, api.LastButton); Assert.Equal(key, api.LastKey);
        native.Button(button, true); native.Button(button, false);
        Assert.Equal(new[] { $"button:{code}:True", $"button:{code}:False" }, api.Events); Assert.Equal(3, api.Exits);
    }
    [Fact]
    public void Raw_down_is_not_automatically_released_when_cancellation_arrives()
    {
        bool cancelled = false; var api = new Platform { OnButton = () => cancelled = true }; var native = new ActionMouseNative(api, () => cancelled);
        Assert.Throws<OperationCanceledException>(() => ActionMouse.Execute(new("down", Button: "x1"), null, () => native, _ => true, () => cancelled));
        Assert.Equal(new[] { "button:4:True" }, api.Events); Assert.Equal(0, api.Releases); Assert.Equal(1, api.Exits);
    }
    [Fact]
    public void Wheel_counts_emit_individual_signed_clicks_with_horizontal_axis_first()
    {
        var api = new Platform(); new ActionMouseNative(api, () => false).Scroll(2, -3);
        Assert.Equal(new[] { "wheel:1:True", "wheel:1:True", "wheel:-1:False", "wheel:-1:False", "wheel:-1:False" }, api.Events); Assert.Equal(5, api.Exits);
    }
    [Theory] [InlineData(long.MinValue)] [InlineData(long.MaxValue)]
    public void Extreme_wheel_counts_remain_cancellable_without_overflowing(long count)
    {
        bool cancelled = false; var api = new Platform(); api.OnWheel = () => { if (api.Events.Count == 2) cancelled = true; };
        Assert.Throws<OperationCanceledException>(() => new ActionMouseNative(api, () => cancelled).Scroll(count, 1));
        Assert.Equal(2, api.Events.Count); Assert.Equal(2, api.Exits); Assert.All(api.Events, value => Assert.Equal($"wheel:{Math.Sign(count)}:True", value));
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Rejected_button_or_wheel_stops_at_the_first_native_failure(bool button)
    {
        var api = new Platform { ButtonAccepted = 0, WheelAccepted = 0 }; var native = new ActionMouseNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => { if (button) native.Button("right", false); else native.Scroll(2, 2); });
        Assert.Single(api.Events); Assert.Equal(1, api.Exits);
    }
    [Theory] [InlineData(0, 1)] [InlineData(42, 0)]
    public void Window_bounds_reuse_the_existing_reader_without_activation_or_window_properties(long handle, int foregroundReads)
    {
        var api = new WindowOperationsNativeTests.Api(); api.Lease.Child = true;
        Assert.Equal(new(0, 0, 200, 100), ActionMouseNative.ReadWindow(api, handle, () => false));
        Assert.Equal(foregroundReads, api.ForegroundReads); Assert.Empty(api.Calls); Assert.Empty(api.Lease.Marks); Assert.Equal(0, api.Lease.MarkCalls);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Window_disappearance_or_process_replacement_during_bounds_read_fails(bool destroyed)
    {
        var api = new WindowOperationsNativeTests.Api(); api.DuringRead = () => { if (destroyed) api.Lease.Destroy(); else api.Lease.Process++; };
        Assert.Throws<InvalidOperationException>(() => ActionMouseNative.ReadWindow(api, 42, () => false)); Assert.Empty(api.Calls);
    }
    [Fact]
    public void Window_read_cancellation_before_or_after_bounds_avoids_other_work()
    {
        var api = new WindowOperationsNativeTests.Api(); Assert.Throws<OperationCanceledException>(() => ActionMouseNative.ReadWindow(api, 0, () => true)); Assert.Equal(0, api.ForegroundReads);
        bool cancelled = false; api.DuringRead = () => cancelled = true;
        Assert.Throws<OperationCanceledException>(() => ActionMouseNative.ReadWindow(api, 42, () => cancelled)); Assert.Empty(api.Calls);
    }
    [Theory] [InlineData(16, true)] [InlineData(16, false)] [InlineData(17, true)] [InlineData(17, false)]
    public void Modifier_host_delegates_to_key_operations_without_double_locking(int key, bool down)
    {
        var api = new Platform { Lock = false }; new ActionMouseNative(api, () => false).Modifier((ushort)key, down);
        Assert.Equal(new[] { $"modifier:{key}:{down}" }, api.Events); Assert.Equal(0, api.Exits);
    }
}
