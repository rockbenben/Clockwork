using System.Globalization;
using Clockwork.I18n;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Core;

public sealed record ActionKeyboardOptions(string Operation, IReadOnlySet<int> Keys, int Modifiers, long MaximumMs,
    bool FilterEvent, bool WaitKeyUp, bool IgnoreSimulated, string Help, string FontFamily, string Location, bool MouseThrough);
public readonly record struct ActionKeyEvent(int Key, bool Down, bool Injected, long Milliseconds, bool Mouse = false);
public interface IActionKeyboardSource : IDisposable
{
    void Start(ActionKeyboardState state);
    Exception? Error { get; }
}

// The hook only supplies events; expression evaluation, UI and output writes stay on the action worker.
public sealed class ActionKeyboardState(ActionKeyboardOptions options)
{
    internal const int Wheel = -1;
    private readonly object _gate = new();
    private readonly HashSet<int> _physical = [], _simulated = [];
    private int _last, _matched;
    private bool _matchedInjected, _complete;
    private long _pressed, _hold;
    private long? _started;
    public void Begin(long started) { lock (_gate) _started = started; }
    public void Seed(IEnumerable<int> keys)
    {
        lock (_gate)
        {
            foreach (int key in keys) if (!IsMouse(key)) _physical.Add(key);
            if (options.Operation == "waitAllKeyUp" && _physical.Count == 0) _complete = true;
        }
    }
    internal static bool IsMouse(int key) => key is 1 or 2 or 4 or 5 or 6 or Wheel;
    private bool Filter(int key) => options.FilterEvent && (options.Modifiers & (key switch {
        17 or 162 or 163 => 1, 16 or 160 or 161 => 2, 18 or 164 or 165 => 4, 91 or 92 => 8, _ => 0 })) == 0;
    public bool Receive(ActionKeyEvent e)
    {
        lock (_gate)
        {
            if (_complete || _started is { } started && options.MaximumMs > 0 && e.Milliseconds - started >= options.MaximumMs
                || e.Injected && (options.IgnoreSimulated || options.Operation == "waitAllKeyUp")) return false;
            bool newPress = true;
            if (!e.Mouse)
            {
                var held = e.Injected ? _simulated : _physical;
                if (e.Down) newPress = held.Add(e.Key); else held.Remove(e.Key);
            }
            if (options.Operation == "waitAllKeyUp")
            {
                if (!e.Mouse && !e.Down && _physical.Count == 0) _complete = true;
                return false;
            }
            if (e.Down) _last = e.Key;
            if (_matched != 0)
            {
                if (e.Mouse || e.Key != _matched || e.Injected != _matchedInjected) return false;
                if (!e.Down) { _hold = Math.Max(0, e.Milliseconds - _pressed); _complete = true; }
                return Filter(e.Key);
            }
            // Starting on a repeat could swallow the release of a press already delivered to another program.
            if (!e.Down || !newPress) return false;
            bool target = options.Keys.Count == 0 ? !e.Mouse : options.Keys.Contains(e.Key)
                || e.Key is 160 or 161 && options.Keys.Contains(16)
                || e.Key is 162 or 163 && options.Keys.Contains(17)
                || e.Key is 164 or 165 && options.Keys.Contains(18);
            if (!target || (Modifiers() & options.Modifiers) != options.Modifiers) return false;
            _matched = e.Key; _matchedInjected = e.Injected; _pressed = e.Milliseconds;
            if (!options.WaitKeyUp || e.Mouse) _complete = true;
            return !e.Mouse && Filter(e.Key);
        }
    }
    private int Modifiers()
    {
        bool Has(params int[] keys) => keys.Any(key => _physical.Contains(key) || !options.IgnoreSimulated && _simulated.Contains(key));
        return (Has(17, 162, 163) ? 1 : 0) | (Has(16, 160, 161) ? 2 : 0) | (Has(18, 164, 165) ? 4 : 0) | (Has(91, 92) ? 8 : 0);
    }
    public bool Complete { get { lock (_gate) return _complete; } }
    public ActionModuleResult Result(string? error = null)
    {
        lock (_gate)
        {
            var values = new Dictionary<string, object> { ["isSuccess"] = _complete && error == null };
            if (options.Operation == "waitKeyDown")
            {
                int key = _complete && error == null ? _matched : _last;
                values["keyCode"] = key == Wheel ? "wheel" : key == 0 ? "None" : ((Keys)key).ToString();
                values["keyValue"] = key == Wheel ? 0L : (long)key;
                values["holdTimeMs"] = _complete ? _hold : 0L;
            }
            return new(_complete && error == null, values, error);
        }
    }
}

