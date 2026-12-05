using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal interface ITextOutputPlatform : IDisposable
{
    long Foreground();
    bool Own(long handle);
    void Capture(long handle);
    bool Current(long handle);
    bool ModifiersHeld();
    uint ClipboardSequence();
    long Milliseconds { get; }
    void Wait(int milliseconds);
    bool EnterInjection(Func<bool> cancelled);
    void ExitInjection();
    IDisposable EnterPaste(Func<bool> cancelled);
    uint Text(string scalar);
    uint Combo(ushort[] modifiers, ushort key);
    uint Keys(ushort[] down, ushort[] up);
    bool KeyDown(ushort key);
    void RepairText(string scalar);
    void RepairCombo(ushort[] modifiers, ushort key);
}

internal sealed class ActionTextOutputNative : IActionTextOutputSession, IActionWindowKeySession
{
    private readonly ITextOutputPlatform _platform;
    private readonly Func<bool> _cancelled;
    private readonly long _target;
    private uint? _clipboardSequence;
    internal ActionTextOutputNative(ITextOutputPlatform platform, Func<bool> cancelled, long? expectedTarget = null)
    {
        _platform = platform; _cancelled = cancelled;
        try {
            Check(); _target = expectedTarget ?? platform.Foreground();
            if (_target == 0 || platform.Own(_target)) throw new InvalidOperationException(Strings.Get("Flow_OutputTarget"));
            platform.Capture(_target); CheckTarget();
        } catch { platform.Dispose(); throw; }
    }
    internal static IActionTextOutputSession Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native text output requires an explicit test replacement");
        return new ActionTextOutputNative(new Platform(), cancelled);
    }
    internal static IActionKeyInputSession CreateKeyInput(Func<bool> cancelled) => (ActionTextOutputNative)Create(cancelled);
    internal static IActionWindowKeySession CreateWindowKeyInput(long target, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native window key input requires an explicit test replacement");
        return new ActionTextOutputNative(new Platform(), cancelled, target);
    }
    public void SendSequence(string keys) => ActionSendKeysNative.Send(keys, this, ActionSendKeysNative.SendWait);
    internal static ActionTextOutputNative CreateSelection(nint target, Func<bool> cancelled)
    {
        var session = (ActionTextOutputNative)Create(cancelled);
        if (target == 0 || session._target != target.ToInt64()) { session.Dispose(); throw new InvalidOperationException(Strings.Get("Flow_OutputTarget")); }
        return session;
    }
    internal void Copy(ActionKeyboardChord chord, Action beforeCopy)
    {
        ActionKeyInput.Validate(chord); Prepare();
        Inject(() => { beforeCopy(); return _platform.Combo(chord.CtrlKeys, chord.Keys.Single()); },
            (uint)(chord.CtrlKeys.Length + 1) * 2, () => _platform.RepairCombo(chord.CtrlKeys, chord.Keys.Single()));
    }
    private void Check() { if (_cancelled()) throw new OperationCanceledException(); }
    public void CheckTarget()
    {
        Check(); if (!_platform.Current(_target) || _platform.Foreground() != _target) throw new InvalidOperationException(Strings.Get("Flow_OutputTarget"));
    }
    public IDisposable EnterPaste() { CheckTarget(); return _platform.EnterPaste(_cancelled); }
    public void Prepare()
    {
        long deadline = _platform.Milliseconds + 500;
        while (_platform.ModifiersHeld()) {
            CheckTarget(); if (_platform.Milliseconds >= deadline) throw new InvalidOperationException(Strings.Get("Flow_OutputModifiers"));
            _platform.Wait(20);
        }
        CheckTarget();
    }
    private void Inject(Func<uint> send, uint expected, Action repair)
        => Guarded(() => {
            uint count = send();
            if (count != expected) { if (count > 0) repair(); throw new InvalidOperationException(Strings.Get("Flow_OutputFailed")); }
        });
    internal void Guarded(Action send, bool requireReleasedModifiers = true)
    {
        CheckTarget();
        if (!_platform.EnterInjection(_cancelled)) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy"));
        try {
            CheckTarget(); if (requireReleasedModifiers && _platform.ModifiersHeld()) throw new InvalidOperationException(Strings.Get("Flow_OutputModifiers"));
            send();
        } finally { _platform.ExitInjection(); }
    }
    public void ClipboardReady()
    {
        CheckTarget(); _clipboardSequence = _platform.ClipboardSequence();
        if (_clipboardSequence == 0) throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
    }
    public void Paste() => Inject(() => {
        if (_clipboardSequence == null || _clipboardSequence != _platform.ClipboardSequence()) throw new InvalidOperationException(Strings.Get("Flow_OutputFailed"));
        return _platform.Combo([0x11], 0x56);
    }, 4, () => _platform.RepairCombo([0x11], 0x56));
    public void Return() => Inject(() => _platform.Combo([], 0x0d), 2, () => _platform.RepairCombo([], 0x0d));
    public void Text(string scalar) => Inject(() => _platform.Text(scalar), (uint)scalar.Length * 2, () => _platform.RepairText(scalar));
    internal void PressKey(ushort key) => Guarded(() => {
        if (_platform.Keys([key], []) != 1) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed"));
    }, requireReleasedModifiers: false);
    public void Stroke(ActionKeyboardChord chord, long holdMs, Func<int, bool> wait)
    {
        ActionKeyInput.Validate(chord); ActionKeyInput.Duration(holdMs, "interval");
        if (chord.Keys.Length == 0) holdMs = 0;
        Prepare(); ushort[] keys = [.. chord.CtrlKeys, .. chord.Keys], pressed = [];
        try {
            Guarded(() => {
                if (keys.Any(_platform.KeyDown)) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
                pressed = keys;
                uint sent = _platform.Keys(keys, holdMs == 0 ? keys.Reverse().ToArray() : []);
                if (sent == 0) pressed = [];
                else if (sent < keys.Length) pressed = keys.Take((int)sent).ToArray();
                uint expected = (uint)keys.Length * (holdMs == 0 ? 2u : 1u);
                if (sent != expected) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed") + $" ({sent}/{expected})");
                if (holdMs == 0) pressed = [];
            });
            bool holding = holdMs > 0;
            while (holdMs > 0) { CheckTarget(); int slice = (int)Math.Min(holdMs, 50); if (!wait(slice)) throw new OperationCanceledException(); holdMs -= slice; }
            if (holding) CheckTarget();
            Check();
        }
        finally {
            if (pressed.Length > 0) {
                // A canceled invocation or lost foreground still owns its admitted key-down events and must release them.
                try {
                    if (!_platform.EnterInjection(() => false)) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy"));
                    try {
                        ushort[] up = pressed.Reverse().ToArray();
                        uint released = _platform.Keys([], up);
                        if (released != up.Length) released = _platform.Keys([], up);
                        if (released != up.Length) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed") + $" ({released}/{up.Length})");
                    } finally { _platform.ExitInjection(); }
                } catch (Exception ex) { throw new ActionKeyInputCleanupException(ex); }
            }
        }
    }
    public void Dispose() => _platform.Dispose();

    internal sealed class Platform : ITextOutputPlatform
    {
        private readonly WindowWaitNative _windows = new();
        private WindowWaitIdentity? _identity;
        public long Foreground() => Win32.GetForegroundWindow().ToInt64();
        public bool Own(long handle) => _windows.Identity(handle).Process == Environment.ProcessId;
        public void Capture(long handle) => _identity = WindowWaitIdentity.Acquire(handle, _windows);
        public bool Current(long handle) => _identity?.State == ActionWindowTargetState.Present;
        public bool ModifiersHeld() => ModifierGuard.Held().Length != 0;
        public uint ClipboardSequence() => Win32.GetClipboardSequenceNumber();
        public long Milliseconds => Environment.TickCount64;
        public void Wait(int milliseconds) => Thread.Sleep(milliseconds);
        public bool EnterInjection(Func<bool> cancelled) => InjectionLock.Enter(cancelled);
        public void ExitInjection() => InjectionLock.Exit(true);
        public IDisposable EnterPaste(Func<bool> cancelled) => ActionClipboardGate.Enter(cancelled);
        public uint Text(string scalar) => Win32.SendUnicodeText(scalar);
        public uint Combo(ushort[] modifiers, ushort key) => Win32.SendCombo(modifiers, key);
        public uint Keys(ushort[] down, ushort[] up) => Win32.SendKeyBatch(down, up);
        public bool KeyDown(ushort key) => ModifierGuard.IsDown(key);
        public void RepairText(string scalar)
        {
            uint count = scalar is "\n" or "\t" ? Win32.ReleaseKeyEvents([scalar == "\n" ? (ushort)0x0d : (ushort)0x09]) : Win32.ReleaseUnicodeText(scalar);
            if (count != (scalar is "\n" or "\t" ? 1u : (uint)scalar.Length)) throw new InvalidOperationException(Strings.Get("Flow_OutputFailed"));
        }
        public void RepairCombo(ushort[] modifiers, ushort key)
        {
            if (Win32.ReleaseKeyEvents([key, .. modifiers.Reverse()]) != modifiers.Length + 1) throw new InvalidOperationException(Strings.Get("Flow_OutputFailed"));
        }
        public void Dispose() => _identity?.Dispose();
    }
}
