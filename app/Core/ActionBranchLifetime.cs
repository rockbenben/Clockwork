namespace Clockwork.Core;

// Linear completion releases the caller. Lifetime completion owns every admitted branch,
// including descendants started by a branch after an outer WaitAny has already returned.
internal sealed class ActionBranchLifetime(ActionWaitSession wait, ActionForceStop forceStop, Func<bool> cancelled)
{
    private readonly object _gate = new();
    private readonly List<Task<ActionFlowResult>> _tasks = [];
    private readonly List<(Task<ActionFlowResult> Task, bool Ignore)> _unwaited = [];
    private readonly ActionBranchCancellation _abort = new();
    private Func<ActionFlowResult>? _snapshot;
    private readonly List<(Action Save, ActionFlowEvent Metadata, int Depth)> _normalCompletion = [];
    internal void OnNormalCompletion(Action save, ActionFlowEvent metadata, int depth) { lock (_gate) _normalCompletion.Add((save, metadata, depth)); }
    public bool IsCancelled => _abort.IsCancelled;
    public bool HasBranches { get { lock (_gate) return _tasks.Count > 0; } }
    public void Abort() => _abort.Cancel();
    public void Capture(Func<ActionFlowResult> snapshot) => _snapshot = snapshot;
    public void Register(Task<ActionFlowResult> task) { lock (_gate) _tasks.Add(task); }
    public void LeaveUnwaited(IEnumerable<Task<ActionFlowResult>> tasks, bool ignore)
    {
        lock (_gate) foreach (var task in tasks) _unwaited.Add((task, ignore));
    }

    public ActionFlowResult Complete(ActionFlowResult initial)
    {
        bool complete;
        lock (_gate) complete = _tasks.All(task => task.IsCompletedSuccessfully);
        if (complete) return Finish(initial);
        return initial with { BackgroundCompletion = Drain(initial) };
    }

    private async Task<ActionFlowResult> Drain(ActionFlowResult initial)
    {
        var failures = new List<ActionFlowEvent>();
        var observedFaults = new HashSet<Task<ActionFlowResult>>();
        int count;
        do
        {
            Task<ActionFlowResult>[] tasks;
            lock (_gate) { tasks = _tasks.ToArray(); count = tasks.Length; }
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (Exception ex)
            {
                foreach (var task in tasks.Where(task => !task.IsCompletedSuccessfully && observedFaults.Add(task)))
                    foreach (var error in task.Exception?.Flatten().InnerExceptions.AsEnumerable() ?? [ex])
                        failures.Add(new("", "action", false, error.Message, error as ActionExpressionException));
            }
            lock (_gate) { if (_tasks.Count == count) break; }
        } while (true);
        return Finish(initial, failures);
    }

    private ActionFlowResult Finish(ActionFlowResult initial, IReadOnlyList<ActionFlowEvent>? infrastructureFailures = null)
    {
        var latest = _snapshot?.Invoke() ?? initial;
        var failures = new List<ActionFlowEvent>();
        if (!initial.Completed && !initial.Cancelled && initial.Failure != null) failures.Add(initial.Failure);
        var exhausted = latest.Events.LastOrDefault(item => item.BudgetExhausted);
        if (exhausted != null) failures.Add(exhausted);
        lock (_gate)
            foreach (var entry in _unwaited)
                if (entry.Task.IsCompletedSuccessfully)
                {
                    var result = entry.Task.Result;
                    // Cancellation cleanup remains operationally reportable even in an ignoring group.
                    var cleanup = result.Events.LastOrDefault(item => item.CleanupFailed);
                    if (cleanup != null) failures.Add(cleanup);
                    else if (!entry.Ignore && !result.Completed && !result.Cancelled && result.Failure != null) failures.Add(result.Failure);
                }
        if (infrastructureFailures != null) failures.AddRange(infrastructureFailures);
        ActionFlowEvent? cleanupFailure = null;
        try { wait.Dispose(); }
        catch (Exception ex) { cleanupFailure = new("", ActionWaitWindow.Key, false, ex.Message) { CleanupFailed = true }; failures.Add(cleanupFailure); }
        var events = latest.Events.Concat(infrastructureFailures ?? []).Concat(cleanupFailure == null ? [] : new[] { cleanupFailure }).ToArray();
        var resultFinal = initial with { Variables = latest.Variables, Events = events, BackgroundCompletion = null };
        if (forceStop.Value is { } forced)
        {
            resultFinal = resultFinal with {
                Completed = !forced.IsError && initial.Control != ActionFlowControl.Failed,
                Cancelled = false, Stopped = true, ForceStopped = true, ReturnValue = forced.Value, Message = forced.Message,
                Control = ActionFlowControl.Stop,
            };
            if (forced.IsError) failures.Add(forced.Receipt);
        }
        else if (failures.Count == 0 && !initial.Stopped)
        {
            try
            {
                if (IsCancelled || cancelled()) resultFinal = resultFinal with { Completed = false, Cancelled = true, Control = ActionFlowControl.Cancelled };
            }
            catch (Exception ex)
            {
                var error = new ActionFlowEvent("", "action", false, ex.Message, ex as ActionExpressionException);
                failures.Add(error); resultFinal = resultFinal with { Events = resultFinal.Events.Append(error).ToArray() };
            }
        }
        if (failures.Count > 0)
        {
            var failure = failures.LastOrDefault(item => item.CleanupFailed) ?? exhausted
                ?? failures.LastOrDefault(item => !item.SuppressNotice) ?? failures[^1];
            resultFinal = resultFinal with { Completed = false, Cancelled = false, TerminalFailure = failure, Control = ActionFlowControl.Failed };
        }
        if (resultFinal.Completed && !resultFinal.Cancelled)
        {
            (Action Save, ActionFlowEvent Metadata, int Depth)[] callbacks;
            lock (_gate) callbacks = _normalCompletion.OrderByDescending(item => item.Depth).ToArray();
            foreach (var callback in callbacks)
            {
                try { callback.Save(); }
                catch (Exception error)
                {
                    var failure = callback.Metadata with { Success = false, Error = error.Message, ExpressionError = error as ActionExpressionException, Cause = error };
                    resultFinal = resultFinal with { Completed = false, Control = ActionFlowControl.Failed,
                        Events = resultFinal.Events.Append(failure).ToArray(), TerminalFailure = failure };
                    break;
                }
            }
        }
        return resultFinal;
    }
}
