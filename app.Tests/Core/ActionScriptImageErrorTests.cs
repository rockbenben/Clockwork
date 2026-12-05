using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptImageErrorTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { }, ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()) };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null) => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host());

    [Theory]
    [InlineData("Width", "return image.Width;")]
    [InlineData("Height", "return image.Height;")]
    [InlineData("Crop", "return image.Crop(new Rect(0,0,1,1));")]
    [InlineData("Resize", "return image.Resize(1);")]
    [InlineData("Scale", "return image.Scale(1);")]
    [InlineData("Rotate", "return image.Rotate(0);")]
    [InlineData("Grayscale", "return image.Grayscale();")]
    [InlineData("Invert", "return image.Invert();")]
    [InlineData("ToBytes", "return image.ToBytes();")]
    [InlineData("ToBase64", "return image.ToBase64();")]
    public void Disposed_images_report_the_public_member_and_typed_reference_code(string member, string body)
    {
        var result = Run("object Main(){var image=qk.Clipboard.GetImage();image.Dispose();" + body + "}");
        var diagnostic = result.Failure!.ScriptError!; var error = Assert.IsType<ActionApiException>(diagnostic.InnerException);
        Assert.Equal(ActionErrorCode.ImageRefDisposed, error.Code); Assert.Equal("Img." + member, error.OperationId);
        Assert.IsType<ActionScriptException>(error.InnerException);
    }

    [Theory]
    [InlineData("Crop", "image.Crop(new Rect(-1,0,1,1))", "INVALID_ARGUMENT")]
    [InlineData("Resize", "image.Resize(0)", "INVALID_ARGUMENT")]
    [InlineData("Scale", "image.Scale(double.NaN)", "INVALID_ARGUMENT")]
    [InlineData("Rotate", "image.Rotate(45)", "INVALID_ARGUMENT")]
    [InlineData("ToBytes", "image.ToBytes(\"jpeg\")", "INVALID_ARGUMENT")]
    [InlineData("ToBase64", "image.ToBase64(format:\"jpeg\")", "INVALID_ARGUMENT")]
    [InlineData("Resize", "image.Resize(32769)", "LIMIT_EXCEEDED")]
    [InlineData("Scale", "image.Scale(double.MaxValue)", "LIMIT_EXCEEDED")]
    public void Validation_and_dimension_limits_keep_the_callers_member(string member, string expression, string code)
    {
        var result = Run("void Main(){\n    using var image=qk.Clipboard.GetImage();\n    " + expression + ";\n}");
        var diagnostic = result.Failure!.ScriptError!; var error = Assert.IsType<ActionApiException>(diagnostic.InnerException);
        Assert.Equal(code, error.Code.Value); Assert.Equal("Img." + member, error.OperationId); Assert.Equal(3, diagnostic.Line); Assert.Equal(5, diagnostic.Column);
    }

    [Fact]
    public void Internal_resize_for_scale_retains_the_public_scale_operation_at_the_pool_limit()
    {
        var result = Run("string Main(){using var image=qk.Clipboard.GetImage();var images=new List<Img>();for(int i=0;i<31;i++)images.Add(image.Rotate(0));try{image.Scale(1);return \"bad\";}catch(ActionApiException e){if(e.Code!=ActionErrorCode.LimitExceeded)throw e;return e.OperationId;}}");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("Img.Scale", result.ReturnValue);
    }

    [Theory]
    [InlineData("image.Crop(Area());", "Rect Area(){qk.Log(\"argument\");return new Rect(-1,0,1,1);}", "Img.Crop")]
    [InlineData("image.Scale(Factor());", "double Factor(){qk.Log(\"argument\");return 0;}", "Img.Scale")]
    [InlineData("image.ToBase64(format:Format());", "string Format(){qk.Log(\"argument\");return \"bad\";}", "Img.ToBase64")]
    public void Helper_argument_checkpoints_do_not_overwrite_the_img_method_invocation(string call, string helper, string operation)
    {
        var result = Run("void Main(){\n    using var image=qk.Clipboard.GetImage();\n    " + call + "\n}\n" + helper);
        var error = result.Failure!.ScriptError!; Assert.Equal(operation, error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(5, error.Column);
        Assert.Equal("argument", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Receiver_named_arguments_and_null_conditional_preserve_csharp_order_and_single_evaluation()
    {
        var result = Run("void Main(){\n    Img? none=null;none?.ToBase64(format:Format());\n    Receiver().ToBase64(quality:Quality(),format:Format());\n}\nImg Receiver(){qk.Log(\"receiver\");return qk.Clipboard.GetImage();}\nint Quality(){qk.Log(\"quality\");return 90;}\nstring Format(){qk.Log(\"format\");return \"bad\";}");
        Assert.Equal(new[] { "receiver", "quality", "format" }, result.ScriptLogs.Select(log => log.Message));
        var error = result.Failure!.ScriptError!; Assert.Equal("Img.ToBase64", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(5, error.Column);
    }

    [Theory]
    [InlineData("Width", "_ = image.Width;")]
    [InlineData("Height", "_ = image.Height;")]
    [InlineData("Crop", "image.Crop(new Rect(0,0,1,1));")]
    [InlineData("Resize", "image.Resize(1);")]
    [InlineData("Scale", "image.Scale(1);")]
    [InlineData("Rotate", "image.Rotate(0);")]
    [InlineData("Grayscale", "image.Grayscale();")]
    [InlineData("Invert", "image.Invert();")]
    [InlineData("ToBytes", "image.ToBytes();")]
    [InlineData("ToBase64", "image.ToBase64();")]
    public void Stopped_cleanup_denies_new_image_work_with_typed_member_metadata(string member, string body)
    {
        var result = Run("void Main(){using var image=qk.Clipboard.GetImage();try{qk.Wait(1);}finally{" + body + "}}", Host() with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed);
        var error = Assert.IsType<ActionApiException>(result.Failure!.ScriptError!.InnerException);
        Assert.Equal(ActionErrorCode.CapabilityDenied, error.Code); Assert.Equal("Img." + member, error.OperationId);
    }

    [Theory] [InlineData("ToBytes")] [InlineData("ToBase64")] [InlineData("Grayscale")] [InlineData("Dispose")]
    public void Actual_wpf_failures_keep_the_original_exception_and_public_member(string member)
    {
        var execution = new ActionScriptExecution(new(), Host()); var image = execution.Api.Clipboard.GetImage()!;
        var source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, new byte[8], 8);
        image.Pixels = source;
        try
        {
            Exception? failure = null;
            var worker = new Thread(() => failure = Record.Exception(() => {
                switch (member) { case "ToBytes": image.ToBytes(); break; case "ToBase64": image.ToBase64(); break; case "Grayscale": image.Grayscale(); break; default: image.Dispose(); break; }
            })) { IsBackground = true };
            worker.Start(); worker.Join();
            var error = Assert.IsType<ActionApiException>(failure);
            Assert.Equal(member is "ToBytes" or "ToBase64" ? ActionErrorCode.ImageEncodeFailed : ActionErrorCode.HostFailed, error.Code);
            Assert.Equal("Img." + member, error.OperationId);
            Assert.IsType<InvalidOperationException>(error.InnerException);
        }
        finally { source.Freeze(); execution.Images.Finish(); }
    }

    [Fact]
    public void Disposal_remains_idempotent_and_available_during_stopped_using_cleanup()
    {
        var result = Run("void Main(){using var image=qk.Clipboard.GetImage();try{qk.Wait(1);}finally{image.Dispose();image.Dispose();}}", Host() with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.False(result.Events.Single().CleanupFailed); Assert.Null(result.Failure?.ScriptError);
    }
}
