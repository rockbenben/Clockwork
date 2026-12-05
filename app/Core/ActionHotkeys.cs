using System.IO;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Core;

public readonly record struct ActionHotkeyChord(uint Modifiers, uint Key, uint Prefix = 0)
{
    internal static bool CanHold(uint vk) => vk == (uint)System.Windows.Forms.Keys.CapsLock
        || vk is >= (uint)System.Windows.Forms.Keys.F1 and <= (uint)System.Windows.Forms.Keys.F24;

    // The editor can already group a draft such as "F2+" before its second key is recorded.
    internal static uint HeldPrefix(string text)
    {
        int split = text.IndexOf('+');
        uint first = split > 0 ? (uint)KeyInput.KeysVk(text[..split].Trim()) : 0;
        return CanHold(first) ? first : 0;
    }

    public static ActionHotkeyChord? Parse(string text, bool allowBare = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint prefix = HeldPrefix(text);
        if (prefix != 0) text = text[(text.IndexOf('+') + 1)..];
        if (prefix != 0 && text.Split('+').Any(string.IsNullOrWhiteSpace)) return null;
        var key = KeyInput.ToHotkeyParams(text);
        if (key == null || (key.Modifiers == 0 && prefix == 0 && !allowBare) || key.Vk == prefix
            || HotkeyCapture.IsModifierKey(System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)key.Vk))) return null;
        return new(key.Modifiers, key.Vk, prefix);
    }
    internal static string? BindingError(string text) => Parse(text) switch {
        null => Strings.Get("Trigger_InvalidShortcut"),
        { IsReserved: true } => Strings.Lf("Hotkey_Reserved", text),
        _ => null
    };

    internal bool IsReserved => HotkeyCapture.IsReserved(Modifiers, Key);
    internal bool ConflictsWith(ActionHotkeyChord function) =>
        function == new ActionHotkeyChord(Modifiers, Key) || Prefix != 0 && function == new ActionHotkeyChord(0, Prefix);

    public override string ToString()
    {
        var key = System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)Key);
        string combo = HotkeyCapture.BuildCombo((System.Windows.Input.ModifierKeys)Modifiers, key, allowBare: true) ?? key.ToString();
        if (Prefix != 0) combo = HotkeyCapture.KeyToken(System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)Prefix)) + "+" + combo;
        return HotkeyCapture.PrettyCombo(combo);
    }
}

public sealed record ActionHotkeySelection(ActionHotkeyTrigger Trigger, ActionDefinition Action, ActionLibraryDocument Document);

public static class ActionHotkeyRouter
{
    public static IReadOnlyDictionary<ActionHotkeyChord, IReadOnlyList<ActionHotkeySelection>> Resolve(ActionLibraryDocument document, string? process)
    {
        var snapshot = ConfigStore.DeepClone(document); snapshot.Validate(validateContent: false);
        string scene = snapshot.Scenes.FirstOrDefault(s => string.Equals(StepHelpers.ToProcessName(s.Process),
            StepHelpers.ToProcessName(process ?? ""), StringComparison.OrdinalIgnoreCase))?.Id ?? "";
        var result = new Dictionary<ActionHotkeyChord, IReadOnlyList<ActionHotkeySelection>>();
        foreach (var group in snapshot.HotkeyTriggers.GroupBy(t => ActionHotkeyChord.Parse(t.Hotkey)!.Value))
        {
            var local = scene.Length == 0 ? [] : group.Where(t => t.SceneId == scene).ToArray();
            // Defining a local key owns it even when all its rules are disabled.
            var selected = (local.Length > 0 ? local : group.Where(t => t.SceneId.Length == 0)).Where(t => t.Enabled)
                .Select(t => new ActionHotkeySelection(t, t.Resolve(snapshot), snapshot)).ToArray();
            if (selected.Length > 0) result.Add(group.Key, selected);
        }
        return result;
    }

