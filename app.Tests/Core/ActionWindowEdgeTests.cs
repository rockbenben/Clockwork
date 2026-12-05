using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Native;

namespace Clockwork.Tests.Core;

public class ActionWindowEdgeTests
{
    internal sealed class Control : IActionWindowEdgeControl
    {
        internal readonly List<(long Handle, ActionWindowEdgeOptions Options)> Calls = []; internal bool Enabled, Busy;
        public ActionModuleResult Configure(long handle, ActionWindowEdgeOptions options, Func<bool> cancelled)
        {
            Calls.Add((handle, options)); if (Busy) return ActionWindowEdge.Result(false, true, "busy");
            Enabled = options.Action == "enable" || options.Action == "toggle" && !Enabled; return ActionWindowEdge.Result(true, Enabled);
        }
    }
    internal static ActionProgram Program(string action = "toggle")
    {
        var step = ActionModules.Create(ActionWindowOperations.Key); step.Inputs["type"].Value = "edgeAutoHide"; step.Inputs["edgeAutoHideAction"].Value = action;
        step.Outputs["isSuccess"] = "ok"; step.Outputs["isEdgeAutoHideEnabled"] = "enabled";
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "enabled", Type = ActionValueType.Boolean }], Steps = [step] };
    }
    [Fact]
    public void Catalog_defaults_and_live_foreground_flow_to_a_persistent_control_without_an_ephemeral_lease()
    {
        var control = new Control(); var api = new WindowSimilarOperationsTests.Native();
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { }, CreateWindowOperations = () => new WindowOperationsNative(api, edges: () => control) });
        Assert.True(result.Completed); Assert.True((bool)result.Variables["enabled"]); var call = Assert.Single(control.Calls);
        Assert.Equal(10, call.Handle); Assert.Equal(1, api.ForegroundReads); Assert.Equal("toggle", call.Options.Action); Assert.Equal("auto", call.Options.Edge); Assert.Equal(4, call.Options.RevealDip); Assert.Equal(600, call.Options.DelayMs); Assert.Equal("#468FFC", call.Options.Border.Text);
    }
    [Fact]
    public void Expressions_bindings_and_enabled_output_feed_If_and_a_later_disable()
    {
        var program = Program("enable"); program.Variables.Add(new() { Name = "width", Type = ActionValueType.Integer, DefaultValue = "6" });
        var step = program.Steps[0]; step.Inputs["edgeAutoHideRevealDip"].Variable = "width"; step.Inputs["edgeAutoHideDelayMs"].Value = "$= 150 * 2"; step.Inputs["edgeAutoHideEdge"].Value = "$= \"right\""; step.Inputs["borderColor"].Value = "none";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {ok} && {enabled}"; branch.Then = Program("disable").Steps; program.Steps.Add(branch);
        var control = new Control(); var api = new WindowSimilarOperationsTests.Native();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, CreateWindowOperations = () => new WindowOperationsNative(api, edges: () => control) });
        Assert.True(result.Completed); Assert.False((bool)result.Variables["enabled"]); Assert.Equal(2, control.Calls.Count); Assert.Equal(6, control.Calls[0].Options.RevealDip); Assert.Equal(300, control.Calls[0].Options.DelayMs); Assert.Equal("right", control.Calls[0].Options.Edge); Assert.Equal("none", control.Calls[0].Options.Border.Text);
    }
    [Theory]
    [InlineData("edgeAutoHideRevealDip", "$= 1")] [InlineData("edgeAutoHideRevealDip", "$= 17")]
    [InlineData("edgeAutoHideDelayMs", "$= 99")] [InlineData("edgeAutoHideDelayMs", "$= 5001")]
    [InlineData("edgeAutoHideAction", "$= \"bad\"")] [InlineData("edgeAutoHideEdge", "$= \"diagonal\"")] [InlineData("borderColor", "$= \"blue\"")]
    public void Bad_dynamic_parameters_are_located_before_creating_a_native_host(string field, string expression)
    {
        var program = Program(); program.Steps[0].Inputs[field].Value = expression;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, CreateWindowOperations = () => throw new Exception("unexpected host") });
        Assert.False(result.Completed); Assert.Equal(field, result.Events[0].ExpressionError?.Field);
    }
    [Fact]
    public void Another_controller_reports_failure_with_the_actual_enabled_state_and_obeys_stop_policy()
    {
        var program = Program(); program.Steps[0].Inputs["stopIfFail"].Value = "false"; var control = new Control { Busy = true }; var api = new WindowSimilarOperationsTests.Native();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, CreateWindowOperations = () => new WindowOperationsNative(api, edges: () => control) });
        Assert.True(result.Completed); Assert.False((bool)result.Variables["ok"]); Assert.True((bool)result.Variables["enabled"]);
    }
}
