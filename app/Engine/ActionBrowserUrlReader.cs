using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal static class ActionBrowserUrlReader
{
    internal static ActionBrowserUrlReply Read(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native browser URL reading requires an explicit test replacement");
        if (cancelled()) throw new OperationCanceledException();
        nint target = Win32.GetForegroundWindow();
        using var gate = ActionClipboardGate.Enter(cancelled);
        using var input = CopySession.Create(target, cancelled);
        // No browser extension transport is configured; use the documented unavailable-extension fallback.
        return Run(input, new SelectionTextClipboard(), cancelled, () => Environment.TickCount64,
            ms => { Thread.Sleep(ms); return !cancelled(); });
    }

    internal static ActionBrowserUrlReply Run(ISelectionCopySession input, ISelectionTextClipboard clipboard,
        Func<bool> cancelled, Func<long> milliseconds, Func<int, bool> wait)
    {
        string? warning = null;
        var copied = ActionSelectionText.CopyResult(new(250, "text"), input, clipboard, cancelled, cancelled,
            message => warning = message, milliseconds, wait, restore: false);
        if (cancelled()) throw new OperationCanceledException();
        if (copied?.Buffer == null) return new(false, "", warning ?? Strings.Get("Flow_BrowserUrlFailed"));
        string text = ActionClipboardText.Decode(copied.Buffer.Data, ActionClipboardText.Decoder("utf-16", copied.Buffer.SystemCodePage));
        if (cancelled()) throw new OperationCanceledException();
        return new(!string.IsNullOrWhiteSpace(text), text);
    }

    internal sealed class CopySession(ActionTextOutputNative session, uint process) : ISelectionCopySession
    {
        public uint Process => process;
        internal static void CheckProcess(string? name)
        {
            // Address copying must not reinterpret a terminal's Ctrl+C as a copy command.
            if (string.IsNullOrWhiteSpace(name) || SystemCommands.CopyKeysFor(name)[0] != "Ctrl+C")
                throw new InvalidOperationException(Strings.Get("Flow_BrowserUrlFailed"));
        }
        internal static CopySession Create(nint target, Func<bool> cancelled)
        {
            var session = ActionTextOutputNative.CreateSelection(target, cancelled);
            try {
                uint process = Win32.WindowPid(target);
                if (process == 0) throw new InvalidOperationException(Strings.Get("Flow_OutputTarget"));
                CheckProcess(Win32.ProcessNameForWindow(target));
                return new(session, process);
            } catch { session.Dispose(); throw; }
        }
        public void Copy(Action beforeCopy)
        {
            session.Copy(new([0x11], [0x4c]), () => { });
            // Sample the clipboard sequence after selecting the address bar, immediately before Ctrl+C.
            session.Copy(new([0x11], [0x43]), beforeCopy);
        }
        public void Dispose() => session.Dispose();
    }
}
