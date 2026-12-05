using System.IO;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionSubprogramTests
{
    private static ActionProgramStep Open(string url)
    {
        var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = url; return step;
    }

    private static ActionProgramStep Call(ActionSubprogram sub, bool stopOnFailure = true)
    {
        var step = ActionModules.Create("sys:subprogram"); step.SubprogramId = sub.Id;
        step.Inputs["stopIfFail"].Value = stopOnFailure ? "true" : "false"; return step;
    }

    private static ActionSubprogram Double()
    {
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "1";
        repeat.Inputs["startIndex"].Value = "$= {value} * 2";
        repeat.Inputs["repeatDelayMs"].Value = "0"; repeat.Outputs["count"] = "answer";
        return new() { Name = "double", Variables =
        [
            new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "3", IsInput = true },
            new() { Name = "answer", Type = ActionValueType.Number, IsOutput = true },
        ], Steps = [repeat, ActionModules.Create("sys:stop"), Open("https://example.com/unreachable")] };
    }

    [Fact]
    public void Calls_use_independent_frames_current_arguments_and_explicit_outputs()
    {
        var sub = Double(); var first = Call(sub); var second = Call(sub); var defaults = Call(sub);
        first.Inputs["input:value"] = new() { Value = "$= {value} - 40" };
        second.Inputs["input:value"] = new() { Value = "5" };
        first.Outputs["output:answer"] = second.Outputs["output:answer"] = defaults.Outputs["output:answer"] = "answer";
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "42" },
                new() { Name = "answer", Type = ActionValueType.Number }], Subprograms = [sub],
            Steps = [first, Open("$$https://example.com/{answer}"), second, Open("$$https://example.com/{answer}"),
                defaults, Open("$$https://example.com/{answer}")],
        }, new() { OpenUrl = opened.Add });
        Assert.True(result.Completed); Assert.False(result.Stopped);
        Assert.Equal(42d, result.Variables["value"]); Assert.Equal(6d, result.Variables["answer"]);
        Assert.Equal(new[] { "https://example.com/4", "https://example.com/10", "https://example.com/6" }, opened);
        Assert.Contains(result.Events, e => e.SubprogramId == sub.Id && e.Module == "sys:stop");
    }

    [Fact]
    public void Unbound_inputs_keep_fresh_defaults_and_list_arguments_keep_reference_identity()
    {
        var sub = Double(); var call = Call(sub); call.Outputs["output:answer"] = "answer";
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "answer", Type = ActionValueType.Number }],
            Subprograms = [sub], Steps = [call] }, new() { OpenUrl = _ => { } });
        Assert.Equal(6d, result.Variables["answer"]);

        var mutate = ActionModules.Create("sys:repeat");
        mutate.Inputs["count"].Value = "$= ((List<object>){items}).Remove(\"a\") ? 0 : 0";
        sub = new() { Name = "remove", Variables = [new() { Name = "items", Type = ActionValueType.List, IsInput = true }], Steps = [mutate] };
        call = Call(sub); call.Inputs["input:items"] = new() { Variable = "items" };
        result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "items", Type = ActionValueType.List, DefaultValue = "[\"a\",\"b\"]" }],
            Subprograms = [sub], Steps = [call],
        }, new() { OpenUrl = _ => { } });
        Assert.True(result.Completed);
        Assert.Equal(new object[] { "b" }, (IReadOnlyList<object>)result.Variables["items"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Error_return_obeys_the_callers_failure_policy_and_publishes_success(bool stopOnFailure)
    {
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["isError"].Value = "true"; stop.Inputs["return"].Value = "failed";
        var sub = new ActionSubprogram { Name = "failure", Variables = [new() { Name = "isSuccess", DefaultValue = "named output", IsOutput = true }], Steps = [stop] };
        var call = Call(sub, stopOnFailure); call.Outputs["isSuccess"] = "ok"; call.Outputs["output:isSuccess"] = "text";
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "text" }],
            Subprograms = [sub], Steps = [call, Open("https://example.com/after")],
        }, new() { OpenUrl = opened.Add });
        Assert.Equal(!stopOnFailure, result.Completed); Assert.False(result.Stopped);
        Assert.False((bool)result.Variables["ok"]); Assert.Equal("named output", result.Variables["text"]);
        Assert.Equal(stopOnFailure ? 0 : 1, opened.Count);
        Assert.Contains(result.Events, e => e.StepId == call.Id && e.Error == "failed");
    }

    [Theory]
    [InlineData("default", false)]
    [InlineData("forcestop", false)]
    [InlineData("forcestop", true)]
    public void Return_and_force_stop_have_distinct_nested_scopes(string method, bool isError)
    {
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["method"].Value = method;
        stop.Inputs["isError"].Value = isError ? "true" : "false";
        stop.Inputs["return"].Value = "returned"; stop.Inputs["showMessage"].Value = "message";
        var inner = new ActionSubprogram { Name = "inner", Steps = [stop] };
        var outer = new ActionSubprogram { Name = "outer", Steps = [Call(inner, false), Open("https://example.com/outer")] };
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram { Subprograms = [inner, outer],
            Steps = [Call(outer, false), Open("https://example.com/root")] }, new() { OpenUrl = opened.Add });
        Assert.Equal(method == "forcestop", result.Stopped);
        Assert.Equal(method == "forcestop", result.ForceStopped);
        Assert.Equal(!isError, result.Completed);
        Assert.Equal(method == "forcestop" ? "returned" : null, result.ReturnValue);
        Assert.Equal("message", result.Message);
        Assert.Equal(method == "forcestop" ? 0 : 2, opened.Count);
    }

    [Fact]
    public void Call_input_and_default_errors_identify_the_correct_scope()
    {
        var sub = Double(); sub.Variables[0].DefaultValue = "$= int.Parse(\"invalid\")";
        var call = Call(sub, false); call.Outputs["isSuccess"] = "ok";
        var program = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }],
            Subprograms = [sub], Steps = [call] };
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } });
        Assert.True(result.Completed); Assert.False((bool)result.Variables["ok"]);
        var error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(sub.Id, error.SubprogramId); Assert.Equal("value", error.VariableName);
        sub.Variables[0].DefaultValue = "0";
        call.Inputs["input:value"] = new() { Value = "$= int.Parse(\"invalid\")" };
        result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } });
        error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Null(error.SubprogramId); Assert.Equal(call.Id, error.StepId); Assert.Equal("input:value", error.Field);
    }

    [Fact]
    public void Nested_calls_share_cancellation_and_do_not_publish_cancelled_outputs()
    {
        var sub = Double(); sub.Steps[0].Inputs["count"].Value = "2"; sub.Steps[0].Inputs["repeatDelayMs"].Value = "1";
        var call = Call(sub, false); call.Outputs["output:answer"] = "answer";
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "answer", Type = ActionValueType.Number, DefaultValue = "-1" }],
            Subprograms = [sub], Steps = [call, Open("https://example.com/unreachable")],
        }, new() { OpenUrl = opened.Add, Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal(-1d, result.Variables["answer"]); Assert.Empty(opened);
    }

    [Fact]
    public void Recursive_calls_are_bounded_and_nested_loops_cannot_reset_the_budget()
    {
        var sub = new ActionSubprogram { Name = "recursive" }; sub.Steps.Add(Call(sub));
        var result = ActionFlowRunner.Run(new ActionProgram { Subprograms = [sub], Steps = [Call(sub)] }, new() { OpenUrl = _ => { } });
        Assert.False(result.Completed); Assert.Contains(result.Events, e => e.Error == Strings.Get("Flow_CallDepth"));
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1"; loop.Inputs["repeatDelayMs"].Value = "0";
        sub.Steps = [loop];
        var opened = new List<string>();
        result = ActionFlowRunner.Run(new ActionProgram { Subprograms = [sub],
            Steps = [Call(sub, false), Open("https://example.com/unreachable")] }, new() { OpenUrl = opened.Add });
        Assert.False(result.Completed); Assert.Empty(opened);
        Assert.Contains(result.Events, e => e.Error == Strings.Get("Warn_RunBudget"));
    }

    [Fact]
    public void Validation_and_roundtrip_preserve_definitions_and_reject_broken_interfaces()
    {
        var sub = Double(); var call = Call(sub); call.Inputs["input:value"] = new() { Value = "4" };
        var program = new ActionProgram { Subprograms = [sub], Steps = [call] };
        var directory = Path.Combine(Path.GetTempPath(), "cw-subprogram-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var draft = library.Draft(); var action = new ActionDefinition { Name = "local", Content = program };
            draft.Actions.Add(action); library.Save(draft);
            var loaded = (ActionProgram)new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Snapshot(action.Id).Content;
            Assert.Equal(sub.Id, loaded.Subprograms.Single().Id); Assert.Equal(sub.Id, loaded.Steps.Single().SubprogramId);
            Assert.True(loaded.Subprograms[0].Variables[0].IsInput); Assert.True(loaded.Subprograms[0].Variables[1].IsOutput);
        }
        finally { Directory.Delete(directory, true); }
        sub.Variables[0].IsInput = false;
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program));
        sub.Variables[0].IsInput = true; sub.Steps = [ActionModules.Create("sys:break")];
        var parentLoop = ActionModules.Create("sys:repeat"); parentLoop.Then.Add(call); program.Steps = [parentLoop];
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program));
        sub.Steps.Clear(); program.Subprograms.Clear();
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program));
    }
}
