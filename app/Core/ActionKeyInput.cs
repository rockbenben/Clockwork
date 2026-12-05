using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionKeyboardChord(ushort[] CtrlKeys, ushort[] Keys)
{
    public string Serialize() => JsonSerializer.Serialize(this);
}
public sealed record ActionKeyInputRequest(ActionKeyboardChord Chord, long Repeat, long Interval, long HoldMs);
public sealed class ActionKeyInputCleanupException(Exception error) : InvalidOperationException(Strings.Get("Flow_KeyInputCleanup") + " " + error.Message, error);
public interface IActionKeyInputSession : IDisposable
{
    void Stroke(ActionKeyboardChord chord, long holdMs, Func<int, bool> wait);
}

public static class ActionKeyInput
{
    public const string Key = "sys:keyInput";
    public static readonly ActionModule Module = new(Key, "Flow_KeyInput", [
        new("keys", ActionValueType.Text, "Flow_KeyInputKeys", LiteralOnly: true), new("repeat", ActionValueType.Integer, "Flow_KeyInputRepeat", "1"),
        new("interval", ActionValueType.Integer, "Flow_KeyInputInterval", "1"), new("holdMs", ActionValueType.Integer, "Flow_KeyInputHold", "-1")
    ], []);
    public static bool Modifier(int key) => key is 0x10 or 0x11 or 0x12 or 0x5b or 0x5c or >= 0xa0 and <= 0xa5;
    public static bool KeyboardKey(int key) => key is > 0 and < 255 && key is not (1 or 2 or 4 or 5 or 6);
    public static ActionKeyboardChord Parse(string json)
    {
        try {
            using var document = JsonDocument.Parse(json); var root = document.RootElement;
            var names = root.EnumerateObject().Select(p => p.Name).ToArray();
            if (names.Length != 2 || !names.Contains("CtrlKeys") || !names.Contains("Keys")) throw ActionModules.Invalid("keys");
            ushort[] Read(string name) => root.GetProperty(name).EnumerateArray().Select(n => checked((ushort)n.GetInt32())).ToArray();
            var chord = new ActionKeyboardChord(Read("CtrlKeys"), Read("Keys")); Validate(chord); return chord;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException) { throw ActionModules.Invalid("keys: " + ex.Message); }
    }
    public static void Validate(ActionKeyboardChord chord)
    {
        if (chord.CtrlKeys == null || chord.Keys == null || chord.Keys.Length + chord.CtrlKeys.Length == 0 || chord.CtrlKeys.Any(k => !Modifier(k))
            || chord.Keys.Any(k => !KeyboardKey(k) || Modifier(k)) || chord.CtrlKeys.Concat(chord.Keys).Distinct().Count() != chord.CtrlKeys.Length + chord.Keys.Length)
            throw ActionModules.Invalid("keys");
    }
    public static long Duration(long value, string key) => value >= (key == "holdMs" ? -1 : 0) ? value : throw ActionModules.Invalid(key);
    public static void ValidateStep(ActionProgramStep step)
    {
        foreach (var port in Module.Inputs) {
            var binding = step.Inputs.GetValueOrDefault(port.Key); string value = binding?.Value ?? port.DefaultValue;
            try {
                if (port.Key == "keys") {
                    if (binding?.Variable.Length > 0) throw ActionModules.Invalid(port.Key);
                    Parse(value);
                }
                else if (binding?.Variable.Length is null or 0 && !value.StartsWith('$')) {
                    long literal;
                    try { literal = (long)ActionParameters.ConvertValue(value, port.Type); }
                    catch (System.IO.InvalidDataException) { continue; }
                    Duration(literal, port.Key);
                }
            }
            catch (Exception ex) { throw new ActionExpressionException(ActionExpressionStage.Conversion, value, 0, value.Length, ex.Message, ex).AtStep(step, port.Key); }
        }
    }
    public static ActionModuleResult Execute(ActionKeyInputRequest request, Func<IActionKeyInputSession>? create, Func<int, bool> wait, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        void Wait(long value) { while (value > 0) { Check(); int slice = (int)Math.Min(value, 50); if (!wait(slice)) throw new OperationCanceledException(); value -= slice; } Check(); }
        Check();
        try {
            Validate(request.Chord); Duration(request.Repeat, "repeat"); Duration(request.Interval, "interval"); Duration(request.HoldMs, "holdMs");
            if (request.Repeat == 0) return new(true, new());
            if (create == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            using var session = create();
            for (long i = 0; i < request.Repeat; i++) { Check(); if (i > 0) Wait(request.Interval); session.Stroke(request.Chord, Math.Max(0, request.HoldMs), wait); }
            Check(); return new(true, new());
        }
        catch (OperationCanceledException) { throw; }
        catch (ActionKeyInputCleanupException) { throw; }
        catch (Exception ex) { return new(false, new(), Strings.Get("Flow_KeyInput") + ": " + ex.Message); }
    }
}
