namespace Clockwork.Core;

internal static class ActionScriptForegroundHosts
{
    internal static ActionFlowHost Wrap(ActionFlowHost host)
    {
        if (host.ScriptDebug == null || host.BeforeScriptForeground is not { } restore) return host;
        void Before(Func<bool> cancelled) { if (cancelled()) throw new OperationCanceledException(); restore(cancelled); if (cancelled()) throw new OperationCanceledException(); }
        return host with
        {
            ReadScriptSelectionText = host.ReadScriptSelectionText == null ? null : (request, cancelled, cleanup, warn) => { Before(cancelled); return host.ReadScriptSelectionText(request, cancelled, cleanup, warn); },
            ReadSelectedText = (request, cancelled) => { Before(cancelled); return host.ReadSelectedText(request, cancelled); },
            CreateTextOutput = host.CreateTextOutput == null ? null : cancelled => { Before(cancelled); return host.CreateTextOutput(cancelled); },
            CreateKeyInput = host.CreateKeyInput == null ? null : cancelled => { Before(cancelled); return host.CreateKeyInput(cancelled); },
            SendKeys = host.SendKeys == null ? null : (keys, cancelled) => { Before(cancelled); host.SendKeys(keys, cancelled); },
            CreateKeyOperations = host.CreateKeyOperations == null ? null : cancelled => new Keys(host.CreateKeyOperations(cancelled), () => Before(cancelled)),
            CreateMouse = host.CreateMouse == null ? null : cancelled => new Mouse(host.CreateMouse(cancelled), () => Before(cancelled)),
        };
    }
    private sealed class Keys(IActionKeyOperations inner, Action before) : IActionKeyOperations
    {
        public ActionKeyState State(ushort key, bool actual) => inner.State(key, actual);
        public void SetKey(ushort key, bool down) { if (down) before(); inner.SetKey(key, down); }
        public void SetVirtual(bool down, long keepMs) { if (down) before(); inner.SetVirtual(down, keepMs); }
    }
    private sealed class Mouse(IActionMouse inner, Action before) : IActionMouse
    {
        public ActionMouseSnapshot Current() => inner.Current();
        public ActionMousePoint PrimarySize() => inner.PrimarySize();
        public ActionWindowRect Window(long handle) => inner.Window(handle);
        public void Move(ActionMousePoint position) { before(); inner.Move(position); }
        public void Click(string button, int count) { before(); inner.Click(button, count); }
        public void Scroll(long horizontal, long vertical) { before(); inner.Scroll(horizontal, vertical); }
        public void Button(string button, bool down) { if (down) before(); inner.Button(button, down); }
        // Release must retain the native cleanup path even if the original foreground is no longer available.
        public void Modifier(ushort key, bool down) { if (down) before(); inner.Modifier(key, down); }
    }
}
