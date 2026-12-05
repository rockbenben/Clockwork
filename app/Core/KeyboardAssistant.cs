using System.IO;
using Clockwork.I18n;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Core;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record KeyboardAssistantSettings
{
    // Older installations can retain their explicitly enabled mappings while moving actions to the library.
    public bool CapsLayer { get; init; }
    public bool Symbols { get; init; }
    public bool DoubleEscape { get; init; }
    public bool DesktopShortcut { get; init; }
    public bool WeChatShortcut { get; init; }
    public string ShortcutFolder { get; init; } = "";
    public string KeePassTitle { get; init; } = "";
    public string ReaderTitle { get; init; } = "";
    public string Abbreviation { get; init; } = "";
    public string Expansion { get; init; } = "";

    public List<KeyboardExpansion>? Replacements { get; init; }

    internal IEnumerable<KeyboardExpansion> ExpansionRules => Replacements is not null ? Replacements
        : string.IsNullOrEmpty(Abbreviation) ? [] : [new(Abbreviation, Expansion)];

    internal bool HasLegacyBindings => HasLegacyKeys || !string.IsNullOrEmpty(ShortcutFolder) || !string.IsNullOrEmpty(KeePassTitle);
    private bool HasLegacyKeys => CapsLayer || Symbols || DoubleEscape || DesktopShortcut || WeChatShortcut || !string.IsNullOrWhiteSpace(ReaderTitle);
    internal bool Active => HasKeyBindings || !string.IsNullOrWhiteSpace(ShortcutFolder);
    internal bool HasKeyBindings => HasLegacyKeys || ExpansionRules.Any();

    internal void Validate()
    {
        if (KeePassTitle == null || ShortcutFolder == null || ReaderTitle == null || Abbreviation == null || Expansion == null
            || (Replacements == null && (Abbreviation.Length == 0) != (Expansion.Length == 0)))
            throw new InvalidDataException(Strings.Get("Assist_ExpansionHint"));
        if (ExpansionIssue() is { } issue) throw new InvalidDataException(issue.Message);
        if (ShortcutFolder.Length > 0 && !Path.IsPathFullyQualified(ShortcutFolder))
            throw new InvalidDataException(Strings.Get("Assist_Folder") + " — " + ShortcutFolder);
    }

    internal (int Index, bool Replacement, string Message)? ExpansionIssue()
    {
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach (var item in ExpansionRules) {
            if (item?.Abbreviation is not { Length: > 0 and <= 48 } || item.Abbreviation.Any(ch => !char.IsAsciiLetterOrDigit(ch)))
                return (index, false, Strings.Get("Assist_ExpansionHint"));
            if (!unique.Add(item.Abbreviation)) return (index, false, Strings.Lf("Assist_DuplicateAbbreviation", item.Abbreviation));
            if (string.IsNullOrEmpty(item.Text)) return (index, true, Strings.Get("Assist_ExpansionHint"));
            index++;
        }
        return null;
    }
}

public sealed record KeyboardExpansion(string Abbreviation, string Text);

// Match only prefixes of configured words. An unmatched word leaves no text in memory.
internal sealed class ExpansionMatcher
{
    private sealed class Node
    {
        internal readonly Dictionary<char, Node> Next = [];
        internal KeyboardExpansion? Rule;
    }
    private readonly Node _root = new();
    private Node? _current;

    internal ExpansionMatcher(IEnumerable<KeyboardExpansion> rules)
    {
        foreach (var rule in rules) {
            var node = _root;
            foreach (char letter in rule.Abbreviation.ToUpperInvariant()) {
                if (!node.Next.TryGetValue(letter, out var next)) node.Next[letter] = next = new();
                node = next;
            }
            node.Rule = rule;
        }
        Reset();
    }
    internal void Reset() => _current = _root;
    internal KeyboardExpansion? Receive(Keys key, uint mods)
    {
        if (key is Keys.LShiftKey or Keys.RShiftKey) return null;
        if (key is >= Keys.NumPad0 and <= Keys.NumPad9) key = Keys.D0 + (key - Keys.NumPad0);
        if ((key is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9) && mods is 0 or 4) {
            _current = _current?.Next.GetValueOrDefault((char)key);
            return null;
        }
        var match = key == Keys.Space && mods == 0 ? _current?.Rule : null;
        Reset();
        return match;
    }
}

