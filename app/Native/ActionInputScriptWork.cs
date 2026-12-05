using Clockwork.Core;

namespace Clockwork.Native;

internal sealed class ActionInputScriptWork
{
    private sealed class Generation { internal int Stopped; }
    private readonly object _gate = new();
    private readonly HashSet<Task<ActionModuleResult>> _tasks = [];
    private readonly Func<ActionInputScriptPlan, Func<bool>, Func<bool>, Task<ActionModuleResult>> _run;
    private Generation _generation = new();
    private int _pauses;
    private bool _sealed;
    internal ActionInputScriptWork(Func<ActionInputScriptPlan, Func<bool>, Func<bool>, Task<ActionModuleResult>>? run = null) => _run = run ?? ActionInputScriptRunner.RunAsync;
    internal bool IsRunning { get { lock (_gate) return _tasks.Any(task => !task.IsCompleted); } }
    internal Task<ActionModuleResult> RunAsync(ActionInputScriptPlan plan, Func<bool> cancelled, Func<bool> shutdown)
    {
        lock (_gate) {
            if (_sealed || _pauses > 0) throw new OperationCanceledException();
            var generation = _generation;
            var task = _run(plan, cancelled, () => Volatile.Read(ref generation.Stopped) != 0 || shutdown()); _tasks.Add(task);
            _ = task.ContinueWith(done => { lock (_gate) _tasks.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private static async Task<Exception?> Drain(IEnumerable<Task<ActionModuleResult>> tasks)
    {
        var errors = new List<Exception>();
        foreach (var task in tasks) { try { await task.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (Exception error) { errors.Add(error); } }
        return errors.Count == 0 ? null : new AggregateException(errors);
    }
    internal Task<Exception?> StopAsync()
    {
        lock (_gate) { _sealed = true; Volatile.Write(ref _generation.Stopped, 1); return Drain(_tasks.ToArray()); }
    }
    internal async Task<Pause> PauseAsync()
    {
        Task<Exception?> drain;
        lock (_gate) { _pauses++; Volatile.Write(ref _generation.Stopped, 1); drain = Drain(_tasks.ToArray()); }
        return new(this, await drain.ConfigureAwait(false));
    }
    internal sealed class Pause(ActionInputScriptWork owner, Exception? failure) : IDisposable
    {
        internal Exception? Failure { get; } = failure;
        private bool _disposed;
        public void Dispose() {
            lock (owner._gate) { if (_disposed) return; _disposed = true; if (--owner._pauses == 0 && !owner._sealed) owner._generation = new(); }
        }
    }
}
