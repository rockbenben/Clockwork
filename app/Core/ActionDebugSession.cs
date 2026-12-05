namespace Clockwork.Core;

public sealed record ActionBreakpoint(string? ActionId, string StepId, string? SubprogramId = null, ActionSubprogramScope? Scope = null);
public sealed class ActionBreakpointSet
{
    private readonly object _gate = new();
    private readonly HashSet<ActionBreakpoint> _items = [];
    public bool Contains(ActionBreakpoint point) { lock (_gate) return _items.Contains(point); }
    public void Set(ActionBreakpoint point, bool enabled) { lock (_gate) { if (enabled) _items.Add(point); else _items.Remove(point); } }
    internal bool Matches(string actionId, ActionFlowEvent context)
    {
        lock (_gate) return _items.Any(p => (p.ActionId == null || p.ActionId == actionId) && p.StepId == context.StepId
            && p.SubprogramId == context.SubprogramId && p.Scope == context.SubprogramScope);
    }
}
public enum ActionDebugCommand { Continue, Over, Into, Out }
public enum ActionDebugStatus { Running, Paused, Stopping, Completed }
public sealed record ActionDebugVariable(string Name, ActionTraceValue Value);
public sealed record ActionDebugPause(Guid FrameId, Guid InvocationId, string ActionId, ActionFlowEvent Context, IReadOnlyList<ActionDebugVariable> Variables);
public sealed record ActionDebugState(ActionDebugStatus Status, ActionDebugPause? Pause, bool HasExcludedRegions);

// Frames follow execution context, including awaited calls. Parallel/detached work never owns the serial pause gate.
public sealed class ActionDebugSession(ActionBreakpointSet? breakpoints = null)
{
    private readonly object _gate = new();
    private readonly AsyncLocal<Frame?> _current = new();
    private readonly ActionBreakpointSet _breakpoints = breakpoints ?? new();
    private ActionDebugState _state = new(ActionDebugStatus.Running, null, false);
    private ActionDebugCommand _mode = ActionDebugCommand.Continue;
    private Guid? _anchor;
    private bool _pauseRequested = true;
    private int _stopped;
    public bool IsStopped => Volatile.Read(ref _stopped) != 0;
    public ActionDebugState State { get { lock (_gate) return _state; } }
    public event Action? Changed;
    private void Notify()
    {
        var handlers = Changed;
        if (handlers != null) foreach (Action observer in handlers.GetInvocationList()) try { observer(); } catch { }
    }
    public void Pause()
    {
        lock (_gate) { if (_state.Status is ActionDebugStatus.Completed or ActionDebugStatus.Stopping) return; _pauseRequested = true; }
    }
    public bool Resume(ActionDebugCommand command)
    {
        lock (_gate)
        {
            if (_state.Status != ActionDebugStatus.Paused || _currentPaused == null) return false;
            _mode = command; _anchor = command == ActionDebugCommand.Over ? _currentPaused.Id : command == ActionDebugCommand.Out ? _currentPaused.Parent?.Id : null;
            _pauseRequested = false; _currentPaused = null; _state = _state with { Status = ActionDebugStatus.Running, Pause = null }; Monitor.PulseAll(_gate);
        }
        Notify(); return true;
    }
    public void Stop()
    {
        lock (_gate)
        {
            if (_state.Status == ActionDebugStatus.Completed) return;
            Interlocked.Exchange(ref _stopped, 1); _currentPaused = null;
            _state = _state with { Status = ActionDebugStatus.Stopping, Pause = null }; Monitor.PulseAll(_gate);
        }
        Notify();
    }
    internal void Complete()
    {
        lock (_gate) { _currentPaused = null; _state = _state with { Status = ActionDebugStatus.Completed, Pause = null }; Monitor.PulseAll(_gate); }
        Notify();
    }
    internal void Exclude()
    { lock (_gate) _state = _state with { HasExcludedRegions = true }; }
    private Frame? _currentPaused;
    internal sealed class Frame(ActionDebugSession owner, Frame? parent, string actionId, Guid invocationId, ActionFlowEvent context) : IDisposable
    {
        internal Guid Id { get; } = Guid.NewGuid();
        internal Frame? Parent { get; } = parent;
        internal string ActionId { get; } = actionId;
        internal Guid InvocationId { get; } = invocationId;
        internal ActionFlowEvent Context { get; } = context;
        internal bool Inside(Guid anchor)
        { for (var frame = Parent; frame != null; frame = frame.Parent) if (frame.Id == anchor) return true; return false; }
        public void Dispose() => owner._current.Value = Parent;
    }
    internal Frame Enter(string actionId, Guid invocationId, ActionFlowEvent context)
    {
        var frame = new Frame(this, _current.Value, actionId, invocationId, context); _current.Value = frame; return frame;
    }
    internal bool Before(Frame frame, Func<IReadOnlyList<ActionDebugVariable>> variables, Func<bool> cancelled)
    {
        if (frame.Context.Concurrent || frame.Context.SuppressDebug)
        {
            Exclude();
            return !IsStopped && !cancelled();
        }
        bool ShouldPause() => _pauseRequested || _breakpoints.Matches(frame.ActionId, frame.Context)
            || _mode == ActionDebugCommand.Into
            || _mode is ActionDebugCommand.Over or ActionDebugCommand.Out && _anchor is { } anchor && !frame.Inside(anchor);
        bool pause;
        lock (_gate)
        {
            if (_state.Status is ActionDebugStatus.Completed) return !IsStopped;
            if (IsStopped) return false;
            pause = ShouldPause();
        }
        if (!pause) return !cancelled();
        // Do not hold the controller lock while reading the variable frame or invoking host callbacks.
        var snapshot = variables();
        lock (_gate)
        {
            if (IsStopped) return false;
            _currentPaused = frame;
            _state = _state with { Status = ActionDebugStatus.Paused,
                Pause = new(frame.Id, frame.InvocationId, frame.ActionId, frame.Context, snapshot) };
        }
        Notify();
        while (true)
        {
            if (cancelled() || IsStopped)
            {
                bool released = false;
                lock (_gate)
                {
                    // A stopped callee can return to a caller that continues; its pause must not remain active.
                    if (_currentPaused == frame && _state.Status == ActionDebugStatus.Paused)
                    { _currentPaused = null; _state = _state with { Status = ActionDebugStatus.Running, Pause = null }; released = true; }
                }
                if (released) Notify();
                return false;
            }
            lock (_gate)
            {
                if (_state.Status != ActionDebugStatus.Paused) return !IsStopped;
                Monitor.Wait(_gate, 50);
            }
        }
    }
}
