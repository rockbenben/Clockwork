using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Native;

namespace Clockwork.Tests.Core;

public class WindowSimilarFlowTests
{
    internal static ActionProgram Program(string mode)
    {
        var step = ActionModules.Create(ActionWindowOperations.Key); step.Inputs["type"].Value = mode; step.Inputs["hWnd"].Variable = "target";
        foreach (var port in ActionWindowOperations.Module.Outputs.Where(p => ActionWindowOperations.Uses(mode, p.Key, true))) step.Outputs[port.Key] = "v_" + port.Key;
        return new() { Variables = [new() { Name = "target", Type = ActionValueType.Integer, DefaultValue = "10" }, ..ActionWindowOperations.Module.Outputs.Select(p => new ActionVariable { Name = "v_" + p.Key, Type = p.Type })], Steps = [step] };
    }
    [Theory]
    [InlineData("closeSimilar")] [InlineData("minimizeSimilar")] [InlineData("restoreSimilar")] [InlineData("switchSimilar")]
    public void All_similar_modes_write_their_exact_typed_counters_through_the_action_runner(string mode)
    {
        var source = new WindowSimilarOperationsTests.Source(); source.Windows[20] = source.Windows[20] with { Minimized = true, RestoreMaximized = true };
        var native = new WindowSimilarOperationsTests.Native();
        var result = ActionFlowRunner.Run(Program(mode), new() { OpenUrl = _ => Assert.Fail("no URL"), CreateWindowOperations = () => new WindowOperationsNative(native, source) });
        Assert.True(result.Completed); Assert.True((bool)result.Variables["v_isSuccess"]); Assert.Equal(3L, result.Variables["v_matchedCount"]);
        foreach (var port in ActionWindowOperations.Module.Outputs.Where(p => ActionWindowOperations.Uses(mode, p.Key, true) && p.Type == ActionValueType.Integer)) Assert.IsType<long>(result.Variables["v_" + port.Key]);
    }
    [Fact]
    public void Dynamic_mode_and_partial_counts_feed_If_without_losing_the_successful_close_requests()
    {
        var program = Program("closeSimilar"); program.Variables.Add(new() { Name = "mode", DefaultValue = "closeSimilar" });
        var step = program.Steps[0]; step.Inputs["type"].Value = "$= {mode}"; step.Inputs["stopIfFail"].Value = "false"; step.Inputs["alpha"].Value = "$= int.Parse(\"inactive\")";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= !{v_isSuccess} && {v_requestedCount} == 2 && {v_requestFailedCount} == 1 && {v_permissionDeniedCount} == 1";
        var output = ActionModules.Create("sys:openUrl"); output.Inputs["url"].Value = "https://example.invalid/partial"; branch.Then.Add(output); program.Steps.Add(branch);
        var source = new WindowSimilarOperationsTests.Source(); var native = new WindowSimilarOperationsTests.Native(); native.Failures[20] = new UnauthorizedAccessException("denied"); var urls = new List<string>();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = url => urls.Add(url), CreateWindowOperations = () => new WindowOperationsNative(native, source) });
        Assert.True(result.Completed); Assert.Equal("https://example.invalid/partial", Assert.Single(urls)); Assert.Equal(2L, result.Variables["v_requestedCount"]); Assert.False(result.Events[0].Success);
    }
    [Fact]
    public void Default_failure_stops_the_next_step_and_cancellation_preserves_existing_counts()
    {
        var program = Program("closeSimilar"); var source = new WindowSimilarOperationsTests.Source(); var native = new WindowSimilarOperationsTests.Native(); native.Failures[20] = new UnauthorizedAccessException("denied");
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("no URL"), CreateWindowOperations = () => new WindowOperationsNative(native, source) });
        Assert.False(result.Completed); Assert.Equal(2L, result.Variables["v_requestedCount"]);
        bool stop = false; native = new() { BeforeApply = _ => stop = true }; source = new(); program.Variables.Single(v => v.Name == "v_requestedCount").DefaultValue = "9";
        result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("no URL"), IsCancelled = () => stop, CreateWindowOperations = () => new WindowOperationsNative(native, source) });
        Assert.True(result.Cancelled); Assert.Equal(9L, result.Variables["v_requestedCount"]); Assert.Equal(source.Acquired, source.Released);
    }
    [Fact]
    public void Invalid_dynamic_direction_is_located_before_any_window_host_is_created()
    {
        var program = Program("switchSimilar"); program.Steps[0].Inputs["switchSimilarDirection"].Value = "$= \"sideways\"";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, CreateWindowOperations = () => throw new Exception("unexpected host") });
        Assert.False(result.Completed); Assert.Equal("switchSimilarDirection", result.Events[0].ExpressionError?.Field);
    }
}
