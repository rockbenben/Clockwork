using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionWaitTests
{
    internal sealed class Window : IActionWaitWindow
    {
        public bool IsClosed { get; set; } = true;
        public string SelectedOperation { get; set; } = "";
        public int Shows, Updates, Disposals;
        public Action? OnUpdate;
        public ActionWaitOptions? Options;
        public void Show(ActionWaitOptions options) { Options = options; Shows++; IsClosed = false; SelectedOperation = ""; }
        public void Update(ActionWaitAppearance appearance) { if (!IsClosed) { Updates++; OnUpdate?.Invoke(); } }
        public void Close() => IsClosed = true;
        public void Dispose() { Disposals++; Close(); }
    }
    internal static ActionProgramStep WindowStep(string mode)
    {
        var step = ActionModules.Create(ActionWaitWindow.Key); step.Inputs["mode"].Value = mode; return step;
    }
    private static ActionProgramStep Delay(long ms, bool monitor = true)
    {
        var step = ActionModules.Create("sys:delay"); step.Inputs["delayMs"].Value = ms.ToString(System.Globalization.CultureInfo.InvariantCulture);
        step.Inputs["monitorWaitWin"].Value = monitor ? "true" : "false"; return step;
    }
    private static ActionProgramStep Clipboard(double seconds = 1)
    {
        var step = ActionModules.Create(ActionClipboardWait.Key); step.Inputs["maxWaitSeconds"].Value = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        step.Inputs["monitorWaitWin"].Value = "true"; step.Outputs["isSuccess"] = "changed"; return step;
    }
    private static ActionProgram Program(params ActionProgramStep[] steps) => new() { Variables = [new() { Name = "closed", Type = ActionValueType.Boolean },
        new() { Name = "selected", DefaultValue = "original" }, new() { Name = "changed", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = steps.ToList() };
    private static ActionFlowHost Host(Window window) => new() { OpenUrl = _ => Assert.Fail("unexpected side effect"), CreateWaitWindow = (_, _) => window };

    [Fact]
    public void Contracts_and_mode_visibility_match_the_target_catalog()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerWaitModuleContracts.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerWaitModuleContracts.json")));
        foreach (var declared in catalog.RootElement.GetProperty("modules").EnumerateArray())
        {
            string key = declared.GetProperty("key").GetString()!; var module = ActionModules.Get(key);
            foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
            {
                Assert.Equal(declared.GetProperty(name).EnumerateArray().Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
                foreach (var port in ports)
                {
                    var expected = declared.GetProperty(name).EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                    Assert.Equal(expected.GetProperty("type").GetString() == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(expected.GetProperty("type").GetString()!), port.Type);
                    if (name == "inputs") Assert.Equal(expected.GetProperty("defaultValue").GetString(), port.DefaultValue);
                    foreach (string mode in ActionWaitWindow.Modes)
                    {
                        var step = ActionModules.Create(key); if (key == ActionWaitWindow.Key) step.Inputs["mode"].Value = mode;
                        bool active = !expected.TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(p => p.GetString() == mode);
                        Assert.Equal(active, name == "inputs" ? ActionModules.UsesInput(step, port.Key) : ActionModules.UsesOutput(step, port.Key));
                    }
                }
            }
            if (key == ActionWaitWindow.Key)
                foreach (string choice in new[] { "mode", "winLocation", "activateMode" })
                    Assert.Equal(declared.GetProperty("selections").GetProperty(choice).GetProperty("items").EnumerateArray().Select(p => p.GetProperty("value").GetString()), ActionModules.Choices(key, choice).Select(p => p.Key));
        }
    }

    [Theory]
    [InlineData("90/100", .9)] [InlineData("-10/100", .9)] [InlineData("-0/100", 1)] [InlineData("200/100", 1)]
    public void Progress_understands_countdown_including_negative_zero(string source, double value) => Assert.Equal(value, ActionWaitWindow.ProgressValue(source));
    [Theory]
    [InlineData("x")] [InlineData("1/0")] [InlineData("NaN/100")] [InlineData("1/Infinity")]
    public void Invalid_progress_fails_before_opening_a_window(string value)
    {
        var step = WindowStep("show"); step.Inputs["progress"].Value = value; var window = new Window();
        var result = ActionFlowRunner.Run(Program(step), Host(window)); Assert.False(result.Completed); Assert.Equal(0, window.Shows);
    }

    [Fact]
    public void Show_update_check_wait_and_close_keep_the_selected_value_until_the_next_show()
    {
        var window = new Window(); window.OnUpdate = () => { window.SelectedOperation = "chosen"; window.Close(); };
        var check = WindowStep("check"); check.Outputs = new() { ["isClosed"] = "closed", ["selectedOperation"] = "selected" };
        var result = ActionFlowRunner.Run(Program(WindowStep("show"), WindowStep("update"), WindowStep("waitClose"), WindowStep("close"), check), Host(window));
        Assert.True(result.Completed); Assert.Equal(true, result.Variables["closed"]); Assert.Equal("chosen", result.Variables["selected"]);
        Assert.Equal(1, window.Shows); Assert.Equal(1, window.Updates); Assert.Equal(1, window.Disposals);
    }
    [Fact]
    public void Missing_window_is_closed_and_update_close_wait_are_noops()
    {
        var check = WindowStep("check"); check.Outputs = new() { ["isClosed"] = "closed", ["selectedOperation"] = "selected" };
        var result = ActionFlowRunner.Run(Program(WindowStep("update"), WindowStep("close"), WindowStep("waitClose"), check),
            new() { OpenUrl = _ => Assert.Fail("side effect") });
        Assert.True(result.Completed); Assert.Equal(true, result.Variables["closed"]); Assert.Equal("", result.Variables["selected"]);
    }
    [Fact]
    public void Show_and_wait_resolves_expressions_and_returns_an_extra_button_value()
    {
        var window = new Window(); var step = WindowStep("showAndWaitClose"); step.Inputs["title"].Value = "$= {selected}.ToUpperInvariant()";
        step.Outputs["selectedOperation"] = "selected"; long clock = 0;
        var result = ActionFlowRunner.Run(Program(step), Host(window) with { Wait = ms => { clock += ms; window.SelectedOperation = "continue"; window.Close(); return true; } });
        Assert.True(result.Completed); Assert.Equal("ORIGINAL", window.Options!.Appearance.Title); Assert.Equal("continue", result.Variables["selected"]); Assert.Equal(20, clock);
    }
    [Theory]
    [InlineData(1000, true, 1000)] [InlineData(1001, true, 20)] [InlineData(1001, false, 1001)]
    public void Window_monitor_only_shortens_delays_above_one_second(long duration, bool monitor, long expected)
    {
        var window = new Window(); long waited = 0;
        var result = ActionFlowRunner.Run(Program(WindowStep("show"), Delay(duration, monitor)), Host(window) with {
            Wait = ms => { waited += ms; window.Close(); return true; } });
        Assert.True(result.Completed); Assert.Equal(expected, waited);
    }
    [Fact]
    public void Int64_delay_is_not_truncated_and_no_window_does_not_cancel_it()
    {
        long waited = 0; var result = ActionFlowRunner.Run(Program(Delay((long)int.MaxValue + 7, false)), Host(new()) with { Wait = ms => { waited += ms; return true; } });
        Assert.True(result.Completed); Assert.Equal((long)int.MaxValue + 7, waited);
    }
    [Fact]
    public void Window_stop_cancels_only_this_runtime_instance_and_cleans_up()
    {
        var window = new Window(); Action? stop = null;
        var result = new ActionRuntime().Run(new() { Name = "wait", Content = Program(WindowStep("show"), Delay(2000)) },
            Host(window) with { CreateWaitWindow = (_, callback) => { stop = callback; return window; }, Wait = _ => { stop!(); return true; } });
        Assert.True(result.Cancelled); Assert.False(result.Completed); Assert.Equal(1, window.Disposals);
    }
    [Fact]
    public void Window_is_disposed_after_a_parameter_error()
    {
        var window = new Window(); var delay = Delay(2000); delay.Inputs["delayMs"].Value = "$= -1";
        var result = ActionFlowRunner.Run(Program(WindowStep("show"), delay), Host(window));
        Assert.False(result.Completed); Assert.Equal(1, window.Disposals); Assert.Equal(delay.Id, result.Events.Last().ExpressionError!.StepId);
    }
    [Fact]
    public void Noninteractive_entries_fail_before_constructing_a_wait_window()
    {
        var window = new Window(); var result = ActionFlowRunner.Run(Program(WindowStep("show")), Host(window) with { Invocation = new(Interactive: false) });
        Assert.False(result.Completed); Assert.Equal(0, window.Shows);
    }
    [Fact]
    public void Local_subprogram_uses_the_callers_wait_window()
    {
        var window = new Window(); window.OnUpdate = window.Close;
        var sub = new ActionSubprogram { Name = "close", Steps = [WindowStep("update")] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var check = WindowStep("check"); check.Outputs["isClosed"] = "closed";
        var program = Program(WindowStep("show"), call, check); program.Subprograms.Add(sub);
        Assert.Equal(true, ActionFlowRunner.Run(program, Host(window)).Variables["closed"]); Assert.Equal(1, window.Updates);
    }
    [Fact]
    public void Child_action_gets_a_separate_wait_window_and_inherits_the_clipboard_service()
    {
        var windows = new List<Window>(); long clock = 0;
        var child = new ActionDefinition { Name = "child", Content = Program(WindowStep("show"), Clipboard(0)) };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id;
        var parent = new ActionDefinition { Name = "parent", Content = Program(WindowStep("show"), call, Delay(1010)) };
        var result = new ActionRuntime().Run(parent, Host(new()) with { CreateWaitWindow = (_, _) => { var window = new Window(); windows.Add(window); return window; },
            ClipboardSnapshot = () => new(42, 0), Wait = ms => { clock += ms; windows[0].Close(); return true; } }, new() { Actions = [child, parent] });
        Assert.True(result.Completed); Assert.Equal(2, windows.Count); Assert.All(windows, w => Assert.Equal(1, w.Disposals)); Assert.Equal(20, clock);
    }
    [Fact]
    public void Clipboard_change_flows_through_if_to_a_fake_url_open()
    {
        long clock = 0; int reads = 0; var opened = new List<string>();
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"] = new() { Variable = "changed" };
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/changed"; branch.Then.Add(open);
        var result = ActionFlowRunner.Run(Program(Clipboard(), branch), new() { OpenUrl = opened.Add, ClipboardSnapshot = () => new(++reads < 3 ? 10u : 11u),
            MonotonicMilliseconds = () => clock, Wait = ms => { clock += ms; return true; } });
        Assert.True(result.Completed); Assert.Equal(true, result.Variables["changed"]); Assert.Equal(20, clock); Assert.Single(opened);
    }
    [Theory]
    [InlineData(0, true)] [InlineData(10, true)] [InlineData(11, false)] [InlineData(-1, false)]
    public void Recent_clipboard_change_uses_only_known_ages(long age, bool success)
    {
        var result = ActionClipboardWait.Execute(0, 10, () => new(100, age), () => false, () => false, _ => throw new InvalidOperationException("zero wait"), () => 0);
        Assert.Equal(success, result.Success); Assert.Equal(success, result.Outputs["isSuccess"]);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Timeout_and_window_close_obey_stop_policy(bool close)
    {
        var window = new Window(); long clock = 0; var step = Clipboard(.025); step.Inputs["stopIfFail"].Value = "false";
        var after = ActionModules.Create("sys:assign"); after.Inputs["input"].Value = "after"; after.Outputs["output"] = "selected";
        var result = ActionFlowRunner.Run(Program(WindowStep("show"), step, after), Host(window) with { ClipboardSnapshot = () => new(42), MonotonicMilliseconds = () => clock,
            Wait = ms => { clock += ms; if (close) window.Close(); return true; } });
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["changed"]); Assert.Equal("after", result.Variables["selected"]); Assert.Equal(close ? 10 : 25, clock);
        step.Inputs["stopIfFail"].Value = "true";
        Assert.False(ActionFlowRunner.Run(Program(step, after), Host(new()) with { ClipboardSnapshot = () => new(42), MonotonicMilliseconds = () => clock, Wait = ms => { clock += ms; return true; } }).Completed);
    }
    [Fact]
    public void Cancellation_preserves_outputs_and_releases_the_window()
    {
        var window = new Window(); bool cancelled = false;
        var result = ActionFlowRunner.Run(Program(WindowStep("show"), Clipboard()), Host(window) with { ClipboardSnapshot = () => new(42), IsCancelled = () => cancelled,
            Wait = _ => { cancelled = true; return true; } });
        Assert.True(result.Cancelled); Assert.Equal(true, result.Variables["changed"]); Assert.Equal(1, window.Disposals);
    }
    [Fact]
    public void Invalid_dynamic_timeout_reports_its_step_and_port_even_with_stop_policy_disabled()
    {
        var step = Clipboard(); step.Inputs["maxWaitSeconds"].Value = "$= -1.0"; step.Inputs["stopIfFail"].Value = "false";
        var result = ActionFlowRunner.Run(Program(step), Host(new())); var error = Assert.Single(result.Events).ExpressionError;
        Assert.False(result.Completed); Assert.NotNull(error); Assert.Equal(step.Id, error.StepId); Assert.Equal("maxWaitSeconds", error.Field);
    }

    [Fact]
    public async Task Stopping_one_of_two_instances_of_the_same_action_leaves_the_other_waiting()
    {
        var runtime = new ActionRuntime(); var action = new ActionDefinition { Name = "concurrent", Content = Program(WindowStep("showAndWaitClose")) };
        var firstWindow = new Window(); var secondWindow = new Window();
        var firstReady = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var firstGate = new ManualResetEventSlim(); using var secondGate = new ManualResetEventSlim();
        var first = runtime.RunAsync(action, Host(firstWindow) with {
            CreateWaitWindow = (_, stop) => { firstReady.SetResult(stop); return firstWindow; }, Wait = _ => firstGate.Wait(TimeSpan.FromSeconds(5)) });
        var second = runtime.RunAsync(action, Host(secondWindow) with {
            CreateWaitWindow = (_, _) => { secondReady.SetResult(); return secondWindow; }, Wait = _ => secondGate.Wait(TimeSpan.FromSeconds(5)) });
        try
        {
            var stop = await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(5)); await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop(); firstGate.Set(); Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(5))).Cancelled);
            Assert.Equal(1, runtime.RunningCount(action.Id)); Assert.False(second.IsCompleted);
            secondWindow.Close(); secondGate.Set(); Assert.True((await second.WaitAsync(TimeSpan.FromSeconds(5))).Completed);
            Assert.All(new[] { firstWindow, secondWindow }, w => Assert.Equal(1, w.Disposals));
        }
        finally { runtime.CancelAll(); firstGate.Set(); secondGate.Set(); await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5)); }
    }
}
