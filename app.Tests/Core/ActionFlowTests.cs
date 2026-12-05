using System.IO;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionFlowTests
{
    [Theory]
    [InlineData(true, "中文 a&b?+/#", "https://www.google.com/search?q=%E4%B8%AD%E6%96%87%20a%26b%3F%2B%2F%23")]
    [InlineData(false, "stale clipboard", "https://www.google.com")]
    [InlineData(true, "", "https://www.google.com/search?q=")]
    public void Selection_outputs_drive_exactly_one_branch(bool success, string text, string expected)
    {
        var program = ActionModules.SearchSelection();
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(program, new()
        {
            OpenUrl = opened.Add,
            ReadSelectedText = (wait, _) => { Assert.Equal(250, wait.WaitMs); return new(success, text); },
        });
        Assert.True(result.Completed);
        Assert.False(result.Cancelled);
        Assert.Equal(expected, Assert.Single(opened));
        Assert.Equal(success, result.Variables["selected"]);
        Assert.Equal(success ? text : "", result.Variables["selectedText"]);
        Assert.Equal(success ? Uri.EscapeDataString(text) : "", result.Variables["encodedText"]);
        Assert.Equal(3, result.Events.Count);
        Assert.DoesNotContain(result.Events, e => e.StepId == (success ? program.Steps[1].Else[0].Id : program.Steps[1].Then[0].Id));
    }

    [Fact]
    public void Default_failure_policy_stops_after_writing_selected_failure_outputs()
    {
        var program = ActionModules.SearchSelection();
        program.Steps[0].Inputs["stopIfFail"].Value = "true";
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(false, "stale") });
        Assert.False(result.Completed);
        Assert.False(result.Cancelled);
        Assert.False((bool)result.Variables["selected"]);
        Assert.Equal("", result.Variables["selectedText"]);
        Assert.Single(result.Events);
        Assert.Empty(opened);
    }

    [Fact]
    public void Reader_exception_is_a_module_failure_that_can_take_the_else_branch()
    {
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(ActionModules.SearchSelection(), new()
        {
            OpenUrl = opened.Add, ReadSelectedText = (_, _) => throw new IOException("copy unavailable"),
        });
        Assert.True(result.Completed);
        Assert.Equal("copy unavailable", result.Events[0].Error);
        Assert.Equal("https://www.google.com", Assert.Single(opened));
    }

    [Fact]
    public void Variables_are_initialized_for_each_run_and_unbound_slots_do_not_write()
    {
        var program = ActionModules.SearchSelection();
        program.Variables[0].DefaultValue = "initial";
        program.Steps[0].Outputs.Remove("output");
        int count = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, ReadSelectedText = (_, _) => ++count == 1 ? new(true, "one") : new(false, "stale") };
        var first = ActionFlowRunner.Run(program, host);
        var second = ActionFlowRunner.Run(program, host);
        Assert.Equal("one", first.Variables["encodedText"]);
        Assert.Equal("", second.Variables["encodedText"]);
        Assert.Equal("initial", second.Variables["selectedText"]);
        Assert.False((bool)second.Variables["selected"]);
    }

    [Fact]
    public void Nested_if_uses_typed_bindings_and_disabled_steps_have_no_outputs_or_side_effects()
    {
        var program = ActionModules.SearchSelection();
        var nested = ActionModules.Create("sys:if");
        nested.Inputs["condition"].Value = "true";
        nested.Then.Add(program.Steps[1].Then[0]);
        program.Steps[1].Then = [nested];
        program.Steps[0].Enabled = false;
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => throw new Exception("must not read") });
        Assert.True(result.Completed);
        Assert.Equal("https://www.google.com", Assert.Single(opened));
        Assert.DoesNotContain(result.Events, e => e.StepId == program.Steps[0].Id);
    }

    [Fact]
    public void Text_variables_do_not_act_as_boolean_conditions_and_invalid_ports_are_rejected_before_execution()
    {
        var program = ActionModules.SearchSelection();
        program.Steps[1].Inputs["condition"].Variable = "selectedText";
        Assert.Throws<InvalidDataException>(() => ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("must not open") }));
        program.Steps[1].Inputs["condition"].Variable = "selected";
        program.Steps[0].Outputs["notAResult"] = "selectedText";
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program));
        program.Steps[0].Outputs.Remove("notAResult");
        program.Steps[0].Outputs["isSuccess"] = "selectedText";
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program));
    }

    [Fact]
    public void Open_url_failure_writes_success_false_and_obeys_its_failure_policy()
    {
        var step = ActionModules.Create("sys:openUrl");
        step.Inputs["url"].Value = "https://example.com";
        step.Inputs["stopIfFail"].Value = "false";
        step.Outputs["isSuccess"] = "opened";
        var program = new ActionProgram { Variables = [new() { Name = "opened", Type = ActionValueType.Boolean }], Steps = [step] };
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => throw new IOException("browser unavailable") });
        Assert.True(result.Completed);
        Assert.False((bool)result.Variables["opened"]);
        step.Inputs["stopIfFail"].Value = "true";
        Assert.False(ActionFlowRunner.Run(program, new() { OpenUrl = _ => throw new IOException() }).Completed);
    }

    [Fact]
    public void Cancellation_between_read_and_branch_prevents_followup_operations()
    {
        bool cancelled = false;
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(ActionModules.SearchSelection(), new()
        {
            OpenUrl = opened.Add, IsCancelled = () => cancelled,
            ReadSelectedText = (_, _) => { cancelled = true; return new(true, "private text"); },
        });
        Assert.True(result.Cancelled);
        Assert.False(result.Completed);
        Assert.Empty(opened);
    }

    [Fact]
    public void Saved_composite_and_both_entry_references_roundtrip_then_use_updated_parameters()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-flow-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var draft = library.Draft();
            var action = new ActionDefinition { Name = "Selection", Content = ActionModules.SearchSelection() };
            draft.Actions.Add(action);
            draft.PanelLocations.Add(new() { ActionId = action.Id });
            draft.HotkeyTriggers.Add(new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" });
            library.Save(draft);
            library = new ActionLibrary(path);
            draft = library.Draft();
            ((ActionProgram)draft.Resolve(action.Id).Content).Steps[1].Else[0].Inputs["url"].Value = "https://example.com/home";
            library.Save(draft);
            var opened = new List<string>();
            foreach (var id in new[] { library.Document.PanelLocations.Single().ActionId, library.Document.HotkeyTriggers.Single().ActionId })
                Assert.True(ActionLibrary.Run(library.Snapshot(id), new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(false, "") }).Completed);
            Assert.Equal(new[] { "https://example.com/home", "https://example.com/home" }, opened);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("https://example.com/{name}", "https://example.com/{name}")]
    [InlineData("$$https://example.com/{name}", "https://example.com/a&b")]
    [InlineData("$$$$https://example.com/{name}", "https://example.com/a&b")]
    public void Fixed_values_and_interpolation_have_distinct_rules(string input, string expected)
    {
        var variables = new Dictionary<string, object> { ["name"] = "a&b" };
        Assert.Equal(expected, ActionParameters.Resolve(new() { Value = input }, ActionValueType.Text, variables));
        Assert.Equal("a&b", ActionParameters.Resolve(new() { Variable = "name", Value = "$=unused" }, ActionValueType.Text, variables));
    }

    [Fact]
    public void Parameters_convert_after_variable_resolution_and_refresh_each_step()
    {
        var program = ActionModules.SearchSelection();
        program.Variables.Add(new() { Name = "wait", DefaultValue = "300" });
        program.Steps[0].Inputs["waitMs"] = new() { Variable = "wait" };
        var second = ActionModules.SearchSelection();
        program.Steps.AddRange(second.Steps);
        int calls = 0;
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(program, new()
        {
            OpenUrl = opened.Add,
            ReadSelectedText = (wait, _) =>
            {
                Assert.Equal(calls == 0 ? 300 : 250, wait.WaitMs);
                return ++calls == 1 ? new(true, "one") : new(false, "stale");
            },
        });
        Assert.True(result.Completed);
        Assert.Equal(new[] { "https://www.google.com/search?q=one", "https://www.google.com" }, opened);
    }

    [Fact]
    public async Task Stop_during_foreground_preparation_is_not_cleared_when_execution_starts()
    {
        var config = new RootConfig();
        var runner = new RunOrchestrator(() => config, () => Path.GetTempPath(),
            new AppDiagnostics(() => Path.GetTempPath()));
        var ready = new TaskCompletionSource();
        var action = new ActionDefinition { Name = "Search", Content = ActionModules.SearchSelection() };
        var running = runner.RunLibraryAsync(action,
            new() { OpenUrl = _ => Assert.Fail("cancelled before execution") }, _ => ready.Task);
        try
        {
            Assert.True(runner.IsRunning);
            runner.StopRunningActions();
            ready.SetResult();
            var result = await running;
            Assert.True(result.Cancelled);
            Assert.Empty(result.Events);
            Assert.False(runner.IsRunning);
        }
        finally { ready.TrySetResult(); StopSignal.Clear(); }
    }

    [Fact]
    public async Task Detached_library_instances_keep_the_run_gate_until_they_finish()
    {
        using var ready = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        Func<bool>? childCancelled = null;
        var config = new RootConfig();
        var runner = new RunOrchestrator(() => config, () => Path.GetTempPath(), new AppDiagnostics(() => Path.GetTempPath()));
        var child = new ActionDefinition { Name = "child", Content = new ActionProgram { Steps = [ActionModules.Create("sys:getSelectedText")] } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = "false";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [call] } };
        try
        {
            Assert.True((await runner.RunLibraryAsync(parent, new() { OpenUrl = _ => { }, ReadSelectedText = (_, cancelled) =>
                { childCancelled = cancelled; ready.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); return new(true, "text"); } },
                document: new() { Actions = [parent, child] })).Completed);
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10))); Assert.True(runner.IsRunning);
            runner.StopRunningActions(); Assert.True(childCancelled!());
            int opened = 0;
            var next = await runner.RunLibraryAsync(new() { Name = "next", Content = new UrlOperation { Url = "https://example.com" } },
                new() { OpenUrl = _ => opened++ });
            Assert.True(next.Completed); Assert.Equal(1, opened); Assert.True(childCancelled());
            StopSignal.Clear(); Assert.True(childCancelled()); Assert.True(runner.IsRunning);
            release.Set();
            var until = DateTime.UtcNow.AddSeconds(10);
            while (runner.IsRunning && DateTime.UtcNow < until) await Task.Delay(10);
            Assert.False(runner.IsRunning);
        }
        finally { release.Set(); StopSignal.Clear(); }
    }
}
