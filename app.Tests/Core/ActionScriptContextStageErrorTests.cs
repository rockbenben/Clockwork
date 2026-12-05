using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptContextStageErrorTests
{
    private sealed class FaultyTuple(Exception failure) : ITuple
    {
        public int Length => throw failure;
        public object? this[int index] => throw failure;
    }
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null) => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host());

    [Theory] [InlineData("Title")] [InlineData("Process")]
    public void Closed_retained_window_properties_keep_the_member_and_reference_diagnostic(string member)
    {
        bool live = true; var snapshot = new ActionScriptWindowSnapshot(123, "captured title", "notepad", () => live);
        var host = Host() with { Invocation = new() { ScriptOrigin = new(ActiveWindow: snapshot) }, ScriptLog = _ => live = false };
        var result = Run("string Main(){var window=qk.Context.ActiveWindow;qk.Log(\"close\");return window." + member + ";}", host);
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException);
        Assert.Equal(ActionErrorCode.WindowNotFound, error.Code); Assert.Equal("Win." + member, error.OperationId); Assert.IsType<ActionScriptException>(error.InnerException);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Finished_window_properties_report_invalid_reference_instead_of_reentering_finished_execution(bool process)
    {
        var execution = new ActionScriptExecution(new(), Host() with { Invocation = new() { ScriptOrigin = new(ActiveWindow: new(123, "title", "notepad", () => true)) } });
        var window = execution.Api.Context.ActiveWindow!; execution.Finish();
        var error = Assert.Throws<ActionApiException>(() => { if (process) _ = window.Process; else _ = window.Title; });
        Assert.Equal(ActionErrorCode.WindowRefInvalid, error.Code); Assert.Equal(process ? "Win.Process" : "Win.Title", error.OperationId);
        Assert.Null(execution.Api.Context.ActiveWindow);
    }

    [Fact]
    public void Missing_mouse_context_is_a_typed_property_error_and_does_not_fabricate_a_point()
    {
        var result = Run("object Main(){\n    return qk.Context.Mouse;\n}");
        var diagnostic = result.Failure!.ScriptError!; var error = Assert.IsType<ActionApiException>(diagnostic.InnerException);
        Assert.Equal(ActionErrorCode.HostUnavailable, error.Code); Assert.Equal("Ctx.Mouse", error.OperationId); Assert.Equal(2, diagnostic.Line); Assert.Equal(12, diagnostic.Column);
    }

    [Theory] [InlineData("Title", "captured title")] [InlineData("Process", "notepad")]
    public void Stopped_finally_can_still_read_captured_window_properties_within_its_cleanup_budget(string member, string value)
    {
        var host = Host() with { Invocation = new() { ScriptOrigin = new(ActiveWindow: new(123, "captured title", "notepad", () => true)) }, Wait = _ => false };
        var result = Run("void Main(){var window=qk.Context.ActiveWindow;try{qk.Wait(1);}finally{qk.Log(window." + member + ");}}", host);
        Assert.True(result.Cancelled); Assert.False(result.Events.Single().CleanupFailed); Assert.Equal(value, Assert.Single(result.ScriptLogs).Message);
    }

    [Theory] [InlineData(ActionEntrySource.Hotkey)] [InlineData(ActionEntrySource.Gesture)] [InlineData(ActionEntrySource.Startup)]
    public void Noninteractive_missing_required_input_uses_input_missing_without_entering_main_or_prompting(ActionEntrySource source)
    {
        const string script = "string Main(string required){qk.Log(\"entered\");return required;}";
        var parameter = ActionScriptCompiler.Analyze(script).Single(); int prompts = 0;
        var result = Run(script, Host() with { Invocation = new(source), ReadScriptParameters = (_, _) => { prompts++; throw new IOException("must not prompt"); } });
        var error = result.Failure!.ScriptError!; Assert.Equal(ActionScriptStage.Parameters, error.Stage); Assert.Equal(ActionErrorCode.InputMissing.Value, error.Code); Assert.Equal("input", error.OperationId);
        Assert.Equal(parameter.Line, error.Line); Assert.Equal(parameter.Column, error.Column); Assert.Empty(result.ScriptLogs); Assert.Equal(0, prompts);
    }

    [Fact]
    public void Interactive_empty_required_input_is_an_invalid_supplied_value_not_an_absent_noninteractive_argument()
    {
        var result = Run("string Main(string text)=>text;", Host() with { Invocation = new(ActionEntrySource.Preview), ReadScriptParameters = (_, _) => new Dictionary<string, object?> { ["text"] = " " } });
        var error = result.Failure!.ScriptError!; Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("input", error.OperationId); Assert.Equal(ActionScriptStage.Parameters, error.Stage);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Missing_parameter_host_and_unrecognized_receipt_keys_are_located_in_input(bool extraKey)
    {
        var host = Host() with { Invocation = new(ActionEntrySource.Panel), ReadScriptParameters = extraKey ? (_, _) => new Dictionary<string, object?> { ["wrong"] = "text" } : null };
        var result = Run("string Main(string text)=>text;", host); var error = result.Failure!.ScriptError!;
        Assert.Equal(extraKey ? "INVALID_ARGUMENT" : "HOST_UNAVAILABLE", error.Code); Assert.Equal("input", error.OperationId); Assert.Equal(ActionScriptStage.Parameters, error.Stage);
    }

    [Fact]
    public void Parameter_host_failure_is_not_replayed_and_preserves_the_actual_cause()
    {
        var cause = new IOException("parameter host failure"); int calls = 0;
        var result = Run("void Main(string text){qk.Log(\"entered\");}", Host() with { Invocation = new(ActionEntrySource.Panel), ReadScriptParameters = (_, _) => { calls++; throw cause; } });
        var error = result.Failure!.ScriptError!; Assert.Equal("HOST_FAILED", error.Code); Assert.Equal("input", error.OperationId); Assert.Equal(ActionScriptStage.Parameters, error.Stage); Assert.Same(cause, error.InnerException);
        Assert.Equal(1, calls); Assert.Empty(result.ScriptLogs);
    }

    [Fact]
    public void A_declared_parameter_failure_keeps_its_code_detail_and_field_coordinates()
    {
        var cause = new ActionScriptException(ActionScriptStage.Parameters, 2, 11, "INVALID_ARGUMENT", "declared failure") { Detail = "field detail", OperationId = "input" };
        var result = Run("void Main(string text){}", Host() with { Invocation = new(ActionEntrySource.Panel), ReadScriptParameters = (_, _) => throw cause });
        var error = result.Failure!.ScriptError!; Assert.Equal("input", error.OperationId); Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("field detail", error.Detail); Assert.Equal(2, error.Line); Assert.Equal(11, error.Column); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void A_declared_api_failure_in_the_parameter_host_keeps_its_code_and_inner_operation()
    {
        var cause = new ActionApiException("HOST_UNAVAILABLE", "original.member", "declared failure", "host detail");
        var result = Run("void Main(string text){}", Host() with { Invocation = new(ActionEntrySource.Panel), ReadScriptParameters = (_, _) => throw cause });
        var error = result.Failure!.ScriptError!; Assert.Equal(ActionScriptStage.Parameters, error.Stage); Assert.Equal("input", error.OperationId); Assert.Equal("HOST_UNAVAILABLE", error.Code); Assert.Equal("host detail", error.Detail); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void Parameter_form_cancellation_does_not_enter_main_or_create_an_input_error()
    {
        var result = Run("void Main(string text){qk.Log(\"entered\");}", Host() with { Invocation = new(ActionEntrySource.Preview), ReadScriptParameters = (_, _) => null });
        Assert.True(result.Cancelled); Assert.Null(result.Failure?.ScriptError); Assert.Empty(result.ScriptLogs);
    }

    [Fact]
    public void Noninteractive_default_and_reserved_raw_input_do_not_become_missing_arguments()
    {
        var result = Run("string Main(int count=5,string quicker_in_param=\"\")=>count+\"|\"+quicker_in_param;", Host() with { Invocation = new(ActionEntrySource.Hotkey), ReadScriptParameters = (_, _) => throw new IOException("must not prompt") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("5|", result.ReturnValue);
    }

    [Theory] [InlineData("int count", "not a number", typeof(FormatException))] [InlineData("int[] ids", "[", typeof(JsonException))]
    public void Parameter_parsing_keeps_input_metadata_and_the_original_conversion_exception(string declaration, string text, Type cause)
    {
        var parameter = ActionScriptCompiler.Analyze("void Main(" + declaration + "){}").Single();
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptInputs.Parse(parameter, text));
        Assert.Equal("input", error.OperationId); Assert.IsType(cause, error.InnerException); Assert.Equal(parameter.Column, error.Column);
    }

    [Theory] [InlineData("void Main(){\n    var x=;\n}", ActionScriptStage.Parse)] [InlineData("void Main(){\n    MissingType value;\n}", ActionScriptStage.Compile)]
    public void Parse_and_compile_preparation_keep_run_metadata_and_original_source_coordinates(string source, ActionScriptStage stage)
    {
        var direct = Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.Analyze(source)); Assert.Equal("run", direct.OperationId); Assert.Equal(stage, direct.Stage); Assert.Equal(2, direct.Line);
        var result = Run(source); var error = result.Failure!.ScriptError!; Assert.Equal("run", error.OperationId); Assert.Equal(stage, error.Stage); Assert.Equal(direct.Column, error.Column);
    }

    [Theory] [InlineData("new object()", "CODEC_UNSUPPORTED")] [InlineData("new int[10001]", "LIMIT_EXCEEDED")]
    public void Return_codec_errors_keep_return_metadata_through_source_relocation(string expression, string code)
    {
        var result = Run("object Main(){\n    return " + expression + ";\n}"); var error = result.Failure!.ScriptError!;
        Assert.Equal(ActionScriptStage.Output, error.Stage); Assert.Equal(code, error.Code); Assert.Equal("return", error.OperationId); Assert.Equal(2, error.Line);
        var original = Assert.IsType<ActionScriptException>(error.InnerException); Assert.Equal("return", original.OperationId);
    }

    [Fact]
    public void A_property_failure_while_encoding_context_keeps_separate_return_and_property_causes()
    {
        var result = Run("object Main(){\n    return qk.Context;\n}"); var error = result.Failure!.ScriptError!;
        Assert.Equal(ActionScriptStage.Output, error.Stage); Assert.Equal("HOST_UNAVAILABLE", error.Code); Assert.Equal("return", error.OperationId); Assert.Equal(2, error.Line);
        var conversion = Assert.IsType<ActionScriptException>(error.InnerException); Assert.Equal("return", conversion.OperationId);
        Assert.Equal("Ctx.Mouse", Assert.IsType<ActionApiException>(conversion.InnerException).OperationId);
    }

    [Fact]
    public void Unexpected_conversion_failures_keep_the_cause_and_return_boundary()
    {
        var cause = new IOException("tuple failure");
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptOutput.Encode(new FaultyTuple(cause)));
        Assert.Equal(ActionScriptStage.Output, error.Stage); Assert.Equal("CODEC_UNSUPPORTED", error.Code); Assert.Equal("return", error.OperationId); Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void Api_failure_during_conversion_preserves_detail_and_inner_operation()
    {
        var cause = new ActionApiException("INVALID_ARGUMENT", "original.member", "failure", "kept detail");
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptOutput.Encode(new FaultyTuple(cause)));
        Assert.Equal("return", error.OperationId); Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("kept detail", error.Detail); Assert.Same(cause, error.InnerException);
    }

    [Theory] [InlineData("stop")] [InlineData("exit")] [InlineData("cancel")]
    public void Return_conversion_does_not_wrap_control_signals(string signal)
    {
        Exception cause = signal switch { "stop" => new ActionScriptStopped(), "exit" => new ActionScriptExit(), _ => new OperationCanceledException() };
        Assert.Same(cause, Record.Exception(() => ActionScriptOutput.Encode(new FaultyTuple(cause))));
    }

    [Fact]
    public void Ordinary_user_dotnet_errors_are_not_relabelled_as_preparation_or_return()
    {
        var result = Run("object Main(){\n    throw new IOException(\"user body\");\n}"); var error = result.Failure!.ScriptError!;
        Assert.Equal(ActionScriptStage.Runtime, error.Stage); Assert.Equal("RUNTIME_ERROR", error.Code); Assert.Null(error.OperationId); Assert.Equal(2, error.Line);
    }
}
