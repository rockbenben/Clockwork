using System.Globalization;
using System.IO;
using System.Text;
using Clockwork.I18n;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Core;

public static partial class ActionInputScript
{
    internal const int TextLimit = 65536, InstructionLimit = 1024;
    private static readonly Dictionary<string, ActionInputScriptKind> Commands = new(StringComparer.OrdinalIgnoreCase) {
        ["input"] = ActionInputScriptKind.Input, ["input2"] = ActionInputScriptKind.Input2, ["sendkeys"] = ActionInputScriptKind.SendKeys,
        ["delay"] = ActionInputScriptKind.Delay, ["paste"] = ActionInputScriptKind.Paste, ["keydown"] = ActionInputScriptKind.KeyDown,
        ["keyup"] = ActionInputScriptKind.KeyUp, ["keypress"] = ActionInputScriptKind.KeyPress, ["hotkey"] = ActionInputScriptKind.Hotkey,
        ["moveto"] = ActionInputScriptKind.MoveTo, ["move"] = ActionInputScriptKind.Move, ["click"] = ActionInputScriptKind.Click,
        ["dbclick"] = ActionInputScriptKind.DoubleClick, ["down"] = ActionInputScriptKind.Down, ["up"] = ActionInputScriptKind.Up,
        ["wheel"] = ActionInputScriptKind.Wheel, ["wheeldelta"] = ActionInputScriptKind.WheelDelta,
        ["hwheel"] = ActionInputScriptKind.HorizontalWheel, ["hwheeldelta"] = ActionInputScriptKind.HorizontalWheelDelta,
        ["pastefile"] = ActionInputScriptKind.PasteFile, ["pasteimage"] = ActionInputScriptKind.PasteImage,
    };
    public static ActionInputScriptPlan Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new List<ActionInputScriptInstruction>();
        var heldKeys = new Dictionary<ushort, ActionInputScriptInstruction>(); var heldButtons = new Dictionary<string, ActionInputScriptInstruction>(StringComparer.Ordinal);
        ActionInputScriptException Error(int line, int offset, int length, Exception? inner = null) => new(source, line, offset, length, inner);
        if (source.Length > TextLimit) throw Error(1, 0, source.Length);
        int start = 0, number = 1;
        for (int at = 0; at <= source.Length; at++)
        {
            bool alias = at + 1 < source.Length && source[at] == ';' && source[at + 1] == ';';
            if (at < source.Length && source[at] is not ('\r' or '\n') && !alias) continue;
            string line = source[start..at];
            try { ActionOutputText.Content(line); }
            catch (Exception error) { throw Error(number, start, at - start, error); }
            if (!string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                try
                {
                    if (result.Count == InstructionLimit) throw Invalid();
                    int colon = line.IndexOf(':');
                    if (colon < 0 || !Commands.TryGetValue(line[..colon].Trim(), out var kind)) throw Invalid();
                    var instruction = Read(kind, line[(colon + 1)..], number, start, at - start); result.Add(instruction);
                    switch (kind)
                    {
                        case ActionInputScriptKind.KeyDown: heldKeys.TryAdd(KeyIdentity((ushort)instruction.Number), instruction); break;
                        case ActionInputScriptKind.KeyUp: heldKeys.Remove(KeyIdentity((ushort)instruction.Number)); break;
                        case ActionInputScriptKind.Down: heldButtons.TryAdd(instruction.Button, instruction); break;
                        case ActionInputScriptKind.Up: heldButtons.Remove(instruction.Button); break;
                    }
                }
                catch (Exception error) { throw Error(number, start, at - start, error); }
            }
            if (alias || at + 1 < source.Length && source[at] == '\r' && source[at + 1] == '\n') at++;
            start = at + 1; number++;
        }
        var unclosed = heldKeys.Values.Concat(heldButtons.Values).OrderBy(i => i.Offset).FirstOrDefault();
        if (unclosed != null) throw Error(unclosed.Line, unclosed.Offset, unclosed.Length);
        return new(source, result);
    }
    private static Exception Invalid() => new InvalidDataException(Strings.Get("Input_Invalid"));
    internal static ushort KeyIdentity(ushort key) => key switch { 0x10 => 0xa0, 0x11 => 0xa2, 0x12 => 0xa4, _ => key };
    private static ushort KeyboardKey(string text)
    {
        text = text.Trim(); int value;
        if (text.StartsWith('#')) {
            if (!int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out value)) throw Invalid();
        }
        else
        {
            value = text.ToLowerInvariant() switch { "ctrl" or "control" => 0x11, "shift" => 0x10, "alt" => 0x12, "win" => 0x5b, _ => -1 };
            if (value == -1) {
                if (text.Length == 0 || char.IsDigit(text[0]) || text.IndexOfAny([',', '|', '+']) >= 0 || text.Any(char.IsWhiteSpace)
                    || !Enum.TryParse<Keys>(text, true, out var named)) throw Invalid(); value = (int)named;
            }
        }
        return ActionKeyInput.KeyboardKey(value) ? (ushort)value : throw Invalid();
    }
    private static string Escaped(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\') { result.Append(text[i]); continue; }
            if (++i == text.Length) throw Invalid();
            result.Append(text[i] switch { 't' => '\t', 'r' => '\r', 'n' => '\n', '\\' => '\\', _ => throw Invalid() });
        }
        return result.ToString();
    }
    private static ActionInputScriptInstruction Read(ActionInputScriptKind kind, string text, int line, int offset, int length)
    {
        ActionInputScriptInstruction Text(string value) => new(kind, line, offset, length, text: value);
        switch (kind)
        {
            case ActionInputScriptKind.Input:
            case ActionInputScriptKind.Paste: return Text(text);
            case ActionInputScriptKind.Input2: return Text(Escaped(text));
            case ActionInputScriptKind.SendKeys: return Text(ActionSendKeys.Validate(text));
            case ActionInputScriptKind.Delay:
            case ActionInputScriptKind.Wheel:
            case ActionInputScriptKind.WheelDelta:
            case ActionInputScriptKind.HorizontalWheel:
            case ActionInputScriptKind.HorizontalWheelDelta:
                if (!int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) || kind == ActionInputScriptKind.Delay && value < 0) throw Invalid();
                return new(kind, line, offset, length, number: value);
            case ActionInputScriptKind.KeyDown:
            case ActionInputScriptKind.KeyUp:
            case ActionInputScriptKind.KeyPress: return new(kind, line, offset, length, number: KeyboardKey(text));
            case ActionInputScriptKind.Hotkey:
                var keys = text.Split('+').Select(KeyboardKey).ToArray();
                var chord = new ActionKeyboardChord(keys.Where(k => ActionKeyInput.Modifier(k)).ToArray(), keys.Where(k => !ActionKeyInput.Modifier(k)).ToArray());
                ActionKeyInput.Validate(chord);
                if (keys.Select(KeyIdentity).Distinct().Count() != keys.Length) throw Invalid();
                return new(kind, line, offset, length, modifiers: chord.CtrlKeys, keys: chord.Keys);
            case ActionInputScriptKind.MoveTo:
            case ActionInputScriptKind.Move:
                var coordinates = ActionMouse.Coordinates(text);
                if (kind == ActionInputScriptKind.Move && coordinates.Any(c => c.Percent)) throw Invalid();
                foreach (var coordinate in coordinates.Where(c => !c.Percent)) _ = checked((int)Math.Round(coordinate.Value, MidpointRounding.AwayFromZero));
                return new(kind, line, offset, length, coordinates: coordinates);
            case ActionInputScriptKind.Click:
            case ActionInputScriptKind.DoubleClick:
            case ActionInputScriptKind.Down:
            case ActionInputScriptKind.Up:
                string button = text.Trim().ToLowerInvariant(); if (button is not ("left" or "right" or "middle" or "x1" or "x2")) throw Invalid();
                return new(kind, line, offset, length, button: button);
            case ActionInputScriptKind.PasteFile:
            case ActionInputScriptKind.PasteImage:
                var paths = (kind == ActionInputScriptKind.PasteFile ? text.Split(';') : [text]).Select(path => {
                    if (string.IsNullOrWhiteSpace(path) || path.Contains('"')) throw Invalid(); return Path.GetFullPath(path);
                }).ToArray();
                return new(kind, line, offset, length, paths: paths);
            default: throw Invalid();
        }
    }
}
