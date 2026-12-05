using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptCallTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    private static ActionDefinition Caller(string source = "object Main() => qk.Actions.Call(\"child\", qk.Context.Input);") => ActionScriptTests.Script(source);
    private static ActionLibraryDocument Catalog(ActionDefinition caller, params ActionDefinition[] targets) => new() { Actions = targets.Append(caller).ToList() };
    private static ActionDefinition Child(string source) { var action = ActionScriptTests.Script(source); action.Id = "child"; action.Name = "child title"; return action; }

    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" $= {literal} |中文 ")] [InlineData("one\r\ntwo\nthree")]
    public void Raw_input_preserves_absence_empty_whitespace_expressions_and_newlines(string? input)
    {
        var child = Child("object Main(string quicker_in_param = \"\") => new { Input = qk.Context.Input, Raw = quicker_in_param };");
        var caller = Caller("object Main() => qk.Actions.Call(\"child\", " + JsonSerializer.Serialize(input) + ");");
        var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, child)); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal(input, json.RootElement.GetProperty("input").GetString()); Assert.Equal(input ?? "", json.RootElement.GetProperty("raw").GetString());
    }

    [Theory] [InlineData("object Main() => null;", "null")] [InlineData("bool Main() => true;", "bool")]
    [InlineData("int Main() => 42;", "int")] [InlineData("double Main() => 1.25;", "double")]
    [InlineData("object Main() => new { Value = 7 };", "json")]
    public void Call_returns_the_childs_actual_output_without_forcing_scalar_text(string source, string kind)
    {
        var child = Child(source); var caller = Caller(); var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, child));
        Assert.True(result.Completed, result.Failure?.Error);
        switch (kind) {
            case "null": Assert.Null(result.ReturnValue); break;
            case "bool": Assert.Equal(true, result.ReturnValue); break;
            case "int": Assert.Equal(42, result.ReturnValue); break;
            case "double": Assert.Equal(1.25d, result.ReturnValue); break;
            default: Assert.Equal("{\"value\":7}", result.ReturnValue); break;
        }
    }

    [Fact]
    public void An_omitted_call_input_does_not_inherit_the_parents_raw_input()
    {
        var child = Child("object Main(string quicker_in_param = \"\") => new { Input = qk.Context.Input, Raw = quicker_in_param };");
        var caller = Caller("object Main() => qk.Actions.Call(\"child\");");
        var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, child), "outer input"); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!); Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("input").ValueKind);
        Assert.Equal("", json.RootElement.GetProperty("raw").GetString());
    }

    [Theory] [InlineData("object Main() => new object();", "CODEC_UNSUPPORTED")] [InlineData("int Main() => missing;", "CS0103")]
    public void Callee_compile_and_output_failures_remain_machine_readable_in_detail(string source, string detail)
    {
        var child = Child(source); var caller = Caller("string Main() { try { qk.Actions.Call(\"child\"); return \"bad\"; } catch(ActionApiException e) { return e.Code.Value + \"|\" + e.Detail; } }");
        var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, child)); Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal("CALL_FAILED|" + detail, result.ReturnValue);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Exact_id_or_unique_title_resolves_the_captured_child(bool byId)
    {
        var child = Child("string Main() => qk.Context.ActionId;"); var caller = Caller("object Main() => qk.Actions.Call(qk.Context.Input!);");
        var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, child), byId ? child.Id : child.Name);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(child.Id, result.ReturnValue);
    }

    [Fact]
    public void The_error_code_value_object_can_participate_in_structured_script_output()
    {
        var caller = Caller("object Main() { try { return qk.Actions.Call(\"missing\"); } catch(ActionApiException e) { return new { e.Code, e.OperationId, e.Detail }; } }");
        var result = new ActionRuntime().Run(caller, Host()); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal("INVALID_ARGUMENT", json.RootElement.GetProperty("code").GetProperty("value").GetString());
        Assert.Equal("Actions.Call", json.RootElement.GetProperty("operationId").GetString()); Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("detail").ValueKind);
    }

    [Fact]
    public void Script_failures_expose_target_error_fields_and_the_original_inner_exception()
    {
        var child = Child("object Main() { throw new InvalidOperationException(\"boom\"); }");
        var caller = Caller("object Main() { try { return qk.Actions.Call(\"child\"); } catch (ActionApiException e) { return new { Code = e.Code.Value, Match = e.Code == ActionErrorCode.CallFailed, e.OperationId, e.Detail, Inner = e.InnerException!.Message, Type = e.InnerException.GetType().Name }; } }");
        var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, child)); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!); var data = json.RootElement;
        Assert.Equal("CALL_FAILED", data.GetProperty("code").GetString()); Assert.True(data.GetProperty("match").GetBoolean());
        Assert.Equal("Actions.Call", data.GetProperty("operationId").GetString()); Assert.Equal("RUNTIME_ERROR", data.GetProperty("detail").GetString());
        Assert.Equal("boom", data.GetProperty("inner").GetString()); Assert.Equal(nameof(InvalidOperationException), data.GetProperty("type").GetString());
    }

    [Fact]
    public void Unhandled_call_failure_keeps_caller_location_callee_trace_and_original_host_exception()
    {
        var child = new ActionDefinition { Id = "child", Name = "url", Content = new UrlOperation { Url = "https://example.com" } };
        var caller = Caller("object Main()\n{\n return qk.Actions.Call(\"child\");\n}"); var original = new InvalidOperationException("host failed");
        var result = new ActionRuntime().Run(caller, Host() with { OpenUrl = _ => throw original }, Catalog(caller, child));
        Assert.False(result.Completed); var error = result.Failure!.ScriptError!;
        Assert.Equal("CALL_FAILED", error.Code); Assert.Equal("Actions.Call", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(caller.Id, result.Failure.ActionId);
        var api = Assert.IsType<ActionApiException>(error.InnerException); Assert.Same(original, api.InnerException);
        Assert.Contains(result.Trace!.Snapshot(), r => r.Kind == ActionTraceKind.ActionEnded && r.ActionId == child.Id && r.Outcome == ActionTraceOutcome.Failed);
    }

    [Theory] [InlineData("Info(null!)", "Actions.Info")] [InlineData("GetRunningCount(\"duplicate\")", "Actions.GetRunningCount")]
    [InlineData("Stop(null!)", "Actions.Stop")] [InlineData("Call(\"missing\")", "Actions.Call")]
    public void Actions_domain_failures_are_catchable_using_the_documented_error_type(string expression, string operation)
    {
        var caller = Caller("object Main() { try { qk.Actions." + expression + "; return null; } catch(ActionApiException e) { return new {Code = e.Code.Value, Match = e.Code == ActionErrorCode.InvalidArgument, e.OperationId}; } }");
        var one = new ActionDefinition { Name = "duplicate", Content = new ActionProgram() }; var two = ActionDefinitions.Fresh(one);
        var result = new ActionRuntime().Run(caller, Host(), Catalog(caller, one, two)); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal("INVALID_ARGUMENT", json.RootElement.GetProperty("code").GetString()); Assert.True(json.RootElement.GetProperty("match").GetBoolean());
        Assert.Equal(operation, json.RootElement.GetProperty("operationId").GetString());
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Callee_cancellation_bypasses_catch_and_runs_bounded_finally(bool script)
    {
        var child = script ? Child("void Main() { qk.Wait(1); }") : new ActionDefinition { Id = "child", Name = "composite", Content = new ActionProgram { Steps = [ActionStepGroupTests.Open("never")] } };
        if (!script) { var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "1"; child.Content = new ActionProgram { Steps = [delay] }; }
        var caller = Caller("string Main() { try { qk.Actions.Call(\"child\"); return \"bad\"; } catch(Exception) { qk.Log(\"caught\"); return \"caught\"; } finally { qk.Log(\"finally\"); } }");
        var runtime = new ActionRuntime(); var result = runtime.Run(caller, Host() with { Wait = _ => false }, Catalog(caller, child));
        Assert.True(result.Cancelled); Assert.DoesNotContain(result.ScriptLogs, log => log.Message == "caught");
        Assert.Contains(result.ScriptLogs, log => log.Message == "finally"); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Calls_use_the_frozen_body_even_if_the_external_catalog_changes_before_execution()
    {
        var child = Child("string Main() => \"before\";"); var caller = Caller(); var doc = Catalog(caller, child);
        var result = await new ActionRuntime().RunAsync(caller, Host(), doc, prepare: _ => {
            ((ScriptOperation)child.Content).Source = "string Main() => \"changed\";"; doc.Actions.Clear(); return Task.CompletedTask;
        }).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("before", result.ReturnValue);
    }

    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Simple_bodies_use_the_same_host_and_return_no_value(int kind)
    {
        ActionContent[] bodies = [new UrlOperation { Url = "https://example.com" }, new StartProgramOperation { Target = "app.exe" },
            new OpenFileOperation { Target = @"C:\file" }, new OpenFolderOperation { Target = @"C:\folder" }];
        var child = new ActionDefinition { Id = "child", Name = "simple", Content = bodies[kind] }; var caller = Caller(); int effects = 0;
        var result = new ActionRuntime().Run(caller, Host() with { OpenUrl = _ => effects++, Launch = (_, cancelled) => { Assert.False(cancelled()); effects++; } }, Catalog(caller, child));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Null(result.ReturnValue); Assert.Equal(1, effects);
    }

    [Fact]
    public void Called_scripts_do_not_open_their_parameter_form_from_the_callers_panel_invocation()
    {
        var child = Child("string Main(string required) => required;"); var caller = Caller();
        var result = new ActionRuntime().Run(caller, Host() with { Invocation = new(ActionEntrySource.Panel),
            ReadScriptParameters = (_, _) => throw new Exception("called script prompted") }, Catalog(caller, child));
        Assert.False(result.Completed); Assert.Equal("CALL_FAILED", result.Failure!.ScriptError!.Code); Assert.Equal("INPUT_MISSING", result.Failure.ScriptError.Detail);
    }

    [Fact]
    public async Task Called_steps_consume_the_callers_shared_budget()
    {
        var child = new ActionDefinition { Id = "child", Name = "effect", Content = new ActionProgram { Steps = [ActionStepGroupTests.Open("effect")] } };
        var caller = Caller("void Main() { for(int i=0;i<" + (RunBudget.MaxRunSteps + 1) + ";i++) qk.Actions.Call(\"child\"); }");
        ((ScriptOperation)caller.Content).TimeoutSeconds = 0; var budget = new RunBudget(); var runtime = new ActionRuntime(); int effects = 0;
        var result = await runtime.RunAsync(caller, Host() with { OpenUrl = _ => effects++ }, Catalog(caller, child), budget: budget).WaitAsync(Timeout);
        Assert.False(result.Completed); Assert.Equal("CALL_FAILED", result.Failure!.ScriptError!.Code); Assert.True(budget.Exhausted);
        Assert.Equal(RunBudget.MaxRunSteps, effects); Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(14, true)] [InlineData(15, false)]
    public void Public_subprogram_depth_remains_in_the_same_script_chain(int count, bool completes)
    {
        var subs = Enumerable.Range(0, count).Select(i => new ActionSubprogram { Name = "public " + i }).ToList();
        ActionProgramStep Call(ActionSubprogram sub) { var step = ActionModules.Create("sys:subprogram"); step.SubprogramId = sub.Id; step.SubprogramScope = ActionSubprogramScope.Public; return step; }
        for (int i = 0; i < count; i++) subs[i].Steps = [i == count - 1 ? ActionStepGroupTests.Open("leaf") : Call(subs[i + 1])];
        var child = new ActionDefinition { Id = "child", Name = "public host", Content = new ActionProgram { Steps = [Call(subs[0])] } };
        var caller = Caller(); var doc = Catalog(caller, child); doc.PublicSubprograms = subs; int effects = 0;
        var result = new ActionRuntime().Run(caller, Host() with { OpenUrl = _ => effects++ }, doc);
        Assert.Equal(completes, result.Completed); Assert.Equal(completes ? 1 : 0, effects);
        if (!completes) Assert.Equal("CALL_DEPTH_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Detail);
    }

    [Fact]
    public void The_parent_script_deadline_includes_time_inside_a_called_body()
    {
        long now = 0; int effects = 0; var child = new ActionDefinition { Id = "child", Name = "url", Content = new UrlOperation { Url = "https://example.com" } };
        var caller = Caller("string Main() { try { qk.Actions.Call(\"child\"); return \"bad\"; } catch(Exception) { return \"caught\"; } finally { qk.Log(\"cleanup\"); } }");
        ((ScriptOperation)caller.Content).TimeoutSeconds = 1;
        var result = new ActionRuntime().Run(caller, Host() with { MonotonicMilliseconds = () => now, OpenUrl = _ => { effects++; now = 2000; } }, Catalog(caller, child));
        Assert.True(result.Cancelled); Assert.Equal(1, effects); Assert.Contains(result.ScriptLogs, log => log.Message == "cleanup");
    }

    [Fact]
    public async Task Parent_stop_reaches_a_waited_child_before_it_releases_its_host()
    {
        var child = new ActionDefinition { Id = "child", Name = "selection", Content = new ActionProgram { Steps = [ActionModules.Create(ActionSelectedText.Key)] } };
        var caller = Caller(); var entered = Gate(); var release = Gate(); Func<bool>? cancelled = null; var runtime = new ActionRuntime();
        var running = runtime.RunAsync(caller, Host() with { ReadSelectedText = (_, stop) => {
            cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult(); return new(true, "text");
        } }, Catalog(caller, child));
        try { await entered.Task.WaitAsync(Timeout); Assert.Equal(1, runtime.RequestStop(caller.Id)); Assert.True(cancelled!()); Assert.Equal(1, runtime.RunningCount(child.Id)); }
        finally { release.TrySetResult(); }
        Assert.True((await running.WaitAsync(Timeout)).Cancelled); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Single_instance_rejection_is_a_call_failure_and_does_not_admit_another_child()
    {
        var child = Child("int Main() => 1;"); child.RunOptions.SingleInstance = true; var caller = Caller(); var runtime = new ActionRuntime(); var release = Gate();
        var first = runtime.RunAsync(child, Host(), prepare: _ => release.Task);
        try {
            var result = await runtime.RunAsync(caller, Host(), Catalog(caller, child)).WaitAsync(Timeout);
            Assert.False(result.Completed); Assert.Equal("CALL_FAILED", result.Failure!.ScriptError!.Code); Assert.Equal(1, runtime.RunningCount(child.Id));
        } finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
        Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(16, true)] [InlineData(17, false)]
    public void Mixed_script_and_composite_chains_share_the_target_limit(int levels, bool success)
    {
        var leaf = Child("int Main() { qk.Log(\"leaf\"); return 7; }"); var actions = new List<ActionDefinition> { leaf }; int leaves = 0;
        for (int i = 1; i < levels; i++) {
            var child = actions[^1];
            actions.Add(i % 2 == 0 || i == levels - 1 ? Caller("object Main() => qk.Actions.Call(\"" + child.Id + "\");")
                : new ActionDefinition { Name = "composite " + i, Content = new ActionProgram { Steps = [ActionCallDebugTests.Call(child.Id)] } });
        }
        var runtime = new ActionRuntime(); var result = runtime.Run(actions[^1], Host() with { ScriptLog = _ => leaves++ }, new() { Actions = actions });
        Assert.Equal(success, result.Completed); Assert.Equal(success ? 1 : 0, leaves); Assert.False(runtime.IsRunning);
        if (!success) Assert.Contains(result.Trace!.Snapshot(), r => r.Context.ScriptError?.Code == "CALL_DEPTH_LIMIT_EXCEEDED");
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Normal_script_return_keeps_wait_any_child_cleanup_alive_and_late_failure_is_reported(bool lateFailure)
    {
        var entered = Gate(); var release = Gate(); var noticed = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var group = ActionWaitAnyTests.Any(false, false, ActionModules.Create(ActionSelectedText.Key), ActionStepGroupTests.Open("winner"));
        var child = new ActionDefinition { Id = "child", Name = "background", Content = ActionStepGroupTests.Body(group) }; var caller = Caller();
        ((ScriptOperation)caller.Content).TimeoutSeconds = 1; long now = 0; var runtime = new ActionRuntime(); Func<bool>? cancelled = null;
        runtime.DetachedCompleted += (action, result) => { if (action.Id == child.Id) noticed.TrySetResult(result); };
        var initial = await runtime.RunAsync(caller, Host() with { MonotonicMilliseconds = () => now, OpenUrl = _ => entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult(), ReadSelectedText = (_, stop) => {
            cancelled = stop; entered.TrySetResult(); release.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
            if (lateFailure) throw new InvalidOperationException("late failure"); return new(true, "text");
        } }, Catalog(caller, child)).WaitAsync(Timeout);
        try { Assert.True(initial.Completed, initial.Failure?.Error); now = 2000; Assert.False(cancelled!()); Assert.Equal(1, runtime.RunningCount(child.Id)); }
        finally { release.TrySetResult(); }
        if (lateFailure) Assert.True((await noticed.Task.WaitAsync(Timeout)).ShouldReportFailure);
        var deadline = DateTime.UtcNow + Timeout; while (runtime.IsRunning && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.False(runtime.IsRunning);
    }
}
