using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionSelectedTextTests
{
    internal static ActionProgram Program(string format = "UnicodeText", bool stop = false)
    {
        var step = ActionModules.Create(ActionSelectedText.Key); step.Inputs["format"].Value = format; step.Inputs["stopIfFail"].Value = stop.ToString();
        step.Outputs = new() { ["output"] = "text", ["cleanHtml"] = "html", ["outputEncoded"] = "encoded", ["url"] = "url", ["isSuccess"] = "ok" };
        return new() { Variables = [new() { Name = "text", DefaultValue = "old" }, new() { Name = "html", DefaultValue = "old html" },
            new() { Name = "encoded" }, new() { Name = "url", DefaultValue = "old url" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
    }
    [Fact]
    public void Catalog_matches_the_target_six_inputs_five_outputs_and_formats_without_obsolete_repeat()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerSelectedTextContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerSelectedTextContract.json")));
        var root = fixture.RootElement; var module = ActionModules.Get(ActionSelectedText.Key);
        Assert.Equal(root.GetProperty("inputs").EnumerateArray().Where(p => p.GetProperty("key").GetString() != "repeat").Select(p => p.GetProperty("key").GetString()), module.Inputs.Select(p => p.Key));
        foreach (var port in module.Inputs)
        {
            var target = root.GetProperty("inputs").EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
            Assert.Equal(target.GetProperty("defaultValue").GetString(), port.DefaultValue);
            Assert.Equal(target.GetProperty("type").GetString() switch { "Boolean" => ActionValueType.Boolean, "Integer" => ActionValueType.Integer, _ => ActionValueType.Text }, port.Type);
        }
        Assert.Equal(root.GetProperty("outputs").EnumerateArray().Select(p => p.GetProperty("key").GetString()), module.Outputs.Select(p => p.Key));
        Assert.Equal(root.GetProperty("selections").GetProperty("format").GetProperty("items").EnumerateArray().Select(p => p.GetProperty("value").GetString()), ActionSelectedText.Formats);
        Assert.DoesNotContain(module.Inputs, p => p.Key == "repeat"); Assert.True(module.Inputs[0].Required);
    }
    [Theory] [InlineData("UnicodeText")] [InlineData("Rtf")] [InlineData("Html")] [InlineData("CommaSeparatedValue")]
    public void Host_request_and_all_applicable_outputs_follow_the_selected_format(string format)
    {
        var result = ActionFlowRunner.Run(Program(format), new() { OpenUrl = _ => { }, ReadSelectedText = (request, cancelled) => {
            Assert.Equal(new(250, format, false), request); Assert.False(cancelled()); return new(true, " a&中 ", CleanHtml: "<b>a</b>", SourceUrl: "https://source.test/");
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(" a&中 ", result.Variables["text"]); Assert.Equal(true, result.Variables["ok"]);
        Assert.Equal(Uri.EscapeDataString(" a&中 "), result.Variables["encoded"]); Assert.Equal("https://source.test/", result.Variables["url"]);
        Assert.Equal(format == "Html" ? "<b>a</b>" : "old html", result.Variables["html"]);
    }
    [Fact]
    public void Trimming_applies_to_text_and_fragment_and_encoding_uses_the_trimmed_text()
    {
        var program = Program("Html"); program.Steps[0].Inputs["trim"].Value = "true";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, " \n中 & \r\n", CleanHtml: " <b>中</b> ") });
        Assert.True(result.Completed); Assert.Equal("中 &", result.Variables["text"]); Assert.Equal("<b>中</b>", result.Variables["html"]); Assert.Equal("%E4%B8%AD%20%26", result.Variables["encoded"]);
    }
    [Fact]
    public void Action_parameter_bypasses_unused_native_options_and_does_not_invent_html_metadata()
    {
        var program = Program("Html"); var step = program.Steps[0]; step.Inputs["useActionParam"].Value = "true";
        step.Inputs["tryNoClipboard"].Value = "$= bool.Parse(\"unused\")"; step.Inputs["waitMs"].Value = "$= long.Parse(\"unused\")";
        var result = new ActionRuntime().Run(new() { Name = "parameter", Content = program }, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) => throw new Exception("must bypass") }, inputParameter: "<b>literal</b>");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("<b>literal</b>", result.Variables["text"]); Assert.Equal("", result.Variables["html"]); Assert.Equal("", result.Variables["url"]);
    }
    [Fact]
    public void Uia_request_does_not_evaluate_clipboard_wait_and_never_falls_back_after_failure()
    {
        var program = Program(); program.Steps[0].Inputs["tryNoClipboard"].Value = "$= true"; program.Steps[0].Inputs["waitMs"].Value = "$= long.Parse(\"unused\")";
        int calls = 0;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ReadSelectedText = (request, _) => {
            calls++; Assert.True(request.WithoutClipboard); Assert.Equal(0, request.WaitMs); return new(false, "stale", "UIA unavailable");
        } });
        Assert.True(result.Completed); Assert.Equal(1, calls); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("", result.Variables["text"]); Assert.Equal("", result.Variables["url"]);
    }
    [Fact]
    public void Html_metadata_decoder_keeps_raw_cf_html_and_extracts_fragment_and_source()
    {
        string html = "Version:1.0\r\nSourceURL:https://source.test/\r\n<html><!--StartFragment--><b>中</b><!--EndFragment--></html>";
        var result = ActionSelectionReader.Decode("Html", new(Encoding.UTF8.GetBytes(html + '\0')));
        Assert.True(result.Success); Assert.Equal(html, result.Text); Assert.Equal("<b>中</b>", result.CleanHtml); Assert.Equal("https://source.test/", result.SourceUrl);
    }
    [Fact]
    public void Plain_text_reads_source_url_from_optional_html_and_ignores_malformed_optional_metadata()
    {
        var text = Encoding.Unicode.GetBytes("selected\0");
        var result = ActionSelectionReader.Decode("UnicodeText", new(text, Html: Encoding.UTF8.GetBytes("SourceURL:https://source.test/\r\n<html>x</html>")));
        Assert.True(result.Success); Assert.Equal("https://source.test/", result.SourceUrl); Assert.Equal("", result.CleanHtml);
        result = ActionSelectionReader.Decode("UnicodeText", new(text, Html: [255])); Assert.True(result.Success); Assert.Equal("selected", result.Text); Assert.Equal("", result.SourceUrl);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Failure_policy_is_resolved_before_outputs_overwrite_its_variable_and_clears_stale_applicable_values(bool stop)
    {
        var program = Program("Html"); program.Variables.Add(new() { Name = "policy", Type = ActionValueType.Boolean, DefaultValue = stop.ToString() });
        var step = program.Steps[0]; step.Inputs["stopIfFail"].Variable = "policy"; step.Outputs["isSuccess"] = "policy";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.test/"; program.Steps.Add(open); int opens = 0;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => opens++, ReadSelectedText = (_, _) => new(false, "stale", "fixture", "stale fragment", "stale url") });
        Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? 0 : 1, opens);
        Assert.Equal(false, result.Variables["policy"]); Assert.Equal("", result.Variables["html"]); Assert.Equal("", result.Variables["url"]);
    }
    [Fact]
    public void Cancellation_preserves_existing_outputs_and_reaches_the_host_predicate()
    {
        bool stopped = false;
        var result = ActionFlowRunner.Run(Program("Html"), new() { OpenUrl = _ => { }, IsCancelled = () => stopped, ReadSelectedText = (_, cancelled) => {
            Assert.False(cancelled()); stopped = true; Assert.True(cancelled()); return new(true, "new", CleanHtml: "new");
        } });
        Assert.True(result.Cancelled); Assert.Equal("old", result.Variables["text"]); Assert.Equal("old html", result.Variables["html"]);
    }
    [Fact]
    public void Dynamic_format_is_recomputed_and_non_html_leaves_the_last_fragment_unchanged()
    {
        var program = Program(); program.Variables.Add(new() { Name = "format", DefaultValue = "Html" });
        program.Steps[0].Inputs["format"].Variable = "format";
        var assign = ActionModules.Create("sys:assign"); assign.Inputs["input"].Value = "UnicodeText"; assign.Outputs["output"] = "format";
        var second = ActionModules.Create(ActionSelectedText.Key); second.Inputs["format"].Variable = "format"; second.Outputs = new() { ["cleanHtml"] = "html", ["output"] = "text" };
        program.Steps.AddRange([assign, second]); var formats = new List<string>();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ReadSelectedText = (request, _) => { formats.Add(request.Format); return new(true, request.Format, CleanHtml: "fragment"); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "Html", "UnicodeText" }, formats); Assert.Equal("fragment", result.Variables["html"]); Assert.Equal("UnicodeText", result.Variables["text"]);
    }
    [Theory]
    [InlineData("waitMs", "$= -1L")]
    [InlineData("waitMs", "$= 2147483648L")]
    [InlineData("format", "$= \"unsupported\"")]
    public void Invalid_dynamic_options_report_the_field_before_native_access_and_preserve_outputs(string field, string expression)
    {
        var program = Program(); var step = program.Steps[0]; step.Inputs[field].Value = expression;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) => throw new Exception("must not read") });
        Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(Assert.Single(result.Events).ExpressionError);
        Assert.Equal(step.Id, error.StepId); Assert.Equal(field, error.Field); Assert.Equal(ActionExpressionStage.Conversion, error.Stage);
        Assert.Equal(expression, error.Expression); Assert.Equal("old", result.Variables["text"]); Assert.Equal("old url", result.Variables["url"]);
    }
    [Theory] [InlineData("Rtf", "{\\rtf1 café}")] [InlineData("CommaSeparatedValue", "café,2")]
    public void Native_text_decoder_uses_the_system_code_page_for_rtf_and_csv(string format, string expected)
    {
        var bytes = ActionClipboardText.Decoder("default", 1252).GetBytes(expected + '\0');
        var result = ActionSelectionReader.Decode(format, new(bytes, SystemCodePage: 1252));
        Assert.True(result.Success); Assert.Equal(expected, result.Text); Assert.Empty(result.CleanHtml);
    }
}