// Compatibility with previously enabled folder-based profiles.
internal sealed class FunctionKeyShortcuts
{
    private readonly Dictionary<(Keys, Keys), string> _targets = [];
    internal bool Any => _targets.Count > 0;
    internal bool HasPrefix(Keys key) => _prefixes.Contains(key);
    private readonly HashSet<Keys> _prefixes = [];
    internal IEnumerable<(string Chord, string Source, string Path)> Entries => _targets.Select(pair => {
        var (prefix, key) = pair.Key;
        string token = key == Keys.Enter ? "Enter" : ((char)key).ToString();
        string source = key == Keys.Enter ? pair.Value : Path.Combine(Path.GetDirectoryName(pair.Value)!, token);
        return ($"{prefix}+{token}", source, pair.Value);
    });
    internal string? Target(Keys prefix, Keys key) => _targets.GetValueOrDefault((prefix, key));

    internal static FunctionKeyShortcuts Read(string root, CancellationToken cancelled = default, Action<string>? warn = null, IReadOnlyCollection<string>? imported = null)
    {
        var shortcuts = new FunctionKeyShortcuts();
        if (string.IsNullOrWhiteSpace(root)) return shortcuts;
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        for (int i = 0; i < 12; i++)
        {
            cancelled.ThrowIfCancellationRequested();
            Keys prefix = Keys.F1 + i;
            if (prefix == Keys.F5) continue;
            string directory = Path.Combine(root, $"F{i + 1}");
            if (!Directory.Exists(directory)) continue;
            shortcuts._targets[(prefix, Keys.Enter)] = directory;
            try {
                foreach (string path in Directory.EnumerateFiles(directory)) {
                    cancelled.ThrowIfCancellationRequested();
                    string key = Path.GetFileNameWithoutExtension(path);
                    if (key.Length != 1 || !char.IsAsciiLetterOrDigit(key[0])) continue;
                    var chord = (prefix, (Keys)char.ToUpperInvariant(key[0]));
                    string ext = Path.GetExtension(path);
                    if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) shortcuts._targets[chord] = path;
                    else if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) shortcuts._targets.TryAdd(chord, path);
                }
            } catch (Exception error) when (warn != null && error is IOException or UnauthorizedAccessException) {
                warn(error.Message);
            }
        }
        if (imported is { Count: > 0 }) {
            var known = imported.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in shortcuts.Entries.Where(entry => known.Contains(entry.Source)).ToArray()) {
                var chord = ActionHotkeyChord.Parse(entry.Chord)!.Value;
                shortcuts._targets.Remove(((Keys)chord.Prefix, (Keys)chord.Key));
            }
        }
        shortcuts._prefixes.UnionWith(shortcuts._targets.Keys.Select(pair => pair.Item1));
        return shortcuts;
    }
}

internal enum AssistantOperation { Stroke, Text, Wrap, Translate, Listary, Topmost, Opacity, Shortcut, Release, Desktop, WeChat, Expand, RunAction }
internal readonly record struct AssistantCommand(AssistantOperation Kind, Keys First = Keys.None, Keys Second = Keys.None, string Text = "", Keys Third = Keys.None)
{
    internal ActionHotkeyChord Chord { get; init; }
    internal KeyboardExpansion? Replacement { get; init; }
    internal static AssistantCommand Stroke(Keys first, Keys second = Keys.None) => new(AssistantOperation.Stroke, first, second);
}
internal readonly record struct AssistantDecision(bool Suppress, AssistantCommand? Command = null);

// States belong to one hook thread. The text trigger only tracks progress through the configured abbreviation.
internal sealed class KeyboardAssistantState(KeyboardAssistantSettings settings, FunctionKeyShortcuts shortcuts)
{
    private readonly HashSet<Keys> _held = [];
    private readonly Dictionary<Keys, AssistantCommand?> _consumed = [];
    private Keys _prefix;
    private bool _used;
    private nint _prefixTarget, _target;
    private long? _escape;
    private readonly ExpansionMatcher _expansions = new(settings.ExpansionRules);

