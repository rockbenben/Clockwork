using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionStateStorageTests
{
    internal static ActionProgramStep Step(string operation = "readActionState", string key = "counter", string value = "")
    {
        var step = ActionModules.Create(ActionStateStorage.Key); step.Inputs["type"].Value = operation; step.Inputs["key"].Value = key;
        step.Inputs["value"].Value = value; return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "empty", Type = ActionValueType.Boolean }, new() { Name = "value", Type = ActionValueType.Any, DefaultValue = "old" }], Steps = [.. steps] };
    private static ActionDefinition Definition(ActionProgram program, string id = "state") => new() { Id = id, Name = id, Content = program };
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { "state" } };
    private static ActionProgramStep Read(string operation = "readActionState", string key = "counter")
    { var step = Step(operation, key); step.Outputs = new() { ["isSuccess"] = "ok", ["value"] = "value", ["isEmpty"] = "empty" }; return step; }

    [Fact]
    public void Contract_pins_all_target_ports_defaults_and_operation_keys()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerStateStorageContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerStateStorageContract.json")));
        var module = ActionModules.Get(ActionStateStorage.Key);
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            var expected = json.RootElement.GetProperty(name).EnumerateArray().ToArray(); Assert.Equal(expected.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var entry = expected.Single(e => e.GetProperty("key").GetString() == port.Key); string? type = entry.GetProperty("type").GetString();
                Assert.Equal(type == "Enum" ? "Text" : type, port.Type.ToString());
                if (name == "inputs") Assert.Equal(entry.TryGetProperty("defaultValue", out var value) ? value.GetString() : "", ActionModules.Create(module.Key).Inputs[port.Key].Value);
            }
        }
        Assert.Equal(json.RootElement.GetProperty("selections").GetProperty("type").GetProperty("items").EnumerateArray().Select(item => item.GetProperty("value").GetString()), ActionStateStorage.Operations);
    }

    [Fact]
    public async Task Graph_writes_are_readable_by_script_json_and_text_and_script_writes_by_graph()
    {
        var runtime = new ActionRuntime(); var write = Definition(Program(Step("saveActionState", value: "7"), Step("saveGlobalState", "shared", "raw")));
        var first = await runtime.RunAsync(write, Host()); Assert.True(first.Completed, first.Failure?.Error);
        var script = new ActionDefinition { Id = "state", Name = "state", Content = new ScriptOperation { Source = "object Main(){var n=qk.State.Get<int>(\"counter\");var shared=qk.State.GetGlobalText(\"shared\");qk.State.Set(\"counter\",n+1);return new{n,shared};}" } };
        var second = await runtime.RunAsync(script, Host()); Assert.True(second.Completed, second.Failure?.Error); Assert.Equal("{\"n\":7,\"shared\":\"raw\"}", second.ReturnValue);
        var third = await runtime.RunAsync(Definition(Program(Read())), Host()); Assert.True(third.Completed, third.Failure?.Error); Assert.Equal("8", third.Variables["value"]); Assert.Equal(true, third.Variables["ok"]); Assert.Equal(false, third.Variables["empty"]);
    }
    [Theory] [InlineData("", false, true)] [InlineData("fallback", true, false)]
    public async Task Missing_reads_return_default_and_all_three_receivers(string fallback, bool acquired, bool empty)
    {
        var step = Read(); step.Inputs["defaultValue"].Value = fallback;
        var result = await new ActionRuntime().RunAsync(Definition(Program(step)), Host());
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(acquired, result.Variables["ok"]); Assert.Equal(empty, result.Variables["empty"]); Assert.Equal(fallback, result.Variables["value"]);
    }
    [Fact]
    public async Task Prompt_acceptance_stores_the_value_and_a_later_read_does_not_prompt()
    {
        var step = Read(); step.Inputs["inputIfEmpty"].Value = "true"; step.Inputs["prompt"].Value = "Choose"; int calls = 0;
        var host = Host() with { ReadUserInput = (request, _) => { calls++; Assert.Equal("Choose", request.Prompt); Assert.Equal("text", request.Type); Assert.False(request.TopMost); return new(true, "chosen"); } };
        var runtime = new ActionRuntime(); var action = Definition(Program(step)); var first = await runtime.RunAsync(action, host); var second = await runtime.RunAsync(action, host);
        Assert.True(first.Completed, first.Failure?.Error); Assert.True(second.Completed); Assert.Equal(1, calls); Assert.Equal("chosen", second.Variables["value"]); Assert.Equal("chosen", runtime.StateValues.Get("state", "counter"));
    }
    [Fact]
    public async Task Prompt_cancel_is_a_normal_empty_receipt_and_never_persists()
    {
        var step = Read(); step.Inputs["inputIfEmpty"].Value = "true";
        var runtime = new ActionRuntime(); var result = await runtime.RunAsync(Definition(Program(step)), Host() with { ReadUserInput = (_, _) => new(false) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(true, result.Variables["empty"]); Assert.Null(runtime.StateValues.Get("state", "counter"));
    }
    [Fact]
    public async Task Empty_stored_text_uses_the_default_before_deciding_whether_to_prompt()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("state", "counter", ""); var step = Read(); step.Inputs["defaultValue"].Value = "fallback"; step.Inputs["inputIfEmpty"].Value = "true";
        var result = await runtime.RunAsync(Definition(Program(step)), Host() with { ReadUserInput = (_, _) => throw new InvalidOperationException("must not prompt") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("fallback", result.Variables["value"]); Assert.Equal("", runtime.StateValues.Get("state", "counter"));
    }
    [Fact]
    public async Task Dynamic_operation_defers_inactive_semantic_validation_and_binding_evaluation()
    {
        var step = Step(value: "$$number-{n}"); step.Inputs["type"].Value = "$=\"saveActionState\""; step.Inputs["overlayIcon"].Value = "invalid icon"; step.Inputs["defaultValue"].Value = "$=int.Parse(\"inactive\")";
        var program = Program(step); program.Variables.Add(new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "7" }); ActionProgramValidator.Validate(program);
        var runtime = new ActionRuntime(); var result = await runtime.RunAsync(Definition(program), Host()); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("number-7", runtime.StateValues.Get("state", "counter"));
    }
    [Fact]
    public async Task Cancellation_after_prompt_does_not_commit_the_reply_or_outputs()
    {
        bool cancelled = false; var step = Read(); step.Inputs["inputIfEmpty"].Value = "true";
        var runtime = new ActionRuntime(); var result = await runtime.RunAsync(Definition(Program(step)), Host() with { IsCancelled = () => cancelled, ReadUserInput = (_, _) => { cancelled = true; return new(true, "late"); } });
        Assert.True(result.Cancelled); Assert.Null(runtime.StateValues.Get("state", "counter")); Assert.Equal("old", result.Variables["value"]);
    }
    [Fact]
    public async Task Delete_marker_removes_a_saved_key_but_only_shadows_a_draft_key()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("state", "counter", "real"); runtime.StateValues.Set(null, "shared", "global");
        var trial = await runtime.RunAsync(Definition(Program(Step("saveGlobalState", "shared", "*NULL*"), Read("readGlobalState", "shared")), "draft"), Host());
        Assert.True(trial.Completed, trial.Failure?.Error); Assert.Equal("", trial.Variables["value"]); Assert.Equal("global", runtime.StateValues.Get(null, "shared"));
        var saved = await runtime.RunAsync(Definition(Program(Step("saveActionState", value: "*NULL*"), Read())), Host()); Assert.True(saved.Completed); Assert.Null(runtime.StateValues.Get("state", "counter"));
    }
    [Fact]
    public async Task Write_operations_do_not_resolve_read_fields_or_touch_read_receivers()
    {
        var step = Step("saveActionState", value: "$=40+2"); step.Inputs["defaultValue"].Value = "$=1/0"; step.Inputs["prompt"].Value = "$=1/0";
        step.Outputs = new() { ["value"] = "value", ["isSuccess"] = "ok" };
        var runtime = new ActionRuntime(); var result = await runtime.RunAsync(Definition(Program(step)), Host());
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("old", result.Variables["value"]); Assert.Equal("42", runtime.StateValues.Get("state", "counter"));
    }
    [Theory] [InlineData("UpdateActionBadge")] [InlineData("UpdateOverlyIcon")] [InlineData("UpdateContextMenu")]
    public async Task Appearance_operations_reuse_the_same_saved_action_hosts(string operation)
    {
        var step = Step(operation); step.Inputs["badgeText"].Value = "7"; step.Inputs["overlayIcon"].Value = "fa:Solid_Circle:#00AA00"; step.Inputs["actionContextMenu"].Value = "Run|raw";
        bool called = false; var host = Host() with {
            SetActionBadge = (id, badge) => { called = true; Assert.Equal("state", id); Assert.Equal("7", badge?.Text); },
            SetActionOverlay = (id, overlay) => { called = true; Assert.Equal("state", id); Assert.NotNull(overlay); },
            SetActionContextMenu = (id, menu) => { called = true; Assert.Equal("state", id); Assert.Equal("Run|raw", menu?.Definition); } };
        var result = await new ActionRuntime().RunAsync(Definition(Program(step)), host); Assert.True(result.Completed, result.Failure?.Error); Assert.True(called);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task Host_failures_follow_stop_policy_and_preserve_unknown_read_outputs(bool stop)
    {
        var step = Read(); step.Inputs["inputIfEmpty"].Value = "true"; step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        var result = await new ActionRuntime().RunAsync(Definition(Program(step)), Host());
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("old", result.Variables["value"]); Assert.Contains(result.Events, e => !e.Success);
    }
    [Fact]
    public async Task Invalid_output_conversion_preserves_all_receivers()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("state", "counter", "not a number"); var program = Program(Read());
        program.Variables.Single(v => v.Name == "value").Type = ActionValueType.Integer; program.Variables.Single(v => v.Name == "value").DefaultValue = "9";
        program.Variables.Single(v => v.Name == "ok").DefaultValue = "false";
        var result = await runtime.RunAsync(Definition(program), Host()); Assert.False(result.Completed); Assert.Equal(9L, result.Variables["value"]); Assert.Equal(false, result.Variables["ok"]);
        Assert.Equal("value", result.Failure?.ExpressionError?.ReceiverVariable);
    }
    [Fact]
    public async Task Clearing_badge_does_not_evaluate_unused_colors_and_empty_menu_removes_the_host_value()
    {
        var badge = Step("UpdateActionBadge"); badge.Inputs["badgeColor"].Value = "$=int.Parse(\"unused\")";
        var menu = Step("UpdateContextMenu"); bool clearedBadge = false, clearedMenu = false;
        var result = await new ActionRuntime().RunAsync(Definition(Program(badge, menu)), Host() with { SetActionBadge = (_, value) => clearedBadge = value == null, SetActionContextMenu = (_, value) => clearedMenu = value == null });
        Assert.True(result.Completed, result.Failure?.Error); Assert.True(clearedBadge); Assert.True(clearedMenu);
    }
    [Fact]
    public async Task Reserved_prompt_reply_is_rejected_without_persisting_or_overwriting_outputs()
    {
        var read = Read(); read.Inputs["inputIfEmpty"].Value = "true"; var runtime = new ActionRuntime();
        var result = await runtime.RunAsync(Definition(Program(read)), Host() with { ReadUserInput = (_, _) => new(true, "*NULL*") });
        Assert.False(result.Completed); Assert.Null(runtime.StateValues.Get("state", "counter")); Assert.Equal("old", result.Variables["value"]);
    }
}
