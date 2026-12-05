using Clockwork.Engine;

namespace Clockwork.Tests.Native;

public class ActionClipboardImageReaderTests
{
    [Theory]
    [InlineData(0xc001u, "PNG")] [InlineData(17u, "DIBV5")] [InlineData(8u, "DIB")]
    public void Capture_copies_only_the_highest_priority_available_format_and_uses_the_same_sequence_age(uint chosen, string name)
    {
        var requested = new List<uint>();
        var result = ActionClipboardReader.CaptureImage(0xc001, () => 42, id => chosen == 0xc001 || chosen == 17 && id != 0xc001 || id == 8,
            id => { requested.Add(id); return [1, 2, 3]; }, sequence => { Assert.Equal(42u, sequence); return 100; }, () => false);
        Assert.NotNull(result); Assert.Equal(name, result.Format); Assert.Equal(chosen, Assert.Single(requested)); Assert.Equal(100, result.ElapsedMs);
    }
    [Fact]
    public void No_image_formats_never_request_a_bitmap_handle_as_global_memory()
    {
        Assert.Null(ActionClipboardReader.CaptureImage(0xc001, () => 42, id => { Assert.NotEqual(2u, id); return false; }, _ => throw new InvalidOperationException("no image"), _ => 0, () => false));
    }
    [Fact]
    public void A_changed_or_unavailable_sequence_rejects_the_snapshot()
    {
        int reads = 0;
        Assert.Throws<InvalidOperationException>(() => ActionClipboardReader.CaptureImage(0xc001, () => (uint)++reads, _ => true, _ => [1], _ => 0, () => false));
        Assert.Throws<System.ComponentModel.Win32Exception>(() => ActionClipboardReader.CaptureImage(0xc001, () => 0, _ => true, _ => [1], _ => 0, () => false));
    }
    [Fact]
    public void A_delayed_render_sequence_change_is_retried_until_a_stable_snapshot_exists()
    {
        int reads = 0, copies = 0;
        var result = ActionClipboardReader.CaptureImage(0xc001, () => ++reads == 1 ? 42u : 43u, _ => true,
            _ => { copies++; return [1]; }, sequence => { Assert.Equal(43u, sequence); return 10; }, () => false);
        Assert.NotNull(result); Assert.Equal(2, copies); Assert.Equal(10, result.ElapsedMs);
    }
    [Fact]
    public void Cancellation_after_copy_does_not_return_a_late_snapshot()
    {
        bool cancelled = false;
        Assert.Throws<OperationCanceledException>(() => ActionClipboardReader.CaptureImage(0xc001, () => 42, _ => true,
            _ => { cancelled = true; return [1]; }, _ => 0, () => cancelled));
    }
    [Fact]
    public void A_test_host_cannot_read_the_real_clipboard_image()
    {
        using var reader = new ActionClipboardReader(); Assert.Throws<InvalidOperationException>(() => reader.ReadImage(() => false));
    }
}