    internal void Seed(IEnumerable<int> held) { foreach (int key in held) _held.Add((Keys)key); }
    internal bool IsHeld(Keys key) => _held.Contains(key);
    internal uint Modifiers =>
        (_held.Contains(Keys.LMenu) || _held.Contains(Keys.RMenu) ? 1u : 0) |
        (_held.Contains(Keys.LControlKey) || _held.Contains(Keys.RControlKey) ? 2u : 0) |
        (_held.Contains(Keys.LShiftKey) || _held.Contains(Keys.RShiftKey) ? 4u : 0) |
        (_held.Contains(Keys.LWin) || _held.Contains(Keys.RWin) ? 8u : 0);
    internal Keys[] HeldModifiers() => _held.Where(key => key is Keys.LWin or Keys.RWin or >= Keys.LShiftKey and <= Keys.RMenu).ToArray();

    internal AssistantDecision Receive(ActionKeyEvent input, int scan, nint target, Func<bool> readerMatches, Func<uint, Keys, bool> reserved,
        KeyboardAssistantBindings.Keys? bindings = null, Func<uint, Keys, bool>? functionKey = null)
    {
        if (input.Injected) return default;
        Keys key = (Keys)input.Key;
        if (_target != target)
        {
            _target = target; _expansions.Reset(); _escape = null;
            if (_prefix != Keys.None) { _used = true; _prefixTarget = 0; }
        }
        if (!input.Down)
        {
            _held.Remove(key);
            if (_consumed.Remove(key)) return new(true);
            if (key != _prefix || _prefix == Keys.None) return default;
            _prefix = Keys.None;
            return new(true, !_used && target != 0 && target == _prefixTarget ? AssistantCommand.Stroke(key) : null);
        }

        bool repeat = !_held.Add(key);
        if (_consumed.TryGetValue(key, out var repeated))
        {
            if (repeated == null || _prefix != Keys.CapsLock || target != _prefixTarget) return new(true);
            var chord = new ActionHotkeyChord(Modifiers, (uint)key, (uint)_prefix);
            if (bindings?.TryGet(chord, out _) == true) return new(true);
            return new(true, LegacyCaps(key, Modifiers) == repeated ? repeated : null);
        }
        if (_prefix != Keys.None && key == _prefix) return new(true);
        if (target == 0) return default;

        uint mods = Modifiers;
        if (functionKey?.Invoke(mods, key) == true) { _used = true; _escape = null; _expansions.Reset(); return default; }
        if (_prefix != Keys.None && target == _prefixTarget && bindings != null) {
            var chord = new ActionHotkeyChord(mods, (uint)key, (uint)_prefix);
            if (bindings.TryGet(chord, out bool enabled)) {
                // A disabled explicit rule also masks the same binding in an older assistant profile.
                _used = true;
                return enabled && !repeat ? Consume(key, new AssistantCommand(AssistantOperation.RunAction) { Chord = chord }) : default;
            }
        }
        if (reserved(mods, key) || (_prefix == Keys.None && bindings?.TryGet(new(mods, (uint)key), out _) == true))
        {
            if (_prefix != Keys.None) _used = true;
            _escape = null;
            _expansions.Reset();
            return default;
        }
        if (settings.DoubleEscape && key == Keys.Escape && !repeat)
        {
            bool twice = _escape is { } last && input.Milliseconds - last is >= 0 and < 400;
            _escape = twice ? null : input.Milliseconds;
            if (twice) foreach (var modifier in HeldModifiers()) _held.Remove(modifier);
            _expansions.Reset();
            return new(false, twice ? new(AssistantOperation.Release) : null);
        }
        if (key != Keys.Escape) _escape = null;

        if (_prefix != Keys.None && target == _prefixTarget)
        {
            if (key is >= Keys.LShiftKey and <= Keys.RMenu or Keys.LWin or Keys.RWin) return default;
            _used = true;
            AssistantCommand? command = null;
            if (_prefix == Keys.CapsLock && settings.CapsLayer) command = LegacyCaps(key, mods);
            else if (mods == 0 && _prefix == Keys.F5 && key == Keys.W && settings.WeChatShortcut) command = new(AssistantOperation.WeChat);
            else if (mods == 0 && shortcuts.Target(_prefix, key) is { } path) command = new(AssistantOperation.Shortcut, Text: path);
            if (command != null && !repeat) return Consume(key, command.Value);
            return default;
        }
        if (!repeat && mods == 0 && _prefix == Keys.None && (settings.CapsLayer && key == Keys.CapsLock
            || settings.WeChatShortcut && key == Keys.F5 || shortcuts.HasPrefix(key) || bindings?.HasPrefix((uint)key) == true))
        {
            _prefix = key; _used = false; _prefixTarget = target; _expansions.Reset(); return new(true);
        }
        if (repeat) {
            // Autorepeat produces text in the foreground editor but must not retrigger a shortcut.
            _expansions.Receive(key, mods);
            return default;
        }
        if (settings.Symbols)
        {
            if (scan == 0x29 && (mods == 2 && _held.Contains(Keys.LControlKey) || mods == 8 && _held.Contains(Keys.LWin)))
                return Consume(key, new(AssistantOperation.Text, Text: mods == 2 ? "```" : "`"));
            if (mods == 4 && key == Keys.D9 && _held.Contains(Keys.LShiftKey))
                return Consume(key, new(AssistantOperation.Text, Keys.Left, Text: "()"));
        }
        if (settings.DesktopShortcut && mods == 3 && key == Keys.D) return Consume(key, new(AssistantOperation.Desktop));
        if (mods == 0 && key == Keys.Enter && settings.ReaderTitle.Length > 0 && readerMatches())
            return Consume(key, AssistantCommand.Stroke(Keys.N));
        if (_expansions.Receive(key, mods) is { } match)
            return new(false, new AssistantCommand(AssistantOperation.Expand) { Replacement = match });
        return default;
    }

