using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed partial class ActionInputScriptNative : IActionInputScriptSession
{
    private readonly ActionInputScriptPlan _plan;
    private readonly IInputScriptPlatform _api;
    private readonly Func<bool> _shutdown;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Dictionary<ushort, (ushort Key, ActionInputScriptInstruction Row)> _keys = [];
    private readonly Dictionary<int, ActionInputScriptInstruction> _buttons = [];
    private readonly List<(string Text, ActionInputScriptInstruction Row)> _unicode = [];
    private IDisposable? _clipboard;
    private bool _locked, _disposed;
    private int _index;
    private ActionInputScriptInstruction? _row;
    private ActionMousePoint? _expectedPosition;

    internal ActionInputScriptNative(ActionInputScriptPlan plan, IInputScriptPlatform api, Func<bool> cancelled, Func<bool> shutdown)
    {
        _plan = plan; _api = api; _shutdown = shutdown;
        bool Stopped() => cancelled() || shutdown();
        try {
            if (Stopped()) throw new OperationCanceledException();
            if (plan.Instructions.Any(i => i.Kind is ActionInputScriptKind.Paste or ActionInputScriptKind.PasteFile or ActionInputScriptKind.PasteImage)) _clipboard = api.Clipboard(Stopped);
            if (!api.Enter(Stopped)) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy")); _locked = true;
            if (Stopped()) throw new OperationCanceledException();
        }
        catch (Exception failure) {
            try { Dispose(); } catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }
    private void Check()
    {
        if (_disposed || Environment.CurrentManagedThreadId != _thread) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        if (_shutdown()) throw new OperationCanceledException();
    }
    private bool Owns(ushort key) => _keys.ContainsKey(ActionInputScript.KeyIdentity(key));
    private bool OwnsModifier(ushort key) => key switch {
        0x10 => _keys.ContainsKey(0xa0) || _keys.ContainsKey(0xa1), 0x11 => _keys.ContainsKey(0xa2) || _keys.ContainsKey(0xa3),
        0x12 => _keys.ContainsKey(0xa4) || _keys.ContainsKey(0xa5), _ => Owns(key),
    };
    private void Wait(int milliseconds)
    {
        Check(); while (milliseconds > 0) { int slice = Math.Min(milliseconds, 50); _api.Wait(slice); Check(); milliseconds -= slice; }
    }
    private void PrepareMouse()
    {
        for (int elapsed = 0; _api.HeldModifiers().Any(k => !OwnsModifier(k)); elapsed += 20) {
            Check(); if (elapsed >= 500) throw new InvalidOperationException(Strings.Get("Flow_OutputModifiers")); Wait(20);
        }
        Check();
    }
    private static Exception Rejected() => new InvalidOperationException(Strings.Get("Flow_SendKeysFailed"));
    private void ReleaseUnicode()
    {
        for (int attempt = 0; attempt < 2 && _unicode.Count > 0; attempt++) {
            var pending = _unicode[^1]; if (_api.UnicodeUp(pending.Text) == 1) _unicode.RemoveAt(_unicode.Count - 1);
        }
        if (_unicode.Count > 0) { var row = _unicode[^1].Row; throw new ActionKeyInputCleanupException(new ActionInputScriptException(_plan.Source, row.Line, row.Offset, row.Length, Rejected())); }
    }
    private void Remember(ushort key) => _keys.TryAdd(ActionInputScript.KeyIdentity(key), (key, _row!));
    private uint Batch(ushort[] down, ushort[] up)
    {
        var previous = down.Where(Owns).Select(ActionInputScript.KeyIdentity).ToHashSet();
        uint count = _api.Keys(down, up); int accepted = (int)Math.Min(count, (uint)(down.Length + up.Length));
        foreach (ushort key in down.Take(Math.Min(accepted, down.Length))) if (!previous.Contains(ActionInputScript.KeyIdentity(key))) Remember(key);
        foreach (ushort key in up.Take(Math.Max(0, accepted - down.Length))) _keys.Remove(ActionInputScript.KeyIdentity(key));
        return count;
    }
    private void Chord(IReadOnlyList<ushort> modifiers, IReadOnlyList<ushort> keys)
    {
        using var target = TextSession(); target.Prepare();
        target.Guarded(() => {
            var extraMods = modifiers.Where(k => !OwnsModifier(k)).ToArray(); var extraKeys = keys.Where(k => !Owns(k)).ToArray();
            if (extraMods.Concat(extraKeys).Any(k => _api.KeyDown(ActionInputScript.KeyIdentity(k)))) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
            ushort[] down = [.. extraMods, .. keys], up = [.. extraKeys.Reverse(), .. extraMods.Reverse()];
            if (Batch(down, up) != down.Length + up.Length) throw Rejected();
        });
    }
    private void Key(ushort key, bool down)
    {
        if (!down) {
            ushort identity = ActionInputScript.KeyIdentity(key), released = _keys.TryGetValue(identity, out var held) ? held.Key : key;
            if (_api.Keys([], [released]) != 1) throw Rejected(); _keys.Remove(identity); return;
        }
        using var target = TextSession(); target.Prepare(); target.Guarded(() => {
            if (!Owns(key) && _api.KeyDown(ActionInputScript.KeyIdentity(key))) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
            if (Batch([key], []) != 1) throw Rejected();
        });
    }
    private static int Button(string value) => value switch { "left" => 1, "right" => 2, "middle" => 3, "x1" => 4, "x2" => 5, _ => throw ActionModules.Invalid("button") };
    private void Mouse(int button, bool down)
    {
        if (down) {
            PrepareMouse(); PositionGuard(); if (!_buttons.ContainsKey(button) && _api.MouseDown(button)) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
        }
        uint count = _api.MouseButton(button, down);
        if (count > 0) { if (down) _buttons.TryAdd(button, _row!); else _buttons.Remove(button); }
        if (count != 1) throw Rejected();
    }
    private void PositionGuard() { if (_expectedPosition is { } expected && _api.Position() != expected) throw new InvalidOperationException(Strings.Get("Flow_MouseClipped")); }
    private void Click(int button, int count)
    {
        PrepareMouse(); PositionGuard();
        if (_buttons.ContainsKey(button)) { for (int i = 0; i < count; i++) Mouse(button, true); return; }
        if (_api.MouseDown(button)) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
        uint sent = _api.Click(button, count); if ((sent & 1) != 0) _buttons.TryAdd(button, _row!);
        if (sent != count * 2) throw Rejected();
    }
    public void Execute(ActionInputScriptInstruction instruction)
    {
        Check();
        if (_index >= _plan.Instructions.Count || !ReferenceEquals(_plan.Instructions[_index++], instruction)) throw ActionModules.Invalid("data"); _row = instruction;
        switch (instruction.Kind)
        {
            case ActionInputScriptKind.Input:
            case ActionInputScriptKind.Input2:
            case ActionInputScriptKind.Paste:
                var result = ActionOutputText.Execute(new(instruction.Text, instruction.Kind == ActionInputScriptKind.Paste ? "paste" : "input", 50, 10, 0, false, false),
                    () => TextSession(), _api.Write, ms => { Wait(ms); return true; }, _shutdown);
                if (_unicode.Count > 0) throw new ActionKeyInputCleanupException(new ActionInputScriptException(_plan.Source, instruction.Line, instruction.Offset, instruction.Length, Rejected()));
                if (!result.Success) throw new InvalidOperationException(result.Error); break;
            case ActionInputScriptKind.PasteFile:
            case ActionInputScriptKind.PasteImage:
                result = ActionOutputText.ExecuteClipboardPaste(() => _api.Files(instruction.Paths, instruction.Kind == ActionInputScriptKind.PasteImage, _shutdown),
                    () => TextSession(), _api.Write, ms => { Wait(ms); return true; }, _shutdown);
                if (!result.Success) throw new InvalidOperationException(result.Error); break;
            case ActionInputScriptKind.Delay: Wait((int)instruction.Number); break;
            case ActionInputScriptKind.KeyDown: Key((ushort)instruction.Number, true); break;
            case ActionInputScriptKind.KeyUp: Key((ushort)instruction.Number, false); break;
            case ActionInputScriptKind.KeyPress: Chord([], [(ushort)instruction.Number]); break;
            case ActionInputScriptKind.Hotkey: Chord(instruction.Modifiers, instruction.Keys); break;
            case ActionInputScriptKind.SendKeys:
                using (var target = TextSession()) {
                    target.Prepare(); target.Guarded(() => {
                        _api.SendKeys(instruction.Text);
                        Check();
                        foreach (var owned in _keys.Values.ToArray()) if (!_api.KeyDown(ActionInputScript.KeyIdentity(owned.Key)) && _api.Keys([owned.Key], []) != 1) throw Rejected();
                    });
                }
                break;
            case ActionInputScriptKind.MoveTo:
            case ActionInputScriptKind.Move:
                PrepareMouse(); var point = ActionMouse.Absolute(instruction.Coordinates.ToArray(), instruction.Kind == ActionInputScriptKind.MoveTo ? _api.PrimarySize() : new(1, 1));
                if (instruction.Kind == ActionInputScriptKind.Move) { var current = _api.Position(); point = new(checked(current.X + point.X), checked(current.Y + point.Y)); }
                _api.Move(point); if (_api.Position() != point) throw new InvalidOperationException(Strings.Get("Flow_MouseClipped")); _expectedPosition = point; break;
            case ActionInputScriptKind.Down: Mouse(Button(instruction.Button), true); break;
            case ActionInputScriptKind.Up: Mouse(Button(instruction.Button), false); break;
            case ActionInputScriptKind.Click: Click(Button(instruction.Button), 1); break;
            case ActionInputScriptKind.DoubleClick: Click(Button(instruction.Button), 2); break;
            case ActionInputScriptKind.Wheel:
            case ActionInputScriptKind.WheelDelta:
            case ActionInputScriptKind.HorizontalWheel:
            case ActionInputScriptKind.HorizontalWheelDelta:
                PrepareMouse(); long remaining = instruction.Number * (instruction.Kind is ActionInputScriptKind.Wheel or ActionInputScriptKind.HorizontalWheel ? 120L : 1);
                while (remaining != 0) { Check(); int delta = (int)Math.Clamp(remaining, int.MinValue, int.MaxValue); if (_api.Wheel(delta, instruction.Kind is ActionInputScriptKind.HorizontalWheel or ActionInputScriptKind.HorizontalWheelDelta) != 1) throw Rejected(); remaining -= delta; }
                break;
            default: throw ActionModules.Invalid("data");
        }
        Check();
    }
    public void Dispose()
    {
        if (_disposed) return;
        if (Environment.CurrentManagedThreadId != _thread) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")); _disposed = true;
        var errors = new List<Exception>();
        if (_locked) {
            try { ReleaseUnicode(); } catch (Exception error) { errors.Add(error); }
            foreach (int button in _buttons.Keys.Reverse().ToArray()) {
                try { if (_api.MouseButton(button, false) != 1 && _api.MouseButton(button, false) != 1) throw Rejected(); _buttons.Remove(button); }
                catch (Exception error) { var row = _buttons[button]; errors.Add(new ActionInputScriptException(_plan.Source, row.Line, row.Offset, row.Length, error)); }
            }
            for (int attempt = 0; attempt < 2 && _keys.Count > 0; attempt++) {
                try { var up = _keys.Values.Reverse().Select(v => v.Key).ToArray(); uint sent = _api.Keys([], up); foreach (ushort key in up.Take((int)Math.Min(sent, (uint)up.Length))) _keys.Remove(ActionInputScript.KeyIdentity(key)); }
                catch (Exception error) { errors.Add(error); }
            }
            if (_keys.Count > 0) { var row = _keys.Values.First().Row; errors.Add(new ActionInputScriptException(_plan.Source, row.Line, row.Offset, row.Length, Rejected())); }
        }
        if (_locked) { try { _api.Exit(); } catch (Exception error) { errors.Add(error); } _locked = false; }
        try { _clipboard?.Dispose(); } catch (Exception error) { errors.Add(error); }
        try { _api.Dispose(); } catch (Exception error) { errors.Add(error); }
        if (errors.Count > 0) throw new AggregateException(errors);
    }
}
