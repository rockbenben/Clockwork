using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;
using Clockwork.Tests.Native;

namespace Clockwork.Tests.Core;

public class ActionNotificationInputTests
{
    private static ActionNotificationCommand Command(string operation, string data, bool json = false)
        => Assert.Single(ActionNotification.Click("@buttons\n" + (json
            ? JsonSerializer.Serialize(new[] { new { Title = "Input", Operation = operation, Data = data } })
            : "Input|operation=" + operation + "&data=" + Uri.EscapeDataString(data)), "message").Buttons).Command;
    private static void Execute(ActionNotificationCommand command, List<string> calls, Func<bool>? cancelled = null)
        => ActionNotificationInput.Execute(command, () => new ActionOutputTextTests.Session(calls),
            (request, _) => calls.Add("write:" + request.Text), (value, _) => calls.Add("send:" + value),
            milliseconds => { calls.Add("wait:" + milliseconds); return true; }, cancelled ?? (() => false));

    [Theory]
    [InlineData("paste", false)] [InlineData("paste", true)]
    [InlineData("inputtext", false)] [InlineData("inputtext", true)]
    [InlineData("sendkeys", false)] [InlineData("sendkeys", true)]
    public void Query_and_JSON_keep_the_same_decoded_input_payload(string operation, bool json)
    {
        const string data = "a&b=c+d % 中文🙂\r\n^s";
        var command = Command(operation, data, json);
        Assert.Equal(operation, command.Operation); Assert.Equal(data, command.Data);
    }
    [Theory] [InlineData("{UNKNOWN}")] [InlineData("^(abc")] [InlineData("{ENTER -1}")]
    public void Invalid_keys_fail_at_the_calling_field_before_presenting_a_card(string keys)
    {
        var step = ActionNotificationTests.Step(); step.Inputs["clickAction"].Value = "@button\nKeys|operation=sendkeys&data=" + Uri.EscapeDataString(keys);
        bool shown = false;
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, new() { OpenUrl = _ => { }, ShowNotification = (_, _) => shown = true });
        Assert.False(result.Completed); Assert.False(shown);
        Assert.Equal(step.Id, result.Failure!.ExpressionError!.StepId); Assert.Equal("clickAction", result.Failure.ExpressionError.Field);
    }
    [Theory] [InlineData("paste")] [InlineData("inputtext")]
    public void Broken_UTF16_and_NUL_are_rejected_before_input(string operation)
    {
        Assert.ThrowsAny<Exception>(() => ActionNotification.Click("@button\nInput|operation=" + operation + "&data=\ud800", ""));
        Assert.ThrowsAny<Exception>(() => Command(operation, "x\0y"));
    }
    [Fact]
    public void Text_is_literal_Unicode_not_a_key_sequence_or_a_second_expression_evaluation()
    {
        var calls = new List<string>(); Execute(Command("inputtext", "$=^+%{}🙂\r\n"), calls);
        Assert.Equal(new[] { "prepare", "text:$", "text:=", "text:^", "text:+", "text:%", "text:{", "text:}", "text:🙂", "text:\n", "dispose" }, calls);
    }
    [Fact]
    public void Paste_reuses_the_clipboard_lease_target_checks_and_text_output_delays()
    {
        var calls = new List<string>();
        ActionNotificationInput.Execute(Command("paste", "a&b\r\n🙂"), () => new ActionOutputTextTests.Session(calls),
            (request, _) => { Assert.Equal("text", request.Type); Assert.False(request.HideInHistory); calls.Add("write:" + request.Text); },
            (_, _) => Assert.Fail("not SendKeys"), ms => { calls.Add("wait:" + ms); return true; }, () => false);
        Assert.Equal(new[] { "gate-enter", "prepare", "check", "write:a&b\r\n🙂", "clipboard-ready", "wait:50", "paste", "wait:10", "gate-exit", "dispose" }, calls);
    }
    [Fact]
    public void Keys_are_dispatched_as_one_unchanged_sequence_without_a_clipboard_or_text_session()
    {
        const string keys = "^(kc){LEFT 10}{+}中文"; var calls = new List<string>(); Execute(Command("sendkeys", keys), calls);
        Assert.Equal(new[] { "send:" + keys }, calls);
    }
    [Theory] [InlineData("paste")] [InlineData("inputtext")] [InlineData("sendkeys")]
    public void Empty_input_is_a_successful_noop_and_an_already_cancelled_click_has_no_effects(string operation)
    {
        var calls = new List<string>(); Execute(Command(operation, ""), calls); Assert.Empty(calls);
        Assert.Throws<OperationCanceledException>(() => Execute(Command(operation, "x"), calls, () => true)); Assert.Empty(calls);
    }
    [Fact]
    public void Cancellation_during_the_paste_delay_releases_both_leases_without_pasting()
    {
        var calls = new List<string>();
        Assert.Throws<OperationCanceledException>(() => ActionNotificationInput.Execute(Command("paste", "text"), () => new ActionOutputTextTests.Session(calls),
            (_, _) => calls.Add("write"), null, _ => false, () => false));
        Assert.Contains("write", calls); Assert.DoesNotContain("paste", calls); Assert.Equal(new[] { "gate-exit", "dispose" }, calls.TakeLast(2));
    }
    [Theory] [InlineData("paste")] [InlineData("inputtext")]
    public void A_bad_target_is_reported_without_clipboard_or_input_fallback(string operation)
    {
        var calls = new List<string>();
        var error = Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command(operation, "text"),
            () => new ActionOutputTextTests.Session(calls) { Fail = true }, (_, _) => Assert.Fail("no clipboard"),
            (_, _) => Assert.Fail("no keys"), _ => true, () => false));
        Assert.Contains("target changed", error.Message); Assert.Equal("dispose", calls.Last());
        Assert.DoesNotContain(calls, value => value.StartsWith("text:") || value == "paste");
    }
    [Theory] [InlineData("paste")] [InlineData("inputtext")] [InlineData("sendkeys")]
    public void A_missing_input_host_is_an_honest_click_failure(string operation)
        => Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command(operation, "text"), null,
            (_, _) => Assert.Fail("no clipboard"), null, _ => true, () => false));
    [Fact]
    public void Key_failure_is_propagated_without_literal_fallback()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command("sendkeys", "^s"),
            () => throw new Exception("no text session"), (_, _) => Assert.Fail("no clipboard"),
            (_, _) => throw new IOException("injection failed"), _ => true, () => false));
        Assert.Contains("injection failed", error.Message);
    }
    [Theory] [InlineData("paste")] [InlineData("inputtext")] [InlineData("sendkeys")]
    public void Foreground_changes_at_injection_are_rejected_by_the_existing_native_guard(string operation)
    {
        var platform = new ActionTextOutputNativeTests.Platform(); platform.OnEnter = () => platform.ForegroundHandle++;
        ActionTextOutputNative Create() => new(platform, () => false);
        Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command(operation, operation == "sendkeys" ? "^s" : "x"), Create,
            (_, _) => { }, (keys, _) => { using var session = Create(); ActionSendKeysNative.Send(keys, session, _ => Assert.Fail("target changed")); }, _ => true, () => false));
        Assert.True(platform.Disposed); Assert.DoesNotContain(platform.Calls, call => call.StartsWith("text:") || call.StartsWith("combo:"));
        Assert.Contains("exit", platform.Calls); Assert.Equal("dispose", platform.Calls.Last());
        if (operation == "paste") Assert.Equal("gate-exit", platform.Calls[^2]);
    }
    [Theory] [InlineData("paste")] [InlineData("inputtext")] [InlineData("sendkeys")]
    public void Held_modifiers_prevent_click_input_without_releasing_the_users_keys(string operation)
    {
        var platform = new ActionTextOutputNativeTests.Platform { Held = true };
        ActionTextOutputNative Create() => new(platform, () => false);
        Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command(operation, "x"), Create, (_, _) => Assert.Fail("no clipboard"),
            (keys, _) => { using var session = Create(); ActionSendKeysNative.Send(keys, session, _ => Assert.Fail("held modifiers")); }, _ => true, () => false));
        Assert.Equal(500, platform.Time); Assert.True(platform.Disposed);
        Assert.DoesNotContain(platform.Calls, call => call == "enter" || call.StartsWith("repair-"));
    }
    [Fact]
    public void A_clipboard_race_reports_failure_without_pasting_the_replacement()
    {
        var platform = new ActionTextOutputNativeTests.Platform();
        Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command("paste", "x"), () => new ActionTextOutputNative(platform, () => false),
            (_, _) => { }, null, _ => { platform.Sequence++; return true; }, () => false));
        Assert.True(platform.Disposed); Assert.DoesNotContain(platform.Calls, call => call.StartsWith("combo:"));
    }
    [Fact]
    public void Saved_bound_button_payload_survives_the_original_run_and_history_without_holding_its_frame()
    {
        string path = Path.Combine(Path.GetTempPath(), "cw-notify-input-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var step = ActionNotificationTests.Step(); step.Inputs["clickAction"].Variable = "buttons";
            var action = new ActionDefinition { Name = "notification input", Content = new ActionProgram { Variables = [new() { Name = "buttons", DefaultValue = "@button\nType|operation=inputtext&data=%24%3D%5Es" }], Steps = [step] } };
            new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            ActionNotificationRequest? captured = null; var runtime = new ActionRuntime();
            var result = runtime.Run(document.Actions.Single(), new() { OpenUrl = _ => { }, ShowNotification = (request, _) => captured = request }, document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.NotNull(captured);
            var snapshot = ActionNotificationSnapshot.Capture(captured, DateTime.Now, 0, "TopLeft", 1); runtime.StateValues.Retire();
            var calls = new List<string>(); Execute(Assert.Single(snapshot.Request.Click.Buttons).Command, calls);
            Assert.Equal(new[] { "prepare", "text:$", "text:=", "text:^", "text:s", "dispose" }, calls);
        }
        finally { File.Delete(path); }
    }
}
