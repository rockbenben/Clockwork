using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionTextSelectTests
{
    internal static ActionProgram Program(string operation = "SelectSingleFile", bool stop = false)
    {
        var step = ActionModules.Create(ActionTextSelect.Key);
        step.Inputs["operation"].Value = operation; step.Inputs["stopIfFail"].Value = stop.ToString();
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "text" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "text", DefaultValue = "previous" }], Steps = [step] };
    }
    [Fact]
    public void Ports_defaults_all_target_choices_and_current_value_conditions_match_the_snapshot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerTextSelectContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerTextSelectContract.json")));
        var root = fixture.RootElement; var module = ActionModules.Get(ActionTextSelect.Key);
        Assert.Equal(root.GetProperty("key").GetString(), module.Key);
        foreach (var (direction, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            var targets = root.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(targets.Select(t => t.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var (target, port) in targets.Zip(ports))
            {
                Assert.Equal(target.GetProperty("type").GetString() == "Boolean" ? ActionValueType.Boolean : ActionValueType.Text, port.Type);
                if (direction == "inputs") Assert.Equal(target.GetProperty("defaultValue").GetString(), port.DefaultValue);
            }
        }
        Assert.Equal(root.GetProperty("selections").GetProperty("operation").GetProperty("items").EnumerateArray().Select(t => t.GetProperty("value").GetString()), ActionTextSelect.Operations);
        var active = root.GetProperty("inputs")[1].GetProperty("validForList").EnumerateArray().Select(t => t.GetString()).ToArray();
        foreach (string operation in ActionTextSelect.Operations)
        {
            Assert.Equal(active.Contains(operation), ActionModules.UsesInput(Program(operation).Steps[0], "currValue"));
            if (ActionTextSelect.Supported(operation)) Assert.Equal(operation, ActionTextSelect.Operation(operation));
            else Assert.Throws<NotSupportedException>(() => ActionTextSelect.Operation(operation));
        }
        Assert.Equal(6, ActionModules.Choices(ActionTextSelect.Key, "operation").Length);
        Assert.True(ActionModules.IsControl(ActionTextSelect.Key, "operation"));
        foreach (string invalid in new[] { "", "selectSingleFile", "EditInCodeWindow", "ExtraSelectMenu" })
            Assert.Throws<InvalidDataException>(() => ActionTextSelect.Operation(invalid));
    }
    [Theory] [InlineData("SelectSingleFile")] [InlineData("SelectMultiFile")] [InlineData("SelectSingleFolder")] [InlineData("SelectSavePath")]
    public void Dynamic_file_selector_resolves_current_value_once_and_returns_literal_text(string operation)
    {
        var body = Program(); body.Steps[0].Inputs["operation"].Value = "$= \"" + operation + "\"";
        body.Steps[0].Inputs["currValue"].Value = "$$C:\\{text}.txt";
        var owner = new object(); int calls = 0;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, DialogOwner = owner, PickText = (request, _) => {
            calls++; Assert.Equal(operation, request.Operation); Assert.Equal(@"C:\previous.txt", request.CurrentValue); Assert.Same(owner, request.Owner);
            return "$= {literal} | path";
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, calls); Assert.True((bool)result.Variables["ok"], string.Join(";", result.Events.Select(e => e.Error)));
        Assert.Equal("$= {literal} | path", result.Variables["text"]);
    }
    [Theory] [InlineData("SelectActionId")] [InlineData("SelectActionName")]
    public void Saved_action_selection_ignores_inactive_current_value_and_can_call_the_result(string operation)
    {
        var body = Program(operation); body.Steps[0].Inputs["currValue"].Value = "$= throw new Exception(\"inactive\")";
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Variable = "text"; body.Steps.Add(call);
        var selected = new ActionDefinition { Name = "Target | {literal}", Content = new UrlOperation { Url = "https://example.com/selected" } };
        var action = new ActionDefinition { Name = "picker", Content = body }; var document = new ActionLibraryDocument { Actions = [action, selected] };
        string folder = Path.Combine(Path.GetTempPath(), "cw-text-select-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, ActionLibrary.FileName); new ActionLibrary(path).Save(document); document = new ActionLibrary(path).Document;
            var opened = new List<string>(); var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = opened.Add, PickText = (request, _) => {
                Assert.Empty(request.CurrentValue); Assert.Empty(opened);
                var item = Assert.Single(request.SelectableActions!(), t => t.Value == selected.Id);
                return operation == "SelectActionId" ? item.Value : item.Full;
            } }, document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "https://example.com/selected" }, opened);
        }
        finally { Directory.Delete(folder, true); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void User_cancellation_clears_outputs_and_stops_only_when_requested(bool stop)
    {
        var body = Program(stop: stop); var next = ActionModules.Create("sys:openUrl"); next.Inputs["url"].Value = "https://example.com/next"; body.Steps.Add(next);
        var opened = new List<string>(); var result = ActionFlowRunner.Run(body, new() { OpenUrl = opened.Add, PickText = (_, _) => null });
        Assert.Null(result.Failure); Assert.False(result.Cancelled); Assert.Equal(stop ? 0 : 1, opened.Count);
        Assert.False((bool)result.Variables["ok"]); Assert.Equal("", result.Variables["text"]);
    }
    [Fact]
    public void Empty_text_is_success_but_global_cancellation_writes_no_outputs()
    {
        var body = Program(); var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PickText = (_, _) => "" });
        Assert.True(result.Completed); Assert.True((bool)result.Variables["ok"]); Assert.Equal("", result.Variables["text"]);
        bool cancelled = false;
        result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, IsCancelled = () => cancelled, PickText = (_, _) => { cancelled = true; return "late"; } });
        Assert.True(result.Cancelled); Assert.Equal("previous", result.Variables["text"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Picker_failure_has_an_honest_receipt_and_obeys_stop_policy(bool stop)
    {
        var result = ActionFlowRunner.Run(Program(stop: stop), new() { OpenUrl = _ => { }, PickText = (_, _) => throw new IOException("picker failed") });
        Assert.NotNull(result.Failure); Assert.Equal(stop, !result.Completed); Assert.Contains(result.Events, e => e.Error == "picker failed");
        Assert.False((bool)result.Variables["ok"]); Assert.Equal("", result.Variables["text"]);
    }
    [Fact]
    public void Invalid_dynamic_selector_is_located_before_the_picker_is_called()
    {
        var body = Program(); body.Steps[0].Inputs["operation"].Value = "$= \"bogus\"";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PickText = (_, _) => throw new Exception("must not run") });
        Assert.NotNull(result.Failure); Assert.NotNull(result.Failure.ExpressionError);
        Assert.Equal("operation", result.Failure.ExpressionError.Field);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Selection_receipt_drives_the_corresponding_if_branch(bool success)
    {
        var body = Program(); var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok";
        var selected = ActionModules.Create("sys:openUrl"); selected.Inputs["url"].Variable = "text";
        var fallback = ActionModules.Create("sys:openUrl"); fallback.Inputs["url"].Value = "https://example.com/home";
        branch.Then.Add(selected); branch.Else.Add(fallback); body.Steps.Add(branch);
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = opened.Add, PickText = (_, _) => success ? "https://example.com/picked" : null });
        Assert.True(result.Completed); Assert.Equal(success ? "https://example.com/picked" : "https://example.com/home", Assert.Single(opened));
        Assert.DoesNotContain(result.Events, e => e.StepId == (success ? fallback.Id : selected.Id));
    }
    [Fact]
    public void Variable_selector_skips_an_invalid_inactive_seed_and_unbound_outputs_are_optional()
    {
        var body = Program(); body.Variables.Add(new() { Name = "tool", DefaultValue = "SelectActionName" });
        body.Steps[0].Inputs["operation"].Variable = "tool"; body.Steps[0].Inputs["currValue"].Value = "$= (1 / int.Parse(\"0\")).ToString()";
        body.Steps[0].Outputs.Clear();
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PickText = (request, _) => {
            Assert.Equal("SelectActionName", request.Operation); Assert.Empty(request.CurrentValue); return "literal name";
        } });
        Assert.True(result.Completed); Assert.Null(result.Failure); Assert.Equal("previous", result.Variables["text"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Invalid_seed_is_located_before_admission_and_oversized_receipt_is_rejected(bool badOutput)
    {
        var body = Program(stop: true); int calls = 0;
        if (!badOutput) body.Steps[0].Inputs["currValue"].Value = "$= (1 / int.Parse(\"0\")).ToString()";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PickText = (_, _) => { calls++; return new string('x', 262145); } });
        Assert.False(result.Completed); Assert.NotNull(result.Failure); Assert.Equal(badOutput ? 1 : 0, calls);
        Assert.Equal(badOutput ? "" : "previous", result.Variables["text"]);
        if (!badOutput) Assert.Equal("currValue", result.Failure.ExpressionError!.Field);
    }
}
