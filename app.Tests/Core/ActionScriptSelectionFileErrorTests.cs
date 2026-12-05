using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionScriptSelectionFileErrorTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    private static ActionFlowResult Run(string body, ActionFlowHost host) => new ActionRuntime().Run(ActionScriptTests.Script("void Main(){\n    " + body + "\n}"), host);

    [Theory]
    [InlineData("Selection.GetText", "qk.Selection.GetText();", "SELECTION_FAILED")]
    [InlineData("Selection.GetFiles", "qk.Selection.GetFiles();", "SELECTION_FAILED")]
    [InlineData("Files.GetExplorerPath", "qk.Files.GetExplorerPath();", "FILE_FAILED")]
    [InlineData("Files.SetExplorerPath", "qk.Files.SetExplorerPath(@\"C:\\folder\");", "FILE_FAILED")]
    public void Every_exposed_member_preserves_host_cause_operation_and_precise_source(string operation, string body, string code)
    {
        var cause = new IOException("injected host failure");
        var result = Run(body, Host() with { ReadScriptSelectionText = (_, _, _, _) => throw cause, SelectFiles = (_, _) => throw cause, ExplorerPath = (_, _) => throw cause });
        var diagnostic = result.Failure!.ScriptError!; Assert.Equal(code, diagnostic.Code); Assert.Equal(operation, diagnostic.OperationId); Assert.Equal(2, diagnostic.Line); Assert.Equal(5, diagnostic.Column);
        Assert.Same(cause, Assert.IsType<ActionApiException>(diagnostic.InnerException).InnerException);
    }

    [Theory]
    [InlineData("Selection.GetText", "qk.Selection.GetText();")]
    [InlineData("Selection.GetFiles", "qk.Selection.GetFiles();")]
    [InlineData("Files.GetExplorerPath", "qk.Files.GetExplorerPath();")]
    [InlineData("Files.SetExplorerPath", "qk.Files.SetExplorerPath(@\"C:\\folder\");")]
    public void Missing_capabilities_are_typed_and_located(string operation, string body)
    {
        var result = Run(body, Host()); var error = result.Failure!.ScriptError!;
        Assert.Equal("HOST_UNAVAILABLE", error.Code); Assert.Equal(operation, error.OperationId); Assert.IsType<ActionApiException>(error.InnerException);
    }

    [Theory]
    [InlineData("qk.Selection.GetText(-1);", "Selection.GetText")]
    [InlineData("qk.Selection.GetText(format:\"unsupported\");", "Selection.GetText")]
    [InlineData("qk.Files.SetExplorerPath(null!);", "Files.SetExplorerPath")]
    [InlineData("qk.Files.SetExplorerPath(\"\");", "Files.SetExplorerPath")]
    public void Invalid_arguments_fail_before_host_delivery(string body, string operation)
    {
        int calls = 0; var result = Run(body, Host() with { ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; }, ExplorerPath = (_, _) => { calls++; return new(true, "", [], ""); } });
        var error = result.Failure!.ScriptError!; Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal(operation, error.OperationId); Assert.Equal(0, calls); Assert.IsType<ActionApiException>(error.InnerException);
    }

    [Theory] [InlineData("INPUT_UNAVAILABLE")] [InlineData("CLIPBOARD_UNAVAILABLE")] [InlineData("SELECTION_UNAVAILABLE")]
    public void Text_selection_retains_explicit_host_codes_and_nested_original_causes(string code)
    {
        var original = new IOException("input creation"); var native = new ActionSelectionException(code, "fixture", original);
        var result = Run("qk.Selection.GetText();", Host() with { ReadScriptSelectionText = (_, _, _, _) => throw native });
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(code, error.Code.Value); Assert.Equal("Selection.GetText", error.OperationId);
        Assert.Same(native, error.InnerException); Assert.Same(original, error.InnerException!.InnerException);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Failed_file_selection_receipts_are_not_converted_to_empty_success(bool explicitCode)
    {
        var cause = new IOException("provider failure");
        var result = Run("qk.Selection.GetFiles();", Host() with { SelectFiles = (_, _) => new(false, [], Error: "provider failure", ErrorCode: explicitCode ? "SELECTION_FAILED" : null) { Cause = cause } });
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(ActionErrorCode.SelectionFailed, error.Code); Assert.Equal("Selection.GetFiles", error.OperationId); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void A_known_empty_native_selection_stays_empty_and_the_composite_failure_message_is_retained()
    {
        var empty = ActionFileSelection.Read(new("getSelection", 200, "Origin", "", 0), () => [], () => throw new InvalidOperationException("must not copy"),
            _ => throw new InvalidOperationException("no metadata"), (_, _) => 0, () => false);
        Assert.False(empty.Success); Assert.Null(empty.Error); Assert.Null(empty.ErrorCode); Assert.Null(empty.Cause);
        var result = new ActionRuntime().Run(ActionScriptTests.Script("string[] Main()=>qk.Selection.GetFiles();"), Host() with { SelectFiles = (_, _) => empty });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("[]", result.ReturnValue);
        var module = ActionSelectedFiles.Result("getSelection", empty); Assert.False(module.Success); Assert.False(string.IsNullOrEmpty(module.Error));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Input_unavailability_is_an_empty_file_result_whether_thrown_or_reported(bool receipt)
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("string[] Main()=>qk.Selection.GetFiles();"), Host() with { SelectFiles = (_, _) => receipt
            ? new(false, [], Error: "input unavailable", ErrorCode: "INPUT_UNAVAILABLE")
            : throw new ActionSelectionException("INPUT_UNAVAILABLE", "input unavailable") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("[]", result.ReturnValue);
    }

    [Theory] [InlineData("FILE_NOT_FOUND")] [InlineData("EXPLORER_NOT_FOUND")]
    public void Explorer_failure_receipts_keep_the_native_code_and_actual_exception(string code)
    {
        var cause = new IOException("native explorer failure");
        var result = Run("qk.Files.SetExplorerPath(@\"C:\\folder\");", Host() with { ExplorerPath = (_, _) => new(false, "", [], "", "native explorer failure", code) { Cause = cause } });
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException); Assert.Equal(code, error.Code.Value); Assert.Equal("Files.SetExplorerPath", error.OperationId); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void A_receipt_without_an_exception_does_not_fabricate_an_original_cause()
    {
        var result = Run("qk.Files.SetExplorerPath(@\"C:\\folder\");", Host() with { ExplorerPath = (_, _) => new(false, "", [], "", "missing", "FILE_NOT_FOUND") });
        Assert.Null(Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException).InnerException);
    }

    [Fact]
    public void Selection_quota_is_shared_catchable_and_saturated()
    {
        var action = ActionScriptTests.Script("int Main(){for(int i=0;i<8;i++){qk.Selection.GetText();qk.Selection.GetFiles();}int blocked=0;for(int i=0;i<3;i++){try{qk.Selection.GetText();}catch(ActionApiException e){if(e.Code!=ActionErrorCode.LimitExceeded||e.OperationId!=\"Selection.GetText\")throw e;blocked++;}}return blocked;}");
        int calls = 0; var result = new ActionRuntime().Run(action, Host() with { ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; }, SelectFiles = (_, _) => { calls++; return new(false, []); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Equal(16, calls);
    }

    [Theory]
    [InlineData("qk.Selection.GetText();", "Selection.GetText")]
    [InlineData("qk.Selection.GetFiles();", "Selection.GetFiles")]
    [InlineData("qk.Files.GetExplorerPath();", "Files.GetExplorerPath")]
    [InlineData("qk.Files.SetExplorerPath(@\"C:\\folder\");", "Files.SetExplorerPath")]
    public void Stopped_finally_is_denied_before_any_new_host_operation(string body, string operation)
    {
        var action = ActionScriptTests.Script("void Main(){try{qk.Wait(1);}finally{" + body + "}}"); int calls = 0;
        var result = new ActionRuntime().Run(action, Host() with { Wait = _ => false, ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; },
            SelectFiles = (_, _) => { calls++; return new(false, []); }, ExplorerPath = (_, _) => { calls++; return new(true, "", [], ""); } });
        Assert.True(result.Cancelled); var error = result.Failure!.ScriptError!; Assert.Equal("CAPABILITY_DENIED", error.Code); Assert.Equal(operation, error.OperationId); Assert.IsType<ActionApiException>(error.InnerException); Assert.Equal(0, calls); Assert.True(result.Events.Single().CleanupFailed);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_during_host_failure_wins_over_the_error_object(bool selection)
    {
        bool stopped = false; var action = ActionScriptTests.Script("void Main(){try{" + (selection ? "qk.Selection.GetText();" : "qk.Files.GetExplorerPath();") + "}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"cleanup\");}}");
        var result = new ActionRuntime().Run(action, Host() with { IsCancelled = () => stopped,
            ReadScriptSelectionText = (_, _, _, _) => { stopped = true; throw new IOException(); }, ExplorerPath = (_, _) => { stopped = true; throw new IOException(); } });
        Assert.True(result.Cancelled); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message);
    }

    [Theory]
    [InlineData("qk.Selection.GetText(format:Format());", "string Format(){qk.Log(\"arg\");return \"text\";}", "Selection.GetText")]
    [InlineData("qk.Files.SetExplorerPath(Directory());", "string Directory(){qk.Log(\"arg\");return @\"C:\\folder\";}", "Files.SetExplorerPath")]
    public void Helper_arguments_do_not_replace_the_new_domains_invocation_position(string call, string helper, string operation)
    {
        var action = ActionScriptTests.Script("void Main(){\n    " + call + "\n}\n" + helper);
        var result = new ActionRuntime().Run(action, Host() with { ReadScriptSelectionText = (_, _, _, _) => throw new IOException(), ExplorerPath = (_, _) => throw new IOException() });
        var error = result.Failure!.ScriptError!; Assert.Equal(operation, error.OperationId); Assert.Equal(2, error.Line); Assert.Equal(5, error.Column); Assert.Equal("arg", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Internal_native_causes_are_not_written_by_default_json_serialization()
    {
        var selection = new ActionSelectedFilesResult(false, [], Error: "failed", ErrorCode: "SELECTION_FAILED") { Cause = new IOException("private") };
        var explorer = new ActionExplorerPathResult(false, "", [], "", "failed", "FILE_FAILED") { Cause = new IOException("private") };
        Assert.DoesNotContain("Cause", System.Text.Json.JsonSerializer.Serialize(selection)); Assert.DoesNotContain("private", System.Text.Json.JsonSerializer.Serialize(explorer));
    }
}
