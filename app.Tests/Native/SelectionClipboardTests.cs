using System.IO;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class SelectionClipboardTests
{
    [Fact]
    public void Common_snapshot_formats_cover_text_html_rtf_csv_images_files_and_transfer_metadata()
    {
        uint next = 0xc000; var formats = SelectionTextClipboard.CommonFormats(_ => ++next);
        foreach (uint format in new uint[] { 1, 7, 8, 13, 15, 16, 17 }) Assert.Contains(formats, f => f.Id == format && f.Name.Length == 0);
        foreach (string format in new[] { "HTML Format", "Rich Text Format", "Csv", "PNG", "Preferred DropEffect", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard", "ExcludeClipboardContentFromMonitorProcessing" })
            Assert.Contains(formats, f => f.Name == format);
        var saved = SelectionTextClipboard.CaptureFormats(formats.Count, formats, _ => true, (id, maximum) => { Assert.True(maximum > 0); return BitConverter.GetBytes(id); }, () => 42, () => false);
        Assert.Equal(42u, saved.Sequence); Assert.Equal(formats.Count, saved.Payloads.Count);
        for (int index = 0; index < formats.Count; index++) Assert.Equal(BitConverter.GetBytes(formats[index].Id), saved.Payloads[index].Data);
    }
    [Fact]
    public void Snapshot_keeps_the_native_source_order_so_rich_formats_stay_ahead_of_plain_fallbacks()
    {
        var formats = new (uint Id, string Name)[] { (0xc001, "Rich Text Format"), (0xc002, "HTML Format"), (13, "") };
        var saved = SelectionTextClipboard.CaptureFormats(3, formats, _ => true, (_, _) => [1, 0], () => 42, () => false);
        Assert.Equal(new[] { "Rich Text Format", "HTML Format", "" }, saved.Payloads.Select(p => p.Name));
    }
    [Fact]
    public void Empty_clipboard_can_be_restored_but_unsupported_only_contents_are_not_replaced_by_an_empty_snapshot()
    {
        var saved = SelectionTextClipboard.CaptureFormats(0, [], _ => false, (_, _) => throw new Exception(), () => 42, () => false);
        Assert.Empty(saved.Payloads);
        Assert.Throws<InvalidDataException>(() => SelectionTextClipboard.CaptureFormats(1, [], _ => false, (_, _) => throw new Exception(), () => 42, () => false));
        Assert.Throws<InvalidDataException>(() => SelectionTextClipboard.CaptureFormats(2, [(16u, "")], _ => true, (_, _) => new byte[4], () => 42, () => false));
    }
    [Fact]
    public void Snapshot_allocation_budget_is_cumulative_and_checked_before_the_next_native_copy()
    {
        var limits = new List<int>();
        Assert.Throws<InvalidDataException>(() => SelectionTextClipboard.CaptureFormats(2, [(13u, ""), (1u, "")], _ => true,
            (_, maximum) => { limits.Add(maximum); return new byte[SelectionTextClipboard.SnapshotBytes]; }, () => 42, () => false));
        Assert.Equal(new[] { SelectionTextClipboard.SnapshotBytes, 0 }, limits);
    }
    [Fact]
    public void Ownership_guard_runs_after_opening_and_skips_emptying_after_an_intervening_write()
    {
        int version = 1; var api = new ActionClipboardWriterTests.Api { AtOpen = () => version = 2 };
        bool committed = ActionClipboardWriter.Commit([new(13, "", [1, 0, 0, 0])], () => false, api, _ => true, () => {
            Assert.Contains("open", api.Calls); return version == 1;
        });
        Assert.False(committed); Assert.DoesNotContain("empty", api.Calls); Assert.Empty(api.Owned); Assert.Empty(api.Transferred);
        Assert.Contains("close", api.Calls); Assert.Contains("destroy", api.Calls);
    }
    [Fact]
    public void Cancellation_after_ownership_check_still_prevents_the_destructive_commit()
    {
        bool cancelled = false; var api = new ActionClipboardWriterTests.Api();
        Assert.Throws<OperationCanceledException>(() => ActionClipboardWriter.Commit([new(13, "", [1, 0])], () => cancelled, api, _ => true,
            () => { cancelled = true; return true; }));
        Assert.DoesNotContain("empty", api.Calls); Assert.Empty(api.Owned); Assert.Empty(api.Transferred);
    }
    [Fact]
    public void Partial_restore_is_not_replayed_and_frees_only_untransferred_formats()
    {
        var api = new ActionClipboardWriterTests.Api { FailSetAt = 2 };
        Assert.Throws<InvalidOperationException>(() => ActionClipboardWriter.Commit([new(13, "", [1, 0]), new(0, "HTML Format", [2, 0])], () => false, api, _ => true, () => true));
        Assert.Single(api.Transferred); Assert.Empty(api.Owned); Assert.Equal(1, api.Calls.Count(c => c == "empty"));
    }
    [Fact]
    public void Production_selection_and_clipboard_access_refuse_ambient_test_host_operations()
    {
        Assert.Throws<InvalidOperationException>(() => ActionSelectionText.Read(0, new(500, "text"), () => false, () => false, _ => { }));
        var clipboard = new SelectionTextClipboard();
        Assert.Throws<InvalidOperationException>(() => clipboard.Current(() => false));
        Assert.Throws<InvalidOperationException>(() => clipboard.Capture(() => false));
        Assert.Throws<InvalidOperationException>(() => clipboard.Read("text", () => false));
        Assert.Throws<InvalidOperationException>(() => clipboard.Restore(new(10, []), new(11, new nint(1), 77), () => false));
    }
    [Fact]
    public void Copy_rechecks_target_after_locking_and_records_the_baseline_immediately_before_injection()
    {
        var platform = new ActionTextOutputNativeTests.Platform(); using var input = new ActionTextOutputNative(platform, () => false);
        input.Copy(new([0x11], [0x43]), () => { Assert.Contains("enter", platform.Calls); Assert.DoesNotContain("combo:67", platform.Calls); platform.Calls.Add("baseline"); });
        Assert.True(platform.Calls.IndexOf("baseline") < platform.Calls.IndexOf("combo:67"));
        platform.Calls.Clear(); platform.OnEnter = () => platform.ForegroundHandle = 99;
        Assert.Throws<InvalidOperationException>(() => input.Copy(new([0x11], [0x43]), () => Assert.Fail("wrong target")));
        Assert.DoesNotContain("combo:67", platform.Calls);
    }
}
