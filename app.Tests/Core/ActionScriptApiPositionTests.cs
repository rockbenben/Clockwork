using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptApiPositionTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null) => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host());
    [Theory]
    [InlineData("void Main(){\n    qk.Clipboard.SetFiles(new[]{\"path\"}.Select(path=>{\n        qk.Log(\"argument\");\n        return path;\n    }));\n}", "Clipboard.SetFiles")]
    [InlineData("public static void Main(){\n    qk.Clipboard.SetFiles(Paths());\n}\nprivate static string[] Paths(){\n    qk.Log(\"argument\");\n    return Array.Empty<string>();\n}", "Clipboard.SetFiles")]
    [InlineData("public\nstatic\nvoid Main(){\n    qk.Clipboard.SetFiles(Paths());\n}\nprivate\nstatic\nstring[] Paths(){\n    qk.Log(\"argument\");\n    return Array.Empty<string>();\n}", "Clipboard.SetFiles")]
    [InlineData("void Main(){\n    qk.Actions.Call(Target());\n}\nstring Target(){\n    qk.Log(\"argument\");\n    return \"missing\";\n}", "Actions.Call")]
    public void Typed_api_errors_use_the_invocation_point_across_argument_evaluation(string source, string operation)
    {
        foreach (bool debugging in new[] { false, true })
        {
        var action = ActionScriptTests.Script(source); using var debug = new ActionScriptDebugSession(action.Id, source);
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, ScriptDebug = debugging ? debug : null, WriteClipboard = (_, _) => throw new IOException("injected") });
        Assert.False(result.Completed); var error = result.Failure!.ScriptError!;
        int offset = source.IndexOf("qk." + operation, StringComparison.Ordinal);
        Assert.Equal(operation, error.OperationId); Assert.Equal(source[..offset].Count(character => character == '\n') + 1, error.Line); Assert.Equal(offset - source.LastIndexOf('\n', offset), error.Column);
        Assert.IsType<ActionApiException>(error.InnerException);
        }
    }

    [Fact]
    public void Receiver_and_named_arguments_are_evaluated_once_in_the_original_written_order()
    {
        const string source = "void Main(){\n    Receiver().SetHtml(text: Value(\"plain\",\"plain\"),html: Value(\"html\",\"<b>x</b>\"));\n}\nActionScriptClipboard Receiver(){qk.Log(\"receiver\");return qk.Clipboard;}\nstring Value(string label,string value){qk.Log(label);return value;}";
        ActionClipboardWriteRequest? written = null; int calls = 0;
        var result = Run(source, Host() with { WriteClipboard = (request, _) => { calls++; written = request; throw new IOException("injected"); } });
        Assert.True(calls > 0, result.Failure?.Error);
        Assert.Equal(new[] { "receiver", "plain", "html" }, result.ScriptLogs.Select(log => log.Message)); Assert.Equal(1, calls);
        Assert.Equal("plain", written!.Text); Assert.Equal("<b>x</b>", written.Html);
        Assert.Equal(2, result.Failure!.ScriptError!.Line); Assert.Equal(5, result.Failure.ScriptError.Column);
    }

    [Fact]
    public void Api_aliases_and_null_conditionals_keep_short_circuit_and_argument_evaluation()
    {
        const string source = "void Main(){\n    ActionScriptClipboard? cb=null;\n    cb?.SetText(Text());\n    cb=qk.Clipboard;\n    cb?.SetText(Text());\n}\nstring Text(){qk.Log(\"argument\");return \"text\";}";
        int calls = 0; var result = Run(source, Host() with { WriteClipboard = (_, _) => { calls++; throw new IOException("injected"); } });
        Assert.Equal("argument", Assert.Single(result.ScriptLogs).Message); Assert.Equal(1, calls);
        Assert.Equal(5, result.Failure!.ScriptError!.Line); Assert.Equal(8, result.Failure.ScriptError.Column);
    }

    [Fact]
    public void Ref_struct_arguments_remain_valid_without_lambda_capture()
    {
        const string source = "void Main(){Span<byte> bytes=stackalloc byte[]{1,2,3};qk.Clipboard.Set(\"custom\",bytes.ToArray());bytes[0]=9;}";
        ActionClipboardWriteRequest? written = null; var result = Run(source, Host() with { WriteClipboard = (request, _) => written = request });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new byte[] { 1, 2, 3 }, written!.Bytes);
    }

    [Fact]
    public void An_argument_api_failure_keeps_the_inner_operation_point_before_the_outer_api_is_entered()
    {
        const string source = "void Main(){\n    qk.Clipboard.SetText(\n        qk.Actions.Call(Target()) as string ?? \"fallback\");\n}\nstring Target(){qk.Log(\"argument\");return \"missing\";}";
        int writes = 0; var result = Run(source, Host() with { WriteClipboard = (_, _) => writes++ });
        Assert.Equal(0, writes); var error = result.Failure!.ScriptError!; Assert.Equal("Actions.Call", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(9, error.Column);
    }

    [Fact]
    public void Lazy_nested_failures_keep_distinct_outer_and_inner_api_locations()
    {
        const string source = "void Main(){\n    qk.Clipboard.SetFiles(new[]{\"path\"}.Select(path=>{\n        qk.Log(\"argument\");\n        qk.Actions.Call(\"missing\");\n        return path;\n    }));\n}";
        var result = Run(source); var outer = result.Failure!.ScriptError!; Assert.Equal("Clipboard.SetFiles", outer.OperationId); Assert.Equal(2, outer.Line); Assert.Equal(5, outer.Column);
        var inner = Assert.IsType<ActionApiException>(Assert.IsType<ActionApiException>(outer.InnerException).InnerException);
        Assert.Equal("Actions.Call", inner.OperationId); Assert.Equal((4, 9), inner.SourcePosition);
    }

    [Fact]
    public void Catch_rethrow_and_finally_do_not_replace_the_original_api_position()
    {
        const string source = "void Main(){\n    try{\n        qk.Actions.Call(Target());\n    }catch(ActionApiException error){\n        qk.Log(\"caught\");\n        throw error;\n    }finally{qk.Log(\"finally\");}\n}\nstring Target(){return \"missing\";}";
        var result = Run(source); Assert.Equal(new[] { "caught", "finally" }, result.ScriptLogs.Select(log => log.Message));
        Assert.Equal(3, result.Failure!.ScriptError!.Line); Assert.Equal(9, result.Failure.ScriptError.Column);
    }

    [Fact]
    public void Several_api_calls_in_one_expression_retain_the_failing_invocations_column()
    {
        const string source = "string Main()=>qk.Actions.Info(\"missing\")?.Title ?? qk.Clipboard.GetText();";
        var result = Run(source, Host() with { ReadClipboard = (_, _) => throw new IOException("injected") });
        Assert.Equal("Clipboard.GetText", result.Failure!.ScriptError!.OperationId); Assert.Equal(1, result.Failure.ScriptError.Line); Assert.Equal(source.IndexOf("qk.Clipboard", StringComparison.Ordinal) + 1, result.Failure.ScriptError.Column);
    }

    [Fact]
    public void Non_api_argument_exceptions_are_not_relabelled_as_a_call_that_never_ran()
    {
        const string source = "void Main(){\n    qk.Clipboard.SetText(Text());\n}\nstring Text(){\n    qk.Log(\"argument\");\n    throw new InvalidOperationException(\"argument failure\");\n}";
        int calls = 0; var result = Run(source, Host() with { WriteClipboard = (_, _) => calls++ });
        Assert.Equal(0, calls); var error = result.Failure!.ScriptError!; Assert.Equal("RUNTIME_ERROR", error.Code); Assert.Null(error.OperationId); Assert.Equal(6, error.Line);
    }

    [Fact]
    public void Quoted_expression_tree_method_identity_and_arguments_are_preserved()
    {
        const string source = "object Main(){System.Linq.Expressions.Expression<Func<string?>> tree=()=>qk.Clipboard.GetText();var call=(System.Linq.Expressions.MethodCallExpression)tree.Body;return new{Method=call.Method.Name,Count=call.Arguments.Count,Value=tree.Compile().Invoke()};}";
        var result = Run(source, Host() with { ReadClipboard = (_, _) => new(Encoding.Unicode.GetBytes("value\0")) });
        Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal("GetText", json.RootElement.GetProperty("method").GetString()); Assert.Equal(0, json.RootElement.GetProperty("count").GetInt32()); Assert.Equal("value", json.RootElement.GetProperty("value").GetString());
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Indirect_delegate_and_dynamic_invocations_keep_their_existing_execution_behavior(bool dynamic)
    {
        string source = dynamic ? "string Main(){dynamic api=qk.Clipboard;return api.GetText();}" : "string Main(){Func<string?> read=qk.Clipboard.GetText;return read();}";
        var result = Run(source, Host() with { ReadClipboard = (_, _) => new(Encoding.Unicode.GetBytes("value\0")) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("value", result.ReturnValue);
    }

    [Fact]
    public void Generated_forwarders_do_not_rewrite_unrelated_user_methods()
    {
        var result = Run("string Main(){return GetText();} string GetText()=>\"user\";");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("user", result.ReturnValue);
    }

    [Fact]
    public void Chained_non_api_calls_with_the_same_start_span_are_not_rewritten()
    {
        var result = Run("string Main()=>qk.Clipboard.GetText()!.Trim().ToUpperInvariant();", Host() with { ReadClipboard = (_, _) => new(Encoding.Unicode.GetBytes(" value \0")) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("VALUE", result.ReturnValue);
    }
}