public static class ActionKeyboardWait
{
    public const string Key = "sys:waitKeyboard";
    public static readonly string[] Operations = ["waitKeyDown", "waitAllKeyUp"];
    public static readonly string[] Locations = ["CenterScreen", "TopLeft", "TopCenter", "TopRight", "LeftCenter", "RightCenter", "BottomLeft", "BottomCenter", "BottomRight"];
    public static readonly ActionModule Module = new(Key, "Flow_WaitKeyboard",
        [new("operation", ActionValueType.Text, "Flow_KeyOperation", "waitKeyDown"), new("waitingKeys", ActionValueType.Text, "Flow_KeyTargets"),
         new("modifierKeys", ActionValueType.Text, "Flow_KeyModifiers"), new("maxWaitSeconds", ActionValueType.Number, "Flow_WaitSeconds", "0"),
         new("filterEvent", ActionValueType.Boolean, "Flow_KeyFilter", "true"), new("waitKeyUp", ActionValueType.Boolean, "Flow_KeyRelease", "false"),
         new("ignoreSimulated", ActionValueType.Boolean, "Flow_KeyIgnoreSimulated", "false"), new("help", ActionValueType.Text, "Flow_KeyHelp", "请按键..."),
         new("fontfamily", ActionValueType.Text, "Flow_KeyFont"), new("winLocation", ActionValueType.Text, "Flow_WaitLocation", "TopCenter"),
         new("mouseThrough", ActionValueType.Boolean, "Flow_KeyMouseThrough", "true"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("keyCode", ActionValueType.Text, "Flow_KeyName"),
         new("keyValue", ActionValueType.Integer, "Flow_KeyValue"), new("holdTimeMs", ActionValueType.Integer, "Flow_KeyHold")]);
    private static bool FixedAllUp(ActionProgramStep step) => step.Inputs.GetValueOrDefault("operation") is { Variable.Length: 0, Value: "waitAllKeyUp" };
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || !FixedAllUp(step) || key is "operation" or "maxWaitSeconds" or "stopIfFail";
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || !FixedAllUp(step) || key == "isSuccess";
    public static (string Key, string Label)[] Choices(string key) => (key == "operation" ? Operations : key == "winLocation" ? Locations : [])
        .Select(value => (value, key == "operation" ? "Flow_Key_" + value : "Flow_Wait_" + value)).ToArray();
    public static IReadOnlySet<int> ParseKeys(string value)
    {
        var result = new HashSet<int>();
        foreach (string token in Tokens(value))
        {
            if (token.Equals("wheel", StringComparison.OrdinalIgnoreCase)) { result.Add(ActionKeyboardState.Wheel); continue; }
            int key;
            if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var numeric)) key = numeric;
            else if (Enum.TryParse<Keys>(token, true, out var parsed) && Enum.IsDefined(parsed)) key = (int)parsed;
            else throw ActionModules.Invalid("waitingKeys");
            key = key switch { (int)Keys.Control => 17, (int)Keys.Shift => 16, (int)Keys.Alt => 18, _ => key };
            if (key is < 1 or > 254) throw ActionModules.Invalid("waitingKeys");
            result.Add(key);
        }
        return result;
    }
    private static IEnumerable<string> Tokens(string value) => string.IsNullOrWhiteSpace(value) ? [] : value.Split(',').Select(s => s.Trim());
    public static int ParseModifiers(string value)
    {
        int result = 0;
        foreach (string token in Tokens(value)) result |= token.ToLowerInvariant() switch {
            "ctrl" => 1, "shift" => 2, "alt" => 4, "win" => 8, _ => throw ActionModules.Invalid("modifierKeys") };
        return result;
    }
    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("operation");
    public static string Location(string value) => Locations.Contains(value) ? value : throw ActionModules.Invalid("winLocation");
    public static string FontFamilyNames(string value) => value.IndexOfAny([':', '/', '\\', '#']) < 0
        ? value : throw ActionModules.Invalid("fontfamily");
    public static ActionModuleResult Execute(ActionKeyboardOptions options, Func<ActionKeyboardOptions, IActionKeyboardSource>? create,
        Func<ActionKeyboardOptions, IDisposable>? showPrompt, Func<bool> cancelled, Func<int, bool> wait, Func<long> clock)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); var state = new ActionKeyboardState(options);
        try
        {
            if (create == null) throw new InvalidOperationException(Strings.Get("Flow_KeyUnavailable"));
            using var prompt = options.Operation == "waitKeyDown" && options.Help.Length > 0
                ? (showPrompt ?? throw new InvalidOperationException(Strings.Get("Flow_KeyUnavailable")))(options) : null;
            using var source = create(options);
            Check(); long started = clock(); state.Begin(started); source.Start(state); Check();
            while (true)
            {
                Check(); if (source.Error is { } error) throw error;
                if (state.Complete) return state.Result();
                long elapsed = Math.Max(0, clock() - started);
                if (options.MaximumMs > 0 && elapsed >= options.MaximumMs) return state.Result(Strings.Get("Flow_WaitTimeout"));
                int slice = options.MaximumMs == 0 ? 10 : (int)Math.Min(10, options.MaximumMs - elapsed);
                if (!wait(slice)) throw new OperationCanceledException();
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return state.Result(ex.Message); }
    }
}
