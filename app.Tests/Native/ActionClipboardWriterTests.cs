using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class ActionClipboardWriterTests
{
    internal sealed class Api : IClipboardWriteNative
    {
        public int CodePage => 1252;
        public uint SystemLocale => 0x0409;
        public readonly List<string> Calls = [];
        public readonly HashSet<nint> Owned = [];
        public readonly HashSet<nint> Transferred = [];
        public readonly Dictionary<nint, byte[]> Data = [];
        public readonly List<(uint Format, byte[] Data)> Payloads = [];
        public int Attempts, FailSetAt, Sets, Allocations, FailAllocationAt;
        public bool History = true;
        public Action? AtOpen, AtEmpty;
        public uint Register(string name) { Calls.Add("format:" + name); return 0xc001; }
        public nint Allocate(byte[] bytes) { Calls.Add("allocate"); if (++Allocations == FailAllocationAt) throw new OutOfMemoryException(); nint handle = Allocations; Owned.Add(handle); Data.Add(handle, bytes); return handle; }
        public void Free(nint memory) { Calls.Add("free"); Assert.True(Owned.Remove(memory)); Assert.DoesNotContain(memory, Transferred); }
        public nint CreateOwner() { Calls.Add("create"); return 100; }
        public void DestroyOwner(nint owner) { Assert.Equal(100, owner); Calls.Add("destroy"); }
        public bool Open(nint owner) { Assert.Equal(100, owner); Calls.Add("open"); AtOpen?.Invoke(); return ++Attempts > 2; }
        public void Empty() { Calls.Add("empty"); AtEmpty?.Invoke(); }
        public void Set(uint format, nint memory) { Calls.Add("set"); if (++Sets == FailSetAt) throw new InvalidOperationException("set failed"); Assert.True(Owned.Remove(memory)); Transferred.Add(memory); Payloads.Add((format, Data[memory])); }
        public void Close() => Calls.Add("close");
        public bool ClearHistory(Func<bool> cancelled) { Calls.Add("history"); if (cancelled()) throw new OperationCanceledException(); return History; }
    }
    private static int I32(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));

    [Fact]
    public void Hidden_paste_installs_the_Windows_history_marker_before_any_text_is_transferred()
    {
        var api = new Api(); ActionClipboardWriter.Execute(new("text", "private", HideInHistory: true), () => false, api, _ => true);
        Assert.Contains("format:CanIncludeInClipboardHistory", api.Calls); Assert.Equal(2, api.Payloads.Count);
        Assert.Equal(0xc001u, api.Payloads[0].Format); Assert.Equal(new byte[4], api.Payloads[0].Data); Assert.Equal(13u, api.Payloads[1].Format); Assert.Equal("private\0", Encoding.Unicode.GetString(api.Payloads[1].Data));
        api = new Api { FailSetAt = 1 }; Assert.Throws<InvalidOperationException>(() => ActionClipboardWriter.Execute(new("text", "private", HideInHistory: true), () => false, api, _ => true));
        Assert.Empty(api.Transferred); Assert.Empty(api.Owned); Assert.Empty(api.Payloads); Assert.Contains("close", api.Calls);
    }

    [Fact]
    public void Prepared_html_has_correct_UTF8_byte_offsets_and_two_independent_formats()
    {
        const string fragment = "<b>中文🙂</b>"; var payloads = ActionClipboardWriteEncoding.Build(new("html", "plain", fragment), 1252, () => false);
        Assert.Equal(2, payloads.Count); Assert.Equal("HTML Format", payloads[0].Name); Assert.Equal(13u, payloads[1].StandardFormat);
        string full = Encoding.UTF8.GetString(payloads[0].Data).TrimEnd('\0'); var html = ActionClipboardHtml.Parse(full, payloads[0].Data);
        Assert.Equal(fragment, html.Fragment); Assert.Equal("plain\0", Encoding.Unicode.GetString(payloads[1].Data));
    }
    [Theory]
    [InlineData("text", "utf-16")] [InlineData("rtf", "windows-1252")] [InlineData("csv", "windows-1252")] [InlineData("custom", "utf-8")]
    public void Encodings_and_terminators_roundtrip_non_ASCII_data(string type, string encoding)
    {
        const string text = "Café"; var payload = Assert.Single(ActionClipboardWriteEncoding.Build(new(type, text, CustomFormat: "Example.Text"), 1252, () => false));
        Assert.Equal(text + '\0', Encoding.GetEncoding(encoding).GetString(payload.Data));
    }
    [Theory]
    [InlineData("text")] [InlineData("custom")] [InlineData("html")]
    public void Embedded_NUL_fails_before_any_native_change(string type)
    {
        var api = new Api(); Assert.ThrowsAny<Exception>(() => ActionClipboardWriter.Execute(new(type, "a\0b", "a\0b", CustomFormat: "Example.Text"), () => false, api, _ => true));
        Assert.Empty(api.Calls); Assert.Empty(api.Owned);
    }
    [Fact]
    public void Nonrepresentable_legacy_text_and_invalid_custom_names_fail_before_allocation()
    {
        Assert.Throws<EncoderFallbackException>(() => ActionClipboardWriteEncoding.Build(new("csv", "中文"), 1252, () => false));
        Assert.ThrowsAny<Exception>(() => ActionClipboardWriteEncoding.Build(new("custom", "x", CustomFormat: ""), 1252, () => false));
        var unicode = Assert.Single(ActionClipboardWriteEncoding.Build(new("custom", "中文", CustomFormat: "UnicodeText"), 1252, () => false));
        Assert.Equal(13u, unicode.StandardFormat); Assert.Equal("中文\0", Encoding.Unicode.GetString(unicode.Data));
    }
    [Fact]
    public void ANSI_alias_includes_explicit_Unicode_and_locale_instead_of_relying_on_the_input_language()
    {
        var formats = ActionClipboardWriteEncoding.Build(new("custom", "中文", CustomFormat: "Text"), 936, () => false, 0x0804);
        Assert.Equal(new uint[] { 1, 13, 16 }, formats.Select(p => p.StandardFormat));
        Assert.Equal("中文\0", Encoding.GetEncoding(936).GetString(formats[0].Data));
        Assert.Equal("中文\0", Encoding.Unicode.GetString(formats[1].Data)); Assert.Equal(0x0804, I32(formats[2].Data, 0));
    }
    [Fact]
    public void Normal_images_preserve_alpha_in_PNG_and_DIBV5_and_offer_a_white_legacy_fallback()
    {
        var image = ActionClipboardWriteTests.Image(); var formats = ActionClipboardWriteEncoding.Build(new("image", Image: image), 1252, () => false);
        Assert.Equal(new uint[] { 0, 17, 8 }, formats.Select(p => p.StandardFormat)); Assert.Equal("PNG", formats[0].Name);
        using var stream = new System.IO.MemoryStream(formats[0].Data); var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var png = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0); byte[] bytes = new byte[8]; png.CopyPixels(bytes, 8, 0);
        Assert.Equal(new byte[] { 10, 20, 30, 128, 200, 150, 100, 255 }, bytes);
        var dib = formats[1].Data; Assert.Equal(124, I32(dib, 0)); Assert.Equal(-1, I32(dib, 8)); Assert.Equal(3, I32(dib, 16));
        Assert.Equal(unchecked((int)0xff000000), I32(dib, 52)); Assert.Equal(bytes, dib[124..]);
        var legacy = formats[2].Data; Assert.Equal(40, I32(legacy, 0)); Assert.Equal(new byte[] { 132, 137, 142, 200, 150, 100, 0, 0 }, legacy[40..]);
    }
    [Fact]
    public void Fast_mode_only_emits_a_DIB_without_alpha_processing()
    {
        var payload = Assert.Single(ActionClipboardWriteEncoding.Build(new("image", Image: ActionClipboardWriteTests.Image(), FastMode: true), 1252, () => false));
        Assert.Equal(8u, payload.StandardFormat); Assert.Equal(new byte[] { 10, 20, 30, 200, 150, 100, 0, 0 }, payload.Data[40..]);
    }
    [Fact]
    public void Failed_preparation_keeps_existing_clipboard_untouched_and_releases_all_allocations()
    {
        var api = new Api { FailAllocationAt = 2 };
        Assert.Throws<OutOfMemoryException>(() => ActionClipboardWriter.Execute(new("html", "plain", "<b>x</b>"), () => false, api, _ => true));
        Assert.Empty(api.Owned); Assert.DoesNotContain("empty", api.Calls); Assert.DoesNotContain("open", api.Calls);
    }
    [Fact]
    public void Commit_transfers_ownership_once_and_never_frees_transferred_memory()
    {
        var api = new Api(); int waited = 0; ActionClipboardWriter.Execute(new("html", "plain", "<b>x</b>"), () => false, api, ms => { waited += ms; return true; });
        Assert.Equal(40, waited); Assert.Equal(2, api.Transferred.Count); Assert.Empty(api.Owned);
        Assert.Equal(1, api.Calls.Count(x => x == "empty")); Assert.Equal(1, api.Calls.Count(x => x == "close")); Assert.Equal("destroy", api.Calls.Last());
    }
    [Fact]
    public void A_partial_native_failure_is_not_retried_or_misreported_as_unchanged()
    {
        var api = new Api { FailSetAt = 2 };
        Assert.Throws<InvalidOperationException>(() => ActionClipboardWriter.Execute(new("html", "plain", "<b>x</b>"), () => false, api, _ => true));
        Assert.Single(api.Transferred); Assert.Empty(api.Owned); Assert.Equal(1, api.Calls.Count(x => x == "empty")); Assert.Contains("close", api.Calls);
    }
    [Fact]
    public void Cancellation_after_open_prevents_empty_and_closes_every_owned_resource()
    {
        bool cancelled = false; var api = new Api { Attempts = 2, AtOpen = () => cancelled = true };
        Assert.Throws<OperationCanceledException>(() => ActionClipboardWriter.Execute(new("text", "x"), () => cancelled, api, _ => true));
        Assert.DoesNotContain("empty", api.Calls); Assert.Empty(api.Owned); Assert.Contains("close", api.Calls); Assert.Contains("destroy", api.Calls);
    }
    [Fact]
    public void Cancellation_inside_an_admitted_commit_does_not_abandon_or_start_a_second_write()
    {
        bool cancelled = false; var api = new Api { AtEmpty = () => cancelled = true };
        ActionClipboardWriter.Execute(new("html", "plain", "<b>x</b>"), () => cancelled, api, _ => true);
        Assert.Equal(2, api.Transferred.Count); Assert.Contains("close", api.Calls); Assert.Empty(api.Owned);
    }
    [Fact]
    public void Clear_modes_neither_encode_values_nor_substitute_space_for_an_empty_clipboard()
    {
        var api = new Api(); ActionClipboardWriter.Execute(new("clear", "ignored\0"), () => false, api, _ => true);
        Assert.Contains("empty", api.Calls); Assert.DoesNotContain("allocate", api.Calls); Assert.DoesNotContain("set", api.Calls);
        api = new Api(); ActionClipboardWriter.Execute(new("clearHistory"), () => false, api, _ => true); Assert.Equal(new[] { "history" }, api.Calls);
        api.History = false; Assert.Throws<InvalidOperationException>(() => ActionClipboardWriter.Execute(new("clearHistory"), () => false, api, _ => true));
    }
    [Fact]
    public void Native_allocation_is_independent_and_owner_windows_are_invisible_and_destroyable()
    {
        var native = new ClipboardWriteNative(); byte[] bytes = [1, 2, 3, 4]; var memory = native.Allocate(bytes);
        try { bytes[0] = 9; Assert.Equal(new byte[] { 1, 2, 3, 4 }, ActionClipboardReader.CopyMemory(memory)[..4]); }
        finally { native.Free(memory); }
        var owner = native.CreateOwner(); Assert.NotEqual(0, owner); Assert.False(Win32.IsWindowVisible(owner)); native.DestroyOwner(owner);
    }
    [Fact]
    public void Test_hosts_reject_actual_write_and_history_clear_entry_points()
    {
        Assert.Throws<InvalidOperationException>(() => new ActionClipboardWriter().Write(new("clear"), () => false));
        Assert.Throws<InvalidOperationException>(() => ActionClipboardHistory.Clear(() => false));
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClearMethod(nint self, out byte result);
    [Fact]
    public void History_ABI_uses_the_correct_slot_one_byte_boolean_and_hresult()
    {
        var table = Marshal.AllocHGlobal(IntPtr.Size * 8); var factory = Marshal.AllocHGlobal(IntPtr.Size);
        ClearMethod success = (nint self, out byte result) => { result = 1; return 0; };
        ClearMethod no = (nint self, out byte result) => { result = 0; return 0; };
        ClearMethod error = (nint self, out byte result) => { result = 0; return unchecked((int)0x80070005); };
        try
        {
            Marshal.WriteIntPtr(factory, table);
            Marshal.WriteIntPtr(table, 7 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(success)); Assert.True(ActionClipboardHistory.Invoke(factory));
            Marshal.WriteIntPtr(table, 7 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(no)); Assert.False(ActionClipboardHistory.Invoke(factory));
            Marshal.WriteIntPtr(table, 7 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(error)); Assert.Throws<UnauthorizedAccessException>(() => ActionClipboardHistory.Invoke(factory));
        }
        finally { Marshal.FreeHGlobal(factory); Marshal.FreeHGlobal(table); GC.KeepAlive(success); GC.KeepAlive(no); GC.KeepAlive(error); }
    }
    [Fact]
    public void Actual_history_factory_can_be_acquired_and_released_without_calling_destructive_methods()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        Assert.True(ActionClipboardHistory.WithFactory(factory => factory != 0));
        Assert.Throws<InvalidOperationException>(() => ActionClipboardHistory.WithFactory(_ => throw new InvalidOperationException("controlled")));
        Assert.True(ActionClipboardHistory.WithFactory(factory => factory != 0));
    }
}
