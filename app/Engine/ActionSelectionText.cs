using System.ComponentModel;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal sealed record SelectionClipboardIdentity(uint Sequence, nint Owner, uint Process);
internal sealed record SelectionClipboardSnapshot(uint Sequence, IReadOnlyList<ClipboardPayload> Payloads);
internal sealed record SelectionClipboardRead(SelectionClipboardIdentity Identity, ActionClipboardBuffer? Buffer);
internal interface ISelectionTextClipboard
{
    SelectionClipboardSnapshot Capture(Func<bool> cancelled);
    SelectionClipboardIdentity Current(Func<bool> cancelled);
    SelectionClipboardRead Read(string format, Func<bool> cancelled);
    bool Restore(SelectionClipboardSnapshot snapshot, SelectionClipboardIdentity expected, Func<bool> cancelled);
}
internal interface ISelectionCopySession : IDisposable
{
    uint Process { get; }
    void Copy(Action beforeCopy);
}
internal static class ActionSelectionText
{
    internal static string? Read(nint target, ActionSelectionTextRequest request, Func<bool> cancelled, Func<bool> cleanupCancelled, Action<string> warn)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native selection requires an explicit test replacement");
        using var gate = ActionClipboardGate.Enter(cancelled);
        using var input = CopySession.Create(target, cancelled);
        return Run(request, input, new SelectionTextClipboard(), cancelled, cleanupCancelled, warn,
            () => Environment.TickCount64, ms => { Thread.Sleep(ms); return !cancelled(); });
    }
    internal static string? Run(ActionSelectionTextRequest request, ISelectionCopySession input, ISelectionTextClipboard clipboard,
        Func<bool> cancelled, Func<bool> cleanupCancelled, Action<string> warn, Func<long> milliseconds, Func<int, bool> wait)
    {
        var copied = CopyResult(request, input, clipboard, cancelled, cleanupCancelled, warn, milliseconds, wait, restore: true);
        if (copied?.Buffer == null) return null;
        string codec = request.Format switch { "text" => "utf-16", "html" => "utf-8", _ => "default" };
        string text = ActionClipboardText.Decode(copied.Buffer.Data, ActionClipboardText.Decoder(codec, copied.Buffer.SystemCodePage));
        if (request.Format == "html") text = ActionClipboardHtml.Parse(text, copied.Buffer.Data).Fragment;
        if (cancelled()) throw new OperationCanceledException();
        return text.Length == 0 ? null : text;
    }
    internal static ISelectionCopySession CreateCopySession(nint target, Func<bool> cancelled) => CopySession.Create(target, cancelled);
    internal static SelectionClipboardRead? CopyResult(ActionSelectionTextRequest request, ISelectionCopySession input, ISelectionTextClipboard clipboard,
        Func<bool> cancelled, Func<bool> cleanupCancelled, Action<string> warn, Func<long> milliseconds, Func<int, bool> wait, bool restore)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); SelectionClipboardSnapshot? saved = null; SelectionClipboardIdentity? observed = null;
        long snapshotStart = milliseconds();
        if (restore)
        {
            try { saved = clipboard.Capture(() => cancelled() || milliseconds() - snapshotStart >= 200); }
            catch { Check(); warn(Strings.Get("Script_SelectionSnapshotSkipped")); }
        }
        uint before = 0; bool admitted = false, mayRestore = true;
        try
        {
            Check(); input.Copy(() => {
                Check(); before = clipboard.Current(cancelled).Sequence;
                if (before == 0) throw new ActionSelectionException("CLIPBOARD_UNAVAILABLE", Strings.Get("Flow_ClipboardUnavailable"));
                admitted = true;
            });
            if (saved != null && saved.Sequence != before) { saved = null; warn(Strings.Get("Script_SelectionSnapshotSkipped")); }
            long started = milliseconds();
            while (true)
            {
                Check(); var current = clipboard.Current(cancelled);
                if (current.Sequence != before)
                {
                    observed = current;
                    if (current.Process != input.Process || current.Owner == 0)
                    { mayRestore = false; warn(Strings.Get("Script_SelectionOwnerUnknown")); return null; }
                    try
                    {
                        var copied = clipboard.Read(request.Format, cancelled); observed = copied.Identity; Check();
                        if (copied.Identity.Process != input.Process || copied.Identity.Owner == 0)
                        { mayRestore = false; warn(Strings.Get("Script_SelectionOwnerUnknown")); return null; }
                        return copied;
                    }
                    catch (Win32Exception) { }
                }
                long remaining = request.TimeoutMs - Math.Max(0, milliseconds() - started);
                if (remaining <= 0) return null;
                if (!wait((int)Math.Min(10, remaining))) throw new OperationCanceledException();
            }
        }
        finally
        {
            if (saved != null && admitted && mayRestore)
            {
                if (saved.Sequence != before)
                { warn(Strings.Get("Script_SelectionSnapshotSkipped")); }
                else
                {
                    try
                    {
                        var expected = observed ?? clipboard.Current(cleanupCancelled);
                        if (expected != null && expected.Sequence != before && expected.Owner != 0 && expected.Process == input.Process)
                            clipboard.Restore(saved, expected, cleanupCancelled);
                    }
                    catch { warn(Strings.Get("Script_SelectionRestoreFailed")); }
                }
            }
        }
    }
    internal static ActionKeyboardChord CopyChord(string process) => SystemCommands.CopyKeysFor(process)[0] switch {
        "Ctrl+Shift+C" => new([0x11, 0x10], [0x43]), "Ctrl+Insert" => new([0x11], [0x2d]), _ => new([0x11], [0x43]),
    };
    private sealed class CopySession(ActionTextOutputNative session, uint process, ActionKeyboardChord chord) : ISelectionCopySession
    {
        public uint Process => process;
        internal static CopySession Create(nint target, Func<bool> cancelled)
        {
            ActionTextOutputNative? session = null;
            try
            {
                session = ActionTextOutputNative.CreateSelection(target, cancelled);
                return new(session, Win32.WindowPid(target), CopyChord(Win32.ProcessNameForWindow(target) ?? ""));
            }
            catch (OperationCanceledException) { session?.Dispose(); throw; }
            catch (Exception error) { session?.Dispose(); throw new ActionSelectionException("INPUT_UNAVAILABLE", error.Message, error); }
        }
        public void Copy(Action beforeCopy) => session.Copy(chord, beforeCopy);
        public void Dispose() => session.Dispose();
    }
}
