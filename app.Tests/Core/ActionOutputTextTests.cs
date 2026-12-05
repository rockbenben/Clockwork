using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionOutputTextTests
{
    internal sealed class Session(List<string> calls) : IActionTextOutputSession
    {
        internal bool Fail;
        internal sealed class Gate(List<string> calls) : IDisposable { public void Dispose() => calls.Add("gate-exit"); }
        public IDisposable EnterPaste() { calls.Add("gate-enter"); return new Gate(calls); }
        public void Prepare() { calls.Add("prepare"); if (Fail) throw new InvalidOperationException("target changed"); }
        public void CheckTarget() => calls.Add("check");
        public void ClipboardReady() => calls.Add("clipboard-ready");
        public void Paste() => calls.Add("paste");
        public void Text(string scalar) => calls.Add("text:" + scalar);
        public void Return() => calls.Add("return");
        public void Dispose() => calls.Add("dispose");
    }
    internal static ActionProgramStep Step(string method = "paste", string content = "hello")
    {
        var step = ActionModules.Create(ActionOutputText.Key); step.Inputs["method"].Value = method; step.Inputs["content"].Value = content; step.Outputs["isSuccess"] = "ok"; return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = steps.ToList() };
    [Fact]
    public void Module_matches_the_complete_target_catalog_and_mode_conditions()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory); while (root != null && !File.Exists(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerOutputTextContract.json"))) root = root.Parent; Assert.NotNull(root);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerOutputTextContract.json"))); var catalog = json.RootElement;
        Assert.Equal(ActionOutputText.Key, catalog.GetProperty("key").GetString());
        foreach (var (key, ports) in new[] { ("inputs", ActionOutputText.Module.Inputs), ("outputs", ActionOutputText.Module.Outputs) }) {
            var expected = catalog.GetProperty(key).EnumerateArray().ToArray(); Assert.Equal(expected.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            for (int i = 0; i < ports.Length; i++) {
                Assert.Equal(expected[i].TryGetProperty("defaultValue", out var value) ? value.GetString() : "", ports[i].DefaultValue);
                string type = expected[i].GetProperty("type").GetString()!; Assert.Equal(type == "Enum" ? "Text" : type, ports[i].Type.ToString());
                if (key == "inputs") foreach (string mode in new[] { "paste", "input" }) Assert.Equal(!expected[i].TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(v => v.GetString() == mode), ActionOutputText.Uses(mode, ports[i].Key));
            }
        }
        Assert.Equal(catalog.GetProperty("selections").GetProperty("method").GetProperty("items").EnumerateArray().Select(v => v.GetProperty("value").GetString()), ActionOutputText.Choices("method").Select(v => v.Key));
    }
    [Fact]
    public void Paste_orders_the_write_waits_paste_and_return_and_closes_both_leases()
    {
        var calls = new List<string>(); var step = Step(); step.Inputs["appendReturn"].Value = "true"; step.Inputs["hideInHistory"].Value = "true";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { }, CreateTextOutput = _ => new Session(calls), WriteClipboard = (r, _) => { Assert.Equal("hello", r.Text); Assert.True(r.HideInHistory); calls.Add("write"); }, Wait = ms => { calls.Add("wait:" + ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(true, result.Variables["ok"]);
        Assert.Equal(new[] { "gate-enter", "prepare", "check", "write", "clipboard-ready", "wait:50", "paste", "wait:10", "return", "gate-exit", "dispose" }, calls);
    }
    [Fact]
    public void Input_sends_literal_scalars_normalizes_newlines_and_waits_only_between_them()
    {
        var calls = new List<string>(); var step = Step("input", "+🙂\r\n\t"); step.Inputs["delayBetweenChar"].Value = "2"; step.Inputs["appendReturn"].Value = "true";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { }, CreateTextOutput = _ => new Session(calls), WriteClipboard = (_, _) => Assert.Fail("input must not write clipboard"), Wait = ms => { calls.Add("wait:" + ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(new[] { "prepare", "text:+", "wait:2", "text:🙂", "wait:2", "text:\n", "wait:2", "text:\t", "return", "dispose" }, calls);
    }
    [Fact]
    public void Fixed_input_skips_invalid_paste_expressions_and_dynamic_input_skips_runtime_paste_errors()
    {
        foreach (bool dynamic in new[] { false, true }) {
            var step = Step("input"); step.Inputs["method"].Value = dynamic ? "$= \"input\"" : "input"; step.Inputs["delayBeforePaste"].Value = dynamic ? "$= 1L / {zero}" : "$= invalid +";
            var body = Program(step); body.Variables.Add(new() { Name = "zero", Type = ActionValueType.Integer }); var calls = new List<string>();
            Assert.True(ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, CreateTextOutput = _ => new Session(calls) }).Completed); Assert.Contains("text:h", calls);
        }
    }
    [Fact]
    public void Bound_values_and_expressions_are_recomputed_for_each_iteration()
    {
        var text = Step("input", "$= \"x\" + {index}"); text.Inputs["method"].Variable = "method"; text.Inputs["delayBetweenChar"].Value = "$= {index} * 2L";
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Outputs["count"] = "index"; loop.Then = [text];
        var body = Program(loop); body.Variables.Add(new() { Name = "index", Type = ActionValueType.Integer }); body.Variables.Add(new() { Name = "method", DefaultValue = "input" });
        var calls = new List<string>(); var waits = new List<int>(); Assert.True(ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, CreateTextOutput = _ => new Session(calls), Wait = ms => { waits.Add(ms); return true; } }).Completed);
        Assert.Equal(new[] { "text:x", "text:0", "text:x", "text:1" }, calls.Where(c => c.StartsWith("text:"))); Assert.Contains(2, waits);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Native_failure_writes_false_and_obeys_stop_while_following_If_can_observe_it(bool stop)
    {
        var calls = new List<string>(); var text = Step(); text.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok"; var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/failure"; branch.Else = [open]; int opened = 0;
        var result = ActionFlowRunner.Run(Program(text, branch), new() { OpenUrl = _ => opened++, CreateTextOutput = _ => new Session(calls) { Fail = true } });
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(stop ? 0 : 1, opened); Assert.Contains("gate-exit", calls); Assert.Contains("dispose", calls);
    }
    [Fact]
    public void Cancellation_after_clipboard_write_preserves_the_output_and_does_not_paste()
    {
        bool cancelled = false; var calls = new List<string>(); var result = ActionFlowRunner.Run(Program(Step()), new() { OpenUrl = _ => { }, IsCancelled = () => cancelled, CreateTextOutput = _ => new Session(calls), WriteClipboard = (_, _) => cancelled = true });
        Assert.True(result.Cancelled); Assert.Equal(true, result.Variables["ok"]); Assert.DoesNotContain("paste", calls); Assert.Contains("gate-exit", calls); Assert.Contains("dispose", calls);
    }
    [Fact]
    public void Empty_content_is_a_noop_but_can_append_return_without_touching_clipboard()
    {
        Assert.True(ActionFlowRunner.Run(Program(Step("paste", "")), new() { OpenUrl = _ => { } }).Completed);
        var calls = new List<string>(); var step = Step("paste", ""); step.Inputs["appendReturn"].Value = "true";
        Assert.True(ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { }, CreateTextOutput = _ => new Session(calls) }).Completed); Assert.Equal(new[] { "prepare", "return", "dispose" }, calls);
    }
    [Theory]
    [InlineData("method", "$= \"bad\"")] [InlineData("delayBeforePaste", "$= -1L")] [InlineData("content", "$= \"\\0\"")]
    public void Invalid_inputs_are_located_before_the_native_session_is_created(string field, string value)
    {
        var step = Step(); step.Inputs[field].Value = value; var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { }, CreateTextOutput = _ => throw new Exception("must not create") });
        Assert.False(result.Completed); Assert.Equal(step.Id, Assert.Single(result.Events).ExpressionError!.StepId); Assert.Equal(field, Assert.Single(result.Events).ExpressionError!.Field);
    }
}
