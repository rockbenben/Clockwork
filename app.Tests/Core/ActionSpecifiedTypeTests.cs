using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSpecifiedTypeTests
{
    internal static ActionVariable Variable(string type = "int", string value = "", string name = "n")
        => new() { Name = name, Type = ActionValueType.Specified, CSharpType = type, DefaultValue = value };
    internal static ActionProgramStep Assign(string value, string receiver = "n")
    { var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = value; step.Outputs["output"] = receiver; return step; }
    internal static ActionProgram Counter() => new() { Variables = [Variable(value: "$= 5")], Steps = [Assign("$= {n} + 1")] };
    private static ActionFlowResult Run(ActionProgram program, ActionFlowHost? host = null, ActionLibraryDocument? document = null)
        => new ActionRuntime().Run(new() { Id = "typed", Name = "typed", Content = program }, host ?? new() { OpenUrl = _ => { } }, document);
    [Theory]
    [InlineData("int", "System.Int32")]
    [InlineData("long", "System.Int64")]
    [InlineData("double", "System.Double")]
    [InlineData("System.DateTime", "System.DateTime")]
    [InlineData("(int, string)", "System.ValueTuple`2[System.Int32,System.String]")]
    public void Empty_value_types_use_default_T(string type, string expected)
    {
        var program = new ActionProgram { Variables = [Variable(type)] }; ActionProgramValidator.Validate(program);
        var result = Run(program); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(expected, result.Variables["n"].GetType().ToString());
        if (type == "int") Assert.Equal(0, result.Variables["n"]);
    }
    [Theory] [InlineData("string")] [InlineData("int?")] [InlineData("List<string>")] [InlineData("int[]")]
    public void Empty_reference_and_nullable_types_use_null(string type)
    { var result = Run(new() { Variables = [Variable(type)] }); Assert.True(result.Completed, result.Failure?.Error); Assert.Null(result.Variables["n"]); }
    [Theory] [InlineData("123")] [InlineData("$= 123L")] [InlineData("$= null")]
    public void Invalid_int_defaults_remain_saveable_but_fail_at_initialization_with_actual_type(string value)
    {
        var program = new ActionProgram { Variables = [Variable(value: value)] }; ActionProgramValidator.Validate(program);
        var result = Run(program); Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(result.Failure?.ExpressionError); Assert.Equal("n", error.VariableName);
        Assert.Contains(value == "$= null" ? "null" : value.StartsWith("$=", StringComparison.Ordinal) ? "System.Int64" : "System.String", error.Detail);
    }
    [Fact]
    public void Counter_keeps_Int32_in_defaults_expressions_and_output_assignments()
    { var result = Run(Counter()); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(6, Assert.IsType<int>(result.Variables["n"])); }
    [Fact]
    public void Nullable_int_accepts_boxed_int_and_null_without_accepting_long()
    {
        var variable = Variable("int?"); Assert.Equal(1, ActionSpecifiedType.Assign(variable, 1)); Assert.Null(ActionSpecifiedType.Assign(variable, null)); Assert.Throws<ActionExpressionException>(() => ActionSpecifiedType.Assign(variable, 1L));
    }
    [Fact]
    public void Reference_assignability_supports_interfaces_and_preserves_the_reference()
    {
        var values = new List<int> { 1 }; Assert.Same(values, ActionSpecifiedType.Assign(Variable("IEnumerable<int>"), values));
        Assert.Throws<ActionExpressionException>(() => ActionSpecifiedType.Assign(Variable("List<long>"), values));
    }
    [Fact]
    public void All_output_receivers_keep_previous_values_when_one_strict_assignment_fails()
    {
        var step = Assign("$= 4L"); step.Outputs["isSuccess"] = "ok";
        var program = new ActionProgram { Variables = [Variable(value: "$= 3"), new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
        var result = Run(program); Assert.False(result.Completed); Assert.Equal(3, result.Variables["n"]); Assert.Equal(false, result.Variables["ok"]);
        var error = Assert.IsType<ActionExpressionException>(result.Failure?.ExpressionError); Assert.True(error.IsOutput); Assert.Equal("n", error.ReceiverVariable); Assert.Equal(step.Id, error.StepId); Assert.Contains("System.Int64", error.Detail);
    }
    [Fact]
    public void Explicit_CSharp_conversion_can_produce_the_exact_declared_type()
    { var result = Run(new() { Variables = [Variable()], Steps = [Assign("$= (int)4L")] }); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(4, result.Variables["n"]); }
    [Fact]
    public void Declared_types_retain_static_expression_semantics_and_support_extension_methods()
    {
        var variable = Variable("IEnumerable<int>", "$= new List<int> { 1, 2 }", "items"); var step = Assign("$= {items}.Count()");
        var program = new ActionProgram { Variables = [variable, Variable()], Steps = [step] }; ActionProgramValidator.Validate(program);
        var result = Run(program); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.Variables["n"]);
        step.Inputs["input"].Value = "$= {items}.Count"; Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(program));
    }
    [Fact]
    public void Defaults_see_prior_typed_values_and_reject_a_later_declaration()
    {
        var program = new ActionProgram { Variables = [Variable(value: "$= 3"), Variable(value: "$= {n} + 1", name: "next")] };
        var result = Run(program); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(4, result.Variables["next"]);
        program.Variables[0].DefaultValue = "$= {next}"; Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(program));
    }
    [Fact]
    public void Missing_dependency_is_saved_with_dependent_expressions_but_never_falls_back_at_run_time()
    {
        var variable = Variable("Unavailable.Package.Widget"); var program = new ActionProgram { Variables = [variable, new() { Name = "isNull", Type = ActionValueType.Boolean, DefaultValue = "$= {n} == null" }] };
        ActionProgramValidator.Validate(program); var clone = ConfigStore.DeepClone(program); Assert.Equal(variable.CSharpType, clone.Variables[0].CSharpType);
        var result = Run(clone); Assert.False(result.Completed); Assert.Equal("n", result.Failure?.ExpressionError?.VariableName); Assert.Contains("Unavailable", result.Failure?.Error ?? "");
    }
    [Theory] [InlineData("")] [InlineData("List<")] [InlineData("int; System.Console.WriteLine(1)")] [InlineData("int, Assembly")] [InlineData("void")]
    public void Invalid_type_syntax_is_rejected_at_its_variable(string type)
    {
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Variables = [Variable(type)] })); Assert.Equal("n", error.VariableName); Assert.Equal(ActionExpressionStage.Parse, error.Stage);
    }
    [Theory] [InlineData("Span<int>")] [InlineData("List<>")] [InlineData("System.Math")]
    public void Syntactically_valid_unboxable_types_report_a_runtime_type_error(string type)
    {
        var program = new ActionProgram { Variables = [Variable(type)] }; ActionProgramValidator.Validate(program); var result = Run(program); Assert.False(result.Completed); Assert.Equal("n", result.Failure?.ExpressionError?.VariableName);
    }
    [Fact]
    public void Any_remains_unconstrained_when_inactive_type_metadata_is_present()
    {
        var variable = Variable("int", "literal"); variable.Type = ActionValueType.Any; var program = new ActionProgram { Variables = [variable], Steps = [Assign("$= 4L")] };
        var result = Run(program); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(4L, result.Variables["n"]);
    }
    [Fact]
    public void Specified_types_cannot_be_automatic_state()
    { var variable = Variable(); variable.IsState = true; Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Variables = [variable] })); }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Subprogram_inputs_and_outputs_preserve_exact_types_in_independent_frames(bool shared)
    {
        var input = Variable(value: "$= 10", name: "x"); input.IsInput = true; var output = Variable(value: "$= {x} + 1", name: "y"); output.IsOutput = true;
        var sub = new ActionSubprogram { Id = "sub", Name = "typed child", Variables = [input, output] }; var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.SubprogramScope = shared ? ActionSubprogramScope.Public : ActionSubprogramScope.Local;
        call.Inputs["input:x"] = new() { Value = "$= 21" }; call.Outputs["output:y"] = "n";
        var program = new ActionProgram { Variables = [Variable()], Steps = [call], Subprograms = shared ? [] : [sub] }; var document = new ActionLibraryDocument { PublicSubprograms = shared ? [sub] : [] };
        var result = Run(program, document: document); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(22, result.Variables["n"]);
        call.Inputs["input:x"].Value = "$= 21L"; result = Run(program, document: document); Assert.False(result.Completed); Assert.Equal(0, result.Variables["n"]); Assert.Equal("x", result.Failure?.ExpressionError?.VariableName); Assert.Equal(sub.Id, result.Failure?.ExpressionError?.SubprogramId);
    }
    [Fact]
    public void Script_public_calls_reject_wrong_actual_argument_types_before_running_the_child()
    {
        var input = Variable(name: "x"); input.IsInput = true; input.IsOutput = true; var sub = new ActionSubprogram { Id = "sub", Name = "typed", Variables = [input] };
        var caller = ActionScriptSubprogramTests.Script("string Main(){try{qk.Actions.CallSubprogram(\"sub\",new Dictionary<string,object?>{[\"x\"]=1L});return \"bad\";}catch(ActionApiException e){return e.Code.Value;}}");
        var runtime = new ActionRuntime(); var result = runtime.Run(caller, ActionScriptSubprogramTests.Host(), ActionScriptSubprogramTests.Doc(caller, sub)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT", result.ReturnValue);
    }
    [Theory] [InlineData("int", "123")] [InlineData("long", "9007199254740993")] [InlineData("int?", "null")] [InlineData("List<int>", "[1,2]")]
    public void Captured_values_restore_the_declared_pure_type_without_numeric_coercion(string type, string json)
    {
        var variable = Variable(type); var decoded = ActionCapturedValues.ReadVariable(variable, JsonSerializer.Deserialize<JsonElement>(json)); var frozen = ActionCapturedValues.FreezeVariable(variable, decoded);
        var restored = ActionCapturedValues.ReadVariable(variable, frozen); if (decoded == null) Assert.Null(restored); else Assert.Equal(decoded.GetType(), restored.GetType()); Assert.Equal(json, frozen.GetRawText());
    }
    [Fact]
    public void Capture_checks_the_source_type_before_serialization_and_refuses_live_objects()
    {
        Assert.Throws<ActionExpressionException>(() => ActionCapturedValues.FreezeVariable(Variable(), 1L));
        Assert.ThrowsAny<Exception>(() => ActionCapturedValues.FreezeVariable(Variable("System.Version"), new Version(1, 2)));
        var error = Assert.Throws<ActionExpressionException>(() => ActionCapturedValues.ReadVariable(Variable(), JsonSerializer.Deserialize<JsonElement>("2147483648"))); Assert.Equal("n", error.VariableName);
    }
    [Fact]
    public void Root_captured_inputs_retain_Int32_and_skip_an_invalid_runtime_default()
    {
        var program = Counter(); program.Variables[0].DefaultValue = "$= int.Parse(\"inactive\")";
        var result = Run(program, new() { OpenUrl = _ => { }, InitialVariables = new Dictionary<string, object> { ["n"] = 10 } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(11, result.Variables["n"]);
    }
    [Fact]
    public void Public_interface_review_includes_changes_to_the_required_CSharp_type()
    {
        var before = ActionPublicSubprogramChangesTests.Document(); var variable = before.PublicSubprograms[0].Variables[0]; variable.Type = ActionValueType.Specified; variable.CSharpType = "int"; variable.DefaultValue = "$= 1";
        var after = ConfigStore.DeepClone(before); after.PublicSubprograms[0].Variables[0].CSharpType = "long";
        Assert.NotEmpty(Assert.Single(ActionPublicSubprogramChanges.Find(before, after)).References);
    }
    [Fact]
    public void Equivalent_type_aliases_and_trivia_do_not_create_a_public_interface_change()
    {
        var before = ActionPublicSubprogramChangesTests.Document(); var variable = before.PublicSubprograms[0].Variables[0]; variable.Type = ActionValueType.Specified; variable.CSharpType = "int"; variable.DefaultValue = "$= 1";
        var after = ConfigStore.DeepClone(before); after.PublicSubprograms[0].Variables[0].CSharpType = "global::System.Int32 /* same type */";
        Assert.Empty(ActionPublicSubprogramChanges.Find(before, after));
    }
    [Fact]
    public void Saving_type_metadata_and_defaults_does_not_execute_the_default_expression()
    {
        string key = "cw-specified-default-" + Guid.NewGuid().ToString("N");
        try
        {
            var program = new ActionProgram { Variables = [Variable(value: "$= ((Func<int>)(() => { AppDomain.CurrentDomain.SetData(\"" + key + "\", \"ran\"); return 1; }))()")] };
            ActionProgramValidator.Validate(program); Assert.Null(AppDomain.CurrentDomain.GetData(key)); var result = Run(program); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("ran", AppDomain.CurrentDomain.GetData(key));
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
    [Fact]
    public void A_trailing_type_comment_cannot_swallow_generated_cast_or_typeof_delimiters()
    { var program = Counter(); program.Variables[0].CSharpType = "int // type note"; var result = Run(program); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(6, result.Variables["n"]); }
    [Fact]
    public void Script_public_calls_keep_typed_outputs_and_omitted_input_defaults()
    {
        var input = Variable(value: "$= 10", name: "x"); input.IsInput = true; var output = Variable(value: "$= {x} + 1", name: "y"); output.IsOutput = true;
        var sub = new ActionSubprogram { Id = "sub", Name = "typed", Variables = [input, output] };
        var caller = ActionScriptSubprogramTests.Script("int Main(){var a=qk.Actions.CallSubprogram(\"sub\",new Dictionary<string,object?>{[\"x\"]=21});var b=qk.Actions.CallSubprogram(\"sub\");return (int)a[\"y\"]!+(int)b[\"y\"]!;}");
        var result = new ActionRuntime().Run(caller, ActionScriptSubprogramTests.Host(), ActionScriptSubprogramTests.Doc(caller, sub)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(33, result.ReturnValue);
    }
    [Fact]
    public void Durable_step_capture_keeps_type_declarations_and_Int32_through_validation_reload_and_execution()
    {
        var program = Counter(); var schedule = ActionModules.Create(ActionAppointment.StepsModule); schedule.Then = [Assign("$= {n} + 1")];
        var now = new DateTime(2031, 2, 3, 4, 5, 0); var request = ActionAppointment.Steps(program, [], schedule, new Dictionary<string, object> { ["n"] = 10 }, new object[] { "n" }, "", now.AddMinutes(1));
        var reminder = ActionAppointment.Prepare(request, new(), now); var stored = ConfigStore.DeepClone(reminder); var plan = new ActionReminderPlan(stored, new());
        Assert.Equal("int", Assert.IsType<ActionProgram>(plan.Action.Content).Variables[0].CSharpType); Assert.IsType<int>(plan.InitialVariables["n"]);
        var result = new ActionRuntime().Run(plan.Action, new() { OpenUrl = _ => { }, InitialVariables = plan.InitialVariables }, plan.Document); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(11, result.Variables["n"]);
    }
    [Fact]
    public void An_unavailable_captured_type_does_not_prevent_saving_a_well_formed_V2_body()
    {
        var variable = Variable("Unavailable.Package.Widget"); var reference = new ActionReminderReference { Snapshot = new() { Name = "missing dependency", Content = new ActionProgram { Variables = [variable] } },
            CapturedVariables = new() { ["n"] = JsonSerializer.Deserialize<JsonElement>("123") } };
        reference.Validate(); var restored = ConfigStore.DeepClone(reference); restored.Validate();
        var error = Assert.Throws<ActionExpressionException>(() => ActionCapturedValues.ReadVariable(variable, restored.CapturedVariables["n"])); Assert.Equal("n", error.VariableName);
    }
    [Theory] [InlineData("bool", "$= true", true)] [InlineData("int", "$= 1", false)]
    public void If_bindings_accept_a_specified_Boolean_and_locate_incompatible_values_at_the_condition(string type, string value, bool succeeds)
    {
        var step = ActionModules.Create("sys:if"); step.Inputs["condition"].Variable = "condition";
        var program = new ActionProgram { Variables = [Variable(type, value, "condition")], Steps = [step] }; ActionProgramValidator.Validate(program);
        var result = Run(program); Assert.Equal(succeeds, result.Completed);
        if (!succeeds) { Assert.Equal(step.Id, result.Failure?.ExpressionError?.StepId); Assert.Equal("condition", result.Failure?.ExpressionError?.Field); Assert.Equal(1, result.Variables["condition"]); }
    }
    [Fact]
    public void Repeat_outputs_keep_their_Int64_contract_in_a_specified_long_receiver()
    {
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "2"; repeat.Inputs["startIndex"].Value = "0"; repeat.Inputs["repeatDelayMs"].Value = "0"; repeat.Outputs["count"] = "n";
        var result = Run(new() { Variables = [Variable("long")], Steps = [repeat] }); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1L, result.Variables["n"]);
    }
    [Fact]
    public async Task Each_items_from_a_specified_List_int_keep_Int32_in_outputs_and_shared_body_writes()
    {
        var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"].Variable = "items"; each.Outputs["item"] = "item"; each.Then = [Assign("$= {item} + 1", "item")];
        var program = new ActionProgram { Variables = [Variable("List<int>", "$= new List<int> { 2 }", "items"), Variable(name: "item")], Steps = [each] };
        var result = Run(program); if (result.BackgroundCompletion != null) result = await result.BackgroundCompletion; Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.Variables["item"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Required_dictionary_ports_check_the_actual_specified_value_and_locate_invalid_input(bool valid)
    {
        var step = ActionModules.Create(ActionDataModules.DictionaryKey); step.Inputs["type"].Value = "clear"; step.Inputs["dict"].Variable = "n";
        var variable = valid ? Variable("Dictionary<string, object>", "$= new Dictionary<string, object> { [\"x\"] = 1 }") : Variable(value: "$= 1");
        var result = Run(new() { Variables = [variable], Steps = [step] });
        Assert.Equal(valid, result.Completed);
        if (valid) Assert.Empty(Assert.IsType<Dictionary<string, object>>(result.Variables["n"]));
        else { Assert.Equal(1, result.Variables["n"]); Assert.Equal("dict", result.Failure?.ExpressionError?.Field); Assert.Equal(step.Id, result.Failure?.ExpressionError?.StepId); }
    }
    [Fact]
    public void A_specified_DataTable_reaches_a_required_table_port_without_copy_or_conversion()
    {
        using var table = new System.Data.DataTable(); var variable = Variable("System.Data.DataTable");
        var value = ActionSpecifiedType.Assign(variable, table);
        Assert.Same(table, ActionParameters.Resolve(new() { Variable = "n" }, ActionValueType.Table, new Dictionary<string, object> { ["n"] = value }));
        Assert.Throws<System.IO.InvalidDataException>(() => ActionParameters.Resolve(new() { Variable = "n" }, ActionValueType.Table, new Dictionary<string, object> { ["n"] = 1 }));
    }

}
