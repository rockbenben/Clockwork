using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Clockwork.Core;
using static Clockwork.Tests.Core.ActionStepGroupTests;

namespace Clockwork.Tests.Core;

public class ActionEachTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Ready() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Wait(TaskCompletionSource ready) => ready.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
    private static ActionFlowResult Success() => new(true, false, new Dictionary<string, object>(), []);
    private static Task<ActionFlowResult> Final(ActionFlowResult result) => result.BackgroundCompletion ?? Task.FromResult(result);
    private static ActionFlowHost Host(Action<string> open) => new() { OpenUrl = url => open(new Uri(url).AbsolutePath.TrimStart('/')) };
    internal static ActionProgramStep Each(bool parallel = true, bool local = true, params string[] items)
    {
        var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"].Value = JsonSerializer.Serialize(items);
        each.Inputs["useMultiThread"].Value = parallel ? "1" : "0"; each.Inputs["threadDelay"].Value = "0"; each.Inputs["concurrentThreadNum"].Value = "2"; each.Inputs["useLocalContext"].Value = local.ToString();
        each.Outputs["isSuccess"] = "ok"; each.Outputs["item"] = "item"; each.Outputs["count"] = "index"; return each;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "item", Type = ActionValueType.Any }, new() { Name = "index", Type = ActionValueType.Integer, DefaultValue = "-1" }, new() { Name = "text", DefaultValue = "parent" }], Steps = steps.ToList(),
    };
    private static ActionProgramStep ItemUrl() { var url = Open("unused"); url.Inputs["url"].Value = "$$https://example.com/{item}"; return url; }
    private static ActionProgramStep Assign(string name, string value) { var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = value; step.Outputs["output"] = name; return step; }

    [Fact]
    public void Complete_catalog_defaults_conditions_requiredness_and_enum_choices_match_the_target()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory); while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerEachContract.json"))) directory = directory.Parent; Assert.NotNull(directory);
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerEachContract.json")));
        foreach (var (key, ports) in new[] { ("inputs", ActionEach.Module.Inputs), ("outputs", ActionEach.Module.Outputs) })
        {
            var expected = fixture.RootElement.GetProperty(key).EnumerateArray().ToArray(); Assert.Equal(expected.Length, ports.Length);
            foreach (var port in ports)
            {
                var source = expected.Single(e => e.GetProperty("key").GetString() == port.Key);
                var type = source.GetProperty("type").GetString(); Assert.Equal(type == "Enum" ? "Text" : type, port.Type.ToString());
                Assert.Equal(source.TryGetProperty("defaultValue", out var value) ? value.GetString() : "", port.DefaultValue);
                Assert.Equal(source.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required); Assert.False(port.LiteralOnly);
                foreach (string mode in new[] { "0", "1" })
                {
                    var step = Each(); step.Inputs["useMultiThread"].Value = mode;
                    bool active = !source.TryGetProperty("validForList", out var modes) || modes.EnumerateArray().Any(v => v.GetString() == mode);
                    Assert.Equal(active, key == "outputs" || ActionModules.UsesInput(step, port.Key));
                }
            }
        }
        Assert.Equal(new[] { "0", "1" }, ActionModules.Choices(ActionEach.Key, "useMultiThread").Select(e => e.Key));
        var blank = ActionModules.Create(ActionEach.Key); var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(Program(blank))); Assert.Equal("input", error.Field); Assert.Equal(blank.Id, error.StepId);
    }

    [Fact]
    public async Task Parallel_iterations_overlap_without_exceeding_the_cap_and_keep_trace_indices()
    {
        var entered = Ready(); var release = Ready(); int active = 0, max = 0, started = 0; var calls = new ConcurrentQueue<string>();
        var each = Each(true, true, "a", "b", "c", "d"); var leaf = ItemUrl(); each.Then.Add(leaf);
        var running = Task.Run(() => ActionFlowRunner.Run(Program(each, Open("after")), Host(path => {
            if (path == "after") { calls.Enqueue(path); return; }
            int current = Interlocked.Increment(ref active); int previous;
            do { previous = Volatile.Read(ref max); if (previous >= current) break; } while (Interlocked.CompareExchange(ref max, current, previous) != previous);
            if (Interlocked.Increment(ref started) == 2) entered.SetResult(); Wait(release); calls.Enqueue(path); Interlocked.Decrement(ref active);
        })));
        try { await entered.Task.WaitAsync(Timeout); Assert.Equal(2, active); Assert.Equal(2, started); Assert.False(running.IsCompleted); }
        finally { release.TrySetResult(); }
        var result = await running.WaitAsync(Timeout); Assert.True(result.Completed); Assert.Equal(2, max); Assert.Equal("after", calls.Last()); Assert.Equal(new[] { "a", "b", "c", "d" }, calls.Where(c => c != "after").Order());
        var receipts = result.Events.Where(e => e.StepId == leaf.Id).ToArray(); Assert.Equal(new long[] { 0, 1, 2, 3 }, receipts.Select(e => Assert.Single(e.LoopPath).Index).Order()); Assert.All(receipts, e => { Assert.True(e.Concurrent); Assert.True(e.SuppressDebug); });
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Local_context_freezes_item_and_count_while_shared_context_observes_the_later_admission(bool local)
    {
        var second = Ready(); int reads = 0; var each = Each(true, local, "a", "b"); var read = ActionModules.Create("sys:getSelectedText"); each.Then.AddRange([read, ItemUrl()]); var calls = new ConcurrentBag<string>();
        var result = ActionFlowRunner.Run(Program(each), Host(calls.Add) with { ReadSelectedText = (_, _) => { if (Interlocked.Increment(ref reads) == 1) Wait(second); else second.SetResult(); return new(true, ""); } });
        Assert.True(result.Completed); Assert.Equal(local ? new[] { "a", "b" } : new[] { "b", "b" }, calls.Order()); Assert.Equal("b", result.Variables["item"]); Assert.Equal(1L, result.Variables["index"]);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Local_body_assignments_do_not_write_parent_scalars_but_dictionary_content_is_shared(bool local)
    {
        var each = Each(true, local, "a"); each.Then.AddRange([Assign("text", "child"), Assign("index", "$= 999"), Assign("text", "$= ({dict}[\"n\"] = \"changed\")")]);
        var body = Program(each); body.Variables.Add(new() { Name = "dict", Type = ActionValueType.Dictionary, DefaultValue = "{\"n\":\"before\"}" });
        var result = ActionFlowRunner.Run(body, Host(_ => { }));
        Assert.True(result.Completed); Assert.Equal(local ? "parent" : "changed", result.Variables["text"]); Assert.Equal(local ? 0L : 999L, result.Variables["index"]); Assert.Equal("changed", ((Dictionary<string, object>)result.Variables["dict"])["n"]);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Work_admitted_after_WaitAny_returns_remains_owned_and_its_late_failure_respects_stop_policy(bool stop)
    {
        var between = Ready(); var admission = Ready(); var late = Ready(); var release = Ready(); var each = Each(true, true, "win", "late"); each.Then.Add(ItemUrl());
        each.Inputs["waitAny"].Value = "true"; each.Inputs["concurrentThreadNum"].Value = "1"; each.Inputs["threadDelay"].Value = "1"; each.Inputs["stopIfFail"].Value = stop.ToString();
        var initial = ActionFlowRunner.Run(Program(each, Open("after")), Host(path => { if (path == "late") { late.SetResult(); Wait(release); throw new InvalidOperationException("late iteration failed"); } }) with { Wait = _ => { between.TrySetResult(); Wait(admission); return true; } });
        try { Assert.True(initial.Completed); await between.Task.WaitAsync(Timeout); Assert.False(Final(initial).IsCompleted); admission.TrySetResult(); await late.Task.WaitAsync(Timeout); Assert.False(Final(initial).IsCompleted); }
        finally { admission.TrySetResult(); release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout); Assert.Equal(!stop, final.Completed); Assert.Equal(stop, final.ShouldReportFailure); Assert.Equal(1L, final.Variables["index"]); Assert.Contains(final.Events, e => e.Error == "late iteration failed" && e.LoopPath.Single().Index == 1);
    }

    [Fact]
    public async Task Cancel_remaining_also_prevents_unadmitted_iterations_without_canceling_the_main_continuation()
    {
        var between = Ready(); var admission = Ready(); var calls = new ConcurrentQueue<string>(); var each = Each(true, true, "a", "b", "c"); each.Then.Add(ItemUrl());
        each.Inputs["waitAny"].Value = "true"; each.Inputs["cancelRemainingOnWaitAny"].Value = "true"; each.Inputs["threadDelay"].Value = "1"; each.Inputs["concurrentThreadNum"].Value = "1";
        var initial = ActionFlowRunner.Run(Program(each, Open("after")), Host(calls.Enqueue) with { Wait = _ => { between.TrySetResult(); Wait(admission); return true; } });
        try { Assert.True(initial.Completed); await between.Task.WaitAsync(Timeout); Assert.Contains("after", calls); Assert.False(Final(initial).IsCompleted); }
        finally { admission.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout); Assert.True(final.Completed); Assert.False(final.Cancelled); Assert.Equal(new[] { "a", "after" }, calls); Assert.Equal(0L, final.Variables["index"]);
    }

    [Fact]
    public async Task Timeout_clock_starts_only_after_all_admissions_and_leaves_unfinished_work_owned()
    {
        var first = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously); var second = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = Ready(); var clockStarted = Ready(); var below = Ready(); long clock = 0; int reads = 0;
        var registered = new ConcurrentBag<Task<ActionFlowResult>>(); var unwaited = new ConcurrentBag<Task<ActionFlowResult>>();
        var scheduler = new ActionEachScheduler(2, new(0, 1, 10, false, false, true), (_, index) => { if (index == 0) { entered.TrySetResult(); return first.Task; } return second.Task; },
            () => false, _ => true, () => { if (Interlocked.Increment(ref reads) == 1) clockStarted.TrySetResult(); long now = Volatile.Read(ref clock); if (now == 1009) below.TrySetResult(); return now; }, registered.Add,
            ex => new(false, false, new Dictionary<string, object>(), [new("each", ActionEach.Key, false, ex.Message)]));
        var running = Task.Run(() => scheduler.Wait((tasks, _) => { foreach (var task in tasks) unwaited.Add(task); }, false));
        try
        {
            await entered.Task.WaitAsync(Timeout); Volatile.Write(ref clock, 1000); Assert.Equal(0, reads); Assert.False(running.IsCompleted);
            first.SetResult(Success()); await clockStarted.Task.WaitAsync(Timeout); Volatile.Write(ref clock, 1009); await below.Task.WaitAsync(Timeout); Assert.False(running.IsCompleted);
            Volatile.Write(ref clock, 1010); var outcome = await running.WaitAsync(Timeout); Assert.True(outcome.TimedOut); Assert.Contains(second.Task, unwaited); Assert.False(second.Task.IsCompleted);
        }
        finally { first.TrySetResult(Success()); second.TrySetResult(Success()); }
        await Task.WhenAll(registered).WaitAsync(Timeout);
    }

    [Fact]
    public async Task Admission_delay_is_between_starts_and_not_an_iteration_body_delay()
    {
        long clock = 0; var starts = new ConcurrentQueue<long>(); var registered = new ConcurrentBag<Task<ActionFlowResult>>();
        var scheduler = new ActionEachScheduler(3, new(5, 3, -1, false, false, true), (_, _) => { starts.Enqueue(Volatile.Read(ref clock)); return Task.FromResult(Success()); }, () => false,
            ms => { Interlocked.Add(ref clock, ms); return true; }, () => Volatile.Read(ref clock), registered.Add, ex => throw ex);
        var outcome = scheduler.Wait((_, _) => Assert.Fail("WaitAll"), false); Assert.False(outcome.TimedOut); Assert.Equal(new long[] { 0, 5, 10 }, starts); await Task.WhenAll(registered).WaitAsync(Timeout);
    }

    [Theory] [InlineData("sys:break", 1)] [InlineData("sys:continue", 3)]
    public void Worker_loop_control_owns_this_iteration_and_break_stops_further_admission(string control, int expected)
    {
        var each = Each(true, true, "a", "b", "c"); each.Inputs["concurrentThreadNum"].Value = "1"; each.Then.AddRange([ItemUrl(), ActionModules.Create(control), Open("unreachable")]); var calls = new List<string>();
        var result = ActionFlowRunner.Run(Program(each, Open("after")), Host(path => { Assert.NotEqual("unreachable", path); calls.Add(path); }));
        Assert.True(result.Completed); Assert.Equal(expected + 1, calls.Count); Assert.Equal("after", calls[^1]);
    }

    [Fact]
    public void Serial_mode_ignores_inactive_parallel_fields_and_reports_progress_without_reusing_the_shared_wait_window()
    {
        var each = Each(false, false, "a", "b"); each.Then.Add(ItemUrl()); each.Inputs["progressBarTitle"].Value = "progress"; each.Inputs["threadDelay"].Value = "$= invalid(";
        var windows = new List<ActionWaitTests.Window>(); var result = ActionFlowRunner.Run(Program(ActionWaitTests.WindowStep("show"), each), Host(_ => { }) with { CreateWaitWindow = (_, _) => { var window = new ActionWaitTests.Window(); windows.Add(window); return window; } });
        Assert.True(result.Completed); Assert.Equal(2, windows.Count); Assert.All(windows, window => Assert.Equal(1, window.Disposals));
        Assert.Equal("progress", windows[1].Options?.Appearance.Title); Assert.Equal("", windows[1].Options?.Appearance.ButtonText); Assert.False(windows[1].Options?.StopActionIfClose); Assert.Equal(2, windows[1].Updates);
    }

    [Theory] [InlineData("threadDelay", "-1")] [InlineData("concurrentThreadNum", "0")] [InlineData("timeoutMs", "-2")] [InlineData("useMultiThread", "\"invalid\"")]
    public void Invalid_dynamic_scheduler_values_report_the_actual_field_before_any_body_effect(string field, string expression)
    {
        var each = Each(true, true, "a"); each.Inputs[field].Value = "$= " + expression; each.Then.Add(ItemUrl());
        var result = ActionFlowRunner.Run(Program(each), Host(_ => Assert.Fail("invalid options")));
        Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(result.Failure?.ExpressionError); Assert.Equal(each.Id, error.StepId); Assert.Equal(field, error.Field);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Worker_failure_stops_future_admission_only_when_the_module_requests_it(bool stop)
    {
        var each = Each(true, true, "a", "b", "c"); each.Then.Add(ItemUrl()); each.Inputs["stopIfFail"].Value = stop.ToString(); each.Inputs["concurrentThreadNum"].Value = "1";
        var calls = new List<string>(); var result = ActionFlowRunner.Run(Program(each, Open("after")), Host(path => { calls.Add(path); if (path == "a") throw new InvalidOperationException("iteration failed"); }));
        Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? new[] { "a" } : new[] { "a", "b", "c", "after" }, calls); Assert.Equal(false, result.Variables["ok"]);
    }

    [Fact]
    public async Task Runtime_stop_and_cleanup_failure_remain_visible_after_Each_WaitAny_returns()
    {
        var started = Ready(); var release = Ready(); var each = Each(true, true, "hold", "winner"); each.Inputs["waitAny"].Value = "true";
        var condition = ActionModules.Create("sys:if"); condition.Inputs["condition"].Value = "$= (string){item} == \"hold\"";
        var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize(); condition.Then.Add(input); condition.Else.Add(Open("winner")); each.Then.Add(condition);
        var runtime = new ActionRuntime(); var action = new ActionDefinition { Name = "each stop", Content = Program(each) };
        var initial = await runtime.RunAsync(action, Host(_ => Wait(started)) with { CreateKeyInput = canceled => { started.SetResult(); Assert.True(SpinWait.SpinUntil(canceled, Timeout)); Wait(release); throw new ActionKeyInputCleanupException(new InvalidOperationException("each cleanup failed")); } }).WaitAsync(Timeout);
        try { Assert.True(initial.Completed); Assert.True(runtime.IsRunning); Assert.Equal(1, runtime.RequestStop(action.Id)); Assert.False(Final(initial).IsCompleted); }
        finally { release.TrySetResult(); }
        var final = await Final(initial).WaitAsync(Timeout); Assert.False(final.Completed); Assert.False(final.Cancelled); Assert.True(final.ShouldReportFailure); Assert.True(final.Failure?.CleanupFailed); Assert.Equal(0, Assert.Single(final.Failure!.LoopPath).Index); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Zero_timeout_succeeds_when_the_admitted_workers_are_already_complete()
    {
        var registered = new ConcurrentBag<Task<ActionFlowResult>>();
        var scheduler = new ActionEachScheduler(3, new(0, 3, 0, false, false, true), (_, _) => Task.FromResult(Success()), () => false, _ => true, () => 0, registered.Add, ex => throw ex);
        var outcome = scheduler.Wait((_, _) => Assert.Fail("completed"), false); Assert.False(outcome.TimedOut); Assert.Equal(3, outcome.Observed.Length); await Task.WhenAll(registered).WaitAsync(Timeout);
    }

    [Fact]
    public void Nested_loop_cleanup_failure_keeps_the_actual_failed_step_and_both_iteration_frames()
    {
        var each = Each(true, true, "a"); var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "1"; repeat.Inputs["repeatDelayMs"].Value = "0";
        var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize(); repeat.Then.Add(input); each.Then.Add(repeat);
        var result = ActionFlowRunner.Run(Program(each), Host(_ => { }) with { CreateKeyInput = _ => throw new ActionKeyInputCleanupException(new InvalidOperationException("nested release failed")) });
        Assert.False(result.Completed); Assert.True(result.Failure?.CleanupFailed); Assert.Equal(input.Id, result.Failure?.StepId); Assert.Equal(new[] { each.Id, repeat.Id }, result.Failure?.LoopPath.Select(p => p.StepId)); Assert.All(result.Failure!.LoopPath, p => Assert.Equal(0L, p.Index));
    }

    [Fact]
    public void Budget_exhaustion_keeps_the_actual_nested_loop_and_its_iteration_index()
    {
        var each = Each(true, true, "a"); each.Inputs["stopIfFail"].Value = "false"; var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "-1"; repeat.Inputs["repeatDelayMs"].Value = "0"; each.Then.Add(repeat);
        var result = ActionFlowRunner.Run(Program(each), Host(_ => { }));
        Assert.False(result.Completed); Assert.True(result.Failure?.BudgetExhausted); Assert.Equal(repeat.Id, result.Failure?.StepId); Assert.Equal(new[] { each.Id, repeat.Id }, result.Failure?.LoopPath.Select(p => p.StepId)); Assert.True(result.Failure!.LoopPath[^1].Index > 0);
    }

    [Fact]
    public void A_critical_cleanup_failure_stops_new_admissions_even_when_ordinary_failures_may_continue()
    {
        var each = Each(true, true, "a", "b", "c"); each.Inputs["concurrentThreadNum"].Value = "1"; each.Inputs["stopIfFail"].Value = "false";
        var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize(); each.Then.Add(input); int calls = 0;
        var result = ActionFlowRunner.Run(Program(each), Host(_ => { }) with { CreateKeyInput = _ => { Interlocked.Increment(ref calls); throw new ActionKeyInputCleanupException(new InvalidOperationException("release failed")); } });
        Assert.False(result.Completed); Assert.True(result.Failure?.CleanupFailed); Assert.Equal(1, calls); Assert.Equal(0L, result.Variables["index"]);
    }
}
