using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Clockwork.Core;
using static Clockwork.Tests.Core.ActionStepGroupTests;

namespace Clockwork.Tests.Core;

public class ActionCallDebugTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal static ActionProgramStep Call(string target, string debug = "false", bool wait = true)
    {
        var step = ActionModules.Create("sys:runAction"); step.Inputs["actionId"].Value = target;
        step.Inputs["debug"].Value = debug; step.Inputs["wait"].Value = wait.ToString(); return step;
    }
    private static ActionDefinition Definition(string name, params ActionProgramStep[] steps) => new() { Name = name, Content = new ActionProgram { Steps = steps.ToList() } };

    [Fact]
    public void Catalog_uses_target_names_types_defaults_and_the_supported_operation_subset()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerRunActionContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerRunActionContract.json")));
        var module = ActionModules.Get("sys:runAction");
        Assert.Equal(fixture.RootElement.GetProperty("key").GetString(), module.Key);
        var inputs = fixture.RootElement.GetProperty("inputs").EnumerateArray().ToArray();
        Assert.Equal(inputs.Length, module.Inputs.Length);
        foreach (var port in module.Inputs)
        {
            var expected = inputs.Single(p => p.GetProperty("key").GetString() == port.Key);
            Assert.Equal(expected.GetProperty("type").GetString() switch { "Enum" => ActionValueType.Text, "Boolean" => ActionValueType.Boolean, _ => ActionValueType.Text }, port.Type);
            Assert.Equal(expected.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.False(port.LiteralOnly);
        }
        foreach (var port in module.Outputs)
        {
            var expected = fixture.RootElement.GetProperty("outputs").EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
            Assert.Equal(expected.GetProperty("type").GetString(), port.Type.ToString());
        }
        Assert.Equal(4, module.Outputs.Length);
        var supported = fixture.RootElement.GetProperty("selections").GetProperty("type").GetProperty("items").EnumerateArray()
            .Select(p => p.GetProperty("value").GetString()).Order();
        Assert.Equal(supported, ActionModules.ActionOperations.Select(p => p.Key).Order());
        Assert.True(ActionModules.UsesActionInput("StartAction", "debug")); Assert.True(ActionModules.UsesActionInput("StartCurrentAction", "debug"));
        Assert.False(ActionModules.UsesActionInput("StopAction", "debug")); Assert.False(ActionModules.UsesActionInput("GetRunningActionCount", "debug"));
        var oldOutput = Call("target"); oldOutput.Outputs["actionName"] = "name";
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(new() { Variables = [new() { Name = "name" }], Steps = [oldOutput] }));
    }

    [Theory] [InlineData("literal", true)] [InlineData("variable", true)] [InlineData("expression", true)]
    [InlineData("literal", false)] [InlineData("variable", false)] [InlineData("expression", false)]
    public async Task Debug_flag_captures_only_the_called_tree_and_reports_once_without_pausing(string mode, bool wait)
    {
        var childStep = Open("child-secret"); var child = Definition("child", childStep, Stop());
        var call = Call(child.Id, mode == "literal" ? "true" : "$= {enabled}", wait); if (mode == "variable") call.Inputs["debug"] = new() { Variable = "enabled" };
        call.Inputs["inputParam"].Value = "parent-argument";
        var parent = Definition("parent", call, Open("parent-secret")); ((ActionProgram)parent.Content).Variables = [new() { Name = "enabled", Type = ActionValueType.Boolean, DefaultValue = "true" }];
        var reports = new ConcurrentQueue<ActionTraceReport>(); var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = await new ActionRuntime().RunAsync(parent, new() { OpenUrl = _ => { }, ReportTrace = report => { reports.Enqueue(report); ready.TrySetResult(); } }, new() { Actions = [child] }).WaitAsync(Timeout);
        await ready.Task.WaitAsync(Timeout); var report = Assert.Single(reports); Assert.True(result.Completed); Assert.Same(result.Trace, report.Trace);
        Assert.False(report.Trace.CaptureValues); Assert.Equal(child.Id, report.ActionId); Assert.Equal(child.Name, report.ActionName);
        var records = report.Trace.Snapshot(); Assert.Single(records, r => r.InvocationId == report.InvocationId && r.Kind == ActionTraceKind.ActionEnded);
        Assert.Contains(records, r => r.Context.StepId == childStep.Id && r.Kind == ActionTraceKind.Input && r.Port == "url" && r.Value?.Preview == "https://example.com/child-secret");
        Assert.All(records.Where(r => r.ActionId == parent.Id), r => { Assert.Null(r.Value?.Preview); Assert.Null(r.Source); });
    }

    [Fact]
    public void Default_false_does_not_record_values_or_report_but_inherits_an_explicit_parent_capture()
    {
        var leaf = Open("secret"); var child = Definition("child", leaf); var parent = Definition("parent", Call(child.Id)); int reports = 0;
        var runtime = new ActionRuntime(); var host = new ActionFlowHost { OpenUrl = _ => { }, ReportTrace = _ => reports++ };
        var document = new ActionLibraryDocument { Actions = [child] };
        var normal = runtime.Run(parent, host, document); Assert.True(normal.Completed); Assert.Equal(0, reports);
        Assert.All(normal.Trace!.Snapshot(), record => Assert.Null(record.Value?.Preview));
        var inherited = runtime.Run(parent, host with { Trace = new(true) }, document); Assert.True(inherited.Completed); Assert.Equal(0, reports);
        Assert.Contains(inherited.Trace!.Snapshot(), record => record.Context.StepId == leaf.Id && record.Value?.Preview == "https://example.com/secret");
    }

    [Fact]
    public void Each_visit_resolves_the_debug_flag_again_without_changing_the_parent_capture_policy()
    {
        var leaf = Open("secret"); var child = Definition("child", leaf); var call = Call(child.Id, "$= {index} == 1");
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Inputs["repeatDelayMs"].Value = "0"; loop.Outputs["count"] = "index"; loop.Then.Add(call);
        var parent = Definition("parent", loop); ((ActionProgram)parent.Content).Variables = [new() { Name = "index", Type = ActionValueType.Integer }]; var reports = new List<ActionTraceReport>();
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, ReportTrace = reports.Add }, new() { Actions = [child] });
        Assert.True(result.Completed); var report = Assert.Single(reports);
        var inputs = result.Trace!.Snapshot().Where(r => r.Context.StepId == leaf.Id && r.Kind == ActionTraceKind.Input && r.Port == "url").ToArray();
        Assert.Equal(2, inputs.Length); Assert.Null(inputs[0].Value?.Preview); Assert.NotNull(inputs[1].Value?.Preview); Assert.Equal(report.InvocationId, inputs[1].InvocationId);
        Assert.All(result.Trace.Snapshot().Where(r => r.ActionId == parent.Id), r => Assert.Null(r.Value?.Preview));
    }

    [Fact]
    public void Invalid_active_debug_expression_has_a_field_location_and_inactive_values_are_not_evaluated()
    {
        var child = Definition("child", Open("must-not-open")); var call = Call(child.Id, "$= 42"); var parent = Definition("parent", call);
        var runtime = new ActionRuntime(); int reports = 0;
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("must not run"), ReportTrace = _ => reports++ };
        var result = runtime.Run(parent, host, new() { Actions = [child] }); Assert.False(result.Completed);
        Assert.Equal("debug", result.Failure?.ExpressionError?.Field); Assert.Equal(call.Id, result.Failure?.ExpressionError?.StepId); Assert.Equal(0, reports); Assert.False(runtime.IsRunning);
        call.Inputs["type"].Value = "GetRunningActionCount"; call.Inputs["actionId"].Value = parent.Id; call.Inputs["debug"].Value = "$= )";
        call.Outputs["count"] = "count"; ((ActionProgram)parent.Content).Variables = [new() { Name = "count", Type = ActionValueType.Number }];
        result = runtime.Run(parent, host); Assert.True(result.Completed); Assert.Equal(1d, result.Variables["count"]); Assert.Equal(0, reports);
    }

    [Fact]
    public void Suppressed_debug_regions_still_hide_called_values_even_when_the_call_requests_a_report()
    {
        var leaf = Open("secret"); var child = Definition("child", leaf); var group = Group(false, Call(child.Id, "true")); group.Inputs["skipWhenDebugging"].Value = "true";
        var parent = new ActionDefinition { Name = "parent", Content = Body(group) }; ActionTraceReport? report = null;
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, ReportTrace = value => report = value }, new() { Actions = [child] });
        Assert.True(result.Completed); Assert.NotNull(report);
        var records = report.Trace.Snapshot().Where(r => r.InvocationId == report.InvocationId).ToArray(); Assert.NotEmpty(records);
        Assert.All(records, r => Assert.True(r.Context.SuppressDebug)); Assert.DoesNotContain(records, r => r.Kind is ActionTraceKind.Input or ActionTraceKind.Output);
    }

    [Fact]
    public void Report_failure_is_a_recording_fault_and_does_not_change_the_action_result()
    {
        int calls = 0; var child = Definition("child", Open("once")); var parent = Definition("parent", Call(child.Id, "true"));
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => calls++, ReportTrace = _ => throw new InvalidOperationException("report unavailable") }, new() { Actions = [child] });
        Assert.True(result.Completed); Assert.Equal(1, calls); Assert.Equal(1, result.Trace!.RecordingFaults);
    }

    [Fact]
    public async Task WaitAny_reports_after_owned_cleanup_and_late_failure_without_delaying_the_caller()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource<ActionTraceReport>(TaskCreationOptions.RunContinuationsAsynchronously); int reports = 0;
        var slow = Open("hold"); var child = new ActionDefinition { Name = "child", Content = Body(ActionWaitAnyTests.Any(false, false, slow, Open("winner"))) };
        var parent = Definition("parent", Call(child.Id, "true"), Open("parent-after")); var runtime = new ActionRuntime();
        var result = await runtime.RunAsync(parent, new() { OpenUrl = url => {
            if (url.EndsWith("hold", StringComparison.Ordinal)) { entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); throw new InvalidOperationException("late failure"); }
            if (url.EndsWith("winner", StringComparison.Ordinal)) entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
        }, ReportTrace = report => { Interlocked.Increment(ref reports); ready.TrySetResult(report); } }, new() { Actions = [child] }).WaitAsync(Timeout);
        try { Assert.True(result.Completed); Assert.False(ready.Task.IsCompleted); Assert.Equal(1, runtime.RunningCount(child.Id)); }
        finally { release.TrySetResult(); }
        var final = await ready.Task.WaitAsync(Timeout); Assert.Equal(1, reports); Assert.Equal(0, runtime.RunningCount(child.Id));
        Assert.Contains(final.Trace.Snapshot(), r => r.Kind == ActionTraceKind.ActionEnded && r.InvocationId == final.InvocationId && r.Outcome == ActionTraceOutcome.Failed && r.Context.Error == "late failure");
    }

    [Fact]
    public void Called_action_output_is_text_even_when_Stop_returns_a_number()
    {
        var stop = Stop(); stop.Inputs["return"].Value = "$= 7"; var child = Definition("child", stop); var call = Call(child.Id); call.Outputs["output"] = "answer";
        var parent = Definition("parent", call); ((ActionProgram)parent.Content).Variables = [new() { Name = "answer", Type = ActionValueType.Any }];
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { } }, new() { Actions = [child] });
        Assert.True(result.Completed); Assert.Equal("7", Assert.IsType<string>(result.Variables["answer"]));
    }
}
