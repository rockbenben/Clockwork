namespace Clockwork.Core;

// The hook resolves prefix keys and masks legacy bindings. Action selection stays on the UI thread.
internal sealed class KeyboardAssistantBindings
{
    internal sealed class Keys(Dictionary<ActionHotkeyChord, bool> rules)
    {
        private readonly HashSet<uint> _prefixes = rules.Where(pair => pair.Value && pair.Key.Prefix != 0).Select(pair => pair.Key.Prefix).ToHashSet();
        internal bool HasActivePrefixes => _prefixes.Count > 0;
        internal bool HasPrefix(uint prefix) => _prefixes.Contains(prefix);
        internal bool TryGet(ActionHotkeyChord chord, out bool enabled) => rules.TryGetValue(chord, out enabled);
    }

    internal static readonly KeyboardAssistantBindings Empty = new(null);
    private readonly Keys _global;
    private readonly Dictionary<string, Keys> _scenes = new(StringComparer.OrdinalIgnoreCase);
    internal bool HasActivePrefixes { get; }
    internal Keys For(string process) => _scenes.GetValueOrDefault(process) ?? _global;

    internal KeyboardAssistantBindings(ActionLibraryDocument? document)
    {
        var rules = document?.HotkeyTriggers.Select(rule => (Rule: rule, Chord: ActionHotkeyChord.Parse(rule.Hotkey)))
            .Where(item => item.Chord.HasValue)
            .ToLookup(item => item.Rule.SceneId, item => (item.Rule.Enabled, Chord: item.Chord!.Value));
        var global = rules?[""].GroupBy(item => item.Chord).ToDictionary(group => group.Key, group => group.Any(item => item.Enabled)) ?? [];
        _global = new(global);
        if (document != null && rules != null) {
            foreach (var scene in document.Scenes.Where(scene => rules.Contains(scene.Id))) {
                var local = new Dictionary<ActionHotkeyChord, bool>(global);
                foreach (var group in rules[scene.Id].GroupBy(item => item.Chord))
                    local[group.Key] = group.Any(item => item.Enabled);
                _scenes[StepHelpers.ToProcessName(scene.Process)] = new(local);
            }
        }
        HasActivePrefixes = _global.HasActivePrefixes || _scenes.Values.Any(scene => scene.HasActivePrefixes);
    }
}
