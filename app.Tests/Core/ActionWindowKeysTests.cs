using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionWindowKeysTests
{
    private sealed class Probe(ActionWindowInfo[] windows) : IActionWindowProbe
    {
        public ActionWindowScan Check(Func<bool> cancelled) => new(windows);
        public void Dispose() { }
    }

    private sealed class Input(List<string> calls) : IActionWindowKeySession
    {
        public void Stroke(ActionKeyboardChord chord, long holdMs, Func<int, bool> wait)
            => calls.Add(string.Join("+", chord.CtrlKeys.Concat(chord.Keys)));
        public void SendSequence(string keys) => calls.Add(keys);
        public void Dispose() => calls.Add("dispose");
    }

    [Theory]
    [InlineData(null, "{ENTER}", false, "13")]
    [InlineData(null, "^(kc){LEFT 2}", false, "^(kc){LEFT 2}")]
    [InlineData("Ctrl+F", "{ENTER}", true, "17+70")]
    public void Named_window_uses_hidden_fallback_and_sends_to_the_activated_handle(
        string? combo, string sequence, bool visible, string expected)
    {
        var calls = new List<string>();
        var operations = new ActionWindowOperationsTests.Host { During = () => calls.Add("activate") };
        var action = new ActionDefinition { Name = "Send keys", Content = new WindowOperation {
            Operation = "sendkey", Process = "Weixin.exe", KeyCombo = combo, SendKeys = sequence, ReadyDelayMs = 275
        } };
        var result = new ActionRuntime().Run(action, new ActionFlowHost {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            CreateWindowProbe = request =>
            {
                Assert.True(request.IncludeHidden);
                Assert.True(request.ForKeyboardInput);
                Assert.Equal("Weixin", request.ProcessName);
                return new Probe([new(11, "Weixin", "Weixin", "Qt", false, false, false),
                    new(22, "Weixin", "Weixin", "Qt", visible, false, false)]);
            },
            CreateWindowOperations = () => operations,
            CreateWindowKeyInput = (target, _) => { calls.Add("bind"); Assert.Equal(visible ? 22 : 11, target); return new Input(calls); },
            Wait = ms => { calls.Add("wait:" + ms); return true; }
        });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal("SET_FOREGROUND", Assert.Single(operations.Commands).Type);
        Assert.Equal(new[] { "activate", "bind" }, calls.Take(2));
        Assert.Equal(275, calls.Skip(2).TakeWhile(call => call.StartsWith("wait:")).Sum(call => int.Parse(call[5..])));
        Assert.Equal(new[] { expected, "dispose" }, calls.TakeLast(2));
    }

    [Theory]
    [InlineData("""{"type":"window","operation":"sendkey"}""", "0")]
    [InlineData("""{"type":"window","operation":"sendkey","readyDelaySeconds":2}""", "2000")]
    [InlineData("""{"type":"window","operation":"sendkey","readyDelayMs":275}""", "275")]
    public void Saved_basic_actions_build_the_same_delay_in_milliseconds(string json, string expected)
    {
        var content = JsonSerializer.Deserialize<ActionContent>(json, ConfigStore.JsonOptions)!;
        var operation = Assert.IsType<WindowOperation>(ConfigStore.DeepClone(content));
        var step = Assert.Single(operation.Build().Steps);
        Assert.Equal(expected, step.Inputs["readyDelayMs"].Value);
        Assert.DoesNotContain("readyDelaySeconds", step.Inputs.Keys);
    }

    [Theory]
    [InlineData("Editor.exe")]
    [InlineData("")]
    public void Window_title_selects_the_matching_document_before_sending_a_different_shortcut(string process)
    {
        var action = new WindowOperation { Operation = "sendkey", Process = process, TitleContains = "report", KeyCombo = "Ctrl+S" };
        var calls = new List<string>();
        var result = new ActionRuntime().Run(new() { Name = "Save report", Content = action }, new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"), CreateWindowOperations = () => new ActionWindowOperationsTests.Host(),
            CreateWindowProbe = request => {
                Assert.True(request.ForKeyboardInput); Assert.Equal("report", request.TitleContains);
                return new Probe([new(1, "Inbox", "Editor", "", true, true, false), new(2, "Quarterly REPORT", "Editor", "", true, false, false)]);
            },
            CreateWindowKeyInput = (handle, _) => { Assert.Equal(2, handle); return new Input(calls); }
        });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(new[] { "17+83", "dispose" }, calls);
    }

    [Fact]
    public void Current_window_with_a_mismatched_title_does_not_send_keys()
    {
        var action = new WindowOperation { Operation = "sendkey", Process = "*", TitleContains = "absent title" };
        var result = new ActionRuntime().Run(new() { Name = "Guarded keys", Content = action }, new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"), CreateWindowInformation = () => new ActionWindowInformationTests.Source(),
            CreateWindowOperations = () => throw new InvalidOperationException("unexpected activation"),
            CreateWindowKeyInput = (_, _) => throw new InvalidOperationException("unexpected keyboard session")
        });
        Assert.False(result.Completed);
        Assert.Equal(Clockwork.I18n.Strings.Get("Flow_OutputTarget"), result.Failure?.Error);
    }

    [Fact]
    public void Saved_flow_seconds_still_wait_before_sending_keys()
    {
        var calls = new List<string>();
        var step = ActionModules.Create(ActionWindowKeys.Key);
        step.Inputs["process"].Value = "Weixin";
        step.Inputs.Remove("readyDelayMs");
        step.Inputs["readyDelaySeconds"] = new() { Value = "$= 1 + 1" };
        Assert.True(ActionModules.UsesInput(step, "readyDelaySeconds"));
        var result = new ActionRuntime().Run(new ActionDefinition {
            Name = "Legacy window keys", Content = new ActionProgram { Steps = [step] }
        }, new ActionFlowHost {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            CreateWindowProbe = _ => new Probe([new(42, "Weixin", "Weixin", "Qt", true, false, false)]),
            CreateWindowOperations = () => new ActionWindowOperationsTests.Host(),
            CreateWindowKeyInput = (_, _) => new Input(calls),
            Wait = ms => { calls.Add("wait:" + ms); return true; }
        });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(2000, calls.TakeWhile(call => call.StartsWith("wait:")).Sum(call => int.Parse(call[5..])));
        Assert.Equal(new[] { "13", "dispose" }, calls.TakeLast(2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Activation_failure_or_cancellation_during_the_readiness_delay_sends_no_keys(bool activationFails)
    {
        var calls = new List<string>();
        var operation = new WindowOperation { Operation = "sendkey", Process = "Weixin", ReadyDelayMs = 275 };
        var result = new ActionRuntime().Run(new ActionDefinition { Name = "Send keys", Content = operation }, new ActionFlowHost {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            CreateWindowProbe = _ => new Probe([new(42, "Weixin", "Weixin", "Qt", true, false, false)]),
            CreateWindowOperations = () => new ActionWindowOperationsTests.Host { Fail = activationFails },
            CreateWindowKeyInput = (_, _) => new Input(calls),
            Wait = _ => false
        });
        Assert.False(result.Completed);
        Assert.Equal(!activationFails, result.Cancelled);
        Assert.Equal(activationFails ? [] : new[] { "dispose" }, calls);
    }
}
