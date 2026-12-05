using System.Collections.Concurrent;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed class WindowEdgeManager : IActionWindowEdgeControl, IDisposable
{
    private sealed class Request(long handle, ActionWindowEdgeOptions options, Func<bool> cancelled)
    {
        internal readonly long Handle = handle;
        internal readonly ActionWindowEdgeOptions Options = options;
        internal readonly Func<bool> Cancelled = cancelled;
        internal readonly TaskCompletionSource<ActionModuleResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long Deadline;
    }
    private sealed class Entry(IWindowEdgeSession session, WindowEdgeController controller)
    {
        internal readonly IWindowEdgeSession Session = session;
        internal readonly WindowEdgeController Controller = controller;
        internal readonly List<Request> Waiting = [];
        internal bool Reported;
        internal string? Failure;
    }
    private readonly IWindowEdgeFactory _factory;
    private readonly Action<string> _report;
    private readonly Func<long> _clock;
    private readonly ConcurrentQueue<Request> _requests = new();
    private readonly Dictionary<long, Entry> _entries = [];
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private int _stopping;
    private readonly object _gate = new();
    internal WindowEdgeManager(IWindowEdgeFactory factory, Action<string> report, Func<long>? clock = null)
    {
        _factory = factory; _report = report; _clock = clock ?? (() => Environment.TickCount64);
        _thread = new Thread(Run) { IsBackground = true, Name = "Clockwork.WindowEdges" }; _thread.Start();
    }
    internal static WindowEdgeManager Create(Action<string> report)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("persistent native window control requires an explicit test replacement");
        return new(new WindowEdgeNative(), report);
    }
    public ActionModuleResult Configure(long handle, ActionWindowEdgeOptions options, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        var request = new Request(handle, options, cancelled);
        lock (_gate) {
            if (_stopping != 0) throw new ObjectDisposedException(nameof(WindowEdgeManager));
            _requests.Enqueue(request); _wake.Set();
        }
        return request.Completion.Task.GetAwaiter().GetResult();
    }
    private void Process(Request request, long now)
    {
        try {
            if (request.Cancelled()) throw new OperationCanceledException();
            ActionWindowEdge.Action(request.Options.Action); ActionWindowEdge.Edge(request.Options.Edge);
            ActionWindowEdge.Reveal(request.Options.RevealDip); ActionWindowEdge.Delay(request.Options.DelayMs);
            if (_entries.TryGetValue(request.Handle, out var existing)) {
                if (request.Options.Action == "enable" && !existing.Controller.Stopping) {
                    existing.Controller.Update(request.Options); request.Completion.TrySetResult(ActionWindowEdge.Result(true, true));
                }
                else { existing.Controller.Stop(); request.Deadline = now + 2000; existing.Waiting.Add(request); }
                return;
            }
            bool owned = _factory.HasOwner(request.Handle);
            if (owned) { request.Completion.TrySetResult(ActionWindowEdge.Result(false, true, Strings.Get("Flow_EdgeBusy"))); return; }
            if (request.Options.Action == "disable") { request.Completion.TrySetResult(ActionWindowEdge.Result(true, false)); return; }
            var session = _factory.Open(request.Handle);
            try {
                if (request.Cancelled()) throw new OperationCanceledException();
                var controller = new WindowEdgeController(session, request.Options); _entries.Add(request.Handle, new(session, controller));
                request.Completion.TrySetResult(ActionWindowEdge.Result(true, true));
            }
            catch { session.Release(true); throw; }
        }
        catch (OperationCanceledException) { request.Completion.TrySetCanceled(); }
        catch (Exception ex) {
            bool knownEnabled = ex is WindowEdgeBusyException || _entries.ContainsKey(request.Handle);
            request.Completion.TrySetResult(knownEnabled ? ActionWindowEdge.Result(false, true, ex.Message) : new(false, new(), ex.Message));
        }
    }
    private void Tick(long now)
    {
        foreach (var pair in _entries.ToArray()) {
            var entry = pair.Value;
            try { entry.Controller.Tick(now); }
            catch (Exception ex) {
                entry.Controller.Stop();
                if (!entry.Reported) { entry.Reported = true; entry.Failure = ex.Message; Report(pair.Key + ": " + ex.Message); }
            }
            if (entry.Controller.Done) {
                bool released = true; string? error = entry.Failure;
                try { entry.Session.Release(true); } catch (Exception ex) { released = false; error = ex.Message; Report(pair.Key + ": " + error); }
                foreach (var request in entry.Waiting) {
                    if (request.Options.Action == "enable") {
                        if (released && Volatile.Read(ref _stopping) == 0) _requests.Enqueue(request);
                        else request.Completion.TrySetResult(ActionWindowEdge.Result(false, !released, error ?? Strings.Get("Flow_OpUnavailable")));
                    }
                    else request.Completion.TrySetResult(ActionWindowEdge.Result(released && error == null, false, error));
                }
                _entries.Remove(pair.Key); continue;
            }
            foreach (var request in entry.Waiting.ToArray()) {
                try {
                    if (request.Cancelled()) { request.Completion.TrySetCanceled(); entry.Waiting.Remove(request); }
                    else if (now >= request.Deadline) { request.Completion.TrySetResult(ActionWindowEdge.Result(false, true, Strings.Get("Flow_EdgePending"))); entry.Waiting.Remove(request); }
                }
                catch (Exception ex) { request.Completion.TrySetResult(ActionWindowEdge.Result(false, true, ex.Message)); entry.Waiting.Remove(request); }
            }
        }
    }
    private void Run()
    {
        try {
            while (Volatile.Read(ref _stopping) == 0) {
                long now = _clock(); Tick(now);
                while (_requests.TryDequeue(out var request)) Process(request, now);
                _wake.WaitOne(50);
            }
            while (_requests.TryDequeue(out var request)) request.Completion.TrySetException(new ObjectDisposedException(nameof(WindowEdgeManager)));
        }
        catch (Exception ex) { Report(ex.Message); }
        finally {
            lock (_gate) { _stopping = 1; }
            try {
                foreach (var entry in _entries.Values) entry.Controller.Stop();
                long deadline = Environment.TickCount64 + 2000;
                while (_entries.Count > 0 && Environment.TickCount64 < deadline) { Tick(_clock()); _wake.WaitOne(20); }
            }
            catch (Exception ex) { Report(ex.Message); }
            foreach (var entry in _entries.Values) {
                foreach (var request in entry.Waiting) request.Completion.TrySetResult(ActionWindowEdge.Result(false, true, Strings.Get("Flow_EdgePending")));
                try { entry.Session.Release(false); } catch (Exception ex) { Report(ex.Message); }
            }
            lock (_gate) {
                while (_requests.TryDequeue(out var request)) request.Completion.TrySetException(new ObjectDisposedException(nameof(WindowEdgeManager)));
                _wake.Dispose();
            }
        }
    }
    private void Report(string error) { try { _report(Strings.Get("Flow_EdgeAutoHide") + " " + error); } catch { /* Diagnostics cannot own the native cleanup thread. */ } }
    public void Dispose()
    {
        lock (_gate) { if (_stopping == 0) { _stopping = 1; _wake.Set(); } }
        if (Thread.CurrentThread != _thread && !_thread.Join(2500)) Report(Strings.Get("Flow_EdgePending"));
    }
}
