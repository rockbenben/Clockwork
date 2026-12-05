using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSubprogramDefaultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Supplied_module_inputs_skip_runtime_defaults_and_initialize_dependent_defaults(bool global)
    {
        var sub = ActionScriptSubprogramTests.Sub();
        sub.Variables[0].DefaultValue = "$= int.Parse(\"bad\").ToString()";
        var call = ActionModules.Create("sys:subprogram");
        call.SubprogramId = sub.Id;
        call.SubprogramScope = global ? ActionSubprogramScope.Public : ActionSubprogramScope.Local;
        call.Inputs["input:x"] = new() { Value = "provided" };
        call.Outputs["output:Result_TEXT"] = "result";
        var action = new ActionDefinition
        {
            Name = "module input defaults",
            Content = new ActionProgram
            {
                Variables = [new() { Name = "result" }],
                Steps = [call],
                Subprograms = global ? [] : [sub],
            }
        };
        var doc = new ActionLibraryDocument { Actions = [action], PublicSubprograms = global ? [sub] : [] };
        var result = new ActionRuntime().Run(action, ActionScriptSubprogramTests.Host(), doc);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("provided", result.Variables["result"]);
        call.Inputs.Clear();
        result = new ActionRuntime().Run(action, ActionScriptSubprogramTests.Host(), doc);
        Assert.False(result.Completed); Assert.Equal("x", result.Failure!.ExpressionError!.VariableName);
        Assert.Equal(sub.Id, result.Failure.ExpressionError.SubprogramId);
    }
}
