using Clockwork.Core;
using static Clockwork.Tests.Core.ActionScriptSubprogramTests;

namespace Clockwork.Tests.Core;

public class ActionScriptSubprogramImageTests
{
    private static ActionSubprogram Image() => new() { Id = "public", Name = "image", Variables = [new() { Name = "Picture", Type = ActionValueType.Image, IsInput = true, IsOutput = true }] };

    [Fact]
    public void Owned_image_inputs_and_outputs_use_the_existing_core_bitmap_and_script_handle_boundaries()
    {
        var caller = Script("object Main(){using var input=qk.Clipboard.GetImage()!;var r=qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"Picture\"]=input});using var output=(Img)r[\"Picture\"]!;input.Dispose();qk.Clipboard.SetImage(output);return new{output.Width,output.Height};}");
        ActionClipboardWriteRequest? written = null; var result = new ActionRuntime().Run(caller, Host() with { ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()), WriteClipboard = (request, _) => written = request }, Doc(caller, Image()));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"width\":2,\"height\":1}", result.ReturnValue); Assert.True(written!.Image!.IsFrozen);
    }

    [Fact]
    public void Disposed_image_arguments_report_invalid_input_before_public_execution()
    {
        var caller = Script("string Main(){var input=qk.Clipboard.GetImage()!;input.Dispose();try{qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"Picture\"]=input});return \"bad\";}catch(ActionApiException e){return e.Code.Value;}}");
        var result = new ActionRuntime().Run(caller, Host() with { ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()) }, Doc(caller, Image()));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT", result.ReturnValue);
    }

    [Fact]
    public void A_returned_image_handle_is_not_made_serializable_by_the_readonly_dictionary()
    {
        var caller = Script("object Main(){using var input=qk.Clipboard.GetImage()!;return qk.Actions.CallSubprogram(\"public\",new Dictionary<string,object?>{[\"Picture\"]=input});}");
        var result = new ActionRuntime().Run(caller, Host() with { ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()) }, Doc(caller, Image()));
        Assert.False(result.Completed); Assert.Equal("CODEC_UNSUPPORTED", result.Failure!.ScriptError!.Code);
    }
}
