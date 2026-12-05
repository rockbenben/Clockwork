using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionCallStackTests
{
    [Theory]
    [InlineData("plain", 33, true)] [InlineData("plain", 34, false)]
    [InlineData("group", 33, true)] [InlineData("group", 34, false)]
    [InlineData("if", 33, true)] [InlineData("if", 34, false)]
    [InlineData("loop", 33, true)] [InlineData("loop", 34, false)]
    public void Composite_calls_keep_the_existing_nested_call_limit_without_exhausting_the_thread_stack(string wrapper, int levels, bool completes)
    {
        var leaf = new ActionDefinition { Name = "leaf", Content = new ActionProgram { Steps = [ActionStepGroupTests.Open("leaf")] } };
        var actions = new List<ActionDefinition> { leaf };
        for (int i = 1; i < levels; i++) {
            var call = ActionCallDebugTests.Call(actions[^1].Id); ActionProgramStep step = call;
            if (wrapper == "group") { step = ActionStepGroupTests.Group(false, call); step.Outputs.Clear(); }
            if (wrapper == "if") { step = ActionModules.Create("sys:if"); step.Inputs["condition"].Value = "true"; step.Then = [call]; }
            if (wrapper == "loop") { step = ActionModules.Create("sys:repeat"); step.Inputs["count"].Value = "1"; step.Inputs["repeatDelayMs"].Value = "0"; step.Then = [call]; }
            actions.Add(new() { Name = "caller " + i, Content = new ActionProgram { Steps = [step] } });
        }
        var runtime = new ActionRuntime(); int effects = 0, started = 0, finished = 0;
        runtime.InstanceStarted += () => started++; runtime.InstanceFinished += () => finished++;
        var result = runtime.Run(actions[^1], new() { OpenUrl = _ => effects++ }, new() { Actions = actions });
        Assert.Equal(completes, result.Completed); Assert.Equal(completes ? 1 : 0, effects); Assert.Equal(33, started); Assert.Equal(started, finished);
        Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(32, true)] [InlineData(33, false)]
    public void Public_subprograms_preserve_the_existing_frame_limit_without_large_module_frames(int count, bool completes)
    {
        var subs = Enumerable.Range(0, count).Select(i => new ActionSubprogram { Name = "public " + i }).ToList();
        ActionProgramStep Call(ActionSubprogram sub) { var step = ActionModules.Create("sys:subprogram"); step.SubprogramId = sub.Id; step.SubprogramScope = ActionSubprogramScope.Public; return step; }
        for (int i = 0; i < count; i++) subs[i].Steps = [i == count - 1 ? ActionStepGroupTests.Open("leaf") : Call(subs[i + 1])];
        var root = new ActionDefinition { Name = "root", Content = new ActionProgram { Steps = [Call(subs[0])] } }; int effects = 0;
        var result = new ActionRuntime().Run(root, new() { OpenUrl = _ => effects++ }, new() { Actions = [root], PublicSubprograms = subs });
        Assert.Equal(completes, result.Completed); Assert.Equal(completes ? 1 : 0, effects);
    }
}
