namespace Clockwork.Core;

// A denied foreground transition blocks the input operation, not the UI thread.
internal sealed class ActionScriptForegroundGate(Func<bool> restore) : IDisposable
{
    private readonly object _gate = new();
    private bool _blocked, _disposed;
    internal bool Blocked { get { lock (_gate) return _blocked; } }
    internal event Action? Changed;
    internal void BeforeInput(Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        lock (_gate) if (_disposed) throw new OperationCanceledException();
        bool restored;
        try { restored = restore(); } catch { restored = false; }
        if (cancelled()) throw new OperationCanceledException();
        lock (_gate) if (_disposed) throw new OperationCanceledException();
        if (restored) return;
        lock (_gate) { if (_disposed) throw new OperationCanceledException(); _blocked = true; }
        Notify();
        while (true)
        {
            if (cancelled()) throw new OperationCanceledException();
            lock (_gate) { if (_disposed) throw new OperationCanceledException(); if (!_blocked) return; Monitor.Wait(_gate, 50); }
        }
    }
    internal bool Retry()
    {
        lock (_gate) if (!_blocked || _disposed) return false;
        if (!restore()) return false;
        lock (_gate) { if (_disposed) return false; _blocked = false; Monitor.PulseAll(_gate); }
        Notify(); return true;
    }
    public void Dispose()
    {
        lock (_gate) { _disposed = true; _blocked = false; Monitor.PulseAll(_gate); }
        Notify();
    }
    private void Notify()
    {
        if (Changed is not { } observers) return;
        foreach (Action observer in observers.GetInvocationList()) try { observer(); } catch { /* Observers must not release a pending input. */ }
    }
}
