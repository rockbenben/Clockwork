using Clockwork.I18n;

namespace Clockwork.Core;

public enum ActionInputScriptKind
{
    Input, Input2, SendKeys, Delay, Paste, KeyDown, KeyUp, KeyPress, Hotkey,
    MoveTo, Move, Click, DoubleClick, Down, Up, Wheel, WheelDelta, HorizontalWheel, HorizontalWheelDelta, PasteFile, PasteImage,
}

public sealed class ActionInputScriptInstruction
{
    public ActionInputScriptKind Kind { get; }
    public int Line { get; }
    public int Offset { get; }
    public int Length { get; }
    public string Text { get; }
    public long Number { get; }
    public string Button { get; }
    public IReadOnlyList<ushort> Modifiers { get; }
    public IReadOnlyList<ushort> Keys { get; }
    public IReadOnlyList<ActionMouseCoordinate> Coordinates { get; }
    public IReadOnlyList<string> Paths { get; }
    internal ActionInputScriptInstruction(ActionInputScriptKind kind, int line, int offset, int length, string text = "", long number = 0,
        string button = "", IEnumerable<ushort>? modifiers = null, IEnumerable<ushort>? keys = null,
        IEnumerable<ActionMouseCoordinate>? coordinates = null, IEnumerable<string>? paths = null)
    {
        Kind = kind; Line = line; Offset = offset; Length = length; Text = text; Number = number; Button = button;
        Modifiers = Array.AsReadOnly(modifiers?.ToArray() ?? []); Keys = Array.AsReadOnly(keys?.ToArray() ?? []);
        Coordinates = Array.AsReadOnly(coordinates?.ToArray() ?? []); Paths = Array.AsReadOnly(paths?.ToArray() ?? []);
    }
}

public sealed class ActionInputScriptPlan
{
    public string Source { get; }
    public IReadOnlyList<ActionInputScriptInstruction> Instructions { get; }
    internal ActionInputScriptPlan(string source, IEnumerable<ActionInputScriptInstruction> instructions)
    { Source = source; Instructions = Array.AsReadOnly(instructions.ToArray()); }
}

public sealed class ActionInputScriptException : Exception
{
    public string Script { get; }
    public int Line { get; }
    public int Offset { get; }
    public int Length { get; }
    internal ActionInputScriptException(string source, int line, int offset, int length, Exception? inner = null)
        : base(Strings.Get("Input_Invalid") + " data:" + line.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (inner == null ? "" : " · " + inner.Message), inner)
    { Script = source; Line = line; Offset = offset; Length = length; }
}

public interface IActionInputScriptSession : IDisposable
{
    void Execute(ActionInputScriptInstruction instruction);
}

public static partial class ActionInputScript
{
    public const string Key = "sys:inputScript";
    public static readonly ActionModule Module = new(Key, "Flow_InputScript", [
        new("data", ActionValueType.Text, "Flow_InputScriptData"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]);
    public static ActionInputScriptPlan ParseInput(ActionProgramStep step, string data)
    {
        try { return Parse(data); }
        catch (ActionInputScriptException error) { throw new ActionExpressionException(ActionExpressionStage.Conversion, error.Script, error.Offset, error.Length, error.Message, error).AtStep(step, "data"); }
    }
    public static void ValidateStep(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("data");
        if (binding?.Variable.Length is null or 0 && !(binding?.Value ?? "").StartsWith('$')) ParseInput(step, binding?.Value ?? "");
    }

    // A session owns held inputs across rows. Its cleanup runs even when normal stopping is deferred.
    public static ActionModuleResult Execute(ActionInputScriptPlan plan, Func<IActionInputScriptSession>? create, Func<bool> cancelled)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (cancelled()) throw new OperationCanceledException();
        if (plan.Instructions.Count == 0) return new(true, new() { ["isSuccess"] = true });
        IActionInputScriptSession? session = null; Exception? failure = null; ActionInputScriptInstruction? current = null;
        try
        {
            session = (create ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))();
            if (session == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            if (cancelled()) throw new OperationCanceledException();
            foreach (var instruction in plan.Instructions) { current = instruction; session.Execute(instruction); }
        }
        catch (Exception error) { failure = error; }
        try { session?.Dispose(); }
        catch (Exception cleanup)
        {
            throw new ActionKeyInputCleanupException(failure == null ? cleanup : new AggregateException(failure, cleanup));
        }
        if (failure is OperationCanceledException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (failure is ActionKeyInputCleanupException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (failure != null)
        {
            var position = current ?? plan.Instructions[0];
            var located = new ActionInputScriptException(plan.Source, position.Line, position.Offset, position.Length, failure);
            return new(false, new() { ["isSuccess"] = false }, located.Message,
                new(ActionExpressionStage.Runtime, plan.Source, position.Offset, position.Length, located.Message, located));
        }
        return new(true, new() { ["isSuccess"] = true });
    }
}
