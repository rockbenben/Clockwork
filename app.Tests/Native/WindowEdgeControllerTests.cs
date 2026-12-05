using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class WindowEdgeControllerTests
{
    internal static readonly WindowEdgeMonitor Monitor = new(1, new(0, 0, 1000, 800), new(0, 0, 1000, 760));
    internal static ActionWindowEdgeOptions Options(string edge = "auto", int delay = 100, int reveal = 4) => new("enable", edge, reveal, delay, ActionWindowEdge.Border("none"));
    internal sealed class Session : IWindowEdgeSession
    {
        internal volatile WindowEdgeSnapshot? State = new(new(100, 100, 300, 300), new(100, 100, 300, 300), Monitor) { Cursor = new(150, 150) };
        internal readonly List<ActionWindowRect> Moves = []; internal readonly List<bool> Visuals = [];
        internal readonly List<ActionWindowRect?> Clips = [];
        internal bool HiddenRecord, Released, ReleaseRestored, Async, OriginalTopmost;
        internal Action? Reading;
        internal Action? VisualChange;
        internal int OwnerThread, ReleaseThread;
        internal ActionWindowRect? Saved;
        public WindowEdgeSnapshot? Read(ActionWindowRect? hint) { Reading?.Invoke(); return State; }
        public void Remember(ActionWindowRect shown, bool hidden) { Saved = shown; HiddenRecord = hidden; }
        public void Move(ActionWindowRect bounds, WindowEdgeSnapshot state, ActionWindowRect? clip)
        {
            Moves.Add(bounds); Clips.Add(clip); if (!Async) {
                long dx = (long)bounds.Left - state.Bounds.Left, dy = (long)bounds.Top - state.Bounds.Top;
                State = state with { Bounds = state.Minimized || state.Maximized ? state.Bounds : bounds, NormalBounds = bounds,
                    Frame = state.Minimized || state.Maximized ? state.Frame : new(checked((int)(state.Frame.Left + dx)), checked((int)(state.Frame.Top + dy)), checked((int)(state.Frame.Right + dx)), checked((int)(state.Frame.Bottom + dy))) };
            }
        }
        public void Visual(bool docked, ActionWindowBorder border) { Visuals.Add(docked); if (State != null) State = State with { Topmost = docked || OriginalTopmost }; VisualChange?.Invoke(); }
        public bool Restored(WindowEdgeSnapshot state) => state.Topmost == OriginalTopmost;
        public void Release(bool restored) { Released = true; ReleaseRestored = restored; ReleaseThread = Environment.CurrentManagedThreadId; }
        internal void Position(ActionWindowRect r) { State = State! with { Bounds = r, Frame = r, NormalBounds = r }; }
    }
    internal static WindowEdgeController Dock(Session source, string edge = "left", int dpi = 96)
    {
        source.State = source.State! with { Dpi = (uint)dpi };
        var controller = new WindowEdgeController(source, Options(edge));
        source.Position(edge switch { "left" => new(0, 100, 200, 300), "right" => new(800, 100, 1000, 300), "top" => new(100, 0, 300, 200), _ => new(100, 560, 300, 760) });
        controller.Tick(0); Assert.Equal(edge, controller.Dock); return controller;
    }
    [Theory]
    [InlineData("left", 0, 100, 4, 300)] [InlineData("right", 996, 100, 1000, 300)]
    [InlineData("top", 100, 0, 300, 4)] [InlineData("bottom", 100, 756, 300, 760)]
    public void Hiding_clips_to_the_work_area_strip_and_stopping_requests_full_restoration(string edge, int left, int top, int right, int bottom)
    {
        var source = new Session(); var controller = Dock(source, edge);
        source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101); controller.Tick(102);
        Assert.Equal(new(left, top, right, bottom), source.Clips.Single());
        controller.Stop(); controller.Tick(103); controller.Tick(104); Assert.True(controller.Done); Assert.Null(source.Clips.Last());
    }
    [Fact]
    public void A_window_without_overlap_cannot_dock_to_an_edge_extension()
    {
        Assert.Null(WindowEdgeController.FindEdge(new(0, -200, 200, -10), Monitor, [Monitor], "left", 8));
        Assert.Null(WindowEdgeController.FindEdge(new(1100, 0, 1300, 200), Monitor, [Monitor], "top", 8));
    }
    [Theory]
    [InlineData("left", -196, 100)] [InlineData("right", 996, 100)] [InlineData("top", 100, -196)] [InlineData("bottom", 100, 756)]
    public void All_edges_hide_after_the_full_leave_delay_and_reveal_near_the_retained_strip(string edge, int x, int y)
    {
        var source = new Session(); var controller = Dock(source, edge); var shown = controller.Shown;
        source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(100); Assert.Empty(source.Moves);
        controller.Tick(101); Assert.Equal(x, source.Moves.Last().Left); Assert.Equal(y, source.Moves.Last().Top); Assert.True(source.HiddenRecord);
        controller.Tick(102); Assert.True(controller.Hidden);
        source.State = source.State! with { Cursor = edge switch { "left" => new(1, 150), "right" => new(999, 150), "top" => new(150, 1), _ => new(150, 759) } };
        controller.Tick(103); controller.Tick(104); Assert.False(controller.Hidden); Assert.Equal(shown, source.State.Bounds); Assert.False(source.HiddenRecord);
    }
    [Fact]
    public void Enabling_arms_without_changing_z_order_until_the_window_moves_to_an_edge()
    {
        var source = new Session(); var controller = new WindowEdgeController(source, Options()); controller.Tick(0); controller.Tick(10000);
        Assert.Null(controller.Dock); Assert.Empty(source.Moves); Assert.Empty(source.Visuals);
    }
    [Fact]
    public void Pointer_return_resets_the_delay_and_dragging_never_hides_the_window()
    {
        var source = new Session(); var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1);
        source.State = source.State with { Cursor = new(50, 150) }; controller.Tick(90); source.State = source.State with { Cursor = new(500, 400) }; controller.Tick(100); controller.Tick(199); Assert.Empty(source.Moves);
        source.State = source.State with { Dragging = true }; controller.Tick(1000); Assert.Null(controller.Dock); Assert.Empty(source.Moves);
        source.State = source.State with { Dragging = false }; controller.Tick(1100); Assert.Equal("left", controller.Dock);
    }
    [Theory]
    [InlineData(96, 4)] [InlineData(144, 6)] [InlineData(192, 8)]
    public void Reveal_width_uses_the_actual_window_dpi_and_visible_frame_offsets(int dpi, int pixels)
    {
        var source = new Session(); var controller = Dock(source, dpi: dpi); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101);
        Assert.Equal(-200 + pixels, source.Moves.Last().Left);
        Assert.Equal(new(-208 + pixels, 92, 8 + pixels, 308), WindowEdgeController.Hide(new(-8, 92, 208, 308), new(0, 100, 200, 300), Monitor.Work, "left", pixels));
    }
    [Fact]
    public void Shared_monitor_seams_are_excluded_and_fixed_edges_do_not_choose_another_side()
    {
        var neighbor = new WindowEdgeMonitor(2, new(-1000, 0, 0, 800), new(-1000, 0, 0, 800));
        Assert.Null(WindowEdgeController.FindEdge(new(0, 100, 200, 300), Monitor, [Monitor, neighbor], "left", 8));
        Assert.Equal("left", WindowEdgeController.FindEdge(new(0, 100, 200, 300), Monitor, [Monitor], "auto", 8));
        Assert.Null(WindowEdgeController.FindEdge(new(0, 100, 200, 300), Monitor, [Monitor], "right", 8));
    }
    [Fact]
    public void Maximizing_a_hidden_window_restores_its_normal_position_then_pauses_and_resumes_after_restore()
    {
        var source = new Session(); var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101); controller.Tick(102); var shown = controller.Shown;
        source.State = source.State! with { Bounds = Monitor.Work, Frame = Monitor.Work, Maximized = true }; controller.Tick(103); controller.Tick(104);
        Assert.Equal(shown, source.State.NormalBounds); Assert.False(source.State.Topmost); Assert.False(controller.Hidden);
        source.State = source.State with { Bounds = shown, Frame = shown, Maximized = false }; controller.Tick(105); Assert.True(source.State.Topmost); Assert.Equal("left", controller.Dock);
    }
    [Fact]
    public void Stop_restores_the_last_visible_location_before_releasing_and_a_lost_target_is_never_moved()
    {
        var source = new Session(); var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101); controller.Tick(102);
        controller.Stop(); controller.Tick(103); controller.Tick(104); Assert.True(controller.Done); Assert.Equal(controller.Shown, source.State!.Bounds); Assert.False(source.State.Topmost);
        source = new(); controller = Dock(source); source.State = null; controller.Tick(1); Assert.True(controller.Done); Assert.Empty(source.Moves);
    }
    [Fact]
    public void A_move_is_not_assumed_complete_and_a_stalled_target_enters_recovery_instead_of_repeated_hiding()
    {
        var source = new Session { Async = true }; var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101);
        controller.Tick(500); Assert.False(controller.Hidden); Assert.Single(source.Moves); Assert.Throws<InvalidOperationException>(() => controller.Tick(2101));
        controller.Stop(); controller.Tick(2102); Assert.Equal(controller.Shown, source.Moves.Last()); Assert.False(source.State.Topmost);
    }
    [Fact]
    public void A_dpi_or_work_area_change_wakes_the_window_and_rearms_it()
    {
        var source = new Session(); var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101); controller.Tick(102);
        source.State = source.State! with { Dpi = 144 }; controller.Tick(103); controller.Tick(104); Assert.Null(controller.Dock); Assert.False(controller.Hidden); Assert.Equal(controller.Shown, source.State.Bounds);
    }
    [Fact]
    public void Repeated_enable_with_the_same_settings_does_not_wake_an_already_hidden_window()
    {
        var source = new Session(); var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101); controller.Tick(102);
        controller.Update(Options("left") with { Action = "enable" }); controller.Tick(103); Assert.True(controller.Hidden); Assert.Single(source.Moves);
    }
    [Fact]
    public void Activation_wakes_a_hidden_window_but_existing_keyboard_focus_does_not_create_a_hide_reveal_loop()
    {
        var source = new Session(); var controller = Dock(source); source.State = source.State! with { Cursor = new(500, 400) }; controller.Tick(1); controller.Tick(101); controller.Tick(102);
        source.State = source.State with { Foreground = true }; controller.Tick(103); controller.Tick(104); Assert.False(controller.Hidden);
        controller.Tick(105); controller.Tick(205); controller.Tick(206); Assert.True(controller.Hidden); controller.Tick(207); Assert.True(controller.Hidden);
    }
    [Fact]
    public void An_originally_topmost_window_keeps_its_original_state_when_stopped()
    {
        var source = new Session { OriginalTopmost = true }; source.State = source.State! with { Topmost = true }; var controller = Dock(source);
        controller.Stop(); controller.Tick(1); Assert.True(controller.Done); Assert.True(source.State.Topmost);
    }
}
