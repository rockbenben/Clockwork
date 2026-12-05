using System.Globalization;

namespace Clockwork.Core;

public enum ActionTraceKind { ActionStarted, ActionLinearEnded, ActionEnded, StepStarted, StepEnded, Skipped, Input, Output }
public enum ActionTraceOutcome { Running, Completed, HandledFailure, Failed, Cancelled, Stopped, Break, Continue, Skipped }
public sealed record ActionTraceValue(ActionValueType Type, string? Preview, int? Count = null, bool IsNull = false);
public sealed record ActionTraceReport(string ActionId, string ActionName, Guid InvocationId, ActionTraceSession Trace);
public sealed record ActionTraceRecord(long Sequence, Guid InvocationId, Guid ExecutionId, Guid? ParentId,
    ActionTraceKind Kind, ActionTraceOutcome Outcome, string ActionId, ActionFlowEvent Context,
    long? ElapsedMilliseconds = null, string? Port = null, ActionTraceValue? Value = null, string? Source = null, string? FailureStepId = null);

// Diagnostics never enumerate user objects, evaluate parameters again, or escape into action control flow.
public sealed class ActionTraceSession
{
    private readonly object _gate = new();
    private readonly List<ActionTraceRecord> _records = [];
    private readonly AsyncLocal<Span?> _current = new();
    private readonly AsyncLocal<bool> _notifying = new();
    private readonly Func<long> _clock;
    private readonly int _capacity;
    private long _sequence, _dropped, _faults;
    public bool CaptureValues { get; }
    public long DroppedCount => Interlocked.Read(ref _dropped);
    public long RecordingFaults => Interlocked.Read(ref _faults);
    public event Action<ActionTraceRecord>? Recorded;

