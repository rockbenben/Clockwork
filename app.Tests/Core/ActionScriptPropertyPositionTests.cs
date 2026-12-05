using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptPropertyPositionTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { }, ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()) };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null) => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host());

    [Theory]
    [InlineData("Img", "Width", "IMAGE_REF_DISPOSED")]
    [InlineData("Img", "Height", "IMAGE_REF_DISPOSED")]
    [InlineData("Win", "Title", "WINDOW_NOT_FOUND")]
    [InlineData("Win", "Process", "WINDOW_NOT_FOUND")]
    [InlineData("Ctx", "Mouse", "HOST_UNAVAILABLE")]
    public void Typed_property_failures_keep_the_access_location_after_receiver_helpers(string owner, string member, string code)
    {
        string receiver = owner switch {
            "Img" => "Img Receiver(){var image=qk.Clipboard.GetImage();image.Dispose();qk.Log(\"receiver\");return image;}",
            "Win" => "Win Receiver(){var window=qk.Context.ActiveWindow;qk.Log(\"receiver\");return window;}",
            _ => "Ctx Receiver(){qk.Log(\"receiver\");return qk.Context;}",
        };
        bool live = true; var host = Host() with { Invocation = new() { ScriptOrigin = new(ActiveWindow: new(123, "title", "notepad", () => live)) }, ScriptLog = _ => live = false };
        var result = Run("object Main(){\n    return Receiver()." + member + ";\n}\n" + receiver, host);
        var error = result.Failure!.ScriptError!; Assert.Equal(owner + "." + member, error.OperationId); Assert.Equal(code, error.Code);
        Assert.Equal(2, error.Line); Assert.Equal(12, error.Column); Assert.Equal("receiver", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Anonymous_and_tuple_projections_keep_inferred_names_including_duplicate_tuple_names()
    {
        var result = Run("object Main(){using var image=qk.Clipboard.GetImage();var anonymous=new{image.Width,image.Height};var tuple=(image.Width,image.Height);var duplicate=(image.Width,image.Width);return new{anonymous,W=tuple.Width,H=tuple.Height,First=duplicate.Item1,Second=duplicate.Item2};}");
        Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal(2, json.RootElement.GetProperty("anonymous").GetProperty("width").GetInt32()); Assert.Equal(1, json.RootElement.GetProperty("anonymous").GetProperty("height").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("w").GetInt32()); Assert.Equal(1, json.RootElement.GetProperty("h").GetInt32()); Assert.Equal(2, json.RootElement.GetProperty("first").GetInt32()); Assert.Equal(2, json.RootElement.GetProperty("second").GetInt32());
    }

    [Fact]
    public void Nameof_keeps_property_names_without_evaluating_receivers()
    {
        var result = Run("string Main(){Img image=null!;return nameof(Img.Width)+\"|\"+nameof(image.Height);}");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("Width|Height", result.ReturnValue); Assert.Empty(result.ScriptLogs);
    }

    [Fact]
    public void Quoted_property_expression_trees_keep_the_original_member_identity_and_execution()
    {
        var result = Run("object Main(){using var image=qk.Clipboard.GetImage();System.Linq.Expressions.Expression<Func<int>> tree=()=>image.Width;var member=(System.Linq.Expressions.MemberExpression)tree.Body;return new{member.Member.Name,Original=member.Member.DeclaringType==typeof(Img),Value=tree.Compile().Invoke()};}");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"name\":\"Width\",\"original\":true,\"value\":2}", result.ReturnValue);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Caller_argument_expression_keeps_user_text_or_its_explicit_override(bool explicitText)
    {
        string arguments = "Receiver().Width" + (explicitText ? ",expression:\"explicit\"" : "");
        var result = Run("string Main()=>Capture(" + arguments + ");\nImg Receiver(){qk.Log(\"receiver\");return qk.Clipboard.GetImage();}\nstring Capture(int value,[System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")]string expression=\"\")=>expression;");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(explicitText ? "explicit" : "Receiver().Width", result.ReturnValue); Assert.Equal("receiver", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Null_conditional_property_reads_keep_nullable_values_and_short_circuit()
    {
        var result = Run("object Main(){Img? image=null;var missing=image?.Width;image=qk.Clipboard.GetImage();var width=image?.Width;return new{missing,width};}");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"missing\":null,\"width\":2}", result.ReturnValue);
    }

    [Fact]
    public void Null_conditional_property_failures_keep_the_binding_location()
    {
        var result = Run("int? Main(){\n    var image=qk.Clipboard.GetImage();\n    image.Dispose();\n    return image?.Width;\n}");
        var error = result.Failure!.ScriptError!; Assert.Equal("Img.Width", error.OperationId); Assert.Equal(4, error.Line); Assert.Equal(18, error.Column);
    }

    [Fact]
    public void A_property_failure_in_an_outer_api_argument_keeps_its_inner_point()
    {
        var result = Run("void Main(){\n    qk.Log(Receiver().Width.ToString());\n}\nImg Receiver(){var image=qk.Clipboard.GetImage();image.Dispose();return image;}");
        var error = result.Failure!.ScriptError!; Assert.Equal("Img.Width", error.OperationId); Assert.Equal(2, error.Line); Assert.Equal(12, error.Column); Assert.Empty(result.ScriptLogs);
    }

    [Fact]
    public void Null_receivers_keep_their_ordinary_dotnet_error_without_a_fake_api_member()
    {
        var result = Run("int Main(){Img image=null!;return image.Width;}");
        Assert.Equal("RUNTIME_ERROR", result.Failure!.ScriptError!.Code); Assert.Null(result.Failure.ScriptError.OperationId);
    }

    [Fact]
    public void A_retired_image_from_an_earlier_run_is_an_invalid_reference_not_a_stop_for_the_new_run()
    {
        string key = "cw-property-retired-image-" + Guid.NewGuid().ToString("N");
        try
        {
            var first = new ActionRuntime().Run(ActionScriptTests.Script("void Main(string quicker_in_param=\"\"){AppDomain.CurrentDomain.SetData(quicker_in_param,qk.Clipboard.GetImage());}"), Host(), inputParameter: key);
            Assert.True(first.Completed, first.Failure?.Error);
            var second = new ActionRuntime().Run(ActionScriptTests.Script("int Main(string quicker_in_param=\"\"){\n    return Read(quicker_in_param).Width;\n}\nImg Read(string key){qk.Log(\"receiver\");return (Img)AppDomain.CurrentDomain.GetData(key)!;}"), Host(), inputParameter: key);
            Assert.False(second.Cancelled); var error = second.Failure!.ScriptError!;
            Assert.Equal("IMAGE_REF_INVALID", error.Code); Assert.Equal("Img.Width", error.OperationId); Assert.Equal(2, error.Line); Assert.Equal(12, error.Column);
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Finished_image_properties_keep_the_typed_invalid_reference_diagnostic(bool height)
    {
        var execution = new ActionScriptExecution(new(), Host()); var image = execution.Api.Clipboard.GetImage()!; execution.Finish();
        var error = Assert.Throws<ActionApiException>(() => { if (height) _ = image.Height; else _ = image.Width; });
        Assert.Equal(ActionErrorCode.ImageRefInvalid, error.Code); Assert.Equal(height ? "Img.Height" : "Img.Width", error.OperationId);
    }

    [Fact]
    public void Property_patterns_and_unrelated_width_members_keep_their_existing_behavior()
    {
        var result = Run("object Main(){using var image=qk.Clipboard.GetImage();return new{Match=image is{Width:2,Height:1},Other=new Rect(0,0,7,9).Width};}");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"match\":true,\"other\":7}", result.ReturnValue);
    }
}
