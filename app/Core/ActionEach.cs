namespace Clockwork.Core;

public static class ActionEach
{
    public const string Key = "sys:each";
    public static readonly ActionModule Module = new(Key, "Kind_each", [
        new("input", ActionValueType.List, "Flow_List", Required: true),
        new("useMultiThread", ActionValueType.Text, "Flow_EachMode", "0"),
        new("threadDelay", ActionValueType.Integer, "Flow_EachThreadDelay", "5"),
        new("concurrentThreadNum", ActionValueType.Integer, "Flow_EachConcurrency", "4"),
        new("timeoutMs", ActionValueType.Integer, "Flow_EachTimeout", "-1"),
        new("waitAny", ActionValueType.Boolean, "Flow_GroupWaitAny", "false"),
        new("cancelRemainingOnWaitAny", ActionValueType.Boolean, "Flow_GroupCancelRemaining", "false"),
        new("useLocalContext", ActionValueType.Boolean, "Flow_EachLocalContext", "false"),
        new("progressBarTitle", ActionValueType.Text, "Flow_EachProgressTitle"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("item", ActionValueType.Any, "Flow_Item"), new("count", ActionValueType.Integer, "Flow_Index")]);

    public static string Mode(string value) => value is "0" or "1" ? value : throw ActionModules.Invalid("useMultiThread");
    public static string? FixedMode(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("useMultiThread");
        var value = binding?.Value ?? "0";
        return binding?.Variable.Length > 0 || value is not ("0" or "1") ? null : value;
    }
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode
        || key is "input" or "useMultiThread" or "stopIfFail" || (key == "progressBarTitle" ? mode == "0" : mode == "1");
    public static (string Key, string Label)[] Choices(string key) => key == "useMultiThread" ? [("0", "Flow_EachSerial"), ("1", "Flow_EachParallel")] : [];
}

internal sealed record ActionEachOptions(long Delay, int Concurrency, long Timeout, bool WaitAny, bool CancelRemaining, bool StopIfFail);
internal sealed record ActionEachOutcome(ActionFlowResult[] Observed, bool TimedOut);

internal sealed class ActionEachScheduler
{
    private readonly object _gate = new();
    private readonly List<Task<ActionFlowResult>> _workers = [];
    private readonly TaskCompletionSource<ActionFlowResult> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<long> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ActionBranchCancellation _cancel = new(), _stopAdmission = new();
    private readonly ActionEachOptions _options;
    private readonly Func<bool> _cancelled;
    private readonly Func<long> _clock;
    private readonly Task<ActionFlowResult> _producer;
    private Action<Task<ActionFlowResult>>? _leaveFutureUnwaited;
    private ActionFlowResult? _admissionFailure;
    public bool IsCancelled => _cancel.IsCancelled || _cancelled();

