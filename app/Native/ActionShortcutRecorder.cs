using System.Windows.Input;
using Clockwork.Core;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Native;

// One recording in the action editor. Keep the hook until the keys we swallowed
// are released, so an auto-repeat or a CapsLock key-up cannot escape mid-chord.
internal sealed class ActionShortcutRecorder(Action<string?> preview, Action<string?> finish, Action previousField,
    bool singleKey = false, Key initialPrefix = Key.None)
{
    private readonly HashSet<int> _held = [];
    private readonly HashSet<int> _swallowed = [];
    private Key _pressedPrefix;
    private Key Prefix => _pressedPrefix == Key.None ? initialPrefix : _pressedPrefix;
    private bool _finishing, _done;
    private string? _value;

    internal void Seed(IEnumerable<int> keys) => _held.UnionWith(keys);

    private bool Held(Keys left, Keys right) => _held.Contains((int)left) || _held.Contains((int)right);
    private ModifierKeys Modifiers =>
        (Held(Keys.LControlKey, Keys.RControlKey) ? ModifierKeys.Control : 0) |
        (Held(Keys.LMenu, Keys.RMenu) ? ModifierKeys.Alt : 0) |
        (Held(Keys.LShiftKey, Keys.RShiftKey) ? ModifierKeys.Shift : 0) |
        (Held(Keys.LWin, Keys.RWin) ? ModifierKeys.Windows : 0);

    internal bool Receive(int vk, bool down)
    {
        if (_done) return false;
        var key = KeyInterop.KeyFromVirtualKey(vk);
        if (!down) {
            _held.Remove(vk);
            if (!_swallowed.Remove(vk)) return false;
            if (_finishing && _swallowed.Count == 0) {
                _done = true;
                finish(_value);
            } else if (!_finishing && key == Prefix) {
                _pressedPrefix = Key.None;
                preview(Prefix == Key.None ? null : HotkeyCapture.KeyToken(Prefix) + "+…");
            }
            return true;
        }
        if (!_held.Add(vk)) return _swallowed.Contains(vk);
        if (_finishing) { _swallowed.Add(vk); return true; }
        var mods = Modifiers;
        if (Prefix == Key.None && key == Key.Tab && mods == ModifierKeys.Shift) {
            // The Shift press is suppressed, so WPF cannot infer backward navigation.
            previousField();
        } else if (!singleKey && Prefix == Key.None && mods == ModifierKeys.None && ActionHotkeyChord.CanHold((uint)vk)) {
            _pressedPrefix = key;
            preview(HotkeyCapture.KeyToken(key) + "+…");
        } else if (Prefix != Key.None) {
            if (key != Prefix && HotkeyCapture.BuildCombo(mods, key, allowBare: true) is { } suffix) {
                _value = HotkeyCapture.KeyToken(Prefix) + "+" + suffix;
                _finishing = true;
            }
        } else {
            var mode = singleKey ? HotkeyCapture.KeyCaptureMode.SingleKey : HotkeyCapture.KeyCaptureMode.Hotkey;
            var action = HotkeyCapture.ProcessCaptureKey(key, mods, mode, null, out _value);
            if (action == HotkeyCapture.CaptureAction.PassThrough) return false;
            _finishing = action is HotkeyCapture.CaptureAction.Cancel or HotkeyCapture.CaptureAction.Clear or HotkeyCapture.CaptureAction.Captured;
            if (action == HotkeyCapture.CaptureAction.Clear) _value = "";
        }
        if (_finishing && _value != null) preview(_value);
        _swallowed.Add(vk);
        return true;
    }
}
