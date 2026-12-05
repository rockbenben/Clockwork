using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Tests.Native;

namespace Clockwork.Tests.Core;

public class ActionScriptSelectionTests
{
    private static ActionFlowResult Run(string source, ActionFlowHost host) => new ActionRuntime().Run(ActionScriptTests.Script(source), host);
    [Fact]
    public void Default_text_request_uses_the_documented_timeout_and_missing_selection_returns_null()
    {
        int calls = 0;
        var result = Run("object Main() => qk.Selection.GetText();", new() { OpenUrl = _ => { }, ReadScriptSelectionText = (request, cancelled, cleanup, warn) =>
        { calls++; Assert.Equal(new(500, "text"), request); Assert.False(cancelled()); Assert.False(cleanup()); return null; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Null(result.ReturnValue); Assert.Equal(1, calls);
    }
    [Theory] [InlineData(16, true)] [InlineData(17, false)]
    public void Selection_reads_have_a_sixteen_call_budget(int count, bool success)
    {
        int calls = 0;
        var result = Run("void Main()\n{\n for(int i=0;i<" + count + ";i++) qk.Selection.GetText();\n}",
            new() { OpenUrl = _ => { }, ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; } });
        Assert.Equal(success, result.Completed); Assert.Equal(Math.Min(16, count), calls);
        if (!success) { Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code); Assert.Equal(3, result.Failure.ScriptError.Line); }
    }
    [Theory] [InlineData(-1, "text")] [InlineData(2001, "text")] [InlineData(0, "HTML")] [InlineData(500, "custom")] [InlineData(500, null)]
    public void Invalid_timeout_or_format_is_rejected_before_entering_a_host(int timeout, string? format)
    {
        int calls = 0;
        var result = Run("object Main() => qk.Selection.GetText(" + timeout + ", " + JsonSerializer.Serialize(format) + ");",
            new() { OpenUrl = _ => { }, ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; } });
        Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Equal(0, calls);
    }
    [Fact]
    public void Missing_host_and_input_failure_keep_the_actual_script_source_location()
    {
        const string source = "object Main()\n{\n return qk.Selection.GetText();\n}";
        var missing = Run(source, new() { OpenUrl = _ => { } }); Assert.False(missing.Completed); Assert.Equal("HOST_UNAVAILABLE", missing.Failure!.ScriptError!.Code);
        var failed = Run(source, new() { OpenUrl = _ => { }, ReadScriptSelectionText = (_, _, _, _) => throw new ActionSelectionException("INPUT_UNAVAILABLE", "fixture") });
        Assert.False(failed.Completed); Assert.Equal("INPUT_UNAVAILABLE", failed.Failure!.ScriptError!.Code); Assert.Equal(3, failed.Failure.ScriptError.Line);
    }
    [Fact]
    public void Selection_is_denied_in_stopped_user_finally_before_the_input_host_runs()
    {
        int calls = 0;
        var result = Run("void Main() { try { qk.Wait(100); } finally { qk.Selection.GetText(); } }",
            new() { OpenUrl = _ => { }, Wait = _ => false, ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; } });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal(0, calls); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Stop_during_native_copy_restores_with_a_separate_bounded_cleanup_predicate()
    {
        bool stopped = false; var clipboard = new ActionSelectionTextTests.Clipboard();
        var input = new ActionSelectionTextTests.Input(clipboard) { AfterCopy = () => stopped = true };
        var result = Run("object Main() => qk.Selection.GetText();", new() { OpenUrl = _ => { }, IsCancelled = () => stopped,
            ReadScriptSelectionText = (request, cancelled, cleanup, warn) => {
                clipboard.OnRestore = () => { Assert.True(cancelled()); Assert.False(cleanup()); };
                return ActionSelectionText.Run(request, input, clipboard, cancelled, cleanup, warn, () => 0, _ => true);
            } });
        Assert.True(result.Cancelled); Assert.True(clipboard.Restored); Assert.Equal(1, clipboard.RestoreAttempts); Assert.False(result.Events.Single().CleanupFailed);
    }
    [Fact]
    public void Restore_failure_is_a_localized_run_warning_and_does_not_replay_partial_writes()
    {
        var clipboard = new ActionSelectionTextTests.Clipboard { RestoreError = new IOException("fixture") };
        var result = Run("string Main() => qk.Selection.GetText();", new() { OpenUrl = _ => { }, ReadScriptSelectionText = (request, cancelled, cleanup, warn)
            => ActionSelectionText.Run(request, new ActionSelectionTextTests.Input(clipboard), clipboard, cancelled, cleanup, warn, () => 0, _ => true) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("selected", result.ReturnValue); Assert.Equal(1, clipboard.RestoreAttempts); Assert.Equal("warn", Assert.Single(result.ScriptLogs).Level);
    }
    [Fact]
    public void Restoration_cannot_extend_stopped_cleanup_past_its_existing_time_budget()
    {
        long now = 0; bool stopped = false; var clipboard = new ActionSelectionTextTests.Clipboard { OnRestore = () => now = 600 };
        var input = new ActionSelectionTextTests.Input(clipboard) { AfterCopy = () => stopped = true };
        var result = Run("object Main() => qk.Selection.GetText();", new() { OpenUrl = _ => { }, IsCancelled = () => stopped, MonotonicMilliseconds = () => now,
            ReadScriptSelectionText = (request, cancelled, cleanup, warn) => ActionSelectionText.Run(request, input, clipboard, cancelled, cleanup, warn, () => now, _ => true) });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal(1, clipboard.RestoreAttempts); Assert.False(clipboard.Restored);
    }
    [Fact]
    public void Clipboard_and_selection_quotas_are_separate()
    {
        int selections = 0;
        var result = Run("void Main() { for(int i=0;i<64;i++) qk.Clipboard.GetText(); for(int i=0;i<16;i++) qk.Selection.GetText(); }",
            new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => null, ReadScriptSelectionText = (_, _, _, _) => { selections++; return null; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(16, selections);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Composite_call_reads_selection_through_the_script_and_opens_search_or_home_after_restoring(bool selected)
    {
        var clipboard = new ActionSelectionTextTests.Clipboard { Data = selected ? new(System.Text.Encoding.Unicode.GetBytes("a 中\0")) : null };
        var child = ActionScriptTests.Script("string Main() { var text=qk.Selection.GetText(); return text==null ? \"https://example.test/\" : \"https://example.test/search?q=\"+Uri.EscapeDataString(text); }");
        var call = ActionCallDebugTests.Call(child.Id); call.Outputs["output"] = "url";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Variable = "url";
        var parent = new ActionDefinition { Name = "selection search", Content = new ActionProgram { Variables = [new() { Name = "url" }], Steps = [call, open] } };
        string? opened = null;
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = url => { Assert.True(clipboard.Restored); opened = url; },
            ReadScriptSelectionText = (request, cancelled, cleanup, warn) => ActionSelectionText.Run(request, new ActionSelectionTextTests.Input(clipboard), clipboard,
                cancelled, cleanup, warn, () => 0, _ => true) }, new() { Actions = [parent, child] });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(selected ? "https://example.test/search?q=a%20%E4%B8%AD" : "https://example.test/", opened);
    }
}
