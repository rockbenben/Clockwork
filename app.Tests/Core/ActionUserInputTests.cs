using System.Globalization;
using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionUserInputTests
{
    internal static ActionProgram Program(string type = "text", bool stop = false)
    {
        var step = ActionModules.Create(ActionUserInput.Key); step.Inputs["type"].Value = type; step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["textValue"] = "text", ["numberValue"] = "number", ["datetimeValue"] = "date", ["isEmpty"] = "empty" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "text", DefaultValue = "previous" },
            new() { Name = "number", Type = ActionValueType.Number, DefaultValue = "42" },
            new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = "2024-01-02T03:04:05" },
            new() { Name = "empty", Type = ActionValueType.Boolean }], Steps = [step] };
    }
    internal static ActionUserInputRequest Request(string type = "text", string culture = "en-US")
        => new(type, "Prompt", "", "", "", "", false, "CenterScreen", true, false, false, "", 14, "NO_CONTROL", "", false, "Title", CultureInfo.GetCultureInfo(culture));
    [Fact]
    public void All_ports_defaults_required_flags_modes_and_choices_match_the_target_snapshot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerUserInputContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerUserInputContract.json")));
        var root = fixture.RootElement; var module = ActionModules.Get(ActionUserInput.Key);
        foreach (string direction in new[] { "inputs", "outputs" })
        {
            var targets = root.GetProperty(direction).EnumerateArray().ToArray(); var ports = direction == "inputs" ? module.Inputs : module.Outputs;
            Assert.Equal(targets.Select(v => v.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var target = targets.Single(v => v.GetProperty("key").GetString() == port.Key);
                Assert.Equal(target.GetProperty("type").GetString() switch { "Boolean" => ActionValueType.Boolean, "Number" => ActionValueType.Number, "DateTime" => ActionValueType.DateTime, _ => ActionValueType.Text }, port.Type);
                if (direction == "inputs") { Assert.Equal(target.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.Equal(target.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required); }
                foreach (string type in ActionUserInput.Types)
                {
                    var step = Program(type).Steps[0];
                    bool active = !target.TryGetProperty("validForList", out var modes) || modes.EnumerateArray().Any(v => v.GetString() == type);
                    Assert.Equal(active, direction == "inputs" ? ActionModules.UsesInput(step, port.Key) : ActionModules.UsesOutput(step, port.Key));
                }
            }
        }
        foreach (var selection in root.GetProperty("selections").EnumerateObject())
            Assert.Equal(selection.Value.GetProperty("items").EnumerateArray().Select(v => v.GetProperty("value").GetString()), ActionUserInput.Choices(selection.Name).Select(v => v.Key));
    }
    [Theory] [InlineData("text", "hello")] [InlineData("text", "first\nsecond")] [InlineData("multiline", "first\nsecond")] [InlineData("number", "12.5")] [InlineData("date_time", "2026-11-12T09:10:11")]
    public void Accepted_input_commits_all_active_outputs_and_retains_inactive_typed_values(string type, string input)
    {
        var result = ActionFlowRunner.Run(Program(type), new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => { Assert.Equal(type, request.Type); return new(true, input); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(input, result.Variables["text"]); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(false, result.Variables["empty"]);
        Assert.Equal(type == "number" ? 12.5d : 42d, result.Variables["number"]);
        Assert.Equal(type == "date_time" ? new DateTime(2026,11,12,9,10,11) : new DateTime(2024,1,2,3,4,5), result.Variables["date"]);
    }
    [Theory] [InlineData("text")] [InlineData("multiline")] [InlineData("number")] [InlineData("date_time")]
    public void Confirming_optional_empty_is_success_and_differs_from_cancellation(string type)
    {
        var request = Request(type);
        foreach (bool accepted in new[] { true, false })
        {
            var values = ActionUserInput.Outputs(request, new(accepted));
            Assert.Equal(accepted, values["isSuccess"]); Assert.Equal(true, values["isEmpty"]); Assert.Equal("", values["textValue"]);
            if (type == "number") Assert.Equal(0d, values["numberValue"]);
            if (type == "date_time") Assert.Equal(DateTime.MinValue, values["datetimeValue"]);
        }
    }
    [Fact]
    public void Cancelled_reply_clears_active_outputs_even_when_the_host_supplies_stale_text()
    {
        var result = ActionFlowRunner.Run(Program("number"), new() { OpenUrl = _ => { }, ReadUserInput = (_, _) => new(false, "must not leak") });
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("", result.Variables["text"]); Assert.Equal(0d, result.Variables["number"]); Assert.Equal(true, result.Variables["empty"]);
        Assert.Equal(new DateTime(2024,1,2,3,4,5), result.Variables["date"]);
    }
    [Fact]
    public void Cancel_with_stop_enabled_stops_the_action_without_an_error_notice()
    {
        var body = Program(stop: true); var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com"; body.Steps.Add(open);
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => throw new Exception("must not continue"), ReadUserInput = (_, _) => new(false) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.True(result.Stopped); Assert.True(result.ForceStopped); Assert.False(result.Cancelled); Assert.False(result.ShouldReportFailure);
        Assert.Equal(false, result.Variables["ok"]); Assert.Single(result.Events);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_policy_cannot_be_bypassed_by_an_ignoring_group_or_subprogram(bool subprogram)
    {
        var inner = Program(stop: true); var outer = new ActionProgram();
        if (subprogram)
        {
            var definition = new ActionSubprogram { Name = "Input", Variables = inner.Variables, Steps = inner.Steps }; outer.Subprograms.Add(definition);
            var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = definition.Id; outer.Steps.Add(call);
        }
        else
        {
            outer.Variables = inner.Variables; var group = ActionModules.Create(ActionStepGroup.Key); group.Inputs["skipErr"].Value = "true"; group.Then = inner.Steps; outer.Steps.Add(group);
        }
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com"; outer.Steps.Add(open);
        var result = ActionFlowRunner.Run(outer, new() { OpenUrl = _ => throw new Exception("must not continue"), ReadUserInput = (_, _) => new(false) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.True(result.ForceStopped); Assert.False(result.ShouldReportFailure);
    }
    [Theory] [InlineData(true, "query")] [InlineData(false, "")]
    public void Input_status_and_text_feed_a_following_If_without_reopening_the_prompt(bool accepted, string input)
    {
        var body = Program(); var condition = ActionModules.Create("sys:if"); condition.Inputs["condition"].Variable = "ok";
        var yes = ActionModules.Create("sys:openUrl"); yes.Inputs["url"].Value = "$= \"https://example.com/?q=\" + Uri.EscapeDataString({text})";
        var no = ActionModules.Create("sys:openUrl"); no.Inputs["url"].Value = "https://example.com/"; condition.Then.Add(yes); condition.Else.Add(no); body.Steps.Add(condition);
        var opened = new List<string>(); int calls = 0;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = opened.Add, ReadUserInput = (_, _) => { calls++; return new(accepted, input); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, calls); Assert.Equal(new[] { accepted ? "https://example.com/?q=query" : "https://example.com/" }, opened);
    }
    [Fact]
    public void Date_type_never_evaluates_inactive_font_pattern_tools_or_IME_settings()
    {
        var body = Program("date_time");
        foreach (string key in new[] { "texttools", "extraSettings", "pattern", "fontfamily", "fontsize", "imeState", "submitWithReturn" }) body.Steps[0].Inputs[key].Value = "$= int.Parse(\"unused\")";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => { Assert.Equal("", request.Pattern); Assert.Equal("", request.TextTools); Assert.Equal(14d, request.FontSize); return new(true, "2026-11-12"); } });
        Assert.True(result.Completed, result.Failure?.Error);
    }
    [Theory] [InlineData("type", "$= \"bad\"")] [InlineData("winLocation", "$= \"LastPosition\"")] [InlineData("imeState", "$= \"bad\"")] [InlineData("fontsize", "$= double.NaN")] [InlineData("fontfamily", "$= \"https://example.com/font\"")] [InlineData("pattern", "$= \"[\"")] [InlineData("texttools", "$= \"SelectProcessPath\"")] [InlineData("extraSettings", "$= \"texttool:test|operation=sp&spname=\"")]
    public void Invalid_or_unavailable_dynamic_settings_have_step_and_field_diagnostics(string key, string value)
    {
        var body = Program(); body.Steps[0].Inputs[key].Value = value;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ReadUserInput = (_, _) => throw new Exception("must not run") });
        Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(Assert.Single(result.Events).ExpressionError);
        Assert.Equal(key, error.Field); Assert.Equal(body.Steps[0].Id, error.StepId); Assert.Equal("previous", result.Variables["text"]);
    }
    [Fact]
    public void Dynamic_fields_and_action_name_are_resolved_before_showing_the_dialog()
    {
        var body = Program(); var step = body.Steps[0]; step.Inputs["type"].Value = "$= \"multiline\""; step.Inputs["prompt"].Value = "$= \"Question\"";
        step.Inputs["defaultValue"].Variable = "text"; step.Inputs["submitWithReturn"].Value = "$= true"; step.Inputs["fontsize"].Value = "$= 18d"; step.Inputs["restoreFocus"].Value = "$= false";
        var result = new ActionRuntime().Run(new() { Name = "Input action", Content = body }, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => {
            Assert.Equal("multiline", request.Type); Assert.Equal("Input action", request.Title); Assert.Equal("Question", request.Prompt); Assert.Equal("previous", request.DefaultValue);
            Assert.True(request.SubmitWithReturn); Assert.Equal(18d, request.FontSize); Assert.False(request.RestoreFocus); return new(true, "answer");
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("answer", result.Variables["text"]);
    }
    [Fact]
    public void Stop_after_the_host_returns_does_not_commit_any_input_outputs()
    {
        bool cancelled = false;
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { }, IsCancelled = () => cancelled, ReadUserInput = (_, _) => { cancelled = true; return new(true, "new"); } });
        Assert.True(result.Cancelled); Assert.Equal("previous", result.Variables["text"]); Assert.Equal(42d, result.Variables["number"]);
    }
    [Fact]
    public void Captured_regional_number_parsing_is_used_for_the_output()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var result = ActionFlowRunner.Run(Program("number"), new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => { Assert.Equal("fr-FR", request.Culture.Name); return new(true, "1234,5"); } });
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1234.5d, result.Variables["number"]);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
    [Theory] [InlineData("text", "", true, "")] [InlineData("text", "  ", true, "")] [InlineData("number", "NaN", false, "")] [InlineData("number", "1e309", false, "")] [InlineData("date_time", "not a date", false, "")] [InlineData("text", "abc", false, "^[0-9]+$")]
    public void Invalid_accepted_receipts_are_not_committed(string type, string value, bool required, string pattern)
    {
        var body = Program(type); body.Steps[0].Inputs["isRequired"].Value = required.ToString(); body.Steps[0].Inputs["pattern"].Value = pattern;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ReadUserInput = (_, _) => new(true, value) });
        Assert.False(result.Completed); Assert.Equal("previous", result.Variables["text"]); Assert.Equal(42d, result.Variables["number"]);
    }
    [Fact]
    public void Typed_number_and_date_defaults_keep_their_values_across_regional_presentation()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            foreach (bool expression in new[] { false, true })
            {
                var body = Program("number"); body.Variables.Single(v => v.Name == "number").DefaultValue = "12.5";
                body.Steps[0].Inputs["defaultValue"] = expression ? new() { Value = "$= 12.5d" } : new() { Variable = "number" };
                var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => { Assert.Equal("12,5", request.DefaultValue); return new(true, request.DefaultValue); } });
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(12.5d, result.Variables["number"]);
                body = Program("date_time"); body.Steps[0].Inputs["defaultValue"] = expression ? new() { Value = "$= new DateTime(2024, 1, 2, 3, 4, 5)" } : new() { Variable = "date" };
                result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => { Assert.StartsWith("2024-01-02T03:04:05", request.DefaultValue); return new(true, request.DefaultValue); } });
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new DateTime(2024,1,2,3,4,5), result.Variables["date"]);
            }
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
    [Fact]
    public void Missing_host_is_an_execution_failure_with_unchanged_outputs()
    {
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { } });
        Assert.False(result.Completed); Assert.Equal("previous", result.Variables["text"]);
    }
    [Fact]
    public void ISO_roundtrip_dates_preserve_kind_and_optional_empty_bypasses_the_pattern()
    {
        var request = Request("date_time", "ar-SA"); var date = new DateTime(2026,11,12,9,10,11,DateTimeKind.Utc);
        Assert.Equal(date, ActionUserInput.Outputs(request, new(true, date.ToString("O", CultureInfo.InvariantCulture)))["datetimeValue"]);
        Assert.Null(ActionUserInput.Validate(Request() with { Pattern = "^x+$" }, ""));
    }
}