    private AssistantDecision Consume(Keys key, AssistantCommand command)
    {
        _consumed[key] = command.Kind == AssistantOperation.Stroke && _prefix == Keys.CapsLock ? command : null;
        _expansions.Reset();
        return new(true, command);
    }

    private static AssistantCommand? LegacyCaps(Keys key, uint mods)
    {
        if (mods == 1) return key switch {
            Keys.Oemcomma => AssistantCommand.Stroke(Keys.Home, Keys.Shift | Keys.End),
            Keys.Back => AssistantCommand.Stroke(Keys.Control | Keys.A, Keys.Delete), _ => null };
        if (mods != 0) return null;
        return key switch {
            Keys.E => AssistantCommand.Stroke(Keys.Up), Keys.D => AssistantCommand.Stroke(Keys.Down),
            Keys.S => AssistantCommand.Stroke(Keys.Left), Keys.F => AssistantCommand.Stroke(Keys.Right),
            Keys.A => AssistantCommand.Stroke(Keys.Control | Keys.Left), Keys.G => AssistantCommand.Stroke(Keys.Control | Keys.Right),
            Keys.OemSemicolon => AssistantCommand.Stroke(Keys.Home), Keys.P => AssistantCommand.Stroke(Keys.End),
            Keys.I => AssistantCommand.Stroke(Keys.Shift | Keys.Up), Keys.K => AssistantCommand.Stroke(Keys.Shift | Keys.Down),
            Keys.J => AssistantCommand.Stroke(Keys.Shift | Keys.Left), Keys.L => AssistantCommand.Stroke(Keys.Shift | Keys.Right),
            Keys.H => AssistantCommand.Stroke(Keys.Shift | Keys.Control | Keys.Left), Keys.OemPeriod => AssistantCommand.Stroke(Keys.Shift | Keys.Control | Keys.Right),
            Keys.U => AssistantCommand.Stroke(Keys.Shift | Keys.Home), Keys.O => AssistantCommand.Stroke(Keys.Shift | Keys.End),
            Keys.W => AssistantCommand.Stroke(Keys.Control | Keys.Back), Keys.R => AssistantCommand.Stroke(Keys.Control | Keys.Delete),
            Keys.Back => new(AssistantOperation.Stroke, Keys.Home, Keys.Shift | Keys.End, Third: Keys.Delete),
            Keys.Space => AssistantCommand.Stroke(Keys.Enter), Keys.Enter => AssistantCommand.Stroke(Keys.End, Keys.Enter),
            Keys.OemQuotes => new(AssistantOperation.Wrap, Text: "\"\""), Keys.D9 => new(AssistantOperation.Wrap, Text: "()"),
            Keys.OemOpenBrackets => new(AssistantOperation.Wrap, Text: "{}"), Keys.OemCloseBrackets => new(AssistantOperation.Wrap, Text: "[]"),
            Keys.Q => new(AssistantOperation.Listary), Keys.F3 => new(AssistantOperation.Translate),
            Keys.F4 => new(AssistantOperation.Opacity), Keys.F6 => new(AssistantOperation.Topmost), _ => null };
    }
}