    public ActionTraceSession(bool captureValues = false) : this(captureValues, RunBudget.MaxRunSteps * 10, () => Environment.TickCount64) { }
    internal ActionTraceSession(bool captureValues, int capacity, Func<long> clock)
    { CaptureValues = captureValues; _capacity = Math.Max(1, capacity); _clock = clock; }
    public ActionTraceRecord[] Snapshot() { lock (_gate) return _records.ToArray(); }
    internal void Report(Action callback) { try { callback(); } catch { Interlocked.Increment(ref _faults); } }
    private long Now() { try { return _clock(); } catch { Interlocked.Increment(ref _faults); return 0; } }
    private void Publish(ActionTraceRecord item)
    {
        try
        {
            lock (_gate)
            {
                item = item with { Sequence = ++_sequence };
                if (_records.Count >= _capacity) { Interlocked.Increment(ref _dropped); return; }
                _records.Add(item);
            }
            if (Recorded != null && !_notifying.Value)
            {
                _notifying.Value = true;
                try
                {
                foreach (Action<ActionTraceRecord> observer in Recorded.GetInvocationList())
                    try { observer(item); } catch { Interlocked.Increment(ref _faults); }
                }
                finally { _notifying.Value = false; }
            }
        }
        catch { Interlocked.Increment(ref _faults); }
    }
    internal sealed class Span : IDisposable
    {
        private readonly ActionTraceSession _owner;
        private readonly long _started;
        private readonly bool _action;
        private readonly bool _captureValues;
        private int _ended;
        internal Span? Parent { get; }
        internal Guid Id { get; } = Guid.NewGuid();
        internal Guid InvocationId { get; }
        internal string ActionId { get; }
        internal ActionFlowEvent Context { get; }
        internal Span(ActionTraceSession owner, Guid invocationId, string actionId, ActionFlowEvent context, bool action, bool captureValues = false)
        {
            _owner = owner; Parent = owner._current.Value; InvocationId = invocationId; ActionId = actionId;
            Context = context with { Concurrent = context.Concurrent || Parent?.Context.Concurrent == true, SuppressDebug = context.SuppressDebug || Parent?.Context.SuppressDebug == true }; _action = action;
            _captureValues = captureValues || owner.CaptureValues || Parent?._captureValues == true;
            _started = owner.Now(); owner._current.Value = this;
            Emit(action ? ActionTraceKind.ActionStarted : ActionTraceKind.StepStarted, ActionTraceOutcome.Running);
        }
        private void Emit(ActionTraceKind kind, ActionTraceOutcome outcome, ActionFlowEvent? context = null,
            string? port = null, ActionTraceValue? value = null, string? source = null, string? failureStepId = null)
            => _owner.Publish(new(0, InvocationId, Id, Parent?.Id, kind, outcome, ActionId, context ?? Context,
                kind is ActionTraceKind.StepEnded or ActionTraceKind.ActionLinearEnded or ActionTraceKind.ActionEnded ? Math.Max(0, _owner.Now() - _started) : null, port, value, source, failureStepId));
        internal void Finish(ActionTraceOutcome outcome, ActionFlowEvent? context = null)
        { if (Interlocked.Exchange(ref _ended, 1) == 0) Emit(_action ? ActionTraceKind.ActionEnded : ActionTraceKind.StepEnded, outcome, ResultContext(context), failureStepId: context?.Success == false ? context.StepId : null); }
        private ActionFlowEvent? Inherit(ActionFlowEvent? context) => context == null ? null : context with { Concurrent = context.Concurrent || Context.Concurrent, SuppressDebug = context.SuppressDebug || Context.SuppressDebug };
        private ActionFlowEvent ResultContext(ActionFlowEvent? diagnostic) => Context with {
            Success = diagnostic?.Success ?? true, Error = diagnostic?.Error, ExpressionError = diagnostic?.ExpressionError,
            ScriptError = diagnostic?.ScriptError,
            CleanupFailed = diagnostic?.CleanupFailed == true, BudgetExhausted = diagnostic?.BudgetExhausted == true,
        };
        internal void Linear(ActionFlowResult result) => Emit(ActionTraceKind.ActionLinearEnded, Outcome(result), ResultContext(result.Failure), failureStepId: result.Failure?.StepId);
        internal void Value(ActionTraceKind kind, string port, object? value, ActionValueType type, ActionFlowEvent context, string? source)
        {
            if (context.SuppressDebug || Context.SuppressDebug) return;
            Emit(kind, ActionTraceOutcome.Running, Inherit(context), port, Summarize(value, type, _captureValues), _captureValues ? Limit(source) : null);
        }
        public void Dispose() => _owner._current.Value = Parent;
    }
    internal Span Action(string actionId, Guid invocationId, bool concurrent = false, bool captureValues = false) => new(this, invocationId, actionId, new(actionId, "action", true, null, ActionId: actionId) { Concurrent = concurrent }, true, captureValues);
    internal Span Step(string actionId, Guid invocationId, ActionFlowEvent context) => new(this, invocationId, actionId, context, false);
    internal ActionFlowEvent ExecutionContext(ActionFlowEvent context) => context with {
        Concurrent = context.Concurrent || _current.Value?.Context.Concurrent == true,
        SuppressDebug = context.SuppressDebug || _current.Value?.Context.SuppressDebug == true,
    };
    internal void Skip(string actionId, Guid invocationId, ActionFlowEvent context, ActionTraceOutcome outcome, bool sibling = false)
    {
        var parent = sibling ? _current.Value?.Parent : _current.Value;
        context = context with { Concurrent = context.Concurrent || parent?.Context.Concurrent == true, SuppressDebug = context.SuppressDebug || parent?.Context.SuppressDebug == true };
        Publish(new(0, invocationId, Guid.NewGuid(), parent?.Id, ActionTraceKind.Skipped, outcome, actionId, context, 0));
    }
    internal void Value(string stepId, ActionTraceKind kind, string port, object? value, ActionValueType type, ActionFlowEvent context, string? source)
    { try { if (_current.Value is { } span && span.Context.StepId == stepId) span.Value(kind, port, value, type, context, source); } catch { Interlocked.Increment(ref _faults); } }
    internal static ActionTraceOutcome Outcome(ActionFlowResult result) => result.Cancelled ? ActionTraceOutcome.Cancelled
        : result.Stopped ? result.Completed ? ActionTraceOutcome.Stopped : ActionTraceOutcome.Failed
        : result.Completed ? ActionTraceOutcome.Completed : ActionTraceOutcome.Failed;
    internal static ActionTraceOutcome Outcome(ActionFlowControl flow, bool handled, bool stopIsError) => flow switch {
        ActionFlowControl.Next => handled ? ActionTraceOutcome.HandledFailure : ActionTraceOutcome.Completed,
        ActionFlowControl.HandledFailure => ActionTraceOutcome.HandledFailure,
        ActionFlowControl.Cancelled => ActionTraceOutcome.Cancelled,
        ActionFlowControl.Stop => stopIsError ? ActionTraceOutcome.Failed : ActionTraceOutcome.Stopped,
        ActionFlowControl.Break => ActionTraceOutcome.Break, ActionFlowControl.Continue => ActionTraceOutcome.Continue,
        _ => ActionTraceOutcome.Failed,
    };
    private static string? Limit(string? value) => value == null || value.Length <= 240 ? value : value[..240] + "…";
    internal static ActionTraceValue Summarize(object? value, ActionValueType type, bool reveal)
    {
        try
        {
            if (value == null) return new(type, null, IsNull: true);
            int? count = value switch { string text => text.Length, Array array => array.Length, List<object> list => list.Count, Dictionary<string, object> dictionary => dictionary.Count, _ => null };
            string? preview = reveal ? value switch {
                string text => Limit(text), bool flag => flag ? "true" : "false", long number => number.ToString(CultureInfo.InvariantCulture),
                int number => number.ToString(CultureInfo.InvariantCulture), double number => number.ToString("R", CultureInfo.InvariantCulture),
                decimal number => number.ToString(CultureInfo.InvariantCulture), DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
                _ => null,
            } : null;
            return new(type, preview, count);
        }
        catch { return new(type, null); }
    }
}
