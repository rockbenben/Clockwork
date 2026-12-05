using System.Globalization;
using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionSendKeys
{
    public const string Key = "sys:sendKeys";
    public static readonly ActionModule Module = new(Key, "Flow_SendKeys", [new("keys", ActionValueType.Text, "Flow_SendKeysSequence")], []);
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase) {
        "BACKSPACE", "BS", "BKSP", "BREAK", "CAPSLOCK", "DELETE", "DEL", "DOWN", "END", "ENTER", "ESC", "ESCAPE", "HELP", "HOME",
        "INSERT", "INS", "LEFT", "NUMLOCK", "PGDN", "PGUP", "PRTSC", "RIGHT", "SCROLLLOCK", "TAB", "UP", "CLEAR",
        "ADD", "SUBTRACT", "MULTIPLY", "DIVIDE"
    };

    // SendWait parses into a shared queue. Reject malformed input before it can leave a partial queue for a later call.
    public static string Validate(string keys)
    {
        try { ActionOutputText.Content(keys); }
        catch (Exception ex) { throw new ArgumentException(Strings.Get("Flow_SendKeysFailed") + " " + ex.Message, ex); }
        int depth = 0;
        int[] held = new int[3];
        void Invalid(int offset) => throw new ArgumentException(Strings.Get("Flow_SendKeysFailed") + " " + Strings.Lf("Flow_SendKeysSyntax", offset + 1));
        void Release(int level) { for (int m = 0; m < held.Length; m++) if (held[m] == level) held[m] = 0; }
        for (int i = 0; i < keys.Length; i++) {
            char c = keys[i]; int modifier = c switch { '+' => 0, '^' => 1, '%' => 2, _ => -1 };
            if (modifier >= 0) { if (held[modifier] != 0) Invalid(i); held[modifier] = -1; continue; }
            if (c == '(') {
                if (++depth > 3) Invalid(i);
                for (int m = 0; m < held.Length; m++) if (held[m] == -1) held[m] = depth;
                continue;
            }
            if (c == ')') { if (depth == 0) Invalid(i); Release(depth--); continue; }
            if (c == '}') Invalid(i);
            if (c == '{') {
                int start = i, end = i + 1;
                if (end < keys.Length && keys[end] == '}' && keys.IndexOf('}', end + 1) >= 0) end++;
                while (end < keys.Length && keys[end] != '}' && !char.IsWhiteSpace(keys[end])) end++;
                if (end == keys.Length) Invalid(start);
                string name = keys[(i + 1)..end];
                bool function = name.Length is 2 or 3 && name[0] is 'f' or 'F'
                    && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int f) && f is >= 1 and <= 16
                    && name[1..] == f.ToString(CultureInfo.InvariantCulture);
                if (name.Length != 1 && !Names.Contains(name) && !function) Invalid(start);
                if (char.IsWhiteSpace(keys[end])) {
                    while (end < keys.Length && char.IsWhiteSpace(keys[end])) end++;
                    int digits = end;
                    while (end < keys.Length && char.IsDigit(keys[end])) end++;
                    if (end > digits && !int.TryParse(keys.AsSpan(digits, end - digits), NumberStyles.None, CultureInfo.InvariantCulture, out _)) Invalid(digits);
                }
                if (end == keys.Length || keys[end] != '}') Invalid(start);
                i = end;
            }
            if (c != '~') Release(-1);
        }
        if (depth != 0) Invalid(keys.Length);
        return keys;
    }

    public static ActionModuleResult Execute(string keys, Action<string, Func<bool>>? send, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        try {
            Validate(keys);
            if (keys.Length > 0) {
                if (send == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                send(keys, cancelled);
            }
            Check(); return new(true, new());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new(), Strings.Get("Flow_SendKeysFailed") + " keys: " + ex.Message); }
    }
}
