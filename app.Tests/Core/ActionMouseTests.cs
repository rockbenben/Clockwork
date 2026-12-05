using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionMouseTests
{
    internal sealed class Api : IActionMouse
    {
        internal ActionMousePoint Position = new(300, 400);
        internal readonly List<string> Calls = [];
        internal bool FailClick;
        internal Action? OnMove;
        internal Action? OnWindow, OnModifier;
        internal Exception? WindowError, ModifierError;
        internal ActionWindowRect Bounds = new(-1000, 100, -200, 700);
        public ActionMouseSnapshot Current() { Calls.Add("read"); return new(Position, "IBeam"); }
        public ActionMousePoint PrimarySize() => new(1920, 1080);
        public void Move(ActionMousePoint point) { Position = point; Calls.Add($"move:{point.X},{point.Y}"); OnMove?.Invoke(); }
        public void Click(string button, int count) { Calls.Add($"click:{button}:{count}"); if (FailClick) throw new InvalidOperationException("rejected"); }
        public void Button(string button, bool down) { Calls.Add($"button:{button}:{down}"); }
        public void Scroll(long horizontal, long vertical) { Calls.Add($"scroll:{horizontal}:{vertical}"); }
        public ActionWindowRect Window(long handle) { Calls.Add($"window:{handle}"); OnWindow?.Invoke(); if (WindowError != null) throw WindowError; return Bounds; }
        public void Modifier(ushort key, bool down) { Calls.Add($"modifier:{key}:{down}"); OnModifier?.Invoke(); if (ModifierError != null) throw ModifierError; }
    }
    internal static ActionProgramStep Step(string mode)
    {
        var step = ActionModules.Create(ActionMouse.Key); step.Inputs["type"].Value = mode; return step;
    }
    internal static ActionFlowHost Host(Api api) => new() { OpenUrl = _ => { }, Invocation = new() { MouseOrigin = new(-1200, 50) }, CreateMouse = _ => api, Wait = _ => true };
    [Fact]
    public void Implemented_mouse_slice_matches_the_target_ports_defaults_and_conditions()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory); while (root != null && !File.Exists(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerMouseContract.json"))) root = root.Parent; Assert.NotNull(root);
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerMouseContract.json")));
        Assert.Equal(ActionMouse.Key, fixture.RootElement.GetProperty("key").GetString());
        var allModes = fixture.RootElement.GetProperty("selections").GetProperty("type").GetProperty("items").EnumerateArray().Select(m => m.GetProperty("value").GetString()).ToArray();
        Assert.All(ActionMouse.Modes, mode => Assert.Contains(mode, allModes)); Assert.Contains("locateByBitmap", allModes); Assert.DoesNotContain("locateByBitmap", ActionMouse.Modes);
        foreach (var (name, ports) in new[] { ("inputs", ActionMouse.Module.Inputs), ("outputs", ActionMouse.Module.Outputs) })
            foreach (var port in ports) {
                var source = fixture.RootElement.GetProperty(name).EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(source.GetProperty("type").GetString() == "Enum" ? "Text" : source.GetProperty("type").GetString(), port.Type.ToString());
                Assert.Equal(source.TryGetProperty("defaultValue", out var value) ? value.GetString() : "", port.DefaultValue);
                foreach (string mode in ActionMouse.Modes) Assert.Equal(!source.TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(v => v.GetString() == mode), ActionMouse.Uses(mode, port.Key, name == "outputs"));
            }
    }
    [Theory] [InlineData(0, 0)] [InlineData(-1920, -100)]
    public void Origin_query_uses_only_the_frozen_invocation_and_never_opens_the_native_host(int x, int y)
    {
        var result = ActionMouse.Execute(new("getMouseOriginPosition"), new(x, y), () => throw new Exception("must not sample"), _ => true, () => false);
        Assert.True(result.Success); Assert.Equal($"{x},{y}", result.Outputs["mouseLocation"]); Assert.Equal((long)x, result.Outputs["mouseX"]); Assert.Equal((long)y, result.Outputs["mouseY"]); Assert.False(result.Outputs.ContainsKey("cursorType"));
    }
    [Theory] [InlineData("restore")] [InlineData("getMouseOriginPosition")]
    public void Missing_origin_fails_without_sampling_a_later_pointer_position(string mode)
    {
        var result = ActionMouse.Execute(new(mode), null, () => throw new Exception("late capture"), _ => true, () => false);
        Assert.False(result.Success); Assert.Empty(result.Outputs); Assert.DoesNotContain("late capture", result.Error);
    }
    [Fact]
    public void Runtime_distinguishes_origin_current_and_keeps_unselected_cursor_output()
    {
        var current = Step("getMouseCurrentPosition"); var origin = Step("getMouseOriginPosition");
        foreach (var step in new[] { current, origin }) foreach (var port in ActionMouse.Module.Outputs) step.Outputs[port.Key] = port.Key;
        var body = new ActionProgram { Variables = ActionMouse.Module.Outputs.Select(p => new ActionVariable { Name = p.Key, Type = p.Type }).ToList(), Steps = [current, origin] };
        var api = new Api(); var result = ActionFlowRunner.Run(body, Host(api));
        Assert.True(result.Completed); Assert.Equal("-1200,50", result.Variables["mouseLocation"]); Assert.Equal(-1200L, result.Variables["mouseX"]); Assert.Equal(50L, result.Variables["mouseY"]); Assert.Equal("IBeam", result.Variables["cursorType"]); Assert.Equal(new[] { "read" }, api.Calls);
    }
    [Fact]
    public void Successful_move_click_restore_returns_to_pre_step_position_instead_of_trigger_origin()
    {
        var api = new Api(); var result = ActionMouse.Execute(new("move", -350, 20, ExtAction: "leftDbClick", RestoreMousePos: true), new(-1200, 50), () => api, _ => true, () => false);
        Assert.True(result.Success); Assert.Equal(new[] { "read", "move:-50,420", "click:left:2", "move:300,400" }, api.Calls);
    }
    [Fact]
    public void Restore_uses_the_trigger_origin_and_does_not_apply_the_inactive_return_option()
    {
        var api = new Api(); Assert.True(ActionMouse.Execute(new("restore", RestoreMousePos: true), new(-20, -30), () => api, _ => true, () => false).Success);
        Assert.Equal(new(-20, -30), api.Position); Assert.Equal(new[] { "read", "move:-20,-30" }, api.Calls);
    }
    [Fact]
    public void Failure_and_cancellation_do_not_restore_or_schedule_an_additional_click()
    {
        var api = new Api { FailClick = true };
        Assert.False(ActionMouse.Execute(new("moveTo", 20, 30, ExtAction: "left", RestoreMousePos: true), null, () => api, _ => true, () => false).Success);
        Assert.Equal(new(20, 30), api.Position);
        bool cancelled = false; api = new() { OnMove = () => cancelled = true };
        Assert.Throws<OperationCanceledException>(() => ActionMouse.Execute(new("moveTo", 20, 30, ExtAction: "left", RestoreMousePos: true), null, () => api, _ => true, () => cancelled));
        Assert.Equal(new[] { "read", "move:20,30" }, api.Calls);
    }
    [Fact]
    public void Gradual_movement_ends_at_the_exact_target_and_never_waits_after_the_last_segment()
    {
        var api = new Api(); var waits = new List<int>();
        Assert.True(ActionMouse.Execute(new("moveTo", -123, 456, SlowMove: true), null, () => api, ms => { waits.Add(ms); return true; }, () => false).Success);
        Assert.Equal(new(-123, 456), api.Position); Assert.Equal(12, api.Calls.Count(c => c.StartsWith("move:"))); Assert.Equal(Enumerable.Repeat(10, 11), waits);
    }
    [Theory] [InlineData("50%,50%", 960, 540)] [InlineData("-100,25%", -100, 270)] [InlineData("12.5,20", 13, 20)]
    public void Combined_coordinates_use_primary_screen_pixels_and_independent_percentages(string text, int x, int y)
        => Assert.Equal(new(x, y), ActionMouse.Absolute(ActionMouse.Coordinates(text), new(1920, 1080)));
    [Theory] [InlineData("1")] [InlineData("1,2,3")] [InlineData("NaN,2")] [InlineData("1e3,2")] [InlineData("%,1")]
    public void Invalid_dynamic_coordinate_text_reports_the_step_and_field_before_opening_a_host(string value)
    {
        var step = Step("moveToXy"); step.Inputs["xy"].Variable = "coords";
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "coords", DefaultValue = value }], Steps = [step] }, Host(new()) with { CreateMouse = _ => throw new Exception("must not run") });
        Assert.False(result.Completed); var error = Assert.Single(result.Events).ExpressionError; Assert.NotNull(error); Assert.Equal(step.Id, error.StepId); Assert.Equal("xy", error.Field);
    }
    [Fact]
    public void Dynamic_mode_reuses_current_variables_and_does_not_evaluate_inactive_parameters()
    {
        var step = Step("restore"); step.Inputs["type"].Value = "$= {mode}"; step.Inputs["x"].Variable = "offset"; step.Inputs["y"].Value = "1+1";
        var body = new ActionProgram { Variables = [new() { Name = "mode", DefaultValue = "move" }, new() { Name = "offset", DefaultValue = "-500+1" }], Steps = [step] };
        var api = new Api(); Assert.True(ActionFlowRunner.Run(body, Host(api)).Completed); Assert.Equal(new(-199, 402), api.Position);
        body.Variables[0].DefaultValue = "getMouseOriginPosition"; step.Inputs["x"].Value = "$= int.Parse(\"bad\")"; step.Inputs["x"].Variable = "";
        Assert.True(ActionFlowRunner.Run(body, Host(api)).Completed);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Failure_policy_preserves_outputs_and_controls_whether_the_next_step_runs(bool stop)
    {
        var step = Step("getMouseCurrentPosition"); step.Inputs["stopIfFail"].Value = stop.ToString(); step.Outputs["mouseX"] = "x";
        var next = ActionModules.Create("sys:openUrl"); next.Inputs["url"].Value = "https://example.com"; int opened = 0;
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "x", Type = ActionValueType.Integer, DefaultValue = "9" }], Steps = [step, next] }, Host(new()) with { CreateMouse = _ => throw new Exception("unavailable"), OpenUrl = _ => opened++ });
        Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? 0 : 1, opened); Assert.Equal(9L, result.Variables["x"]);
    }
    [Theory] [InlineData("left")] [InlineData("right")] [InlineData("middle")] [InlineData("x1")] [InlineData("x2")]
    public void All_buttons_run_click_double_click_and_explicit_down_up_with_dynamic_sources(string button)
    {
        var modes = new[] { "click", "dbclick", "down", "up" };
        var steps = modes.Select(mode => { var step = Step(mode); step.Inputs["btn"].Variable = "button"; step.Inputs["x"].Value = "$= invalid +"; return step; }).ToList();
        var api = new Api(); var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "button", DefaultValue = button }], Steps = steps }, Host(api));
        Assert.True(result.Completed); Assert.Equal(new[] { $"click:{button}:1", $"click:{button}:2", $"button:{button}:True", $"button:{button}:False" }, api.Calls);
    }
    [Fact]
    public void Scroll_preserves_signed_integer_counts_without_sampling_or_restoring_the_pointer()
    {
        var step = Step("scroll"); step.Inputs["x"].Value = "$= long.MinValue"; step.Inputs["y"].Value = "2+1";
        step.Inputs["restoreMousePos"].Value = "$= invalid +"; var api = new Api();
        Assert.True(ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, Host(api)).Completed);
        Assert.Equal(new[] { $"scroll:{long.MinValue}:3" }, api.Calls);
    }
    [Theory]
    [InlineData("toWinTL", -990, 80)] [InlineData("toWinTR", -190, 80)] [InlineData("toWinBL", -990, 680)]
    [InlineData("toWinBR", -190, 680)] [InlineData("toWinCenter", -590, 380)]
    public void Window_reference_points_apply_signed_offsets_in_physical_pixels(string mode, int x, int y)
    {
        var api = new Api(); var result = ActionMouse.Execute(new(mode, 10, -20, Handle: 42), null, () => api, _ => true, () => false);
        Assert.True(result.Success); Assert.Equal(new[] { "read", "window:42", $"move:{x},{y}" }, api.Calls);
    }
    [Theory] [InlineData("50%,50%", -600, 400)] [InlineData("100,200", -900, 300)] [InlineData("50%,100", -600, 200)]
    public void Window_combined_coordinates_use_the_window_origin_and_dimensions(string xy, int x, int y)
    {
        var api = new Api(); Assert.True(ActionMouse.Execute(new("moveToWinXy", Handle: 77, WindowXy: xy), null, () => api, _ => true, () => false).Success);
        Assert.Equal(new(x, y), api.Position); Assert.Contains("window:77", api.Calls);
    }
    [Fact]
    public void Odd_window_centers_and_large_cross_monitor_rectangles_use_checked_pixel_rounding()
    {
        Assert.Equal(new(-6, -5), ActionMouse.WindowPoint(new("toWinCenter"), new(-11, -9, 0, 0)));
        Assert.Equal(new(-1, -1), ActionMouse.WindowPoint(new("toWinCenter"), new(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue)));
        Assert.Throws<OverflowException>(() => ActionMouse.WindowPoint(new("toWinBR", 1, 0), new(0, 0, int.MaxValue, 100)));
    }
    [Fact]
    public void Window_handle_output_and_dynamic_relative_coordinates_flow_into_the_mouse_step()
    {
        var info = ActionWindowInformationTests.Step("foreground"); var mouse = Step("moveToWinXy"); mouse.Inputs["hWnd"].Variable = "v_handle";
        mouse.Inputs["xyForWin"].Value = "$$50%,{percent}"; mouse.Inputs["extAction"].Value = "right"; mouse.Inputs["restoreMousePos"].Value = "$= true";
        var body = ActionWindowInformationTests.Program(info, mouse); body.Variables.Add(new() { Name = "percent", DefaultValue = "50%" });
        var api = new Api(); var result = new ActionRuntime().Run(new() { Name = "window target", Content = body }, Host(api) with { CreateWindowInformation = () => new ActionWindowInformationTests.Source() });
        Assert.True(result.Completed); Assert.Equal(new[] { "read", "window:1", "move:-600,400", "click:right:1", "move:300,400" }, api.Calls);
    }
    [Theory] [InlineData("")] [InlineData("0")] [InlineData("$= 0L")]
    public void Empty_zero_and_computed_zero_window_handles_reach_the_foreground_host_policy(string value)
    {
        var step = Step("toWinTL"); step.Inputs["hWnd"].Value = value; var api = new Api();
        Assert.True(ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, Host(api)).Completed); Assert.Contains("window:0", api.Calls);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Window_failure_never_moves_or_clicks_and_obeys_the_failure_policy(bool stop)
    {
        var step = Step("toWinBR"); step.Inputs["stopIfFail"].Value = stop.ToString(); step.Inputs["extAction"].Value = "left";
        var next = ActionModules.Create("sys:openUrl"); next.Inputs["url"].Value = "https://example.com"; int opened = 0;
        var api = new Api { WindowError = new InvalidOperationException("closed target") };
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step, next] }, Host(api) with { OpenUrl = _ => opened++ });
        Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? 0 : 1, opened); Assert.Equal(new[] { "read", "window:0" }, api.Calls); Assert.Contains("closed target", result.Events[0].Error);
    }
    [Fact]
    public void Invalid_dynamic_window_coordinate_text_keeps_the_original_step_and_parameter_location()
    {
        var step = Step("moveToWinXy"); step.Inputs["xyForWin"].Variable = "coordinate";
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "coordinate", DefaultValue = "50%,wrong" }], Steps = [step] }, Host(new()) with { CreateMouse = _ => throw new Exception("no host before parsing") });
        var error = Assert.Single(result.Events).ExpressionError; Assert.NotNull(error); Assert.Equal(step.Id, error.StepId); Assert.Equal("xyForWin", error.Field);
    }
    [Fact]
    public void Window_cancellation_after_bounds_prevents_movement_and_clicks()
    {
        bool cancelled = false; var api = new Api { OnWindow = () => cancelled = true };
        Assert.Throws<OperationCanceledException>(() => ActionMouse.Execute(new("toWinCenter", ExtAction: "left"), null, () => api, _ => true, () => cancelled));
        Assert.Equal(new[] { "read", "window:0" }, api.Calls);
    }
    [Theory] [InlineData("ctrlDown", 17, true)] [InlineData("ctrlUp", 17, false)] [InlineData("shiftDown", 16, true)] [InlineData("shiftUp", 16, false)]
    public void Modifier_modes_resolve_only_the_type_and_never_sample_or_move_the_pointer(string mode, int key, bool down)
    {
        var step = Step(mode); step.Inputs["hWnd"].Value = "$= invalid +"; step.Inputs["x"].Value = "$= invalid +";
        var api = new Api(); Assert.True(ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, Host(api)).Completed);
        Assert.Equal(new[] { $"modifier:{key}:{down}" }, api.Calls);
    }
    [Fact]
    public void Modifier_down_delay_click_and_up_execute_as_separate_steps_without_invented_waits()
    {
        var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "10";
        var api = new Api(); var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step("ctrlDown"), delay, Step("click"), Step("ctrlUp")] }, Host(api) with { Wait = ms => { api.Calls.Add("wait:" + ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(new[] { "modifier:17:True", "wait:10", "click:left:1", "modifier:17:False" }, api.Calls);
    }
    [Fact]
    public void Modifier_down_is_not_released_implicitly_if_the_action_is_cancelled()
    {
        bool cancelled = false; var api = new Api { OnModifier = () => cancelled = true };
        Assert.Throws<OperationCanceledException>(() => ActionMouse.Execute(new("shiftDown"), null, () => api, _ => true, () => cancelled));
        Assert.Equal(new[] { "modifier:16:True" }, api.Calls);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Modifier_failure_obeys_stop_policy_and_never_fabricates_a_release(bool stop)
    {
        var modifier = Step("ctrlDown"); modifier.Inputs["stopIfFail"].Value = stop.ToString(); var next = Step("scroll");
        var api = new Api { ModifierError = new InvalidOperationException("foreground guard rejected") };
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [modifier, next] }, Host(api));
        Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? new[] { "modifier:17:True" } : new[] { "modifier:17:True", "scroll:0:0" }, api.Calls);
        Assert.Contains("foreground guard rejected", result.Events[0].Error);
    }
}
