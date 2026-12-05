using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionClipboardTests
{
    internal static byte[] Html(string fragment = "<b>中文🙂</b>", string url = "https://example.com/page")
    {
        const string before = "<html><body><!--StartFragment-->";
        const string after = "<!--EndFragment--></body></html>";
        string Header(int start, int end, int a, int b) => FormattableString.Invariant($"Version:1.0\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{a:D10}\r\nEndFragment:{b:D10}\r\nSourceURL:{url}\r\n");
        int start = Encoding.UTF8.GetByteCount(Header(0, 0, 0, 0)), a = start + Encoding.UTF8.GetByteCount(before), b = a + Encoding.UTF8.GetByteCount(fragment);
        return Encoding.UTF8.GetBytes(Header(start, b + Encoding.UTF8.GetByteCount(after), a, b) + before + fragment + after + '\0');
    }
    private static ActionProgramStep Step(string format = "UnicodeText")
    {
        var step = ActionModules.Create(ActionClipboardText.Key); step.Inputs["format"].Value = format; step.Inputs["waitMs"].Value = "0";
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "text", ["url"] = "url", ["elapsedMs"] = "age" }; return step;
    }
    private static ActionProgram Program(ActionProgramStep step) => new() { Variables = [new() { Name = "text", DefaultValue = "preserved" }, new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" },
        new() { Name = "url", DefaultValue = "old url" }, new() { Name = "age", Type = ActionValueType.Integer, DefaultValue = "123" }, new() { Name = "fragment", DefaultValue = "old fragment" }, new() { Name = "doc" }], Steps = [step] };
    private static ActionFlowHost Host(Func<ActionClipboardRequest, Func<bool>, ActionClipboardBuffer?> read) => new()
    { OpenUrl = _ => Assert.Fail("pure clipboard test"), ReadSelectedText = (_, _) => throw new InvalidOperationException("must not send copy keys"), ReadClipboard = read };
    private static ActionModuleResult Read(string format, byte[] data, string encoding = "utf-8", byte[]? html = null, int codePage = 1252)
    {
        var step = Step(format); step.Inputs["customFormat"].Value = "Example.Text"; step.Inputs["encoding"].Value = encoding;
        return ActionClipboardText.Execute(key => ActionParameters.Resolve(step.Inputs[key], ActionClipboardText.Module.Inputs.Single(p => p.Key == key).Type, new Dictionary<string, object>()),
            (_, _) => new(data, 25, codePage, html), () => false, _ => throw new InvalidOperationException("zero retry time"));
    }

    [Fact]
    public void Contract_matches_the_catalog_ports_defaults_and_all_format_encoding_choices()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerClipboardModuleContracts.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerClipboardModuleContracts.json")));
        var expected = document.RootElement.GetProperty("modules")[0]; var module = ActionModules.Get(ActionClipboardText.Key);
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            Assert.Equal(expected.GetProperty(name).EnumerateArray().Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var declared = expected.GetProperty(name).EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(declared.GetProperty("type").GetString() == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(declared.GetProperty("type").GetString()!), port.Type);
                if (name == "inputs") Assert.Equal(declared.GetProperty("defaultValue").GetString(), ActionModules.Create(module.Key).Inputs[port.Key].Value);
                foreach (string format in ActionClipboardText.Formats)
                {
                    var step = Step(format); bool active = !declared.TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(p => p.GetString() == format);
                    Assert.Equal(active, name == "inputs" ? ActionModules.UsesInput(step, port.Key) : ActionModules.UsesOutput(step, port.Key));
                }
            }
        }
        foreach (string key in new[] { "format", "encoding" })
            Assert.Equal(expected.GetProperty("selections").GetProperty(key).GetProperty("items").EnumerateArray().Select(p => p.GetProperty("value").GetString()), ActionModules.Choices(module.Key, key).Select(p => p.Key));
    }

    [Fact]
    public void Unicode_read_is_not_selection_copy_and_writes_typed_outputs_with_optional_source_metadata()
    {
        var step = Step(); var result = ActionFlowRunner.Run(Program(step), Host((request, _) =>
        {
            Assert.Equal("UnicodeText", request.Format); Assert.Equal("", request.CustomFormat);
            return new(Encoding.Unicode.GetBytes("text 中🙂\0allocation padding"), 42, 1252, Html());
        }));
        Assert.True(result.Completed); Assert.Equal("text 中🙂", result.Variables["text"]); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(42L, result.Variables["age"]);
        Assert.Equal("https://example.com/page", result.Variables["url"]); Assert.Equal("old fragment", result.Variables["fragment"]);
    }

    [Fact]
    public void Html_offsets_are_utf8_bytes_and_outputs_preserve_raw_document_fragment_and_source_url()
    {
        var data = Html(); var result = Read("Html", data); Assert.True(result.Success, result.Error);
        Assert.Equal("<b>中文🙂</b>", result.Outputs["cleanHtml"]); Assert.Equal("https://example.com/page", result.Outputs["url"]);
        Assert.Equal("<html><body><!--StartFragment--><b>中文🙂</b><!--EndFragment--></body></html>", result.Outputs["htmlDoc"]);
        Assert.StartsWith("Version:1.0", (string)result.Outputs["output"]); Assert.DoesNotContain('\0', (string)result.Outputs["output"]);
    }

    [Fact]
    public void Headerless_html_and_marker_spacing_have_a_document_and_fragment_fallback()
    {
        const string text = "<html><!--StartFragment -->x<b>y</b><!--EndFragment --></html>";
        var result = Read("Html", Encoding.UTF8.GetBytes(text)); Assert.True(result.Success); Assert.Equal("x<b>y</b>", result.Outputs["cleanHtml"]); Assert.Equal(text, result.Outputs["htmlDoc"]); Assert.Equal("", result.Outputs["url"]);
        result = Read("Html", Encoding.UTF8.GetBytes("<b>plain</b>")); Assert.Equal("<b>plain</b>", result.Outputs["cleanHtml"]);
    }

    [Fact]
    public void Html_accepts_missing_context_and_case_variants_but_rejects_fragments_outside_the_context()
    {
        string Header(int a, int b) => FormattableString.Invariant($"Version:1.0\nStartHTML:-1\nEndHTML:-1\nStartFragment:{a:D10}\nEndFragment:{b:D10}\n");
        int start = Encoding.UTF8.GetByteCount(Header(0, 0)); var result = Read("Html", Encoding.UTF8.GetBytes(Header(start, start + 6) + "中文\0"));
        Assert.True(result.Success); Assert.Equal("中文", result.Outputs["cleanHtml"]); Assert.Equal("", result.Outputs["htmlDoc"]);
        string data = Encoding.UTF8.GetString(Html());
        result = Read("Html", Encoding.UTF8.GetBytes(data.Replace("StartHTML", "starthtml", StringComparison.Ordinal))); Assert.True(result.Success); Assert.Equal("<b>中文🙂</b>", result.Outputs["cleanHtml"]);
        int position = data.IndexOf("StartFragment:", StringComparison.Ordinal); data = data[..(position + 14)] + "0000000000" + data[(position + 24)..];
        Assert.False(Read("Html", Encoding.UTF8.GetBytes(data)).Success);
    }

    [Theory]
    [InlineData("EndHTML:9999999999")]
    [InlineData("EndHTML:0000000001")]
    [InlineData("EndHTML:not-number")]
    public void Invalid_html_offsets_fail_without_partial_outputs(string replacement)
    {
        string text = Encoding.UTF8.GetString(Html()); int start = text.IndexOf("EndHTML:", StringComparison.Ordinal), end = text.IndexOf('\r', start);
        text = text[..start] + replacement + text[end..]; var result = Read("Html", Encoding.UTF8.GetBytes(text));
        Assert.False(result.Success); Assert.Single(result.Outputs); Assert.Equal(false, result.Outputs["isSuccess"]);
    }

    [Theory]
    [InlineData("utf-8", "中文")]
    [InlineData("utf-16", "中文🙂")]
    [InlineData("utf-16BE", "中文🙂")]
    [InlineData("utf-32", "中文🙂")]
    [InlineData("us-ascii", "ASCII")]
    public void Custom_encodings_stop_on_aligned_terminators_without_dropping_non_ascii_text(string name, string text)
    {
        var encoding = Encoding.GetEncoding(name); var data = encoding.GetBytes(text + '\0' + "padding"); var result = Read("Custom", data, name);
        Assert.True(result.Success, result.Error); Assert.Equal(text, result.Outputs["output"]);
    }

    [Fact]
    public void System_code_page_and_explicit_legacy_utf7_are_local_to_the_requested_custom_format()
    {
        Assert.Equal("café", Read("Custom", [99, 97, 102, 233, 0], "default").Outputs["output"]);
        Assert.Equal("中文", Read("Custom", Encoding.GetEncoding(936).GetBytes("中文\0"), "default", codePage: 936).Outputs["output"]);
        Assert.Equal("x£y", Read("Custom", Encoding.ASCII.GetBytes("x+AKM-y\0"), "utf-7").Outputs["output"]);
        Assert.Throws<NotSupportedException>(() => Encoding.GetEncoding("utf-7"));
        Assert.Equal("café", Read("Rtf", [99, 97, 102, 233, 0]).Outputs["output"]);
        Assert.Equal("a,b", Read("CommaSeparatedValue", Encoding.ASCII.GetBytes("a,b\0")).Outputs["output"]);
    }

    [Fact]
    public void Invalid_encoded_bytes_fail_but_present_empty_text_is_successful()
    {
        Assert.False(Read("Custom", [255, 255, 0]).Success); Assert.False(Read("UnicodeText", [65]).Success);
        Assert.Equal("", Read("UnicodeText", [0, 0]).Outputs["output"]); Assert.True(Read("Custom", []).Success);
        Assert.Equal("hello", Read("UnicodeText", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hello\0")).ToArray()).Outputs["output"]);
    }

    [Fact]
    public void Retries_missing_formats_and_read_errors_every_ten_milliseconds_with_a_final_partial_wait()
    {
        long now = 0; int reads = 0; var delays = new List<int>(); var step = Step(); step.Inputs["waitMs"].Value = "25";
        var result = ActionClipboardText.Execute(key => ActionParameters.Resolve(step.Inputs[key], ActionModules.Get(step.Module).Inputs.Single(p => p.Key == key).Type, new Dictionary<string, object>()),
            (_, _) => { reads++; if (reads == 1) throw new IOException("clipboard busy"); return null; }, () => false, ms => { delays.Add(ms); now += ms; return true; }, () => now);
        Assert.False(result.Success); Assert.Equal(4, reads); Assert.Equal(new[] { 10, 10, 5 }, delays);
        now = 0; reads = 0;
        result = ActionClipboardText.Execute(key => key switch { "format" => "UnicodeText", "waitMs" => 30L, _ => throw new InvalidOperationException(key) },
            (_, _) => ++reads == 2 ? new(Encoding.Unicode.GetBytes("ready")) : null, () => false, ms => { now += ms; return true; }, () => now);
        Assert.True(result.Success); Assert.Equal(10, now); Assert.Equal("ready", result.Outputs["output"]);
    }

    [Fact]
    public void Failure_preserves_previous_values_and_resolves_stop_policy_before_success_writeback()
    {
        var step = Step(); step.Inputs["stopIfFail"] = new() { Variable = "ok" }; var result = ActionFlowRunner.Run(Program(step), Host((_, _) => null));
        Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("preserved", result.Variables["text"]); Assert.Equal(123L, result.Variables["age"]); Assert.Equal("old url", result.Variables["url"]);
        step.Inputs["stopIfFail"] = new() { Value = "false" }; result = ActionFlowRunner.Run(Program(step), Host((_, _) => null)); Assert.True(result.Completed); Assert.False(Assert.Single(result.Events).Success);
        var absent = new ActionFlowHost { OpenUrl = _ => { } }; result = ActionFlowRunner.Run(Program(step), absent); Assert.Contains(Clockwork.I18n.Strings.Get("Flow_ClipboardUnavailable"), Assert.Single(result.Events).Error!);
    }

    [Fact]
    public void Only_active_bindings_evaluate_and_input_expression_errors_are_not_operation_failures()
    {
        var step = Step(); step.Inputs["customFormat"].Value = "$= missing"; step.Inputs["encoding"].Value = "$= unknown";
        var result = ActionFlowRunner.Run(Program(step), Host((_, _) => new(Encoding.Unicode.GetBytes("ok")))); Assert.True(result.Completed);
        step.Inputs["format"].Value = "Custom"; Assert.Equal("customFormat", Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(Program(step))).Field);
        step.Inputs["customFormat"].Value = "Example"; step.Inputs["encoding"].Value = "$= ((string)null).ToString()"; step.Inputs["stopIfFail"].Value = "false";
        result = ActionFlowRunner.Run(Program(step), Host((_, _) => throw new InvalidOperationException("must not read"))); Assert.False(result.Completed); Assert.Equal("encoding", Assert.Single(result.Events).ExpressionError!.Field);
        step.Inputs["encoding"].Value = "utf-8"; step.Inputs["waitMs"].Value = "$= -1L";
        result = ActionFlowRunner.Run(Program(step), Host((_, _) => null)); Assert.False(result.Completed); Assert.Equal("waitMs", Assert.Single(result.Events).ExpressionError!.Field);
    }

    [Fact]
    public void Retry_duration_retains_the_declared_Int64_range_without_an_artificial_Int32_timer_limit()
    {
        var step = Step(); step.Inputs["waitMs"].Value = "$= long.MaxValue";
        var result = ActionFlowRunner.Run(Program(step), Host((_, _) => new(Encoding.Unicode.GetBytes("ready"))));
        Assert.True(result.Completed); Assert.Equal("ready", result.Variables["text"]);
    }

    [Fact]
    public void Bad_formats_names_and_encodings_report_failure_without_inventing_a_fallback()
    {
        Assert.False(Read("Unknown", []).Success); Assert.False(Read("Custom", [65], "unknown-encoding").Success);
        var step = Step("Custom"); step.Inputs["customFormat"].Value = ""; var result = ActionFlowRunner.Run(Program(step), Host((_, _) => throw new InvalidOperationException("empty name"))); Assert.False(result.Completed);
        step.Inputs["customFormat"].Value = "a\0b"; result = ActionFlowRunner.Run(Program(step), Host((_, _) => null)); Assert.False(result.Completed);
    }

    [Fact]
    public void Cancellation_after_read_or_during_retry_leaves_outputs_unwritten()
    {
        bool cancelled = false; var step = Step(); var host = new ActionFlowHost { OpenUrl = _ => { }, IsCancelled = () => cancelled,
            ReadClipboard = (_, _) => { cancelled = true; return new(Encoding.Unicode.GetBytes("never committed")); } };
        var result = ActionFlowRunner.Run(Program(step), host); Assert.True(result.Cancelled); Assert.Equal("preserved", result.Variables["text"]); Assert.Equal(true, result.Variables["ok"]);
        cancelled = false; int reads = 0;
        Assert.Throws<OperationCanceledException>(() => ActionClipboardText.Execute(key => key == "format" ? "UnicodeText" : 100L,
            (_, _) => { reads++; return null; }, () => cancelled, _ => { cancelled = true; return false; })); Assert.Equal(1, reads);
    }

    [Fact]
    public void Runtime_child_actions_inherit_the_clipboard_reader_and_use_the_current_invocation_cancel()
    {
        var get = Step(); var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Variable = "text"; var childProgram = Program(get); childProgram.Steps.Add(stop);
        var child = new ActionDefinition { Name = "clipboard child", Content = childProgram }; var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Outputs["output"] = "result";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "result", Type = ActionValueType.Any }], Steps = [call] } };
        var library = new ActionLibraryDocument { Actions = [parent, child] }; int reads = 0;
        var result = new ActionRuntime().Run(parent, Host((_, cancel) => { Assert.False(cancel()); reads++; return new(Encoding.Unicode.GetBytes("nested")); }), library);
        Assert.True(result.Completed); Assert.Equal(1, reads); Assert.Equal("nested", result.Variables["result"]);
    }

    [Fact]
    public void Clipboard_json_if_and_open_url_form_a_data_flow_without_real_clipboard_access()
    {
        var get = Step(); var parse = ActionModules.Create(ActionJsonExtract.Key); parse.Inputs["data"].Variable = "text"; parse.Inputs["p0"].Value = "url"; parse.Outputs["v0"] = "url";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok"; var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Variable = "url"; branch.Then = [parse, url];
        var program = Program(get); program.Steps.Add(branch); var action = new ActionDefinition { Name = "clipboard flow", Content = program }; var opened = new List<string>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = opened.Add, ReadClipboard = (_, _) => new(Encoding.Unicode.GetBytes("{\"url\":\"https://example.com/clipboard\"}")) });
        Assert.True(result.Completed); Assert.Equal("https://example.com/clipboard", Assert.Single(opened)); Assert.Equal(-1L, result.Variables["age"]);
    }
}
