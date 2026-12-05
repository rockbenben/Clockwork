using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionSelectionUiaTests
{
    [Fact]
    public void Ranges_are_joined_in_order_without_reading_the_document_or_inserting_empty_carets()
    {
        var text = ActionSelectionUia.Collect([_ => "one", _ => "", _ => "中"], () => true, () => false);
        Assert.Equal("one\r\n中", text);
    }
    [Fact]
    public void Lost_foreground_or_stop_does_not_return_partial_text_or_read_the_next_range()
    {
        bool current = true; int reads = 0;
        Assert.Throws<InvalidOperationException>(() => ActionSelectionUia.Collect([_ => { current = false; return "private"; }, _ => { reads++; return "later"; }], () => current, () => false));
        Assert.Equal(0, reads);
        bool stopped = false;
        Assert.Throws<OperationCanceledException>(() => ActionSelectionUia.Collect([_ => { stopped = true; return "private"; }], () => true, () => stopped));
    }
    [Fact]
    public void Range_and_utf16_guards_are_local_and_checked_before_unbounded_reads()
    {
        Assert.Throws<InvalidOperationException>(() => ActionSelectionUia.Collect(Enumerable.Repeat<Func<int, string>>(_ => throw new Exception("must not read"), 10001).ToArray(), () => true, () => false));
        int requested = 0;
        Assert.Throws<InvalidOperationException>(() => ActionSelectionUia.Collect([maximum => { requested = maximum; return new string('x', maximum); }], () => true, () => false));
        Assert.Equal(8 * 1024 * 1024 + 1, requested);
    }
    [Fact]
    public async Task Worker_runs_in_mta_and_cancellation_abandons_only_the_read_only_wait()
    {
        ApartmentState apartment = ApartmentState.Unknown; SystemCommands.RunUia(() => apartment = Thread.CurrentThread.GetApartmentState(), () => false); Assert.Equal(ApartmentState.MTA, apartment);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var finished = new ManualResetEventSlim();
        int stopped = 0;
        var running = Task.Run(() => Assert.Throws<OperationCanceledException>(() => SystemCommands.RunUia(() => {
            entered.Set(); try { release.Wait(TimeSpan.FromSeconds(10)); } finally { finished.Set(); }
        }, () => Volatile.Read(ref stopped) != 0)));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); Volatile.Write(ref stopped, 1);
            await running.WaitAsync(TimeSpan.FromSeconds(5)); Assert.False(finished.IsSet);
        }
        finally { release.Set(); Assert.True(finished.Wait(TimeSpan.FromSeconds(10))); }
    }
    [Fact]
    public void Production_factories_do_not_fall_through_to_ambient_accessibility_or_clipboard_in_tests()
    {
        Assert.Throws<InvalidOperationException>(() => ActionSelectionUia.Read(0, () => false));
        Assert.Throws<InvalidOperationException>(() => ActionSelectionReader.Read(0, new(250, "UnicodeText", true), () => false));
    }
    [Fact]
    public void Composite_copy_keeps_new_clipboard_contents_and_does_not_take_a_restoration_snapshot()
    {
        var clipboard = new ActionSelectionTextTests.Clipboard();
        var copied = ActionSelectionText.CopyResult(new(250, "text"), new ActionSelectionTextTests.Input(clipboard), clipboard, () => false, () => false,
            _ => Assert.Fail("unexpected warning"), () => 0, _ => true, restore: false);
        Assert.NotNull(copied); Assert.Equal(0, clipboard.Captures); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Equal(11u, clipboard.Identity.Sequence);
    }
}
