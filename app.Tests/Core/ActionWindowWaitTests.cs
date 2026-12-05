using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionWindowWaitTests
{
    internal static ActionWindowRequest Request(string condition = "appeared", string target = "query", double timeout = .1)
        => new(condition, target, 42, "Doc", "APP.exe", "Frame", false, timeout);
    internal static ActionWindowInfo Window(long handle = 42, bool visible = true, bool foreground = false, bool minimized = false)
        => new(handle, "My document", "app", "FRAME", visible, foreground, minimized);
    internal sealed class Probe : IActionWindowProbe
    {
        public Func<ActionWindowScan> Scan { get; set; } = () => new([Window()]);
        public Func<Func<bool>, ActionWindowScan>? CancelableScan { get; set; }
        public int Disposals;
        public ActionWindowScan Check(Func<bool> cancelled) => CancelableScan?.Invoke(cancelled) ?? Scan();
        public void Dispose() => Disposals++;
    }
    internal static ActionProgramStep Step(string target = "query")
    {
        var step = ActionModules.Create(ActionWindowWait.Key); step.Inputs["targetType"].Value = target;
        step.Inputs["hWnd"].Value = "42"; step.Inputs["processName"].Value = "app.exe";
        step.Inputs["timeoutSeconds"].Value = "0.1";
        foreach (var p in ActionWindowWait.Module.Outputs) step.Outputs[p.Key] = "out_" + p.Key;
        return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() {
        Variables = ActionWindowWait.Module.Outputs.Select(p => new ActionVariable { Name = "out_" + p.Key, Type = p.Type }).ToList(), Steps = steps.ToList() };
    private static ActionModuleResult Execute(ActionWindowRequest request, Probe probe, Func<bool>? cancel = null, Func<bool>? closed = null)
    {
        long clock = 0;
        return ActionWindowWait.Execute(request, _ => probe, cancel ?? (() => false), closed ?? (() => false), ms => { clock += ms; return true; }, () => clock);
    }
    [Fact]
    public void Contract_pins_ports_defaults_choices_and_enum_mapping()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerWindowWaitContract.json"))) dir = dir.Parent;
        Assert.NotNull(dir); using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerWindowWaitContract.json")));
        Assert.Equal(ActionWindowWait.Key, catalog.RootElement.GetProperty("key").GetString());
        foreach (var (name, ports) in new[] { ("inputs", ActionWindowWait.Module.Inputs), ("outputs", ActionWindowWait.Module.Outputs) })
        {
            var declared = catalog.RootElement.GetProperty(name).EnumerateArray().ToArray(); Assert.Equal(declared.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            for (int i = 0; i < ports.Length; i++)
            {
                string type = declared[i].GetProperty("type").GetString()!; Assert.Equal(type == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(type), ports[i].Type);
                if (name == "inputs") Assert.Equal(declared[i].GetProperty("defaultValue").GetString(), ports[i].DefaultValue);
            }
        }
        foreach (string key in new[] { "waitFor", "targetType" }) Assert.Equal(catalog.RootElement.GetProperty("selections").GetProperty(key).GetProperty("items")
            .EnumerateArray().Select(p => p.GetProperty("value").GetString()), ActionWindowWait.Choices(key).Select(p => p.Key));
    }
    [Theory]
    [InlineData("appeared", false, false)] [InlineData("foreground", true, false)] [InlineData("minimized", false, true)] [InlineData("restored", false, false)]
    public void Any_matching_window_can_satisfy_the_condition_and_all_candidates_are_counted(string condition, bool foreground, bool minimized)
    {
        var probe = new Probe { Scan = () => new([Window(1, foreground: false, minimized: true), Window(2, foreground: foreground, minimized: minimized)]) };
        var result = Execute(Request(condition), probe); Assert.True(result.Success); Assert.Equal(2L, result.Outputs["matchedCount"]);
        if (condition is "foreground" or "restored") Assert.Equal(2L, result.Outputs["hWnd"]);
        Assert.Equal("matched", result.Outputs["outcome"]); Assert.Equal(1L, result.Outputs["attemptCount"]); Assert.Equal(1, probe.Disposals);
    }
    [Fact]
    public void Disappearance_requires_every_matching_window_to_be_gone()
    {
        int attempt = 0; var probe = new Probe { Scan = () => new(++attempt switch { 1 => [Window(1), Window(2)], 2 => [Window(2)], _ => [] }) };
        var result = Execute(Request("disappeared"), probe); Assert.True(result.Success); Assert.Equal(3L, result.Outputs["attemptCount"]); Assert.Equal(40L, result.Outputs["elapsedMs"]);
        Assert.Equal(0L, result.Outputs["hWnd"]); Assert.Equal(0L, result.Outputs["matchedCount"]);
    }
    [Fact]
    public void Query_filters_are_AND_case_insensitive_and_skip_unreadable_process_names()
    {
        var probe = new Probe { Scan = () => new([Window(1) with { Title = "different" }, Window(2) with { ProcessName = "" }, Window(3) with { ClassName = "FRAME2" }, Window(4, visible: false), Window(5)]) };
        var result = Execute(Request(), probe); Assert.True(result.Success); Assert.Equal(1L, result.Outputs["matchedCount"]); Assert.Equal(5L, result.Outputs["hWnd"]);
        result = Execute(Request() with { IncludeHidden = true }, probe); Assert.Equal(2L, result.Outputs["matchedCount"]);
        result = Execute(Request() with { ProcessName = "" }, probe); Assert.Equal(2L, result.Outputs["matchedCount"]);
    }
    [Fact]
    public void Empty_query_is_unrestricted_and_hidden_filter_still_applies()
    {
        var probe = new Probe { Scan = () => new([Window(1, visible: false), Window(2)]) };
        var result = Execute(Request() with { TitleContains = "", ProcessName = "", ClassName = "" }, probe);
        Assert.True(result.Success); Assert.Equal(2L, result.Outputs["hWnd"]);
    }
    [Theory]
    [InlineData("appeared")] [InlineData("restored")]
    public void Handle_mode_ignores_visibility_and_query_filters(string condition)
    {
        var result = Execute(Request(condition, "handle"), new Probe { Scan = () => new([Window(visible: false) with { ProcessName = "", Title = "", ClassName = "Other" }]) });
        Assert.True(result.Success); Assert.Equal(false, result.Outputs["isVisible"]);
    }
    [Theory]
    [InlineData("appeared", ActionWindowTargetState.Destroyed, "targetLost")]
    [InlineData("disappeared", ActionWindowTargetState.Destroyed, "matched")]
    [InlineData("disappeared", ActionWindowTargetState.Reused, "targetLost")]
    [InlineData("foreground", ActionWindowTargetState.Reused, "targetLost")]
    public void Handle_destruction_and_reuse_have_distinct_outcomes(string condition, ActionWindowTargetState state, string expected)
    {
        var result = Execute(Request(condition, "handle"), new Probe { Scan = () => new([], state) });
        Assert.Equal(expected, result.Outputs["outcome"]); Assert.Equal(0L, result.Outputs["hWnd"]);
    }
    [Theory]
    [InlineData("C:\\app.exe")] [InlineData("/bin/app")] [InlineData("app*.exe")] [InlineData(".exe")]
    public void Invalid_process_queries_return_invalidTarget_without_constructing_a_probe(string process)
    {
        var result = ActionWindowWait.Execute(Request() with { ProcessName = process }, _ => throw new Exception("must not create"), () => false, () => false, _ => true, () => 0);
        Assert.Equal("invalidTarget", result.Outputs["outcome"]); Assert.Equal(0L, result.Outputs["attemptCount"]);
    }
    [Theory]
    [InlineData(-1)] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)] [InlineData(1e18)]
    public void Invalid_timeouts_return_structured_invalid_target(double timeout)
        => Assert.Equal("invalidTarget", Execute(Request(timeout: timeout), new Probe()).Outputs["outcome"]);
    [Fact]
    public void Timeout_returns_the_last_candidate_and_shortens_the_final_wait_slice()
    {
        var result = Execute(Request("foreground", timeout: .025), new Probe()); Assert.False(result.Success);
        Assert.Equal("timedOut", result.Outputs["outcome"]); Assert.Equal(25L, result.Outputs["elapsedMs"]); Assert.Equal(3L, result.Outputs["attemptCount"]);
        Assert.Equal(42L, result.Outputs["hWnd"]); Assert.Equal(false, result.Outputs["isForeground"]);
    }
    [Fact]
    public void Infinite_wait_is_cancellable_and_reports_its_completed_checks()
    {
        bool cancelled = false; long clock = 0; var probe = new Probe { Scan = () => new([]) };
        var result = ActionWindowWait.Execute(Request(timeout: 0), _ => probe, () => cancelled, () => false,
            ms => { clock += ms; cancelled = true; return false; }, () => clock);
        Assert.Equal("canceled", result.Outputs["outcome"]); Assert.Equal(1L, result.Outputs["attemptCount"]); Assert.Equal(20L, result.Outputs["elapsedMs"]); Assert.Equal(1, probe.Disposals);
    }
    [Fact]
    public void Closed_associated_wait_window_cancels_before_querying()
    {
        var result = ActionWindowWait.Execute(Request(timeout: 0), _ => throw new Exception("must not create"), () => false, () => true, _ => true, () => 0);
        Assert.Equal("canceled", result.Outputs["outcome"]); Assert.Equal(0L, result.Outputs["attemptCount"]);
    }
    [Fact]
    public void Query_and_identity_failures_produce_the_declared_outcomes_and_cleanup()
    {
        var probe = new Probe { Scan = () => throw new IOException("query failed") }; var result = Execute(Request(), probe);
        Assert.Equal("error", result.Outputs["outcome"]); Assert.Equal("query failed", result.Outputs["message"]); Assert.Equal(1, probe.Disposals);
        result = ActionWindowWait.Execute(Request(target: "handle"), _ => throw new ActionWindowTargetException("identity denied"), () => false, () => false, _ => true, () => 0);
        Assert.Equal("invalidTarget", result.Outputs["outcome"]); Assert.Equal("identity denied", result.Outputs["message"]);
    }
    [Fact]
    public void Runtime_dynamic_query_multioutput_and_If_use_the_same_pipeline()
    {
        var step = Step(); step.Inputs["processName"].Value = "$= \"app.exe\""; var branch = ActionModules.Create("sys:if");
        branch.Inputs["condition"].Value = "$= {out_isSuccess} && {out_hWnd} == 42 && {out_outcome} == \"matched\" && {out_matchedCount} == 1";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/"; branch.Then.Add(url); int opens = 0;
        var result = ActionFlowRunner.Run(Program(step, branch), new() { OpenUrl = _ => opens++, CreateWindowProbe = _ => new Probe() });
        Assert.True(result.Completed); Assert.Equal(1, opens); Assert.Equal("My document", result.Variables["out_title"]);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Invalid_target_writes_all_diagnostics_and_follows_failure_policy(bool stop)
    {
        var step = Step("handle"); step.Inputs["hWnd"].Value = "0"; step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowProbe = _ => throw new Exception("must not create") });
        Assert.Equal(!stop, result.Completed); Assert.Equal("invalidTarget", result.Variables["out_outcome"]); Assert.Equal(false, result.Variables["out_isSuccess"]);
    }
    [Fact]
    public void Instance_stop_writes_the_explicit_canceled_outputs_and_does_not_run_later_steps()
    {
        var step = Step(); step.Inputs["timeoutSeconds"].Value = "0"; step.Inputs["stopIfFail"].Value = "false"; bool cancelled = false;
        var probe = new Probe { Scan = () => new([]) }; var next = ActionModules.Create("sys:openUrl"); next.Inputs["url"].Value = "https://example.com/";
        var result = ActionFlowRunner.Run(Program(step, next), new() { OpenUrl = _ => Assert.Fail("must not continue"), CreateWindowProbe = _ => probe,
            IsCancelled = () => cancelled, Wait = _ => { cancelled = true; return false; } });
        Assert.True(result.Cancelled); Assert.Equal("canceled", result.Variables["out_outcome"]); Assert.Equal(1, probe.Disposals);
    }
    [Theory]
    [InlineData("hWnd", "$= \"not an integer\"")] [InlineData("timeoutSeconds", "$= double.Parse(\"bad\")")]
    public void Expression_errors_point_to_the_field_before_the_probe_is_created(string field, string expression)
    {
        var step = Step("handle"); step.Inputs[field].Value = expression;
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowProbe = _ => throw new Exception("must not create") });
        Assert.False(result.Completed); Assert.Equal(field, result.Events.Last().ExpressionError!.Field); Assert.Equal(step.Id, result.Events.Last().ExpressionError!.StepId);
    }
    [Fact]
    public void Inactive_query_fields_do_not_evaluate_in_handle_mode()
    {
        var step = Step("handle"); foreach (var p in step.Inputs.Where(p => !ActionWindowWait.UsesInput(step, p.Key))) p.Value.Value = "$= MissingName";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowProbe = _ => new Probe() });
        Assert.True(result.Completed); Assert.Equal("matched", result.Variables["out_outcome"]);
    }
    [Fact]
    public void Compile_errors_are_rejected_before_execution_with_the_same_field_context()
    {
        var step = Step(); step.Inputs["timeoutSeconds"].Value = "$= MissingName";
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(Program(step)));
        Assert.Equal(step.Id, error.StepId); Assert.Equal("timeoutSeconds", error.Field); Assert.Equal(ActionExpressionStage.Compile, error.Stage);
    }
    [Fact]
    public void Closing_the_associated_wait_window_can_be_handled_by_If_without_canceling_the_instance()
    {
        var window = new ActionWaitTests.Window(); var step = Step(); step.Inputs["stopIfFail"].Value = "false"; step.Inputs["timeoutSeconds"].Value = "0";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {out_outcome} == \"canceled\"";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/"; branch.Then.Add(url); int opens = 0;
        var probe = new Probe { Scan = () => new([]) };
        var result = ActionFlowRunner.Run(Program(ActionWaitTests.WindowStep("show"), step, branch), new() { OpenUrl = _ => opens++, CreateWaitWindow = (_, _) => window,
            CreateWindowProbe = _ => probe, Wait = _ => { window.Close(); return true; } });
        Assert.True(result.Completed); Assert.False(result.Cancelled); Assert.Equal("canceled", result.Variables["out_outcome"]); Assert.Equal(1, opens); Assert.Equal(1, probe.Disposals);
    }
    [Fact]
    public void A_host_wait_interruption_ends_the_instance_even_when_the_failure_policy_allows_continuation()
    {
        var step = Step(); step.Inputs["stopIfFail"].Value = "false"; var probe = new Probe { Scan = () => new([]) };
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowProbe = _ => probe, Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal("canceled", result.Variables["out_outcome"]);
    }
    [Fact]
    public void An_observation_that_finishes_after_the_deadline_cannot_return_a_late_match()
    {
        long clock = 0; var probe = new Probe { Scan = () => { clock = 101; return new([Window()]); } };
        var result = ActionWindowWait.Execute(Request(), _ => probe, () => false, () => false, _ => true, () => clock);
        Assert.Equal("timedOut", result.Outputs["outcome"]); Assert.Equal(101L, result.Outputs["elapsedMs"]);
    }
    [Fact]
    public void Closing_the_associated_window_interrupts_an_in_progress_multiwindow_scan()
    {
        bool closed = false; var probe = new Probe { CancelableScan = cancelled => {
            closed = true; if (cancelled()) throw new OperationCanceledException(); throw new IOException("closure was not forwarded"); } };
        var result = Execute(Request(timeout: 0), probe, closed: () => closed);
        Assert.Equal("canceled", result.Outputs["outcome"]); Assert.Equal(1, probe.Disposals);
    }
}
