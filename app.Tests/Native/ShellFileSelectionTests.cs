using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ShellFileSelectionTests
{
    private sealed class View : IFileSelectionView
    {
        internal List<string> All = [@"C:\view\one.txt", @"C:\view\two.exe"];
        internal int Writes;
        public IReadOnlyList<string> Paths(bool all) => All;
        public long Select(IReadOnlyList<string> paths, Action check, Action begin) { check(); begin(); check(); Writes++; return paths.Count; }
        public void Dispose() { }
    }
    [Fact]
    public void Rules_are_fully_validated_and_matched_before_a_selection_write_is_admitted()
    {
        var view = new View(); int admitted = 0;
        Assert.Equal(1, ShellFileSelection.Set(view, "regex:txt$", () => { }, () => admitted++)); Assert.Equal(1, admitted); Assert.Equal(1, view.Writes);
        Assert.Throws<System.Text.RegularExpressions.RegexParseException>(() => ShellFileSelection.Set(view, "regex:[", () => { }, () => admitted++)); Assert.Equal(1, admitted); Assert.Equal(1, view.Writes);
    }
    [Fact]
    public void Stop_before_commit_does_not_change_selection()
    {
        var view = new View(); bool stopped = false;
        Assert.Throws<OperationCanceledException>(() => ShellFileSelection.Set(view, "one.txt", () => { if (stopped) throw new OperationCanceledException(); }, () => { stopped = true; }));
        Assert.Equal(0, view.Writes);
    }
    [Fact]
    public async Task Shell_worker_is_sta_and_read_cancellation_denies_late_write_admission()
    {
        ApartmentState apartment = ShellFileSelection.Run((_, _) => Thread.CurrentThread.GetApartmentState(), () => false); Assert.Equal(ApartmentState.STA, apartment);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var finished = new ManualResetEventSlim(); int stopped = 0, writes = 0;
        var running = Task.Run(() => Assert.Throws<OperationCanceledException>(() => ShellFileSelection.Run((check, begin) => {
            entered.Set(); try { release.Wait(TimeSpan.FromSeconds(10)); begin(); writes++; return 0; } finally { finished.Set(); }
        }, () => Volatile.Read(ref stopped) != 0)));
        try { Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); Volatile.Write(ref stopped, 1); await running.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { release.Set(); Assert.True(finished.Wait(TimeSpan.FromSeconds(10))); }
        Assert.Equal(0, writes);
    }
    [Fact]
    public async Task Cancellation_waits_for_an_admitted_setter_and_prevents_following_writes()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); int stopped = 0, writes = 0;
        var running = Task.Run(() => Assert.Throws<OperationCanceledException>(() => ShellFileSelection.Run((check, begin) => {
            begin(); writes++; entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); check(); writes++; return 0;
        }, () => Volatile.Read(ref stopped) != 0)));
        try { Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); Volatile.Write(ref stopped, 1); await Task.Delay(50); Assert.False(running.IsCompleted); }
        finally { release.Set(); }
        await running.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Equal(1, writes);
    }
    [Fact]
    public void Production_discovery_and_input_factories_cannot_touch_ambient_shell_in_test_host()
    {
        Assert.Throws<InvalidOperationException>(() => ShellFileSelection.Read(0, () => false));
        Assert.Throws<InvalidOperationException>(() => ShellFileSelection.Set(0, "", true, () => false));
        Assert.Throws<InvalidOperationException>(() => ActionFileSelection.Select(0, new("getSelection", 200, "Default", "", 0), () => false));
    }
    [Fact]
    public void File_copy_fallback_decodes_hdrop_and_preserves_the_new_clipboard_without_snapshot_or_restore()
    {
        var clipboard = new ActionSelectionTextTests.Clipboard { Data = new(ActionClipboardFiles.Encode([@"C:\one.txt", @"C:\文件夹"], () => { })) };
        var input = new ActionSelectionTextTests.Input(clipboard);
        var result = ActionFileSelection.Read(new("getSelection", 200, "Origin", "", 0), () => null, () => {
            var copied = ActionSelectionText.CopyResult(new(200, "files"), input, clipboard, () => false, () => false, _ => Assert.Fail("unexpected warning"), () => 0, _ => true, false);
            return ActionClipboardFiles.Decode(copied!.Buffer!, () => { });
        }, _ => throw new Exception("unused metadata"), (_, _) => 0, () => false);
        Assert.True(result.Success); Assert.Equal(new[] { @"C:\one.txt", @"C:\文件夹" }, result.Files);
        Assert.Equal(0, clipboard.Captures); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Equal(11u, clipboard.Identity.Sequence); Assert.Equal(1, input.Copies);
    }
}
