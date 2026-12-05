using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionInputScriptModuleTests
{
    internal static ActionProgramStep Step(string data = "input:hello", bool stop = true)
    { var step = ActionModules.Create(ActionInputScript.Key); step.Inputs["data"].Value = data; step.Inputs["stopIfFail"].Value = stop ? "true" : "false"; step.Outputs["isSuccess"] = "ok"; return step; }
    internal static ActionProgram Program(ActionProgramStep step) => new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
    [Fact]
    public void Catalog_exposes_the_documented_ports_and_defaults()
    {
        Assert.Equal(new[] { "data", "stopIfFail" }, ActionInputScript.Module.Inputs.Select(p => p.Key));
        Assert.Equal(new[] { ActionValueType.Text, ActionValueType.Boolean }, ActionInputScript.Module.Inputs.Select(p => p.Type));
        Assert.Equal(new[] { "", "true" }, ActionInputScript.Module.Inputs.Select(p => p.DefaultValue));
        Assert.Equal("isSuccess", Assert.Single(ActionInputScript.Module.Outputs).Key);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Failure_writes_false_locates_the_source_and_obeys_stop_policy(bool stop)
    {
        var step = Step("input:hello\ndelay:20\ninput:never", stop); var program = Program(step); var next = ActionModules.Create("sys:openUrl"); next.Inputs["url"].Value = "https://example.com"; program.Steps.Add(next);
        var session = new ActionInputScriptTests.Session { OnRow = row => { if (row.Kind == ActionInputScriptKind.Delay) throw new IOException("injected"); } }; int opened = 0;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => opened++, RunInputScript = (plan, cancelled) => ActionInputScript.Execute(plan, () => session, cancelled) });
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(stop ? 0 : 1, opened); Assert.Equal(1, session.Disposals);
        var error = result.Events.First().ExpressionError; Assert.NotNull(error); Assert.Equal(step.Id, error.StepId); Assert.Equal("data", error.Field); Assert.Equal("delay:20", error.Fragment);
    }
    [Fact]
    public void Invalid_literal_is_rejected_before_backend_creation_with_its_field_and_row()
    {
        var step = Step("input:hello\nbogus:x"); var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(Program(step)));
        Assert.Equal(step.Id, error.StepId); Assert.Equal("data", error.Field); Assert.Equal(2, Assert.IsType<ActionInputScriptException>(error.InnerException).Line);
    }
    [Fact]
    public void Bound_script_is_evaluated_once_and_normal_stop_waits_for_all_rows_and_cleanup()
    {
        var step = Step(); step.Inputs["data"].Variable = "source"; var program = Program(step); program.Variables.Add(new() { Name = "source", DefaultValue = "$= \"input:one\\ndelay:5\\ninput:two\"" });
        bool stopped = false; var session = new ActionInputScriptTests.Session { OnRow = _ => stopped = true };
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("no browser"), IsCancelled = () => stopped, RunInputScript = (plan, cancelled) => ActionInputScript.Execute(plan, () => session, cancelled) });
        Assert.True(result.Cancelled); Assert.Equal(3, session.Rows.Count); Assert.Equal(1, session.Disposals);
    }
    [Fact]
    public void Cleanup_failure_cannot_be_ignored_by_stop_false()
    {
        var session = new ActionInputScriptTests.Session { CleanupFailure = new IOException("release failed") };
        var result = ActionFlowRunner.Run(Program(Step(stop: false)), new() { OpenUrl = _ => { }, RunInputScript = (plan, cancelled) => ActionInputScript.Execute(plan, () => session, cancelled) });
        Assert.False(result.Completed); Assert.Single(result.Events); Assert.Equal(1, session.Disposals);
    }
}
