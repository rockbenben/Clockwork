using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionClipboardImageTests
{
    private static ActionProgramStep Read(bool stop = true, bool bind = true)
    {
        var step = ActionModules.Create(ActionClipboardImage.Key); step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        step.Outputs = new() { ["output"] = "image", ["elapsedMs"] = "age" }; if (bind) step.Outputs["isSuccess"] = "ok"; return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() { Variables = [new() { Name = "image", Type = ActionValueType.Image },
        new() { Name = "age", Type = ActionValueType.Integer, DefaultValue = "123" }, new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = steps.ToList() };
    private static ActionFlowHost Host(Func<Func<bool>, ActionClipboardImageData?> read) => new() { OpenUrl = _ => Assert.Fail("pure image test"), ReadClipboardImage = read };
    internal static byte[] Png()
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(ActionClipboardWriteTests.Image())); using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    internal static byte[] Dib(int width = 2, int height = 2, int bits = 24, int header = 40, int compression = 0, int colors = 0)
    {
        int masks = header == 40 && compression == 3 ? 12 : header == 40 && compression == 6 ? 16 : 0;
        int palette = bits <= 8 ? (colors == 0 ? 1 << bits : colors) * (header == 12 ? 3 : 4) : 0;
        int stride = (width * bits + 31) / 32 * 4; byte[] data = new byte[header + masks + palette + stride * Math.Abs(height)];
        I32(data, 0, header);
        if (header == 12) { U16(data, 4, width); U16(data, 6, height); U16(data, 8, 1); U16(data, 10, bits); }
        else { I32(data, 4, width); I32(data, 8, height); U16(data, 12, 1); U16(data, 14, bits); I32(data, 16, compression); I32(data, 32, colors); }
        return data;
    }
    internal static void I32(byte[] data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
    internal static void U16(byte[] data, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), (ushort)value);
    internal static byte[] Pixels(BitmapSource source)
    {
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0); var pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
    }
    [Fact]
    public void Contract_exactly_matches_the_target_ports_types_and_default()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerClipboardImageContract.json"))) dir = dir.Parent;
        Assert.NotNull(dir); using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerClipboardImageContract.json")));
        var module = ActionModules.Get(ActionClipboardImage.Key);
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            var declared = catalog.RootElement.GetProperty(name).EnumerateArray().ToArray(); Assert.Equal(declared.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            for (int i = 0; i < ports.Length; i++) { Assert.Equal(Enum.Parse<ActionValueType>(declared[i].GetProperty("type").GetString()!), ports[i].Type); if (name == "inputs") Assert.Equal(declared[i].GetProperty("defaultValue").GetString(), ports[i].DefaultValue); }
        }
    }
    [Fact]
    public void PNG_reads_preserve_alpha_and_detach_from_the_encoded_buffer()
    {
        byte[] png = Png(); var image = ActionImageCodec.Decode(new("PNG", png), () => false); png.AsSpan().Fill(0);
        Assert.True(image.IsFrozen); Assert.Equal(new byte[] { 10, 20, 30, 128, 200, 150, 100, 255 }, Pixels(image));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void DIB_pixels_are_oriented_correctly_and_BGRX_unused_bytes_are_opaque(bool topDown)
    {
        var dib = Dib(width: 1, height: topDown ? -2 : 2, bits: 32); byte[] pixels = [10, 20, 30, 0, 40, 50, 60, 0]; pixels.CopyTo(dib, 40);
        var image = ActionImageCodec.Decode(new("DIB", dib), () => false);
        Assert.Equal(topDown ? new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 } : new byte[] { 40, 50, 60, 255, 10, 20, 30, 255 }, Pixels(image));
    }
    [Theory]
    [InlineData(52)] [InlineData(56)] [InlineData(108)] [InlineData(124)]
    public void Extended_RGB_headers_and_DPI_decode_without_treating_extensions_as_pixels(int header)
    {
        var dib = Dib(1, -1, 24, header); I32(dib, 24, 3780); I32(dib, 28, 7560); dib[header] = 100; dib[header + 1] = 150; dib[header + 2] = 200;
        var image = ActionImageCodec.Decode(new("DIB", dib), () => false); Assert.Equal(new byte[] { 100, 150, 200, 255 }, Pixels(image));
        Assert.InRange(image.DpiX, 95.9, 96.1); Assert.InRange(image.DpiY, 191.9, 192.1);
    }
    [Theory]
    [InlineData(12, 1)] [InlineData(40, 4)] [InlineData(40, 8)]
    public void Core_and_info_indexed_palettes_are_read_with_the_right_entry_size(int header, int bits)
    {
        var dib = Dib(1, 1, bits, header); int colors = 1 << bits, entry = header == 12 ? 3 : 4;
        dib[header + entry] = 10; dib[header + entry + 1] = 20; dib[header + entry + 2] = 30; dib[header + colors * entry] = bits == 1 ? (byte)0x80 : bits == 4 ? (byte)0x10 : (byte)1;
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, Pixels(ActionImageCodec.Decode(new("DIB", dib), () => false)));
    }
    [Fact]
    public void Explicit_bitfields_support_RGB565_and_alpha_even_when_every_pixel_is_transparent()
    {
        var dib = Dib(1, -1, 16, compression: 3); I32(dib, 40, 0xf800); I32(dib, 44, 0x07e0); I32(dib, 48, 0x001f); U16(dib, 52, 0xf800);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixels(ActionImageCodec.Decode(new("DIB", dib), () => false)));
        var formats = ActionClipboardWriteEncoding.Build(new("image", Image: ActionClipboardWriteTests.Image()), 65001, () => false);
        var v5 = formats[1].Data; v5[127] = 0; v5[131] = 0;
        Assert.Equal(new byte[] { 10, 20, 30, 0, 200, 150, 100, 0 }, Pixels(ActionImageCodec.Decode(new("DIBV5", v5), () => false)));
    }
    [Fact]
    public void Writer_PNG_DIBV5_and_legacy_DIB_all_feed_the_reader()
    {
        var formats = ActionClipboardWriteEncoding.Build(new("image", Image: ActionClipboardWriteTests.Image()), 65001, () => false);
        Assert.Equal(Pixels(ActionClipboardWriteTests.Image()), Pixels(ActionImageCodec.Decode(new("DIBV5", formats[1].Data), () => false)));
        Assert.Equal(new byte[] { 132, 137, 142, 255, 200, 150, 100, 255 }, Pixels(ActionImageCodec.Decode(new("DIB", formats[2].Data), () => false)));
    }
    [Fact]
    public void RLE8_data_and_embedded_PNG_are_decoded_from_their_actual_pixel_offsets()
    {
        byte[] rle = [2, 1, 0, 0, 0, 1]; var dib = Dib(2, 1, 8);
        dib = dib[..1064].Concat(rle).ToArray(); I32(dib, 16, 1); I32(dib, 20, rle.Length);
        dib[44] = 10; dib[45] = 20; dib[46] = 30;
        Assert.Equal(new byte[] { 10, 20, 30, 255, 10, 20, 30, 255 }, Pixels(ActionImageCodec.Decode(new("DIB", dib), () => false)));
        var png = Png(); dib = new byte[40 + png.Length]; I32(dib, 0, 40); I32(dib, 4, 2); I32(dib, 8, 1); U16(dib, 12, 1); I32(dib, 16, 5); I32(dib, 20, png.Length); png.CopyTo(dib, 40);
        Assert.Equal(Pixels(ActionClipboardWriteTests.Image()), Pixels(ActionImageCodec.Decode(new("DIB", dib), () => false)));
    }
    [Fact]
    public void Alpha_bitfields_also_support_16_bit_channels()
    {
        var dib = Dib(2, -1, 16, 56, 3); I32(dib, 40, 0x7c00); I32(dib, 44, 0x03e0); I32(dib, 48, 0x001f); I32(dib, 52, 0x8000);
        U16(dib, 56, 0x7c00); U16(dib, 58, 0xfc00);
        Assert.Equal(new byte[] { 0, 0, 255, 0, 0, 0, 255, 255 }, Pixels(ActionImageCodec.Decode(new("DIB", dib), () => false)));
    }
    [Fact]
    public void RLE4_and_embedded_JPEG_use_their_declared_compression_and_dimensions()
    {
        var dib = Dib(2, 1, 4); byte[] rle = [2, 0x11, 0, 0, 0, 1]; dib = dib[..104].Concat(rle).ToArray();
        I32(dib, 16, 2); I32(dib, 20, rle.Length); dib[44] = 10; dib[45] = 20; dib[46] = 30;
        Assert.Equal(new byte[] { 10, 20, 30, 255, 10, 20, 30, 255 }, Pixels(ActionImageCodec.Decode(new("DIB", dib), () => false)));
        var encoder = new JpegBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(ActionClipboardWriteTests.Image(), PixelFormats.Bgr24, null, 0)));
        using var stream = new MemoryStream(); encoder.Save(stream); var jpeg = stream.ToArray();
        dib = new byte[40 + jpeg.Length]; I32(dib, 0, 40); I32(dib, 4, 2); I32(dib, 8, 1); U16(dib, 12, 1); I32(dib, 16, 4); I32(dib, 20, jpeg.Length); jpeg.CopyTo(dib, 40);
        var image = ActionImageCodec.Decode(new("DIB", dib), () => false); Assert.True(image.IsFrozen); Assert.Equal(2, image.PixelWidth); Assert.Equal(1, image.PixelHeight);
        Assert.Equal(255, Pixels(image)[3]);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Linked_profile_bytes_before_or_after_pixels_are_ignored_without_opening_the_path(bool before)
    {
        var original = Dib(1, -1, 24, 124); original[124] = 10; original[125] = 20; original[126] = 30;
        byte[] profile = System.Text.Encoding.ASCII.GetBytes("\\\\unreachable.invalid\\color.icc\0"); int padded = (profile.Length + 3) & ~3;
        var dib = new byte[original.Length + padded]; original.AsSpan(0, 124).CopyTo(dib);
        if (before) { profile.CopyTo(dib, 124); original.AsSpan(124).CopyTo(dib.AsSpan(124 + padded)); }
        else { original.AsSpan(124).CopyTo(dib.AsSpan(124)); profile.CopyTo(dib, original.Length); }
        I32(dib, 56, 0x4c494e4b); I32(dib, 112, before ? 124 : original.Length); I32(dib, 116, profile.Length);
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, Pixels(ActionImageCodec.Decode(new("DIBV5", dib), () => false)));
    }
    [Theory]
    [InlineData("short")] [InlineData("size")] [InlineData("width")] [InlineData("height")] [InlineData("planes")] [InlineData("bits")] [InlineData("compression")]
    [InlineData("pixels")] [InlineData("palette")] [InlineData("mask")]
    public void Malformed_DIB_data_fails_without_a_partial_output(string invalid)
    {
        var dib = Dib();
        switch (invalid)
        {
            case "short": dib = [1, 2, 3]; break; case "size": I32(dib, 0, 39); break; case "width": I32(dib, 4, -1); break;
            case "height": I32(dib, 8, int.MinValue); break; case "planes": U16(dib, 12, 0); break; case "bits": U16(dib, 14, 12); break;
            case "compression": I32(dib, 16, 99); break; case "pixels": dib = dib[..^1]; break; case "palette": I32(dib, 32, int.MaxValue); break;
            case "mask": dib = Dib(1, -1, 16, compression: 3); I32(dib, 40, 0xff00); I32(dib, 44, 0xff00); I32(dib, 48, 0x00ff); break;
        }
        var result = ActionClipboardImage.Execute(_ => new("DIB", dib), () => false); Assert.False(result.Success); Assert.Equal(false, result.Outputs["isSuccess"]); Assert.Single(result.Outputs);
    }
    [Fact]
    public void Missing_and_corrupt_image_failures_preserve_image_and_age_and_obey_notice_binding()
    {
        foreach (bool bind in new[] { false, true })
        {
            var result = ActionFlowRunner.Run(Program(Read(bind: bind)), Host(_ => null));
            Assert.False(result.Completed); Assert.Equal(!bind, result.ShouldReportFailure); Assert.Null(result.Variables["image"]); Assert.Equal(123L, result.Variables["age"]);
            Assert.Null(App.ManualRunReceipt(result));
            Assert.NotNull(Assert.Single(result.Events).Error);
        }
        var corrupt = ActionFlowRunner.Run(Program(Read(stop: false)), Host(_ => new("PNG", [1, 2, 3])));
        Assert.True(corrupt.Completed); Assert.Equal(false, corrupt.Variables["ok"]); Assert.Equal(123L, corrupt.Variables["age"]);
    }
    [Fact]
    public void Cancellation_preserves_all_outputs_and_native_reader_errors_are_operation_failures()
    {
        bool cancelled = false;
        var result = ActionFlowRunner.Run(Program(Read()), Host(_ => { cancelled = true; return new("PNG", Png(), 10); }) with { IsCancelled = () => cancelled });
        Assert.True(result.Cancelled); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(123L, result.Variables["age"]);
        result = ActionFlowRunner.Run(Program(Read(stop: false)), Host(_ => throw new IOException("busy")));
        Assert.True(result.Completed); Assert.Contains("busy", Assert.Single(result.Events).Error);
    }
    [Fact]
    public void Sequence_wait_read_If_and_write_share_the_image_and_known_age_without_native_side_effects()
    {
        var wait = ActionModules.Create(ActionClipboardWait.Key); var read = Read(stop: false);
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok";
        var write = ActionModules.Create(ActionClipboardWrite.Key); write.Inputs["type"].Value = "image"; write.Inputs["imageVar"].Variable = "image"; branch.Then.Add(write);
        long clock = 0; int written = 0;
        var result = new ActionRuntime().Run(new() { Name = "image flow", Content = Program(wait, read, branch) }, Host(_ => new("PNG", Png(), 42)) with {
            ClipboardSnapshot = () => new(clock == 0 ? 1u : 2u), MonotonicMilliseconds = () => clock, Wait = ms => { clock += ms; return true; },
            WriteClipboard = (request, _) => { Assert.True(request.Image!.IsFrozen); Assert.Equal(2, request.Image.PixelWidth); written++; } });
        Assert.True(result.Completed); Assert.Equal(42L, result.Variables["age"]); Assert.Equal(1, written);
    }
    [Theory]
    [InlineData("loop")] [InlineData("subprogram")] [InlineData("action")]
    public void Failure_notice_suppression_follows_the_failed_call_chain(string kind)
    {
        var body = Program(Read()); ActionFlowResult result;
        if (kind == "loop") { var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "1"; loop.Then.Add(Read()); result = ActionFlowRunner.Run(Program(loop), Host(_ => null)); }
        else if (kind == "subprogram")
        {
            var sub = new ActionSubprogram { Name = "image", Variables = body.Variables, Steps = body.Steps }; var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
            var parent = Program(call); parent.Subprograms.Add(sub); result = ActionFlowRunner.Run(parent, Host(_ => null));
        }
        else
        {
            var child = new ActionDefinition { Name = "child", Content = body }; var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id;
            var parent = new ActionDefinition { Name = "parent", Content = Program(call) }; result = new ActionRuntime().Run(parent, Host(_ => null), new() { Actions = [child, parent] });
        }
        Assert.False(result.Completed); Assert.False(result.ShouldReportFailure); Assert.All(result.Events.Where(e => !e.Success), e => Assert.True(e.SuppressNotice));
    }
    [Fact]
    public void An_unrelated_later_error_is_still_reported_after_a_handled_image_failure()
    {
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["isError"].Value = "true"; stop.Inputs["return"].Value = "later error";
        var result = ActionFlowRunner.Run(Program(Read(stop: false), stop), Host(_ => null)); Assert.True(result.ShouldReportFailure); Assert.Equal("later error", result.Events.Last().Error);
    }
}
