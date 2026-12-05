using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionSendKeysNativeTests
{
    [Fact]
    public void Production_entry_and_shared_SendWait_entry_refuse_real_input_in_the_test_host()
    {
        Assert.Throws<InvalidOperationException>(() => ActionSendKeysNative.Send("^c", () => false));
        Assert.Throws<InvalidOperationException>(() => ActionSendKeysNative.SendWait("^c"));
    }
    [Fact]
    public void The_complete_original_sequence_is_sent_once_under_the_shared_injection_lock()
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false);
        string sequence = "^(kc){LEFT 10}{+}中文"; int calls = 0;
        ActionSendKeysNative.Send(sequence, session, value => { Assert.Equal(sequence, value); Assert.Equal("enter", api.Calls.Last()); calls++; });
        Assert.Equal(1, calls); Assert.Equal("exit", api.Calls.Last()); Assert.DoesNotContain(api.Calls, c => c.StartsWith("text:") || c.StartsWith("combo:"));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Invalid_syntax_or_target_change_never_enters_SendWait(bool targetChange)
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false);
        if (targetChange) api.OnEnter = () => api.ForegroundHandle++;
        Assert.ThrowsAny<Exception>(() => ActionSendKeysNative.Send(targetChange ? "^c" : "{BAD}", session, _ => Assert.Fail("must not send")));
        Assert.Equal(targetChange ? 1 : 0, api.Calls.Count(c => c == "enter"));
    }
    [Fact]
    public void SendWait_failure_releases_the_lock_and_does_not_fall_back_to_literal_typing()
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => ActionSendKeysNative.Send("^c", session, _ => throw new InvalidOperationException("native failure")));
        Assert.Equal("exit", api.Calls.Last()); Assert.DoesNotContain(api.Calls, c => c.StartsWith("text:"));
    }
}
