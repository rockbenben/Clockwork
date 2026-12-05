using System.ComponentModel;
using System.Text;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionScriptClipboardTests
{
    private static ActionFlowResult Run(string source, ActionFlowHost host) => new ActionRuntime().Run(ActionScriptTests.Script(source), host);
    [Fact]
    public void Text_read_distinguishes_missing_empty_and_data_and_uses_existing_format_decoder()
    {
        foreach (string? text in new string?[] { null, "", "a中文" })
        {
            var result = Run("object Main() => qk.Clipboard.GetText();", new() { OpenUrl = _ => { }, ReadClipboard = (request, cancelled) =>
            { Assert.Equal("UnicodeText", request.Format); Assert.False(cancelled()); return text == null ? null : new(Encoding.Unicode.GetBytes(text + '\0')); } });
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(text, result.ReturnValue);
        }
    }
    [Theory] [InlineData("rtf", "Rtf")] [InlineData("csv", "CommaSeparatedValue")] [InlineData("my.custom", "Custom")]
    public void Get_maps_named_formats_and_custom_utf8_without_aliases(string name, string native)
    {
        var result = Run("string Main() => qk.Clipboard.Get(\"" + name + "\");", new() { OpenUrl = _ => { }, ReadClipboard = (request, _) =>
        { Assert.Equal(native, request.Format); if (native == "Custom") Assert.Equal(name, request.CustomFormat); return new(Encoding.UTF8.GetBytes("value\0"), SystemCodePage: 65001); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("value", result.ReturnValue);
    }
    [Fact]
    public void Html_read_uses_fragment_and_write_creates_a_plain_fallback_while_preserving_explicit_empty_fallback()
    {
        var writes = new List<ActionClipboardWriteRequest>();
        var result = Run("string Main() { qk.Clipboard.SetHtml(\"<b>A &amp; B</b>\"); qk.Clipboard.SetHtml(\"<p>text</p>\", \"\"); return qk.Clipboard.GetHtml(); }",
            new() { OpenUrl = _ => { }, WriteClipboard = (request, _) => writes.Add(request), ReadClipboard = (request, _) =>
            { Assert.Equal("Html", request.Format); return new(Encoding.UTF8.GetBytes("<html><!--StartFragment--><b>read</b><!--EndFragment--></html>\0")); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("<b>read</b>", result.ReturnValue);
        Assert.Equal("A & B", writes[0].Text); Assert.Equal("", writes[1].Text); Assert.Equal("html", writes[0].Type);
    }
    [Fact]
    public void Empty_text_clears_and_history_flags_and_clear_history_are_forwarded_without_extra_confirmation()
    {
        var writes = new List<ActionClipboardWriteRequest>();
        var result = Run("void Main() { qk.Clipboard.SetText(\"secret\", true); qk.Clipboard.SetText(\"\"); qk.Clipboard.Clear(true); }",
            new() { OpenUrl = _ => { }, WriteClipboard = (request, _) => writes.Add(request) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(4, writes.Count); Assert.True(writes[0].HideInHistory);
        Assert.Equal(new[] { "text", "clear", "clear", "clearHistory" }, writes.Select(r => r.Type));
    }
    [Fact]
    public void Custom_binary_is_owned_and_native_payload_is_not_encoded_or_terminated()
    {
        ActionClipboardWriteRequest? written = null;
        var result = Run("void Main() { var data=new byte[]{1,0,255}; qk.Clipboard.Set(\"Clockwork.Custom\", data); data[0]=9; }",
            new() { OpenUrl = _ => { }, WriteClipboard = (request, _) => written = request });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new byte[] { 1, 0, 255 }, written!.Bytes);
        var payload = Assert.Single(ActionClipboardWriteEncoding.Build(written, 65001, () => false));
        Assert.Equal(new byte[] { 1, 0, 255 }, payload.Data); Assert.Equal("Clockwork.Custom", payload.Name);
    }
    [Fact]
    public void Read_retries_busy_open_but_a_write_failure_is_never_replayed()
    {
        long now = 0; int reads = 0, writes = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, MonotonicMilliseconds = () => now, Wait = ms => { now += ms; return true; },
            ReadClipboard = (_, _) => ++reads < 3 ? throw new Win32Exception(5, "busy") : new(Encoding.Unicode.GetBytes("ok\0")),
            WriteClipboard = (_, _) => { writes++; throw new Win32Exception(5, "partial commit"); } };
        var result = Run("string Main() => qk.Clipboard.GetText();", host); Assert.True(result.Completed); Assert.Equal(3, reads);
        result = Run("void Main() { qk.Clipboard.SetText(\"value\"); }", host); Assert.False(result.Completed); Assert.Equal(1, writes);
    }
    [Fact]
    public void Busy_read_has_a_bounded_retry_and_cancellation_does_not_start_another_read()
    {
        long now = 0; int reads = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, MonotonicMilliseconds = () => now,
            Wait = ms => { now += ms; return true; }, ReadClipboard = (_, _) => { reads++; throw new Win32Exception(5, "busy"); } };
        var result = Run("string Main()\n{\n return qk.Clipboard.GetText();\n}", host);
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.Equal(400, now); Assert.Equal(41, reads);
        Assert.Equal(3, result.Failure!.ScriptError!.Line);
        reads = 0;
        result = Run("string Main() => qk.Clipboard.GetText();", host with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal(1, reads);
    }
    [Fact]
    public void Stopped_cleanup_can_retry_a_busy_read_without_reusing_the_cancelled_wait()
    {
        int waits = 0, reads = 0;
        var result = Run("void Main() { try { qk.Wait(100); } finally { qk.Log(qk.Clipboard.GetText()); } }",
            new() { OpenUrl = _ => { }, Wait = _ => { waits++; return false; }, ReadClipboard = (_, cancelled) =>
            { Assert.False(cancelled()); return ++reads == 1 ? throw new Win32Exception(5, "busy") : new(Encoding.Unicode.GetBytes("restored\0")); } });
        Assert.True(result.Cancelled); Assert.False(result.Events.Single().CleanupFailed);
        Assert.Equal(1, waits); Assert.Equal(2, reads); Assert.Equal("restored", Assert.Single(result.ScriptLogs).Message);
    }
    [Theory] [InlineData("\"\"")] [InlineData("\"bad\\0name\"")] [InlineData("new string('x', 256)")]
    public void Invalid_custom_format_does_not_enter_the_native_writer(string format)
    {
        int writes = 0;
        var result = Run("void Main() { qk.Clipboard.Set(" + format + ", \"value\"); }", new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal(0, writes); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code);
    }
    [Theory] [InlineData(64, true)] [InlineData(65, false)]
    public void All_operations_share_the_sixty_four_call_budget(int count, bool success)
    {
        int reads = 0;
        var result = Run("void Main() { for(int i=0;i<" + count + ";i++) qk.Clipboard.GetText(); }", new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => { reads++; return null; } });
        Assert.Equal(success, result.Completed); Assert.Equal(Math.Min(count, 64), reads);
        if (!success) Assert.Equal("CLIPBOARD_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
    }
    [Theory] [InlineData(32, true)] [InlineData(33, false)]
    public void Writes_have_a_separate_thirty_two_call_budget(int count, bool success)
    {
        int writes = 0;
        var result = Run("void Main() { for(int i=0;i<" + count + ";i++) qk.Clipboard.SetText(\"v\"); }", new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.Equal(success, result.Completed); Assert.Equal(Math.Min(count, 32), writes);
    }
    [Fact]
    public void Text_limit_is_utf8_bytes_and_invalid_arguments_keep_the_calling_source_line()
    {
        int writes = 0;
        var result = Run("void Main()\n{\n qk.Clipboard.SetText(new string('中', 400000));\n}", new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal(0, writes); Assert.Equal(3, result.Failure!.ScriptError!.Line); Assert.Equal("CLIPBOARD_LIMIT_EXCEEDED", result.Failure.ScriptError.Code);
        result = Run("void Main() { qk.Clipboard.Set(\"text\", new byte[]{1}); }", new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Equal(0, writes);
    }
    [Fact]
    public void Clipboard_is_available_in_stopped_finally_but_wait_for_change_is_denied()
    {
        int writes = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, Wait = _ => false, WriteClipboard = (request, cancelled) => { Assert.False(cancelled()); writes++; } };
        var result = Run("void Main() { try { qk.Wait(100); } finally { qk.Clipboard.SetText(\"cleanup\"); } }", host);
        Assert.True(result.Cancelled); Assert.Equal(1, writes); Assert.False(result.Events.Single().CleanupFailed);
        result = Run("void Main() { try { qk.Wait(100); } finally { qk.Clipboard.WaitForChange(); } }", host);
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Wait_for_change_uses_sequence_identity_and_returns_false_on_timeout(bool change)
    {
        long now = 0; uint sequence = 10;
        var result = Run("bool Main() => qk.Clipboard.WaitForChange(30);", new() { OpenUrl = _ => { }, MonotonicMilliseconds = () => now,
            Wait = ms => { now += ms; if (change && now >= 20) sequence = 11; return true; }, ClipboardSnapshot = () => new(sequence) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(change, result.ReturnValue); Assert.InRange(now, 20, 30);
    }
}
