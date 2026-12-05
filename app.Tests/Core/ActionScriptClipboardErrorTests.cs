using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionScriptClipboardErrorTests
{
    private static ActionFlowResult Run(string body, ActionFlowHost host) => new ActionRuntime().Run(ActionScriptTests.Script("void Main(){\n" + body + "\n}"), host);
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => null, WriteClipboard = (_, _) => { } };

    [Theory]
    [InlineData("GetText", "qk.Clipboard.GetText();", false)]
    [InlineData("GetHtml", "qk.Clipboard.GetHtml();", false)]
    [InlineData("Get", "qk.Clipboard.Get(\"custom\");", false)]
    [InlineData("GetFiles", "qk.Clipboard.GetFiles();", false)]
    [InlineData("GetImage", "qk.Clipboard.GetImage();", false)]
    [InlineData("SetText", "qk.Clipboard.SetText(\"text\");", true)]
    [InlineData("SetHtml", "qk.Clipboard.SetHtml(\"<b>html</b>\");", true)]
    [InlineData("Set", "qk.Clipboard.Set(\"custom\",new byte[]{1});", true)]
    [InlineData("SetFiles", "qk.Clipboard.SetFiles(Array.Empty<string>());", true)]
    [InlineData("SetImage", "using var image=qk.Clipboard.GetImage();qk.Clipboard.SetImage(image);", true)]
    [InlineData("Clear", "qk.Clipboard.Clear();", true)]
    [InlineData("WaitForChange", "qk.Clipboard.WaitForChange();", false)]
    public void Every_member_wraps_host_failure_with_its_own_name_original_exception_and_source_line(string member, string body, bool writing)
    {
        var original = new IOException("host failure");
        var result = Run(body, Host() with {
            ReadClipboard = (_, _) => throw original, WriteClipboard = (_, _) => throw original, ClipboardSnapshot = () => throw original,
            ReadClipboardImage = _ => member == "SetImage" ? new("PNG", ActionClipboardImageTests.Png()) : throw original });
        var diagnostic = result.Failure!.ScriptError!; Assert.Equal("CLIPBOARD_UNAVAILABLE", diagnostic.Code); Assert.Equal("Clipboard." + member, diagnostic.OperationId); Assert.Equal(2, diagnostic.Line);
        var error = Assert.IsType<ActionApiException>(diagnostic.InnerException); Assert.Equal(ActionErrorCode.ClipboardUnavailable, error.Code); Assert.Same(original, error.InnerException);
        Assert.Equal(Strings.Get(writing ? "Flow_ClipboardWriteUnavailable" : "Flow_ClipboardUnavailable"), error.Message);
    }

    [Theory]
    [InlineData("SetText", "qk.Clipboard.SetText(null!);")]
    [InlineData("SetText", "qk.Clipboard.SetText(\"a\\0b\");")]
    [InlineData("SetHtml", "qk.Clipboard.SetHtml(null!);")]
    [InlineData("Get", "qk.Clipboard.Get(null!);")]
    [InlineData("Get", "qk.Clipboard.Get(\"\");")]
    [InlineData("Set", "qk.Clipboard.Set(\"text\",new byte[]{1});")]
    [InlineData("SetFiles", "qk.Clipboard.SetFiles(null!);")]
    [InlineData("SetFiles", "qk.Clipboard.SetFiles(new[]{\" \"});")]
    [InlineData("SetImage", "qk.Clipboard.SetImage(null!);")]
    [InlineData("WaitForChange", "qk.Clipboard.WaitForChange(-1);")]
    public void Argument_failures_are_typed_before_native_delivery(string member, string body)
    {
        int calls = 0; var result = Run(body, Host() with { ReadClipboard = (_, _) => { calls++; return null; }, WriteClipboard = (_, _) => calls++, ClipboardSnapshot = () => { calls++; return new(1); } });
        var error = result.Failure!.ScriptError!; Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("Clipboard." + member, error.OperationId); Assert.Equal(2, error.Line);
        Assert.IsType<ActionApiException>(error.InnerException); Assert.Equal(0, calls);
    }

    [Fact]
    public void Scripts_can_inspect_codes_and_inner_exceptions_in_a_catch()
    {
        var action = ActionScriptTests.Script("string Main(){try{qk.Clipboard.GetText();return \"bad\";}catch(ActionApiException e){return e.Code.Value+\"|\"+e.OperationId+\"|\"+e.InnerException!.GetType().Name;}}");
        var result = new ActionRuntime().Run(action, Host() with { ReadClipboard = (_, _) => throw new IOException("original") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("CLIPBOARD_UNAVAILABLE|Clipboard.GetText|IOException", result.ReturnValue);
    }

    [Fact]
    public void Busy_retry_keeps_its_budget_and_the_last_original_exception()
    {
        long now = 0; int reads = 0; var original = new Win32Exception(5, "busy");
        var result = Run("qk.Clipboard.GetText();", Host() with { MonotonicMilliseconds = () => now, Wait = ms => { now += ms; return true; }, ReadClipboard = (_, _) => { reads++; throw original; } });
        Assert.Equal(400, now); Assert.Equal(41, reads); var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException);
        Assert.Equal(ActionErrorCode.ClipboardUnavailable, error.Code); Assert.Same(original, error.InnerException);
    }

    [Fact]
    public void Missing_file_validation_retains_the_path_and_does_not_start_a_write()
    {
        string missing = Path.Combine(Path.GetTempPath(), "cw-absent-" + Guid.NewGuid().ToString("N")); int writes = 0;
        var result = Run("qk.Clipboard.SetFiles(new[]{" + JsonSerializer.Serialize(missing) + "});", Host() with { WriteClipboard = (_, _) => writes++ });
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(ActionErrorCode.FileNotFound, error.Code); Assert.Equal("Clipboard.SetFiles", error.OperationId); Assert.Equal(missing, error.Detail);
        Assert.Equal(missing, Assert.IsType<FileNotFoundException>(error.InnerException).FileName); Assert.Equal(0, writes);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Malformed_native_payload_keeps_its_decoder_cause(bool files)
    {
        var result = Run(files ? "qk.Clipboard.GetFiles();" : "qk.Clipboard.Get(\"custom\");", Host() with { ReadClipboard = (_, _) => new(files ? new byte[22] : new byte[] { 0xc3, 0x28, 0 }) });
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(ActionErrorCode.ClipboardUnavailable, error.Code); Assert.Equal(files ? "Clipboard.GetFiles" : "Clipboard.Get", error.OperationId);
        if (files) Assert.IsType<InvalidDataException>(error.InnerException); else Assert.IsType<DecoderFallbackException>(error.InnerException);
    }

    [Fact]
    public void Domain_quota_errors_are_catchable_and_never_reopen_after_the_limit()
    {
        var action = ActionScriptTests.Script("int Main(){for(int i=0;i<64;i++)qk.Clipboard.GetText();int blocked=0;for(int i=0;i<3;i++){try{qk.Clipboard.GetFiles();}catch(ActionApiException e){if(e.Code!=ActionErrorCode.ClipboardLimitExceeded||e.OperationId!=\"Clipboard.GetFiles\")throw e;blocked++;}}return blocked;}");
        int reads = 0; var result = new ActionRuntime().Run(action, Host() with { ReadClipboard = (_, _) => { reads++; return null; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Equal(64, reads);
    }

    [Fact]
    public void A_failed_write_admission_still_consumes_an_operation_and_allows_only_the_remaining_reads()
    {
        var action = ActionScriptTests.Script("int Main(){for(int i=0;i<32;i++)qk.Clipboard.SetText(\"x\");try{qk.Clipboard.SetText(\"overflow\");}catch(ActionApiException e){if(e.Code!=ActionErrorCode.ClipboardLimitExceeded)throw e;}int reads=0;for(int i=0;i<32;i++){try{qk.Clipboard.GetText();reads++;}catch(ActionApiException e){if(e.Code!=ActionErrorCode.ClipboardLimitExceeded)throw e;}}return reads;}");
        int writes = 0; var result = new ActionRuntime().Run(action, Host() with { WriteClipboard = (_, _) => writes++ });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(31, result.ReturnValue); Assert.Equal(32, writes);
    }

    [Fact]
    public void Clear_history_failure_preserves_the_first_clear_and_is_not_replayed()
    {
        var cause = new IOException("history unavailable"); var calls = new List<string>();
        var result = Run("qk.Clipboard.Clear(true);", Host() with { WriteClipboard = (request, _) => { calls.Add(request.Type); if (request.Type == "clearHistory") throw cause; } });
        Assert.Equal(new[] { "clear", "clearHistory" }, calls); var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException);
        Assert.Equal("Clipboard.Clear", error.OperationId); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void Disposed_image_arguments_keep_their_reference_code_at_the_clipboard_boundary()
    {
        var result = Run("var image=qk.Clipboard.GetImage()!;image.Dispose();qk.Clipboard.SetImage(image);", Host() with { ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()) });
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(ActionErrorCode.ImageRefDisposed, error.Code); Assert.Equal("Clipboard.SetImage", error.OperationId);
    }

    [Fact]
    public void Simultaneous_host_failure_and_stop_bypasses_user_catch_and_keeps_finally()
    {
        bool stopped = false;
        var action = ActionScriptTests.Script("void Main(){try{qk.Clipboard.GetText();}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"cleanup\");}}");
        var result = new ActionRuntime().Run(action, Host() with { IsCancelled = () => stopped, ReadClipboard = (_, _) => { stopped = true; throw new IOException(); } });
        Assert.True(result.Cancelled); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Whole_action_stop_from_a_lazy_argument_is_not_wrapped_as_a_clipboard_error()
    {
        var action = ActionScriptTests.Script("void Main(){try{qk.Clipboard.SetFiles(new[]{\"path\"}.Select(path=>{qk.Actions.CallSubprogram(\"public\");return path;}));}finally{qk.Log(\"cleanup\");}}");
        var sub = ActionScriptSubprogramTests.Sub(ActionStepGroupTests.Stop(force: true)); int writes = 0;
        var result = new ActionRuntime().Run(action, Host() with { WriteClipboard = (_, _) => writes++ }, ActionScriptSubprogramTests.Doc(action, sub));
        Assert.True(result.Completed, result.Failure?.Error); Assert.True(result.ForceStopped); Assert.Equal("group-return", result.ReturnValue); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message); Assert.Equal(0, writes);
    }
}