    public ActionEachScheduler(int count, ActionEachOptions options, Func<ActionEachScheduler, int, Task<ActionFlowResult>> start,
        Func<bool> cancelled, Func<int, bool> wait, Func<long> clock, Action<Task<ActionFlowResult>> register,
        Func<Exception, ActionFlowResult> failure)
    {
        _options = options; _cancelled = cancelled; _clock = clock;
        _producer = Task.Run(async () =>
        {
            using var slots = new SemaphoreSlim(options.Concurrency);
            var observations = new List<Task<ActionFlowResult>>();
            ActionFlowResult? producerFailure = null;
            async Task<ActionFlowResult> Observe(Task<ActionFlowResult> task)
            {
                try
                {
                    ActionFlowResult result;
                    try { result = await task.ConfigureAwait(false); }
                    catch (Exception ex) { result = failure(ex); }
                    if (result.Stopped || result.Control == ActionFlowControl.Break || result.Events.Any(item => item.CleanupFailed || item.BudgetExhausted)
                        || !result.Completed && !result.Cancelled && options.StopIfFail)
                        _stopAdmission.Cancel();
                    _first.TrySetResult(result);
                    return result;
                }
                finally { slots.Release(); }
            }
            try
            {
                for (int index = 0; index < count && !IsCancelled && !_stopAdmission.IsCancelled; index++)
                {
                    bool acquired;
                    while (!(acquired = await slots.WaitAsync(20).ConfigureAwait(false)))
                        if (IsCancelled || _stopAdmission.IsCancelled) break;
                    if (!acquired) break;
                    if (IsCancelled || _stopAdmission.IsCancelled) { slots.Release(); break; }
                    Task<ActionFlowResult> worker;
                    try { worker = start(this, index); }
                    catch { slots.Release(); throw; }
                    lock (_gate) { _workers.Add(worker); _leaveFutureUnwaited?.Invoke(worker); }
                    register(worker);
                    observations.Add(Observe(worker));
                    // The interval belongs to admission, not to each worker's body.
                    long remaining = index + 1 < count ? options.Delay : 0;
                    while (remaining > 0 && !IsCancelled && !_stopAdmission.IsCancelled)
                    {
                        int slice = (int)Math.Min(remaining, 20);
                        if (!wait(slice)) { _cancel.Cancel(); break; }
                        remaining -= slice;
                    }
                }
            }
            catch (Exception ex) { producerFailure = _admissionFailure = failure(ex); _first.TrySetResult(producerFailure); }
            finally
            {
                Task<ActionFlowResult>[] workers;
                lock (_gate) workers = _workers.ToArray();
                if (workers.Length == 0) _first.TrySetResult(producerFailure ?? Empty());
                long started = 0;
                try { started = clock(); }
                catch (Exception ex) { producerFailure = _admissionFailure = failure(ex); _first.TrySetResult(producerFailure); }
                _opened.TrySetResult(started);
                await Task.WhenAll(observations).ConfigureAwait(false);
            }
            return producerFailure ?? Empty();
        });
        register(_producer);
    }

    private static ActionFlowResult Empty() => new(true, false, new Dictionary<string, object>(), []);
    public ActionEachOutcome Wait(Action<IEnumerable<Task<ActionFlowResult>>, bool> leaveUnwaited, bool ignore)
    {
        Task observed = _options.WaitAny ? _first.Task : _producer;
        if (_options.WaitAny) Task.WhenAny(_first.Task, _opened.Task).GetAwaiter().GetResult();
        else _opened.Task.GetAwaiter().GetResult();
        bool timedOut = false;
        if (!observed.IsCompleted)
        {
            long started = _opened.Task.GetAwaiter().GetResult();
            while (!observed.IsCompleted)
            {
                if (!_options.WaitAny)
                {
                    bool finished;
                    lock (_gate) finished = _workers.All(task => task.IsCompleted);
                    if (finished) { observed.GetAwaiter().GetResult(); break; }
                }
                if (_options.Timeout >= 0 && Math.Max(0, _clock() - started) >= _options.Timeout) { timedOut = true; break; }
                observed.Wait(20);
            }
        }
        Task<ActionFlowResult>[] workers;
        lock (_gate) workers = _workers.ToArray();
        ActionFlowResult[] results;
        if (_options.WaitAny && !timedOut)
        {
            var winner = _first.Task.GetAwaiter().GetResult();
            if (_options.CancelRemaining) _cancel.Cancel();
            results = [winner];
            lock (_gate)
            {
                _leaveFutureUnwaited = task => leaveUnwaited([task], ignore);
                leaveUnwaited(_workers.Where(task => !task.IsCompletedSuccessfully || !ReferenceEquals(task.Result, winner)), ignore);
                leaveUnwaited([_producer], ignore || ReferenceEquals(_admissionFailure, winner));
            }
        }
        else
        {
            results = workers.Where(task => task.IsCompletedSuccessfully).Select(task => task.Result).ToArray();
            if (timedOut) leaveUnwaited(workers.Where(task => !task.IsCompleted).Append(_producer), ignore);
            else
            {
                var producer = _producer.GetAwaiter().GetResult();
                if (!producer.Completed && !producer.Cancelled) results = results.Append(producer).ToArray();
            }
        }
        return new(results, timedOut);
    }
}
