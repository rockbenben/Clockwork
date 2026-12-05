using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionLoopTests
{
    private static ActionProgramStep Open(string value)
    {
        var step = ActionModules.Create("sys:openUrl");
        step.Inputs["url"].Value = value;
        return step;
    }

    private static ActionProgramStep Repeat(int count)
    {
        var step = ActionModules.Create("sys:repeat");
        step.Inputs["count"].Value = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return step;
    }

    [Fact]
    public void Repeat_publishes_its_counter_before_each_body_and_uses_a_wait_between_iterations()
    {
        var loop = Repeat(3);
        loop.Inputs["startIndex"].Value = "5";
        loop.Inputs["repeatDelayMs"].Value = "7";
        loop.Outputs["count"] = "index";
        loop.Then.Add(Open("$$https://example.com/{index}"));
        var program = new ActionProgram { Variables = [new() { Name = "index", Type = ActionValueType.Number }], Steps = [loop] };
        var opened = new List<string>();
        var waits = new List<int>();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = opened.Add, Wait = ms => { waits.Add(ms); return true; } });
        Assert.True(result.Completed);
        Assert.Equal(new[] { "https://example.com/5", "https://example.com/6", "https://example.com/7" }, opened);
        Assert.Equal(new[] { 7, 7 }, waits);
    }

    [Fact]
    public void Repeat_reads_its_stop_condition_again_at_each_iteration_start()
    {
        var loop = Repeat(-1);
        loop.Inputs["stopCondition"] = new() { Variable = "done" };
        loop.Inputs["repeatDelayMs"].Value = "0";
        var read = ActionModules.Create("sys:getSelectedText");
        read.Inputs["stopIfFail"].Value = "false";
        read.Outputs["isSuccess"] = "done";
        loop.Then.Add(read);
        int reads = 0;
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "done", Type = ActionValueType.Boolean }],
            Steps = [loop, Open("https://example.com/after")],
        }, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(++reads == 2, "text") });
        Assert.True(result.Completed);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Break_and_continue_propagate_through_if_to_the_nearest_loop_only()
    {
        var outer = Repeat(2);
        var inner = Repeat(3);
        var branch = ActionModules.Create("sys:if");
        branch.Inputs["condition"].Value = "true";
        branch.Then.Add(ActionModules.Create("sys:break"));
        inner.Then = [Open("https://example.com/inner"), branch, Open("https://example.com/unreachable")];
        outer.Then = [inner, Open("https://example.com/outer"), ActionModules.Create("sys:continue"), Open("https://example.com/unreachable")];
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [outer, Open("https://example.com/after")] },
            new() { OpenUrl = opened.Add, Wait = _ => true });
        Assert.True(result.Completed);
        Assert.Equal(new[] { "https://example.com/inner", "https://example.com/outer", "https://example.com/inner", "https://example.com/outer", "https://example.com/after" }, opened);
    }

    [Fact]
    public void Each_supports_mixed_scalar_items_and_independent_typed_outputs()
    {
        var each = ActionModules.Create("sys:each");
        each.Inputs["input"] = new() { Variable = "items" };
        each.Outputs = new() { ["item"] = "item", ["count"] = "index", ["isSuccess"] = "ok" };
        each.Then.Add(Open("$$https://example.com/{index}/{item}"));
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "items", Type = ActionValueType.List, DefaultValue = "[\"one\",2,true]" },
                new() { Name = "item", Type = ActionValueType.Any }, new() { Name = "index", Type = ActionValueType.Number },
                new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [each],
        }, new() { OpenUrl = opened.Add });
        Assert.True(result.Completed);
        Assert.Equal(new[] { "https://example.com/0/one", "https://example.com/1/2", "https://example.com/2/True" }, opened);
        Assert.True((bool)result.Variables["ok"]);
        Assert.True((bool)result.Variables["item"]);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 2)]
    public void Each_failure_policy_handles_a_bad_item_without_partial_output_writes(bool stop, bool completed, int expectedAttempts)
    {
        var each = ActionModules.Create("sys:each");
        each.Inputs["input"].Value = "[1,\"bad\",3]";
        each.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        each.Outputs = new() { ["item"] = "number", ["count"] = "index", ["isSuccess"] = "ok" };
        each.Then.Add(Open("$$https://example.com/{index}/{number}"));
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "number", Type = ActionValueType.Number }, new() { Name = "index", Type = ActionValueType.Number },
                new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [each],
        }, new() { OpenUrl = opened.Add });
        Assert.Equal(completed, result.Completed);
        Assert.Equal(expectedAttempts, opened.Count);
        Assert.False((bool)result.Variables["ok"]);
        Assert.False(result.Events.Last().Success);
        Assert.Equal(stop ? 0d : 2d, result.Variables["index"]);
    }

    [Fact]
    public void Nested_each_can_iterate_a_list_item_using_the_same_pipeline()
    {
        var outer = ActionModules.Create("sys:each");
        outer.Inputs["input"].Value = "[[\"a\",\"b\"],[\"c\"]]";
        outer.Outputs["item"] = "row";
        var inner = ActionModules.Create("sys:each");
        inner.Inputs["input"] = new() { Variable = "row" };
        inner.Outputs["item"] = "cell";
        inner.Then.Add(Open("$$https://example.com/{cell}"));
        outer.Then.Add(inner);
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram
        {
            Variables = [new() { Name = "row", Type = ActionValueType.List }, new() { Name = "cell" }], Steps = [outer],
        }, new() { OpenUrl = opened.Add });
        Assert.True(result.Completed);
        Assert.Equal(new[] { "https://example.com/a", "https://example.com/b", "https://example.com/c" }, opened);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stop_leaves_all_enclosing_loops_and_returns_its_result(bool isError)
    {
        var stop = ActionModules.Create("sys:stop");
        stop.Inputs["isError"].Value = isError ? "true" : "false";
        stop.Inputs["return"].Value = "finished";
        stop.Inputs["showMessage"].Value = "message";
        var inner = Repeat(2); inner.Then = [stop];
        var outer = Repeat(2); outer.Then = [inner, Open("https://example.com/unreachable")];
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [outer, Open("https://example.com/unreachable")] }, new() { OpenUrl = opened.Add });
        Assert.True(result.Stopped);
        Assert.False(result.Cancelled);
        Assert.Equal(!isError, result.Completed);
        Assert.Equal("finished", result.ReturnValue);
        Assert.Equal("message", result.Message);
        Assert.Empty(opened);
    }

    [Fact]
    public void Empty_infinite_loop_is_bounded_by_the_shared_budget()
    {
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Repeat(-1)] }, new() { OpenUrl = _ => { }, Wait = _ => true });
        Assert.False(result.Completed);
        Assert.False(result.Cancelled);
        Assert.Contains(result.Events, e => e.Error == Clockwork.I18n.Strings.Get("Warn_RunBudget"));
    }

    [Fact]
    public void Cancelling_a_loop_wait_prevents_the_next_iteration()
    {
        var loop = Repeat(3); loop.Then.Add(Open("https://example.com"));
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [loop] }, new() { OpenUrl = opened.Add, Wait = _ => false });
        Assert.True(result.Cancelled);
        Assert.Single(opened);
    }

    [Theory]
    [InlineData("sys:break")]
    [InlineData("sys:continue")]
    public void Control_outside_a_loop_is_rejected_before_any_execution(string module)
    {
        var branch = ActionModules.Create("sys:if");
        branch.Then.Add(ActionModules.Create(module));
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(new() { Steps = [branch] }));
    }

    [Fact]
    public void Empty_inputs_do_not_run_loop_bodies_and_invalid_counts_fail_honestly()
    {
        var repeat = Repeat(0); repeat.Then.Add(Open("https://example.com/unreachable"));
        var each = ActionModules.Create("sys:each"); each.Inputs["input"].Value = "[]"; each.Then.Add(Open("https://example.com/unreachable"));
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("empty body ran") };
        Assert.True(ActionFlowRunner.Run(new ActionProgram { Steps = [repeat, each] }, host).Completed);
        repeat.Inputs["count"].Value = "-2";
        Assert.False(ActionFlowRunner.Run(new ActionProgram { Steps = [repeat] }, host).Completed);
        repeat.Inputs["count"].Value = "1.5";
        var invalid = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Steps = [repeat] }));
        Assert.Equal("count", invalid.Field);
        repeat.Inputs["count"].Value = "$= 1.5";
        Assert.False(ActionFlowRunner.Run(new ActionProgram { Steps = [repeat] }, host).Completed);
    }

    [Fact]
    public void Library_roundtrip_preserves_list_variables_nested_bodies_and_output_bindings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-loop-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var each = ActionModules.Create("sys:each");
            each.Inputs["input"] = new() { Variable = "urls" };
            each.Outputs["item"] = "item";
            var repeat = Repeat(2);
            repeat.Inputs["repeatDelayMs"].Value = "0";
            repeat.Then.Add(Open("$${item}"));
            each.Then.Add(repeat);
            var action = new ActionDefinition { Name = "Loop", Content = new ActionProgram
            {
                Variables = [new() { Name = "urls", Type = ActionValueType.List,
                    DefaultValue = "[\"https://example.com/a\",\"https://example.com/b\"]" }, new() { Name = "item" }], Steps = [each],
            } };
            var path = Path.Combine(directory, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var draft = library.Draft();
            draft.Actions.Add(action);
            draft.PanelLocations.Add(new() { ActionId = action.Id });
            library.Save(draft);
            library = new ActionLibrary(path);
            var snapshot = library.Snapshot(library.Document.PanelLocations.Single().ActionId);
            Assert.Equal(each.Id, ((ActionProgram)snapshot.Content).Steps[0].Id);
            var opened = new List<string>();
            Assert.True(ActionLibrary.Run(snapshot, new() { OpenUrl = opened.Add }).Completed);
            Assert.Equal(new[] { "https://example.com/a", "https://example.com/a", "https://example.com/b", "https://example.com/b" }, opened);
        }
        finally { Directory.Delete(directory, true); }
    }
}
