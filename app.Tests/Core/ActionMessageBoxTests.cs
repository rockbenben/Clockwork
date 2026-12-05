using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionMessageBoxTests
{
    internal static ActionProgram Program(string mode = "default", string buttons = "OKCancel")
    {
        var step = ActionModules.Create(ActionMessageBox.Key); step.Inputs["operation"].Value = mode; step.Inputs["buttons"].Value = buttons;
        step.Outputs = new() { ["result"] = "answer", ["okOrYes"] = "confirmed" };
        return new() { Variables = [new() { Name = "answer", DefaultValue = "previous" }, new() { Name = "confirmed", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = [step] };
    }
    [Fact]
    public void Catalog_defaults_types_required_fields_conditions_and_choices_match_the_target_snapshot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerMessageBoxContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerMessageBoxContract.json")));
        var module = ActionModules.Get(ActionMessageBox.Key); var root = fixture.RootElement;
        foreach (string direction in new[] { "inputs", "outputs" })
        {
            var expected = root.GetProperty(direction).EnumerateArray().ToArray(); var ports = direction == "inputs" ? module.Inputs : module.Outputs;
            Assert.Equal(expected.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var target = expected.Single(t => t.GetProperty("key").GetString() == port.Key);
                Assert.Equal(target.GetProperty("type").GetString() == "Boolean" ? ActionValueType.Boolean : ActionValueType.Text, port.Type);
                if (direction == "inputs")
                {
                    Assert.Equal(target.GetProperty("defaultValue").GetString(), port.DefaultValue);
                    Assert.Equal(target.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required);
                }
                foreach (string mode in ActionMessageBox.Operations)
                {
                    var step = Program(mode).Steps[0];
                    bool active = !target.TryGetProperty("validForList", out var modes) || modes.EnumerateArray().Any(v => v.GetString() == mode);
                    Assert.Equal(active, direction == "inputs" ? ActionModules.UsesInput(step, port.Key) : ActionModules.UsesOutput(step, port.Key));
                }
            }
        }
        foreach (string key in new[] { "operation", "icon", "customIcon", "buttons" })
            Assert.Equal(root.GetProperty("selections").GetProperty(key).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("value").GetString()), ActionMessageBox.Choices(key).Select(c => c.Key));
    }
    [Theory] [InlineData("OK", "OK", true)] [InlineData("OKCancel", "Cancel", false)] [InlineData("YesNo", "Yes", true)] [InlineData("YesNo", "No", false)]
    public void Standard_answer_commits_named_outputs_and_continues(string set, string answer, bool confirmed)
    {
        var result = ActionFlowRunner.Run(Program(buttons: set), new() { OpenUrl = _ => { }, ShowMessageBox = (request, _) => { Assert.Equal("default", request.Operation); Assert.Contains(request.Buttons, b => b.Value == answer); return answer; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(answer, result.Variables["answer"]); Assert.Equal(confirmed, result.Variables["confirmed"]);
    }
    [Theory] [InlineData("Cancel")] [InlineData("")]
    public void Custom_cancel_or_close_is_a_value_and_preserves_the_inactive_confirmation_output(string answer)
    {
        var body = Program("custom"); body.Steps[0].Inputs["icon"].Value = "$= int.Parse(\"unused\").ToString()";
        body.Steps[0].Inputs["buttons"].Value = "unused"; body.Steps[0].Inputs["customIcon"].Value = ""; body.Steps[0].Inputs["defaultButton"].Value = "";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ShowMessageBox = (request, _) => { Assert.Equal("", request.Icon); Assert.Equal("", request.DefaultButton); return answer; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(answer, result.Variables["answer"]); Assert.Equal(true, result.Variables["confirmed"]);
    }
    [Fact]
    public void Answer_binding_drives_the_next_If_without_rereading_or_repeating_the_dialog()
    {
        var body = Program(buttons: "YesNo"); var condition = ActionModules.Create("sys:if"); condition.Inputs["condition"].Variable = "confirmed";
        var yes = ActionModules.Create("sys:openUrl"); yes.Inputs["url"].Value = "https://example.com/search";
        var no = ActionModules.Create("sys:openUrl"); no.Inputs["url"].Value = "https://example.com/";
        condition.Then.Add(yes); condition.Else.Add(no); body.Steps.Add(condition); int calls = 0; var opened = new List<string>();
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = opened.Add, ShowMessageBox = (_, _) => { calls++; return "No"; } });
        Assert.True(result.Completed); Assert.Equal(1, calls); Assert.Equal(new[] { "https://example.com/" }, opened);
    }
    [Fact]
    public void Dynamic_mode_and_parameters_resolve_before_the_dialog_and_only_once()
    {
        var body = Program(); body.Steps[0].Inputs["operation"].Value = "$= \"custom\""; body.Steps[0].Inputs["message"].Variable = "answer";
        body.Steps[0].Inputs["title"].Value = "$= \"动态标题\""; body.Steps[0].Inputs["restoreFocus"].Value = "$= false";
        body.Steps[0].Inputs["customButtons"].Value = "$= \"Search|search\\nHome|home\""; body.Steps[0].Inputs["defaultButton"].Value = "home";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ShowMessageBox = (request, _) => {
            Assert.Equal("previous", request.Message); Assert.Equal("动态标题", request.Title); Assert.False(request.RestoreFocus);
            Assert.Equal(new[] { "search", "home" }, request.Buttons.Select(b => b.Value)); Assert.Equal("home", request.DefaultButton); return "search";
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("search", result.Variables["answer"]); Assert.Equal(true, result.Variables["confirmed"]);
    }
    [Theory] [InlineData("operation", "$= \"invalid\"")] [InlineData("icon", "$= \"invalid\"")] [InlineData("buttons", "$= \"invalid\"")] [InlineData("customButtons", "$= \"[broken\"")]
    public void Bad_dynamic_values_report_the_step_and_field_before_host_admission(string key, string value)
    {
        var body = Program(key == "customButtons" ? "custom" : "default"); body.Steps[0].Inputs[key].Value = value;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ShowMessageBox = (_, _) => throw new Exception("must not run") });
        Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(Assert.Single(result.Events).ExpressionError);
        Assert.Equal(key, error.Field); Assert.Equal(body.Steps[0].Id, error.StepId); Assert.Equal("previous", result.Variables["answer"]);
    }
    [Fact]
    public void Stop_after_answer_does_not_commit_outputs_or_continue()
    {
        bool stopped = false;
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => throw new Exception(), IsCancelled = () => stopped, ShowMessageBox = (_, cancel) => { stopped = true; Assert.True(cancel()); return "OK"; } });
        Assert.True(result.Cancelled); Assert.Equal("previous", result.Variables["answer"]); Assert.Equal(true, result.Variables["confirmed"]);
    }
    [Theory] [InlineData(null)] [InlineData("invalid")] [InlineData("")]
    public void Missing_host_or_invalid_standard_receipt_fails_without_committing(string? receipt)
    {
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { }, ShowMessageBox = receipt == null ? null : (_, _) => receipt });
        Assert.False(result.Completed); Assert.Equal("previous", result.Variables["answer"]);
    }
    [Fact]
    public void Explicit_empty_title_icon_and_default_are_allowed_but_missing_required_bindings_are_not()
    {
        var body = Program("custom"); foreach (string key in new[] { "title", "customIcon", "defaultButton" }) body.Steps[0].Inputs[key].Value = "";
        ActionProgramValidator.Validate(body);
        foreach (string key in new[] { "title", "customIcon", "defaultButton" })
        {
            var binding = body.Steps[0].Inputs[key]; body.Steps[0].Inputs.Remove(key);
            Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(body)); body.Steps[0].Inputs[key] = binding;
        }
    }
    [Fact]
    public void Empty_title_uses_the_running_action_name_after_definition_serialization()
    {
        var body = Program(); body.Steps[0].Inputs["title"].Value = "";
        var action = new ActionDefinition { Name = "Search action", Content = body };
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, ShowMessageBox = (request, _) => { Assert.Equal(action.Name, request.Title); return "OK"; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("OK", result.Variables["answer"]);
    }
    [Fact]
    public void Buttons_parse_icons_shortcuts_tooltips_and_values_without_menu_semantics()
    {
        var buttons = ActionMessageBox.ParseButtons("Search\n[fa:Solid_Check:#4caf50]Yes(_Y)(Search now)|query|extra\n[text:&#x2714;:#008000]Close|\n----");
        Assert.Equal(new("Search", "Search"), buttons[0]);
        Assert.Equal(new("Yes", "query|extra", "fa:Solid_Check:#4caf50", "Search now", 'Y'), buttons[1]);
        Assert.Equal("", buttons[2].Value); Assert.Equal("----", buttons[3].Value);
    }
    [Theory] [InlineData("")] [InlineData("[bad")] [InlineData("|value")] [InlineData("(_X)|value")]
    public void Invalid_or_empty_button_definitions_are_errors(string text) => Assert.Throws<InvalidDataException>(() => ActionMessageBox.ParseButtons(text));
    [Fact]
    public void Local_presentation_limits_are_explicit_errors()
    {
        Assert.Throws<InvalidDataException>(() => ActionMessageBox.ParseButtons(string.Join('\n', Enumerable.Repeat("Button", 65))));
        Assert.Throws<InvalidDataException>(() => ActionMessageBox.Message(new string('x', 262145)));
    }
}
