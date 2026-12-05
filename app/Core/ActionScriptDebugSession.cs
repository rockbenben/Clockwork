namespace Clockwork.Core;

public enum ActionScriptDebugUnavailable { None, Unassigned, Unboxable }
public sealed record ActionScriptDebugLocal(string Name, string Type, ActionScriptDebugUnavailable Unavailable = ActionScriptDebugUnavailable.None)
{
    internal string ExpressionType { get; init; } = "dynamic";
}
public sealed record ActionScriptBreakpoint(string Condition = "", string? LogMessage = null)
{
    internal ActionScriptBreakpoint Checked()
    {
        if (Condition == null || Condition.Length > 16384 || LogMessage?.Length > 4096
            || !string.IsNullOrWhiteSpace(Condition) && !Condition.TrimStart().StartsWith("$=", StringComparison.Ordinal))
            throw new ArgumentException(Clockwork.I18n.Strings.Get("Input_Invalid"));
        return this with { Condition = Condition.Trim(), LogMessage = string.IsNullOrEmpty(LogMessage) ? null : LogMessage };
    }
}
public sealed record ActionScriptSequencePoint(string Id, int Offset, int Line, int Column, string Method, IReadOnlyList<ActionScriptDebugLocal> Locals, int OmittedLocals = 0);
public sealed record ActionScriptDebugVariable(string Name, string Type, string? RuntimeType, ActionTraceValue? Value, ActionScriptDebugUnavailable Unavailable);
public sealed record ActionScriptDebugFrame(Guid Id, string Method, int Line, int Column);
public sealed record ActionScriptDebugPause(Guid Id, ActionScriptSequencePoint Point, IReadOnlyList<ActionScriptDebugVariable> Variables, IReadOnlyList<ActionScriptDebugFrame> Stack);
public sealed record ActionScriptDebugState(ActionDebugStatus Status, ActionScriptDebugPause? Pause, bool HasExcludedRegions);

