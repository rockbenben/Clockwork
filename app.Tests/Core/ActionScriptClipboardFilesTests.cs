using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionScriptClipboardFilesTests
{
    private static ActionFlowResult Run(string source, ActionFlowHost host) => new ActionRuntime().Run(ActionScriptTests.Script(source), host);
    internal static byte[] Drop(string list, bool wide = true, uint offset = 20)
    {
        var text = wide ? Encoding.Unicode.GetBytes(list) : Encoding.Latin1.GetBytes(list);
        var data = new byte[20 + text.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, offset);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), wide ? 1 : 0);
        text.CopyTo(data, 20); return data;
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void File_reads_decode_native_lists_and_preserve_order_and_duplicates(bool wide)
    {
        var data = Drop("C:\\café.txt\0C:\\folder\0C:\\café.txt\0\0", wide);
        var result = Run("string[] Main() => qk.Clipboard.GetFiles();", new() { OpenUrl = _ => { }, ReadClipboard = (request, _) =>
        { Assert.Equal("FileDrop", request.Format); return new(data, SystemCodePage: 1252); } });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(new[] { "C:\\café.txt", "C:\\folder", "C:\\café.txt" }, JsonSerializer.Deserialize<string[]>((string)result.ReturnValue!)!);
    }
    [Fact]
    public void Missing_format_and_explicit_empty_lists_return_empty_arrays()
    {
        foreach (byte[]? data in new byte[]?[] { null, Drop("\0\0"), Drop("\0\0", false) })
        {
            var result = Run("string[] Main() => qk.Clipboard.GetFiles();", new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => data == null ? null : new(data) });
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("[]", result.ReturnValue);
        }
    }
    [Theory] [InlineData(0)] [InlineData(19)] [InlineData(21)] [InlineData(9999)]
    public void Invalid_offsets_fail_in_the_calling_script(int offset)
    {
        var result = Run("string[] Main()\n{\n return qk.Clipboard.GetFiles();\n}", new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => new(Drop("C:\\x\0\0", offset: (uint)offset)) });
        Assert.False(result.Completed); Assert.Equal(3, result.Failure!.ScriptError!.Line);
    }
    [Theory] [InlineData("C:\\x\0")] [InlineData("C:\\x")] [InlineData("\0x")]
    public void Missing_double_termination_is_an_error_instead_of_a_partial_list(string list)
    {
        Assert.Throws<InvalidDataException>(() => ActionClipboardFiles.Decode(new(Drop(list)), () => { }));
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Write_prepares_existing_files_and_directories_and_emits_copy_or_move_preference(bool cut)
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-files-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        string file = Path.Combine(root, "中文.txt"); File.WriteAllText(file, "fixture");
        try
        {
            ActionClipboardWriteRequest? written = null;
            var result = Run("void Main() { var paths=new[]{" + JsonSerializer.Serialize(file) + "," + JsonSerializer.Serialize(root) + "}; qk.Clipboard.SetFiles(paths, " + (cut ? "true" : "false") + "); paths[0]=\"changed\"; }",
                new() { OpenUrl = _ => { }, WriteClipboard = (request, _) => written = request });
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { file, root }, written!.Files); Assert.Equal(cut, written.Cut);
            var payloads = ActionClipboardWriteEncoding.Build(written, 1252, () => false);
            Assert.Equal(15u, payloads[0].StandardFormat); Assert.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(payloads[0].Data));
            Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(payloads[0].Data.AsSpan(16)));
            Assert.Equal(file + '\0' + root + "\0\0", Encoding.Unicode.GetString(payloads[0].Data[20..]));
            Assert.Equal("Preferred DropEffect", payloads[1].Name); Assert.Equal(cut ? 2u : 1u, BinaryPrimitives.ReadUInt32LittleEndian(payloads[1].Data));
            Assert.True(File.Exists(file));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public void Missing_later_path_prevents_any_clipboard_write()
    {
        int writes = 0; string root = Path.GetTempPath(); string absent = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var result = Run("void Main()\n{\n qk.Clipboard.SetFiles(new[]{" + JsonSerializer.Serialize(root) + "," + JsonSerializer.Serialize(absent) + "});\n}",
            new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal(0, writes); Assert.Equal(3, result.Failure!.ScriptError!.Line);
    }
    [Theory] [InlineData("null")] [InlineData("new[]{\"\"}")] [InlineData("new[]{\"bad\\0path\"}")]
    public void Invalid_paths_do_not_enter_the_native_transaction(string paths)
    {
        int writes = 0;
        var result = Run("void Main() { qk.Clipboard.SetFiles(" + paths + "); }", new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal(0, writes); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Enumeration_and_decode_have_local_count_guards_and_never_return_partial_results()
    {
        int writes = 0;
        var result = Run("void Main() { qk.Clipboard.SetFiles(Enumerable.Repeat(" + JsonSerializer.Serialize(Path.GetTempPath()) + ", 10001)); }",
            new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal(0, writes); Assert.Equal("CLIPBOARD_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
        var data = Drop(string.Concat(Enumerable.Repeat("C:\\x\0", 10001)) + '\0');
        Assert.Throws<InvalidDataException>(() => ActionClipboardFiles.Decode(new(data), () => { }));
    }
    [Fact]
    public void Partial_native_commit_is_reported_once_and_untransferred_memory_is_released()
    {
        int writes = 0; var native = new Native.ActionClipboardWriterTests.Api { FailSetAt = 2 };
        var result = Run("void Main() { qk.Clipboard.SetFiles(new[]{" + JsonSerializer.Serialize(Path.GetTempPath()) + "}, true); }",
            new() { OpenUrl = _ => { }, WriteClipboard = (request, cancelled) => { writes++; ActionClipboardWriter.Execute(request, cancelled, native, _ => true); } });
        Assert.False(result.Completed); Assert.Equal(1, writes); Assert.Empty(native.Owned);
        Assert.Equal(15u, Assert.Single(native.Payloads).Format); Assert.Single(native.Transferred);
        Assert.Equal(1, native.Calls.Count(c => c == "empty"));
    }
    [Fact]
    public void File_calls_share_text_quotas_and_empty_writes_still_consume_a_write()
    {
        int reads = 0, writes = 0;
        var result = Run("void Main() { for(int i=0;i<32;i++) { qk.Clipboard.GetText(); qk.Clipboard.GetFiles(); } qk.Clipboard.GetFiles(); }",
            new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => { reads++; return null; } });
        Assert.False(result.Completed); Assert.Equal(64, reads); Assert.Equal("CLIPBOARD_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
        result = Run("void Main() { for(int i=0;i<32;i++) qk.Clipboard.SetText(\"value\"); qk.Clipboard.SetFiles(Array.Empty<string>()); }",
            new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => writes++ });
        Assert.False(result.Completed); Assert.Equal(32, writes); Assert.Equal("CLIPBOARD_LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void File_write_is_allowed_during_stopped_cleanup_and_empty_list_has_two_terminators()
    {
        ActionClipboardWriteRequest? written = null;
        var result = Run("void Main() { try { qk.Wait(10); } finally { qk.Clipboard.SetFiles(Array.Empty<string>()); } }",
            new() { OpenUrl = _ => { }, Wait = _ => false, WriteClipboard = (request, cancelled) => { Assert.False(cancelled()); written = request; } });
        Assert.True(result.Cancelled); Assert.False(result.Events.Single().CleanupFailed); Assert.Empty(written!.Files!);
        Assert.Equal(new byte[4], ActionClipboardWriteEncoding.Build(written, 1252, () => false)[0].Data[20..]);
    }
}
