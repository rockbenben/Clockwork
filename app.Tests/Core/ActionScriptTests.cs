using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptTests
{
    internal static ActionDefinition Script(string source, int timeout = 30) => new() { Name = "script", Content = new ScriptOperation { Source = source, TimeoutSeconds = timeout } };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null, int timeout = 30, string? input = null)
        => new ActionRuntime().Run(Script(source, timeout), host ?? new() { OpenUrl = _ => { } }, inputParameter: input);

    [Fact]
    public void Main_helpers_local_functions_and_access_static_modifiers_use_a_fresh_instance()
    {
        const string source = "public static string Main(string quicker_in_param = \"\") { static string Local(string s) => s + \"!\"; return Local(Upper(quicker_in_param)); } private static string Upper(string s) => s.ToUpperInvariant();";
        var first = Run(source, input: "one"); Assert.True(first.Completed, first.Failure?.Error); Assert.Equal("ONE!", first.ReturnValue);
        var next = Run(source, input: "two"); Assert.True(next.Completed, next.Failure?.Error); Assert.Equal("TWO!", next.ReturnValue);
        Assert.True(Run("void Main() { }").Completed); Assert.Null(Run("object Main() => null;").ReturnValue);
    }

    [Theory] [InlineData("void Main() { while(true) { } } ")] [InlineData("void Main() { for(;;); }")]
    [InlineData("void Main() { do {} while(true); }")] [InlineData("void Main() { while(true) ; }")]
    public async Task Empty_loops_observe_cooperative_cancellation(string source)
    {
        int checks = 0;
        var task = Task.Run(() => Run(source, new() { OpenUrl = _ => { }, IsCancelled = () => Interlocked.Increment(ref checks) > 100 }, timeout: 0));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.True(result.Cancelled); Assert.False(result.Completed);
    }

    [Fact]
    public void Stop_cannot_be_swallowed_and_finally_can_log()
    {
        var result = Run("void Main() { try { qk.Wait(100); } catch(Exception) { qk.Log(\"caught\"); } finally { qk.Log(\"cleanup\"); } }",
            new() { OpenUrl = _ => { }, Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message);
        Assert.False(result.Events.Single().CleanupFailed);
    }

    [Theory] [InlineData("while(true) { qk.Log(\"cleanup\"); }")] [InlineData("qk.Wait(1);")]
    [InlineData("throw new InvalidOperationException(\"cleanup\");")]
    public void Stopped_cleanup_is_bounded_and_wait_is_denied(string cleanup)
    {
        var result = Run("void Main() { try { qk.Wait(100); } finally { " + cleanup + " } }", new() { OpenUrl = _ => { }, Wait = _ => false });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed);
        Assert.InRange(result.ScriptLogs.Count, 0, 255);
        if (cleanup.StartsWith("qk.Wait")) Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void Timeout_includes_form_time_zero_disables_it_and_default_is_thirty_seconds()
    {
        long now = 0; int forms = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Preview), MonotonicMilliseconds = () => now,
            ReadScriptParameters = (_, _) => { forms++; now += 31_000; return new Dictionary<string, object?> { ["text"] = "entered" }; } };
        var result = Run("string Main(string text) => text;", host); Assert.True(result.Cancelled); Assert.Equal(1, forms);
        now = 0; result = Run("string Main(string text) => text;", host, timeout: 0); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("entered", result.ReturnValue);
    }

    [Fact]
    public void Context_input_distinguishes_absence_empty_and_literal_text_without_text_fallback()
    {
        const string source = "object Main(string quicker_in_param = \"\") => new { qk.Context.Input, qk.Context.Text, Raw = quicker_in_param, qk.Context.Trigger, qk.Context.ActionId };";
        foreach (var input in new string?[] { null, "", " $= {not_evaluated} |中文 " })
        {
            var action = Script(source); var host = new ActionFlowHost { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.ContextMenu) { Text = "context text" } };
            var result = new ActionRuntime().Run(action, host, inputParameter: input); Assert.True(result.Completed, result.Failure?.Error);
            using var json = JsonDocument.Parse(Assert.IsType<string>(result.ReturnValue)); var root = json.RootElement;
            Assert.Equal(input, root.GetProperty("input").ValueKind == JsonValueKind.Null ? null : root.GetProperty("input").GetString());
            Assert.Equal(input ?? "", root.GetProperty("raw").GetString()); Assert.Equal("context text", root.GetProperty("text").GetString());
            Assert.Equal("contextMenu", root.GetProperty("trigger").GetString()); Assert.Equal(action.Id, root.GetProperty("actionId").GetString());
        }
    }

    [Fact]
    public void Main_parameter_metadata_and_typed_form_results_follow_the_target_contract()
    {
        const string source = "object Main([ActionParameter(\"Mode\", Options=\"Upper|upper\\nLower|lower\", Ask=true)] string mode=\"upper\", string? note=null, int? limit=null, bool active=true, long n=5, double d=1.5, decimal money=2m, string[] names=null, int[] ids=null, object data=null, DateTimeOffset time=default, TimeSpan delay=default) => new {mode,note,limit,active,n,d,money,names,ids,data,time,delay};";
        var schema = ActionScriptCompiler.Analyze(source); Assert.Equal(12, schema.Count); Assert.True(schema[0].Ask); Assert.False(schema[0].Required);
        var result = Run(source, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Panel), ReadScriptParameters = (request, cancelled) =>
        {
            Assert.False(cancelled()); Assert.Equal(12, request.Parameters.Count);
            return new Dictionary<string, object?> { ["mode"] = "lower", ["note"] = "typed", ["limit"] = 3, ["names"] = new[] { "a" }, ["ids"] = new[] { 1 } };
        } });
        Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal("lower", json.RootElement.GetProperty("mode").GetString()); Assert.Equal(3, json.RootElement.GetProperty("limit").GetInt32());
    }

    [Fact]
    public void Missing_required_noninteractive_parameters_fail_and_form_cancellation_does_not_run_main()
    {
        var missing = Run("string Main(string text) => text;", new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Hotkey),
            ReadScriptParameters = (_, _) => throw new InvalidOperationException("hotkey must not prompt") });
        Assert.False(missing.Completed); Assert.Equal(ActionScriptStage.Parameters, missing.Failure!.ScriptError!.Stage);
        var cancelled = Run("string Main(string text) { qk.Log(\"ran\"); return text; }", new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Preview), ReadScriptParameters = (_, _) => null });
        Assert.True(cancelled.Cancelled); Assert.Empty(cancelled.ScriptLogs);
        var defaults = Run("int Main(int n=5) => n;", new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Preview), ReadScriptParameters = (_, _) => throw new InvalidOperationException("default must not prompt") });
        Assert.True(defaults.Completed, defaults.Failure?.Error); Assert.Equal(5, defaults.ReturnValue);
    }

    [Fact]
    public void Script_return_is_received_by_a_composite_call_and_the_definition_survives_storage()
    {
        var child = Script("string Main(string quicker_in_param = \"\") => quicker_in_param.ToUpperInvariant();");
        var call = ActionCallDebugTests.Call(child.Id); call.Inputs["inputParam"].Value = "from-parent"; call.Outputs["output"] = "answer";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "answer" }], Steps = [call] } };
        var document = new ActionLibraryDocument { Actions = [parent, child] }; document.Validate(); document = ConfigStore.DeepClone(document);
        Assert.IsType<ScriptOperation>(document.Resolve(child.Id).Content);
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { } }, document);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("FROM-PARENT", result.Variables["answer"]);
    }

    [Fact]
    public void Runtime_errors_keep_the_statement_line_and_calling_action_identity()
    {
        var child = Script("object Main()\n{\n  qk.Log(\"before\");\n  return (new int[0])[4];\n}");
        var result = new ActionRuntime().Run(child, new() { OpenUrl = _ => { } }); Assert.False(result.Completed);
        Assert.Equal(child.Id, result.Failure!.ActionId); Assert.Equal(4, result.Failure.ScriptError!.Line);
    }

    [Fact]
    public void Helper_recursion_hits_a_local_limit_before_the_clr_stack_overflows()
    {
        var result = Run("int Main() => Recurse(); int Recurse() => Recurse();", timeout: 0);
        Assert.False(result.Completed); Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void Script_errors_survive_call_and_trace_boundaries_with_the_leaf_source_location()
    {
        var child = Script("object Main()\n{\n return (new int[0])[1];\n}");
        var call = ActionCallDebugTests.Call(child.Id, "true"); var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [call] } };
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { } }, new() { Actions = [child] });
        Assert.False(result.Completed); Assert.Equal(3, result.Failure!.ScriptError!.Line);
        Assert.Contains(result.Trace!.Snapshot(), r => r.Kind == ActionTraceKind.StepEnded && r.ActionId == child.Id && r.Context.ScriptError?.Line == 3);
        Assert.Contains(result.Trace.Snapshot(), r => r.Kind == ActionTraceKind.ActionEnded && r.ActionId == child.Id && r.Context.ScriptError?.Line == 3);
    }

    [Fact]
    public void Call_debug_flag_reaches_context_without_changing_the_parent_invocation()
    {
        var child = Script("bool Main() => qk.Context.Debugging;"); var call = ActionCallDebugTests.Call(child.Id, "true"); call.Outputs["output"] = "result";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "result" }], Steps = [call] } };
        var invocation = new ActionInvocation(ActionEntrySource.Panel);
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, Invocation = invocation }, new() { Actions = [child] });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("True", result.Variables["result"]); Assert.Equal(invocation, result.Invocation);
    }

    [Theory] [InlineData(16, true)] [InlineData(17, false)]
    public void Mixed_calls_count_the_root_in_the_sixteen_level_limit(int levels, bool completes)
    {
        var leaf = Script("int Main() => 1;"); var actions = new List<ActionDefinition> { leaf };
        for (int i = 1; i < levels; i++) actions.Add(new() { Name = "caller" + i, Content = new ActionProgram { Steps = [ActionCallDebugTests.Call(actions[^1].Id)] } });
        var result = new ActionRuntime().Run(actions[^1], new() { OpenUrl = _ => { } }, new() { Actions = actions });
        Assert.Equal(completes, result.Completed); if (!completes) Assert.Equal("CALL_DEPTH_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void A_called_script_does_not_open_its_automatic_main_form_from_the_parents_panel_context()
    {
        var child = Script("string Main(string text) => text;"); var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [ActionCallDebugTests.Call(child.Id)] } };
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Panel), ReadScriptParameters = (_, _) => throw new Exception("unexpected form") }, new() { Actions = [child] });
        Assert.False(result.Completed); Assert.Equal(ActionScriptStage.Parameters, result.Failure!.ScriptError!.Stage);
    }

    [Fact]
    public void Return_item_depth_and_byte_boundaries_are_enforced_for_json_and_native_containers()
    {
        Assert.True(Run("object Main() => new int[10000];").Completed);
        var deep = Run("object Main() { object x=1; for(int i=0;i<33;i++) x=new List<object>{x}; return x; }");
        Assert.Equal("LIMIT_EXCEEDED", deep.Failure!.ScriptError!.Code);
        var wide = Run("object Main() => new[] { new string('x',600000), new string('y',600000) };");
        Assert.Equal("LIMIT_EXCEEDED", wide.Failure!.ScriptError!.Code);
        var json = Run("object Main() => JsonNode.Parse(\"{\\\"ExactKey\\\": [1, true]}\");");
        Assert.True(json.Completed, json.Failure?.Error); Assert.Equal("{\"ExactKey\":[1,true]}", json.ReturnValue);
        var scalar = Run("object Main() => JsonValue.Create((uint)3);"); Assert.True(scalar.Completed, scalar.Failure?.Error);
    }

    [Theory]
    [InlineData("object Main() => new { Title=\"hello\", Result=true };", "{\"title\":\"hello\",\"result\":true}")]
    [InlineData("object Main() => new Dictionary<string,int>{{\"KeepCase\",2}};", "{\"KeepCase\":2}")]
    [InlineData("object Main() => (1,\"two\");", "{\"item1\":1,\"item2\":\"two\"}")]
    [InlineData("object Main() => new Pt(1,2);", "{\"x\":1,\"y\":2}")]
    public void Structured_return_values_use_data_only_json(string source, string expected)
    { var result = Run(source); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(expected, result.ReturnValue); }

    [Theory]
    [InlineData("object Main() => Enumerable.Range(1,5);", "CODEC_UNSUPPORTED")]
    [InlineData("object Main() => new object();", "CODEC_UNSUPPORTED")]
    [InlineData("object Main() => new int[10001];", "LIMIT_EXCEEDED")]
    [InlineData("object Main() => new string('x',1024*1024);", "LIMIT_EXCEEDED")]
    [InlineData("object Main() { var a=new List<object>(); a.Add(a); return a; }", "CODEC_UNSUPPORTED")]
    public void Return_limits_and_unsupported_objects_are_honest_failures(string source, string code)
    { var result = Run(source); Assert.False(result.Completed); Assert.Equal(ActionScriptStage.Output, result.Failure!.ScriptError!.Stage); Assert.Equal(code, result.Failure.ScriptError.Code); }
}