// The source and action identity belong to one run. No mutable script objects escape in snapshots.
public sealed class ActionScriptDebugSession(string actionId, string source) : IDisposable
{
    private readonly object _gate = new();
    private readonly HashSet<int> _breakpoints = [];
    private readonly Dictionary<int, ActionScriptBreakpoint> _breakpointOptions = [];
    private readonly AsyncLocal<bool> _notifying = new();
    private readonly int _lineCount = Microsoft.CodeAnalysis.Text.SourceText.From(source).Lines.Count;
    private Dictionary<string, ActionScriptSequencePoint> _points = new(StringComparer.Ordinal);
    private ActionScriptDebugState _state = new(ActionDebugStatus.Running, null, false);
    private ActionDebugCommand _mode = ActionDebugCommand.Continue;
    private Guid? _anchor;
    private int? _runTo;
    private bool _pauseRequested, _begun;
    private int _thread, _stopped;
    private int _evaluatingBreakpoint;
    private long _observerFaults;
    private ActionScriptSequencePoint? _currentPoint;
    public ActionScriptDebugState State { get { lock (_gate) return _state; } }
    public bool IsStopped => Volatile.Read(ref _stopped) != 0;
    public long ObserverFaults => Interlocked.Read(ref _observerFaults);
    public event Action? Changed;
    public ActionScriptSequencePoint? CurrentPoint { get { lock (_gate) return _currentPoint; } }
    internal ActionScriptSequencePoint? ThreadPoint { get { lock (_gate) return Environment.CurrentManagedThreadId == _thread ? _currentPoint : null; } }
    public IReadOnlyList<ActionScriptSequencePoint> Points { get { lock (_gate) return Array.AsReadOnly(_points.Values.OrderBy(point => point.Offset).ToArray()); } }
    public IReadOnlyList<int> Breakpoints { get { lock (_gate) return Array.AsReadOnly(_breakpoints.Order().ToArray()); } }
    public IReadOnlyList<int> BoundBreakpoints { get { lock (_gate) return Array.AsReadOnly(_breakpoints.Where(line => _points.Values.Any(point => point.Line == line)).Order().ToArray()); } }
    public IReadOnlyDictionary<int, ActionScriptBreakpoint> BreakpointOptions { get { lock (_gate) return new System.Collections.ObjectModel.ReadOnlyDictionary<int, ActionScriptBreakpoint>(new Dictionary<int, ActionScriptBreakpoint>(_breakpointOptions)); } }
    public void ConfigureBreakpoint(int line, ActionScriptBreakpoint options)
    {
        if (line < 1 || line > _lineCount) throw new ArgumentOutOfRangeException(nameof(line));
        options = options.Checked();
        lock (_gate) { _breakpoints.Add(line); _breakpointOptions[line] = options; }
        Notify();
    }
    public void SetBreakpoint(int line, bool enabled)
    {
        if (line < 1 || line > _lineCount) throw new ArgumentOutOfRangeException(nameof(line));
        lock (_gate) { if (enabled) _breakpoints.Add(line); else { _breakpoints.Remove(line); _breakpointOptions.Remove(line); } }
        Notify();
    }
    public void Pause() { lock (_gate) { if (_state.Status == ActionDebugStatus.Running) _pauseRequested = true; } }
    public bool Resume(ActionDebugCommand command, Func<bool>? beforeResume = null) => ResumeCore(command, null, beforeResume);
    public bool RunToLine(int line, Func<bool>? beforeResume = null) => ResumeCore(ActionDebugCommand.Continue, line, beforeResume);
    private bool ResumeCore(ActionDebugCommand command, int? runTo, Func<bool>? beforeResume)
    {
        ActionScriptDebugPause paused;
        lock (_gate)
        {
            if (_state.Status != ActionDebugStatus.Paused || _state.Pause is not { } point
                || command == ActionDebugCommand.Out && point.Stack.Count < 2
                || runTo is { } line && !_points.Values.Any(item => item.Line == line)) return false;
            paused = point;
        }
        // Foreground restoration can call a host or UI; a rejection must leave this pause intact.
        if (beforeResume != null && !beforeResume()) return false;
        lock (_gate)
        {
            if (_state.Status != ActionDebugStatus.Paused || _state.Pause?.Id != paused.Id) return false;
            _mode = command; _anchor = paused.Stack[0].Id; _runTo = runTo; _pauseRequested = false;
            _state = _state with { Status = ActionDebugStatus.Running, Pause = null }; Monitor.PulseAll(_gate);
        }
        Notify(); return true;
    }
    public void Stop()
    {
        lock (_gate)
        {
            if (_state.Status == ActionDebugStatus.Completed) return;
            Interlocked.Exchange(ref _stopped, 1);
            _state = _state with { Status = _begun ? ActionDebugStatus.Stopping : ActionDebugStatus.Completed, Pause = null }; Monitor.PulseAll(_gate);
        }
        Notify();
    }
    public void Dispose() => Stop();
    internal void Begin(string identity, string text)
    {
        lock (_gate)
        {
            if (_begun || identity != actionId || text != source)
                throw ActionScriptCompiler.Failure(ActionScriptStage.Runtime, 1, 1, "INVALID_ARGUMENT", "Debug session requires its original action and source, and can only run once.");
            if (IsStopped) return;
            _begun = true; _thread = Environment.CurrentManagedThreadId;
        }
    }
    internal void Bind(IReadOnlyList<ActionScriptSequencePoint> points, bool excluded)
    {
        lock (_gate) { _points = points.ToDictionary(point => point.Id, StringComparer.Ordinal); _state = _state with { HasExcludedRegions = _state.HasExcludedRegions || excluded }; }
        Notify();
    }
    internal void Complete()
    {
        lock (_gate) { _currentPoint = null; _state = _state with { Status = ActionDebugStatus.Completed, Pause = null }; Monitor.PulseAll(_gate); }
        Notify();
    }
    internal void Exclude()
    { lock (_gate) _state = _state with { HasExcludedRegions = true }; }
    internal sealed class Frame(Frame? parent, string method, int line, int column)
    {
        internal Guid Id { get; } = Guid.NewGuid();
        internal Frame? Parent { get; } = parent;
        internal string Method { get; } = method;
        internal int Line = line, Column = column;
        internal bool Inside(Guid anchor)
        { for (var frame = Parent; frame != null; frame = frame.Parent) if (frame.Id == anchor) return true; return false; }
    }
    internal bool Wants(string id, Frame? frame)
    {
        if (frame == null) return false;
        if (Environment.CurrentManagedThreadId != _thread) { Exclude(); return false; }
        lock (_gate)
        {
            if (_state.Status != ActionDebugStatus.Running || IsStopped || _evaluatingBreakpoint != 0 || !_points.TryGetValue(id, out var point)) return false;
            frame.Line = point.Line; frame.Column = point.Column;
            _currentPoint = point;
            return ForcedPause(point, frame) || _breakpoints.Contains(point.Line);
        }
    }
    private bool ForcedPause(ActionScriptSequencePoint point, Frame frame) => _pauseRequested || _runTo == point.Line || _mode == ActionDebugCommand.Into
        || _mode == ActionDebugCommand.Over && _anchor is { } over && !frame.Inside(over)
        || _mode == ActionDebugCommand.Out && _anchor is { } leave && frame.Id != leave && !frame.Inside(leave);
    internal bool ShouldPause(string id, object?[] values, Frame frame, Action<string> log)
    {
        ActionScriptSequencePoint point; ActionScriptBreakpoint? options; bool forced;
        lock (_gate)
        {
            if (IsStopped || !_points.TryGetValue(id, out point!)) return false;
            forced = ForcedPause(point, frame);
            options = _breakpoints.Contains(point.Line) ? _breakpointOptions.GetValueOrDefault(point.Line) ?? new() : null;
        }
        // Evaluate only a configured hit, outside the session lock and before the source effect.
        if (options == null) return forced;
        bool hit = true;
        if (options.Condition.Length > 0)
        {
            lock (_gate) _evaluatingBreakpoint++;
            try
            {
                var available = point.Locals.Where(local => local.Unavailable == ActionScriptDebugUnavailable.None).ToArray();
                var types = new ActionVariableTypes(available.Select(local => new ActionVariable { Name = local.Name, Type = ActionValueType.Specified, CSharpType = local.ExpressionType }));
                var locals = available.Select((local, index) => (local.Name, Value: values[index]!)).ToDictionary(local => local.Name, local => local.Value, StringComparer.Ordinal);
                var result = ActionExpression.Evaluate(options.Condition, locals, types);
                hit = result is bool boolean ? boolean : throw new InvalidOperationException(Clockwork.I18n.Strings.Get("Script_BreakpointBoolean"));
            }
            catch (Exception error)
            {
                throw new ActionScriptException(ActionScriptStage.Runtime, point.Line, point.Column, "BREAKPOINT_CONDITION",
                    Clockwork.I18n.Strings.Lf("Script_BreakpointError", error.Message), error) { OperationId = "debug.condition", Detail = error.Message };
            }
            finally { lock (_gate) _evaluatingBreakpoint--; }
        }
        if (!hit || IsStopped) return forced && !IsStopped;
        if (options.LogMessage is { } message) { log(message); return forced; }
        return true;
    }
    internal bool Before(string id, object?[] values, Frame frame, Func<bool> cancelled)
    {
        ActionScriptSequencePoint point;
        lock (_gate) { if (IsStopped || !_points.TryGetValue(id, out point!)) return false; }
        var variables = new List<ActionScriptDebugVariable>(); int index = 0;
        foreach (var local in point.Locals)
        {
            object? value = local.Unavailable == ActionScriptDebugUnavailable.None ? values[index++] : null;
            variables.Add(new(local.Name, local.Type, value?.GetType().FullName,
                local.Unavailable == ActionScriptDebugUnavailable.None ? ActionTraceSession.Summarize(value, ActionValueType.Any, true) : null, local.Unavailable));
        }
        var stack = new List<ActionScriptDebugFrame>();
        for (var item = frame; item != null; item = item.Parent) stack.Add(new(item.Id, item.Method, item.Line, item.Column));
        lock (_gate)
        {
            if (IsStopped) return false;
            _runTo = null; _state = _state with { Status = ActionDebugStatus.Paused,
                Pause = new(Guid.NewGuid(), point, Array.AsReadOnly(variables.ToArray()), Array.AsReadOnly(stack.ToArray())) };
        }
        Notify();
        while (true)
        {
            if (cancelled() || IsStopped) return false;
            lock (_gate) { if (_state.Status != ActionDebugStatus.Paused) return !IsStopped; Monitor.Wait(_gate, 50); }
        }
    }
    private void Notify()
    {
        if (_notifying.Value || Changed is not { } observers) return;
        _notifying.Value = true;
        try { foreach (Action observer in observers.GetInvocationList()) try { observer(); } catch { Interlocked.Increment(ref _observerFaults); } }
        finally { _notifying.Value = false; }
    }
}
