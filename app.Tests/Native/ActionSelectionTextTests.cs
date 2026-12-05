using System.ComponentModel;
using System.IO;
using System.Text;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Native;

public class ActionSelectionTextTests
{
    internal sealed class Clipboard : ISelectionTextClipboard
    {
        internal SelectionClipboardIdentity Identity = new(10, new nint(1), 77);
        internal SelectionClipboardSnapshot Saved = new(10, [new(13, "", Encoding.Unicode.GetBytes("original\0"))]);
        internal ActionClipboardBuffer? Data = new(Encoding.Unicode.GetBytes("selected\0"));
        internal Action? OnCapture, OnRead, OnRestore;
        internal Exception? CaptureError, RestoreError;
        internal int Captures, Reads, BusyReads, RestoreAttempts;
        internal bool Restored;
        public SelectionClipboardSnapshot Capture(Func<bool> cancelled) { Captures++; OnCapture?.Invoke(); if (cancelled()) throw new OperationCanceledException(); if (CaptureError != null) throw CaptureError; return Saved; }
        public SelectionClipboardIdentity Current(Func<bool> cancelled) { if (cancelled()) throw new OperationCanceledException(); return Identity; }
        public SelectionClipboardRead Read(string format, Func<bool> cancelled)
        {
            Reads++; if (Reads <= BusyReads) throw new Win32Exception(5, "busy");
            var identity = Identity; OnRead?.Invoke(); return new(identity, Data);
        }
        public bool Restore(SelectionClipboardSnapshot snapshot, SelectionClipboardIdentity expected, Func<bool> cancelled)
        {
            RestoreAttempts++; OnRestore?.Invoke(); if (cancelled()) throw new OperationCanceledException();
            if (RestoreError != null) throw RestoreError;
            return Restored = Identity == expected;
        }
    }
    internal sealed class Input(Clipboard clipboard) : ISelectionCopySession
    {
        public uint Process => 77;
        internal int Copies;
        internal Action? BeforeCopy, AfterCopy;
        internal bool Disposed;
        public void Copy(Action beforeCopy)
        {
            Copies++; BeforeCopy?.Invoke(); beforeCopy(); clipboard.Identity = new(clipboard.Identity.Sequence + 1, new nint(2), Process); AfterCopy?.Invoke();
        }
        public void Dispose() => Disposed = true;
    }
    private static string? Run(Clipboard clipboard, Input? input = null, int timeout = 30, string format = "text",
        Func<bool>? cancelled = null, Func<bool>? cleanup = null, List<string>? warnings = null)
    {
        long now = 0;
        return ActionSelectionText.Run(new(timeout, format), input ?? new(clipboard), clipboard, cancelled ?? (() => false), cleanup ?? (() => false),
            message => warnings?.Add(message), () => now, ms => { now += ms; return cancelled?.Invoke() != true; });
    }
    [Theory] [InlineData("text")] [InlineData("html")] [InlineData("rtf")] [InlineData("csv")]
    public void Read_decodes_each_documented_format_and_restores_the_original_snapshot(string format)
    {
        var clipboard = new Clipboard { Data = format switch {
            "text" => new(Encoding.Unicode.GetBytes("selected\0")),
            "html" => new(Encoding.UTF8.GetBytes("<html><!--StartFragment--><b>selected</b><!--EndFragment--></html>\0")),
            _ => new(Encoding.Latin1.GetBytes("café\0"), SystemCodePage: 1252),
        } };
        string? text = Run(clipboard, format: format);
        Assert.Equal(format == "html" ? "<b>selected</b>" : format == "text" ? "selected" : "café", text);
        Assert.Equal(1, clipboard.Reads); Assert.True(clipboard.Restored); Assert.Equal(1, clipboard.RestoreAttempts);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Missing_format_or_empty_text_returns_null_but_still_restores_copy_contents(bool missing)
    {
        var clipboard = new Clipboard { Data = missing ? null : new(Encoding.Unicode.GetBytes("\0")) };
        Assert.Null(Run(clipboard)); Assert.True(clipboard.Restored);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Snapshot_failure_or_expired_snapshot_budget_still_reads_without_restoring(bool expired)
    {
        var clipboard = new Clipboard { CaptureError = new IOException("snapshot") }; var warnings = new List<string>();
        if (expired) clipboard.CaptureError = new OperationCanceledException("snapshot deadline");
        Assert.Equal("selected", Run(clipboard, warnings: warnings)); Assert.Equal(1, clipboard.Reads); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Single(warnings);
    }
    [Fact]
    public void A_write_between_snapshot_and_key_admission_discards_the_outdated_snapshot()
    {
        var clipboard = new Clipboard(); var input = new Input(clipboard) { BeforeCopy = () => clipboard.Identity = new(20, new nint(3), 88) }; var warnings = new List<string>();
        Assert.Equal("selected", Run(clipboard, input, warnings: warnings)); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Single(warnings);
    }
    [Fact]
    public void Snapshot_deadline_is_independent_of_copy_timeout_and_still_allows_a_copy()
    {
        long now = 0; var warnings = new List<string>(); var clipboard = new Clipboard { OnCapture = () => now = 200 };
        var text = ActionSelectionText.Run(new(0, "text"), new Input(clipboard), clipboard, () => false, () => false, warnings.Add, () => now, _ => throw new Exception("must not wait"));
        Assert.Equal("selected", text); Assert.Equal(1, clipboard.Captures); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Single(warnings);
    }
    [Fact]
    public void Copy_failure_after_key_admission_still_restores_owned_results_without_replaying_input()
    {
        var clipboard = new Clipboard(); var input = new Input(clipboard) { AfterCopy = () => throw new IOException("partial key delivery") };
        Assert.Throws<IOException>(() => Run(clipboard, input)); Assert.Equal(1, input.Copies); Assert.True(clipboard.Restored); Assert.Equal(1, clipboard.RestoreAttempts);
    }
    [Fact]
    public void A_later_clipboard_write_is_never_overwritten_by_restoration()
    {
        var clipboard = new Clipboard(); clipboard.OnRead = () => clipboard.Identity = new(12, new nint(3), 88);
        Assert.Equal("selected", Run(clipboard)); Assert.Equal(1, clipboard.RestoreAttempts); Assert.False(clipboard.Restored);
    }
    [Theory] [InlineData(0)] [InlineData(88)]
    public void Unconfirmed_copy_ownership_is_not_consumed_or_restored(int process)
    {
        var clipboard = new Clipboard(); var warnings = new List<string>();
        var input = new Input(clipboard) { AfterCopy = () => clipboard.Identity = new(11, process == 0 ? 0 : new nint(3), (uint)process) };
        Assert.Null(Run(clipboard, input, warnings: warnings)); Assert.Equal(0, clipboard.Reads); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Single(warnings);
    }
    [Fact]
    public void Ownership_rejection_never_claims_a_new_target_owned_write_during_the_warning_callback()
    {
        var clipboard = new Clipboard(); var input = new Input(clipboard) { AfterCopy = () => clipboard.Identity = new(11, new nint(3), 88) };
        var text = ActionSelectionText.Run(new(30, "text"), input, clipboard, () => false, () => false,
            _ => clipboard.Identity = new(12, new nint(2), 77), () => 0, _ => true);
        Assert.Null(text); Assert.Equal(0, clipboard.Reads); Assert.Equal(0, clipboard.RestoreAttempts); Assert.False(clipboard.Restored);
    }
    [Fact]
    public void Cancelled_read_does_not_replace_the_observed_identity_with_a_later_write_from_the_same_process()
    {
        bool stopped = false; var clipboard = new Clipboard();
        clipboard.OnRead = () => { clipboard.Identity = new(12, new nint(2), 77); stopped = true; throw new OperationCanceledException(); };
        Assert.Throws<OperationCanceledException>(() => Run(clipboard, cancelled: () => stopped));
        Assert.Equal(1, clipboard.RestoreAttempts); Assert.False(clipboard.Restored); Assert.Equal(12u, clipboard.Identity.Sequence);
    }
    [Fact]
    public void Stopping_after_copy_or_during_read_still_attempts_bounded_restoration()
    {
        foreach (bool duringRead in new[] { false, true })
        {
            bool stopped = false; var clipboard = new Clipboard(); var input = new Input(clipboard);
            if (duringRead) clipboard.OnRead = () => stopped = true; else input.AfterCopy = () => stopped = true;
            Assert.Throws<OperationCanceledException>(() => Run(clipboard, input, cancelled: () => stopped, cleanup: () => false));
            Assert.True(clipboard.Restored); Assert.Equal(1, clipboard.RestoreAttempts);
        }
    }
    [Fact]
    public void Stop_during_snapshot_does_not_send_copy_or_treat_cancellation_as_a_snapshot_warning()
    {
        bool stopped = false; var clipboard = new Clipboard { OnCapture = () => stopped = true }; var input = new Input(clipboard); var warnings = new List<string>();
        Assert.Throws<OperationCanceledException>(() => Run(clipboard, input, cancelled: () => stopped, warnings: warnings));
        Assert.Equal(0, input.Copies); Assert.Equal(0, clipboard.RestoreAttempts); Assert.Empty(warnings);
    }
    [Fact]
    public void Busy_read_retries_within_the_copy_deadline_and_restore_failure_warns_without_replaying()
    {
        var clipboard = new Clipboard { BusyReads = 2, RestoreError = new IOException("partial restore") }; var warnings = new List<string>();
        Assert.Equal("selected", Run(clipboard, warnings: warnings)); Assert.Equal(3, clipboard.Reads); Assert.Equal(1, clipboard.RestoreAttempts); Assert.Single(warnings);
    }
    [Theory] [InlineData(0)] [InlineData(20)]
    public void Copy_without_sequence_change_waits_only_the_requested_time_and_never_reads_old_data(int timeout)
    {
        var clipboard = new Clipboard(); var input = new Input(clipboard) { AfterCopy = () => clipboard.Identity = new(10, new nint(1), 77) };
        long now = 0;
        var text = ActionSelectionText.Run(new(timeout, "text"), input, clipboard, () => false, () => false, _ => Assert.Fail("unexpected warning"), () => now, ms => { now += ms; return true; });
        Assert.Null(text); Assert.Equal(timeout, now); Assert.Equal(0, clipboard.Reads); Assert.Equal(0, clipboard.RestoreAttempts);
    }
    [Theory] [InlineData("WindowsTerminal", 0x43, true)] [InlineData("cmd", 0x2d, false)] [InlineData("notepad", 0x43, false)]
    public void Copy_keeps_existing_terminal_safe_key_selection(string process, int key, bool shift)
    {
        var chord = ActionSelectionText.CopyChord(process); Assert.Equal((ushort)key, Assert.Single(chord.Keys)); Assert.Contains((ushort)0x11, chord.CtrlKeys);
        Assert.Equal(shift, chord.CtrlKeys.Contains((ushort)0x10));
    }
}
