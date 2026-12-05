using System.Globalization;
using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionVariableStateTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { "counter" } };
    private static ActionDefinition Action(ActionProgram program) => new() { Id = "counter", Name = "Counter", Content = program };
    internal static ActionProgram Counter() => new() { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "5", IsState = true }], Steps = [Assign("$= {n} + 1", "n")] };
    private static ActionProgramStep Assign(string value, string receiver)
    { var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = value; step.Outputs["output"] = receiver; return step; }
    private static ActionProgramStep Open()
    { var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = "https://example.com"; return step; }
    [Fact]
    public async Task Counter_loads_saved_value_before_defaults_and_updates_the_common_raw_backend()
    {
        var runtime = new ActionRuntime(); var action = Action(Counter());
        var first = await runtime.RunAsync(action, Host()); var second = await runtime.RunAsync(action, Host());
        Assert.True(first.Completed, first.Failure?.Error); Assert.Equal(6L, first.Variables["n"]);
        Assert.True(second.Completed, second.Failure?.Error); Assert.Equal(7L, second.Variables["n"]); Assert.Equal("7", runtime.StateValues.Get(action.Id, "$var:n"));
        var program = Counter(); program.Variables[0].DefaultValue = "$= long.Parse(\"inactive\")";
        program.Variables.Add(new() { Name = "next", Type = ActionValueType.Integer, DefaultValue = "$= {n} + 10" });
        var third = await runtime.RunAsync(Action(program), Host()); Assert.True(third.Completed, third.Failure?.Error); Assert.Equal(17L, third.Variables["next"]);
    }
    [Fact]
    public async Task Output_updates_state_before_the_next_step_and_remains_after_later_failure()
    {
        var runtime = new ActionRuntime(); var program = Counter(); program.Steps.Add(Open()); bool observed = false;
        var result = await runtime.RunAsync(Action(program), Host() with { OpenUrl = _ => { observed = runtime.StateValues.Get("counter", "$var:n") == "6"; throw new IOException("later failure"); } });
        Assert.True(observed); Assert.False(result.Completed); Assert.Equal("6", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task In_place_container_changes_are_saved_only_at_normal_lifetime_completion(bool cancelled)
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:map", "{\"n\":1}"); bool cancel = false;
        var program = new ActionProgram { Variables = [new() { Name = "map", Type = ActionValueType.Dictionary, IsState = true }, new() { Name = "scratch", Type = ActionValueType.Integer }],
            Steps = [Assign("$= ({map}[\"n\"] = 9L)", "scratch"), Open()] };
        var result = await runtime.RunAsync(Action(program), Host() with { IsCancelled = () => cancel, OpenUrl = _ => { Assert.Equal("{\"n\":1}", runtime.StateValues.Get("counter", "$var:map")); cancel = cancelled; } });
        Assert.Equal(cancelled, result.Cancelled); Assert.Equal(cancelled ? "{\"n\":1}" : "{\"n\":9}", runtime.StateValues.Get("counter", "$var:map"));
    }
    [Theory]
    [InlineData(ActionValueType.Text, "", "")]
    [InlineData(ActionValueType.Text, "$= literal text", "$= literal text")]
    [InlineData(ActionValueType.Boolean, "true", "true")]
    [InlineData(ActionValueType.Number, "1.23456789012345", "1.23456789012345")]
    [InlineData(ActionValueType.Integer, "9223372036854775807", "9223372036854775807")]
    [InlineData(ActionValueType.DateTime, "2031-02-03T04:05:06.0000000Z", "2031-02-03T04:05:06.0000000Z")]
    [InlineData(ActionValueType.List, "[\"a\\nb\",null,{\"x\":[2]}]", "[\"a\\nb\",null,{\"x\":[2]}]")]
    [InlineData(ActionValueType.Dictionary, "{\"x\":[1,true,null]}", "{\"x\":[1,true,null]}")]
    public async Task Supported_types_round_trip_as_invariant_raw_text(ActionValueType type, string stored, string expected)
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:v", stored);
        var program = new ActionProgram { Variables = [new() { Name = "v", Type = type, IsState = true }] };
        var old = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try { var result = await runtime.RunAsync(Action(program), Host()); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(expected, runtime.StateValues.Get("counter", "$var:v")); }
        finally { CultureInfo.CurrentCulture = old; }
    }
    [Theory] [InlineData(ActionValueType.Any)] [InlineData(ActionValueType.Image)] [InlineData(ActionValueType.Table)]
    public void Unsupported_state_types_fail_validation_at_the_variable(ActionValueType type)
    {
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Variables = [new() { Name = "bad", Type = type, IsState = true }] }));
        Assert.Equal("bad", error.VariableName);
    }
    [Theory] [InlineData("bad")] [InlineData("NaN")]
    public async Task Invalid_stored_values_fail_initialization_without_running_steps_or_overwriting_state(string value)
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:n", value); bool ran = false;
        var program = Counter(); program.Variables[0].Type = ActionValueType.Number; program.Steps = [Open()];
        var result = await runtime.RunAsync(Action(program), Host() with { OpenUrl = _ => ran = true });
        Assert.False(result.Completed); Assert.False(ran); Assert.Equal("n", result.Failure?.ExpressionError?.VariableName); Assert.Equal(value, runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task Unsaved_root_keeps_state_in_its_overlay_and_the_next_root_starts_afresh()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:n", "20"); var host = Host() with { SavedActionIds = new HashSet<string>() };
        for (int i = 0; i < 2; i++) { var result = await runtime.RunAsync(Action(Counter()), host); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(21L, result.Variables["n"]); }
        Assert.Equal("20", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task Renaming_uses_a_new_key_and_leaves_the_old_key_untouched()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:n", "90"); var program = Counter();
        ActionVariableEditing.Rename(program, program.Variables[0], "renamed");
        var result = await runtime.RunAsync(Action(program), Host()); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(6L, result.Variables["renamed"]);
        Assert.Equal("90", runtime.StateValues.Get("counter", "$var:n")); Assert.Equal("6", runtime.StateValues.Get("counter", "$var:renamed"));
    }
    [Fact]
    public async Task Captured_inputs_override_saved_state_and_normal_completion_saves_the_new_value()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:n", "90");
        var result = await runtime.RunAsync(Action(Counter()), Host() with { InitialVariables = new Dictionary<string, object> { ["n"] = 30L } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(31L, result.Variables["n"]); Assert.Equal("31", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public void Cache_batch_validates_every_value_before_committing_any_key()
    {
        var state = new ActionStateValues(); state.Set("a", "one", "old");
        Assert.Throws<ArgumentException>(() => state.SetMany("a", new Dictionary<string, string?> { ["one"] = "new", ["two"] = "*NULL*" }));
        Assert.Equal("old", state.Get("a", "one")); Assert.Null(state.Get("a", "two"));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Final_save_waits_for_background_branches_and_skips_a_failed_lifetime(bool fail)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = ActionStepGroupTests.Group(false, ActionStepGroupTests.Open("slow"), Assign("$= ({map}[\"n\"] = 9L)", "scratch")); slow.Outputs.Clear();
        var group = ActionParallelGroupTests.Parallel(false, slow, ActionStepGroupTests.Open("fast")); group.Outputs.Clear(); group.Inputs["waitAny"].Value = "true";
        var program = new ActionProgram { Variables = [new() { Name = "map", Type = ActionValueType.Dictionary, DefaultValue = "json:{\"n\":1}", IsState = true }, new() { Name = "scratch", Type = ActionValueType.Integer }], Steps = [group] };
        var runtime = new ActionRuntime(); var running = Task.Run(() => runtime.Run(Action(program), Host() with { OpenUrl = url => {
            if (url.EndsWith("/slow", StringComparison.Ordinal)) { started.TrySetResult(); release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult(); if (fail) throw new IOException("late"); }
            else started.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        } }));
        ActionFlowResult linear;
        try { linear = await running.WaitAsync(TimeSpan.FromSeconds(15)); Assert.True(linear.Completed); Assert.NotNull(linear.BackgroundCompletion); Assert.Null(runtime.StateValues.Get("counter", "$var:map")); }
        finally { release.TrySetResult(); }
        var final = await linear.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(!fail, final.Completed);
        Assert.Equal(fail ? null : "{\"n\":9}", runtime.StateValues.Get("counter", "$var:map"));
    }
    [Fact]
    public async Task A_module_write_does_not_reload_an_already_initialized_variable()
    {
        var runtime = new ActionRuntime(); var program = Counter(); program.Steps = [ActionStateStorageTests.Step("saveActionState", "$var:n", "90")];
        var result = await runtime.RunAsync(Action(program), Host()); Assert.True(result.Completed); Assert.Equal(5L, result.Variables["n"]); Assert.Equal("5", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task Duplicate_output_receivers_keep_the_existing_last_slot_wins_policy()
    {
        var program = new ActionProgram { Variables = [new() { Name = "n", Type = ActionValueType.Boolean, IsState = true }] };
        var step = ActionStateStorageTests.Step("readActionState", "source"); step.Inputs["defaultValue"].Value = "hello";
        step.Outputs = new() { ["isSuccess"] = "n", ["isEmpty"] = "n" }; program.Steps.Add(step);
        var runtime = new ActionRuntime(); var result = await runtime.RunAsync(Action(program), Host());
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(false, result.Variables["n"]); Assert.Equal("false", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task A_failed_output_conversion_does_not_commit_any_variable_or_state()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:n", "4");
        var step = ActionStateStorageTests.Step("readActionState", "source"); step.Inputs["defaultValue"].Value = "bad"; step.Outputs = new() { ["isSuccess"] = "ok", ["value"] = "n" };
        var program = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, IsState = true }, new() { Name = "n", Type = ActionValueType.Integer, IsState = true }], Steps = [step] };
        var result = await runtime.RunAsync(Action(program), Host()); Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Null(runtime.StateValues.Get("counter", "$var:ok")); Assert.Equal("4", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task Reserved_text_output_fails_before_updating_the_variable_or_state()
    {
        var runtime = new ActionRuntime(); var program = new ActionProgram { Variables = [new() { Name = "v", DefaultValue = "old", IsState = true }], Steps = [Assign("*NULL*", "v")] };
        var result = await runtime.RunAsync(Action(program), Host()); Assert.False(result.Completed); Assert.Equal("old", result.Variables["v"]); Assert.Null(runtime.StateValues.Get("counter", "$var:v")); Assert.Equal("v", result.Failure?.ExpressionError?.VariableName);
    }
    [Fact]
    public async Task Subprogram_state_uses_the_action_namespace_and_explicit_arguments_take_precedence()
    {
        var sub = new ActionSubprogram { Name = "Child", Variables = [new() { Name = "n", Type = ActionValueType.Integer, IsState = true, IsInput = true, IsOutput = true }], Steps = [Assign("$= {n} + 1", "n")] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.Inputs["input:n"] = new() { Value = "40" };
        var program = new ActionProgram { Subprograms = [sub], Steps = [call] }; var runtime = new ActionRuntime(); runtime.StateValues.Set("counter", "$var:n", "90");
        var result = await runtime.RunAsync(Action(program), Host()); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("41", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task Isolated_each_body_does_not_publish_discarded_scalar_assignments()
    {
        var each = ActionEachTests.Each(true, true, "a"); each.Outputs.Clear(); var group = ActionStepGroupTests.Group(false, Assign("9", "n")); group.Outputs.Clear(); each.Then.Add(group);
        var runtime = new ActionRuntime(); var program = Counter(); program.Steps = [each];
        var result = await runtime.RunAsync(Action(program), Host()); if (result.BackgroundCompletion != null) result = await result.BackgroundCompletion;
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(5L, result.Variables["n"]); Assert.Equal("5", runtime.StateValues.Get("counter", "$var:n"));
    }
    [Fact]
    public async Task Final_encoding_failure_identifies_the_owning_subprogram_and_variable()
    {
        var sub = new ActionSubprogram { Name = "Unsupported data", Variables = [new() { Name = "values", Type = ActionValueType.List, IsState = true, DefaultValue = "$= new List<object> { new Version(1, 2) }" }] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var runtime = new ActionRuntime(); var result = await runtime.RunAsync(Action(new() { Subprograms = [sub], Steps = [call] }), Host());
        Assert.False(result.Completed); Assert.Equal("values", result.Failure?.ExpressionError?.VariableName); Assert.Equal(sub.Id, result.Failure?.ExpressionError?.SubprogramId); Assert.Equal(sub.Id, result.Failure?.SubprogramId); Assert.Null(runtime.StateValues.Get("counter", "$var:values"));
    }
    [Fact]
    public async Task Multiple_instances_publish_final_container_values_in_completion_order()
    {
        var runtime = new ActionRuntime(); var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = Open(); open.Inputs["url"].Value = "$$https://example.com/{quicker_in_param}";
        var program = new ActionProgram { Variables = [new() { Name = "map", Type = ActionValueType.Dictionary, DefaultValue = "json:{\"n\":1}", IsState = true }, new() { Name = "scratch", Type = ActionValueType.Integer }], Steps = [Assign("$= ({map}[\"n\"] = long.Parse({quicker_in_param}))", "scratch"), open] };
        var host = Host() with { OpenUrl = url => { var ready = url.EndsWith("/2", StringComparison.Ordinal) ? firstReady : secondReady; var release = url.EndsWith("/2", StringComparison.Ordinal) ? firstRelease : secondRelease; ready.TrySetResult(); release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult(); } };
        var first = Task.Run(() => runtime.Run(Action(program), host, inputParameter: "2")); var second = Task.Run(() => runtime.Run(Action(program), host, inputParameter: "3"));
        try
        {
            await Task.WhenAll(firstReady.Task, secondReady.Task).WaitAsync(TimeSpan.FromSeconds(15)); Assert.Null(runtime.StateValues.Get("counter", "$var:map"));
            firstRelease.TrySetResult(); Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(15))).Completed); Assert.Equal("{\"n\":2}", runtime.StateValues.Get("counter", "$var:map"));
            secondRelease.TrySetResult(); Assert.True((await second.WaitAsync(TimeSpan.FromSeconds(15))).Completed); Assert.Equal("{\"n\":3}", runtime.StateValues.Get("counter", "$var:map"));
        }
        finally { firstRelease.TrySetResult(); secondRelease.TrySetResult(); await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15)); }
    }
    [Fact]
    public async Task Outer_final_state_wins_even_when_a_background_subprogram_registers_after_linear_return()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sub = new ActionSubprogram { Name = "late child", Variables = [new() { Name = "n", Type = ActionValueType.Integer, IsState = true, DefaultValue = "40" }], Steps = [Assign("41", "n")] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var slow = ActionStepGroupTests.Group(false, ActionStepGroupTests.Open("slow"), call); slow.Outputs.Clear();
        var group = ActionParallelGroupTests.Parallel(false, slow, ActionStepGroupTests.Open("fast")); group.Outputs.Clear(); group.Inputs["waitAny"].Value = "true";
        var program = Counter(); program.Steps = [group]; program.Subprograms = [sub]; var runtime = new ActionRuntime();
        var running = Task.Run(() => runtime.Run(Action(program), Host() with { OpenUrl = url => {
            if (url.EndsWith("/slow", StringComparison.Ordinal)) { started.TrySetResult(); release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult(); }
            else started.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        } }));
        ActionFlowResult linear;
        try { linear = await running.WaitAsync(TimeSpan.FromSeconds(15)); Assert.NotNull(linear.BackgroundCompletion); }
        finally { release.TrySetResult(); }
        var final = await linear.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.True(final.Completed, final.Failure?.Error); Assert.Equal("5", runtime.StateValues.Get("counter", "$var:n"));
    }
}
