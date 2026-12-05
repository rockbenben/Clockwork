using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed partial class ActionInputScriptNative
{
    private SequenceTextSession TextSession() => new(this, _api.TextPlatform());
    private sealed class Noop : IDisposable { internal static readonly Noop Instance = new(); public void Dispose() { } }
    private sealed class SequenceTextSession : IActionTextOutputSession
    {
        private readonly ActionInputScriptNative _owner;
        private readonly ITextOutputPlatform _platform;
        private readonly ActionTextOutputNative _target;
        private uint? _sequence;
        internal SequenceTextSession(ActionInputScriptNative owner, ITextOutputPlatform platform)
        { _owner = owner; _platform = platform; _target = new(new View(owner, platform), owner._shutdown); }
        public void Prepare() => _target.Prepare();
        public void CheckTarget() => _target.CheckTarget();
        internal void Guarded(Action action) => _target.Guarded(action);
        public IDisposable EnterPaste() { CheckTarget(); if (_owner._clipboard == null) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy")); return Noop.Instance; }
        public void ClipboardReady() { CheckTarget(); _sequence = _platform.ClipboardSequence(); if (_sequence == 0) throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable")); }
        private void Combo(ushort[] modifiers, ushort key, Action? beforeSend = null) => Guarded(() => {
            var extra = modifiers.Where(k => !_owner.OwnsModifier(k)).ToArray();
            if (extra.Append(key).Where(k => !_owner.Owns(k)).Any(k => _owner._api.KeyDown(ActionInputScript.KeyIdentity(k)))) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
            ushort[] down = [.. extra, key], up = [.. (_owner.Owns(key) ? Array.Empty<ushort>() : new[] { key }), .. extra.Reverse()];
            beforeSend?.Invoke();
            if (_owner.Batch(down, up) != down.Length + up.Length) throw Rejected();
        });
        public void Paste() => Combo([0x11], 0x56, () => { CheckTarget(); if (_sequence == null || _sequence != _platform.ClipboardSequence()) throw new InvalidOperationException(Strings.Get("Flow_OutputFailed")); });
        public void Return() => Combo([], 0x0d);
        public void Text(string scalar) { if (scalar is "\n" or "\t") Combo([], scalar == "\n" ? (ushort)0x0d : (ushort)0x09); else _target.Text(scalar); }
        public void Dispose() => _target.Dispose();
    }
    private sealed class View(ActionInputScriptNative owner, ITextOutputPlatform platform) : ITextOutputPlatform
    {
        public long Foreground() => platform.Foreground();
        public bool Own(long handle) => platform.Own(handle);
        public void Capture(long handle) => platform.Capture(handle);
        public bool Current(long handle) => platform.Current(handle);
        public bool ModifiersHeld() => owner._api.HeldModifiers().Any(k => !owner.OwnsModifier(k));
        public uint ClipboardSequence() => platform.ClipboardSequence();
        public long Milliseconds => platform.Milliseconds;
        public void Wait(int ms) { owner.Wait(ms); }
        public bool EnterInjection(Func<bool> cancelled) { owner.Check(); return owner._locked; }
        public void ExitInjection() { }
        public IDisposable EnterPaste(Func<bool> cancelled) => owner._clipboard != null ? Noop.Instance : throw new InvalidOperationException(Strings.Get("Flow_OutputBusy"));
        public uint Text(string scalar) {
            uint count = platform.Text(scalar);
            if ((count & 1) != 0 && count < scalar.Length * 2) owner._unicode.Add((scalar[(int)(count / 2)].ToString(), owner._row!));
            return count;
        }
        public uint Combo(ushort[] modifiers, ushort key) => platform.Combo(modifiers, key);
        public uint Keys(ushort[] down, ushort[] up) => platform.Keys(down, up);
        public bool KeyDown(ushort key) => platform.KeyDown(key);
        public void RepairText(string scalar) => owner.ReleaseUnicode();
        public void RepairCombo(ushort[] modifiers, ushort key) => platform.RepairCombo(modifiers, key);
        public void Dispose() => platform.Dispose();
    }
}
