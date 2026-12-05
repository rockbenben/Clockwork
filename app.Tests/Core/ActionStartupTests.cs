using System.IO;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionStartupTests
{
    private static ActionDefinition Echo()
    {
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {quicker_in_param}";
        return new() { Name = "shared", Content = new ActionProgram { Steps = [stop] } };
    }
    private static ActionLibraryDocument Document(ActionDefinition action, int count = 1)
        => new() { Actions = [action], StartupTriggers = Enumerable.Range(0, count)
            .Select(i => new ActionStartupTrigger { ActionId = action.Id, Enabled = true, InputParameter = "  value " + i + "  " }).ToList() };
    private static Task<bool> NoWait(int _) => throw new Exception("unexpected wait");

    [Fact]
    public async Task A_private_body_round_trips_and_runs_without_registering_as_a_shared_action()
    {
        var body = Echo();
        var document = new ActionLibraryDocument { StartupTriggers = [new() {
            Snapshot = body, Enabled = true, InputParameter = "direct", DelayMs = 12 }] };
        var directory = Directory.CreateTempSubdirectory("cw-private-startup-");
        try
        {
            var path = Path.Combine(directory.FullName, ActionLibrary.FileName);
            new ActionLibrary(path).Save(document);
            var loaded = new ActionLibrary(path).Document;
            Assert.Empty(loaded.Actions);
            Assert.Null(ActionRuntime.Find(loaded, body.Id));
            Assert.Equal(body.Id, Assert.Single(loaded.StartupTriggers).Snapshot!.Id);

            var plan = new ActionStartupPlan(loaded);
            ((ActionProgram)loaded.StartupTriggers[0].Snapshot!.Content).Steps.Clear();
            var events = new List<string>();
            var execution = await plan.RunAsync(async (entry, action, catalog, budget) =>
            {
                Assert.Null(ActionRuntime.Find(catalog, action.Id));
                var result = await new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { } }, catalog, entry.InputParameter, budget: budget);
                events.Add(Assert.IsType<string>(result.ReturnValue));
                return result;
            }, delay => { events.Add($"delay:{delay}"); return Task.FromResult(true); }, () => false);

            Assert.Equal(new[] { body.Name }, plan.Names);
            Assert.Equal(new[] { "delay:12", "direct" }, events);
            Assert.Equal(0, execution.Summary.Fail);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void A_private_workflow_reports_calls_to_shared_actions_and_rejects_mixed_targets()
    {
        var shared = Echo();
        var body = ActionDefinitions.Combine(new() { Actions = [shared, new() { Id = "other", Name = "Other" }] }, [shared.Id, "other"]);
        var trigger = new ActionStartupTrigger { Snapshot = body };
        var catalog = new ActionLibraryDocument { Actions = [shared], StartupTriggers = [trigger] };
        var references = new ActionReferenceIndex(catalog).ForAction(shared.Id);
        Assert.Contains(references, r => r.SourceActionId == body.Id && !r.Indirect && r.Confidence == ActionReferenceConfidence.Confirmed);
        Assert.Contains(references, r => r.Kind == ActionReferenceKind.Startup && r.Indirect && r.Location.StartsWith(trigger.Id));
        Assert.Empty(ActionReferenceIndex.EntriesOnly(catalog, []).ForEntries(shared.Id));
        trigger.ActionId = shared.Id;
        Assert.Throws<InvalidDataException>(() => catalog.Validate(validateContent: false));
    }

    [Fact]
    public async Task Entry_delays_surround_the_body_and_after_delay_cancellation_stops_the_next_entry()
    {
        var document = Document(Echo(), 2); document.StartupTriggers[0].DelayMs = 10; document.StartupTriggers[0].AfterDelayMs = 20;
        List<string> events = [];
        var result = await new ActionStartupPlan(document).RunAsync((_, _, _, _) => {
            events.Add("run"); return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []));
        }, delay => { events.Add("wait:" + delay); return Task.FromResult(delay != 20); }, () => false);
        Assert.Equal(new[] { "wait:10", "run", "wait:20" }, events); Assert.True(result.Summary.Stopped); Assert.Equal(1, result.Summary.Total);
    }

    [Fact]
    public void Metadata_rejects_dangling_duplicate_negative_and_multiline_rules_including_disabled_ones()
    {
        var document = Document(Echo()); document.Validate();
        Action<ActionStartupTrigger>[] corruptions = [entry => entry.ActionId = "missing", entry => entry.Id = "",
            entry => entry.DelayMs = -1, entry => entry.AfterDelayMs = -1, entry => entry.InputParameter = "a\nb", entry => entry.InputParameter = null!];
        foreach (var corrupt in corruptions)
        {
            var broken = ConfigStore.DeepClone(document); broken.StartupTriggers[0].Enabled = false; corrupt(broken.StartupTriggers[0]);
            Assert.Throws<InvalidDataException>(() => broken.Validate());
        }
        var duplicate = ConfigStore.DeepClone(document); duplicate.StartupTriggers.Add(duplicate.StartupTriggers[0]);
        Assert.Throws<InvalidDataException>(() => duplicate.Validate());
        document.StartupTriggers = null!; Assert.Throws<InvalidDataException>(() => document.Validate());
    }

    [Fact]
    public void Saved_rules_keep_identity_order_and_independent_references_and_deletion_removes_only_the_rule()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-startup-model-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var action = Echo(); var document = Document(action, 2); document.StartupTriggers[1].Enabled = false;
            document.StartupTriggers[1].DelayMs = 321;
            document.PanelLocations.Add(new() { ActionId = action.Id });
            document.HotkeyTriggers.Add(new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" });
            var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(document);
            var loaded = new ActionLibrary(path).Document;
            Assert.Equal(document.StartupTriggers.Select(e => e.Id), loaded.StartupTriggers.Select(e => e.Id));
            Assert.Equal("  value 1  ", loaded.StartupTriggers[1].InputParameter); Assert.Equal(321, loaded.StartupTriggers[1].DelayMs);
            var index = new ActionReferenceIndex(loaded);
            Assert.Equal(2, index.ForAction(action.Id).Count(r => r.Kind == ActionReferenceKind.Startup));
            loaded.StartupTriggers.RemoveAt(0); library.Save(loaded);
            loaded = new ActionLibrary(path).Document;
            Assert.Single(loaded.Actions); Assert.Single(loaded.PanelLocations); Assert.Single(loaded.HotkeyTriggers);
            Assert.Equal(2, index.ForAction(action.Id).Count(r => r.Kind == ActionReferenceKind.Startup));
            Assert.Single(new ActionReferenceIndex(loaded).ForAction(action.Id), r => r.Kind == ActionReferenceKind.Startup);
            Assert.Empty(new ActionStartupPlan(loaded).Names);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task The_plan_freezes_bodies_parameters_order_and_enabled_state_before_confirmation()
    {
        var action = Echo(); var document = Document(action, 3); document.StartupTriggers[1].Enabled = false;
        var plan = new ActionStartupPlan(document);
        ((ActionProgram)action.Content).Steps[0].Inputs["return"].Value = "changed";
        action.Name = "renamed"; document.StartupTriggers.Reverse(); document.StartupTriggers.ForEach(e => e.InputParameter = "changed");
        document.Actions.Clear();
        var returned = new List<object?>();
        var result = await plan.RunAsync(async (entry, definition, catalog, budget) =>
        {
            var execution = await new ActionRuntime().RunAsync(definition, new() { OpenUrl = _ => { } }, catalog, entry.InputParameter, budget: budget);
            returned.Add(execution.ReturnValue); return execution;
        }, NoWait, () => false);
        Assert.Equal(new[] { "shared", "shared" }, plan.Names);
        Assert.Equal(new object?[] { "  value 0  ", "  value 2  " }, returned);
        Assert.Equal(2, result.Summary.Total); Assert.Equal(0, result.Summary.Fail);
        Assert.DoesNotContain("value", string.Join("", result.LogLines));
    }

    [Fact]
    public async Task Delay_and_top_level_completion_are_awaited_before_the_next_entry()
    {
        var document = Document(Echo(), 2); document.StartupTriggers[0].DelayMs = 123;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRun = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        var running = new ActionStartupPlan(document).RunAsync((entry, _, _, _) =>
        {
            Interlocked.Increment(ref started); ready.TrySetResult();
            return entry.Id == document.StartupTriggers[0].Id ? releaseRun.Task : Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []));
        }, ms => { Assert.Equal(123, ms); return releaseWait.Task; }, () => false);
        Assert.Equal(0, Volatile.Read(ref started)); releaseWait.SetResult(true);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.Equal(1, Volatile.Read(ref started));
        releaseRun.SetResult(new(true, false, new Dictionary<string, object>(), []));
        Assert.Equal(2, (await running.WaitAsync(TimeSpan.FromSeconds(10))).Summary.Total);
    }

    [Fact]
    public async Task Individual_failure_cancellation_and_host_exception_do_not_abort_later_entries()
    {
        int runs = 0;
        var result = await new ActionStartupPlan(Document(Echo(), 3)).RunAsync((_, _, _, _) =>
        {
            runs++;
            if (runs == 1) throw new IOException("host failure");
            return Task.FromResult(new ActionFlowResult(runs == 3, runs == 2, new Dictionary<string, object>(), []));
        }, NoWait, () => false);
        Assert.Equal(3, runs); Assert.Equal(3, result.Summary.Total); Assert.Equal(1, result.Summary.Fail);
        Assert.False(result.Summary.Stopped); Assert.Contains(result.LogLines, line => line.Contains("host failure"));
    }

    [Fact]
    public async Task Cancellation_before_during_delay_and_after_a_body_prevents_later_side_effects()
    {
        var document = Document(Echo(), 2);
        var plan = new ActionStartupPlan(document);
        var cancelled = await plan.RunAsync((_, _, _, _) => throw new Exception("must not run"), NoWait, () => true);
        Assert.True(cancelled.Summary.Stopped); Assert.Equal(0, cancelled.Summary.Total);
        document.StartupTriggers[0].DelayMs = 1;
        cancelled = await new ActionStartupPlan(document).RunAsync((_, _, _, _) => throw new Exception("must not run"), _ => Task.FromResult(false), () => false);
        Assert.True(cancelled.Summary.Stopped); Assert.Equal(0, cancelled.Summary.Total);
        bool stop = false;
        cancelled = await plan.RunAsync((_, _, _, _) =>
        { stop = true; return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), [])); }, NoWait, () => stop);
        Assert.True(cancelled.Summary.Stopped); Assert.Equal(1, cancelled.Summary.Total);
    }

    [Fact]
    public async Task Sequential_roots_and_nested_bodies_share_the_startup_budget()
    {
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = (RunBudget.MaxRunSteps / 2).ToString();
        repeat.Inputs["repeatDelayMs"].Value = "0";
        var action = new ActionDefinition { Name = "loop", Content = new ActionProgram { Steps = [repeat] } };
        int runs = 0; var runtime = new ActionRuntime();
        var result = await new ActionStartupPlan(Document(action, 3)).RunAsync((entry, definition, catalog, budget) =>
        { runs++; return runtime.RunAsync(definition, new() { OpenUrl = _ => { } }, catalog, entry.InputParameter, budget: budget); }, NoWait, () => false);
        Assert.Equal(2, runs); Assert.True(result.Summary.Truncated); Assert.True(result.Summary.Stopped);
        Assert.False(runtime.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_real_orchestrator_passes_rule_identity_interaction_and_the_captured_target(bool boot)
    {
        var document = Document(Echo(), 2); var invocations = new List<ActionInvocation>(); var targets = new List<nint>();
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new AppDiagnostics(() => Path.GetTempPath()));
        runner.CreateLibraryHost = (invocation, target) => { invocations.Add(invocation); targets.Add(target); return new() { OpenUrl = _ => { }, Invocation = invocation }; };
        var result = await runner.RunStartupActionsAsync(new(document), boot, 42);
        Assert.Equal(2, result.Summary.Total); Assert.Equal(0, result.Summary.Fail); Assert.False(runner.IsRunning);
        Assert.All(invocations, invocation => { Assert.Equal(ActionEntrySource.Startup, invocation.Source); Assert.Equal(!boot, invocation.Interactive); });
        Assert.Equal(document.StartupTriggers.Select(e => e.Id), invocations.Select(i => i.SourceId));
        Assert.All(targets, target => Assert.Equal(boot ? 0 : 42, target));
    }

    [Fact]
    public async Task A_waiting_startup_list_stays_in_the_stop_gate_and_global_stop_interrupts_it()
    {
        var document = Document(Echo()); document.StartupTriggers[0].DelayMs = int.MaxValue;
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new AppDiagnostics(() => Path.GetTempPath()));
        runner.CreateLibraryHost = (_, _) => throw new Exception("cancelled delay must not admit an action");
        try
        {
            var running = runner.RunStartupActionsAsync(new(document), true, 0);
            Assert.True(runner.IsRunning); StopSignal.Request();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(result.Summary.Stopped); Assert.Equal(0, result.Summary.Total); Assert.False(runner.IsRunning);
        }
        finally { StopSignal.Clear(); }
    }

    [Fact]
    public void Preview_lists_only_the_frozen_enabled_action_references()
    {
        var document = Document(Echo(), 3); document.StartupTriggers[1].Enabled = false;
        var preview = LaunchPreview.Build(new ActionStartupPlan(document).Names, maxLines: 1);
        Assert.Equal(2, preview.total); Assert.Single(preview.lines); Assert.Contains("shared", preview.lines[0]); Assert.Equal(1, preview.more);
    }
    [Fact]
    public async Task Boot_readiness_and_clamped_delay_precede_entry_delay_and_execution_without_legacy_planning()
    {
        var document = Document(Echo()); document.StartupTriggers[0].DelayMs = 7; var events = new List<string>();
        var result = await new ActionStartupPlan(document).RunAsync((entry, action, snapshot, budget) => {
            events.Add("run"); return Task.FromResult(ActionFlowRunner.Run(action.Content, new ActionFlowHost { OpenUrl = _ => { } }));
        }, ms => { events.Add("wait:" + ms); return Task.FromResult(true); }, () => false,
            boot: new(int.MaxValue, true), ready: () => { events.Add("ready"); return Task.FromResult(new ReadyResult(false, 1500, true, false)); });
        Assert.Equal(new[] { "ready", "wait:600000", "wait:7", "run" }, events); Assert.Equal(1, result.Summary.Total); Assert.NotNull(result.BootNote); Assert.False(result.Summary.Stopped);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Stop_before_boot_gates_or_during_delay_never_runs_an_entry(bool alreadyStopped)
    {
        int waits = 0; var result = await new ActionStartupPlan(Document(Echo())).RunAsync((_, _, _, _) => throw new Exception("must not run"),
            _ => { waits++; return Task.FromResult(false); }, () => alreadyStopped, boot: new(5, false));
        Assert.Equal(alreadyStopped ? 0 : 1, waits); Assert.True(result.Summary.Stopped); Assert.Equal(0, result.Summary.Total);
    }
    [Fact]
    public async Task A_manual_run_does_not_invoke_the_boot_readiness_or_global_delay()
    {
        var result = await new ActionStartupPlan(Document(Echo())).RunAsync((_, action, _, _) => Task.FromResult(ActionFlowRunner.Run(action.Content, new ActionFlowHost { OpenUrl = _ => { } })),
            NoWait, () => false, ready: () => throw new Exception("not a boot invocation"));
        Assert.Equal(1, result.Summary.Total); Assert.Null(result.BootNote);
    }
}
