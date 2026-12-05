using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptImageTests
{
    private static ActionFlowHost Host(Action<ActionClipboardWriteRequest, Func<bool>>? write = null) => new() {
        OpenUrl = _ => { }, ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()), WriteClipboard = write ?? ((_, _) => { }),
    };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null) => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host());
    private static byte[] Pixels(BitmapSource image)
    { var pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels; }
    [Fact]
    public void Clipboard_image_is_detached_and_writes_the_existing_png_and_bitmap_request()
    {
        ActionClipboardWriteRequest? written = null;
        var result = Run("object Main() { using var image=qk.Clipboard.GetImage(); qk.Clipboard.SetImage(image); return new {image.Width,image.Height}; }",
            Host((request, _) => written = request));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("{\"width\":2,\"height\":1}", result.ReturnValue);
        Assert.Equal("image", written!.Type); Assert.False(written.FastMode); Assert.True(written.Image!.IsFrozen);
        Assert.Equal(new byte[] { 10, 20, 30, 128, 200, 150, 100, 255 }, Pixels(written.Image));
    }
    [Fact]
    public void Missing_image_returns_null_and_unreadable_data_reports_the_documented_code_and_line()
    {
        var missing = Run("object Main() => qk.Clipboard.GetImage();", Host() with { ReadClipboardImage = _ => null });
        Assert.True(missing.Completed); Assert.Null(missing.ReturnValue);
        var bad = Run("object Main()\n{\n return qk.Clipboard.GetImage();\n}", Host() with { ReadClipboardImage = _ => new("PNG", [1, 2]) });
        Assert.False(bad.Completed); Assert.Equal("CLIPBOARD_UNAVAILABLE", bad.Failure!.ScriptError!.Code); Assert.Equal(3, bad.Failure.ScriptError.Line);
    }
    [Fact]
    public void Crop_rotate_grayscale_and_invert_return_new_pixels_without_changing_the_original()
    {
        var writes = new List<BitmapSource>();
        var result = Run("void Main() { using var image=qk.Clipboard.GetImage(); using var crop=image.Crop(new Rect(1,0,1,1)); using var rotated=image.Rotate(90); using var gray=image.Grayscale(); using var inverted=image.Invert(); qk.Clipboard.SetImage(crop); qk.Clipboard.SetImage(rotated); qk.Clipboard.SetImage(gray); qk.Clipboard.SetImage(inverted); qk.Clipboard.SetImage(image); }",
            Host((request, _) => writes.Add(request.Image!)));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(5, writes.Count);
        Assert.Equal(new byte[] { 200, 150, 100, 255 }, Pixels(writes[0]));
        Assert.Equal(1, writes[1].PixelWidth); Assert.Equal(2, writes[1].PixelHeight); Assert.Equal(Pixels(writes[4]), Pixels(writes[1]));
        Assert.Equal(new byte[] { 22, 22, 22, 128, 141, 141, 141, 255 }, Pixels(writes[2]));
        Assert.Equal(new byte[] { 245, 235, 225, 128, 55, 105, 155, 255 }, Pixels(writes[3]));
        Assert.Equal(new byte[] { 10, 20, 30, 128, 200, 150, 100, 255 }, Pixels(writes[4]));
    }
    [Fact]
    public void Resize_and_scale_use_pixel_dimensions_and_keep_a_minimum_of_one_pixel()
    {
        var result = Run("object Main() { using var image=qk.Clipboard.GetImage(); using var a=image.Resize(4); using var b=image.Resize(3,5); using var c=image.Scale(0.01); using var d=image.Rotate(-90); return new[]{a.Width,a.Height,b.Width,b.Height,c.Width,c.Height,d.Width,d.Height}; }");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("[4,2,3,5,1,1,1,2]", result.ReturnValue);
    }
    [Theory] [InlineData("png", 0, true)] [InlineData("jpg", 90, true)] [InlineData("bmp", 101, true)]
    [InlineData("jpeg", 90, false)] [InlineData("jpg", 0, false)] [InlineData("jpg", 101, false)]
    public void Encoding_has_exact_formats_and_jpeg_only_quality_validation(string format, int quality, bool success)
    {
        var result = Run("string Main() { using var image=qk.Clipboard.GetImage(); return image.ToBase64(true, \"" + format + "\", " + quality + "); }");
        Assert.Equal(success, result.Completed);
        if (!success) { Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); return; }
        string uri = Assert.IsType<string>(result.ReturnValue); Assert.StartsWith("data:image/" + (format == "jpg" ? "jpeg" : format) + ";base64,", uri);
        using var stream = new MemoryStream(Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]));
        var decoded = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(2, decoded.PixelWidth); Assert.Equal(1, decoded.PixelHeight);
    }
    [Theory] [InlineData("image.Crop(new Rect(-1,0,1,1))", "INVALID_ARGUMENT")]
    [InlineData("image.Crop(new Rect(1,0,2,1))", "INVALID_ARGUMENT")]
    [InlineData("image.Crop(new Rect(int.MaxValue,0,int.MaxValue,1))", "INVALID_ARGUMENT")]
    [InlineData("image.Resize(0)", "INVALID_ARGUMENT")] [InlineData("image.Rotate(45)", "INVALID_ARGUMENT")]
    [InlineData("image.Scale(double.NaN)", "INVALID_ARGUMENT")] [InlineData("image.Scale(0)", "INVALID_ARGUMENT")]
    [InlineData("image.Resize(32769,1)", "LIMIT_EXCEEDED")] [InlineData("image.Resize(10000,5000)", "LIMIT_EXCEEDED")]
    public void Invalid_geometry_and_dimensions_fail_before_allocating(string expression, string code)
    {
        var result = Run("void Main()\n{\n using var image=qk.Clipboard.GetImage();\n " + expression + ";\n}");
        Assert.False(result.Completed); Assert.Equal(code, result.Failure!.ScriptError!.Code); Assert.Equal(4, result.Failure.ScriptError.Line);
    }
    [Fact]
    public void Header_dimension_guard_runs_before_decoding_clipboard_pixels()
    {
        byte[] data = ActionClipboardImageTests.Png(); BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), 32769);
        var result = Run("object Main() => qk.Clipboard.GetImage();", Host() with { ReadClipboardImage = _ => new("PNG", data) });
        Assert.False(result.Completed); Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Disposing_releases_a_live_slot_and_double_dispose_is_harmless()
    {
        var result = Run("int Main() { using var image=qk.Clipboard.GetImage(); var list=new List<Img>(); for(int i=0;i<31;i++) list.Add(image.Rotate(0)); list[0].Dispose(); list[0].Dispose(); using var next=image.Rotate(0); return next.Width; }");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.ReturnValue);
        result = Run("int Main() { var image=qk.Clipboard.GetImage(); image.Dispose(); return image.Width; }");
        Assert.False(result.Completed); Assert.Equal("IMAGE_REF_DISPOSED", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Live_image_limit_and_total_creation_limit_are_independent()
    {
        var live = Run("void Main() { using var image=qk.Clipboard.GetImage(); var list=new List<Img>(); for(int i=0;i<32;i++) list.Add(image.Rotate(0)); }");
        Assert.False(live.Completed); Assert.Equal("LIMIT_EXCEEDED", live.Failure!.ScriptError!.Code);
        var total = Run("void Main() { using var image=qk.Clipboard.GetImage(); for(int i=0;i<1024;i++) { using var next=image.Rotate(0); } }");
        Assert.False(total.Completed); Assert.Equal("LIMIT_EXCEEDED", total.Failure!.ScriptError!.Code);
        var exact = Run("void Main() { using var image=qk.Clipboard.GetImage(); for(int i=0;i<1023;i++) { using var next=image.Rotate(0); } }");
        Assert.True(exact.Completed, exact.Failure?.Error);
    }
    [Fact]
    public void Handles_cannot_cross_runs_or_escape_as_outputs_and_finish_releases_all_pixels()
    {
        var first = new ActionScriptExecution(new(), Host()); var image = first.Api.Clipboard.GetImage()!;
        var other = new ActionScriptExecution(new(), Host());
        var invalid = Assert.Throws<ActionApiException>(() => other.Api.Clipboard.SetImage(image));
        Assert.Equal(ActionErrorCode.ImageRefInvalid, invalid.Code); Assert.Equal("Clipboard.SetImage", invalid.OperationId);
        first.Images.Finish(); Assert.Null(image.Pixels);
        var retired = Assert.Throws<ActionApiException>(() => _ = image.Width);
        Assert.Equal(ActionErrorCode.ImageRefInvalid, retired.Code); Assert.Equal("Img.Width", retired.OperationId);
        var result = Run("object Main() => qk.Clipboard.GetImage();");
        Assert.False(result.Completed); Assert.Equal("CODEC_UNSUPPORTED", result.Failure!.ScriptError!.Code);
        result = Run("object Main() => new Rect(1,2,3,4);"); Assert.True(result.Completed); Assert.Equal("{\"x\":1,\"y\":2,\"width\":3,\"height\":4}", result.ReturnValue);
    }
    [Fact]
    public void Encoding_buffer_allows_header_rewrites_and_rejects_limits_before_allocation()
    {
        var execution = new ActionScriptExecution(new(), Host());
        using var buffer = new Img.EncodedBuffer(execution);
        buffer.Write([1, 2, 3]); buffer.Position = 0; buffer.WriteByte(9); Assert.Equal(new byte[] { 9, 2, 3 }, buffer.ToArray());
        buffer.Position = 256L * 1024 * 1024;
        Assert.Equal("LIMIT_EXCEEDED", Assert.Throws<ActionScriptException>(() => buffer.WriteByte(0)).Code); Assert.Equal(3, buffer.Length);
        Assert.Equal("LIMIT_EXCEEDED", Assert.Throws<ActionScriptException>(() => buffer.SetLength(256L * 1024 * 1024 + 1)).Code);
        execution.Images.Finish();
    }
    [Fact]
    public void Failed_image_preparation_releases_its_reserved_slot_and_pixels_keep_source_dpi()
    {
        var execution = new ActionScriptExecution(new(), Host());
        for (int i = 0; i < 40; i++)
            Assert.Throws<InvalidDataException>(() => execution.Images.Create(2, 1, () => throw new InvalidDataException()));
        var frame = BitmapSource.Create(2, 1, 144, 192, System.Windows.Media.PixelFormats.Bgra32, null, new byte[8], 8); frame.Freeze();
        var image = execution.Images.Create(2, 1, () => frame);
        Assert.Equal(144, image.Pixels!.DpiX); Assert.Equal(192, image.Pixels.DpiY);
        execution.Images.Finish(); Assert.Null(image.Pixels);
    }
    [Fact]
    public void Stopped_cleanup_can_get_set_and_dispose_images_but_cannot_transform_them()
    {
        int writes = 0;
        var host = Host((_, cancelled) => { Assert.False(cancelled()); writes++; }) with { Wait = _ => false };
        var result = Run("void Main() { try { qk.Wait(10); } finally { using var image=qk.Clipboard.GetImage(); qk.Clipboard.SetImage(image); } }", host);
        Assert.True(result.Cancelled); Assert.False(result.Events.Single().CleanupFailed); Assert.Equal(1, writes);
        result = Run("void Main() { using var image=qk.Clipboard.GetImage(); try { qk.Wait(10); } finally { image.Invert(); } }", host);
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code);
    }
}
