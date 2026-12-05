using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptSubprogramTests
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    internal static ActionSubprogram Sub(params ActionProgramStep[] steps) => new()
    {
        Id = "public",
        Name = "public title",
        Variables = [
        new() { Name = "x", IsInput = true, DefaultValue = "default" },
        new() { Name = "Result_TEXT", IsOutput = true, DefaultValue = "$= {x}" },
        new() { Name = "Score", Type = ActionValueType.Number, IsOutput = true, DefaultValue = "7" },
        new() { Name = "internal", DefaultValue = "private" },
    ],
        Steps = steps.ToList()
    };
    internal static ActionDefinition Script(string source) => ActionScriptTests.Script(source);
    internal static ActionLibraryDocument Doc(ActionDefinition caller, params ActionSubprogram[] subs) => new() { Actions = [caller], PublicSubprograms = subs.ToList() };
    private static ActionFlowResult Run(string source, ActionSubprogram sub, ActionFlowHost? host = null)
    { var caller = Script(source); return new ActionRuntime().Run(caller, host ?? Host(), Doc(caller, sub)); }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saved_public_interfaces_resolve_by_id_or_title_and_return_readonly_multi_outputs(bool byId)
    {
        var sub = Sub(); var caller = Script("object Main(string quicker_in_param=\"\") { var r=qk.Actions.CallSubprogram(quicker_in_param,new Dictionary<string,object?>{[\"x\"]=\"$= literal\\nraw\"}); bool blocked=false; try { ((IDictionary<string,object?>)r).Add(\"bad\",1); } catch(NotSupportedException) { blocked=true; } return new { Value=r[\"Result_TEXT\"],Score=r[\"Score\"],r.Count,Blocked=blocked,Hidden=!r.ContainsKey(\"x\")&&!r.ContainsKey(\"internal\")}; }");
        string directory = Path.Combine(Path.GetTempPath(), "cw-script-public-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(Doc(caller, sub)); var saved = new ActionLibrary(path).Document;
            var result = new ActionRuntime().Run(saved.Resolve(caller.Id), Host(), saved, byId ? sub.Id : sub.Name);
            Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse((string)result.ReturnValue!); var data = json.RootElement;
            Assert.Equal("$= literal\nraw", data.GetProperty("value").GetString()); Assert.Equal(7d, data.GetProperty("score").GetDouble());
            Assert.Equal(2, data.GetProperty("count").GetInt32()); Assert.True(data.GetProperty("blocked").GetBoolean()); Assert.True(data.GetProperty("hidden").GetBoolean());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("$= int.Parse(\"bad\")")]
    [InlineData("$$ {x}\nraw")]
    public void Inputs_are_literal_and_returned_output_keys_keep_their_declared_case(string input)
    {
        var result = Run("object Main() => qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"x\"]=" + JsonSerializer.Serialize(input) + "});", Sub());
        Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal(input, json.RootElement.GetProperty("Result_TEXT").GetString()); Assert.Equal(2, json.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public void Supplied_inputs_skip_their_runtime_default_and_dependent_defaults_see_the_supplied_value()
    {
        var sub = Sub(); sub.Variables[0].DefaultValue = "$= int.Parse(\"bad\").ToString()";
        var result = Run("object Main()=>qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"x\"]=\"supplied\"});", sub);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Contains("supplied", (string)result.ReturnValue!);
        var caller = Script("object Main()\n{\n return qk.Actions.CallSubprogram(\"public\");\n}");
        result = new ActionRuntime().Run(caller, Host(), Doc(caller, sub)); Assert.False(result.Completed);
        var error = result.Failure!.ScriptError!; Assert.Equal("CALL_FAILED", error.Code); Assert.Equal("Actions.CallSubprogram", error.OperationId); Assert.Equal(3, error.Line);
        var api = Assert.IsType<ActionApiException>(error.InnerException); var inner = Assert.IsType<ActionExpressionException>(api.InnerException);
        Assert.Equal(sub.Id, inner.SubprogramId); Assert.Equal(caller.Id, inner.ActionId); Assert.Equal("x", inner.VariableName);
    }

    [Theory]
    [InlineData("missing", "value")]
    [InlineData("internal", "value")]
    [InlineData("X", "value")]
    [InlineData("number", "bad")]
    public void Unknown_noninput_case_mismatches_and_bad_types_are_rejected_before_steps(string key, string value)
    {
        var sub = Sub(ActionStepGroupTests.Open("must-not-run")); sub.Variables.Add(new() { Name = "number", Type = ActionValueType.Number, IsInput = true });
        string source = "string Main(){try{qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[" + JsonSerializer.Serialize(key) + "]=" + JsonSerializer.Serialize(value) + "});return \"bad\";}catch(ActionApiException e){return e.Code.Value+\"|\"+e.OperationId;}}";
        var result = Run(source, sub, Host() with { OpenUrl = _ => Assert.Fail("invalid input ran a step") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT|Actions.CallSubprogram", result.ReturnValue);
    }

    [Fact]
    public void Omitted_inputs_use_defaults_and_output_only_members_cannot_be_injected()
    {
        var result = Run("object Main()=>qk.Actions.CallSubprogram(\"public\");", Sub()); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!); Assert.Equal("default", json.RootElement.GetProperty("Result_TEXT").GetString());
        result = Run("object Main(){try{return qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"Score\"]=1});}catch(ActionApiException e){return e.Code.Value;}}", Sub());
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT", result.ReturnValue);
    }

    [Theory]
    [InlineData("null!", "INVALID_ARGUMENT")]
    [InlineData("\"missing\"", "SUBPROGRAM_NOT_FOUND")]
    public void Required_null_and_missing_targets_keep_distinct_error_codes(string argument, string code)
    {
        var caller = Script("string Main(){try{qk.Actions.CallSubprogram(" + argument + ");return \"bad\";}catch(ActionApiException e){return e.Code.Value+\"|\"+e.OperationId;}}");
        var result = new ActionRuntime().Run(caller, Host(), Doc(caller)); Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(code + "|Actions.CallSubprogram", result.ReturnValue);
    }

    [Fact]
    public void Local_subprograms_are_not_public_api_targets()
    {
        var local = new ActionSubprogram { Id = "local", Name = "local" }; var other = new ActionDefinition { Name = "other", Content = new ActionProgram { Subprograms = [local] } };
        var caller = Script("string Main(){try{qk.Actions.CallSubprogram(\"local\");return \"bad\";}catch(ActionApiException e){return (e.Code==ActionErrorCode.SubprogramNotFound).ToString();}}");
        var doc = Doc(caller); doc.Actions.Add(other); var result = new ActionRuntime().Run(caller, Host(), doc);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("True", result.ReturnValue);
    }

    [Fact]
    public void Every_call_uses_a_new_frame_and_does_not_admit_a_new_action_instance()
    {
        var increment = ActionModules.Create(ActionAssignment.Key); increment.Inputs["input"].Value = "$= {counter}+1"; increment.Outputs["output"] = "counter";
        var sub = new ActionSubprogram { Id = "public", Name = "counter", Variables = [new() { Name = "counter", Type = ActionValueType.Number, IsOutput = true }], Steps = [increment, ActionStepGroupTests.Open("count")] };
        var caller = Script("object Main(){var a=qk.Actions.CallSubprogram(\"public\");var b=qk.Actions.CallSubprogram(\"public\");return new{First=a[\"counter\"],Second=b[\"counter\"]};}");
        var runtime = new ActionRuntime(); int started = 0, effects = 0; runtime.InstanceStarted += () => started++;
        var result = runtime.Run(caller, Host() with { OpenUrl = _ => { effects++; Assert.Equal(1, runtime.RunningCount(caller.Id)); Assert.Equal(0, runtime.RunningCount(sub.Id)); } }, Doc(caller, sub));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"first\":1,\"second\":1}", result.ReturnValue); Assert.Equal(1, started); Assert.Equal(2, effects); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public void Readonly_output_maps_preserve_the_existing_reference_semantics_of_complex_values()
    {
        var sub = new ActionSubprogram { Id = "public", Name = "complex", Variables = [new() { Name = "Items", Type = ActionValueType.List, IsInput = true, IsOutput = true }, new() { Name = "Map", Type = ActionValueType.Dictionary, IsInput = true, IsOutput = true }] };
        var result = Run("object Main(){var items=new List<object>{\"before\"};var map=new Dictionary<string,object?>{[\"before\"]=1};var r=qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"Items\"]=items,[\"Map\"]=map});((List<object>)r[\"Items\"]!).Add(\"after\");((Dictionary<string,object?>)r[\"Map\"]!)[\"after\"]=2;return new{SameItems=ReferenceEquals(items,r[\"Items\"]),SameMap=ReferenceEquals(map,r[\"Map\"]),Count=items.Count,Changed=map.ContainsKey(\"after\")};}", sub);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"sameItems\":true,\"sameMap\":true,\"count\":2,\"changed\":true}", result.ReturnValue);
    }

    [Fact]
    public void Typed_tables_remain_available_as_dotnet_values_without_converting_them_to_text()
    {
        var sub = new ActionSubprogram { Id = "public", Name = "table", Variables = [new() { Name = "Table", Type = ActionValueType.Table, IsInput = true, IsOutput = true }] };
        var result = Run("object Main(){var table=new System.Data.DataTable();table.Columns.Add(\"Name\",typeof(string));table.Rows.Add(\"value\");var r=qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"Table\"]=table});var output=(System.Data.DataTable)r[\"Table\"]!;return new{Same=ReferenceEquals(table,output),Count=output.Rows.Count,Value=(string)output.Rows[0][\"Name\"]};}", sub);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"same\":true,\"count\":1,\"value\":\"value\"}", result.ReturnValue);
    }

    [Fact]
    public async Task Public_execution_uses_frozen_definitions()
    {
        var sub = Sub(); var caller = Script("object Main()=>qk.Actions.CallSubprogram(\"public\");"); var doc = Doc(caller, sub);
        var result = await new ActionRuntime().RunAsync(caller, Host(), doc, prepare: _ => { sub.Variables[0].DefaultValue = "changed"; doc.PublicSubprograms.Clear(); return Task.CompletedTask; }).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Contains("default", (string)result.ReturnValue!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Whole_action_stop_bypasses_catch_and_keeps_the_explicit_result(bool error)
    {
        var sub = Sub(ActionStepGroupTests.Stop(error, force: true));
        var result = Run("void Main(){try{qk.Actions.CallSubprogram(\"public\");qk.Log(\"tail\");}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"finally\");}}", sub);
        Assert.Equal(!error, result.Completed); Assert.False(result.Cancelled); Assert.True(result.Stopped); Assert.True(result.ForceStopped); Assert.Equal("group-return", result.ReturnValue); Assert.Equal("group-message", result.Message);
        Assert.DoesNotContain(result.ScriptLogs, log => log.Message is "tail" or "caught"); Assert.Contains(result.ScriptLogs, log => log.Message == "finally");
    }

    [Fact]
    public void A_default_stop_exits_only_the_public_frame()
    {
        var result = Run("object Main(){var r=qk.Actions.CallSubprogram(\"public\");return r[\"Result_TEXT\"];}", Sub(ActionStepGroupTests.Stop()));
        Assert.True(result.Completed, result.Failure?.Error); Assert.False(result.ForceStopped); Assert.Equal("default", result.ReturnValue);
    }

    [Fact]
    public void Callee_cancellation_stops_script_catches_and_preserves_finally()
    {
        var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "1";
        var result = Run("string Main(){try{qk.Actions.CallSubprogram(\"public\");return \"bad\";}catch(Exception){qk.Log(\"caught\");return \"caught\";}finally{qk.Log(\"finally\");}}", Sub(delay), Host() with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.DoesNotContain(result.ScriptLogs, log => log.Message == "caught"); Assert.Contains(result.ScriptLogs, log => log.Message == "finally");
    }

    [Fact]
    public void Failures_keep_the_original_cause_and_subprogram_trace()
    {
        var sub = Sub(ActionStepGroupTests.Open("fail")); var caller = Script("object Main()\n{\n return qk.Actions.CallSubprogram(\"public\");\n}"); var original = new InvalidOperationException("host failed");
        var result = new ActionRuntime().Run(caller, Host() with { OpenUrl = _ => throw original }, Doc(caller, sub)); Assert.False(result.Completed);
        var error = result.Failure!.ScriptError!; Assert.Equal("CALL_FAILED", error.Code); Assert.Equal("Actions.CallSubprogram", error.OperationId); Assert.Equal(3, error.Line);
        Assert.Same(original, Assert.IsType<ActionApiException>(error.InnerException).InnerException);
        Assert.Contains(result.Trace!.Snapshot(), row => row.Kind == ActionTraceKind.StepEnded && row.Context.SubprogramId == sub.Id && row.Context.SubprogramScope == ActionSubprogramScope.Public && row.Outcome == ActionTraceOutcome.Failed);
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void Public_frames_and_the_script_root_share_the_sixteen_level_limit(int count, bool completes)
    {
        var subs = Enumerable.Range(0, count).Select(i => new ActionSubprogram { Name = "sub " + i }).ToList();
        for (int i = 0; i < count - 1; i++) { var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = subs[i + 1].Id; call.SubprogramScope = ActionSubprogramScope.Public; subs[i].Steps = [call]; }
        int effects = 0; subs[^1].Steps = [ActionStepGroupTests.Open("leaf")];
        var caller = Script("object Main()=>qk.Actions.CallSubprogram(" + JsonSerializer.Serialize(subs[0].Id) + ");");
        var result = new ActionRuntime().Run(caller, Host() with { OpenUrl = _ => effects++ }, Doc(caller, subs.ToArray())); Assert.Equal(completes, result.Completed); Assert.Equal(completes ? 1 : 0, effects);
        if (!completes) Assert.Equal("CALL_DEPTH_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Detail);
    }

    [Fact]
    public async Task Public_steps_consume_the_same_budget_as_the_calling_script()
    {
        var sub = Sub(ActionStepGroupTests.Open("effect")); var caller = Script("void Main(){for(int i=0;i<" + (RunBudget.MaxRunSteps + 1) + ";i++)qk.Actions.CallSubprogram(\"public\");}"); ((ScriptOperation)caller.Content).TimeoutSeconds = 0;
        int effects = 0; var budget = new RunBudget(); var result = await new ActionRuntime().RunAsync(caller, Host() with { OpenUrl = _ => effects++ }, Doc(caller, sub), budget: budget).WaitAsync(Timeout);
        Assert.False(result.Completed); Assert.True(budget.Exhausted); Assert.Equal(RunBudget.MaxRunSteps, effects); Assert.Equal("CALL_FAILED", result.Failure!.ScriptError!.Code);
    }
}
