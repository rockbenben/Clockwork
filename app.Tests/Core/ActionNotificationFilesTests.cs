using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Tests.Native;

namespace Clockwork.Tests.Core;

public sealed class ActionNotificationFilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-notify-files-test-" + Guid.NewGuid().ToString("N"));
    public ActionNotificationFilesTests() => Directory.CreateDirectory(_directory);
    public void Dispose() { foreach (string path in Directory.GetFiles(_directory)) File.Delete(path); Directory.Delete(_directory); }
    private string FilePath(string name = "a&b+c; 中文.txt") => Path.Combine(_directory, name);
    private static ActionNotificationCommand Command(string operation, string data, bool json = false)
        => Assert.Single(ActionNotification.Click("@button\n" + (json
            ? JsonSerializer.Serialize(new[] { new { Title = "File", Operation = operation, Data = data } })
            : "File|operation=" + operation + "&data=" + Uri.EscapeDataString(data)), "body").Buttons).Command;
    private static BitmapSource Pixels()
    {
        var image = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 30, 20, 10, 255, 0, 0, 0, 0 }, 8); image.Freeze(); return image;
    }
    private string Image(BitmapEncoder? encoder = null, string name = "image.bin")
    {
        encoder ??= new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Pixels()));
        string path = FilePath(name); using var stream = File.Create(path); encoder.Save(stream); return path;
    }
    private static void Paste(ActionNotificationCommand command, List<string> calls, Action<ActionClipboardWriteRequest, Func<bool>>? write = null,
        Func<int, bool>? wait = null, Func<bool>? cancelled = null, Func<ActionNotificationCommand, Func<bool>, ActionClipboardWriteRequest>? prepare = null)
        => ActionNotificationInput.Execute(command, () => new ActionOutputTextTests.Session(calls), write ?? ((request, _) => calls.Add("write:" + request.Type)),
            (_, _) => Assert.Fail("not a key sequence"), wait ?? (ms => { calls.Add("wait:" + ms); return true; }), cancelled ?? (() => false), prepare ?? ActionNotificationFiles.Prepare);

    [Theory] [InlineData("pastefile", false)] [InlineData("pastefile", true)] [InlineData("pasteimage", false)] [InlineData("pasteimage", true)] [InlineData("selectfile", false)] [InlineData("selectfile", true)]
    public void Query_and_JSON_preserve_one_path_without_splitting_semicolons_or_decoding_twice(string operation, bool json)
    {
        string path = FilePath("a&b+c; %20中文.png"); var command = Command(operation, path, json);
        Assert.Equal(path, command.Data); Assert.Equal(Path.GetFullPath(path), ActionNotification.FilePath(command.Data));
    }
    [Theory] [InlineData("pastefile")] [InlineData("pasteimage")] [InlineData("selectfile")]
    public void Bad_paths_have_the_calling_field_and_do_not_admit_a_notification(string operation)
    {
        foreach (string path in new[] { "", "relative.png", "C:relative.png", "https://example.com/a.png", "file:///C:/a.png", "C:\\a\nfile", "C:\\a\"file" })
        {
            var step = ActionNotificationTests.Step(); step.Inputs["clickAction"].Value = "@button\nFile|operation=" + operation + "&data=" + Uri.EscapeDataString(path);
            bool shown = false; var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, new() { OpenUrl = _ => { }, ShowNotification = (_, _) => shown = true });
            Assert.False(result.Completed); Assert.False(shown); Assert.Equal(step.Id, result.Failure!.ExpressionError!.StepId); Assert.Equal("clickAction", result.Failure.ExpressionError.Field);
        }
    }
    [Fact]
    public void File_existence_is_checked_when_clicked_not_when_the_card_is_created()
    {
        string path = FilePath(); var command = Command("pastefile", path);
        Assert.Throws<FileNotFoundException>(() => ActionNotificationFiles.Prepare(command, () => false)); File.WriteAllText(path, "owned");
        var request = ActionNotificationFiles.Prepare(command, () => false); Assert.Equal("files", request.Type); Assert.Equal(new[] { path }, request.Files);
        Assert.False(request.Cut); Assert.Null(request.Image); Assert.Empty(request.Text);
    }
    [Fact]
    public void A_folder_uses_the_existing_file_drop_representation()
    {
        var request = ActionNotificationFiles.Prepare(Command("pastefile", _directory), () => false);
        Assert.Equal(new[] { _directory }, request.Files); Assert.Equal("files", request.Type);
    }
    [Fact]
    public void File_paste_uses_HDROP_and_copy_effect_then_the_shared_guarded_paste_sequence()
    {
        string path = FilePath(); File.WriteAllText(path, "owned"); var calls = new List<string>();
        Paste(Command("pastefile", path), calls, (request, _) => {
            var payloads = ActionClipboardWriteEncoding.Build(request, 65001, () => false);
            Assert.Equal(2, payloads.Count); Assert.Equal(15u, payloads[0].StandardFormat);
            Assert.Equal(path + "\0\0", Encoding.Unicode.GetString(payloads[0].Data[20..]));
            Assert.Equal("Preferred DropEffect", payloads[1].Name); Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(payloads[1].Data)); calls.Add("write:files");
        });
        Assert.Equal(new[] { "gate-enter", "prepare", "check", "write:files", "clipboard-ready", "wait:50", "paste", "wait:10", "gate-exit", "dispose" }, calls);
    }
    [Theory] [InlineData("png")] [InlineData("bmp")] [InlineData("jpeg")] [InlineData("gif")] [InlineData("tiff")]
    public void Image_files_are_decoded_by_content_and_detached_before_the_file_is_released(string format)
    {
        BitmapEncoder encoder = format switch { "bmp" => new BmpBitmapEncoder(), "jpeg" => new JpegBitmapEncoder(), "gif" => new GifBitmapEncoder(), "tiff" => new TiffBitmapEncoder(), _ => new PngBitmapEncoder() };
        string path = Image(encoder); var request = ActionNotificationFiles.Prepare(Command("pasteimage", path), () => false);
        Assert.Equal("image", request.Type); Assert.Null(request.Files); Assert.NotNull(request.Image); Assert.True(request.Image.IsFrozen);
        File.Delete(path); Assert.Equal(2, request.Image.PixelWidth); Assert.Equal(1, request.Image.PixelHeight);
        var converted = new FormatConvertedBitmap(request.Image, PixelFormats.Bgra32, null, 0); byte[] pixels = new byte[8]; converted.CopyPixels(pixels, 8, 0);
        if (format == "png") Assert.Equal(new byte[] { 30, 20, 10, 255, 0, 0, 0, 0 }, pixels);
    }
    [Fact]
    public void Image_paste_writes_bitmap_formats_instead_of_a_file_drop()
    {
        string path = Image(); var calls = new List<string>();
        Paste(Command("pasteimage", path), calls, (request, _) => {
            var payloads = ActionClipboardWriteEncoding.Build(request, 65001, () => false);
            Assert.Equal("PNG", payloads[0].Name); Assert.Equal(new uint[] { 0, 17, 8 }, payloads.Select(p => p.StandardFormat));
            Assert.Null(request.Files); calls.Add("write:image");
        });
        Assert.Contains("write:image", calls); Assert.Contains("paste", calls); Assert.Equal(new[] { "gate-exit", "dispose" }, calls.TakeLast(2));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void A_bad_image_or_a_directory_is_not_reinterpreted_as_a_file_or_text(bool directory)
    {
        string path = directory ? _directory : FilePath(); if (!directory) File.WriteAllText(path, "not an image"); var calls = new List<string>();
        Assert.Throws<InvalidOperationException>(() => Paste(Command("pasteimage", path), calls));
        Assert.Equal(new[] { "dispose" }, calls);
    }
    [Fact]
    public void Byte_limit_rejection_releases_the_file_without_decoding_or_clipboard_writes()
    {
        string path = FilePath(); using (var stream = File.Create(path)) stream.SetLength(ActionNotificationFiles.ByteLimit + 1);
        var calls = new List<string>(); Assert.Throws<InvalidOperationException>(() => Paste(Command("pasteimage", path), calls)); Assert.Equal(new[] { "dispose" }, calls);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    private string MonochromeBitmap(int width, int height)
    {
        string path = FilePath("large.bmp"); int row = checked(((width + 31) / 32) * 4), length = checked(62 + row * height); byte[] header = new byte[62];
        header[0] = (byte)'B'; header[1] = (byte)'M'; BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(2), length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(10), 62); BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(18), width); BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(26), 1); BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(28), 1);
        header[58] = header[59] = header[60] = 255;
        using var stream = File.Create(path); stream.Write(header); stream.SetLength(length); return path;
    }
    [Theory] [InlineData(32769, 1)] [InlineData(10000, 4001)]
    public void Decodable_headers_over_the_dimension_or_pixel_budget_fail_before_clipboard_admission(int width, int height)
    {
        string path = MonochromeBitmap(width, height);
        using (var stream = File.OpenRead(path)) { var decoder = new BmpBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnDemand); Assert.Equal(width, decoder.Frames[0].PixelWidth); Assert.Equal(height, decoder.Frames[0].PixelHeight); }
        var calls = new List<string>(); Assert.Throws<InvalidOperationException>(() => Paste(Command("pasteimage", path), calls)); Assert.Equal(new[] { "dispose" }, calls);
    }
    [Fact]
    public void The_dimension_boundary_is_supported_without_resizing()
    {
        var request = ActionNotificationFiles.Prepare(Command("pasteimage", MonochromeBitmap(32768, 1)), () => false);
        Assert.Equal(32768, request.Image!.PixelWidth); Assert.Equal(1, request.Image.PixelHeight);
    }
    [Theory] [InlineData("pastefile")] [InlineData("pasteimage")]
    public void Cancellation_after_preparation_closes_the_session_without_writing(string operation)
    {
        bool stopped = false; var calls = new List<string>();
        Assert.Throws<OperationCanceledException>(() => Paste(new(operation, "unused"), calls, cancelled: () => stopped,
            prepare: (_, _) => { stopped = true; return new("files", Files: ["unused"]); })); Assert.Equal(new[] { "dispose" }, calls);
    }
    [Fact]
    public void Image_cancellation_closes_the_decode_stream()
    {
        string path = Image(); bool opened = false;
        Assert.Throws<OperationCanceledException>(() => ActionNotificationFiles.Prepare(Command("pasteimage", path), () => {
            try { using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
            catch (IOException) { opened = true; return true; }
        }));
        Assert.True(opened);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    [Theory] [InlineData("pastefile")] [InlineData("pasteimage")]
    public void A_failed_clipboard_commit_disposes_memory_and_never_pastes(string operation)
    {
        string path = operation == "pastefile" ? FilePath() : Image(); if (operation == "pastefile") File.WriteAllText(path, "owned");
        var native = new ActionClipboardWriterTests.Api { FailSetAt = 1 }; var calls = new List<string>();
        var error = Assert.Throws<InvalidOperationException>(() => Paste(Command(operation, path), calls,
            (request, cancelled) => ActionClipboardWriter.Execute(request, cancelled, native, _ => true)));
        Assert.Contains("set failed", error.Message); Assert.Empty(native.Owned); Assert.Empty(native.Transferred);
        Assert.DoesNotContain("paste", calls); Assert.Equal(new[] { "gate-exit", "dispose" }, calls.TakeLast(2));
    }
    [Theory] [InlineData("pastefile")] [InlineData("pasteimage")]
    public void Clipboard_changes_during_the_delay_prevent_pasting_another_payload(string operation)
    {
        string path = Image(); var platform = new ActionTextOutputNativeTests.Platform();
        Assert.Throws<InvalidOperationException>(() => ActionNotificationInput.Execute(Command(operation, path), () => new Clockwork.Native.ActionTextOutputNative(platform, () => false),
            (_, _) => { }, null, _ => { platform.Sequence++; return true; }, () => false, ActionNotificationFiles.Prepare));
        Assert.True(platform.Disposed); Assert.DoesNotContain(platform.Calls, call => call.StartsWith("combo:"));
    }
    [Fact]
    public void Reveal_reuses_the_existing_quoted_Shell_target_without_launching_in_a_test_host()
    {
        string path = FilePath(); File.WriteAllText(path, "owned"); var command = Command("selectfile", path);
        var info = ActionSiteMapHost.PrepareReveal(ActionNotification.FilePath(command.Data));
        Assert.Equal("explorer.exe", info.FileName); Assert.Equal("/select,\"" + path + "\"", info.Arguments); Assert.True(info.UseShellExecute);
        Assert.Throws<InvalidOperationException>(() => ActionSiteMapHost.Open("reveal", command.Data, () => false));
    }
}
