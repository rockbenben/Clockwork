using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionKeyOperationTests
{
    internal sealed class Api : IActionKeyOperations
    {
        internal readonly List<string> Calls = [];
        internal ActionKeyState Result = new(true, false);
        internal Action? OnCall;
        public ActionKeyState State(ushort key, bool actual) { Calls.Add($"state:{key}:{actual}"); OnCall?.Invoke(); return Result; }
        public void SetKey(ushort key, bool down) { Calls.Add($"key:{key}:{down}"); OnCall?.Invoke(); }
        public void SetVirtual(bool down, long keepMs) { Calls.Add($"v1:{down}:{keepMs}"); OnCall?.Invoke(); }
    }
    internal static ActionProgramStep Step(string mode = "get_key_state", string key = "CapsLock")
    {
        var step = ActionModules.Create(ActionKeyOperation.Key); step.Inputs["type"].Value = mode; step.Inputs["key"].Value = key;
        if (mode == "get_key_state") { step.Outputs["isDown"] = "down"; step.Outputs["isToggled"] = "locked"; }
        return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() { Variables = [new() { Name = "down", Type = ActionValueType.Boolean }, new() { Name = "locked", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = steps.ToList() };
    internal static ActionFlowHost Host(Api api) => new() { OpenUrl = _ => { }, CreateKeyOperations = _ => api };
    [Fact]
    public void Complete_target_contract_matches_ports_defaults_modes_conditions_and_variable_sources()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory); while (root != null && !File.Exists(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerKeyOperationContract.json"))) root = root.Parent; Assert.NotNull(root);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerKeyOperationContract.json"))); var catalog = doc.RootElement;
        Assert.Equal(ActionKeyOperation.Key, catalog.GetProperty("key").GetString());
        foreach (var (name, ports) in new[] { ("inputs", ActionKeyOperation.Module.Inputs), ("outputs", ActionKeyOperation.Module.Outputs) }) {
            var expected = catalog.GetProperty(name).EnumerateArray().ToArray(); Assert.Equal(expected.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var (data, port) in expected.Zip(ports)) {
                Assert.Equal(data.GetProperty("type").GetString() == "Enum" ? "Text" : data.GetProperty("type").GetString(), port.Type.ToString());
                Assert.Equal(data.TryGetProperty("defaultValue", out var value) ? value.GetString() : "", port.DefaultValue);
                if (name == "inputs") { Assert.False(port.LiteralOnly); Assert.True(ActionModules.CanBindInput(port, port.Type)); }
                foreach (string mode in ActionKeyOperation.Modes) {
                    bool valid = !data.TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(v => v.GetString() == mode);
                    Assert.Equal(valid, name == "inputs" ? ActionKeyOperation.UsesInput(Step(mode), port.Key) : ActionKeyOperation.UsesOutput(Step(mode), port.Key));
                }
            }
        }
        Assert.Equal(catalog.GetProperty("selections").GetProperty("type").GetProperty("items").EnumerateArray().Select(p => p.GetProperty("value").GetString()), ActionKeyOperation.Choices("type").Select(p => p.Key));
    }
    [Theory]
    [InlineData("CapsLock", 20)] [InlineData("RControlKey", 163)] [InlineData("Control", 17)] [InlineData("Shift", 16)] [InlineData("Alt", 18)] [InlineData("LButton", 1)] [InlineData("164", 164)]
    public void Single_key_uses_target_key_names_and_decimal_codes(string key, int code) => Assert.Equal((ushort)code, ActionKeyOperation.SingleKey(key, true));
    [Theory]
    [InlineData("")] [InlineData("A,B")] [InlineData("A,A")] [InlineData("Ctrl+A")] [InlineData("wheel")] [InlineData("0")] [InlineData("255")] [InlineData("131072")]
    public void Non_single_or_non_virtual_keys_fail_before_a_host_is_created(string key)
    {
        var step = Step(key: key); var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { }, CreateKeyOperations = _ => throw new Exception("must not create") });
        Assert.False(result.Completed); Assert.Equal("key", Assert.Single(result.Events).ExpressionError?.Field);
    }
    [Fact]
    public void State_outputs_feed_If_while_the_actual_state_switch_is_fixed()
    {
        var state = Step(); state.Inputs["getRealMouseState"].Value = "true"; var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "down"; branch.Then = [Step("key_down", "A"), Step("key_up", "A")];
        var api = new Api(); var result = ActionFlowRunner.Run(Program(state, branch), Host(api)); Assert.True(result.Completed); Assert.Equal(false, result.Variables["locked"]);
        Assert.Equal(new[] { "state:20:True", "key:65:True", "key:65:False" }, api.Calls);
    }
    [Theory] [InlineData("key_down")] [InlineData("key_up")] [InlineData("key_keydown_v1")] [InlineData("key_keyup_v1")]
    public void Mutation_modes_skip_inactive_inputs_and_preserve_state_outputs(string mode)
    {
        var step = Step(mode); step.Outputs["isDown"] = "down"; step.Outputs["isToggled"] = "locked";
        foreach (var port in ActionKeyOperation.Module.Inputs.Where(p => !ActionKeyOperation.UsesInput(step, p.Key))) step.Inputs[port.Key].Value = "$= invalid +";
        var api = new Api(); var result = ActionFlowRunner.Run(Program(step), Host(api)); Assert.True(result.Completed); Assert.Equal(false, result.Variables["down"]); Assert.Equal(true, result.Variables["locked"]); Assert.Single(api.Calls);
    }
    [Fact]
    public void Bound_keys_and_virtual_duration_expressions_resolve_through_the_current_frame()
    {
        var state = Step(); state.Inputs["key"].Variable = "keyName"; var v1 = Step("key_keydown_v1"); v1.Inputs["keepMs"].Value = "$= {duration} * 2L";
        var body = Program(state, v1); body.Variables.Add(new() { Name = "keyName", DefaultValue = "NumLock" }); body.Variables.Add(new() { Name = "duration", Type = ActionValueType.Integer, DefaultValue = "125" });
        var api = new Api(); Assert.True(ActionFlowRunner.Run(body, Host(api)).Completed); Assert.Equal(new[] { "state:144:False", "v1:True:250" }, api.Calls);
    }
    [Theory] [InlineData("key_down")] [InlineData("key_up")]
    public void Mouse_state_can_be_read_but_mouse_keyboard_mutation_is_rejected(string mode)
    {
        var result = ActionFlowRunner.Run(Program(Step(mode, "LButton")), Host(new())); Assert.False(result.Completed); Assert.Equal("key", Assert.Single(result.Events).ExpressionError?.Field);
    }
    [Fact]
    public void State_failure_or_cancellation_preserves_both_old_values()
    {
        foreach (bool cancel in new[] { false, true }) {
            bool cancelled = false; var api = new Api { OnCall = () => { if (cancel) cancelled = true; else throw new InvalidOperationException("unavailable"); } };
            var result = ActionFlowRunner.Run(Program(Step()), Host(api) with { IsCancelled = () => cancelled });
            Assert.False(result.Completed); Assert.Equal(cancel, result.Cancelled); Assert.Equal(false, result.Variables["down"]); Assert.Equal(true, result.Variables["locked"]);
        }
    }
    [Theory] [InlineData("type")] [InlineData("getRealMouseState")]
    public void Controls_accept_variable_sources_as_required_by_the_general_parameter_contract(string field)
    {
        var step = Step(); step.Inputs[field].Variable = "control"; var body = Program(step);
        body.Variables.Add(new() { Name = "control", Type = field == "type" ? ActionValueType.Text : ActionValueType.Boolean, DefaultValue = field == "type" ? "key_up" : "true" });
        var api = new Api(); Assert.True(ActionFlowRunner.Run(body, Host(api)).Completed); Assert.Equal(field == "type" ? "key:20:False" : "state:20:True", Assert.Single(api.Calls));
    }
    [Theory] [InlineData("unknown")] [InlineData("$= \"key_down\"")]
    public void Unknown_or_expression_modes_keep_configuration_and_resolve_only_at_runtime(string value)
    {
        var step = Step(); step.Inputs["type"].Value = value; var body = Program(step); ActionProgramValidator.Validate(body);
        var api = new Api(); var result = ActionFlowRunner.Run(body, Host(api)); Assert.Equal(value.StartsWith("$="), result.Completed); Assert.Equal(2, step.Outputs.Count); Assert.True(step.Inputs.ContainsKey("keepMs"));
    }
    [Fact]
    public void Negative_virtual_duration_is_located_before_the_host_runs()
    {
        var step = Step("key_keydown_v1"); step.Inputs["keepMs"].Value = "$= -1L";
        var result = ActionFlowRunner.Run(Program(step), Host(new())); Assert.False(result.Completed); Assert.Equal("keepMs", Assert.Single(result.Events).ExpressionError?.Field);
    }
    [Fact]
    public void Invalid_bound_key_reports_the_binding_name_and_the_receiving_field()
    {
        var step = Step(); step.Inputs["key"].Variable = "keyName"; var body = Program(step); body.Variables.Add(new() { Name = "keyName", DefaultValue = "Ctrl+A" });
        var result = ActionFlowRunner.Run(body, Host(new())); var error = Assert.Single(result.Events).ExpressionError; Assert.NotNull(error); Assert.Equal("key", error.Field); Assert.Equal("keyName", error.Expression);
    }
}