    internal static void ValidateEnabledBindings(ActionLibraryDocument document, Func<string, string?> hotkeyError)
    {
        foreach (var rule in document.HotkeyTriggers)
            if (rule.Enabled && hotkeyError(rule.Hotkey) is { } error) throw new InvalidOperationException(error);
    }

    internal static void Validate(ActionLibraryDocument document, HashSet<string> actions)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var scenes = document.Scenes.Select(s => s.Id).Append("").ToHashSet(StringComparer.Ordinal);
        foreach (var rule in document.HotkeyTriggers) {
            if (rule == null || string.IsNullOrWhiteSpace(rule.Id) || !ids.Add(rule.Id) || (rule.Snapshot == null ? !actions.Contains(rule.ActionId) : rule.ActionId != "")
                || rule.SceneId == null || !scenes.Contains(rule.SceneId)
                || rule.InputParameter == null || rule.InputParameter.IndexOfAny(['\r', '\n']) >= 0)
                throw new InvalidDataException(Strings.Get("Input_Invalid"));
            if (ActionHotkeyChord.BindingError(rule.Hotkey) is { } error) throw new InvalidDataException(error);
        }
    }
}

// Native registrations are keyed by the physical chord, not by an action or rule snapshot.
internal sealed class ActionHotkeyBindings
{
    private readonly Func<int, ActionHotkeyChord, bool> _register;
    private readonly Func<int, bool> _unregister;
    private readonly Dictionary<ActionHotkeyChord, int> _slots = [];
    private readonly Dictionary<int, ActionHotkeyChord> _registered = [];
    private HashSet<ActionHotkeyChord> _wanted = [];
    private readonly int _first, _limit;
    public IReadOnlyDictionary<int, ActionHotkeyChord> Registered => _registered;
    public IReadOnlyDictionary<ActionHotkeyChord, bool> Failures => _failures;
    private readonly Dictionary<ActionHotkeyChord, bool> _failures = [];

    public ActionHotkeyBindings(Func<int, ActionHotkeyChord, bool> register, Func<int, bool> unregister, int first = 0xA000, int limit = 0xB000)
    { _register = register; _unregister = unregister; _first = first; _limit = limit; }

    public void Update(IEnumerable<ActionHotkeyChord> wanted)
    {
        _wanted = wanted.Where(key => key.Prefix == 0).ToHashSet();
        ApplyRegistrations();
    }

    internal void ApplyRegistrations()
    {
        _failures.Clear();
        foreach (var key in _wanted)
        {
            if (_slots.TryGetValue(key, out int existing) && _registered.ContainsKey(existing)) continue;
            if (!_slots.TryGetValue(key, out int slot))
            {
                var used = _slots.Values.ToHashSet(); slot = _first;
                while (slot < _limit && used.Contains(slot)) slot++;
                if (slot == _limit) { _failures[key] = true; continue; }
                _slots[key] = slot;
            }
            if (Try(() => _register(slot, key))) _registered[slot] = key;
            else _failures[key] = true;
        }
        // Common keys remain registered. New keys are installed before obsolete keys are released.
        foreach (var pair in _slots.Where(p => !_wanted.Contains(p.Key)).ToArray())
        {
            if (_registered.ContainsKey(pair.Value) && !Try(() => _unregister(pair.Value))) { _failures[pair.Key] = false; continue; }
            _registered.Remove(pair.Value); _slots.Remove(pair.Key);
        }
    }

    public ActionHotkeyChord? Resolve(int slot, nint message)
    {
        if (!_registered.TryGetValue(slot, out var key) || !_wanted.Contains(key)) return null;
        long value = message.ToInt64();
        return (uint)(value & 0xffff) == key.Modifiers && (uint)((value >> 16) & 0xffff) == key.Key ? key : null;
    }

    public void ForgetWindow() { _registered.Clear(); _slots.Clear(); _wanted.Clear(); _failures.Clear(); }
    private static bool Try(Func<bool> operation) { try { return operation(); } catch { return false; } }
}
