using Clockwork.Core;

namespace Clockwork.Tests.Core;

public sealed class ActionOutputBindingTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => Assert.Fail("pure output binding") };

    [Fact]
    public void A_json_output_conversion_identifies_the_port_without_committing_other_outputs()
    {
        var step = ActionModules.Create(ActionJsonExtract.Key);
        step.Inputs["data"].Value = "{\"first\":42,\"second\":\"bad\"}";
        step.Inputs["p0"].Value = "first";
        step.Inputs["p1"].Value = "second";
        step.Inputs["stopIfFail"].Value = "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["v0"] = "first", ["v1"] = "second" };
        var program = new ActionProgram
        {
            Variables = [new() { Name = "ok", Type = ActionValueType.Boolean },
                new() { Name = "first", Type = ActionValueType.Integer, DefaultValue = "7" },
                new() { Name = "second", Type = ActionValueType.Integer, DefaultValue = "8" }],
            Steps = [step],
        };
        var result = ActionFlowRunner.Run(program, Host());
        Assert.False(result.Completed);
        var error = Assert.IsType<ActionExpressionException>(result.Failure!.ExpressionError);
        Assert.Equal(step.Id, error.StepId);
        Assert.Equal(ActionExpressionStage.Conversion, error.Stage);
        Assert.True(error.IsOutput);
        Assert.Equal("v1", error.Field);
        Assert.Equal("second", error.ReceiverVariable);
        Assert.Contains(ActionJsonExtract.Module.Outputs.Single(p => p.Key == "v1").DisplayLabel, error.Context);
        Assert.Equal(false, result.Variables["ok"]);
        Assert.Equal(7L, result.Variables["first"]);
        Assert.Equal(8L, result.Variables["second"]);
    }

    [Fact]
    public void A_dynamic_subprogram_output_uses_the_declared_variable_label()
    {
        var sub = new ActionSubprogram { Name = "producer", Variables =
            [new() { Name = "answer", Type = ActionValueType.Any, DefaultValue = "bad", IsOutput = true }] };
        var call = ActionModules.Create("sys:subprogram");
        call.SubprogramId = sub.Id;
        call.Outputs["output:answer"] = "number";
        var program = new ActionProgram { Variables = [new() { Name = "number", Type = ActionValueType.Integer, DefaultValue = "9" }],
            Subprograms = [sub], Steps = [call] };
        var result = ActionFlowRunner.Run(program, Host());
        Assert.False(result.Completed);
        var error = Assert.IsType<ActionExpressionException>(result.Failure!.ExpressionError);
        Assert.Equal(call.Id, error.StepId);
        Assert.Equal("output:answer", error.Field);
        Assert.Equal("number", error.ReceiverVariable);
        Assert.Contains("answer → number", error.Context);
        Assert.Equal(9L, result.Variables["number"]);
    }
}
